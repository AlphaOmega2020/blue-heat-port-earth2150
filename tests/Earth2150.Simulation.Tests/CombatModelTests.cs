using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Shields, laser heat, ion/electro disabling, energy batteries, multi-barrel fire and regeneration (SimWorld.Combat).</summary>
public class CombatModelTests
{
    private static WeaponStats Gun(int damage = 40, bool energy = false, bool piercing = false, WeaponEffect effect = WeaponEffect.Damage,
        int delay = 10, int projectiles = 1) => new()
    {
        Id = "GUN", Range = Fix.FromInt(6), Damage = damage, ShootDelay = delay, Energy = energy, ShieldPiercing = piercing,
        Effect = effect, Projectiles = projectiles,
    };

    private static UnitStats Target(int hp = 1000, int armor = 0, int calorific = 0, int resist = 0, int regen = 0) =>
        new() { MaxHp = hp, Armor = armor, CalorificCapacity = calorific, DisableResist = resist, HpRegeneration = regen, Speed = Fix.FromInt(2) };

    private static readonly ShieldStats SmallShield = new() { Id = "SMALLGEN", Level = 0, Max = 600, RegenTicks = 20, Cost = 100, RequiredResearch = [7] };
    private static readonly ShieldStats SlowShield = new() { Id = "SLOWGEN", Max = 600, RegenTicks = 100000 };
    private static readonly ShieldStats BigShield = new() { Id = "BIGGEN", Level = 2, Max = 1800, RegenTicks = 10, Cost = 400, RequiredResearch = [8] };

    private static SimWorld World() => new(new NavGrid(40, 40), seed: 11);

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

