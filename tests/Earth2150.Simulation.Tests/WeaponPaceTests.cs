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
        int charges = 1, int recharge = 0, bool supply = false, int rounds = 1, ShotFlight flight = ShotFlight.Legacy, int ammoType = 0,
        bool lineOfFire = false, int range = 6, bool antiMissile = false, int slot = 0, bool reAims = true) => new()
    {
        Slot = slot, AntiMissile = antiMissile, Flight = flight, AmmoType = ammoType, LineOfFire = lineOfFire, MountHeight = lineOfFire ? Fix.FromRatio(1, 5) : Fix.Zero,
        Id = "PACED", Range = Fix.FromInt(range), Damage = damage, ShootDelay = System.Math.Max(System.Math.Max(delay, beam), 5),
        BaseShootDelay = delay, BeamTicks = beam, HoldsBeam = holds, RecheckTicks = WeaponPace.OriginalRecheckTicks, ReAimsOnMove = reAims,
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

    [Theory]
    [InlineData(20, 0, false, 22)] // chain gun
    [InlineData(5, 0, false, 11)] // plasma
    [InlineData(0, 20, true, 32)] // laser
    [InlineData(12, 8, true, 31)] // LC electro cannon
    [InlineData(5, 8, true, 20)] // LCWSL2
    public void The_interval_at_a_still_target_is_what_the_weapon_fires_at(int delay, int beam, bool holds, int interval)
    {
        var weapon = Paced(delay, beam, holds);
        Assert.Equal(interval, WeaponPace.IntervalAtStillTarget(weapon));
        var hand = new WeaponStats { Id = "GUN", Range = Fix.FromInt(6), Damage = 10, ShootDelay = 20 };
        Assert.Equal(20, WeaponPace.IntervalAtStillTarget(hand)); // without the pace: its shoot delay
    }

    [Fact]
    public void An_anti_missile_weapon_fires_by_its_shoot_delay_alone_until_it_gets_the_pace()
    {
        // The port's anti-missile loop (issue #84) has neither the look nor the beam hold yet.
        Assert.Equal(20, WeaponPace.IntervalAtStillTarget(Paced(20, antiMissile: true)));
        Assert.Equal(20, WeaponPace.IntervalAtStillTarget(Paced(10, 20, holds: true, antiMissile: true)));
    }

    [Fact]
    public void A_held_beam_keeps_tracking_a_target_that_walks_across_its_range()
    {
        // The turret turns during the hold too: a frozen one would be off the target within a few ticks, and the beam broken off.
        var (world, shooter, target) = Duel(Paced(12, 100, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1));
        var log = new List<SimEvent>();
        for (var i = 0; i < 20 && !log.OfType<WeaponFired>().Any(); i++)
        {
            world.Step();
            log.AddRange(world.Events);
        }

        Assert.Single(log.OfType<WeaponFired>());
        world.Issue(new MoveCommand(2, [target.Id], 10, 14));
        for (var i = 0; i < 103; i++)
        {
            world.Step();
            log.AddRange(world.Events);
        }

        Assert.Equal((10, 14), target.Position.Cell);
        Assert.NotEqual(0, shooter.Weapons[0].TurretYaw); // it followed the target round
        Assert.Single(log.OfType<BeamEnded>());
        Assert.Equal(1_000_000 - 100, target.Hp); // the whole damage: the beam ran its time
    }

    [Fact]
    public void The_interval_of_a_weapon_without_a_beam_follows_the_shoot_delay_the_port_fires_by()
    {
        // The port fires such a weapon by ShootDelay = max(ShootDelay, TimeOfShoot, 5), the rules' delay is only the beam weapon's.
        var weapon = new WeaponStats { Id = "SLOW", Range = Fix.FromInt(6), Damage = 10, BaseShootDelay = 12, ShootDelay = 25, RecheckTicks = WeaponPace.OriginalRecheckTicks };
        Assert.Equal(33, WeaponPace.IntervalAtStillTarget(weapon)); // 25 ticks wait for three looks
    }

    [Fact]
    public void A_held_beam_whose_target_walks_out_of_range_breaks_off_with_its_beam()
    {
        // The beam breaks off half a cell beyond the range (SimWorld.Projectiles); the hold ends with it, as the original's held-beam
        // state checks the range every tick (0x4505B9-0x4505CB): the delay less the ticks the hold still had, and the weapon aims anew.
        var (world, shooter, target) = Duel(Paced(150, 100, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1));
        var weapon = shooter.Weapons[0];
        var log = new List<SimEvent>();
        for (var i = 0; i < 20 && weapon.BeamHold == 0; i++)
            world.Step();
        Assert.True(weapon.BeamHold > 0);
        world.Issue(new MoveCommand(2, [target.Id], 10, 22));
        var heldBefore = 0;
        for (var i = 0; i < 100 && !log.OfType<BeamEnded>().Any(); i++)
        {
            heldBefore = weapon.BeamHold;
            world.Step();
            log.AddRange(world.Events);
        }

        Assert.Single(log.OfType<BeamEnded>());
        Assert.True(weapon.BeamHold > 0, "the hold is still there on the tick the beam broke off"); // the weapon sees it one tick later
        Assert.Equal(-1, weapon.BeamTargetId);
        var held = weapon.BeamHold;
        world.Step();
        Assert.True(held > 2, "the beam broke off well before its end");
        Assert.Equal(0, weapon.BeamHold);
        Assert.Equal(0, weapon.BeamTargetId);
        Assert.Equal(150 - (held - 1), weapon.Cooldown); // the delay less the ticks it still had when it was cut (the rule of 0x4509FB; the port's mark -1 counts in full)
        Assert.False(weapon.Aimed);
        Assert.Equal(heldBefore, held + 1); // the hold ran one tick on the tick the beam broke off
    }

    [Fact]
    public void A_beam_that_ran_its_time_keeps_the_weapon_aimed_and_waits_for_the_next_look()
    {
        var (world, shooter, _) = Duel(Paced(12, 8, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1));
        var weapon = shooter.Weapons[0];
        for (var i = 0; i < 20 && weapon.BeamHold == 0; i++)
            world.Step();
        for (var i = 0; i < 20 && weapon.BeamHold > 0; i++)
            world.Step();
        Assert.Equal(0, weapon.BeamHold);
        Assert.Equal(0, weapon.BeamTargetId);
        Assert.True(weapon.Aimed);
        Assert.Equal(WeaponPace.OriginalRecheckTicks - 1, weapon.Wake);
    }

    [Fact]
    public void A_snapshot_with_extreme_weapon_values_is_clamped_and_the_game_runs_on()
    {
        var (world, _, _) = Duel(Paced(12, 8, holds: true));
        for (var i = 0; i < 10; i++)
            world.Step();
        var snapshot = world.CaptureSnapshot();
        var entry = snapshot.Entities.First(e => e.Type == "A");
        entry.Activity ??= new EntityActivity();
        entry.Activity.Weapons = "99999999999,-5,99999999999,9999999,1,-99999999999," +
                                 $"{long.MinValue},{long.MaxValue},{long.MinValue},{long.MaxValue},{long.MinValue},999999,{long.MinValue},{long.MinValue}";
        var restored = World();
        restored.StatsResolver = type => world.Units.First(u => u.TypeId == type).Stats;
        restored.ApplySnapshot(snapshot);
        var weapon = restored.Units.First(u => u.TypeId == "A").Weapons[0];
        Assert.Equal(0, weapon.Cooldown);
        Assert.InRange(weapon.Wake, 0, WeaponPace.OriginalRecheckTicks - 1);
        Assert.InRange(weapon.BeamHold, 0, 8 + 1);
        Assert.Equal(WeaponPace.BeamCutEarly, weapon.BeamTargetId); // clamped to the lowest cut mark: the hold breaks off on its next tick
        for (var i = 0; i < 60; i++)
            restored.Step();
        Assert.Equal(0, weapon.BeamTargetId);

        // A weapon without a beam holds none, whatever a crafted save says.
        var plain = Duel(Paced(12));
        var plainSnapshot = plain.World.CaptureSnapshot();
        var plainEntry = plainSnapshot.Entities.First(e => e.Type == "A");
        plainEntry.Activity ??= new EntityActivity();
        plainEntry.Activity.Weapons = "0,0,0,0,1,0,0,0,0,0,0,5,7,0";
        var plainRestored = World();
        plainRestored.StatsResolver = type => plain.World.Units.First(u => u.TypeId == type).Stats;
        plainRestored.ApplySnapshot(plainSnapshot);
        var plainWeapon = plainRestored.Units.First(u => u.TypeId == "A").Weapons[0];
        Assert.Equal(0, plainWeapon.BeamHold);
        Assert.Equal(0, plainWeapon.BeamTargetId);

        // A battery weapon that is not full, restored with a wild recharge count: the count is clamped to the delay, so it does not
        // overflow on its next increment and the battery recharges normally.
        var batteryWorld = World();
        var batteryStats = new UnitStats { MaxHp = 1000, Weapons = [Paced(12, battery: true, charges: 3, recharge: 5)] };
        batteryWorld.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: batteryStats); // alone: the weapon only recharges
        var batterySnapshot = batteryWorld.CaptureSnapshot();
        var batteryEntry = batterySnapshot.Entities.First(e => e.Type == "A");
        batteryEntry.Ammo = [1];
        batteryEntry.Activity ??= new EntityActivity();
        batteryEntry.Activity.Weapons = $"0,0,{long.MaxValue}";
        var batteryRestored = World();
        batteryRestored.StatsResolver = _ => batteryStats;
        batteryRestored.ApplySnapshot(batterySnapshot);
        var batteryWeapon = batteryRestored.Units.First(u => u.TypeId == "A").Weapons[0];
        Assert.Equal(1, batteryWeapon.Ammo);
        Assert.Equal(5, batteryWeapon.RechargeTicks); // clamped to the recharge delay, not int.MaxValue
        for (var i = 0; i < 12; i++)
            batteryRestored.Step();
        Assert.Equal(3, batteryWeapon.Ammo);

        // Rounds restored within the magazine, and a self-refilling magazine (a reload delay without a battery or supply) that is short of
        // a salvo refilled as the shot that leaves it short would (ConsumeShot): it is never ready otherwise, and nothing else refills it.
        var magazine = new WeaponStats
        {
            Id = "MAG", Range = Fix.FromInt(6), Damage = 10, ShootDelay = 12, RecheckTicks = WeaponPace.OriginalRecheckTicks,
            Projectiles = 2, MagazineSize = 4, ReloadDelay = 30, ShieldPiercing = true,
        };
        WeaponState Restored(WeaponStats stats, int ammo)
        {
            var source = World();
            var unitStats = new UnitStats { MaxHp = 1000, Weapons = [stats] };
            source.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: unitStats);
            var saved = source.CaptureSnapshot();
            saved.Entities.First(e => e.Type == "A").Ammo = [ammo];
            var target = World();
            target.StatsResolver = _ => unitStats;
            target.ApplySnapshot(saved);
            return target.Units.First(u => u.TypeId == "A").Weapons[0];
        }

        Assert.Equal(4, Restored(magazine, 1).Ammo); // short of the salvo of 2: refilled
        Assert.Equal(4, Restored(magazine, -3).Ammo);
        Assert.Equal(4, Restored(magazine, 99999).Ammo); // clamped to the magazine
        Assert.Equal(2, Restored(magazine, 2).Ammo); // a whole salvo stays as it was
        Assert.False(SimWorld.LacksSalvo(Restored(magazine, 1)));
        Assert.Equal(3, Restored(Paced(12, battery: true, charges: 3, recharge: 5), 99999).Ammo); // a battery too is clamped, not refilled
        Assert.Equal(0, Restored(Paced(12, battery: true, charges: 3, recharge: 5), -4).Ammo);

        // A malformed entry (not numbers, an empty one) is skipped, as the rest of the weapons' text.
        entry.Activity.Weapons = "1,x,3";
        var skipped = World();
        skipped.StatsResolver = type => world.Units.First(u => u.TypeId == type).Stats;
        skipped.ApplySnapshot(snapshot);
        entry.Activity.Weapons = ";";
        var empty = World();
        empty.StatsResolver = type => world.Units.First(u => u.TypeId == type).Stats;
        empty.ApplySnapshot(snapshot);
        Assert.Equal(0, empty.Units.First(u => u.TypeId == "A").Weapons[0].Wake);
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

    /// <summary>Steps until the weapon's hold breaks off; the hold it had before that step and the delay it was given.</summary>
    private static (int HeldBefore, int Cooldown) BreakOf(SimWorld world, WeaponState weapon)
    {
        for (var i = 0; i < 100; i++)
        {
            var held = weapon.BeamHold;
            world.Step();
            if (held > 0 && weapon.BeamHold == 0)
                return (held, weapon.Cooldown);
        }

        return (0, 0);
    }

    [Fact]
    public void A_beam_whose_target_dies_subtracts_the_same_one_less_whether_the_beam_or_another_unit_killed_it()
    {
        // The weapon finds the dead target in its own tick, whichever projectile or shot killed it, and subtracts the counter as of its
        // tick less one (the port's own bookkeeping of the rule of 0x4509FB, delay 150 less the ticks the beam had left). The tick it
        // finds the target dead can differ (an instant shot from a unit earlier in the list kills it in the weapons phase and is
        // noticed that tick, the others a tick later; the original's object order is not read); here the kill by the beam and the kill
        // by a shot are both noticed in the same way, so the two delays are the same formula.
        var beam = Paced(150, 100, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1);
        var (byBeam, beamShooter, _) = Duel(beam, targetHp: 10); // the beam's third part kills it
        var (heldByBeam, cooldownByBeam) = BreakOf(byBeam, beamShooter.Weapons[0]);
        Assert.True(heldByBeam > 5, "the beam broke off well before its end");
        // The kill gave the shooter experience, which shortens the delay it starts (0x4502A6).
        var beamDelay = 150 - 150 * byBeam.BonusOf(beamShooter.ExperienceLevel).ShootDelayPercent / 100;
        Assert.Equal(beamDelay - (heldByBeam - 2), cooldownByBeam);

        var (byShot, shooter, target) = Duel(beam, targetHp: 500);
        var weapon = shooter.Weapons[0];
        for (var i = 0; i < 20 && weapon.BeamHold == 0; i++)
            byShot.Step();
        Assert.True(weapon.BeamHold > 5);
        byShot.SpawnUnit("K", 1, FixVec2.CellCenter(12, 12), stats: new UnitStats { MaxHp = 1000, Weapons = [Paced(20, damage: 1000)] });
        var (heldByShot, cooldownByShot) = BreakOf(byShot, weapon);
        Assert.Null(byShot.Find(target.Id));
        Assert.True(heldByShot > 5, "the beam broke off well before its end");
        Assert.Equal(150 - (heldByShot - 2), cooldownByShot);
    }

    [Fact]
    public void A_quarter_cell_turns_the_weapon_again_along_x_and_height_at_it_and_along_y_beyond_it()
    {
        var weapon = new WeaponState(Paced(20));
        var from = FixVec2.CellCenter(10, 10);
        var to = FixVec2.CellCenter(13, 10);
        WeaponPace.Aim(weapon, 7, from, Fix.Zero, to, Fix.Zero);
        var quarter = WeaponPace.MoveTolerance;
        var bit = Fix.FromRaw(1);

        Assert.False(WeaponPace.Moved(weapon, from, Fix.Zero, to + new FixVec2(quarter - bit, Fix.Zero), Fix.Zero));
        Assert.True(WeaponPace.Moved(weapon, from, Fix.Zero, to + new FixVec2(quarter, Fix.Zero), Fix.Zero));

        WeaponPace.Aim(weapon, 7, from, Fix.Zero, to, Fix.Zero);
        Assert.False(WeaponPace.Moved(weapon, from + new FixVec2(Fix.Zero, quarter), Fix.Zero, to, Fix.Zero));
        Assert.True(WeaponPace.Moved(weapon, from + new FixVec2(Fix.Zero, quarter + bit), Fix.Zero, to, Fix.Zero));

        WeaponPace.Aim(weapon, 7, from, Fix.Zero, to, Fix.Zero);
        Assert.True(WeaponPace.Moved(weapon, from, Fix.Zero, to, quarter));

        // The shooter's own height counts as well (the original compares its full position, 0x44F850-0x44F8FC).
        WeaponPace.Aim(weapon, 7, from, Fix.Zero, to, Fix.Zero);
        Assert.False(WeaponPace.Moved(weapon, from, quarter - bit, to, Fix.Zero));
        Assert.True(WeaponPace.Moved(weapon, from, quarter, to, Fix.Zero));
        Assert.Equal(quarter, weapon.AimFromHeight); // the new reference, kept only because it counted
    }

    [Fact]
    public void A_small_move_does_not_become_the_reference_so_slow_drift_adds_up()
    {
        var weapon = new WeaponState(Paced(20));
        var from = FixVec2.CellCenter(10, 10);
        var to = FixVec2.CellCenter(13, 10);
        var step = new FixVec2(WeaponPace.MoveTolerance / 2 + Fix.FromRaw(1), Fix.Zero);
        WeaponPace.Aim(weapon, 7, from, Fix.Zero, to, Fix.Zero);
        Assert.False(WeaponPace.Moved(weapon, from + step, Fix.Zero, to, Fix.Zero));
        Assert.Equal(from, weapon.AimFrom); // not stored: a smaller move goes on without it (0x44FB45)
        Assert.True(WeaponPace.Moved(weapon, from + step + step, Fix.Zero, to, Fix.Zero)); // the two steps together reach a quarter cell
    }

    [Fact]
    public void The_move_check_survives_positions_whose_difference_overflows()
    {
        // WeaponPace.Moved itself must survive extreme positions: from − AimFrom may be long.MinValue (0 − long.MinValue wraps to it
        // too), whose Math.Abs throws. A restored aim point is clamped now (RestoredPoint), but a unit's own position from a save is
        // the unclamped input that reaches it.
        var weapon = new WeaponState(Paced(20));
        var min = Fix.FromRaw(long.MinValue);
        var low = new FixVec2(min, min);
        WeaponPace.Aim(weapon, 7, FixVec2.Zero, Fix.Zero, FixVec2.Zero, Fix.Zero);
        Assert.True(WeaponPace.Moved(weapon, low, min, FixVec2.Zero, Fix.Zero)); // the difference is long.MinValue in X, Y and height
        WeaponPace.Aim(weapon, 7, low, min, FixVec2.Zero, Fix.Zero);
        Assert.True(WeaponPace.Moved(weapon, FixVec2.Zero, Fix.Zero, FixVec2.Zero, Fix.Zero));
        WeaponPace.Aim(weapon, 7, FixVec2.Zero, Fix.Zero, FixVec2.Zero, Fix.Zero);
        Assert.True(WeaponPace.Moved(weapon, FixVec2.Zero, Fix.Zero, low, min)); // and the target's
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

        // A salvo larger than the whole battery (no shipped weapon) never fires: a charge is wanted for every barrel (0x44FD3D).
        Assert.True(SimWorld.LacksSalvo(new WeaponState(Paced(20, projectiles: 3, battery: true, charges: 2))));
    }

    [Fact]
    public void A_magazine_weapon_without_a_battery_or_supply_fires_whole_salvos_and_refills_after_the_last_one()
    {
        // The balance option EnergyAmmoModel "magazine": rounds, then a reload after the shot that leaves less than a salvo.
        var magazine = new WeaponStats
        {
            Id = "MAG", Range = Fix.FromInt(6), Damage = 10, ShootDelay = 20, Projectiles = 3, MagazineSize = 7, ReloadDelay = 50, ShieldPiercing = true,
        };
        Assert.False(SimWorld.LacksSalvo(new WeaponState(magazine)));
        Assert.True(SimWorld.LacksSalvo(new WeaponState(new WeaponStats { Id = "SMALL", Range = Fix.FromInt(6), Damage = 10, Projectiles = 3, MagazineSize = 2, ReloadDelay = 50 })));
        // Hand-made weapons without a reload (a magazine of one, several barrels) are not held back.
        Assert.False(SimWorld.LacksSalvo(new WeaponState(new WeaponStats { Id = "HAND", Range = Fix.FromInt(6), Damage = 10, Projectiles = 3, MagazineSize = 1, ReloadDelay = 0 })));

        var (world, shooter, _) = Duel(magazine);
        var weapon = shooter.Weapons[0];
        var shots = 0;
        for (var i = 0; i < 400; i++)
        {
            world.Step();
            shots += world.Events.OfType<WeaponFired>().Count(f => f.UnitId == shooter.Id);
            Assert.Contains(weapon.Ammo, new[] { 7, 4 }); // never a part salvo of 1 or 2 rounds left standing
        }

        Assert.True(shots >= 4, $"fired {shots} shots"); // two salvos per magazine: the refill came after the second, and went on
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
        var (one, shooter, target) = Duel(Paced(12, 8, holds: true));
        for (var i = 0; i < 100 && shooter.Weapons[0].BeamHold == 0; i++)
            one.Step();
        for (var i = 0; i < 2; i++)
            one.Step(); // two ticks into the hold
        var held = shooter.Weapons[0];
        Assert.True(held.BeamHold > 0, "the beam is held when the snapshot is taken");
        Assert.Equal(target.Id, held.BeamTargetId);
        Assert.True(held.Aimed);
        var json = JsonSerializer.Serialize(one.CaptureSnapshot());
        var restored = World();
        restored.StatsResolver = type => one.Units.First(u => u.TypeId == type).Stats;
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(one.StateHash(), restored.StateHash());
        var back = restored.Units.First(u => u.TypeId == "A").Weapons[0];
        Assert.Equal((held.BeamHold, held.BeamTargetId, held.AimFromHeight), (back.BeamHold, back.BeamTargetId, back.AimFromHeight));
        for (var i = 0; i < 200; i++)
        {
            one.Step();
            restored.Step();
            Assert.True(one.StateHash() == restored.StateHash(), $"diverged at tick {one.Tick}");
        }
    }

    // ---------------------------------------------------------------- the season (it sets the units' base laser heat)

    [Fact]
    public void The_season_is_saved_and_hashed_without_any_super_weapon()
    {
        var stats = new UnitStats { MaxHp = 1000, CalorificCapacity = 300 };
        SimWorld Make()
        {
            var w = World();
            w.Season = 0; // winter: the world's default is 3
            w.SpawnUnit("HOT", 1, FixVec2.CellCenter(10, 10), stats: stats);
            return w;
        }

        var winter = Make();
        for (var i = 0; i < 20; i++)
            winter.Step();
        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(winter.CaptureSnapshot()))!;
        Assert.Null(snapshot.SuperWeapons); // nothing of the super weapons to carry it
        Assert.Equal(0, snapshot.Season);

        var restored = World();
        restored.StatsResolver = _ => stats;
        Assert.Equal(3, restored.Season);
        restored.ApplySnapshot(snapshot);
        Assert.Equal(0, restored.Season);
        Assert.Equal(winter.StateHash(), restored.StateHash());
        for (var i = 0; i < 100; i++)
        {
            winter.Step();
            restored.Step();
            Assert.True(winter.StateHash() == restored.StateHash(), $"diverged at tick {winter.Tick}");
        }

        // The season is part of the state hash.
        var volcanic = World();
        volcanic.Season = 5;
        var frozen = World();
        frozen.Season = 0;
        Assert.NotEqual(volcanic.StateHash(), frozen.StateHash());
    }

    [Fact]
    public void A_snapshot_from_before_the_season_was_carried_keeps_it_with_the_super_weapons_and_clamps_it()
    {
        var stats = new UnitStats { MaxHp = 1000, CalorificCapacity = 300 };
        var world = World();
        world.SpawnUnit("HOT", 1, FixVec2.CellCenter(10, 10), stats: stats);
        var snapshot = world.CaptureSnapshot();
        snapshot.Season = null;
        snapshot.SuperWeapons = new SuperWeaponsSnapshot { Season = 5 };
        var old = World();
        old.StatsResolver = _ => stats;
        old.ApplySnapshot(snapshot);
        Assert.Equal(5, old.Season);

        snapshot.Season = 99;
        var clamped = World();
        clamped.StatsResolver = _ => stats;
        clamped.ApplySnapshot(snapshot);
        Assert.Equal(7, clamped.Season);
    }

    // ---------------------------------------------------------------- a beam held on the unit it was fired at

    private static UnitStats Standing(params WeaponStats[] weapons) => new()
    {
        MaxHp = 10_000, Speed = Fix.Zero, Weapons = weapons, BodyTop = Fix.FromRatio(1, 4), SightRadius = 30,
        AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))],
    };

    /// <summary>
    /// A laser aimed at a unit at the end of its range with an enemy standing first in the line of fire: the beam is fired at that
    /// enemy, not at the unit the weapon aims at. Returns the world with the beam held, the weapon, the aimed unit and the one in the line.
    /// </summary>
    private static (SimWorld World, WeaponState Weapon, Unit Aimed, Unit InLine) RedirectedBeam()
    {
        var laser = Paced(12, 80, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1, lineOfFire: true, range: 10);
        var world = new SimWorld(new NavGrid(40, 40), seed: 11) { Heights = new TerrainHeights(41, 41, new int[41 * 41]) };
        var shooter = world.SpawnUnit("SHOOTER", 1, FixVec2.CellCenter(10, 10), stats: Standing(laser));
        var aimed = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(16, 10), stats: Standing());
        var inLine = world.SpawnUnit("ENEMY", 2, new FixVec2(Fix.FromRatio(27, 2), Fix.FromRatio(219, 20)), stats: Standing());
        world.Issue(new AttackCommand(1, [shooter.Id], aimed.Id));
        var weapon = shooter.Weapons[0];
        for (var i = 0; i < 20 && weapon.BeamHold == 0; i++)
            world.Step();
        Assert.True(weapon.BeamHold > 0);
        Assert.Equal(aimed.Id, weapon.AimedAt);
        Assert.Equal(inLine.Id, weapon.BeamTargetId); // the shot went to the enemy first in the line
        return (world, weapon, aimed, inLine);
    }

    [Fact]
    public void A_beam_redirected_to_an_enemy_in_the_line_breaks_off_when_that_enemy_dies()
    {
        var (world, weapon, aimed, inLine) = RedirectedBeam();
        world.ScriptKillUnit(inLine.Id);
        world.Step();
        Assert.Equal(0, weapon.BeamHold); // counted as held to the end, the weapon aims anew (0x4509FB)
        Assert.Equal(0, weapon.BeamTargetId);
        Assert.False(weapon.Aimed);
        Assert.True(aimed.IsAlive); // the unit the turret was aimed at is not what the beam was held on
    }

    [Fact]
    public void A_beam_redirected_to_an_enemy_in_the_line_holds_when_the_unit_the_weapon_aims_at_dies()
    {
        var (world, weapon, aimed, inLine) = RedirectedBeam();
        world.ScriptKillUnit(aimed.Id);
        for (var i = 0; i < 10; i++)
            world.Step();
        Assert.True(weapon.BeamHold > 0); // it follows its own target, which lives
        Assert.Equal(inLine.Id, weapon.BeamTargetId);
        Assert.True(inLine.IsAlive);
    }

    [Fact]
    public void A_beam_still_held_on_a_unit_breaks_off_when_it_dies_after_the_order_changed_to_fire_at_a_point()
    {
        var (world, weapon, aimed, inLine) = RedirectedBeam();
        var shooter = world.Units.First(u => u.TypeId == "SHOOTER");
        world.Issue(new FireAtPointCommand(1, [shooter.Id], 10, 14));
        world.Step();
        Assert.True(weapon.BeamHold > 0); // held on the unit the shot was fired at, whatever the order
        Assert.Equal(inLine.Id, weapon.BeamTargetId);
        Assert.True(weapon.Cooldown > 0);

        world.ScriptKillUnit(inLine.Id);
        world.Step();
        Assert.Equal(0, weapon.BeamHold); // counted as held to the end (0x4509FB): the delay less the ticks it had left, at least 0
        Assert.Equal(0, weapon.BeamTargetId);
        Assert.Equal(0, weapon.Cooldown);
        Assert.True(aimed.IsAlive);
    }

    [Fact]
    public void A_beam_that_ran_its_time_sets_the_delay_of_the_shooters_experience_not_the_one_pending_from_the_shot()
    {
        // ShootDelay 60, beam 8: the shot leaves 60 pending. The shooter gains −40 % shoot delay during the hold, and the
        // original sets the delay after the hold anew (0x4502A6): 36, not the 51 left of the old one.
        var (world, shooter, _) = Duel(Paced(60, 8, holds: true));
        var weapon = shooter.Weapons[0];
        for (var i = 0; i < 40 && weapon.BeamHold == 0; i++)
            world.Step();
        Assert.True(weapon.BeamHold > 0);
        world.SetExperienceLevel(shooter, 4); // −40 % shoot delay
        for (var i = 0; i < 20 && weapon.BeamHold > 0; i++)
            world.Step();
        Assert.Equal(0, weapon.BeamHold);
        Assert.Equal(36, weapon.Cooldown);
    }

    [Fact]
    public void A_hold_kept_through_the_removal_of_a_lower_hard_point_breaks_off_on_the_weapons_next_tick()
    {
        // Two lasers on hard points 0 and 1; the weapon of hard point 0 is removed at once and the other takes index 0. Every beam of
        // the tower breaks off on the type change, but the one of the kept weapon (index 1) is found by an index that is gone, and the
        // beam of the removed one (index 0) is not held on the kept weapon's target: Refit cuts the hold it keeps. The first laser
        // holds its beam on the unit aimed at, the second (which traces the line of fire) on an enemy standing in its line.
        var first = Paced(12, 80, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1, range: 10);
        var second = Paced(12, 80, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1, lineOfFire: true, range: 10, slot: 1);
        UnitStats Tower(params WeaponStats[] weapons) => new()
        {
            MaxHp = 10_000, Speed = Fix.Zero, Weapons = weapons, Structure = new StructureStats(), BodyTop = Fix.FromRatio(1, 4), SightRadius = 30,
            AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))],
        };
        var both = Tower(first, second);
        var lone = Tower(second);
        var world = new SimWorld(new NavGrid(40, 40), seed: 11) { Heights = new TerrainHeights(41, 41, new int[41 * 41]) };
        world.StatsResolver = type => type == "TWIN # L1 L1" ? both : type == "TWIN # - L1" ? lone : Standing();
        world.PartResolver = id => id switch
        {
            "TWIN" => new PartInfo { Id = "TWIN", Line = ["TWIN"], Slots = [0x30, 0x30] },
            "L1" => new PartInfo { Id = "L1", Line = ["L1"], PlugType = 0x30, IsWeapon = true },
            _ => null,
        };
        var tower = world.SpawnStructure("TWIN # L1 L1", 1, (10, 10), 0, both, [(10, 10)]);
        var aimed = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(16, 10), stats: Standing());
        var inLine = world.SpawnUnit("ENEMY", 2, new FixVec2(Fix.FromRatio(27, 2), Fix.FromRatio(219, 20)), stats: Standing());
        world.Issue(new AttackCommand(1, [tower.Id], aimed.Id));
        for (var i = 0; i < 40 && !tower.Weapons.All(w => w.BeamHold > 0); i++)
            world.Step();
        Assert.All(tower.Weapons, w => Assert.True(w.BeamHold > 10));
        Assert.Equal(aimed.Id, tower.Weapons[0].BeamTargetId);
        Assert.Equal(inLine.Id, tower.Weapons[1].BeamTargetId);

        world.Issue(new ChangeWeaponCommand(1, tower.Id, 0, ""));
        world.Step(); // the command applies before the weapons update: the cut mark is seen by the weapon's very tick
        Assert.Equal("TWIN # - L1", tower.TypeId);
        var kept = Assert.Single(tower.Weapons);
        Assert.Equal(0, kept.BeamHold); // the kept weapon did not go on holding a beam that was gone
    }

    [Fact]
    public void A_refit_that_keeps_the_type_keeps_the_beam_and_its_hold()
    {
        // A weapon change on a hard point already under its copula leaves the building's type as it is (the copula stays), so no beam
        // breaks off (BeamBroken) and the weapon that is kept goes on holding its beam: the hold is cut only when the type changes.
        var first = Paced(12, 80, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1, range: 10);
        var second = Paced(12, 80, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1, range: 10, slot: 1);
        UnitStats Tower(params WeaponStats[] weapons) => new()
        {
            MaxHp = 10_000, Speed = Fix.Zero, Weapons = weapons, Structure = new StructureStats(), BodyTop = Fix.FromRatio(1, 4), SightRadius = 30,
            AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))],
        };
        var both = Tower(first, second);
        var kept = Tower(first);
        var world = new SimWorld(new NavGrid(40, 40), seed: 11) { Heights = new TerrainHeights(41, 41, new int[41 * 41]) };
        world.StatsResolver = type => type == "TWIN # L1 L1" ? both : type == "TWIN # L1 COP" ? kept : Standing();
        world.PartResolver = id => id switch
        {
            "TWIN" => new PartInfo { Id = "TWIN", Line = ["TWIN"], Slots = [0x30, 0x30], BigCopula = "COP" },
            "COP" => new PartInfo { Id = "COP", Line = ["COP"], PlugType = 0x20 },
            "L1" => new PartInfo { Id = "L1", Line = ["L1", "L2"], PlugType = 0x30, IsWeapon = true, BuildTicks = 500 },
            "L2" => new PartInfo { Id = "L2", Line = ["L1", "L2"], PlugType = 0x30, IsWeapon = true, BuildTicks = 500 },
            _ => null,
        };
        var tower = world.SpawnStructure("TWIN # L1 L1", 1, (10, 10), 0, both, [(10, 10)]);
        var aimed = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(16, 10), stats: Standing());
        world.Issue(new AttackCommand(1, [tower.Id], aimed.Id));

        // The first change takes the second hard point under a copula: the type changes, the beam of the first weapon breaks off.
        world.Issue(new ChangeWeaponCommand(1, tower.Id, 1, "L2"));
        world.Step();
        Assert.Equal("TWIN # L1 COP", tower.TypeId);
        for (var i = 0; i < 200 && !(tower.Weapons[0].BeamHold > 10 && tower.Weapons[0].BeamTargetId == aimed.Id); i++)
            world.Step();
        Assert.True(tower.Weapons[0].BeamHold > 10, "the kept weapon holds a new beam");

        // The second change on the same hard point keeps the type: the weapon is rebuilt in place, the beam lives on.
        var held = tower.Weapons[0].BeamHold;
        world.Issue(new ChangeWeaponCommand(1, tower.Id, 1, "L1"));
        var log = new List<SimEvent>();
        for (var i = 0; i < 4; i++)
        {
            world.Step();
            log.AddRange(world.Events);
        }

        Assert.Equal("TWIN # L1 COP", tower.TypeId);
        Assert.True(tower.IsRefitting);
        Assert.Empty(log.OfType<BeamEnded>());
        Assert.Equal(aimed.Id, tower.Weapons[0].BeamTargetId);
        Assert.Equal(held - 4, tower.Weapons[0].BeamHold); // the same hold counting down, not a second beam fired after a break
    }

    [Fact]
    public void A_type_that_comes_back_to_the_one_a_beam_was_fired_under_does_not_keep_that_beam_alive()
    {
        // A = "TWIN # L1 COP" (a copula on hard point 1), B = "TWIN # L1 L2" (the change done). The first weapon fires a beam under A; the
        // refit countdown finishes the change (A -> B) after the projectiles; on the next tick a change restores A. The beam compared
        // only the type it was fired under, so it would see A again and live on beside a second one: the refit that changes the type
        // ends it itself.
        var first = Paced(12, 80, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1, range: 10);
        var second = Paced(12, 80, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1, range: 10, slot: 1);
        UnitStats Tower(params WeaponStats[] weapons) => new()
        {
            MaxHp = 10_000, Speed = Fix.Zero, Weapons = weapons, Structure = new StructureStats(), BodyTop = Fix.FromRatio(1, 4), SightRadius = 30,
            AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))],
        };
        var both = Tower(first, second);
        var copula = Tower(first);
        var world = new SimWorld(new NavGrid(40, 40), seed: 11) { Heights = new TerrainHeights(41, 41, new int[41 * 41]) };
        world.StatsResolver = type => type == "TWIN # L1 L1" || type == "TWIN # L1 L2" ? both : type == "TWIN # L1 COP" ? copula : Standing();
        world.PartResolver = id => id switch
        {
            "TWIN" => new PartInfo { Id = "TWIN", Line = ["TWIN"], Slots = [0x30, 0x30], BigCopula = "COP" },
            "COP" => new PartInfo { Id = "COP", Line = ["COP"], PlugType = 0x20 },
            "L1" => new PartInfo { Id = "L1", Line = ["L1", "L2"], PlugType = 0x30, IsWeapon = true, BuildTicks = 60 },
            "L2" => new PartInfo { Id = "L2", Line = ["L1", "L2"], PlugType = 0x30, IsWeapon = true, BuildTicks = 60 },
            _ => null,
        };
        var tower = world.SpawnStructure("TWIN # L1 L1", 1, (10, 10), 0, both, [(10, 10)]);
        var aimed = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(16, 10), stats: Standing());
        world.Issue(new AttackCommand(1, [tower.Id], aimed.Id));
        world.Issue(new ChangeWeaponCommand(1, tower.Id, 1, "L2"));
        world.Step();
        Assert.Equal("TWIN # L1 COP", tower.TypeId);
        for (var i = 0; i < 50 && !(tower.Weapons[0].BeamHold > 10 && tower.Weapons[0].BeamTargetId == aimed.Id); i++)
            world.Step();
        Assert.True(tower.IsRefitting);
        Assert.Contains(world.Projectiles, p => p.ShooterId == tower.Id && p.Flight == ShotFlight.Beam);

        // The countdown ends: the type is B, the beam is gone on that very tick.
        for (var i = 0; i < 100 && tower.TypeId != "TWIN # L1 L2"; i++)
            world.Step();

        Assert.Equal("TWIN # L1 L2", tower.TypeId);
        Assert.NotEmpty(world.Events.OfType<BeamEnded>()); // the events of the tick in which the type became B
        Assert.DoesNotContain(world.Projectiles, p => p.ShooterId == tower.Id);

        // The next tick restores A: no beam of the old kind comes back to life, and no weapon has two beams at once.
        world.Issue(new ChangeWeaponCommand(1, tower.Id, 1, "L1"));
        for (var i = 0; i < 30; i++)
        {
            world.Step();
            Assert.True(world.Projectiles.Count(p => p.ShooterId == tower.Id && p.Flight == ShotFlight.Beam && p.WeaponIndex == 0) <= 1);
            if (i == 0)
            {
                Assert.Equal("TWIN # L1 COP", tower.TypeId);
                Assert.DoesNotContain(world.Projectiles, p => p.ShooterId == tower.Id && p.Age > 1);
            }
        }
    }

    [Fact]
    public void A_hold_cut_by_a_refit_command_breaks_with_one_less_than_the_full_count_and_one_cut_by_the_refit_countdown_with_the_full_one()
    {
        var first = Paced(150, 80, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1, range: 10);
        var second = Paced(150, 80, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1, range: 10, slot: 1);
        UnitStats Tower(params WeaponStats[] weapons) => new()
        {
            MaxHp = 10_000, Speed = Fix.Zero, Weapons = weapons, Structure = new StructureStats(), BodyTop = Fix.FromRatio(1, 4), SightRadius = 30,
            AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))],
        };
        var both = Tower(first, second);
        var lone = Tower(second);
        var copula = Tower(first);
        var world = new SimWorld(new NavGrid(40, 40), seed: 11) { Heights = new TerrainHeights(41, 41, new int[41 * 41]) };
        world.StatsResolver = type => type switch
        {
            "TWIN # L1 L1" or "TWIN # L1 L2" => both,
            "TWIN # - L1" => lone,
            "TWIN # L1 COP" => copula,
            _ => Standing(),
        };
        world.PartResolver = id => id switch
        {
            "TWIN" => new PartInfo { Id = "TWIN", Line = ["TWIN"], Slots = [0x30, 0x30], BigCopula = "COP" },
            "COP" => new PartInfo { Id = "COP", Line = ["COP"], PlugType = 0x20 },
            "L1" => new PartInfo { Id = "L1", Line = ["L1", "L2"], PlugType = 0x30, IsWeapon = true, BuildTicks = 60 },
            "L2" => new PartInfo { Id = "L2", Line = ["L1", "L2"], PlugType = 0x30, IsWeapon = true, BuildTicks = 60 },
            _ => null,
        };

        // By a command: it applies before the weapons, so the weapon sees the cut in its own tick (the mark -2) and counts one less.
        var tower = world.SpawnStructure("TWIN # L1 L1", 1, (10, 10), 0, both, [(10, 10)]);
        var aimed = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(16, 10), stats: Standing());
        world.Issue(new AttackCommand(1, [tower.Id], aimed.Id));
        for (var i = 0; i < 40 && !tower.Weapons.All(w => w.BeamHold > 10); i++)
            world.Step();
        Assert.True(tower.Weapons[1].BeamHold > 10);
        var held = tower.Weapons[1].BeamHold;
        world.Issue(new ChangeWeaponCommand(1, tower.Id, 0, ""));
        world.Step();
        var kept = Assert.Single(tower.Weapons);
        Assert.Equal(0, kept.BeamHold);
        Assert.Equal(150 - (held - 2), kept.Cooldown); // the hold after this tick's decrement, less one

        // By the refit countdown, which runs after the weapons: the weapon sees the cut (the mark -1) on its next tick, and counts the
        // hold as it stands after that tick's decrement.
        var world2 = new SimWorld(new NavGrid(40, 40), seed: 11) { Heights = new TerrainHeights(41, 41, new int[41 * 41]) };
        world2.StatsResolver = world.StatsResolver;
        world2.PartResolver = world.PartResolver;
        var tower2 = world2.SpawnStructure("TWIN # L1 L1", 1, (10, 10), 0, both, [(10, 10)]);
        var aimed2 = world2.SpawnUnit("TARGET", 2, FixVec2.CellCenter(16, 10), stats: Standing());
        world2.Issue(new AttackCommand(1, [tower2.Id], aimed2.Id));
        world2.Issue(new ChangeWeaponCommand(1, tower2.Id, 1, "L2"));
        world2.Step();
        Assert.Equal("TWIN # L1 COP", tower2.TypeId);
        for (var i = 0; i < 50 && !(tower2.Weapons[0].BeamHold > 10 && tower2.Weapons[0].BeamTargetId == aimed2.Id); i++)
            world2.Step();
        Assert.True(tower2.IsRefitting);
        for (var i = 0; i < 100 && tower2.TypeId != "TWIN # L1 L2"; i++)
            world2.Step();
        Assert.Equal("TWIN # L1 L2", tower2.TypeId);
        var cut = tower2.Weapons[0];
        Assert.True(cut.BeamHold > 3, "the first weapon still held its beam when the countdown ended");
        Assert.Equal(WeaponPace.BeamCutLate, cut.BeamTargetId);
        var heldAfter = cut.BeamHold;
        world2.Step();
        Assert.Equal(0, cut.BeamHold);
        Assert.Equal(150 - (heldAfter - 1), cut.Cooldown);
    }

    /// <summary>
    /// The tick of the first shot, and of the one after the target moved a quarter cell along X on the tick before the second look:
    /// both counted from the first shot.
    /// </summary>
    private static (int Reference, int Next) ShotAfterTheTargetMoved(bool reAims)
    {
        var a = new UnitStats { MaxHp = 1000, Weapons = [Paced(5, reAims: reAims)] };
        var b = new UnitStats { MaxHp = 1_000_000 };
        var world = World();
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: a);
        world.SpawnUnit("B", 2, FixVec2.CellCenter(13, 10), stats: b);
        var steps = 0;
        var first = -1;
        while (first < 0 && steps < 100)
        {
            world.Step();
            steps++;
            if (world.Events.OfType<WeaponFired>().Any(f => f.UnitId == shooter.Id))
                first = steps;
        }

        Assert.True(first > 0);
        // The weapon looks 11 ticks after its shot: the target moves on the tick before.
        for (var i = 0; i < WeaponPace.OriginalRecheckTicks - 1; i++)
        {
            world.Step();
            Assert.DoesNotContain(world.Events, e => e is WeaponFired);
        }

        var snapshot = world.CaptureSnapshot();
        snapshot.Entities.First(e => e.Type == "B").X += WeaponPace.MoveTolerance.Raw;
        var moved = World();
        moved.StatsResolver = type => type == "A" ? a : b;
        moved.ApplySnapshot(snapshot);
        var shot = moved.Units.First(u => u.TypeId == "A");
        for (var i = 1; i <= 30; i++)
        {
            moved.Step();
            if (moved.Events.OfType<WeaponFired>().Any(f => f.UnitId == shot.Id))
                return (WeaponPace.OriginalRecheckTicks, WeaponPace.OriginalRecheckTicks - 1 + i);
        }

        return (WeaponPace.OriginalRecheckTicks, -1);
    }

    [Fact]
    public void A_weapon_whose_target_moved_a_quarter_cell_unaims_at_its_look_aims_again_and_fires_two_ticks_later()
    {
        // Look on the grid (11 ticks after the shot): the weapon sees the move and turns again (state 4) instead of firing; it faces the
        // target already, so it aims on the next tick (state 3) and looks on the one after that, off its old grid (0x44F6E4, 0x450160).
        var (grid, next) = ShotAfterTheTargetMoved(reAims: true);
        Assert.Equal(grid + 2, next);
    }

    [Fact]
    public void A_weapon_that_does_not_turn_again_on_a_move_keeps_its_look_grid()
    {
        var (grid, next) = ShotAfterTheTargetMoved(reAims: false);
        Assert.Equal(grid, next);
    }

    // ---------------------------------------------------------------- ground fire

    [Fact]
    public void A_weapon_firing_at_a_point_looks_every_eleven_ticks_while_the_script_arms_its_shot_once_a_cycle()
    {
        // The script owes the point one shot per 20-tick cycle (SimWorld.GroundShots); the weapon's wake counter runs on every tick
        // meanwhile (0x44F6E4), so its looks stay on the 11-tick grid and a delay of 20 gives shots 22 ticks apart, not 20 or later.
        var world = World();
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: new UnitStats { MaxHp = 1000, Weapons = [Paced(20)] });
        world.Issue(new FireAtPointCommand(1, [shooter.Id], 14, 10));
        var gaps = Gaps(Shots(world, shooter, 400));
        Assert.True(gaps.Count >= 8);
        Assert.All(gaps, g => Assert.Equal(22, g));
    }

    [Fact]
    public void The_same_point_ordered_on_the_other_layer_makes_the_weapon_aim_anew()
    {
        // The aim's key holds the layer: the same X and Y underground is another point than on the surface, so a weapon that aimed
        // at the one does not go on with its aim and its wake schedule when the order names the other.
        Assert.NotEqual(WeaponPace.PointKey(14, 10, SimWorld.SurfaceLayer), WeaponPace.PointKey(14, 10, SimWorld.UndergroundLayer));
        Assert.All([SimWorld.SurfaceLayer, SimWorld.UndergroundLayer], layer => Assert.True(WeaponPace.PointKey(14, 10, layer) < 0));

        var weapon = Paced(20);
        var stats = new UnitStats { MaxHp = 1000, Weapons = [weapon] };
        var world = World();
        world.SetUnderground(new NavGrid(40, 40));
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: stats);
        world.Issue(new FireAtPointCommand(1, [shooter.Id], 14, 10));
        var state = shooter.Weapons[0];
        for (var i = 0; i < 60 && !(state.Aimed && state.Wake > 0); i++)
            world.Step();
        Assert.True(state.Aimed && state.Wake > 0);
        Assert.Equal(WeaponPace.PointKey(14, 10, SimWorld.SurfaceLayer), state.AimedAt);

        // The shooter now stands in the tunnel below the same cell (its aim goes with it), and the order names the same X and Y there.
        var snapshot = world.CaptureSnapshot();
        snapshot.Entities.First(e => e.Type == "A").Layer = SimWorld.UndergroundLayer;
        var below = World();
        below.SetUnderground(new NavGrid(40, 40));
        below.StatsResolver = _ => stats;
        below.ApplySnapshot(snapshot);
        var restored = below.Units.First(u => u.TypeId == "A");
        Assert.Equal(SimWorld.UndergroundLayer, restored.Layer);
        var kept = restored.Weapons[0];
        Assert.Equal(WeaponPace.PointKey(14, 10, SimWorld.SurfaceLayer), kept.AimedAt);
        Assert.True(kept.Aimed && kept.Wake > 0);

        below.Issue(new FireAtPointCommand(1, [restored.Id], 14, 10, SimWorld.UndergroundLayer));
        below.Step();
        Assert.Equal(WeaponPace.PointKey(14, 10, SimWorld.UndergroundLayer), kept.AimedAt);
        Assert.True(kept.Aimed);
        Assert.Equal(0, kept.Wake); // aimed anew (state 4 → 3), not the old schedule counting down
    }

    [Fact]
    public void A_shot_armed_for_the_surface_is_not_fired_by_a_unit_a_teleport_moved_to_the_tunnel_before_its_look()
    {
        // The script arms the shot for the order's layer; the weapon may wait up to 11 ticks for its look, and a teleport can move
        // the unit to the other layer meanwhile. The armed shot then does not leave from there (the script's next cycle clears it).
        var stats = new UnitStats { MaxHp = 1000, Weapons = [Paced(20)] };
        var world = World();
        world.SetUnderground(new NavGrid(40, 40));
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: stats);
        world.Issue(new FireAtPointCommand(1, [shooter.Id], 14, 10));

        // Run on to a tick where the script has just armed a shot the weapon has not looked for yet (after the first shot, a cycle later).
        var fired = false;
        WorldSnapshot? armed = null;
        for (var i = 0; i < 200 && armed == null; i++)
        {
            world.Step();
            if (world.Events.OfType<WeaponFired>().Any(f => f.UnitId == shooter.Id))
                fired = true;
            if (fired && world.Events.All(e => e is not WeaponFired))
            {
                var snapshot = world.CaptureSnapshot();
                if (snapshot.Entities.First(e => e.Type == "A").Activity?.Script is { GroundShots: not 0 })
                    armed = snapshot;
            }
        }

        Assert.NotNull(armed);
        armed.Entities.First(e => e.Type == "A").Layer = SimWorld.UndergroundLayer; // the teleport
        var below = World();
        below.SetUnderground(new NavGrid(40, 40));
        below.StatsResolver = _ => stats;
        below.ApplySnapshot(armed);
        var restored = below.Units.First(u => u.TypeId == "A");
        Assert.Equal(SimWorld.UndergroundLayer, restored.Layer);

        // Without the check the look at the end of the wake would fire from the tunnel; the script's next cycle drops the shot.
        Assert.Empty(Shots(below, restored, 30));
    }

    // ---------------------------------------------------------------- a unit given to another player

    [Fact]
    public void A_repeated_attack_order_on_the_same_target_does_not_change_the_next_shot()
    {
        // A repeated order on the target the weapon already aims at never wakes it (0x44E9DD): the shots keep their ticks whether or not
        // the order is given again while the weapon waits for its look.
        List<int> Fired(bool repeat)
        {
            var (world, shooter, target) = Duel(Paced(20));
            var weapon = shooter.Weapons[0];
            world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
            var shots = new List<int>();
            var repeated = 0;
            for (var i = 0; i < 200; i++)
            {
                if (repeat && weapon.Aimed && weapon.Wake > 0)
                {
                    world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
                    repeated++;
                }

                world.Step();
                shots.AddRange(world.Events.OfType<WeaponFired>().Where(f => f.UnitId == shooter.Id).Select(f => f.Tick));
            }

            Assert.True(!repeat || repeated > 20, $"the order was repeated {repeated} times");
            return shots;
        }

        var plain = Fired(false);
        Assert.True(plain.Count >= 4);
        Assert.Equal(plain, Fired(true));
    }

    [Fact]
    public void A_unit_given_away_mid_hold_breaks_its_hold_on_its_next_tick_with_the_reduced_delay()
    {
        var (world, shooter, _) = Duel(Paced(150, 100, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1));
        var weapon = shooter.Weapons[0];
        for (var i = 0; i < 20 && weapon.BeamHold == 0; i++)
            world.Step();
        Assert.True(weapon.BeamHold > 10);
        var held = weapon.BeamHold;

        var given = world.ScriptTransferUnit(shooter.Id, 3)!;
        var copy = given.Weapons[0];
        Assert.Equal(held, copy.BeamHold); // the hold came along, marked cut: the beam belonged to the old entity
        Assert.Equal(WeaponPace.BeamCutEarly, copy.BeamTargetId); // given between two steps: before the next step's weapons
        Assert.True(copy.Aimed);
        world.Step();
        Assert.Equal(0, copy.BeamHold);
        Assert.Equal(0, copy.BeamTargetId);
        Assert.Equal(150 - (held - 2), copy.Cooldown); // the delay less the ticks the hold still had (0x4509FB), noticed in its own tick: the port's mark -2 subtracts one less
        Assert.False(copy.Aimed);
    }

    [Fact]
    public void A_unit_given_away_after_its_beam_broke_in_the_projectile_phase_keeps_the_full_count_not_one_tick_more_delay()
    {
        // The target runs out of range: the beam projectile cuts the hold in the projectile phase of that tick (the mark -1, the weapon
        // sees it on the next tick). A transfer after that step must not turn the mark into the command's -2, which would count one less.
        var world = World();
        var beam = Paced(150, 100, holds: true, damage: 100, flight: ShotFlight.Beam, ammoType: 1);
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: new UnitStats { MaxHp = 1000, Speed = Fix.Zero, Weapons = [beam] }); // stands: does not follow
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(13, 10), stats: new UnitStats { MaxHp = 1_000_000, Speed = Fix.FromInt(2) });
        var weapon = shooter.Weapons[0];
        for (var i = 0; i < 20 && weapon.BeamHold <= 10; i++)
            world.Step();
        Assert.True(weapon.BeamHold > 10);
        world.Issue(new MoveCommand(2, [target.Id], 22, 10));
        for (var i = 0; i < 60 && weapon.BeamTargetId != WeaponPace.BeamCutLate; i++)
            world.Step();
        Assert.Equal(WeaponPace.BeamCutLate, weapon.BeamTargetId);
        var held = weapon.BeamHold;
        Assert.True(held > 0);

        var copy = world.ScriptTransferUnit(shooter.Id, 3)!.Weapons[0];
        Assert.Equal(held, copy.BeamHold);
        Assert.Equal(WeaponPace.BeamCutLate, copy.BeamTargetId); // the earlier cut stays: not overwritten by the transfer's own mark
        world.Step();
        Assert.Equal(0, copy.BeamHold);
        Assert.Equal(150 - (held - 1), copy.Cooldown); // the counter as of the break, in full: the weapon saw the cut a tick after the beam
    }

    [Fact]
    public void A_unit_given_away_mid_wake_goes_on_waiting_for_its_look_and_keeps_its_battery_count()
    {
        var (world, shooter, _) = Duel(Paced(20, battery: true, charges: 5, recharge: 7));
        var weapon = shooter.Weapons[0];
        for (var i = 0; i < 40 && weapon.Cooldown == 0; i++)
            world.Step();
        Assert.True(weapon.Wake > 0 && weapon.Aimed, $"asleep after the shot (wake {weapon.Wake})");
        var (wake, ammo, recharge, aimedAt) = (weapon.Wake, weapon.Ammo, weapon.RechargeTicks, weapon.AimedAt);

        var copy = world.ScriptTransferUnit(shooter.Id, 3)!.Weapons[0];
        Assert.Equal((wake, ammo, recharge, aimedAt), (copy.Wake, copy.Ammo, copy.RechargeTicks, copy.AimedAt)); // the wait runs on, it did not start over
        Assert.True(copy.Aimed);
        Assert.Equal(weapon.AimTo, copy.AimTo);
    }

    [Fact]
    public void A_weapon_gets_the_ground_point_only_when_the_script_arms_its_shot_not_during_the_approach()
    {
        // Out of reach the unit drives in: its weapon does nothing meanwhile (the original hands it the point with the shot). The first
        // shot comes the tick after the one that armed it (aim, then look), not earlier and not on a look grid started by the drive.
        var world = World();
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10),
            stats: new UnitStats { MaxHp = 1000, Speed = Fix.FromInt(2), Weapons = [Paced(20)] });
        var weapon = shooter.Weapons[0];
        world.Issue(new FireAtPointCommand(1, [shooter.Id], 30, 10));
        int armed = -1, shot = -1;
        for (var i = 0; i < 600 && shot < 0; i++)
        {
            world.Step();
            if (armed < 0)
            {
                if (weapon.AimedAt != 0)
                    armed = (int)world.Tick;
                else
                    Assert.False(weapon.Aimed); // the approach: nothing aimed, no look running
            }

            if (world.Events.OfType<WeaponFired>().Any(f => f.UnitId == shooter.Id))
                shot = (int)world.Tick;
        }

        Assert.True(armed > 40, $"the unit drove in first (armed on tick {armed})");
        Assert.Equal(armed + 1, shot);
    }
}
