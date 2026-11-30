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
        int area = 0, int ammoType = 0, bool lineOfFire = false, int guidance = 0, int pitch = 0, bool flat = false, bool air = false,
        bool interceptable = false, int yawHalfRange = 32768, int projectiles = 1, string? id = null) => new()
    {
        YawHalfRange = yawHalfRange, Projectiles = projectiles,
        Id = id ?? "W" + flight, Range = Fix.FromInt(range), Damage = damage, ShootDelay = delay, Flight = flight, MissileSpeed = speed,
        BeamTicks = beamTicks, AreaRadius = Fix.FromInt(area), AmmoType = ammoType, LineOfFire = lineOfFire, GuidanceTicks = guidance,
        BarrelPitch = pitch, MountHeight = Fix.FromRatio(1, 5), ShieldPiercing = true, FlatRange = flat, CanTargetAir = air,
        Interceptable = interceptable,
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
        var log = new List<SimEvent>();
        (FixVec2 At, Fix Height)? burst = null;
        for (var i = 0; i < 40; i++)
        {
            log.AddRange(Run(world, 1));
            if (burst == null && world.Projectiles.FirstOrDefault(p => p.Phase == SimWorld.WavePhaseOfShots) is { } wave)
                burst = (wave.Position, wave.Height);
        }

        Assert.NotNull(burst);
        var onTarget = Assert.Single(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
        var onOwn = Assert.Single(log.OfType<UnitDamaged>(), d => d.UnitId == own.Id);
        Assert.True(onOwn.Amount < onTarget.Amount); // falls off with the distance
        // The edge moves a quarter cell a tick and strikes a unit on the tick it passes it (the first age with d < age / 4): the ticks
        // between the two strikes are exactly those of their distances from the burst, in space with the height counted twice.
        var (centre, centreHeight) = burst!.Value;
        int Ticks(Unit unit)
        {
            var offset = unit.Position - centre;
            var d = SimWorld.OctagonalDistance(offset.X, offset.Y, (world.HeightOf(unit) - centreHeight) * 2);
            return (d / Fix.FromRatio(1, 4)).FloorToInt() + 1;
        }

        Assert.InRange(onOwn.Tick - onTarget.Tick, 7, 9); // two cells at a quarter cell a tick: 8 ticks, one more or less as the burst point and the octagonal distance fall
        Assert.Equal(Ticks(own) - Ticks(target), onOwn.Tick - onTarget.Tick);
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
        Assert.True(path.WaitTicks > 0);
        var log = new List<SimEvent>();
        int hidden = 0, diving = 0;
        for (var i = 0; i < path.Duration + 20 && !world.Projectiles.Any(p => p.Phase == SimWorld.WavePhaseOfShots); i++)
        {
            log.AddRange(Run(world, 1));
            if (shell.Phase == SimWorld.WavePhaseOfShots)
                break; // burst: the wave is next
            // The wait at the top is hidden (not drawn, not interceptable), and the dive before the impact is not.
            Assert.Equal(shell.Age > path.ClimbTicks && shell.Age <= path.ClimbTicks + path.WaitTicks, path.IsHidden(shell.Age));
            if (path.IsHidden(shell.Age))
            {
                hidden++;
                Assert.Equal(path.TopHeight, shell.Height);
            }
            else if (path.IsDiving(shell.Age))
                diving++;
        }

        Assert.Equal(path.WaitTicks, hidden);
        Assert.True(diving > 0, "no tick of the dive before the impact");
        log.AddRange(Run(world, 40));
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

    // ---------------------------------------------------------------- helpers for the cases below

    /// <summary>A unit that walks (the default 2 cells a second), so that a beam's or a rocket's target can move.</summary>
    private static UnitStats Walker(params WeaponStats[] weapons) => new()
    {
        MaxHp = 10_000, Weapons = weapons, BodyTop = Fix.FromRatio(1, 4), SightRadius = 30, AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))],
    };

    /// <summary>An aircraft hovering in the cruising band (band 4: three quarter cells over the ground).</summary>
    private static UnitStats Aircraft(params WeaponStats[] weapons) => new()
    {
        MaxHp = 10_000, Movement = MovementClass.Air, Weapons = weapons, SightRadius = 30,
        AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))],
    };

    /// <summary>A world whose ground follows <paramref name="height"/> (cells at a vertex).</summary>
    private static SimWorld Hilly(Func<int, int, double> height)
    {
        var world = new SimWorld(new NavGrid(Size, Size), seed: 11);
        var heights = new int[(Size + 1) * (Size + 1)];
        for (var y = 0; y <= Size; y++)
        {
            for (var x = 0; x <= Size; x++)
                heights[y * (Size + 1) + x] = (int)System.Math.Round(height(x, y) * 256);
        }

        world.Heights = new TerrainHeights(Size + 1, Size + 1, heights);
        return world;
    }

    /// <summary>A ridge 2 cells high along y at x = 15, its sides one cell down per cell (from x = 13 to 17).</summary>
    private static double Ridge(int x, int y) => System.Math.Max(0, 2 - System.Math.Abs(x - 15));

    /// <summary>
    /// A copy of the world through a snapshot written and read as JSON (a save), with <paramref name="edit"/> applied to the
    /// snapshot first; the copy has <paramref name="heights"/> or the world's own, and takes its rules from
    /// <paramref name="resolver"/> or, without one, from the types of the world's units.
    /// </summary>
    private static SimWorld Copy(SimWorld world, Action<WorldSnapshot>? edit = null, TerrainHeights? heights = null, Func<string, UnitStats>? resolver = null)
    {
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<WorldSnapshot>(System.Text.Json.JsonSerializer.Serialize(world.CaptureSnapshot()))!;
        edit?.Invoke(snapshot);
        var stats = world.Units.GroupBy(u => u.TypeId).ToDictionary(g => g.Key, g => g.First().Stats);
        var copy = new SimWorld(new NavGrid(Size, Size), seed: 11) { StatsResolver = resolver ?? (type => stats[type]), Heights = heights ?? world.Heights };
        copy.ApplySnapshot(snapshot);
        return copy;
    }

    private static void AssertContinuesIdentically(SimWorld world, SimWorld copy, int ticks)
    {
        Assert.Equal(world.StateHash(), copy.StateHash());
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            copy.Step();
            Assert.Equal(world.StateHash(), copy.StateHash());
        }
    }

    /// <summary>A building (a tower) that carries <paramref name="weapons"/>, as <see cref="Standing"/> otherwise.</summary>
    private static UnitStats Tower(params WeaponStats[] weapons) => new()
    {
        MaxHp = 10_000, Speed = Fix.Zero, Weapons = weapons, Structure = new StructureStats(), BodyTop = Fix.FromRatio(1, 4), SightRadius = 30,
        AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))],
    };

    /// <summary>
    /// A tower "TOWER # W1" (carrying <paramref name="first"/>) whose hard point can be refitted to "W2" (<paramref name="second"/>) at
    /// player 1's cost of 150: under an upgrade copula (the hard point is unarmed until it is done, 20 ticks) or, without one, at
    /// once; and an enemy unit four cells east. The resolver returns one stats object per type, like the game's rules.
    /// </summary>
    private static (SimWorld World, Unit Tower, Unit Target, Func<string, UnitStats> Resolve) RefitDuel(WeaponStats first, WeaponStats second, bool copula)
    {
        var parts = new Dictionary<string, PartInfo>
        {
            ["TOWER"] = new PartInfo { Id = "TOWER", Line = ["TOWER"], Slots = [0x30], SmallCopula = copula ? "COP1" : null },
            ["COP1"] = new PartInfo { Id = "COP1", Line = ["COP1"], PlugType = 0x10 },
            ["W1"] = new PartInfo { Id = "W1", Line = ["W1", "W2"], Cost = 200, BuildTicks = 20, PlugType = 0x830, IsWeapon = true },
            ["W2"] = new PartInfo { Id = "W2", Line = ["W1", "W2"], Cost = 300, BuildTicks = 20, PlugType = 0x830, IsWeapon = true },
        };
        var cache = new Dictionary<string, UnitStats>();
        UnitStats Resolve(string type) => cache.TryGetValue(type, out var stats) ? stats : cache[type] = type switch
        {
            "TOWER # W1" => Tower(first),
            "TOWER # W2" => Tower(second),
            "TOWER # COP1" => Tower(),
            _ => Standing(),
        };
        var world = World();
        world.StatsResolver = Resolve;
        world.PartResolver = id => parts.GetValueOrDefault(id);
        var tower = world.SpawnStructure("TOWER # W1", 1, (10, 10), 0, Resolve("TOWER # W1"), [(10, 10)]);
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(14, 10), stats: Resolve("TARGET"));
        world.SetMoney(1, 1000);
        return (world, tower, target, Resolve);
    }

    // ---------------------------------------------------------------- bombs, aircraft, allies

    [Fact]
    public void A_bomb_falls_and_bursts_into_an_area_that_strikes_friend_and_foe()
    {
        var (world, shooter, target) = Duel(Weapon(ShotFlight.Bomb, damage: 400, speed: 16, area: 3, ammoType: 11, flat: true), distance: 2);
        var log = Run(world, 1);
        var bomb = Assert.Single(world.Projectiles);
        Assert.Equal(ShotFlight.Bomb, bomb.Flight);
        var height = bomb.Height;
        log.AddRange(Run(world, 1));
        Assert.True(bomb.Height < height); // it falls
        Assert.Equal(shooter.Position, bomb.Position); // straight down from the barrel
        log.AddRange(Run(world, 40));
        Assert.Empty(world.Projectiles); // the wave has spread to its radius
        var impact = Assert.Single(log.OfType<ProjectileImpact>());
        Assert.Equal(0, impact.TargetId); // an area hit, not a direct one
        var onTarget = Assert.Single(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
        var onShooter = Assert.Single(log.OfType<UnitDamaged>(), d => d.UnitId == shooter.Id);
        Assert.InRange(onTarget.Amount, 1, 399);
        Assert.True(onShooter.Amount > onTarget.Amount); // the burst is under its own barrel
    }

    [Fact]
    public void Units_moving_through_a_wave_are_each_struck_once()
    {
        // Walkers at 0.2 cell a tick heading for the burst meet the edge (0.25 a tick) at 0.45 a tick: a band of the wave's width
        // lets some of them through between two ticks, where a unit is struck once when the edge has reached it.
        var world = World();
        var bomb = Weapon(ShotFlight.Bomb, damage: 400, speed: 16, area: 16, ammoType: 11, flat: true);
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(bomb));
        world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(13, 10), stats: Standing()); // in reach of the bomb
        var fast = new UnitStats
        {
            MaxHp = 10_000, Speed = Fix.FromInt(4), BodyTop = Fix.FromRatio(1, 4), SightRadius = 30,
            AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))],
        };
        var walkers = new List<Unit>();
        for (var x = 4; x <= 14; x += 2)
        {
            var walker = world.SpawnUnit("WALKER", 2, FixVec2.CellCenter(x, 25), stats: fast);
            world.Issue(new MoveCommand(2, [walker.Id], x, 12));
            walkers.Add(walker);
        }

        var log = Run(world, 120);
        Assert.Contains(log.OfType<WeaponFired>(), f => f.UnitId == shooter.Id);
        foreach (var walker in walkers)
            Assert.Single(log.OfType<UnitDamaged>(), d => d.UnitId == walker.Id);
    }

    [Fact]
    public void Range_to_an_aircraft_is_measured_in_space_at_its_height()
    {
        var laser = Weapon(ShotFlight.Beam, ammoType: 1, range: 6, air: true);
        var world = World();
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(laser));
        // Over band 4 (3/4 cell) and its aim point 1/10 above: 0.65 above the barrel, which adds half of it to the distance.
        var inRange = world.SpawnUnit("PLANE1", 2, new FixVec2(shooter.Position.X + Fix.FromRatio(11, 2), shooter.Position.Y), stats: Aircraft());
        var outOfRange = world.SpawnUnit("PLANE2", 2, new FixVec2(shooter.Position.X + Fix.FromRatio(57, 10), shooter.Position.Y), stats: Aircraft());
        Assert.True(world.InWeaponRange(shooter, laser, inRange)); // 5.5 + 0.325
        Assert.False(world.InWeaponRange(shooter, laser, outOfRange)); // 5.7 + 0.325: in reach on the ground (5.7 + 0.5), in space beyond 6

        // An aircraft as the shooter: its barrel is 0.75 + 0.2 above the ground.
        var bomber = world.SpawnUnit("BOMBER", 1, FixVec2.CellCenter(20, 20), stats: Aircraft(laser));
        var low = world.SpawnUnit("GROUND1", 2, new FixVec2(bomber.Position.X + Fix.FromRatio(11, 2), bomber.Position.Y), stats: Standing());
        var farther = world.SpawnUnit("GROUND2", 2, new FixVec2(bomber.Position.X + Fix.FromRatio(57, 10), bomber.Position.Y), stats: Standing());
        Assert.True(world.InWeaponRange(bomber, laser, low)); // 5.5 + 0.425
        Assert.False(world.InWeaponRange(bomber, laser, farther)); // 5.7 + 0.425
    }

    [Fact]
    public void An_anti_air_rocket_meets_an_aircraft_at_its_height()
    {
        var world = World();
        var rocket = Weapon(ShotFlight.Rocket, speed: 40, ammoType: 6, guidance: 4, range: 8, air: true);
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(rocket));
        var plane = world.SpawnUnit("PLANE", 2, FixVec2.CellCenter(14, 10), stats: Aircraft());
        Assert.True(plane.IsAirborne);
        Assert.Equal(Fix.FromRatio(3, 4), world.HeightOf(plane));
        var highest = Fix.Zero;
        var log = new List<SimEvent>();
        for (var i = 0; i < 150; i++)
        {
            log.AddRange(Run(world, 1));
            foreach (var projectile in world.Projectiles)
                highest = Fix.Max(highest, projectile.Height);
        }

        Assert.True(highest > Fix.Half); // it climbed to the aircraft's height
        var impact = Assert.Single(log.OfType<ProjectileImpact>(), i => i.TargetId == plane.Id);
        Assert.Equal(shooter.Id, log.OfType<WeaponFired>().Single().UnitId);
        Assert.InRange(impact.Height.ToFloat(), 0f, 1f);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == plane.Id);
    }

    [Fact]
    public void A_ball_in_flight_hits_an_ally_that_stands_in_its_way()
    {
        var (world, _, target) = Duel(Weapon(ShotFlight.Straight, speed: 64, ammoType: 13), distance: 6, flat: false);
        var ally = world.SpawnUnit("ALLY", 3, FixVec2.CellCenter(13, 10), stats: Standing());
        world.Issue(new RequestAllianceCommand(1, 3));
        world.Issue(new AnswerAllianceCommand(3, 1, Accept: true));
        var log = Run(world, 40);
        Assert.True(world.AreAllied(1, 3));
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == ally.Id); // an ally is not the shooter's own side: the ball does not pass it
        Assert.DoesNotContain(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
    }

    [Fact]
    public void A_bullet_fired_at_a_point_hits_the_object_at_the_point_own_units_too()
    {
        var gun = Weapon(ShotFlight.Instant, ammoType: 4, lineOfFire: true);
        var world = World();
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(gun));
        var own = world.SpawnUnit("OWN", 1, FixVec2.CellCenter(14, 10), stats: Standing());
        world.Issue(new FireAtPointCommand(1, [shooter.Id], 14, 10));
        var log = Run(world, 20);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == own.Id);
        Assert.Empty(world.Projectiles);
    }

    [Fact]
    public void A_bullet_fired_at_a_point_hits_the_unit_first_in_the_line()
    {
        var gun = Weapon(ShotFlight.Instant, ammoType: 4, lineOfFire: true);
        var world = World();
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(gun));
        var inLine = world.SpawnUnit("FIRST", 2, FixVec2.CellCenter(12, 10), stats: Standing());
        var atPoint = world.SpawnUnit("SECOND", 2, FixVec2.CellCenter(14, 10), stats: Standing());
        world.Issue(new FireAtPointCommand(1, [shooter.Id], 14, 10));
        var log = Run(world, 20);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == inLine.Id);
        Assert.DoesNotContain(log.OfType<UnitDamaged>(), d => d.UnitId == atPoint.Id);
        var impact = Assert.Single(log.OfType<ProjectileImpact>());
        Assert.Equal(inLine.Position, impact.At); // where the first unit is struck, not the point beyond it
    }

    [Fact]
    public void A_neutral_unit_first_in_the_line_holds_fire()
    {
        var (world, shooter, target) = Duel(Weapon(ShotFlight.Instant, ammoType: 1, lineOfFire: true), distance: 6);
        world.SpawnUnit("NEUTRAL", SimWorld.NeutralOwner, FixVec2.CellCenter(13, 10), stats: Standing());
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        Assert.Empty(Run(world, 5).OfType<WeaponFired>());
    }

    // ---------------------------------------------------------------- hills, beams, guidance

    [Theory]
    [InlineData(ShotFlight.Rocket, 6, 40)]
    [InlineData(ShotFlight.Grenade, 10, 30)]
    public void A_hill_stops_a_rocket_and_a_grenade_before_the_target(ShotFlight flight, int ammoType, int speed)
    {
        var world = Hilly(Ridge);
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(Weapon(flight, speed: speed, ammoType: ammoType, range: 12)));
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(20, 10), stats: Standing());
        var log = Run(world, 200);
        Assert.Contains(log.OfType<WeaponFired>(), f => f.UnitId == shooter.Id);
        Assert.DoesNotContain(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
        var impact = Assert.Single(log.OfType<ProjectileImpact>());
        Assert.Equal(0, impact.TargetId);
        Assert.InRange(impact.At.X.ToFloat(), 11f, 17.5f); // on the ground before the ridge's far foot
    }

    [Fact]
    public void A_beam_breaks_off_when_its_target_walks_out_of_range_and_the_rest_is_lost()
    {
        var world = World();
        var laser = Weapon(ShotFlight.Beam, damage: 100, beamTicks: 40, ammoType: 1, lineOfFire: true, range: 8);
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(laser));
        var walker = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(17, 10), stats: Walker());
        world.Issue(new AttackCommand(1, [shooter.Id], walker.Id));
        var log = Run(world, 2);
        Assert.NotEmpty(log.OfType<WeaponFired>());
        world.Issue(new MoveCommand(2, [walker.Id], 30, 10));
        log.AddRange(Run(world, 80));
        Assert.Single(log.OfType<BeamEnded>());
        var dealt = 10_000 - walker.Hp;
        Assert.InRange(dealt, 10, 99); // some parts, never the whole damage: the break loses the rest
    }

    [Fact]
    public void A_beam_holds_on_a_target_just_past_its_range_and_ends_half_a_cell_beyond()
    {
        // No order: the tower (a building, which does not close in on its own) picked the target itself and drops it (no target at all)
        // once it stands past the nominal range. That is no other target: the beam holds up to half a cell beyond the range (PAR.md,
        // "Projectile flight", "Beams").
        var world = World();
        var laser = Weapon(ShotFlight.Beam, damage: 400, beamTicks: 400, ammoType: 1, lineOfFire: true, range: 8);
        var shooter = world.SpawnStructure("SHOOTER", 1, (10, 10), 0, Tower(laser), [(10, 10)]);
        var walker = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(17, 10), stats: Walker());
        var log = new List<SimEvent>();
        for (var i = 0; i < 20 && !log.OfType<WeaponFired>().Any(); i++)
            log.AddRange(Run(world, 1));
        Assert.Single(log.OfType<WeaponFired>());

        world.Issue(new MoveCommand(2, [walker.Id], 18, 10));
        log.AddRange(Run(world, 30));
        var range = world.RangeOf(shooter, laser);
        var (aim, height) = world.AimPointOf(shooter.Position, walker);
        var distance = world.WeaponDistance(shooter, laser, walker, aim, height);
        Assert.True(distance > range && distance <= range + Fix.FromRatio(1, 4), $"distance {distance.ToFloat()}");
        Assert.Equal(0, shooter.TargetId); // past the nominal range: the shooter has no target
        var hp = walker.Hp;
        log.AddRange(Run(world, 20));
        Assert.Empty(log.OfType<BeamEnded>());
        Assert.Single(world.Projectiles);
        Assert.True(walker.Hp < hp, "no parts dealt past the nominal range");

        world.Issue(new MoveCommand(2, [walker.Id], 19, 10));
        log.AddRange(Run(world, 30));
        (aim, height) = world.AimPointOf(shooter.Position, walker);
        Assert.True(world.WeaponDistance(shooter, laser, walker, aim, height) > range + Fix.Half);
        Assert.Single(log.OfType<BeamEnded>());
        Assert.Empty(world.Projectiles);
        Assert.InRange(10_000 - walker.Hp, 10, 399); // broken off: never the whole damage
    }

    [Fact]
    public void A_beam_holds_when_a_unit_moves_into_its_line()
    {
        // The line is traced when the beam is fired, not again during it: an own unit that walks into it afterwards takes nothing, and
        // the target keeps taking the parts, though the shooter (which would hold a new shot) has no target meanwhile.
        // A tower: a unit would take the target as an attack order (SimWorld.AutoEngage), which keeps it as the target in any case.
        var world = World();
        var laser = Weapon(ShotFlight.Beam, damage: 100, beamTicks: 80, ammoType: 1, lineOfFire: true);
        var shooter = world.SpawnStructure("SHOOTER", 1, (10, 10), 0, Tower(laser), [(10, 10)]);
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(16, 10), stats: Standing());
        var own = world.SpawnUnit("OWN", 1, FixVec2.CellCenter(13, 12), stats: Walker());
        var log = new List<SimEvent>();
        for (var i = 0; i < 20 && !log.OfType<WeaponFired>().Any(); i++)
            log.AddRange(Run(world, 1));
        Assert.Single(log.OfType<WeaponFired>());

        world.Issue(new MoveCommand(1, [own.Id], 13, 10));
        log.AddRange(Run(world, 30));
        Assert.Equal((13, 10), own.Position.Cell);
        Assert.Equal(0, shooter.TargetId); // an own unit first in the line: the shooter has no target
        Assert.Empty(log.OfType<BeamEnded>());
        Assert.Single(world.Projectiles);

        log.AddRange(Run(world, 80));
        Assert.Single(log.OfType<BeamEnded>());
        Assert.Equal(10_000 - 100, target.Hp); // the whole damage: the beam ran its time
        Assert.Equal(10_000, own.Hp);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_beam_breaks_off_when_its_shooter_is_refitted_and_the_rest_is_lost(bool copula)
    {
        // Without a copula the new weapon is fitted at once: the tower then carries another weapon than the beam was fired from.
        // Under a copula the hard point is unarmed first (its new weapon comes after 20 ticks, later than this test looks). The new
        // weapon reaches the target and has the beam's id and so its cooldown: it is the object that breaks the beam off, not the range.
        var beam = Weapon(ShotFlight.Beam, damage: 100, beamTicks: 40, ammoType: 1, lineOfFire: true);
        var spare = Weapon(ShotFlight.Beam, damage: 100, beamTicks: 40, ammoType: 1, lineOfFire: true);
        var (world, tower, target, _) = RefitDuel(beam, spare, copula);
        var log = new List<SimEvent>();
        for (var i = 0; i < 60 && target.Hp > 10_000 - 40; i++)
            log.AddRange(Run(world, 1)); // until two parts are dealt
        Assert.Equal(10_000 - 40, target.Hp);
        Assert.Single(world.Projectiles);
        world.Issue(new ChangeWeaponCommand(1, tower.Id, 0, "W2"));
        log.AddRange(Run(world, 15));
        Assert.Equal(copula ? "TOWER # COP1" : "TOWER # W2", tower.TypeId);
        Assert.Equal(850, world.Player(1).Money);
        Assert.Single(log.OfType<BeamEnded>());
        Assert.Empty(world.Projectiles);
        Assert.Equal(10_000 - 40, target.Hp); // the parts after the refit are lost
    }

    [Fact]
    public void A_beam_breaks_off_when_the_aim_is_lost_and_the_rest_is_lost()
    {
        // A hull-mounted weapon with a narrow traverse on a building (which cannot turn, as a vehicle turns its hull to bring its
        // guns to bear): the target walks sideways out of the traverse while it is still in range.
        var world = World();
        var laser = Weapon(ShotFlight.Beam, damage: 100, beamTicks: 80, ammoType: 1, lineOfFire: true, range: 12, yawHalfRange: 2048);
        var shooter = world.SpawnStructure("SHOOTER", 1, (10, 10), 0, Tower(laser), [(10, 10)]);
        var walker = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(16, 10), stats: Walker());
        var log = new List<SimEvent>();
        for (var i = 0; i < 20 && !log.OfType<WeaponFired>().Any(); i++)
            log.AddRange(Run(world, 1));
        var fired = Assert.Single(log.OfType<WeaponFired>());
        world.Issue(new MoveCommand(2, [walker.Id], 16, 13));
        log.AddRange(Run(world, 100));
        var ended = Assert.Single(log.OfType<BeamEnded>());
        Assert.True(ended.Tick - fired.Tick < 80, "the beam ran its whole time"); // broken off, not run out
        Assert.True(world.InWeaponRange(shooter, laser, walker)); // still within reach: it was the aim that broke it
        Assert.Equal(13, walker.Position.Cell.Y);
        Assert.InRange(10_000 - walker.Hp, 5, 99); // some parts, never the whole damage
    }

    [Fact]
    public void A_beam_breaks_off_when_its_shooter_is_disabled_and_the_rest_is_lost()
    {
        var (world, shooter, target) = Duel(Weapon(ShotFlight.Beam, damage: 100, beamTicks: 80, ammoType: 1, lineOfFire: true));
        Run(world, 8); // two parts dealt
        Assert.Single(world.Projectiles);
        // An ion hit adds ten times its damage to the electronics: above the unit's resistance it is disabled.
        var ion = new WeaponStats
        {
            Id = "ION", Range = Fix.FromInt(8), Damage = 100, ShootDelay = 400, Flight = ShotFlight.Instant, AmmoType = 4, Energy = true,
            Effect = WeaponEffect.Disable, ShieldPiercing = true, MountHeight = Fix.FromRatio(1, 5),
        };
        var gun = world.SpawnUnit("ION", 2, FixVec2.CellCenter(10, 14), stats: Standing(ion));
        world.Issue(new AttackCommand(2, [gun.Id], shooter.Id));
        var log = Run(world, 40);
        Assert.True(shooter.IsDisabled);
        Assert.Single(log.OfType<BeamEnded>()); // broken off: 48 ticks have passed of its 80
        Assert.Empty(world.Projectiles);
        Assert.InRange(10_000 - target.Hp, 10, 99); // some parts (5 each), never the whole damage
    }

    [Fact]
    public void A_beam_breaks_off_when_its_shooter_loses_power_and_the_rest_is_lost()
    {
        var laser = Weapon(ShotFlight.Beam, damage: 100, beamTicks: 80, ammoType: 1, lineOfFire: true);
        var world = World();
        var plant = new UnitStats
        {
            MaxHp = 2400, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.PowerPlant, PowerProduced = 200, PowerRange = 10, ConnectRange = 10 },
        };
        var tower = new UnitStats
        {
            MaxHp = 10_000, Speed = Fix.Zero, Weapons = [laser], Structure = new StructureStats { PowerNeeded = 20 }, BodyTop = Fix.FromRatio(1, 4), SightRadius = 30,
            AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))],
        };
        world.SpawnStructure("PLANT", 1, (10, 13), 0, plant, [(10, 13)]);
        var shooter = world.SpawnStructure("TOWER", 1, (10, 10), 0, tower, [(10, 10)]);
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(14, 10), stats: Standing());
        var log = new List<SimEvent>();
        for (var i = 0; i < 400 && !(shooter.HasPower && world.Projectiles.Count > 0); i++)
            log.AddRange(Run(world, 1)); // powered, and the beam is on its way
        Assert.True(shooter.HasPower);
        Assert.Single(world.Projectiles);
        log.AddRange(Run(world, 8));
        world.Issue(new SetPowerCommand(1, shooter.Id, false));
        log.AddRange(Run(world, 20));
        Assert.False(shooter.HasPower);
        Assert.Single(log.OfType<BeamEnded>());
        Assert.Empty(world.Projectiles);
        Assert.InRange(10_000 - target.Hp, 10, 99); // some parts (5 each), never the whole damage
    }

    [Fact]
    public void A_beam_goes_out_when_its_target_dies_before_it_ends()
    {
        var (world, _, target) = Duel(Weapon(ShotFlight.Beam, damage: 100, beamTicks: 80, ammoType: 1, lineOfFire: true));
        Run(world, 8); // two parts dealt
        Assert.Single(world.Projectiles);
        world.ScriptKillUnit(target.Id);
        var log = Run(world, 3);
        Assert.Single(log.OfType<BeamEnded>());
        Assert.Empty(world.Projectiles);
    }

    private static List<int> TargetChanges(int guidance)
    {
        var world = World(flat: false);
        var rocket = Weapon(ShotFlight.Rocket, speed: 40, ammoType: 6, guidance: guidance, range: 12);
        world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(rocket));
        var walker = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(18, 10), stats: Walker());
        Run(world, 1);
        var shot = Assert.Single(world.Projectiles);
        world.Issue(new MoveCommand(2, [walker.Id], 18, 30));
        var changes = new List<int>();
        var last = shot.Target;
        for (var i = 0; i < 40 && world.Projectiles.Count > 0; i++)
        {
            world.Step();
            if (shot.Target != last)
            {
                changes.Add(shot.Age);
                last = shot.Target;
            }
        }

        return changes;
    }

    [Fact]
    public void A_guided_rocket_takes_its_targets_point_again_only_at_its_looks()
    {
        var slow = TargetChanges(8);
        var quick = TargetChanges(1);
        Assert.NotEmpty(slow);
        Assert.True(quick.Count > slow.Count, $"{quick.Count} looks of 1 against {slow.Count} of 8");
        for (var i = 1; i < slow.Count; i++)
            Assert.True(slow[i] - slow[i - 1] >= 8, $"changes at {string.Join(",", slow)}");
    }

    [Fact]
    public void Research_switches_a_rockets_guidance_through_its_ammunition()
    {
        var rocket = new WeaponStats
        {
            Id = "ROCKETS", Range = Fix.FromInt(10), Damage = 30, ShootDelay = 20, Flight = ShotFlight.Rocket, MissileSpeed = 40, AmmoType = 6,
            MountHeight = Fix.FromRatio(1, 5), ShieldPiercing = true,
            AmmoUpgrades = [new AmmoUpgrade { Id = "MIS_R2", Damage = 30, GuidanceTicks = 1, RequiredResearch = [7] }],
        };
        var world = World(flat: false);
        world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(rocket));
        world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(15, 10), stats: Standing());
        Run(world, 1);
        var first = Assert.Single(world.Projectiles);
        Assert.Equal(0, first.GuidanceTicks);
        world.GrantResearch(1, 7);
        Run(world, 40);
        var second = world.Projectiles.Concat([first]).OrderByDescending(p => p.Id).First();
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(1, second.GuidanceTicks);
        Assert.Equal(0, first.GuidanceTicks); // the shot in the air keeps what it was launched with
    }

    [Fact]
    public void A_rocket_flies_on_to_the_last_point_when_its_target_dies()
    {
        foreach (var guidance in new[] { 0, 1 })
        {
            var (world, _, target) = Duel(Weapon(ShotFlight.Rocket, speed: 40, ammoType: 6, guidance: guidance, range: 10), distance: 6, flat: false);
            Run(world, 2);
            var rocket = Assert.Single(world.Projectiles);
            var point = rocket.Target;
            world.ScriptKillUnit(target.Id);
            var log = Run(world, 200);
            Assert.Empty(world.Projectiles);
            Assert.Equal(point, rocket.Target); // never a new point
            Assert.Equal(0, log.OfType<ProjectileImpact>().Single().TargetId); // it burst on the ground, nothing struck
            Assert.DoesNotContain(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
        }
    }

    [Fact]
    public void A_ballistic_shell_is_intercepted_only_in_its_dive()
    {
        var gun = Weapon(ShotFlight.Ballistic, damage: 1500, speed: 32, ammoType: 7, area: 4, range: 32, pitch: 60, interceptable: true);
        var sdi = new WeaponStats
        {
            Id = "SDI", Range = Fix.FromInt(25), Damage = 40, ShootDelay = 20, MagazineSize = 1, ReloadDelay = 10, Regenerates = true,
            AntiMissile = true, CanTargetAir = true,
        };
        var (world, shooter, target) = Duel(gun, distance: 20, flat: false);
        world.SpawnUnit("SDI", 2, FixVec2.CellCenter(12, 12), stats: Standing(sdi)); // within reach of the climb from the start
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        var log = Run(world, 3);
        var shell = Assert.Single(world.Projectiles);
        var path = shell.Path;
        Assert.True(path.ClimbTicks > 0 && path.WaitTicks > 0);
        log.AddRange(Run(world, path.Duration + 20));
        var fired = log.OfType<WeaponFired>().First();
        var intercepted = Assert.Single(log.OfType<MissileIntercepted>());
        Assert.True(intercepted.Tick - fired.Tick > path.ClimbTicks + path.WaitTicks, $"{intercepted.Tick - fired.Tick} ticks after launch");
        Assert.DoesNotContain(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
    }

    [Fact]
    public void A_shot_leaving_the_map_is_removed_without_a_burst()
    {
        var world = World(flat: false);
        var ball = Weapon(ShotFlight.Straight, speed: 64, ammoType: 13, range: 8);
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(35, 10), stats: Standing(ball));
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(38, 10), stats: Standing());
        var log = Run(world, 1);
        var flying = Assert.Single(world.Projectiles);
        world.ScriptKillUnit(target.Id); // nothing to stop it
        log.AddRange(Run(world, 60));
        Assert.Empty(world.Projectiles);
        Assert.True(flying.TicksLeft > 0); // removed at the edge, not by its lifetime
        Assert.Empty(log.OfType<ProjectileImpact>());
        Assert.True(shooter.IsAlive);
    }

    // ---------------------------------------------------------------- attack orders and the line

    [Fact]
    public void An_attack_order_stays_while_a_unit_of_its_own_stands_in_the_line()
    {
        // No way leads closer (a wall of blocked cells), the target is in range, but an own unit stands in the line: the unit does
        // not give up, as it does when the terrain hides the target.
        var world = Hilly((_, _) => 0);
        for (var y = 0; y < Size; y++)
            world.Nav.SetTerrainCost(14, y, NavGrid.Blocked);
        var laser = Weapon(ShotFlight.Beam, ammoType: 1, lineOfFire: true, range: 6);
        var attacker = world.SpawnUnit("ATTACKER", 1, FixVec2.CellCenter(13, 10), stats: Walker(laser));
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(17, 10), stats: Standing());
        world.SpawnUnit("OWN", 1, FixVec2.CellCenter(15, 10), stats: Standing());
        world.Issue(new AttackCommand(1, [attacker.Id], target.Id));
        var log = new List<SimEvent>();
        for (var i = 0; i < 20 * SimWorld.TicksPerSecond; i++)
        {
            log.AddRange(Run(world, 1));
            Assert.Equal(UnitOrder.Attack, attacker.Order);
        }

        Assert.DoesNotContain(log.OfType<WeaponFired>(), f => f.UnitId == attacker.Id);
    }

    [Fact]
    public void An_attack_order_is_given_up_when_a_building_of_its_own_side_stands_first_in_the_line()
    {
        // The same wall of blocked cells and target in range as above; a building, unlike a unit, never moves out of the line.
        var world = Hilly((_, _) => 0);
        for (var y = 0; y < Size; y++)
            world.Nav.SetTerrainCost(14, y, NavGrid.Blocked);
        var laser = Weapon(ShotFlight.Beam, ammoType: 1, lineOfFire: true, range: 6);
        var attacker = world.SpawnUnit("ATTACKER", 1, FixVec2.CellCenter(13, 10), stats: Walker(laser));
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(17, 10), stats: Standing());
        var wall = new UnitStats { MaxHp = 1000, Speed = Fix.Zero, Structure = new StructureStats(), BodyTop = Fix.One };
        world.SpawnStructure("WALL", 1, (15, 10), 0, wall, [(15, 10)]);
        world.Issue(new AttackCommand(1, [attacker.Id], target.Id));
        var log = Run(world, 5); // it gives up at its first look for a way; its script may take the enemy up again later
        Assert.Equal(UnitOrder.Idle, attacker.Order);
        Assert.DoesNotContain(log.OfType<WeaponFired>(), f => f.UnitId == attacker.Id);
    }

    [Fact]
    public void A_building_in_the_line_is_known_right_after_a_snapshot_is_restored()
    {
        var gun = Weapon(ShotFlight.Instant, ammoType: 1, lineOfFire: true);
        var world = World();
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(gun));
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(16, 10), stats: Standing());
        var wall = new UnitStats { MaxHp = 1000, Speed = Fix.Zero, Structure = new StructureStats(), BodyTop = Fix.One };
        world.SpawnStructure("WALL", 2, (13, 10), 0, wall, [(13, 10)]);
        Run(world, 1);
        Assert.False(world.HasLineOfFire(shooter, gun, target));
        var copy = Copy(world);
        Assert.False(copy.HasLineOfFire(copy.Find(shooter.Id)!, gun, copy.Find(target.Id)!)); // before any step
    }

    // ---------------------------------------------------------------- snapshots

    [Fact]
    public void A_snapshot_taken_mid_beam_continues_identically()
    {
        // Two slots carry a weapon of the same id: the first cannot reach the target, so the beam is fired from the second. Every
        // call of the resolver gives new, equal objects, as a game loaded from a save does.
        static WeaponStats Laser(int range) => Weapon(ShotFlight.Beam, damage: 100, beamTicks: 40, ammoType: 1, lineOfFire: true, range: range);
        static UnitStats Resolve(string type) => type == "SHOOTER" ? Standing(Laser(1), Laser(8)) : Standing();
        var world = World(flat: false);
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Resolve("SHOOTER"));
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(14, 10), stats: Resolve("TARGET"));
        Run(world, 8);
        var beam = Assert.Single(world.Projectiles);
        Assert.Equal(1, beam.WeaponIndex);
        var copy = Copy(world, resolver: Resolve);
        // The beam holds the very weapon its shooter carries in the slot it was fired from (not the first of that id), so that it
        // is not taken for a refitted one and broken off.
        var restored = Assert.Single(copy.Projectiles);
        Assert.Same(copy.Find(shooter.Id)!.Weapons[1].Stats, restored.Weapon);
        Assert.NotSame(copy.Find(shooter.Id)!.Weapons[0].Stats, restored.Weapon);
        Assert.NotSame(shooter.Weapons[1].Stats, restored.Weapon);
        AssertContinuesIdentically(world, copy, 60);
        Assert.Equal(world.Find(target.Id)!.Hp, copy.Find(target.Id)!.Hp);
        Assert.True(copy.Find(target.Id)!.Hp < 10_000);
    }

    [Fact]
    public void A_snapshot_taken_after_a_refit_with_a_shot_in_flight_continues_identically()
    {
        // The ball was fired by the weapon the tower no longer carries: it flies on, and a restored one is found by the type the
        // shooter had when it fired.
        var ball = Weapon(ShotFlight.Straight, damage: 200, speed: 16, ammoType: 13);
        var spare = Weapon(ShotFlight.Instant, ammoType: 1, lineOfFire: true, range: 1);
        var (world, tower, target, resolve) = RefitDuel(ball, spare, copula: false);
        Run(world, 4);
        var shot = Assert.Single(world.Projectiles);
        world.Issue(new ChangeWeaponCommand(1, tower.Id, 0, "W2"));
        Run(world, 3);
        Assert.Equal("TOWER # W2", tower.TypeId);
        Assert.Same(shot, Assert.Single(world.Projectiles)); // still in the air
        var copy = Copy(world, resolver: resolve);
        Assert.Equal(ball.Id, Assert.Single(copy.Projectiles).Weapon.Id);
        AssertContinuesIdentically(world, copy, 100);
        Assert.Empty(world.Projectiles);
        Assert.True(target.Hp < 10_000); // the ball hit
        Assert.Equal(target.Hp, copy.Find(target.Id)!.Hp);
    }

    [Fact]
    public void A_snapshot_taken_after_an_upgrade_refits_the_shooter_of_a_beam_continues_identically()
    {
        // The upgrade finishes in the support phase, after the projectiles. The refit gives the vehicle new rules objects, with the
        // same beam weapon (as the game's rules give one object set per type), and ends the beam it had in the air at once, so
        // the snapshot of that tick holds no beam of the old type and the copy goes on as the live world does.
        var repair = new RepairStats { Id = "REPAIR", HpPerStep = 10, TicksPerStep = 4, Upgrades = true, UpgradeTicks = 30 };
        var parts = new Dictionary<string, PartInfo>
        {
            ["CH1"] = new PartInfo { Id = "CH1", Line = ["CH1", "CH2"], Cost = 300, Slots = [0x800] },
            ["CH2"] = new PartInfo { Id = "CH2", Line = ["CH1", "CH2"], Cost = 300, Slots = [0x800] },
        };
        var cache = new Dictionary<string, UnitStats>();
        UnitStats Resolve(string type) => cache.TryGetValue(type, out var stats) ? stats : cache[type] = type switch
        {
            "REPAIRER" => new UnitStats { MaxHp = 600, Speed = Fix.FromInt(2), Repair = repair, SightRadius = 10 },
            "CH1 # W1" or "CH2 # W1" => Standing(Weapon(ShotFlight.Beam, damage: 100, beamTicks: 200, ammoType: 1)),
            _ => Standing(),
        };
        var world = World();
        world.StatsResolver = Resolve;
        world.PartResolver = id => parts.GetValueOrDefault(id);
        var repairer = world.SpawnUnit("REPAIRER", 1, FixVec2.CellCenter(9, 10), stats: Resolve("REPAIRER"));
        var tank = world.SpawnUnit("CH1 # W1", 1, FixVec2.CellCenter(10, 10), stats: Resolve("CH1 # W1"));
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(14, 10), stats: Resolve("TARGET"));
        world.Issue(new SetAutoRepairCommand(1, [repairer.Id], false));
        world.SetMoney(1, 1000);
        world.Issue(new UpgradeUnitCommand(1, [repairer.Id], tank.Id));
        ProjectileSnapshot? oldBeam = null; // the tank's beam as it stood in the tick before the refit
        for (var i = 0; i < 120 && tank.TypeId == "CH1 # W1"; i++)
        {
            oldBeam = world.Projectiles.Any(p => p.ShooterId == tank.Id && p.Flight == ShotFlight.Beam)
                ? world.CaptureSnapshot().Projectiles.Single(p => p.Shooter == tank.Id)
                : null;
            world.Step();
        }

        Assert.Equal("CH2 # W1", tank.TypeId);
        Assert.NotNull(oldBeam); // a beam was in the air in the tick before the refit...
        Assert.Equal("CH1 # W1", oldBeam.ShooterType);
        Assert.Contains(world.Events, e => e is BeamEnded ended && ended.ProjectileId == oldBeam.Id); // ...and the refit ended it in its own tick
        Assert.Empty(world.Projectiles); // the refit changed the type and ended the beam at once (SimWorld.Refit)
        var copy = Copy(world, resolver: Resolve);
        AssertContinuesIdentically(world, copy, 30);
        Assert.Empty(world.Projectiles); // no beam came back in either world
        Assert.Empty(copy.Projectiles);
        Assert.Equal(target.Hp, copy.Find(target.Id)!.Hp);
        Assert.True(target.Hp < 10_000);

        // A beam saved before the upgrade (an older save: the type it was fired under is the old one, the shooter's is the new one)
        // is restored with the weapon of the old type, and the check of the shooter's type breaks it in the first tick, the same in a
        // world restored from a snapshot of that world.
        var saved = Copy(world, s => s.Projectiles.Add(oldBeam), resolver: Resolve);
        var restored = Assert.Single(saved.Projectiles);
        Assert.Equal("CH1 # W1", restored.ShooterType);
        Assert.Equal("CH2 # W1", saved.Find(tank.Id)!.TypeId);
        var again = Copy(saved, resolver: Resolve);
        Assert.Equal(saved.StateHash(), again.StateHash());
        saved.Step();
        again.Step();
        Assert.Equal(saved.StateHash(), again.StateHash());
        Assert.Contains(saved.Events, e => e is BeamEnded ended && ended.ProjectileId == restored.Id);
        Assert.Contains(again.Events, e => e is BeamEnded ended && ended.ProjectileId == restored.Id);
        Assert.DoesNotContain(saved.Projectiles, p => p.Id == restored.Id);
        Assert.DoesNotContain(again.Projectiles, p => p.Id == restored.Id);
        AssertContinuesIdentically(saved, again, 30);
    }

    [Fact]
    public void A_snapshot_with_malformed_shots_drops_or_clamps_them_when_it_is_restored()
    {
        var (world, _, _) = Duel(Weapon(ShotFlight.Straight, speed: 16, ammoType: 13), distance: 6, flat: false);
        Run(world, 3);
        Assert.Single(world.Projectiles);
        // A flight beyond the byte enum does not wrap to a known one: it is the legacy flight, which this weapon cannot fly.
        Assert.Empty(Copy(world, s => s.Projectiles[0].Flight = 256).Projectiles);
        Assert.Empty(Copy(world, s => s.Projectiles[0].Flight = 256 + (int)ShotFlight.Straight).Projectiles);
        Assert.Empty(Copy(world, s => s.Projectiles[0].AreaRadius = -1).Projectiles);
        Assert.Empty(Copy(world, s => s.Projectiles[0].Flight = (int)ShotFlight.Instant).Projectiles); // bullets exist only as a wave
        Assert.Empty(Copy(world, s => s.Projectiles[0].Flight = (int)ShotFlight.Sonic).Projectiles);
        Assert.Empty(Copy(world, s =>
        {
            var shot = s.Projectiles[0];
            shot.Flight = (int)ShotFlight.Bomb;
            shot.Velocity = [shot.Velocity[0], shot.Velocity[1], 0]; // a bomb falls: its velocity points down
        }).Projectiles);
        var late = Assert.Single(Copy(world, s => s.Projectiles[0].TicksLeft = int.MaxValue).Projectiles);
        Assert.InRange(late.TicksLeft, 0, 20 * 60 * SimWorld.TicksPerSecond);
        // The guidance interval is one of the original's (8, 4, 1; 0 unguided) at most.
        Assert.Equal(8, Assert.Single(Copy(world, s => s.Projectiles[0].GuidanceTicks = int.MaxValue).Projectiles).GuidanceTicks);
        Assert.Equal(0, Assert.Single(Copy(world, s => s.Projectiles[0].GuidanceTicks = int.MinValue).Projectiles).GuidanceTicks);
        // A shot with an id at or above the snapshot's NextId: the next unit spawned gets a fresh id above it.
        foreach (var above in new[] { 0, 1000 })
        {
            var shotId = 0;
            var renumbered = Copy(world, s => shotId = s.Projectiles[0].Id = s.NextId + above);
            Assert.Equal(shotId, Assert.Single(renumbered.Projectiles).Id);
            Assert.True(renumbered.SpawnUnit("LATE", 1, FixVec2.CellCenter(20, 20), stats: Standing()).Id > shotId);
        }

        // An id the world never gives out is dropped (int.MaxValue would leave no next id above it).
        Assert.Empty(Copy(world, s => s.Projectiles[0].Id = 0).Projectiles);
        Assert.Empty(Copy(world, s => s.Projectiles[0].Id = int.MaxValue).Projectiles);
        // A shot without its shooter's type is dropped before the rules are asked for it (the copy's rules throw for a type they do not know).
        Assert.Empty(Copy(world, s => s.Projectiles[0].ShooterType = "").Projectiles);
        Assert.Empty(Copy(world, s => s.Projectiles[0].ShooterType = null!).Projectiles);
        // A beam never becomes a wave (it deals its parts).
        Assert.Single(Copy(world, s => s.Projectiles[0].Flight = (int)ShotFlight.Beam).Projectiles);
        Assert.Empty(Copy(world, s =>
        {
            s.Projectiles[0].Flight = (int)ShotFlight.Beam;
            s.Projectiles[0].Phase = SimWorld.WavePhaseOfShots;
        }).Projectiles);
        // Neither does a legacy shot (its area hit is the earlier one).
        var oldGun = new WeaponStats { Id = "OLDGUN", Range = Fix.FromInt(8), Damage = 40, ShootDelay = 400, ProjectileSpeed = Fix.FromRatio(1, 4) };
        var (old, _, _) = Duel(oldGun, distance: 5, flat: false);
        Run(old, 3);
        Assert.Equal(ShotFlight.Legacy, Assert.Single(old.Projectiles).Flight);
        Assert.Single(Copy(old).Projectiles);
        Assert.Empty(Copy(old, s => s.Projectiles[0].Phase = SimWorld.WavePhaseOfShots).Projectiles);

        var shell = Weapon(ShotFlight.Straight, damage: 1000, speed: 128, ammoType: 13, area: 5);
        var (waving, _, _) = Duel(shell, distance: 6, flat: false);
        for (var i = 0; i < 100 && !waving.Projectiles.Any(p => p.Phase == SimWorld.WavePhaseOfShots); i++)
            waving.Step();
        // A restored wave keeps only the ids that were given out (in [1, NextId)), each once and in their order; a missing list is an empty one.
        var given = waving.CaptureSnapshot().NextId;
        Assert.Empty(Assert.Single(Copy(waving, s => s.Projectiles[0].Struck = [.. Enumerable.Range(given, 500), 0, -1]).Projectiles).Struck!);
        Assert.Empty(Assert.Single(Copy(waving, s => s.Projectiles[0].Struck = null!).Projectiles).Struck!);
        var kept = Assert.Single(Copy(waving, s => s.Projectiles[0].Struck = [2, 9999, 1, 2, 1, 1000]).Projectiles).Struck!;
        Assert.Equal([2, 1], kept);
    }

    [Fact]
    public void A_snapshot_taken_mid_wave_continues_identically()
    {
        var shell = Weapon(ShotFlight.Straight, damage: 1000, speed: 128, ammoType: 13, area: 5);
        var (world, _, _) = Duel(shell, distance: 6, flat: false);
        world.SpawnUnit("OWN", 1, FixVec2.CellCenter(16, 12), stats: Standing());
        for (var i = 0; i < 100 && !world.Projectiles.Any(p => p.Phase == SimWorld.WavePhaseOfShots); i++)
            world.Step();
        Run(world, 3);
        var wave = Assert.Single(world.Projectiles);
        Assert.NotEmpty(wave.Struck!); // the units the wave has struck so far
        var copy = Copy(world);
        Assert.Equal(wave.Struck, Assert.Single(copy.Projectiles).Struck);
        AssertContinuesIdentically(world, copy, 40);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_snapshot_taken_mid_flight_of_a_ballistic_shell_continues_identically(bool inTheDive)
    {
        var gun = Weapon(ShotFlight.Ballistic, damage: 1500, speed: 32, ammoType: 7, area: 4, range: 32, pitch: 60);
        var (world, shooter, target) = Duel(gun, distance: 20, flat: false);
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        Run(world, 3);
        var path = Assert.Single(world.Projectiles).Path;
        Run(world, inTheDive ? path.ClimbTicks + path.WaitTicks : 5);
        Assert.Single(world.Projectiles);
        AssertContinuesIdentically(world, Copy(world), path.Duration + 10);
    }

    [Fact]
    public void A_restored_shell_keeps_the_path_it_was_launched_on_when_the_ground_has_changed()
    {
        var gun = Weapon(ShotFlight.Ballistic, damage: 1500, speed: 32, ammoType: 7, area: 4, range: 32, pitch: 60);
        var (world, shooter, target) = Duel(gun, distance: 20);
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        Run(world, 5);
        var shell = Assert.Single(world.Projectiles);
        var raised = new TerrainHeights(Size + 1, Size + 1, Enumerable.Repeat(512, (Size + 1) * (Size + 1)).ToArray()); // two cells higher everywhere
        var copy = Copy(world, heights: raised);
        var restored = Assert.Single(copy.Projectiles);
        Assert.Equal(Fix.Zero, shell.Path.ToHeight);
        Assert.Equal(shell.Path.ToHeight, restored.Path.ToHeight);
        Assert.Equal(shell.Path.Duration, restored.Path.Duration);
    }

    [Fact]
    public void A_snapshot_of_version_8_restores_its_shots_as_the_earlier_flight_and_they_land()
    {
        // A hand-made weapon has the legacy flight; the version before 9 knew nothing of flights, indexes or velocities.
        var legacy = new WeaponStats { Id = "OLDGUN", Range = Fix.FromInt(8), Damage = 40, ShootDelay = 400, ProjectileSpeed = Fix.FromRatio(1, 4) };
        var (world, shooter, target) = Duel(legacy, distance: 5, flat: false);
        Run(world, 3);
        var shot = Assert.Single(world.Projectiles);
        Assert.Equal(ShotFlight.Legacy, shot.Flight);
        void AsVersion8(WorldSnapshot snapshot)
        {
            snapshot.Version = 8;
            foreach (var p in snapshot.Projectiles)
            {
                p.Flight = 0;
                p.WeaponIndex = -1;
                p.Velocity = [];
                p.Origin = [];
                p.Struck = [];
                p.TargetHeight = p.Height = p.Remaining = p.AreaRadius = 0;
            }
        }

        var copy = Copy(world, AsVersion8);
        var restored = Assert.Single(copy.Projectiles);
        Assert.Equal(ShotFlight.Legacy, restored.Flight);
        Assert.Same(copy.Find(shooter.Id)!.Weapons[0].Stats, restored.Weapon); // found by id without an index
        var log = Run(copy, 60);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
        Assert.Empty(copy.Projectiles);

        // An unknown flight is the legacy one too; a legacy shot that cannot move would stay for ever, so it is dropped.
        var unknown = Copy(world, s => { AsVersion8(s); foreach (var p in s.Projectiles) p.Flight = 99; });
        Assert.Equal(ShotFlight.Legacy, Assert.Single(unknown.Projectiles).Flight);
        var still = new WeaponStats { Id = "OLDGUN", Range = Fix.FromInt(8), Damage = 40, ShootDelay = 400 };
        var stats = world.Units.GroupBy(u => u.TypeId).ToDictionary(g => g.Key, g => g.First().Stats);
        stats["SHOOTER"] = Standing(still);
        var dropped = new SimWorld(new NavGrid(Size, Size), seed: 11) { StatsResolver = type => stats[type] };
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<WorldSnapshot>(System.Text.Json.JsonSerializer.Serialize(world.CaptureSnapshot()))!;
        AsVersion8(snapshot);
        dropped.ApplySnapshot(snapshot);
        Assert.Empty(dropped.Projectiles);
    }

    [Fact]
    public void Everything_that_decides_a_rockets_flight_is_in_the_state_hash()
    {
        // Two barrels, so that a count one less than the saved one is still a count a restored shot can have (it is clamped to the weapon's).
        var (world, _, _) = Duel(Weapon(ShotFlight.Rocket, speed: 40, ammoType: 6, guidance: 4, range: 10, projectiles: 2), distance: 8, flat: false);
        Run(world, 6);
        Assert.Equal(2, Assert.Single(world.Projectiles).Count);
        var baseline = Copy(world).StateHash();
        Assert.Equal(world.StateHash(), baseline);
        var edits = new Dictionary<string, Action<ProjectileSnapshot>>
        {
            ["Yaw"] = p => p.Yaw += 1,
            ["Pitch"] = p => p.Pitch += 1,
            ["PitchStep"] = p => p.PitchStep += 1,
            ["PhaseTicks"] = p => p.PhaseTicks += 1,
            ["Remaining"] = p => p.Remaining += 1,
            ["Near"] = p => p.Near = !p.Near,
            ["TargetX"] = p => p.TargetX += 1,
            ["TargetY"] = p => p.TargetY += 1,
            ["TargetHeight"] = p => p.TargetHeight += 1,
            ["Damage"] = p => p.Damage += 1,
            ["AreaRadius"] = p => p.AreaRadius += 1,
            ["GuidanceTicks"] = p => p.GuidanceTicks += 1,
            ["Count"] = p => p.Count -= 1,
            ["Dealt"] = p => p.Dealt += 1,
            ["Height"] = p => p.Height += 1,
            ["TicksLeft"] = p => p.TicksLeft += 1,
        };
        foreach (var (name, edit) in edits)
            Assert.True(baseline != Copy(world, s => edit(s.Projectiles[0])).StateHash(), $"{name} is not in the hash");
    }

    [Fact]
    public void The_units_a_wave_has_struck_are_in_the_state_hash()
    {
        var shell = Weapon(ShotFlight.Straight, damage: 1000, speed: 128, ammoType: 13, area: 5);
        var (world, _, _) = Duel(shell, distance: 6, flat: false);
        for (var i = 0; i < 100 && !world.Projectiles.Any(p => p.Phase == SimWorld.WavePhaseOfShots); i++)
            world.Step();
        Run(world, 3);
        var baseline = Copy(world).StateHash();
        Assert.Equal(world.StateHash(), baseline);
        var listed = world.Projectiles[0].Struck!;
        var another = world.Units.First(u => !listed.Contains(u.Id)).Id; // an id given out, not yet struck
        Assert.NotEqual(baseline, Copy(world, s => s.Projectiles[0].Struck = [.. s.Projectiles[0].Struck, another]).StateHash());
    }

    [Fact]
    public void A_snapshot_taken_mid_wave_after_it_has_killed_more_units_than_remain_continues_identically()
    {
        var shell = Weapon(ShotFlight.Straight, damage: 1000, speed: 128, ammoType: 13, area: 5);
        var (world, _, _) = Duel(shell, distance: 6, flat: false);
        var weak = new UnitStats { MaxHp = 10, Speed = Fix.Zero, BodyTop = Fix.FromRatio(1, 4), SightRadius = 30, AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))] };
        foreach (var (x, y) in new[] { (16, 11), (17, 10), (15, 10), (16, 9), (17, 11) })
            world.SpawnUnit("WEAK", 2, FixVec2.CellCenter(x, y), stats: weak);
        world.SpawnUnit("FAR", 2, FixVec2.CellCenter(35, 35), stats: Standing());
        for (var i = 0; i < 100 && !world.Projectiles.Any(p => p.Phase == SimWorld.WavePhaseOfShots); i++)
            world.Step();
        var wave = Assert.Single(world.Projectiles);
        for (var i = 0; i < 30 && world.Projectiles.Count == 1 && wave.Struck!.Count <= world.Units.Count; i++)
            world.Step(); // the wave spreads a quarter cell a tick, and the units it kills leave the world
        wave = Assert.Single(world.Projectiles);
        Assert.True(wave.Struck!.Count > world.Units.Count, "the wave has struck more units than remain"); // the killed ones are in the list too
        var copy = Copy(world);
        Assert.Equal(wave.Struck, Assert.Single(copy.Projectiles).Struck);
        AssertContinuesIdentically(world, copy, 40);
    }

    // ---------------------------------------------------------------- the line of fire, beams, rockets, terrain in the dive

    [Fact]
    public void An_enemy_first_in_the_line_takes_the_shot_when_a_hill_rises_behind_it_and_a_hill_in_front_holds_it()
    {
        var gun = Weapon(ShotFlight.Instant, ammoType: 1, lineOfFire: true, range: 12);
        // The ridge's top lies at x = 15 (its sides from 13 to 17): the enemy at 12 stands before it, the target at 20 behind it.
        var world = Hilly(Ridge);
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(gun));
        var inLine = world.SpawnUnit("ENEMY", 2, FixVec2.CellCenter(12, 10), stats: Standing());
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(20, 10), stats: Standing());
        Assert.False(world.HasLineOfFire(shooter, gun, target)); // the trace is not clear as a whole
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        var log = Run(world, 3);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == inLine.Id); // the trace stops at the enemy, before the ridge
        Assert.DoesNotContain(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);

        // The same enemy behind the ridge: the terrain comes first and holds the shot.
        var held = Hilly(Ridge);
        var shooter2 = held.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(gun));
        held.SpawnUnit("ENEMY", 2, FixVec2.CellCenter(19, 10), stats: Standing());
        var target2 = held.SpawnUnit("TARGET", 2, FixVec2.CellCenter(21, 10), stats: Standing());
        held.Issue(new AttackCommand(1, [shooter2.Id], target2.Id));
        Assert.Empty(Run(held, 5).OfType<WeaponFired>());
    }

    [Fact]
    public void A_beam_that_took_over_an_enemy_first_in_the_line_is_not_broken_by_the_turret_aiming_at_the_original_target()
    {
        var laser = Weapon(ShotFlight.Beam, damage: 100, beamTicks: 40, ammoType: 1, lineOfFire: true, range: 10);
        var world = World();
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(laser));
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(16, 10), stats: Standing());
        // In the line's cell but 0.45 cells beside it at three cells: 8.5 degrees, beyond the aim tolerance (5.6) of a turret that points at the target.
        var inLine = world.SpawnUnit("ENEMY", 2, new FixVec2(Fix.FromRatio(27, 2), Fix.FromRatio(219, 20)), stats: Standing());
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        var log = Run(world, 8);
        Assert.Equal(inLine.Id, Assert.Single(log.OfType<ProjectileImpact>()).TargetId); // the beam took the enemy over
        Assert.True(10_000 - inLine.Hp >= 20, $"dealt {10_000 - inLine.Hp}: the beam broke off at its first tick"); // parts at ticks 1 and 6
        Assert.Equal(10_000, target.Hp);
    }

    [Fact]
    public void A_rocket_whose_target_died_flies_on_unguided_and_does_not_turn_back_after_the_last_point()
    {
        // The aim point is in the air at an aircraft's height: the rocket does not burst on the ground at it, so it flies on past it.
        var world = World();
        var rocket = Weapon(ShotFlight.Rocket, speed: 40, ammoType: 6, guidance: 1, range: 8, air: true);
        world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(rocket));
        var plane = world.SpawnUnit("PLANE", 2, FixVec2.CellCenter(14, 10), stats: Aircraft());
        Run(world, 3);
        var shot = Assert.Single(world.Projectiles);
        Assert.Equal(1, shot.GuidanceTicks);
        world.ScriptKillUnit(plane.Id);
        var point = shot.Target;
        for (var i = 0; i < 150 && world.Projectiles.Count > 0 && shot.Phase != 2; i++)
            world.Step(); // until it is past the aim point
        Assert.Equal(0, shot.GuidanceTicks); // guidance ended with the target
        Assert.Equal((byte)2, shot.Phase); // past the aim: it flew on to it unguided
        Assert.True(shot.Position.X > point.X - Fix.One);
        var (yaw, velocity) = (shot.Yaw, shot.Velocity);
        var after = 0;
        for (var i = 0; i < 12 && world.Projectiles.Contains(shot); i++, after++)
        {
            world.Step();
            if (!world.Projectiles.Contains(shot))
                break;
            Assert.Equal(yaw, shot.Yaw); // it keeps its heading
            Assert.Equal(velocity, shot.Velocity);
        }

        Assert.True(after > 0);
        Assert.Equal(point, shot.Target); // never a new point
    }

    [Fact]
    public void A_hill_on_the_dive_line_stops_a_shell_before_the_aim()
    {
        var gun = Weapon(ShotFlight.Ballistic, damage: 1500, speed: 32, ammoType: 7, area: 4, range: 32, pitch: 60);
        // A plateau ten cells high from x = 24 to 26 (its sides one vertex wide). The dive onto x = 30.5 starts at about 16 cells and
        // 8.7 cells before the aim, and is below the plateau at x = 25.
        var world = Hilly((x, _) => x is >= 24 and <= 26 ? 10 : 0);
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(gun));
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(30, 10), stats: Standing());
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        var log = Run(world, 3);
        var path = Assert.Single(world.Projectiles).Path;
        log.AddRange(Run(world, path.Duration + 40));
        var impact = Assert.Single(log.OfType<ProjectileImpact>());
        Assert.InRange(impact.At.X.ToFloat(), 22f, 27f); // at its last point above the ground, short of the aim
        Assert.Equal(10_000, target.Hp); // the area is four cells: the target is beyond it
    }

    /// <summary>
    /// A ball fired at an aircraft that is shot down at once (so that it flies on and bursts where its lifetime ends, up in the
    /// air), over a building of the shooter's own side whose roof is <paramref name="roof"/> above the ground (null: none).
    /// </summary>
    private static (Unit? Building, ProjectileImpact Impact) BurstOver(Fix? roof, (int X, int Y)? cell = null)
    {
        var world = World();
        var ball = Weapon(ShotFlight.Straight, damage: 1000, speed: 64, ammoType: 13, range: 8, air: true);
        world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(ball));
        var plane = world.SpawnUnit("PLANE", 2, FixVec2.CellCenter(14, 10), stats: Aircraft());
        Unit? building = null;
        if (roof is { } top)
        {
            var at = cell ?? (20, 10);
            building = world.SpawnStructure("WALL", 1, at, 0, new UnitStats { MaxHp = 10_000, Speed = Fix.Zero, Structure = new StructureStats(), BodyTop = top }, [at]);
        }

        Run(world, 3);
        Assert.Single(world.Projectiles);
        world.ScriptKillUnit(plane.Id);
        var log = Run(world, 80);
        Assert.Empty(world.Projectiles);
        return (building, Assert.Single(log.OfType<ProjectileImpact>()));
    }

    [Fact]
    public void A_shot_that_ends_high_above_a_building_does_not_hit_it_and_one_at_its_roof_does()
    {
        var (_, free) = BurstOver(null);
        Assert.True(free.Height > Fix.One, $"burst {free.Height.ToFloat()} above the ground"); // up in the air
        var cell = free.At.Cell;
        var (low, miss) = BurstOver(Fix.FromRatio(1, 4), cell);
        Assert.Equal(cell, miss.At.Cell);
        Assert.Equal(10_000, low!.Hp); // more than half a cell above its roof
        Assert.Equal(0, miss.TargetId);

        var (tall, hit) = BurstOver(free.Height - Fix.FromRatio(1, 4), cell);
        Assert.Equal(tall!.Id, hit.TargetId); // within half a cell of its roof
        Assert.True(tall.Hp < 10_000);
    }

    [Fact]
    public void An_aircraft_measures_the_range_to_a_ground_point_in_space_unless_the_weapon_is_flat()
    {
        // A point 8 cells away on the ground, a weapon of range 8: from the aircraft's barrel (0.75 + 0.2 over the ground) it is
        // 8.475 away in space, out of reach; a bomb or sonic weapon (flat range) measures on the ground and is in reach.
        var world = World();
        var space = world.SpawnUnit("SPACE", 1, FixVec2.CellCenter(10, 10), stats: Aircraft(Weapon(ShotFlight.Instant, ammoType: 4, range: 8)));
        var flat = world.SpawnUnit("FLAT", 1, FixVec2.CellCenter(10, 20), stats: Aircraft(Weapon(ShotFlight.Instant, ammoType: 4, range: 8, flat: true)));
        var (spaceStart, flatStart) = (space.Position, flat.Position);
        world.Issue(new FireAtPointCommand(1, [space.Id], 18, 10));
        world.Issue(new FireAtPointCommand(1, [flat.Id], 18, 20));
        var log = Run(world, 6 * SimWorld.TicksPerSecond);
        Assert.Contains(log.OfType<WeaponFired>(), f => f.UnitId == flat.Id);
        Assert.Equal(flatStart, flat.Position); // in reach where it stood
        Assert.True(space.Position.X > spaceStart.X, "it closed in first"); // out of reach in space
    }

    // ---------------------------------------------------------------- more of the state hash and of malformed snapshots

    [Fact]
    public void Who_fired_a_shot_and_from_where_are_in_the_state_hash()
    {
        var rocket = Weapon(ShotFlight.Rocket, speed: 40, ammoType: 6, guidance: 4, range: 10);
        var (world, _, _) = Duel(rocket, distance: 8, flat: false);
        var other = world.SpawnUnit("SHOOTER2", 1, FixVec2.CellCenter(35, 35), stats: Standing(rocket)); // another type with the same weapon
        Run(world, 6);
        Assert.Single(world.Projectiles);
        var baseline = Copy(world).StateHash();
        Assert.Equal(world.StateHash(), baseline);
        var edits = new Dictionary<string, Action<ProjectileSnapshot>>
        {
            ["Owner"] = p => p.Owner += 1,
            ["Shooter"] = p => p.Shooter = other.Id,
            ["ShooterType"] = p => p.ShooterType = "SHOOTER2",
            ["Layer"] = p => p.Layer = 1,
            ["OriginX"] = p => p.Origin[0] += 1,
            ["OriginY"] = p => p.Origin[1] += 1,
            ["OriginHeight"] = p => p.Origin[2] += 1,
        };
        foreach (var (name, edit) in edits)
            Assert.True(baseline != Copy(world, s => edit(s.Projectiles[0])).StateHash(), $"{name} is not in the hash");

        // The weapon's id: another weapon of the same type (alike but for its range, which keeps it from firing) is found again by it.
        var twin = World(flat: false);
        twin.SpawnUnit("TWIN", 1, FixVec2.CellCenter(10, 10), stats: Standing(rocket, Weapon(ShotFlight.Rocket, speed: 40, ammoType: 6, guidance: 4, range: 1, id: "SPARE")));
        twin.SpawnUnit("TARGET", 2, FixVec2.CellCenter(18, 10), stats: Standing());
        Run(twin, 6);
        Assert.Equal(rocket.Id, Assert.Single(twin.Projectiles).Weapon.Id);
        var twinBaseline = Copy(twin).StateHash();
        Assert.Equal(twin.StateHash(), twinBaseline);
        var spare = Copy(twin, s => s.Projectiles[0].Weapon = "SPARE");
        Assert.Equal("SPARE", Assert.Single(spare.Projectiles).Weapon.Id);
        Assert.NotEqual(twinBaseline, spare.StateHash());
    }

    [Fact]
    public void The_origin_and_the_end_height_of_a_ballistic_shells_path_are_in_the_state_hash()
    {
        var gun = Weapon(ShotFlight.Ballistic, damage: 1500, speed: 32, ammoType: 7, area: 4, range: 32, pitch: 60);
        var (world, shooter, target) = Duel(gun, distance: 20, flat: false);
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        Run(world, 8);
        Assert.Single(world.Projectiles);
        var baseline = Copy(world).StateHash();
        Assert.Equal(world.StateHash(), baseline);
        var edits = new Dictionary<string, Action<ProjectileSnapshot>>
        {
            ["OriginX"] = p => p.Origin[0] += 1,
            ["OriginY"] = p => p.Origin[1] += 1,
            ["OriginHeight"] = p => p.Origin[2] += 1,
            ["PathEndHeight"] = p => p.Origin[3] += 1,
        };
        foreach (var (name, edit) in edits)
            Assert.True(baseline != Copy(world, s => edit(s.Projectiles[0])).StateHash(), $"{name} is not in the hash");
    }

    [Fact]
    public void A_snapshot_with_a_shot_of_a_phase_an_age_or_a_place_that_cannot_be_is_dropped_or_clamped()
    {
        var (world, _, _) = Duel(Weapon(ShotFlight.Straight, speed: 16, ammoType: 13), distance: 6, flat: false);
        Run(world, 3);
        Assert.Single(world.Projectiles);
        // A phase the flights never reach is dropped; the byte cast would wrap 256 into 0 and 511 into the wave's 255.
        foreach (var phase in new[] { 3, 100, 256, 511, -1 })
            Assert.Empty(Copy(world, s => s.Projectiles[0].Phase = phase).Projectiles);
        Assert.Empty(Copy(world, s => s.Projectiles[0].Layer = 2).Projectiles);
        var aged = Assert.Single(Copy(world, s => s.Projectiles[0].Age = int.MaxValue).Projectiles);
        Assert.Equal(20 * 60 * SimWorld.TicksPerSecond, aged.Age);
        Assert.Equal(0, Assert.Single(Copy(world, s => s.Projectiles[0].Age = int.MinValue).Projectiles).Age);

        // Places beyond the map (or a long.MinValue, whose Math.Abs throws) are clamped to it, and the world steps on.
        foreach (var wild in new[] { long.MinValue, long.MaxValue })
        {
            var copy = Copy(world, s =>
            {
                var p = s.Projectiles[0];
                p.X = p.Y = p.TargetX = p.TargetY = p.Height = p.TargetHeight = p.AimHeight = p.Remaining = wild;
                p.AreaRadius = wild == long.MinValue ? 0 : wild; // a negative radius is dropped (above)
                p.Velocity = [wild, wild, wild];
                p.Origin = [wild, wild, wild];
            });
            var shot = Assert.Single(copy.Projectiles);
            Assert.InRange(shot.Position.X.ToFloat(), -4f, Size + 4f); // the map and a margin of 4 cells
            Assert.InRange(shot.Position.Y.ToFloat(), -4f, Size + 4f);
            Assert.InRange(shot.Target.X.ToFloat(), -4f, Size + 4f);
            Run(copy, 5); // no exception
        }

        // A malformed pitch or pitch step is clamped: a rocket's steering takes Math.Abs of a difference of angles, which throws at int.MinValue.
        var (flying, _, _) = Duel(Weapon(ShotFlight.Rocket, speed: 40, ammoType: 6), distance: 6, flat: false);
        Run(flying, 3);
        Assert.Single(flying.Projectiles);
        foreach (var wild in new[] { int.MinValue, int.MaxValue })
        {
            var copy = Copy(flying, s => s.Projectiles[0].Pitch = s.Projectiles[0].PitchStep = wild);
            var restored = Assert.Single(copy.CaptureSnapshot().Projectiles);
            Assert.InRange(restored.Pitch, -2 * BinaryAngle.FullTurn, 2 * BinaryAngle.FullTurn);
            Assert.InRange(restored.PitchStep, -2 * BinaryAngle.FullTurn, 2 * BinaryAngle.FullTurn);
            Run(copy, 30); // no exception
        }
    }

    [Fact]
    public void A_snapshot_taken_with_an_unguided_rocket_past_its_aim_continues_identically()
    {
        // Past its aim a rocket's Remaining is negative (it keeps counting down) and is in the state hash: a restored one keeps it.
        var world = World();
        var rocket = Weapon(ShotFlight.Rocket, speed: 40, ammoType: 6, range: 8, air: true);
        world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(rocket));
        var plane = world.SpawnUnit("PLANE", 2, FixVec2.CellCenter(14, 10), stats: Aircraft());
        Run(world, 3);
        var shot = Assert.Single(world.Projectiles);
        Assert.Equal(0, shot.GuidanceTicks);
        world.ScriptKillUnit(plane.Id); // the aim is in the air: the rocket does not burst on the ground at it
        for (var i = 0; i < 150 && world.Projectiles.Contains(shot) && shot.Phase != 2; i++)
            world.Step();
        Run(world, 2);
        Assert.Contains(shot, world.Projectiles);
        Assert.Equal((byte)2, shot.Phase);
        Assert.True(shot.Remaining < Fix.Zero);
        var copy = Copy(world);
        var restored = Assert.Single(copy.Projectiles);
        Assert.Equal(shot.Remaining, restored.Remaining);
        AssertContinuesIdentically(world, copy, 30);
    }

    [Fact]
    public void A_snapshot_with_a_ballistic_shell_that_is_past_its_path_or_has_no_place_is_dropped_or_clamped()
    {
        var gun = Weapon(ShotFlight.Ballistic, damage: 1500, speed: 32, ammoType: 7, area: 4, range: 32, pitch: 60);
        var (world, shooter, target) = Duel(gun, distance: 20, flat: false);
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        Run(world, 8);
        var path = Assert.Single(world.Projectiles).Path;
        Assert.Empty(Copy(world, s => s.Projectiles[0].Age = path.Duration + 1).Projectiles); // flown past the end of its path
        Assert.Empty(Copy(world, s => s.Projectiles[0].Age = int.MaxValue).Projectiles);
        Assert.Empty(Copy(world, s => s.Projectiles[0].Phase = 256).Projectiles);
        Assert.Single(Copy(world, s => s.Projectiles[0].Age = path.Duration - 1).Projectiles);
        foreach (var wild in new[] { long.MinValue, long.MaxValue })
        {
            var copy = Copy(world, s =>
            {
                var p = s.Projectiles[0];
                p.X = p.Y = p.TargetX = p.TargetY = p.Height = wild;
                p.Origin = [wild, wild, wild, wild];
            });
            Run(copy, 30); // no exception
        }
    }

    [Fact]
    public void A_shell_over_flat_ground_still_bursts_at_its_aim()
    {
        // The terrain test of the dive must not stop a shell on flat ground: it bursts at the aim, under the unit's roof, and strikes it.
        var gun = Weapon(ShotFlight.Ballistic, damage: 1500, speed: 32, ammoType: 7, area: 4, range: 32, pitch: 60);
        var (world, shooter, target) = Duel(gun, distance: 20);
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        var log = Run(world, 3);
        var path = Assert.Single(world.Projectiles).Path;
        log.AddRange(Run(world, path.Duration + 40));
        var impact = Assert.Single(log.OfType<ProjectileImpact>());
        Assert.True((impact.At - target.Position).Length < Fix.FromInt(2), $"burst {(impact.At - target.Position).Length.ToFloat()} cells from the target");
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
    }

    // ---------------------------------------------------------------- the turret's target, the line underground, the map's edge, area bullets

    [Fact]
    public void A_beam_ends_when_its_shooter_is_ordered_to_attack_another_target_mid_beam()
    {
        // The second enemy stands behind the first in the same direction: the turret stays on the beam's aim, so only the changed target can end the beam.
        var laser = Weapon(ShotFlight.Beam, damage: 100, beamTicks: 80, ammoType: 1, lineOfFire: true, range: 10);
        var world = World();
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(laser));
        var first = world.SpawnUnit("FIRST", 2, FixVec2.CellCenter(14, 10), stats: Standing());
        var second = world.SpawnUnit("SECOND", 2, FixVec2.CellCenter(17, 10), stats: Standing());
        world.Issue(new AttackCommand(1, [shooter.Id], first.Id));
        var log = Run(world, 8);
        var beam = Assert.Single(world.Projectiles);
        Assert.Equal(first.Id, beam.AimTargetId);
        Assert.True(first.Hp < 10_000); // two parts dealt
        world.Issue(new AttackCommand(1, [shooter.Id], second.Id));
        log.AddRange(Run(world, 2));
        Assert.Single(log.OfType<BeamEnded>());
        Assert.Empty(world.Projectiles);
        var hp = first.Hp;
        log.AddRange(Run(world, 40));
        Assert.Equal(hp, first.Hp); // the rest of the beam is lost
    }

    [Fact]
    public void The_unit_a_turret_was_aimed_at_when_it_fired_is_saved_and_in_the_state_hash()
    {
        var laser = Weapon(ShotFlight.Beam, damage: 100, beamTicks: 80, ammoType: 1, lineOfFire: true, range: 10);
        var world = World();
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(laser));
        var first = world.SpawnUnit("FIRST", 2, FixVec2.CellCenter(14, 10), stats: Standing());
        world.SpawnUnit("SECOND", 2, FixVec2.CellCenter(17, 10), stats: Standing());
        world.Issue(new AttackCommand(1, [shooter.Id], first.Id));
        Run(world, 3);
        Assert.Equal(first.Id, Assert.Single(world.Projectiles).AimTargetId);
        var baseline = Copy(world).StateHash();
        Assert.Equal(world.StateHash(), baseline);
        Assert.Equal(first.Id, Assert.Single(Copy(world).Projectiles).AimTargetId);
        Assert.NotEqual(baseline, Copy(world, s => s.Projectiles[0].AimTarget += 1).StateHash());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Units_in_the_line_of_fire_are_traced_underground_and_on_a_map_without_heights(bool underground)
    {
        var gun = Weapon(ShotFlight.Instant, ammoType: 1, lineOfFire: true);
        var layer = underground ? SimWorld.UndergroundLayer : SimWorld.SurfaceLayer;
        (SimWorld World, Unit Shooter, Unit InLine, Unit Target) Scene(int inLineOwner)
        {
            // Underground: a map whose surface is a cell high (the tunnels' floor is at zero); otherwise a map without heights.
            var world = underground ? Hilly((_, _) => 1) : World(flat: false);
            if (underground)
                world.SetUnderground(new NavGrid(Size, Size));
            var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(gun), layer: layer);
            var inLine = world.SpawnUnit("INLINE", inLineOwner, FixVec2.CellCenter(13, 10), stats: Standing(), layer: layer);
            var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(16, 10), stats: Standing(), layer: layer);
            world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
            return (world, shooter, inLine, target);
        }

        // An own unit in the line holds the shot.
        var (own, ownShooter, _, ownTarget) = Scene(1);
        Assert.Empty(Run(own, 5).OfType<WeaponFired>());
        Assert.False(own.HasLineOfFire(ownShooter, gun, ownTarget)); // (the unit index is built by a step)

        // An enemy first in the line takes it.
        var (hostile, _, enemy, target) = Scene(2);
        var log = Run(hostile, 3);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == enemy.Id);
        Assert.DoesNotContain(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
    }

    [Fact]
    public void An_attack_order_stays_when_an_enemy_stands_before_the_hill_that_hides_the_target()
    {
        // A wall of blocked cells so that no way leads closer; the ridge's foot (from x = 13) hides the target at x = 20 from the attacker at x = 10.
        static (SimWorld World, Unit Attacker, Unit Target) Scene(WeaponStats gun)
        {
            var world = Hilly(Ridge);
            for (var y = 0; y < Size; y++)
                world.Nav.SetTerrainCost(11, y, NavGrid.Blocked);
            var attacker = world.SpawnUnit("ATTACKER", 1, FixVec2.CellCenter(10, 10), stats: Walker(gun));
            var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(20, 10), stats: Standing());
            world.Issue(new AttackCommand(1, [attacker.Id], target.Id));
            return (world, attacker, target);
        }

        var gun = Weapon(ShotFlight.Instant, ammoType: 1, lineOfFire: true, range: 12);
        var (bare, bareAttacker, _) = Scene(gun);
        Run(bare, 5);
        Assert.Equal(UnitOrder.Idle, bareAttacker.Order); // the terrain alone hides the target: it gives up

        // An enemy stands before the hill: the trace stops at it, so the terrain is not what holds the shot, and it takes the shot.
        var (world, attacker, _) = Scene(gun);
        var inLine = world.SpawnUnit("ENEMY", 2, FixVec2.CellCenter(12, 10), stats: Standing());
        var log = Run(world, 5);
        Assert.Equal(UnitOrder.Attack, attacker.Order);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == inLine.Id);
    }

    [Fact]
    public void A_shot_at_a_point_behind_a_hill_goes_when_a_unit_stands_before_the_hill_and_is_held_without_one()
    {
        var gun = Weapon(ShotFlight.Instant, ammoType: 1, lineOfFire: true, range: 12);
        var world = Hilly(Ridge);
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(gun));
        var inLine = world.SpawnUnit("ENEMY", 2, FixVec2.CellCenter(12, 10), stats: Standing());
        world.Issue(new FireAtPointCommand(1, [shooter.Id], 20, 10));
        var log = Run(world, 25); // the shots at a point come once a cycle
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == inLine.Id); // the instant shot hits the unit first in the line

        var held = Hilly(Ridge);
        var shooter2 = held.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(gun));
        held.Issue(new FireAtPointCommand(1, [shooter2.Id], 20, 10));
        Assert.Empty(Run(held, 25).OfType<WeaponFired>()); // the hill alone holds it
    }

    [Fact]
    public void A_shot_whose_lifetime_ends_on_the_tick_it_leaves_the_map_is_removed_without_a_wave()
    {
        // 4 cells from the edge at a quarter cell a tick = 16 ticks = the lifetime of a 3-cell weapon (range × 4/3 cells).
        var world = World(flat: false);
        var ball = Weapon(ShotFlight.Straight, damage: 1000, speed: 64, ammoType: 13, range: 3, area: 5);
        var shooter = world.SpawnUnit("SHOOTER", 1, new FixVec2(Fix.FromInt(36), Fix.FromRatio(21, 2)), stats: Standing(ball));
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(38, 10), stats: Standing());
        var bystander = world.SpawnUnit("BYSTANDER", 2, FixVec2.CellCenter(38, 14), stats: Standing()); // inside the wave, were there one
        var log = Run(world, 1);
        var flying = Assert.Single(world.Projectiles);
        Assert.Equal(16, flying.TicksLeft + 1);
        world.ScriptKillUnit(target.Id); // nothing to stop it
        log.AddRange(Run(world, 40));
        Assert.Empty(world.Projectiles);
        Assert.Equal(16, flying.Age); // it left the map on the tick its lifetime of 16 would have ended (its last tick left is not counted down)
        Assert.Equal(1, flying.TicksLeft);
        Assert.Empty(log.OfType<ProjectileImpact>());
        Assert.Equal(10_000, bystander.Hp);
        Assert.True(shooter.IsAlive);
    }

    [Fact]
    public void An_instant_shot_whose_ammunition_has_a_radius_hits_as_an_area_wave()
    {
        var shell = Weapon(ShotFlight.Instant, damage: 100, ammoType: 4, lineOfFire: true, area: 3);
        var (world, shooter, target) = Duel(shell, distance: 4);
        var beside = world.SpawnUnit("BESIDE", 2, FixVec2.CellCenter(14, 12), stats: Standing());
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        var log = Run(world, 2);
        Assert.Equal(SimWorld.WavePhaseOfShots, Assert.Single(world.Projectiles).Phase); // the wave, not a direct hit
        log.AddRange(Run(world, 20));
        Assert.Empty(world.Projectiles);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == beside.Id); // two cells from the hit: inside the radius

        // At a point with nothing on it: the wave starts there all the same.
        var world2 = World();
        var shooter2 = world2.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(shell));
        var beside2 = world2.SpawnUnit("BESIDE", 2, FixVec2.CellCenter(14, 12), stats: Standing());
        world2.Issue(new FireAtPointCommand(1, [shooter2.Id], 14, 10));
        var log2 = Run(world2, 22);
        Assert.Contains(log2.OfType<UnitDamaged>(), d => d.UnitId == beside2.Id);
    }

    [Fact]
    public void A_shot_at_a_ground_point_has_the_shooters_experience_in_its_damage_and_its_delay()
    {
        var gun = Weapon(ShotFlight.Instant, damage: 100, delay: 20, ammoType: 4, lineOfFire: true);
        var world = World();
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(gun));
        var dummy = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(14, 10), stats: Standing());
        world.SetExperienceLevel(shooter, 4); // +40 % damage, −40 % shoot delay
        world.Issue(new FireAtPointCommand(1, [shooter.Id], 14, 10));
        var log = new List<SimEvent>();
        for (var i = 0; i < 60 && !log.OfType<WeaponFired>().Any(); i++)
            log.AddRange(Run(world, 1));
        Assert.Single(log.OfType<WeaponFired>());
        Assert.Equal(12, shooter.Weapons[0].Cooldown); // 20 − 20 × 40 / 100 (the shots at a point come once a cycle, so the delay is read off the weapon)
        var hit = Assert.Single(log.OfType<UnitDamaged>(), d => d.UnitId == dummy.Id);
        Assert.Equal(140, hit.Amount); // 100 + 100 × 40 / 100
    }

    [Fact]
    public void A_snapshot_with_an_absurd_damage_count_or_time_is_clamped_when_it_is_restored()
    {
        var (world, _, _) = Duel(Weapon(ShotFlight.Straight, damage: 50, speed: 16, ammoType: 13), distance: 6, flat: false);
        Run(world, 3);
        Assert.Single(world.Projectiles);
        // The barrels fired are at least one and at most the weapon's (1 here).
        Assert.Equal(1, Assert.Single(Copy(world, s => s.Projectiles[0].Count = int.MaxValue).Projectiles).Count);
        Assert.Equal(1, Assert.Single(Copy(world, s => s.Projectiles[0].Count = int.MinValue).Projectiles).Count);
        Assert.Equal(1, Assert.Single(Copy(world, s => s.Projectiles[0].Count = 0).Projectiles).Count);
        // The damage is not negative (it would heal) and not beyond a sane maximum.
        Assert.Equal(0, Assert.Single(Copy(world, s => s.Projectiles[0].Damage = int.MinValue).Projectiles).Damage);
        Assert.Equal(1_000_000, Assert.Single(Copy(world, s => s.Projectiles[0].Damage = int.MaxValue).Projectiles).Damage);
        // A beam has dealt between nothing and its damage; the ticks of a phase are those of the lifetime at most.
        var dealt = Assert.Single(Copy(world, s => { s.Projectiles[0].Damage = 80; s.Projectiles[0].Dealt = int.MaxValue; }).Projectiles);
        Assert.Equal(80, dealt.Dealt);
        Assert.Equal(0, Assert.Single(Copy(world, s => { s.Projectiles[0].Damage = 80; s.Projectiles[0].Dealt = int.MinValue; }).Projectiles).Dealt);
        Assert.Equal(0, Assert.Single(Copy(world, s => s.Projectiles[0].PhaseTicks = int.MinValue).Projectiles).PhaseTicks);
        Assert.Equal(20 * 60 * SimWorld.TicksPerSecond, Assert.Single(Copy(world, s => s.Projectiles[0].PhaseTicks = int.MaxValue).Projectiles).PhaseTicks);
        // A bomb falls at its speed, whatever the snapshot says.
        var bomb = Assert.Single(Copy(world, s =>
        {
            s.Projectiles[0].Flight = (int)ShotFlight.Bomb;
            s.Projectiles[0].Velocity = [0, 0, -1];
        }).Projectiles);
        Assert.Equal(-Fix.FromRatio(16, 256), bomb.VelocityUp);

        // An ion ball with a huge count and damage: no hull damage ends the loop of a hit, so an unclamped count would never end it.
        var ion = new WeaponStats
        {
            Id = "ION", Range = Fix.FromInt(8), Damage = 100, ShootDelay = 400, Flight = ShotFlight.Straight, MissileSpeed = 64, AmmoType = 13, Energy = true,
            Effect = WeaponEffect.Disable, ShieldPiercing = true, MountHeight = Fix.FromRatio(1, 5),
        };
        var (ionWorld, _, ionTarget) = Duel(ion, distance: 6, flat: false);
        Run(ionWorld, 3);
        Assert.Single(ionWorld.Projectiles);
        var wild = Copy(ionWorld, s => { s.Projectiles[0].Count = int.MaxValue; s.Projectiles[0].Damage = int.MaxValue; });
        Assert.Equal(1, Assert.Single(wild.Projectiles).Count);
        Run(wild, 60); // no hang: the ball arrives
        Assert.Empty(wild.Projectiles);
        Assert.True(wild.Find(ionTarget.Id)!.Electronics > 0);
    }

    // ---------------------------------------------------------------- beams at a point, the shell's last tick, the beam's own target

    [Fact]
    public void A_beam_fired_at_a_point_behind_a_hill_strikes_the_unit_before_the_hill_with_its_whole_damage()
    {
        // The unit before the ridge lets the shot go (PointInReach); the point lies behind the ridge, where another unit stands.
        var laser = Weapon(ShotFlight.Beam, damage: 100, beamTicks: 20, ammoType: 1, lineOfFire: true, range: 12);
        var world = Hilly(Ridge);
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(laser));
        var inLine = world.SpawnUnit("ENEMY", 2, FixVec2.CellCenter(12, 10), stats: Standing());
        var behind = world.SpawnUnit("BEHIND", 2, FixVec2.CellCenter(20, 10), stats: Standing());
        world.Issue(new FireAtPointCommand(1, [shooter.Id], 20, 10));
        var log = Run(world, 25);
        Assert.Single(log.OfType<WeaponFired>());
        var hit = Assert.Single(log.OfType<UnitDamaged>(), d => d.UnitId == inLine.Id);
        Assert.Equal(100, hit.Amount); // the whole damage at once
        Assert.Equal(inLine.Id, Assert.Single(log.OfType<ProjectileImpact>()).TargetId);
        Assert.Equal(10_000, behind.Hp);
        Assert.Empty(world.Projectiles);
    }

    [Fact]
    public void A_shell_whose_aim_was_raised_after_the_launch_bursts_at_its_last_point_above_the_ground()
    {
        var gun = Weapon(ShotFlight.Ballistic, damage: 1500, speed: 32, ammoType: 7, area: 4, range: 32, pitch: 60);
        var (world, shooter, target) = Duel(gun, distance: 20);
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        Run(world, 3);
        var shell = Assert.Single(world.Projectiles);
        var path = shell.Path;
        world.ScriptKillUnit(target.Id); // no roof at the aim: only the ground meets the shell
        // The ground rises by a sixteenth of a cell everywhere: below the path's last point (at the aim, on the old ground), above the one before.
        var raise = Fix.FromRatio(16, 256);
        var last = path.At(path.Duration - 1);
        Assert.True(last.Height > raise, $"the point before the end is {last.Height.ToFloat()} high");
        world.Heights = new TerrainHeights(Size + 1, Size + 1, Enumerable.Repeat(16, (Size + 1) * (Size + 1)).ToArray());
        for (var i = 0; i < path.Duration + 10 && shell.Phase != SimWorld.WavePhaseOfShots; i++)
            world.Step();
        Assert.Equal(SimWorld.WavePhaseOfShots, shell.Phase);
        Assert.Equal(last.Position, shell.Position); // burst at its last point above the ground, not at the aim
        Assert.Equal(last.Height, shell.Height);
    }

    /// <summary>
    /// A beam that took over an enemy standing first in the line (as <see cref="A_beam_that_took_over_an_enemy_first_in_the_line_is_not_broken_by_the_turret_aiming_at_the_original_target"/>):
    /// the world, the shooter, the unit its turret was aimed at and the beam's own target.
    /// </summary>
    private static (SimWorld World, Unit Shooter, Unit Aimed, Unit InLine) TakenOverBeam()
    {
        var laser = Weapon(ShotFlight.Beam, damage: 100, beamTicks: 80, ammoType: 1, lineOfFire: true, range: 10);
        var world = World();
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(laser));
        var aimed = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(16, 10), stats: Standing());
        var inLine = world.SpawnUnit("ENEMY", 2, new FixVec2(Fix.FromRatio(27, 2), Fix.FromRatio(219, 20)), stats: Standing());
        world.Issue(new AttackCommand(1, [shooter.Id], aimed.Id));
        Run(world, 3);
        var beam = Assert.Single(world.Projectiles);
        Assert.Equal(inLine.Id, beam.TargetUnitId);
        Assert.Equal(aimed.Id, beam.AimTargetId);
        return (world, shooter, aimed, inLine);
    }

    [Fact]
    public void A_beam_that_took_over_an_enemy_in_the_line_holds_when_the_unit_its_turret_aimed_at_dies()
    {
        var (world, _, aimed, inLine) = TakenOverBeam();
        world.ScriptKillUnit(aimed.Id);
        var log = Run(world, 30);
        Assert.Empty(log.OfType<BeamEnded>()); // it follows its own target, which lives and is in reach
        Assert.Single(world.Projectiles);
        log.AddRange(Run(world, 60));
        Assert.Single(log.OfType<BeamEnded>());
        Assert.Equal(10_000 - 100, inLine.Hp); // the whole damage: the beam ran its time
    }

    [Fact]
    public void A_beam_that_took_over_an_enemy_in_the_line_holds_when_its_shooter_is_ordered_to_attack_that_enemy()
    {
        var (world, shooter, _, inLine) = TakenOverBeam();
        world.Issue(new AttackCommand(1, [shooter.Id], inLine.Id));
        var log = Run(world, 30);
        Assert.Equal(inLine.Id, shooter.TargetId);
        Assert.Empty(log.OfType<BeamEnded>()); // the beam's own target is no other target
        Assert.Single(world.Projectiles);
        log.AddRange(Run(world, 60));
        Assert.Single(log.OfType<BeamEnded>());
        Assert.Equal(10_000 - 100, inLine.Hp);
    }

    [Fact]
    public void A_shots_lifetime_is_capped_at_its_launch_as_when_it_is_restored()
    {
        // Range 100 at Speed 1: 100 × 4/3 × 256 = 34133 ticks uncapped, above the 20 minutes a restored shot may have left.
        var (world, _, _) = Duel(Weapon(ShotFlight.Straight, speed: 1, ammoType: 13, range: 100), distance: 4);
        Run(world, 3);
        var ball = Assert.Single(world.Projectiles);
        Assert.InRange(ball.TicksLeft, 1, 20 * 60 * SimWorld.TicksPerSecond);
        AssertContinuesIdentically(world, Copy(world), 30);
    }

    [Fact]
    public void An_anti_missile_weapon_reaches_with_its_experience_extra_range()
    {
        // A ball flies east along y = 10; the anti-missile weapon stands 3 cells off its line, beyond its range of 2 cells.
        // Level 5 adds 2 cells (EXPERIENCE_PARAM5 [5]), and the ball is shot down as it passes.
        foreach (var veteran in new[] { false, true })
        {
            var (world, shooter, target) = Duel(Weapon(ShotFlight.Straight, speed: 32, ammoType: 13, range: 24, interceptable: true), distance: 20);
            var sdi = new WeaponStats
            {
                Id = "SDI", Range = Fix.FromInt(2), Damage = 40, ShootDelay = 20, MagazineSize = 1, ReloadDelay = 10, Regenerates = true,
                AntiMissile = true, CanTargetAir = true,
            };
            var defender = world.SpawnUnit("SDI", 2, FixVec2.CellCenter(20, 13), stats: Standing(sdi));
            if (veteran)
                world.SetExperienceLevel(defender, 5);
            Assert.Equal(Fix.FromInt(veteran ? 4 : 2), world.RangeOf(defender, sdi));
            world.Issue(new AttackCommand(1, [shooter.Id], target.Id)); // not at the defender, which stands nearer
            var log = Run(world, 200);
            Assert.Single(log.OfType<WeaponFired>());
            Assert.Equal(veteran ? 1 : 0, log.OfType<MissileIntercepted>().Count());
            Assert.Equal(veteran ? 0 : 1, log.OfType<UnitDamaged>().Count(d => d.UnitId == target.Id));
        }
    }

    [Fact]
    public void A_rocket_leaves_at_its_barrels_pitch()
    {
        foreach (var pitch in new[] { 0, 16 })
        {
            var (world, _, target) = Duel(Weapon(ShotFlight.Rocket, speed: 40, ammoType: 6, pitch: pitch), distance: 6, flat: false);
            Run(world, 1);
            var rocket = Assert.Single(world.Projectiles);
            if (rocket.Age == 0)
                Run(world, 1);
            Assert.Equal(1, rocket.Age);
            if (pitch == 0)
                Assert.Equal(Fix.Zero, rocket.VelocityUp); // the shipped launchers: level at first
            else
                Assert.True(rocket.VelocityUp > Fix.Zero, $"{rocket.VelocityUp} up on its first tick"); // BarrelBetaAngle 16: it climbs
            var log = Run(world, 120);
            Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == target.Id);
        }
    }

    // ---------------------------------------------------------------- buildings in delivery, the dive's speed, the ground hit, long flights

    [Fact]
    public void An_anti_air_rocket_meets_a_building_hanging_in_its_delivery_at_its_height()
    {
        // The hull hangs 768 below its transporter, which starts 4096 above the ground: 13 cells up at first, lower each tick.
        var carrier = new UnitStats { MaxHp = 600, Movement = MovementClass.Air, VehicleSpeed = 5, Speed = Fix.Zero };
        var post = new UnitStats
        {
            MaxHp = 600, Cost = 100, BuildTicks = 500, Speed = Fix.Zero, BodyTop = Fix.FromRatio(1, 4),
            Structure = new StructureStats { Footprint = FootprintShape.Single, DeliveredBy = "LCUBU" },
        };
        var rocket = Weapon(ShotFlight.Rocket, damage: 20, speed: 40, ammoType: 6, guidance: 4, range: 20, air: true);
        var world = World();
        world.StatsResolver = type => type switch { "LCUBU" => carrier, "LCPOST" => post, _ => Standing(rocket) };
        world.SetMoney(1, 5000);
        world.Issue(new BuildCommand(1, [], "LCPOST", 14, 10, 0));
        Run(world, 1);
        var hull = world.Units.Single(u => u.TypeId == "LCPOST");
        Assert.True(hull is { InDelivery: true, IsAirborne: true });
        var flight = Assert.Single(world.DeliveryFlights);
        Assert.Equal(Fix.FromRatio(flight.BuildingHeight, 256), world.HeightOf(hull));
        Assert.True(world.HeightOf(hull) > Fix.FromInt(12));

        var shooter = world.SpawnUnit("SHOOTER", 2, FixVec2.CellCenter(10, 10), stats: Standing(rocket));
        world.Issue(new AttackCommand(2, [shooter.Id], hull.Id));
        var log = Run(world, 200);
        Assert.Contains(log.OfType<WeaponFired>(), f => f.UnitId == shooter.Id);
        // It meets the hull up in the air (not the ground under it) and deals its damage: the hull is hurt, or shot down and falling.
        var impact = log.OfType<ProjectileImpact>().First();
        Assert.Equal(hull.Id, impact.TargetId);
        Assert.True(impact.Height > Fix.FromInt(5), $"hit {impact.Height.ToFloat()} above the ground");
        Assert.Contains(log.OfType<UnitDamaged>(), d => d.UnitId == hull.Id);
        Assert.True(hull.Hp < SimWorld.DeliveryHullHp || flight.Falling);
    }

    [Fact]
    public void A_shell_dives_at_its_speed_in_space()
    {
        // Speed 32 (an eighth of a cell a tick) over 20 cells of flat ground: the dive's step per tick, measured in space here
        // and not from the path's own tick count, is the speed within one position unit (1/256 cell).
        var speed = Fix.FromRatio(32, 256);
        var path = new BallisticPath(FixVec2.CellCenter(10, 10), Fix.Zero, FixVec2.CellCenter(30, 10), Fix.Zero, speed, false, 60 << 8);
        var first = path.ClimbTicks + path.WaitTicks;
        for (var tick = first; tick < path.Duration; tick++)
        {
            var (from, fromHeight) = path.At(tick);
            var (to, toHeight) = path.At(tick + 1);
            double dx = Cells(to.X - from.X), dy = Cells(to.Y - from.Y), dz = Cells(toHeight - fromHeight);
            var step = System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
            Assert.InRange(step, Cells(speed) - 1.0 / 256, Cells(speed) + 1.0 / 256);
            Assert.True(dz < 0, $"tick {tick} does not go down");
        }

        var (end, endHeight) = path.At(path.Duration);
        Assert.Equal(FixVec2.CellCenter(30, 10), end);
        Assert.Equal(Fix.Zero, endHeight);

        static double Cells(Fix value) => value.Raw / (double)Fix.OneRaw;
    }

    [Fact]
    public void A_direct_shell_ending_on_a_far_cell_of_a_large_building_misses_it_and_one_at_its_position_hits()
    {
        // A building on three cells (27-29, 10) whose position is the centre of (29, 10): a shell aimed at (27, 10) ends two cells
        // from it, and the ground hit takes an object only within half a cell of its position (0x49D8B0, 0x498770).
        foreach (var (aimX, struck) in new[] { (27, false), (29, true) })
        {
            var world = World();
            var gun = Weapon(ShotFlight.Ballistic, damage: 500, speed: 32, ammoType: 7, range: 32, pitch: 60);
            var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(gun));
            var building = world.SpawnStructure("WALL", 3, (29, 10), 0,
                new UnitStats { MaxHp = 10_000, Speed = Fix.Zero, Structure = new StructureStats(), BodyTop = Fix.FromRatio(1, 4) },
                [(27, 10), (28, 10), (29, 10)]);
            world.Issue(new FireAtPointCommand(1, [shooter.Id], aimX, 10));
            var log = new List<SimEvent>();
            for (var i = 0; i < 1000 && !log.OfType<ProjectileImpact>().Any(); i++)
                log.AddRange(Run(world, 1));
            var impact = Assert.Single(log.OfType<ProjectileImpact>());
            Assert.Equal((aimX, 10), impact.At.Cell);
            Assert.Equal(struck ? building.Id : 0, impact.TargetId);
            Assert.Equal(struck, building.Hp < 10_000);
        }
    }

    [Fact]
    public void A_snapshot_of_a_shell_flying_longer_than_twenty_minutes_continues_identically()
    {
        // Speed 1 (1/256 cell a tick) over 80 cells: the path takes more than the 24000 ticks a restored straight shot may have
        // left, and a save past that tick must not cut the shell's age.
        const int size = 100;
        var world = new SimWorld(new NavGrid(size, size), seed: 11) { Heights = new TerrainHeights(size + 1, size + 1, new int[(size + 1) * (size + 1)]) };
        var gun = Weapon(ShotFlight.Ballistic, damage: 500, speed: 1, ammoType: 7, range: 100, delay: 100_000, pitch: 60);
        var stats = new UnitStats { MaxHp = 10_000, Speed = Fix.Zero, Weapons = [gun], BodyTop = Fix.FromRatio(1, 4), SightRadius = 2 };
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(5, 50), stats: stats);
        world.Issue(new FireAtPointCommand(1, [shooter.Id], 85, 50));
        for (var i = 0; i < 20 && world.Projectiles.Count == 0; i++)
            world.Step();
        var shell = Assert.Single(world.Projectiles);
        var maxShotTicks = 20 * 60 * SimWorld.TicksPerSecond;
        Assert.True(shell.Path.Duration > maxShotTicks + 100, $"the path takes {shell.Path.Duration} ticks");
        while (shell.Age < maxShotTicks + 50)
            world.Step();

        var snapshot = System.Text.Json.JsonSerializer.Deserialize<WorldSnapshot>(System.Text.Json.JsonSerializer.Serialize(world.CaptureSnapshot()))!;
        var copy = new SimWorld(new NavGrid(size, size), seed: 11) { StatsResolver = _ => stats, Heights = world.Heights };
        copy.ApplySnapshot(snapshot);
        Assert.Equal(shell.Age, Assert.Single(copy.Projectiles).Age);
        AssertContinuesIdentically(world, copy, shell.Path.Duration - shell.Age + 5);
        Assert.Empty(world.Projectiles); // it has burst (a direct hit: no wave)
    }
}
