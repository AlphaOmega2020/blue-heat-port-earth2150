using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// How shots fly and hit by the original's rules (SimWorld.Projectiles; docs/formats/PAR.md "Projectile flight"): instant
/// bullets, beams in parts, rockets, ion and plasma balls, grenades, artillery, area waves on friend and foe, the line of
/// fire with units in it, and a snapshot taken mid-flight.
/// </summary>
public class ProjectileFlightTests
{
    private const int Size = 40;

    private static WeaponStats Weapon(ShotFlight flight, int damage = 30, int speed = 0, int range = 8, int delay = 400, int beamTicks = 0,
        int area = 0, int ammoType = 0, bool lineOfFire = false, int guidance = 0, int pitch = 0) => new()
    {
        Id = "W" + flight, Range = Fix.FromInt(range), Damage = damage, ShootDelay = delay, Flight = flight, MissileSpeed = speed,
        BeamTicks = beamTicks, AreaRadius = Fix.FromInt(area), AmmoType = ammoType, LineOfFire = lineOfFire, GuidanceTicks = guidance,
        BarrelPitch = pitch, MountHeight = Fix.FromRatio(1, 5), ShieldPiercing = true,
    };

    /// <summary>A unit that cannot move; its body top a quarter cell, its aim point a tenth of a cell above the ground.</summary>
    private static UnitStats Standing(params WeaponStats[] weapons) => new()
    {
        MaxHp = 10_000, Speed = Fix.Zero, Weapons = weapons, BodyTop = Fix.FromRatio(1, 4), SightRadius = 30,
        AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))],
    };

    /// <summary>A world with flat ground (so that the line of fire is traced) unless <paramref name="flat"/> is false.</summary>
    private static SimWorld World(bool flat = true)
    {
        var world = new SimWorld(new NavGrid(Size, Size), seed: 11);
        if (flat)
            world.Heights = new TerrainHeights(Size + 1, Size + 1, new int[(Size + 1) * (Size + 1)]);
        return world;
    }

    private static List<SimEvent> Run(SimWorld world, int ticks)
    {
        var log = new List<SimEvent>();
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            log.AddRange(world.Events);
        }

        return log;
    }

    private static (SimWorld World, Unit Shooter, Unit Target) Duel(WeaponStats weapon, int distance = 4, bool flat = true)
    {
        var world = World(flat);
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(weapon));
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(10 + distance, 10), stats: Standing());
        return (world, shooter, target);
    }

    [Fact]
    public void Bullets_hit_in_the_tick_they_are_fired()
    {
        var (world, _, target) = Duel(Weapon(ShotFlight.Instant, speed: 32, ammoType: 4, lineOfFire: true));
        var log = Run(world, 3);
        var fired = Assert.Single(log.OfType<WeaponFired>());
        var damaged = Assert.Single(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
        Assert.Equal(fired.Tick, damaged.Tick);
        Assert.Empty(world.Projectiles);
    }

    [Fact]
    public void An_enemy_in_the_line_of_fire_takes_the_shot_and_an_own_unit_holds_it()
    {
        var gun = Weapon(ShotFlight.Instant, ammoType: 1, lineOfFire: true);
        var (world, shooter, target) = Duel(gun, distance: 6);
        var inLine = world.SpawnUnit("ENEMY", 2, FixVec2.CellCenter(13, 10), stats: Standing());
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        var log = Run(world, 3);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == inLine.Id);
        Assert.DoesNotContain(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);

        var (world2, shooter2, target2) = Duel(gun, distance: 6);
        world2.SpawnUnit("OWN", 1, FixVec2.CellCenter(13, 10), stats: Standing());
        world2.Issue(new AttackCommand(1, [shooter2.Id], target2.Id));
        Assert.Empty(Run(world2, 3).OfType<WeaponFired>()); // held: an own unit stands first in the line
    }

    [Fact]
    public void A_ball_flies_at_its_speed_in_position_units_per_tick()
    {
        var (world, shooter, _) = Duel(Weapon(ShotFlight.Straight, speed: 64, ammoType: 12), distance: 6);
        Run(world, 1);
        var ball = Assert.Single(world.Projectiles);
        var start = ball.Position;
        Run(world, 4);
        // 64 units = a quarter cell a tick on the ground (the aim point lies a little lower than the barrel).
        var flown = (ball.Position - start).Length;
        Assert.InRange(flown.ToFloat(), 0.98f, 1.02f);
        Assert.Equal(shooter.Id, ball.ShooterId);
    }

    [Fact]
    public void A_ball_passes_its_own_side_and_hits_the_target_behind()
    {
        var (world, _, target) = Duel(Weapon(ShotFlight.Straight, speed: 64, ammoType: 13), distance: 6, flat: false);
        var own = world.SpawnUnit("OWN", 1, FixVec2.CellCenter(13, 10), stats: Standing());
        var log = Run(world, 40);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
        Assert.Equal(10_000, own.Hp);
    }

    [Fact]
    public void A_miss_flies_on_and_bursts_where_its_lifetime_ends()
    {
        var (world, shooter, target) = Duel(Weapon(ShotFlight.Straight, speed: 64, ammoType: 13, range: 7), distance: 6, flat: false);
        Run(world, 1);
        var ball = Assert.Single(world.Projectiles);
        // Lifetime: range × 4/3 cells at a quarter cell a tick (37 ticks for 7 cells).
        Assert.Equal(37, ball.TicksLeft + 1);
        world.ScriptKillUnit(target.Id); // gone before the ball arrives; nothing else stands in its way
        var log = Run(world, 40);
        Assert.Empty(world.Projectiles);
        var impact = Assert.Single(log.OfType<ProjectileImpact>());
        Assert.True(impact.At.X - shooter.Position.X > Fix.FromInt(6)); // past the aim point
    }

    [Fact]
    public void A_beam_deals_its_damage_in_parts_every_five_ticks()
    {
        var (world, _, target) = Duel(Weapon(ShotFlight.Beam, damage: 100, beamTicks: 20, ammoType: 1, lineOfFire: true, delay: 400));
        var log = Run(world, 25);
        var parts = log.OfType<UnitDamaged>().Where(d => d.UnitId == target.Id).ToList();
        Assert.Equal([20, 20, 20, 20, 20], parts.Select(p => p.Amount));
        Assert.Equal([0, 5, 10, 15, 19], parts.Select(p => p.Tick - parts[0].Tick));
        Assert.Single(log.OfType<BeamEnded>());
    }

    [Fact]
    public void A_beam_breaks_off_when_its_shooter_dies_and_the_rest_is_lost()
    {
        var (world, shooter, target) = Duel(Weapon(ShotFlight.Beam, damage: 100, beamTicks: 20, ammoType: 1, lineOfFire: true));
        Run(world, 8); // two parts dealt
        world.ScriptKillUnit(shooter.Id);
        Run(world, 20);
        Assert.Equal(10_000 - 40, target.Hp);
    }

    [Fact]
    public void An_unguided_rocket_flies_at_its_speed_along_the_barrel_onto_the_aim()
    {
        var (world, _, target) = Duel(Weapon(ShotFlight.Rocket, speed: 40, ammoType: 6), distance: 6, flat: false);
        Run(world, 2);
        var rocket = Assert.Single(world.Projectiles);
        Assert.InRange(rocket.Velocity.Length.ToFloat(), 40 / 256f - 0.002f, 40 / 256f + 0.002f);
        Assert.True(rocket.Velocity.X > Fix.Zero); // the barrel points east, at the target
        var log = Run(world, 120);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
    }

    [Fact]
    public void A_guided_rocket_looks_at_its_target_every_few_ticks()
    {
        var (world, _, target) = Duel(Weapon(ShotFlight.Rocket, speed: 40, ammoType: 6, guidance: 8), distance: 6, flat: false);
        Run(world, 1);
        var rocket = Assert.Single(world.Projectiles);
        Assert.Equal(8, rocket.GuidanceTicks);
        var log = Run(world, 120);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
    }

    [Fact]
    public void A_grenade_arcs_up_and_comes_down_on_its_aim()
    {
        var (world, _, target) = Duel(Weapon(ShotFlight.Grenade, speed: 30, ammoType: 10, pitch: 32), distance: 5, flat: false);
        Run(world, 1);
        var grenade = Assert.Single(world.Projectiles);
        var highest = Fix.Zero;
        var log = new List<SimEvent>();
        for (var i = 0; i < 120 && world.Projectiles.Count > 0; i++)
        {
            highest = Fix.Max(highest, grenade.Height);
            log.AddRange(Run(world, 1));
        }

        Assert.True(highest > Fix.One); // a high arc
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
    }

    [Fact]
    public void An_area_wave_strikes_friend_and_foe_and_spreads_a_quarter_cell_a_tick()
    {
        var shell = Weapon(ShotFlight.Straight, damage: 1000, speed: 128, ammoType: 13, area: 3);
        var (world, _, target) = Duel(shell, distance: 6, flat: false);
        var own = world.SpawnUnit("OWN", 1, FixVec2.CellCenter(16, 12), stats: Standing());
        var log = Run(world, 40);
        var onTarget = Assert.Single(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
        var onOwn = Assert.Single(log.OfType<UnitDamaged>(), d => d.UnitId == own.Id);
        Assert.True(onOwn.Amount < onTarget.Amount); // falls off with the distance
        Assert.True(onOwn.Tick > onTarget.Tick); // the wave reaches it later
    }

    [Fact]
    public void A_sonic_wave_spares_its_own_side()
    {
        var sonic = Weapon(ShotFlight.Sonic, damage: 60, ammoType: 8, area: 5, range: 4);
        var (world, shooter, target) = Duel(sonic, distance: 3, flat: false);
        var own = world.SpawnUnit("OWN", 1, FixVec2.CellCenter(11, 11), stats: Standing());
        var log = Run(world, 30);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
        Assert.DoesNotContain(log.OfType<UnitDamaged>(), d => d.UnitId == own.Id || d.UnitId == shooter.Id);
    }

    [Fact]
    public void Artillery_climbs_waits_hidden_and_dives()
    {
        var gun = Weapon(ShotFlight.Ballistic, damage: 1500, speed: 32, ammoType: 7, area: 4, range: 32, pitch: 60);
        var (world, shooter, target) = Duel(gun, distance: 20, flat: false);
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id)); // idle artillery waits for orders
        var shell = Run(world, 3).OfType<WeaponFired>().Any() ? Assert.Single(world.Projectiles) : null;
        Assert.NotNull(shell);
        var path = shell.Path;
        Assert.Equal(BallisticPath.ClimbHeight + path.FromHeight, path.TopHeight);
        var log = Run(world, path.Duration + 20);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
    }

    [Fact]
    public void Ammunition_research_adds_its_extra_range_for_its_player_only()
    {
        var gun = Weapon(ShotFlight.Instant, ammoType: 4) is var w
            ? new WeaponStats
            {
                Id = w.Id, Range = w.Range, Damage = w.Damage, Flight = w.Flight, AmmoType = 4,
                AmmoUpgrades = [new AmmoUpgrade { Id = "MIS_X2", Damage = 35, PlusRange = 2, RequiredResearch = [5] }],
            }
            : null!;
        var world = World(flat: false);
        var mine = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: Standing(gun));
        var theirs = world.SpawnUnit("A", 2, FixVec2.CellCenter(20, 10), stats: Standing(gun));
        Assert.Equal(Fix.FromInt(8), world.RangeOf(mine, gun));
        world.GrantResearch(1, 5);
        Assert.Equal(Fix.FromInt(10), world.RangeOf(mine, gun));
        Assert.Equal(Fix.FromInt(8), world.RangeOf(theirs, gun));
    }

    [Fact]
    public void A_snapshot_taken_mid_flight_continues_identically()
    {
        var (world, shooter, target) = Duel(Weapon(ShotFlight.Rocket, speed: 40, ammoType: 6, guidance: 4, range: 10), distance: 8, flat: false);
        Run(world, 6);
        Assert.Single(world.Projectiles);
        var json = System.Text.Json.JsonSerializer.Serialize(world.CaptureSnapshot());
        var copy = new SimWorld(new NavGrid(Size, Size), seed: 11) { StatsResolver = type => type == "SHOOTER" ? shooter.Stats : target.Stats };
        copy.ApplySnapshot(System.Text.Json.JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(world.StateHash(), copy.StateHash());
        for (var i = 0; i < 60; i++)
        {
            world.Step();
            copy.Step();
            Assert.Equal(world.StateHash(), copy.StateHash());
        }
    }
}