    /// <summary>
    /// A duel; <paramref name="freezing"/> sets a winter midnight (−45 °C), where units hold no laser heat of the air's
    /// (SimWorld.BaseHeat), for the tests of the heat's own rules.
    /// </summary>
    private static (SimWorld World, Unit Shooter, Unit Victim) Duel(WeaponStats weapon, UnitStats victim, bool freezing = false)
    {
        var world = World();
        if (freezing)
        {
            world.Season = 0;
            world.ScriptSetTime(0);
        }

        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: new UnitStats { MaxHp = 100000, Weapons = [weapon] });
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(13, 10), stats: victim);
        return (world, shooter, target);
    }

    [Fact]
    public void Shields_absorb_energy_damage_but_not_physical_damage()
    {
        var (world, _, victim) = Duel(Gun(damage: 100, energy: true, delay: 400), Target());
        world.FitShield(victim, SlowShield);
        var log = Run(world, 12);
        Assert.Contains(log, e => e is UnitDamaged { Amount: 0 });
        Assert.Equal(1000, victim.Hp);
        Assert.Equal(500, victim.Shield); // energy hits drain one shield point per damage point (Earth2150.exe CActive::Hit)

        var (world2, _, victim2) = Duel(Gun(damage: 100, piercing: true, delay: 400), Target());
        world2.FitShield(victim2, SlowShield);
        Run(world2, 12);
        Assert.Equal(900, victim2.Hp);
        Assert.Equal(600, victim2.Shield);
    }

    [Fact]
    public void Hit_events_report_what_the_shield_absorbed_and_the_hit_effect()
    {
        // Presentation (shield bubble, heat glow) reads these fields; they never change the simulation.
        var (world, _, victim) = Duel(Gun(damage: 100, energy: true, effect: WeaponEffect.Heat, delay: 400), Target(calorific: 500));
        world.FitShield(victim, SlowShield);
        var hit = Run(world, 12).OfType<UnitDamaged>().First();
        Assert.Equal(100, hit.ShieldAbsorbed);
        Assert.Equal(WeaponEffect.Heat, hit.Effect);
        Assert.Equal("GUN", hit.WeaponId);

        var (world2, _, _) = Duel(Gun(damage: 100, piercing: true, delay: 400), Target());
        var hit2 = Run(world2, 12).OfType<UnitDamaged>().First();
        Assert.Equal(0, hit2.ShieldAbsorbed);
        Assert.Equal(100, hit2.Amount);
    }

    [Fact]
    public void Damage_beyond_the_shield_reaches_the_hull()
    {
        var (world, _, victim) = Duel(Gun(damage: 250, energy: true, delay: 15), Target());
        world.Combat = world.Combat with { ShieldDamagePercent = 100 };
        world.FitShield(victim, new ShieldStats { Id = "S", Max = 300, RegenTicks = 100000 });
        Run(world, 12); // first shot: 250 into the shield
        Assert.Equal(50, victim.Shield);
        Run(world, 10); // second shot: 50 absorbed, 200 to the hull
        Assert.Equal(0, victim.Shield);
        Assert.Equal(800, victim.Hp);

        // At the original's rate a 600-point shield stops 600 damage; the old assumption (300 %) stopped 200.
        var (world2, _, victim2) = Duel(Gun(damage: 250, energy: true, delay: 400), Target());
        world2.FitShield(victim2, SlowShield);
        Run(world2, 3);
        Assert.Equal(350, victim2.Shield);
        Assert.Equal(1000, victim2.Hp);

        var (world3, _, victim3) = Duel(Gun(damage: 250, energy: true, delay: 400), Target());
        world3.Combat = world3.Combat with { ShieldDamagePercent = 300 };
        world3.FitShield(victim3, SlowShield);
        Run(world3, 3);
        Assert.Equal(0, victim3.Shield);
        Assert.Equal(950, victim3.Hp);
    }

    [Fact]
    public void Lasers_heat_units_until_they_explode_and_leave_the_hull_intact()
    {
        var (world, shooter, victim) = Duel(Gun(damage: 120, energy: true, effect: WeaponEffect.Heat, delay: 20), Target(hp: 900, calorific: 300), freezing: true);
        var log = Run(world, 15);
        Assert.Equal(900, victim.Hp);
        Assert.InRange(victim.Temperature, 118, 120); // one beam, cooling one point per 10 ticks since
        log = Run(world, 60);
        Assert.Null(world.Find(victim.Id));
        Assert.Contains(log, e => e is UnitDestroyed d && d.UnitId == victim.Id && d.KillerId == shooter.Id);
    }

    [Fact]
    public void Heat_dissipates_one_point_every_ten_ticks()
    {
        var (world, _, victim) = Duel(Gun(damage: 120, energy: true, effect: WeaponEffect.Heat, delay: 100000), Target(hp: 900, calorific: 300), freezing: true);
        Run(world, 2);
        var hot = victim.Temperature;
        Assert.InRange(hot, 119, 120);
        world.Issue(new MoveCommand(2, [victim.Id], 35, 35));
        Run(world, 200);
        Assert.Equal(hot - 20, victim.Temperature);
        Run(world, 1000);
        Assert.Equal(0, victim.Temperature);
    }

    [Fact]
    public void A_unit_explodes_only_once_its_heat_exceeds_the_capacity()
    {
        var (world, _, victim) = Duel(Gun(damage: 120, energy: true, effect: WeaponEffect.Heat, delay: 100000), Target(hp: 900, calorific: 120), freezing: true);
        world.Combat = world.Combat with { CoolingIntervalTicks = 100000 };
        Run(world, 3);
        Assert.Equal(120, victim.Temperature);
        Assert.True(victim.IsAlive); // at the capacity, not above it
    }

    [Theory]
    [InlineData(3, 96, 30)] // summer day (09:00, the skirmish start)
    [InlineData(3, 180, 30)]
    [InlineData(3, 0, 15)] // summer night
    [InlineData(3, 70, 15)]
    [InlineData(3, 83, 22)] // warming: 15 + 15 × 13 / 25
    [InlineData(3, 195, 22)] // cooling: 15 + 15 × 15 / 30
    [InlineData(3, 211, 15)]
    [InlineData(0, 128, -27)] // winter noon
    [InlineData(0, 0, -45)]
    [InlineData(6, 128, 100)] // volcanic noon
    [InlineData(9, 128, 0)] // seasons past 7 count as 7 (city ruins)
    public void The_air_temperature_follows_the_season_and_the_time_of_day(int season, int step, int expected) =>
        Assert.Equal(expected, SimWorld.AmbientOf(season, step));

    [Fact]
    public void A_unit_no_laser_touched_is_not_shown_heated_when_the_air_cools_at_dusk()
    {
        // Summer: the air falls from 30 to 28 degrees when the clock's group changes from 180 to 184, and the floor drops with it at
        // once, while the unit's heat cools one point per 10 ticks: the surplus is not the lasers', and the presentation must not show it.
        var world = World();
        var unit = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: Target(calorific: 300));
        world.SetClockTick(183L * 64 - SimWorld.SolarClockStartTick); // the last step of the group 180
        Assert.Equal(183, world.ClockStep);
        Assert.Equal(30, world.AmbientTemperature);
        Assert.Equal(SimWorld.BaseHeat(300, 30), unit.Temperature);
        Assert.False(world.IsHeated(unit));
        var sawFall = false;
        for (var i = 0; i < 80; i++)
        {
            world.Step();
            if (world.ClockStep < 184)
                continue;
            sawFall = true;
            Assert.Equal(28, world.AmbientTemperature);
            Assert.False(world.IsHeated(unit), $"heated on tick {world.Tick} at {unit.Temperature}"); // heat 65 against the group's floor 63
        }

        Assert.True(sawFall);
        Assert.True(unit.Temperature < SimWorld.BaseHeat(300, 30)); // it cooled towards the new floor meanwhile
    }

    [Fact]
    public void Units_placed_before_the_clock_is_set_start_at_the_night_floor_after_ResetAirHeat()
    {
        // A level's units are placed at the default 09:00 and a campaign sets the clock afterwards (CampaignWorldLink.Create): a mission
        // that starts at night must not start its units at the day's warmth (summer, capacity 300: 65 instead of 52).
        var world = World();
        var unit = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: Target(calorific: 300));
        var noCapacity = world.SpawnUnit("B", 1, FixVec2.CellCenter(12, 10), stats: Target());
        Assert.Equal(SimWorld.BaseHeat(300, world.AmbientTemperature), unit.Temperature); // 09:00
        world.SetClockTick(0L - SimWorld.SolarClockStartTick); // midnight, before the first step
        Assert.Equal(0, world.ClockStep);
        var day = SimWorld.BaseHeat(300, SimWorld.AmbientOf(world.Season, 128));
        var night = SimWorld.BaseHeat(300, world.AmbientTemperature);
        Assert.True(night < day);
        Assert.Equal(day, unit.Temperature); // not touched by the clock alone: a running game follows the floor, setting up resets it

        world.ResetAirHeat();
        Assert.Equal(night, unit.Temperature);
        Assert.Equal(night, unit.UntouchedHeat);
        Assert.False(world.IsHeated(unit));
        Assert.Equal(0, noCapacity.Temperature);
        world.Step();
        Assert.Equal(night, unit.Temperature);
        Assert.Equal(night, unit.UntouchedHeat);
    }

    /// <summary>A world in the volcanic season 7 (0 °C by day, −45 °C at night) at <paramref name="step"/> of the clock.</summary>
    private static SimWorld DuskWorld(int step)
    {
        var world = World();
        world.Season = 7;
        world.SetClockTick(step * 64L - SimWorld.SolarClockStartTick);
        Assert.Equal(step, world.ClockStep);
        return world;
    }

    [Fact]
    public void A_building_no_laser_touched_is_never_shown_heated_through_the_whole_dusk_of_a_steep_season()
    {
        // Season 7 falls from 0 to −45 °C over steps 181-210: the floor of a 30000-capacity unit drops by about 130 points per clock
        // group, a unit cools 25.6 per group, so for minutes the heat is above the floor without any laser. The presentation's value
        // follows the floor and the cooling exactly.
        var world = DuskWorld(176);
        var building = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: Target(calorific: 30000));
        var lagged = false;
        while (world.ClockStep != 216)
        {
            world.Step();
            Assert.False(world.IsHeated(building), $"heated on step {world.ClockStep} at {building.Temperature} against {building.UntouchedHeat}");
            Assert.Equal(building.Temperature, building.UntouchedHeat);
            lagged |= building.Temperature > SimWorld.BaseHeat(30000, world.AmbientTemperature);
        }

        Assert.True(lagged, "the heat did lag the floor, the case the old look-back missed");
    }

    [Fact]
    public void A_laser_hit_at_dusk_stays_shown_until_the_heat_has_cooled_back_to_what_the_unit_holds_without_lasers()
    {
        var world = DuskWorld(190);
        var hit = Gun(damage: 500, energy: true, effect: WeaponEffect.Heat, delay: 100000);
        world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: new UnitStats { MaxHp = 100000, Weapons = [hit] });
        var victim = world.SpawnUnit("B", 2, FixVec2.CellCenter(13, 10), stats: Target(hp: 900, calorific: 30000));
        Run(world, 3);
        Assert.True(world.IsHeated(victim));
        Assert.InRange(victim.Temperature - victim.UntouchedHeat, 498, 500);
        for (var i = 0; i < 600; i++)
        {
            world.Step();
            Assert.True(world.IsHeated(victim), $"not heated on tick {world.Tick} at {victim.Temperature} against {victim.UntouchedHeat}");
            // The unit's heat above the laser's cools while its untouched value sits at the floor, so the surplus shrinks a little.
            Assert.True(victim.Temperature - victim.UntouchedHeat > 400, $"tick {world.Tick}: {victim.Temperature} against {victim.UntouchedHeat}");
        }

        // At a steady night the heat cools down to what it held without the laser, and then it is not shown.
        var (night, _, hot) = Duel(Gun(damage: 120, energy: true, effect: WeaponEffect.Heat, delay: 100000), Target(hp: 900, calorific: 300), freezing: true);
        Run(night, 3);
        Assert.True(night.IsHeated(hot));
        Assert.Equal(0, hot.UntouchedHeat);
        while (night.IsHeated(hot))
        {
            Assert.True(hot.Temperature > hot.UntouchedHeat);
            Run(night, 1);
            Assert.True(night.Tick < 5000, "it cooled down");
        }

        Assert.Equal(hot.UntouchedHeat, hot.Temperature);
    }

    [Fact]
    public void The_heat_without_lasers_is_presentation_only_and_the_state_hash_does_not_mix_it()
    {
        // The live unit still lags the floor at dusk; the snapshot carries its value, so a restored copy is not shown heated.
        var stats = Target(calorific: 30000);
        var world = DuskWorld(190);
        var unit = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: stats);
        Run(world, 700);
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<WorldSnapshot>(System.Text.Json.JsonSerializer.Serialize(world.CaptureSnapshot()))!;
        var restored = World();
        restored.StatsResolver = _ => stats;
        restored.ApplySnapshot(snapshot);
        var copy = restored.Units.Single();
        Assert.Equal(unit.Temperature, copy.Temperature);
        Assert.True(unit.UntouchedHeat > SimWorld.BaseHeat(30000, world.AmbientTemperature), "the live unit lags the floor");
        Assert.Equal(unit.UntouchedHeat, copy.UntouchedHeat);
        Assert.False(restored.IsHeated(copy));
        Assert.Equal(world.StateHash(), restored.StateHash());

        // An older snapshot has no value: the unit starts at the air's floor, or at its heat where lower. The two worlds differ in
        // UntouchedHeat alone and hash alike.
        foreach (var entity in snapshot.Entities)
            entity.Activity!.Untouched = null;
        var older = World();
        older.StatsResolver = _ => stats;
        older.ApplySnapshot(snapshot);
        Assert.Equal(System.Math.Min(unit.Temperature, SimWorld.BaseHeat(30000, older.AmbientTemperature)), older.Units.Single().UntouchedHeat);
        Assert.NotEqual(copy.UntouchedHeat, older.Units.Single().UntouchedHeat);
        Assert.Equal(world.StateHash(), older.StateHash());
    }

    [Fact]
    public void Units_hold_the_airs_heat_and_lasers_need_less_in_the_heat_of_the_day()
    {
        // (temperature + 45) × capacity / 345, rounded down (Earth2150.exe 0x410380).
        Assert.Equal(65, SimWorld.BaseHeat(300, 30));
        Assert.Equal(0, SimWorld.BaseHeat(300, -45));
        Assert.Equal(0, SimWorld.BaseHeat(0, 30));

        // A summer morning (30 °C): a capacity-300 unit starts at 65 and a 240-heat burst makes it explode.
        var (world, _, victim) = Duel(Gun(damage: 240, energy: true, effect: WeaponEffect.Heat, delay: 100000), Target(hp: 900, calorific: 300));
        Assert.Equal(30, world.AmbientTemperature);
        Assert.Equal(65, victim.Temperature);
        Run(world, 3);
        Assert.Null(world.Find(victim.Id));

        // The same burst in winter at night leaves it alive at 240, and it cools back down to the air's 0.
        var (cold, _, survivor) = Duel(Gun(damage: 240, energy: true, effect: WeaponEffect.Heat, delay: 100000), Target(hp: 900, calorific: 300), freezing: true);
        Run(cold, 3);
        Assert.True(survivor.IsAlive);
        Assert.InRange(survivor.Temperature, 239, 240);
        cold.Issue(new MoveCommand(2, [survivor.Id], 35, 35));
        Run(cold, 3000);
        Assert.Equal(0, survivor.Temperature);
    }

    [Fact]
    public void Heat_cools_no_further_than_the_airs_and_rises_with_it()
    {
        var (world, _, victim) = Duel(Gun(damage: 120, energy: true, effect: WeaponEffect.Heat, delay: 100000), Target(hp: 900, calorific: 300));
        Run(world, 2);
        Assert.InRange(victim.Temperature, 184, 185); // 65 of the air and one beam
        world.Issue(new MoveCommand(2, [victim.Id], 35, 35));
        Run(world, 2000);
        Assert.Equal(65, victim.Temperature); // back to the air's warmth, no lower

        // Night falls (15 °C): the unit keeps its heat until it cools down to the new floor of 52.
        world.ScriptSetTime(0);
        Run(world, 200);
        Assert.Equal(52, victim.Temperature);
        // The morning warms it again with the air (30 °C at 09:00).
        world.ScriptSetTime(96);
        Run(world, 1);
        Assert.Equal(65, victim.Temperature);
    }

    [Fact]
    public void A_laser_hit_on_the_tick_the_air_warms_adds_to_the_new_floor_not_the_old_one()
    {
        // Weapons run before the combat status raises the units' heat to the air's floor, so on the tick the clock warms the
        // air a hit must lift the unit to the new floor (65 at 30 °C) first: 65 + 240 explodes a capacity-300 unit, where
        // adding to the old floor (52 at 15 °C) would leave it alive at 292.
        var world = World();
        world.ScriptSetTime(0); // midnight, 15 °C: the victim is born at 52
        world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: new UnitStats
        {
            MaxHp = 100000, Weapons = [Gun(damage: 240, energy: true, effect: WeaponEffect.Heat, delay: 100000)],
        });
        var victim = world.SpawnUnit("B", 2, FixVec2.CellCenter(13, 10), stats: Target(hp: 900, calorific: 300));
        Assert.Equal(15, world.AmbientTemperature);
        Assert.Equal(52, victim.Temperature);

        world.ScriptSetTime(96); // the very next tick is a summer morning, 30 °C, before the first shot
        Assert.Equal(30, world.AmbientTemperature);
        var log = Run(world, 1);
        Assert.Contains(log, e => e is UnitDamaged d && d.UnitId == victim.Id); // the hit came on that tick
        Assert.Null(world.Find(victim.Id));
    }

    [Fact]
    public void Ion_hits_disable_without_damage_and_disabled_units_neither_move_nor_fire()
    {
        // 100 ion damage adds 1000 electronics damage; above DisableResist 200 the unit is disabled until it has
        // recovered 800 points at one per tick (40 s).
        var (world, shooter, victim) = Duel(Gun(damage: 100, energy: true, effect: WeaponEffect.Disable, delay: 100000), Target(hp: 500, resist: 200));
        Run(world, 3);
        Assert.Equal(500, victim.Hp);
        Assert.True(victim.IsDisabled);
        Assert.InRange(victim.Electronics, 997, 1000);
        Assert.InRange(victim.DisabledTicks, 797, 800);

        world.ScriptKillUnit(shooter.Id);
        world.Issue(new MoveCommand(2, [victim.Id], 30, 30));
        var before = victim.Position;
        Run(world, 700);
        Assert.Equal(before, victim.Position);
        Run(world, 120);
        Assert.False(victim.IsDisabled);
        Assert.NotEqual(before, victim.Position);
    }

    [Fact]
    public void Electronics_at_the_cap_stay_broken_unless_they_recover_by_themselves()
    {
        // Two small ion hits (2 × 1000) reach the cap of 1024: ED and UCS units stay disabled until repaired, LC units
        // (StoreableFlags bit 1) recover from it.
        var (world, shooter, victim) = Duel(Gun(damage: 100, energy: true, effect: WeaponEffect.Disable, delay: 5), Target(hp: 500, resist: 200));
        var lc = world.SpawnUnit("LC", 2, FixVec2.CellCenter(13, 11),
            stats: new UnitStats { MaxHp = 500, DisableResist = 200, ElectronicsRecover = true, Speed = Fix.FromInt(2) });
        Run(world, 40);
        world.ScriptKillUnit(shooter.Id);
        Run(world, 2);
        Assert.Equal(Unit.ElectronicsCap, victim.Electronics);
        Assert.True(victim.ElectronicsDestroyed);
        Assert.Equal(int.MaxValue, victim.DisabledTicks);
        Run(world, 2000);
        Assert.True(victim.IsDisabled);
        Assert.False(lc.IsDisabled);
        Assert.Equal(0, lc.Electronics);
    }

    [Fact]
    public void Electro_damages_the_hull_and_adds_its_damage_to_the_electronics()
    {
        var (world, _, victim) = Duel(Gun(damage: 30, energy: true, effect: WeaponEffect.DamageAndDisable, delay: 100000), Target(hp: 500, armor: 75, resist: 300));
        Run(world, 3);
        Assert.Equal(470, victim.Hp); // energy damage ignores armour
        Assert.InRange(victim.Electronics, 27, 30); // electro adds its damage once (ion ten times)
        Assert.False(victim.IsDisabled);

        // A fast electro stream outpaces the recovery (one point per tick) and jams the target.
        var (world2, _, victim2) = Duel(Gun(damage: 40, energy: true, effect: WeaponEffect.DamageAndDisable, delay: 5), Target(hp: 100000, resist: 300));
        Run(world2, 120);
        Assert.True(victim2.IsDisabled);
    }

    [Fact]
    public void Armour_applies_to_every_projectile_and_rounds_down()
    {
        // Two 15-damage bullets against 75 % armour: 3 + 3 (the salvo as one hit would give 7).
        var (world, _, victim) = Duel(Gun(damage: 15, piercing: true, projectiles: 2, delay: 100000), Target(armor: 75));
        Run(world, 3);
        Assert.Equal(994, victim.Hp);

        // Damage below 4 does nothing against 75 % armour (no minimum damage).
        var (world2, _, victim2) = Duel(Gun(damage: 3, piercing: true, delay: 100000), Target(armor: 75));
        var hit = Run(world2, 3).OfType<UnitDamaged>().Single();
        Assert.Equal(0, hit.Amount);
        Assert.Equal(1000, victim2.Hp);
    }

    [Fact]
    public void Area_damage_falls_off_linearly_over_the_hit_range_in_cells()
    {
        var bomb = new WeaponStats
        {
            Id = "BOMB", Range = Fix.FromInt(20), Damage = 1000, ShootDelay = 100000, ShieldPiercing = true, AreaRadius = Fix.FromInt(4),
        };
        var world = World();
        world.SpawnUnit("A", 1, FixVec2.CellCenter(8, 20), stats: new UnitStats { MaxHp = 100000, Weapons = [bomb] });
        var centre = world.SpawnUnit("B", 2, FixVec2.CellCenter(14, 20), stats: Target());
        var half = world.SpawnUnit("B", 2, FixVec2.CellCenter(14, 22), stats: Target());
        var edge = world.SpawnUnit("B", 2, FixVec2.CellCenter(14, 25), stats: Target());
        Run(world, 3);
        Assert.Equal(0, centre.Hp); // full damage at the impact point
        Assert.Equal(500, half.Hp); // 2 of 4 cells away: half
        Assert.Equal(1000, edge.Hp); // beyond 4 cells: nothing
    }

    [Fact]
    public void Full_fire_shoots_every_barrel_at_once()
    {
        var (world, _, victim) = Duel(Gun(damage: 25, projectiles: 2, delay: 400), Target());
        Run(world, 3);
        Assert.Equal(950, victim.Hp);
    }

    [Fact]
    public void Energy_batteries_fire_a_burst_then_recharge_one_charge_at_a_time()
    {
        var plasma = new WeaponStats
        {
            Id = "PLASMA", Range = Fix.FromInt(8), Damage = 10, ShootDelay = 5, Regenerates = true, MagazineSize = 10, ReloadDelay = 30, Energy = true,
        };
        // 10 charges at one shot per 5 ticks, then about one shot per 30 ticks as charges come back.
        Assert.Equal(100, CombatMath.DamageOverTicks(plasma, 50));
        Assert.InRange(CombatMath.DamageOverTicks(plasma, 200), 150, 170);

        var (world, shooter, target) = Duel(plasma, Target(hp: 100000));
        Run(world, 60);
        Assert.InRange(shooter.Weapons[0].Ammo, 0, 1);
        world.ScriptKillUnit(target.Id);
        Run(world, 30 * 10 + 10);
        Assert.Equal(10, shooter.Weapons[0].Ammo);
    }

    [Fact]
    public void Ammunition_weapons_pause_for_resupply_after_their_magazine()
    {
        var gun = new WeaponStats { Id = "CANNON", Range = Fix.FromInt(6), Damage = 10, ShootDelay = 10, MagazineSize = 3, ReloadDelay = 100 };
        Assert.Equal(30, CombatMath.DamageOverTicks(gun, 100));
        Assert.Equal(60, CombatMath.DamageOverTicks(gun, 160));
    }

    [Fact]
    public void Shields_regenerate_and_lc_units_repair_their_hull()
    {
        var world = World();
        var unit = world.SpawnUnit("LC", 1, FixVec2.CellCenter(5, 5), stats: Target(hp: 300, regen: 1));
        world.FitShield(unit, BigShield);
        var shield = BigShield.Max - 180;
        typeof(Unit).GetProperty(nameof(Unit.Shield))!.SetValue(unit, shield);
        typeof(Unit).GetProperty(nameof(Unit.Hp))!.SetValue(unit, 250);
        Run(world, 100); // 10 shield steps of one point, 6 hull steps of 16 ticks
        Assert.Equal(shield + 10, unit.Shield);
        Assert.Equal(256, unit.Hp);
    }

    [Fact]
    public void Production_fits_the_best_researched_shield_and_charges_for_it()
    {
        var tank = new UnitStats { MaxHp = 200, Cost = 500, BuildTicks = 20, ShieldOptions = [SmallShield, BigShield] };
        var factoryStats = new UnitStats { MaxHp = 2000, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.Factory } };
        var world = new SimWorld(new NavGrid(48, 48), seed: 5) { StatsResolver = _ => tank };
        world.SetMoney(1, 5000);
        var factory = world.SpawnStructure("FACTORY", 1, (20, 20), 0, factoryStats, [(20, 20), (21, 20), (20, 21), (21, 21)]);

        Assert.Null(world.BestShield(1, tank));
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        Run(world, 40);
        var first = world.Units.Single(u => u.TypeId == "TANK");
        Assert.Null(first.ShieldGenerator);
        Assert.Equal(4500, world.Player(1).Money);

        world.GrantResearch(1, 7);
        Assert.Equal(SmallShield, world.BestShield(1, tank));
        world.GrantResearch(1, 8);
        Assert.Equal(900, world.ProductionCost(1, tank));
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        Run(world, 40);
        var second = world.Units.Single(u => u.TypeId == "TANK" && u.Id != first.Id);
        Assert.Equal(BigShield, second.ShieldGenerator);
        Assert.Equal(1800, second.Shield);
        Assert.Equal(3600, world.Player(1).Money);
    }

    [Fact]
    public void Researched_ammunition_raises_damage()
    {
        var gun = Gun(damage: 15, piercing: true, delay: 400) is var g
            ? new WeaponStats
            {
                Id = g.Id, Range = g.Range, Damage = g.Damage, ShootDelay = g.ShootDelay, ShieldPiercing = true,
                AmmoUpgrades = [new AmmoUpgrade { Id = "MIS_CH2", Damage = 17, RequiredResearch = [3] }, new AmmoUpgrade { Id = "MIS_CH3", Damage = 19, RequiredResearch = [4] }],
            }
            : null!;
        var (world, _, victim) = Duel(gun, Target());
        Assert.Equal(15, world.AmmoFor(1, gun).Damage);
        world.GrantResearch(1, 3);
        Assert.Equal(17, world.AmmoFor(1, gun).Damage);
        Run(world, 3);
        Assert.Equal(983, victim.Hp);
    }

    [Fact]
    public void Rated_damage_follows_the_original_display()
    {
        // Plasma: 25 per shot every 5 ticks shows 100; heavy laser: 120 per 20-tick beam shows 120; electro: 30 per
        // ShootDelay 12 + TimeOfShoot 8 shows 30; two-barrel chain gun: 2 × 15 per 26 ticks shows 23; artillery with one
        // round shows a single shot.
        Assert.Equal(100, CombatMath.RatedDamage(new WeaponStats { Id = "P", Range = Fix.One, Damage = 25, ShootDelay = 5, RatedCycle = 5 }, 25));
        Assert.Equal(120, CombatMath.RatedDamage(new WeaponStats { Id = "L", Range = Fix.One, Damage = 120, ShootDelay = 20, RatedCycle = 20 }, 120));
        Assert.Equal(30, CombatMath.RatedDamage(new WeaponStats { Id = "E", Range = Fix.One, Damage = 30, ShootDelay = 12, RatedCycle = 20 }, 30));
        Assert.Equal(23, CombatMath.RatedDamage(new WeaponStats { Id = "C", Range = Fix.One, Damage = 15, ShootDelay = 26, RatedCycle = 26, Projectiles = 2 }, 15));
        Assert.Equal(1500, CombatMath.RatedDamage(new WeaponStats { Id = "A", Range = Fix.One, Damage = 1500, ShootDelay = 10, RatedCycle = 10, NeedsSupply = true, MagazineSize = 1 }, 1500));
        // The owner's researched ammunition counts.
        Assert.Equal(17, CombatMath.RatedDamage(new WeaponStats { Id = "C", Range = Fix.One, Damage = 15, ShootDelay = 20, RatedCycle = 20 }, 17));
    }

    [Fact]
    public void Combat_status_is_part_of_the_state_hash()
    {
        var world = World();
        var unit = world.SpawnUnit("A", 1, FixVec2.CellCenter(5, 5), stats: Target());
        var before = world.StateHash();
        world.FitShield(unit, SmallShield);
        Assert.NotEqual(before, world.StateHash());
    }
}
