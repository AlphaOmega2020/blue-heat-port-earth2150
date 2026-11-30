using System.Text.Json;
using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The original's weapon pace (issue #89, Combat.WeaponPace, docs/formats/PAR.md "Weapon pace"): a look every 11 ticks,
/// a turn after a quarter cell's move, a held beam, whole salvos.
/// </summary>
public class WeaponPaceTests
{
    private static WeaponStats Paced(int delay, int beam = 0, bool holds = false, int damage = 10, int projectiles = 1, bool battery = false,
        int charges = 1, int recharge = 0, bool supply = false, int rounds = 1) => new()
    {
        Id = "PACED", Range = Fix.FromInt(6), Damage = damage, ShootDelay = System.Math.Max(System.Math.Max(delay, beam), 5),
        BaseShootDelay = delay, BeamTicks = beam, HoldsBeam = holds, RecheckTicks = WeaponPace.OriginalRecheckTicks, ReAimsOnMove = true,
        Projectiles = projectiles, Regenerates = battery, MagazineSize = battery ? charges : supply ? rounds : 1, ReloadDelay = recharge,
        NeedsSupply = supply, Energy = holds, ShieldPiercing = true,
    };

    private static SimWorld World() => new(new NavGrid(40, 40), seed: 5);

    private static (SimWorld World, Unit Shooter, Unit Target) Duel(WeaponStats weapon, int targetHp = 1_000_000)
    {
        var world = World();
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: new UnitStats { MaxHp = 1000, Weapons = [weapon] });
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(13, 10), stats: new UnitStats { MaxHp = targetHp, Speed = Fix.FromInt(2) });
        return (world, shooter, target);
    }

    /// <summary>The ticks the shooter fired at, over <paramref name="ticks"/> ticks.</summary>
    private static List<int> Shots(SimWorld world, Unit shooter, int ticks)
    {
        var fired = new List<int>();
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            foreach (var e in world.Events)
            {
                if (e is WeaponFired f && f.UnitId == shooter.Id)
                    fired.Add(f.Tick);
            }
        }

        return fired;
    }

    private static List<int> Gaps(List<int> shots) => shots.Zip(shots.Skip(1), (a, b) => b - a).ToList();

    [Theory]
    [InlineData(20, 22)] // chain guns, cannons: 20 ticks become 22
    [InlineData(5, 11)] // plasma
    [InlineData(10, 11)]
    [InlineData(11, 11)]
    [InlineData(12, 22)]
    [InlineData(13, 22)]
    [InlineData(26, 33)]
    [InlineData(40, 44)]
    public void An_aimed_weapon_at_a_still_target_fires_on_its_looks_every_eleven_ticks(int delay, int gap)
    {
        var (world, shooter, _) = Duel(Paced(delay));
        var gaps = Gaps(Shots(world, shooter, 200));
        Assert.True(gaps.Count >= 3);
        Assert.All(gaps, g => Assert.Equal(gap, g));
    }

    [Fact]
    public void Hand_made_weapons_without_the_pace_fire_every_shoot_delay()
    {
        var weapon = new WeaponStats { Id = "GUN", Range = Fix.FromInt(6), Damage = 10, ShootDelay = 20, ShieldPiercing = true };
        var (world, shooter, _) = Duel(weapon);
        Assert.All(Gaps(Shots(world, shooter, 200)), g => Assert.Equal(20, g));
    }

    [Fact]
    public void A_weapon_looks_on_the_tick_after_it_faces_its_target()
    {
        // The turret already faces the target: a weapon without the pace fires on the tick it picks it, one with the pace
        // aims on that tick and looks (and fires) on the next.
        var (world, shooter, _) = Duel(Paced(20));
        var hand = new WeaponStats { Id = "GUN", Range = Fix.FromInt(6), Damage = 10, ShootDelay = 20, ShieldPiercing = true };
        var (world2, shooter2, _) = Duel(hand);
        Assert.Equal(Shots(world2, shooter2, 30)[0] + 1, Shots(world, shooter, 30)[0]);
    }

    [Theory]
    [InlineData(0, 20, 32)] // ED lasers: ShootDelay 0, beam 20
    [InlineData(12, 8, 31)] // LC electro cannon (LCWSL1): 8 + 1 + 22
    [InlineData(5, 8, 20)] // LCWSL2: 8 + 1 + 11
    [InlineData(8, 8, 20)] // LC hero
    [InlineData(10, 20, 32)] // SDI's 20-tick beam
    public void A_beam_weapon_holds_its_beam_and_then_waits_its_delay_and_its_look(int delay, int beam, int gap)
    {
        var (world, shooter, _) = Duel(Paced(delay, beam, holds: true));
        var gaps = Gaps(Shots(world, shooter, 200));
        Assert.True(gaps.Count >= 3);
        Assert.All(gaps, g => Assert.Equal(gap, g));
    }

    [Fact]
    public void A_beam_broken_off_by_its_targets_death_counts_as_held_and_the_weapon_aims_anew()
    {
        var (world, shooter, target) = Duel(Paced(12, 20, holds: true, damage: 500), targetHp: 400);
        var shots = Shots(world, shooter, 5);
        Assert.Single(shots);
        Assert.Null(world.Find(target.Id));
        var weapon = shooter.Weapons[0];
        // The beam broke off on the tick after the kill with 19 of its ticks left: delay 12 − 19, at least 0 (0x4509FB).
        Assert.Equal(0, weapon.BeamHold);
        Assert.Equal(0, weapon.Cooldown);
        Assert.False(weapon.Aimed);

        var next = world.SpawnUnit("C", 2, FixVec2.CellCenter(12, 11), stats: new UnitStats { MaxHp = 1_000_000 });
        var tick = world.Tick;
        var again = Shots(world, shooter, 40);
        Assert.NotEmpty(again);
        Assert.True(again[0] - tick <= 4, $"fired {again[0] - tick} ticks after the new target came"); // aim, look: not the 33 of a full beam
        Assert.NotNull(world.Find(next.Id));
    }

    [Fact]
    public void A_quarter_cell_turns_the_weapon_again_along_x_and_height_at_it_and_along_y_beyond_it()
    {
        var weapon = new WeaponState(Paced(20));
        var from = FixVec2.CellCenter(10, 10);
        var to = FixVec2.CellCenter(13, 10);
        WeaponPace.Aim(weapon, 7, from, to, Fix.Zero);
        var quarter = WeaponPace.MoveTolerance;
        var bit = Fix.FromRaw(1);

        Assert.False(WeaponPace.Moved(weapon, from, to + new FixVec2(quarter - bit, Fix.Zero), Fix.Zero));
        Assert.True(WeaponPace.Moved(weapon, from, to + new FixVec2(quarter, Fix.Zero), Fix.Zero));

        WeaponPace.Aim(weapon, 7, from, to, Fix.Zero);
        Assert.False(WeaponPace.Moved(weapon, from + new FixVec2(Fix.Zero, quarter), to, Fix.Zero));
        Assert.True(WeaponPace.Moved(weapon, from + new FixVec2(Fix.Zero, quarter + bit), to, Fix.Zero));

        WeaponPace.Aim(weapon, 7, from, to, Fix.Zero);
        Assert.True(WeaponPace.Moved(weapon, from, to, quarter));
    }

    [Fact]
    public void A_weapon_fires_only_whole_salvos()
    {
        // A three-barrel battery weapon with four charges and no recharge: one salvo, and none with the one charge left (0x44FD3D).
        var (world, shooter, _) = Duel(Paced(20, projectiles: 3, battery: true, charges: 4, recharge: 1_000_000));
        Assert.Single(Shots(world, shooter, 100));
        Assert.Equal(1, shooter.Weapons[0].Ammo);

        // Five rounds in a two-barrel ammunition weapon: two salvos, then it counts as out of ammunition with one left.
        var (world2, shooter2, _) = Duel(Paced(20, projectiles: 2, supply: true, rounds: 5));
        Assert.Equal(2, Shots(world2, shooter2, 200).Count);
        Assert.Equal(1, shooter2.Weapons[0].Ammo);
        Assert.True(SimWorld.LacksSalvo(shooter2.Weapons[0]));
    }

    [Fact]
    public void The_damage_rating_counts_the_looks_and_the_beam()
    {
        // 220 ticks: a 20-tick weapon fires at 0, 22, ... 198 (10 shots), a laser (beam 20, delay 0) every 32 (7 shots).
        Assert.Equal(150, CombatMath.DamageOverTicks(Paced(20, damage: 15), 220));
        Assert.Equal(7 * 60, CombatMath.DamageOverTicks(Paced(0, 20, holds: true, damage: 60), 220));
        // Plasma (delay 5, battery 50 charges, one per 30 ticks): every 11 ticks while charged.
        Assert.Equal(20 * 25, CombatMath.DamageOverTicks(Paced(5, damage: 25, battery: true, charges: 50, recharge: 30), 220));
    }

    [Fact]
    public void Snapshots_carry_the_pace_and_a_held_beam_exactly()
    {
        var (one, _, _) = Duel(Paced(12, 8, holds: true));
        var (two, _, _) = Duel(Paced(12, 8, holds: true));
        for (var i = 0; i < 45; i++)
        {
            one.Step();
            two.Step();
        }

        Assert.Contains(one.Units, u => u.Weapons.Any(w => w.BeamHold > 0 || w.Wake > 0));
        var json = JsonSerializer.Serialize(one.CaptureSnapshot());
        var restored = World();
        restored.StatsResolver = type => one.Units.First(u => u.TypeId == type).Stats;
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(one.StateHash(), restored.StateHash());
        for (var i = 0; i < 200; i++)
        {
            one.Step();
            restored.Step();
            Assert.True(one.StateHash() == restored.StateHash(), $"diverged at tick {one.Tick}");
        }
    }
}
