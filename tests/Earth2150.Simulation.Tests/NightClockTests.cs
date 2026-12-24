using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The rest of the original's night (issue #54): the game's clock and scripts' SetTime, the vehicles' lights (seen at night
/// only from half range and slower with them off) and the target search's whole sight radius.
/// </summary>
public class NightClockTests
{
    private static readonly WeaponStats Gun = new() { Id = "G", Range = Fix.FromInt(6), Damage = 30 };

    // 12 ticks a cell, a typical tracked chassis (as in CellMovementTests).
    private static readonly UnitStats Tank = new() { MaxHp = 300, Speed = Fix.FromRatio(20, 12), MoveDelay = 12, TurnRate = 65536, SightRadius = 16, Weapons = [Gun] };

    private static readonly UnitStats Truck = new() { MaxHp = 200, Speed = Fix.FromRatio(20, 12), MoveDelay = 12, TurnRate = 65536, SightRadius = 8 };

    /// <summary>An unarmed watcher: it looks and never moves for what it sees.</summary>
    private static readonly UnitStats Watcher = new() { MaxHp = 200, Speed = Fix.FromRatio(20, 12), MoveDelay = 12, TurnRate = 65536, SightRadius = 16 };

    private static SimWorld World(PlayRules rules = PlayRules.NightSight) =>
        new(new NavGrid(60, 60), seed: 21) { Rules = rules, StatsResolver = id => id == "TRUCK" ? Truck : id == "WATCHER" ? Watcher : Tank };

    private static Unit Spawn(SimWorld world, int owner, int x, int y, UnitStats? stats = null)
    {
        stats ??= Tank;
        var type = ReferenceEquals(stats, Truck) ? "TRUCK" : ReferenceEquals(stats, Watcher) ? "WATCHER" : "TANK";
        return world.SpawnUnit(type, owner, FixVec2.CellCenter(x, y), stats: stats);
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    private static void SwitchLights(SimWorld world, Unit unit, PlatoonLights lights)
    {
        world.Issue(new SetStanceCommand(unit.Owner, [unit.Id], StanceKind.Lights, (int)lights));
        world.Step();
    }

    // ---------------------------------------------------------------- the clock

    [Theory]
    [InlineData(100, 100)] // 09:00 (step 96) → 09:22
    [InlineData(96, 96)] // the current step: the time of day stays (the original adds a whole day; the port keeps the phase only)
    [InlineData(10, 10)] // a step already past (the original: the next day)
    [InlineData(200, 200)]
    public void SetTime_sets_the_time_of_day_to_the_step_and_not_the_tick(int dayTick, int step)
    {
        // Only the phase is checked: ClockOffset is kept modulo a day (SimWorld.ScriptSetTime), so which day it is cannot be seen.
        var world = World();
        Run(world, 5);
        world.ScriptSetTime(dayTick);
        Assert.Equal(5, world.Tick);
        Assert.Equal(step, world.ClockStep);
        Assert.InRange(world.ClockOffset, 0, SimWorld.TicksPerDay - 1);
        Assert.Equal(dayTick * 64, (int)((world.ClockTick + SimWorld.SolarClockStartTick) % SimWorld.TicksPerDay));
    }

    [Fact]
    public void Night_sight_and_solar_power_follow_the_clock_SetTime_moved()
    {
        var world = World(PlayRules.NightSight);
        var solar = world.SpawnStructure("SOLAR", 1, (30, 30), 0, SolarCell);
        Assert.False(world.IsSightNight); // 09:00
        Assert.Equal(100, world.SolarDaylight);
        Assert.Equal(100, world.PowerOutput(solar));
        world.ScriptSetTime(0); // midnight
        Assert.True(world.IsSightNight);
        Assert.Equal(0, world.SolarDaylight);
        Assert.Equal(0, world.PowerOutput(solar)); // the building's power reads the moved clock too
        world.ScriptSetTime(128); // noon
        Assert.False(world.IsSightNight);
        Assert.Equal(100, world.SolarDaylight);
        Assert.Equal(100, world.PowerOutput(solar));
    }

    private static readonly UnitStats SolarCell = new() { MaxHp = 600, Speed = Fix.Zero, Structure = new StructureStats { PowerProduced = 100, Solar = true } };

    [Fact]
    public void The_clock_counts_in_the_state_hash()
    {
        // The clock sets the air's temperature and with it the units' laser heat (SimWorld.AmbientTemperature, issue #89),
        // so a campaign's SetTime counts without the rules too.
        var plain = World(PlayRules.None);
        var moved = World(PlayRules.None);
        moved.ScriptSetTime(0);
        Assert.NotEqual(plain.StateHash(), moved.StateHash());

        var night = World();
        var nightMoved = World();
        nightMoved.ScriptSetTime(0);
        Assert.NotEqual(night.StateHash(), nightMoved.StateHash());
    }

    [Fact]
    public void A_longer_day_runs_the_clock_slower_and_keeps_its_time_when_set()
    {
        var world = World();
        Run(world, 640); // 10 steps of the original's day: 09:00 is step 96
        Assert.Equal(106, world.ClockStep);
        world.Issue(new SetDayClockCommand(1, 3 * SimWorld.TicksPerDay));
        Run(world, 1);
        Assert.Equal(3 * SimWorld.TicksPerDay, world.DayLengthTicks);
        Assert.Equal(106, world.ClockStep); // the clock goes on from where it was
        Run(world, 3 * 64 * 10); // ten steps take three times as long
        Assert.Equal(116, world.ClockStep);

        // A whole day takes the length set, and the clock is back at its time.
        var start = world.ClockStep;
        Run(world, 3 * SimWorld.TicksPerDay);
        Assert.Equal(start, world.ClockStep);
    }

    [Fact]
    public void A_stopped_clock_holds_its_time_and_the_start_time_can_be_set()
    {
        var world = World();
        world.Issue(new SetDayClockCommand(1, 0, TimeOfDay: 22 * SimWorld.TicksPerDay / 24)); // --daynight=off --time=22
        Run(world, 1);
        Assert.Equal(0, world.DayLengthTicks);
        Assert.Equal(234, world.ClockStep); // 22:00 = step 234.67
        Assert.True(world.IsSightNight);
        Run(world, 5000);
        Assert.Equal(234, world.ClockStep);
        world.SetDayLength(SimWorld.TicksPerDay); // on again
        Assert.Equal(234, world.ClockStep);
        Run(world, 64);
        Assert.Equal(235, world.ClockStep);
    }

    [Fact]
    public void The_length_of_day_counts_in_the_state_hash_and_survives_a_snapshot()
    {
        var plain = World();
        var longer = World();
        longer.SetDayLength(2 * SimWorld.TicksPerDay);
        Assert.NotEqual(plain.StateHash(), longer.StateHash());
        Run(longer, 333);

        var copy = World();
        copy.ApplySnapshot(longer.CaptureSnapshot());
        Assert.Equal(longer.DayLengthTicks, copy.DayLengthTicks);
        Assert.Equal(longer.ClockTick, copy.ClockTick);
        Assert.Equal(longer.StateHash(), copy.StateHash());
        Run(longer, 500);
        Run(copy, 500);
        Assert.Equal(longer.ClockStep, copy.ClockStep);
        Assert.Equal(longer.StateHash(), copy.StateHash());

        var original = World();
        original.ApplySnapshot(World().CaptureSnapshot()); // no length saved: the original's
        Assert.Equal(SimWorld.TicksPerDay, original.DayLengthTicks);
    }

    [Fact]
    public void Worlds_on_one_clock_keep_it_at_a_longer_day()
    {
        // A campaign's two worlds (CampaignWorldLink.ShareClock): the same length of day, and a SetTime in one reaches the other.
        var mission = World();
        var homeBase = World();
        mission.SetDayLength(5 * SimWorld.TicksPerDay / 2);
        homeBase.SetDayLength(5 * SimWorld.TicksPerDay / 2);
        Run(homeBase, 700);
        Run(mission, 700);
        homeBase.ScriptSetTime(150);
        mission.SetClockTick(homeBase.ClockTickAt(homeBase.Tick));
        Assert.Equal(homeBase.ClockTick, mission.ClockTick);
        for (var i = 0; i < 20; i++)
        {
            Run(mission, 97);
            Run(homeBase, 97);
            Assert.Equal(homeBase.ClockTick, mission.ClockTick);
        }
    }

    [Fact]
    public void Worlds_at_unequal_ticks_keep_their_clocks_within_one_clock_tick()
    {
        // The carried base keeps its own tick count while the mission starts at 0 (CampaignWorldLink): at a length of day that
        // does not divide the ticks evenly, their clocks step on different ticks, but never apart by more than one clock tick.
        const int length = 3 * SimWorld.TicksPerDay / 2 + 7;
        var mission = World();
        var homeBase = World();
        mission.SetDayLength(length);
        homeBase.SetDayLength(length);
        Run(homeBase, 1001);
        mission.SetClockTick(homeBase.ClockTick);
        Assert.Equal(homeBase.ClockTick, mission.ClockTick);
        for (var i = 0; i < 700; i++)
        {
            mission.Step();
            homeBase.Step();
            var apart = (int)(((mission.ClockTick - homeBase.ClockTick) % SimWorld.TicksPerDay + SimWorld.TicksPerDay) % SimWorld.TicksPerDay);
            Assert.InRange(System.Math.Min(apart, SimWorld.TicksPerDay - apart), 0, 1); // the clock's phase wraps, so the distance round the day
        }
    }

    [Fact]
    public void The_tick_origin_gives_two_worlds_one_scaled_clock()
    {
        // The origin counts the other world's ticks in (CampaignWorldLink.ShareClock): the same logical tick scales to the same
        // clock tick. It keeps the clock the world shows, and does nothing at the original's length or with the clock stopped.
        const int length = 3 * SimWorld.TicksPerDay / 2 + 7;
        var homeBase = World();
        var mission = World();
        homeBase.SetDayLength(length);
        mission.SetDayLength(length);
        Run(homeBase, 1001);
        mission.SetClockTick(homeBase.ClockTick);
        mission.SetClockTickOrigin(1001);
        Assert.Equal(1001, mission.ClockTickOrigin);
        Assert.Equal(homeBase.ClockTick, mission.ClockTick); // the clock shown does not move
        for (var i = 0; i < 700; i++)
        {
            mission.Step();
            homeBase.Step();
            Assert.Equal(homeBase.ClockTick, mission.ClockTick); // exact, not within one clock tick
        }

        var hash = mission.StateHash();
        mission.SetClockTickOrigin(0);
        Assert.Equal(homeBase.ClockStep, mission.ClockStep); // kept again
        mission.SetClockTickOrigin(1001);
        Assert.Equal(hash, mission.StateHash());

        mission.SetDayLength(SimWorld.TicksPerDay); // the original's length: the tick is the clock tick
        Assert.Equal(mission.ClockOffset + mission.Tick, mission.ClockTick);
        mission.SetDayLength(0); // stopped: no ticks count
        Assert.Equal(mission.ClockOffset, mission.ClockTick);
    }

    [Fact]
    public void The_tick_origin_is_in_the_state_hash_at_a_length_other_than_the_originals()
    {
        // At length 32768 and tick 10878 the origins 0 and 1 show the same clock step (180) with the same offset, but one tick
        // later one world is on step 180 and the other on 181: the hash, the desync detector, has to tell them apart.
        const int length = 2 * SimWorld.TicksPerDay;
        var plain = World();
        var shifted = World();
        plain.SetDayLength(length);
        shifted.SetDayLength(length);
        Run(plain, 10878);
        Run(shifted, 10878);
        shifted.SetClockTickOrigin(1);
        plain.SetClockTick(181 * 64 - 1 - 0x1800 + SimWorld.TicksPerDay); // the last clock tick of step 180
        shifted.SetClockTick(plain.ClockTick);
        Assert.Equal(180, plain.ClockStep);
        Assert.Equal(180, shifted.ClockStep);
        Assert.Equal(plain.ClockOffset, shifted.ClockOffset);
        Assert.Equal(plain.ClockTick, shifted.ClockTick);
        Assert.NotEqual(plain.StateHash(), shifted.StateHash());
        Run(plain, 1);
        Run(shifted, 1);
        Assert.Equal(180, plain.ClockStep);
        Assert.Equal(181, shifted.ClockStep); // the origin does change the clock's future

        // At the original's length the tick is the clock tick: the origin changes nothing, and neither does the hash.
        var original = World();
        var originalShifted = World();
        Run(original, 10878);
        Run(originalShifted, 10878);
        originalShifted.SetClockTickOrigin(1);
        Assert.Equal(original.StateHash(), originalShifted.StateHash());
        Run(original, 50);
        Run(originalShifted, 50);
        Assert.Equal(original.ClockTick, originalShifted.ClockTick);
        Assert.Equal(original.StateHash(), originalShifted.StateHash());
    }

    [Fact]
    public void The_tick_origin_survives_a_snapshot_so_the_restored_world_goes_on_tick_for_tick()
    {
        // ClockOffset is saved relative to the origin: a restored world without it would read another phase with the same hash.
        const int length = 2 * SimWorld.TicksPerDay;
        var world = World();
        world.SetDayLength(length);
        world.SetClockTickOrigin(1001);
        world.SetClockTick(71 * 64 - 0x1800 + SimWorld.TicksPerDay); // step 71
        Assert.Equal(71, world.ClockStep);
        Run(world, 5);
        var step = world.ClockStep;
        Assert.InRange(step, 71, 72);

        var snapshot = world.CaptureSnapshot();
        Assert.Equal(1001, snapshot.ClockTickOrigin);
        var copy = World();
        copy.ApplySnapshot(snapshot);
        Assert.Equal(1001, copy.ClockTickOrigin);
        Assert.Equal(world.ClockTick, copy.ClockTick);
        Assert.Equal(world.ClockStep, copy.ClockStep);
        Assert.Equal(world.SolarDaylight, copy.SolarDaylight);
        Assert.Equal(world.StateHash(), copy.StateHash());
        for (var i = 0; i < 400; i++)
        {
            world.Step();
            copy.Step();
            Assert.Equal(world.ClockTick, copy.ClockTick);
            Assert.Equal(world.StateHash(), copy.StateHash());
        }

        // A world with no origin (and one at the original's length) saves none; a malformed one is bounded.
        Assert.Null(World().CaptureSnapshot().ClockTickOrigin);
        var wild = World();
        var malformed = world.CaptureSnapshot();
        malformed.ClockTickOrigin = long.MaxValue;
        wild.ApplySnapshot(malformed);
        Assert.Equal(int.MaxValue, wild.ClockTickOrigin);
        _ = wild.ClockTick; // no overflow
    }

    [Fact]
    public void A_locked_clock_refuses_the_day_clock_command()
    {
        // A network game's length of day is a launch setting: no command changes it mid-match (SimWorld.DayClockLocked).
        var locked = World();
        var twin = World();
        locked.SetDayLength(2 * SimWorld.TicksPerDay);
        twin.SetDayLength(2 * SimWorld.TicksPerDay);
        locked.DayClockLocked = true;
        locked.Issue(new SetDayClockCommand(1, 0, TimeOfDay: 0));
        locked.Step();
        twin.Step();
        Assert.Equal(2 * SimWorld.TicksPerDay, locked.DayLengthTicks);
        Assert.Equal(twin.ClockOffset, locked.ClockOffset);
        Assert.Equal(twin.StateHash(), locked.StateHash());

        var open = World();
        open.Issue(new SetDayClockCommand(1, 0));
        open.Step();
        Assert.Equal(0, open.DayLengthTicks); // without the lock it applies
    }

    [Fact]
    public void A_world_set_to_another_worlds_clock_shows_the_same_step()
    {
        var mission = World();
        var homeBase = World();
        Run(homeBase, 700); // a base that has run longer
        homeBase.ScriptSetTime(150);
        mission.SetClockTick(homeBase.ClockTick);
        Assert.Equal(homeBase.ClockStep, mission.ClockStep);
        Run(mission, 300);
        Run(homeBase, 300);
        Assert.Equal(homeBase.ClockStep, mission.ClockStep);
    }

    // ---------------------------------------------------------------- lights

    [Fact]
    public void Every_human_vehicle_has_lights_and_a_computer_players_vehicles_never_switch_them()
    {
        var world = World();
        world.SetComputerPlayer(2);
        var truck = Spawn(world, 1, 10, 10, Truck); // no weapons: no combat script, but lights
        var tank = Spawn(world, 2, 20, 10);
        Assert.True(world.Offers(truck, StanceKind.Lights, (int)PlatoonLights.Off));
        Assert.False(world.Offers(truck, StanceKind.Movement, (int)MovementMode.HoldPosition));
        Assert.False(world.Offers(tank, StanceKind.Lights, (int)PlatoonLights.Off));

        SwitchLights(world, truck, PlatoonLights.Off);
        Assert.Equal(PlatoonLights.Off, truck.Behaviour.Lights);
        Assert.True(world.LightsOff(truck));
        Assert.False(World(PlayRules.None).LightsOff(truck)); // only with night sight do the lights change the rules
    }

    [Fact]
    public void A_platoons_lights_button_sets_its_members_lights()
    {
        var world = World();
        var a = Spawn(world, 1, 10, 10);
        var b = Spawn(world, 1, 12, 10);
        world.Issue(new CreatePlatoonCommand(1, [a.Id, b.Id]));
        world.Step();
        var platoon = world.Platoons.Last();
        world.Issue(new SetPlatoonLightsCommand(1, platoon.Id, PlatoonLights.Off));
        world.Step();
        Assert.Equal(PlatoonLights.Off, a.Behaviour.Lights);
        Assert.Equal(PlatoonLights.Off, b.Behaviour.Lights);
    }

    [Fact]
    public void Adding_a_unit_to_a_platoon_sets_every_members_lights_to_the_platoons()
    {
        // The platoon script's AddUnitToPlatoon also calls SetLightsMode(-1, mode) (units\Platoon.eco, slot 48), -1 for every
        // member: a member switched on its own takes the platoon's mode again, as the unit added does.
        var world = World();
        var a = Spawn(world, 1, 10, 10);
        var b = Spawn(world, 1, 12, 10);
        var added = Spawn(world, 1, 14, 10);
        var other = Spawn(world, 1, 16, 10);
        world.Issue(new CreatePlatoonCommand(1, [a.Id, b.Id]));
        world.Step();
        var platoon = world.Platoons.Last();
        world.Issue(new SetPlatoonLightsCommand(1, platoon.Id, PlatoonLights.Off));
        world.Step();
        SwitchLights(world, b, PlatoonLights.On);
        SwitchLights(world, other, PlatoonLights.On);
        Assert.Equal(PlatoonLights.On, b.Behaviour.Lights);

        world.Issue(new AddToPlatoonCommand(1, platoon.Id, [added.Id]));
        world.Step();
        Assert.Equal(platoon.Id, added.PlatoonId);
        Assert.Equal(PlatoonLights.Off, added.Behaviour.Lights);
        Assert.Equal(PlatoonLights.Off, a.Behaviour.Lights);
        Assert.Equal(PlatoonLights.Off, b.Behaviour.Lights); // switched on its own, set again by the platoon
        Assert.Equal(PlatoonLights.On, other.Behaviour.Lights); // not in the platoon: its own
    }

    [Fact]
    public void The_lights_count_in_the_state_hash_only_with_night_sight()
    {
        static ulong HashWithLights(PlayRules rules, PlatoonLights lights)
        {
            var world = World(rules);
            var truck = Spawn(world, 1, 10, 10, Truck);
            SwitchLights(world, truck, lights);
            return world.StateHash();
        }

        Assert.Equal(HashWithLights(PlayRules.None, PlatoonLights.Auto), HashWithLights(PlayRules.None, PlatoonLights.Off));
        Assert.NotEqual(HashWithLights(PlayRules.NightSight, PlatoonLights.Auto), HashWithLights(PlayRules.NightSight, PlatoonLights.Off));
    }

    // ---------------------------------------------------------------- seen from half range at night

    /// <summary>Night (SetTime(0)), an enemy watcher of player 2 at (20, 30) with 16 cells of sight (12 at night, so 6 for a dark vehicle).</summary>
    private static (SimWorld World, Unit Scout) NightScene(PlayRules rules = PlayRules.NightSight, UnitStats? scoutStats = null)
    {
        var world = World(rules);
        var scout = Spawn(world, 2, 20, 30, scoutStats ?? Watcher);
        world.ScriptSetTime(0);
        return (world, scout);
    }

    [Theory]
    [InlineData(25, true)] // 5 cells ≤ 6
    [InlineData(26, true)] // 6
    [InlineData(27, false)] // 7: in the scout's 12 cells of sight, but beyond half of them
    public void At_night_a_vehicle_with_its_lights_off_is_seen_only_within_half_the_sight_of_who_looks(int x, bool seen)
    {
        var (world, _) = NightScene();
        var truck = Spawn(world, 1, x, 30, Truck);
        SwitchLights(world, truck, PlatoonLights.Off);
        Run(world, SimWorld.VisionInterval);
        Assert.True(world.IsCellVisible(2, x, 30));
        Assert.Equal(seen, world.IsVisibleTo(2, truck));
        Assert.True(world.IsVisibleTo(1, truck)); // its owner always
    }

    [Fact]
    public void The_distance_is_the_larger_offset_plus_half_the_smaller()
    {
        var (world, _) = NightScene();
        var near = Spawn(world, 1, 25, 32, Truck); // 5 + 2 / 2 = 6
        var far = Spawn(world, 1, 25, 34, Truck); // 5 + 4 / 2 = 7
        SwitchLights(world, near, PlatoonLights.Off);
        SwitchLights(world, far, PlatoonLights.Off);
        Run(world, SimWorld.VisionInterval);
        Assert.True(world.IsVisibleTo(2, near));
        Assert.False(world.IsVisibleTo(2, far));
    }

    [Fact]
    public void By_day_with_lights_on_or_without_night_sight_a_dark_vehicle_is_seen_as_any_other()
    {
        var (world, _) = NightScene();
        var truck = Spawn(world, 1, 28, 30, Truck);
        Run(world, SimWorld.VisionInterval);
        Assert.True(world.IsVisibleTo(2, truck)); // lights on auto

        SwitchLights(world, truck, PlatoonLights.Off);
        Run(world, SimWorld.VisionInterval);
        Assert.False(world.IsVisibleTo(2, truck));

        world.ScriptSetTime(128); // noon
        Run(world, SimWorld.VisionInterval);
        Assert.True(world.IsVisibleTo(2, truck));

        var (plain, _) = NightScene(PlayRules.None);
        var other = Spawn(plain, 1, 28, 30, Truck);
        SwitchLights(plain, other, PlatoonLights.Off);
        Run(plain, SimWorld.VisionInterval);
        Assert.True(plain.IsVisibleTo(2, other));
    }

    [Fact]
    public void A_script_reveal_shows_a_dark_vehicle()
    {
        var (world, _) = NightScene();
        var truck = Spawn(world, 1, 28, 30, Truck);
        SwitchLights(world, truck, PlatoonLights.Off);
        Run(world, SimWorld.VisionInterval);
        Assert.False(world.IsVisibleTo(2, truck));
        world.ScriptShowArea(1 << 2, 28, 30, 3, 100);
        world.Step();
        Assert.True(world.IsVisibleTo(2, truck));
    }

    [Fact]
    public void What_a_dark_vehicle_is_seen_by_survives_a_snapshot_until_the_next_vision_pass()
    {
        var (world, _) = NightScene();
        var truck = Spawn(world, 1, 28, 30, Truck);
        SwitchLights(world, truck, PlatoonLights.Off);
        Run(world, SimWorld.VisionInterval + 1);
        Assert.False(world.IsVisibleTo(2, truck));

        var copy = World();
        copy.ApplySnapshot(world.CaptureSnapshot());
        Assert.Equal(world.ClockOffset, copy.ClockOffset);
        Assert.Equal(PlatoonLights.Off, copy.Find(truck.Id)!.Behaviour.Lights);
        Assert.False(copy.IsVisibleTo(2, copy.Find(truck.Id)!));
        Assert.Equal(world.StateHash(), copy.StateHash());
        Run(world, 40);
        Run(copy, 40);
        Assert.Equal(world.StateHash(), copy.StateHash());
    }

    [Fact]
    public void A_vehicle_switched_on_again_between_two_vision_passes_stays_dark_across_a_snapshot()
    {
        // Lights off, then on again on a tick without a vision pass: Dark stays until the next pass (UpdateDark), and a snapshot
        // taken in that window restores it, so the copy and the straight run choose the same targets (exact-snapshot contract).
        var (world, _) = NightScene(scoutStats: Tank); // armed: 12 cells of sight at night, 6 for a dark vehicle
        var truck = Spawn(world, 1, 29, 30, Truck); // 9 cells away: between half and the whole sight
        SwitchLights(world, truck, PlatoonLights.Off);
        Run(world, SimWorld.VisionInterval + 1);
        Assert.False(world.IsVisibleTo(2, truck));

        while (world.Tick % SimWorld.VisionInterval != 1)
            world.Step();
        SwitchLights(world, truck, PlatoonLights.On);
        Assert.NotEqual(0, world.Tick % SimWorld.VisionInterval);
        Assert.Equal(PlatoonLights.On, truck.Behaviour.Lights);
        Assert.False(world.IsVisibleTo(2, truck)); // still dark until the next pass

        var copy = World();
        copy.ApplySnapshot(world.CaptureSnapshot());
        var restored = copy.Find(truck.Id)!;
        Assert.Equal(PlatoonLights.On, restored.Behaviour.Lights);
        Assert.Equal(world.IsVisibleTo(2, truck), copy.IsVisibleTo(2, restored));
        Assert.False(copy.IsVisibleTo(2, restored));
        Assert.Equal(world.StateHash(), copy.StateHash());
        Run(world, 40);
        Run(copy, 40);
        Assert.Equal(world.StateHash(), copy.StateHash());
    }

    [Fact]
    public void The_dark_marks_count_in_the_state_hash_until_the_next_vision_pass()
    {
        // Two worlds alike but for the lights during the vision passes: the truck dark in one, lit in the other. Both switch
        // it on between two passes, so until the next pass they differ only in the dark mark, which IsVisibleTo reads.
        static (SimWorld World, Unit Truck) Scene(PlatoonLights lights)
        {
            var (world, _) = NightScene();
            var truck = Spawn(world, 1, 28, 30, Truck); // 8 cells: inside the watcher's 12, beyond half of them
            SwitchLights(world, truck, lights);
            Run(world, SimWorld.VisionInterval + 1);
            while (world.Tick % SimWorld.VisionInterval != 1)
                world.Step();
            SwitchLights(world, truck, PlatoonLights.On);
            return (world, truck);
        }

        var (dark, darkTruck) = Scene(PlatoonLights.Off);
        var (lit, litTruck) = Scene(PlatoonLights.On);
        Assert.Equal(dark.Tick, lit.Tick);
        Assert.NotEqual(0, dark.Tick % SimWorld.VisionInterval);
        Assert.False(dark.IsVisibleTo(2, darkTruck)); // still dark until the next pass
        Assert.True(lit.IsVisibleTo(2, litTruck));
        Assert.NotEqual(dark.StateHash(), lit.StateHash());

        // The next pass reads the lights (on in both): nothing else differed.
        Run(dark, SimWorld.VisionInterval);
        Run(lit, SimWorld.VisionInterval);
        Assert.True(dark.IsVisibleTo(2, darkTruck));
        Assert.Equal(dark.StateHash(), lit.StateHash());
    }

    /// <summary>
    /// Night, a truck dark to an enemy watcher and switched on again on the first tick of a clock step, between two vision
    /// passes: it stays dark until the next pass.
    /// </summary>
    private static (SimWorld World, Unit Truck) LitAtAStepStart()
    {
        var world = World();
        Spawn(world, 2, 20, 30, Watcher);
        var truck = Spawn(world, 1, 28, 30, Truck); // 8 cells: inside the watcher's 12 at night, beyond half of them
        Run(world, 2);
        world.ScriptSetTime(0); // midnight on tick 2: the clock's steps begin on ticks 2 modulo 64, between two passes
        SwitchLights(world, truck, PlatoonLights.Off);
        Run(world, SimWorld.VisionInterval + 1);
        while (world.Tick % 64 != 1)
            world.Step();
        SwitchLights(world, truck, PlatoonLights.On);
        return (world, truck);
    }

    [Fact]
    public void A_SetTime_that_leaves_the_clock_step_brings_no_vision_pass_forward()
    {
        // SetTime to the step the clock is on, on that step's first tick, moves the original's counter a whole day; the port
        // keeps the clock modulo a day, so ClockOffset stays. Nothing for sight changed: the vision pass stays where the
        // straight run has it (the dirty flag stays clear). A SetTime to another step still brings it forward.
        var (plain, plainTruck) = LitAtAStepStart();
        var (same, sameTruck) = LitAtAStepStart();
        var (other, otherTruck) = LitAtAStepStart();
        Assert.NotEqual(0, plain.Tick % SimWorld.VisionInterval);
        Assert.Equal(0, (int)((same.ClockTick + SimWorld.SolarClockStartTick) % 64)); // the first tick of a step
        Assert.False(plain.IsVisibleTo(2, plainTruck)); // still dark until the next pass
        Assert.Equal(plain.StateHash(), same.StateHash());

        var offset = same.ClockOffset;
        var step = same.ClockStep;
        same.ScriptSetTime(step);
        Assert.Equal(offset, same.ClockOffset);
        Assert.Equal(step, same.ClockStep);
        other.ScriptSetTime(step + 1);
        Assert.True(other.IsSightNight);

        plain.Step();
        same.Step();
        other.Step();
        Assert.True(other.IsVisibleTo(2, otherTruck)); // another step: the pass came at once
        Assert.False(same.IsVisibleTo(2, sameTruck)); // the same step: no pass before the regular one
        Assert.Equal(plain.StateHash(), same.StateHash());

        for (var i = 0; i < SimWorld.VisionInterval; i++)
        {
            plain.Step();
            same.Step();
            Assert.Equal(plain.IsVisibleTo(2, plainTruck), same.IsVisibleTo(2, sameTruck));
            Assert.Equal(plain.StateHash(), same.StateHash());
        }

        Assert.True(same.IsVisibleTo(2, sameTruck)); // the regular pass found it lit
    }

    [Fact]
    public void A_vision_pass_brought_forward_counts_in_the_state_hash_with_night_sight()
    {
        // SetTime to the next step and back on the same tick: ClockOffset is as before, but the clock moved twice, so the next
        // tick brings a vision pass forward and the truck switched on is seen there before the straight run sees it. The
        // hashes must tell the two worlds apart before that tick.
        var (plain, plainTruck) = LitAtAStepStart();
        var (moved, movedTruck) = LitAtAStepStart();
        Assert.Equal(plain.StateHash(), moved.StateHash());

        var step = moved.ClockStep;
        moved.ScriptSetTime(step + 1);
        moved.ScriptSetTime(step);
        Assert.Equal(plain.ClockOffset, moved.ClockOffset);
        Assert.Equal(plain.ClockStep, moved.ClockStep);
        Assert.False(moved.IsVisibleTo(2, movedTruck)); // still dark until the next pass
        Assert.NotEqual(plain.StateHash(), moved.StateHash());

        plain.Step();
        moved.Step();
        Assert.True(moved.IsVisibleTo(2, movedTruck)); // the pass came at once
        Assert.False(plain.IsVisibleTo(2, plainTruck));

        while (plain.Tick % SimWorld.VisionInterval != 1)
        {
            plain.Step();
            moved.Step();
        }

        Assert.True(plain.IsVisibleTo(2, plainTruck)); // the regular pass found it lit
        Assert.Equal(plain.StateHash(), moved.StateHash());
    }

    [Fact]
    public void Without_night_sight_a_snapshots_dark_mark_hides_nobody()
    {
        // The dark marks are captured with night sight only; a mark restored into a world without it must not decide sight.
        var (night, _) = NightScene();
        var truck = Spawn(night, 1, 28, 30, Truck);
        SwitchLights(night, truck, PlatoonLights.Off);
        Run(night, SimWorld.VisionInterval);
        Assert.False(night.IsVisibleTo(2, truck));

        var snapshot = night.CaptureSnapshot();
        Assert.Contains(snapshot.DarkUnits, entry => entry[0] == truck.Id);
        var plain = World(PlayRules.None);
        plain.ApplySnapshot(snapshot);
        var restored = plain.Find(truck.Id)!; // the truck is in the snapshot
        Assert.True(plain.IsCellVisible(2, 28, 30));
        Assert.True(plain.IsVisibleTo(2, restored));
    }

    [Fact]
    public void A_snapshot_with_diplomacy_keeps_the_vision_pass_where_the_straight_run_has_it()
    {
        // As above, with diplomacy in the snapshot (players 3 and 4 neutral to each other): restoring it must not bring the
        // vision pass forward (RestoreDiplomacy keeps the captured flag), or the copy would see the truck switched on one or
        // more ticks before the straight run does.
        var (world, _) = NightScene(scoutStats: Tank);
        world.SetMoney(3, 100);
        world.SetMoney(4, 100);
        world.Issue(new DeclareRelationCommand(3, 4, Relation.Neutral));
        var truck = Spawn(world, 1, 29, 30, Truck);
        SwitchLights(world, truck, PlatoonLights.Off);
        Run(world, SimWorld.VisionInterval + 1);
        Assert.Equal(Relation.Neutral, world.RelationTowards(3, 4));
        Assert.False(world.IsVisibleTo(2, truck));

        while (world.Tick % SimWorld.VisionInterval != 1)
            world.Step();
        SwitchLights(world, truck, PlatoonLights.On);
        Assert.False(world.IsVisibleTo(2, truck)); // still dark until the next pass

        var snapshot = world.CaptureSnapshot();
        Assert.NotNull(snapshot.Diplomacy);
        var copy = World();
        copy.ApplySnapshot(snapshot);
        var restored = copy.Find(truck.Id)!; // the truck is in the snapshot
        Assert.Equal(Relation.Neutral, copy.RelationTowards(3, 4));
        var switched = false;
        for (var i = 0; i < 2 * SimWorld.VisionInterval; i++)
        {
            Assert.Equal(world.IsVisibleTo(2, truck), copy.IsVisibleTo(2, restored));
            Assert.Equal(world.StateHash(), copy.StateHash());
            switched |= world.IsVisibleTo(2, truck);
            world.Step();
            copy.Step();
        }

        Assert.True(switched || world.IsVisibleTo(2, truck)); // the next pass found it lit
        Run(world, 40);
        Run(copy, 40);
        Assert.Equal(world.StateHash(), copy.StateHash());
    }

    // ---------------------------------------------------------------- dark vehicles, radar and shadows

    /// <summary>A vehicle with look-around equipment (reach in blocks of 4 × 4 cells; SensorStats: detect, jam, shadow).</summary>
    private static UnitStats Equipped(SensorStats sensor) => new() { MaxHp = 600, Speed = Fix.FromInt(2), SightRadius = 8, Sensor = sensor };

    [Fact]
    public void An_enemy_radars_reach_shows_a_dark_vehicle_beyond_half_range()
    {
        var (world, _) = NightScene();
        var truck = Spawn(world, 1, 28, 30, Truck); // 8 cells from the watcher: beyond half of its 12
        SwitchLights(world, truck, PlatoonLights.Off);
        Run(world, SimWorld.VisionInterval);
        Assert.False(world.IsVisibleTo(2, truck));

        // A radar vehicle (reach 2 blocks) of player 2 three cells away: too far for its own half range (2 cells at night).
        world.SpawnUnit("RADAR", 2, FixVec2.CellCenter(28, 33), stats: Equipped(new SensorStats(2, 0, 0)));
        Run(world, SimWorld.LookRoundInterval * 2 + SimWorld.VisionInterval);
        Assert.True(world.IsVisibleTo(2, truck));
    }

    [Fact]
    public void A_shadow_generator_keeps_a_dark_vehicle_hidden_inside_half_range()
    {
        var (world, _) = NightScene();
        var truck = Spawn(world, 1, 24, 30, Truck); // 4 cells from the watcher: within half of its 12
        SwitchLights(world, truck, PlatoonLights.Off);
        Run(world, SimWorld.VisionInterval);
        Assert.True(world.IsVisibleTo(2, truck));

        world.SpawnUnit("SHADOW", 1, FixVec2.CellCenter(25, 30), stats: Equipped(new SensorStats(0, 0, 1)));
        Run(world, SimWorld.LookRoundInterval * 2 + SimWorld.VisionInterval);
        Assert.True(world.IsHiddenFrom(2, truck));
        Assert.False(world.IsVisibleTo(2, truck));
        Assert.True(world.IsVisibleTo(1, truck));
    }

    [Fact]
    public void A_vehicle_underground_with_its_lights_off_is_not_dark_and_is_seen_at_full_range_at_night()
    {
        var world = World();
        world.SetUnderground(new NavGrid(60, 60));
        world.SpawnUnit("WATCHER", 2, FixVec2.CellCenter(20, 30), stats: Watcher, layer: SimWorld.UndergroundLayer); // 16 cells below, night or not
        var truck = world.SpawnUnit("TRUCK", 1, FixVec2.CellCenter(30, 30), stats: Truck, layer: SimWorld.UndergroundLayer);
        world.ScriptSetTime(0);
        SwitchLights(world, truck, PlatoonLights.Off);
        Run(world, SimWorld.VisionInterval);
        Assert.True(world.IsSightNight);
        Assert.True(world.LightsOff(truck));
        // Not dark (UpdateDark: the surface only; the underground pass reads no clock): 10 cells, beyond half of the 16, inside the whole.
        Assert.True(world.IsVisibleTo(2, truck));
    }

    private static readonly UnitStats Entrance = new() { MaxHp = 750, Structure = new StructureStats { Role = StructureRole.TunnelEntrance } };

    [Fact]
    public void A_dark_vehicle_that_went_down_a_lift_is_seen_through_the_underground_grid_before_the_next_vision_pass()
    {
        // The lift changes the layer after the step's vision pass, which marked the truck dark on the surface; IsVisibleTo
        // must not read that mark underground, where an enemy watcher sees the lift's lower end.
        var world = World();
        world.SetUnderground(new NavGrid(60, 60));
        world.SpawnStructure("EDBEN1", 1, (10, 30), 0, Entrance, []);
        world.SpawnStructure("EDBEN2", 1, (10, 30), 0, Entrance, [], SimWorld.UndergroundLayer);
        world.SpawnUnit("WATCHER", 2, FixVec2.CellCenter(12, 32), stats: Watcher, layer: SimWorld.UndergroundLayer);
        var truck = Spawn(world, 1, 6, 30, Truck);
        world.ScriptSetTime(0);
        SwitchLights(world, truck, PlatoonLights.Off);
        world.Issue(new MoveCommand(1, [truck.Id], 14, 30, TargetLayer: SimWorld.UndergroundLayer));
        for (var i = 0; i < 60 * SimWorld.TicksPerSecond && truck.Layer == SimWorld.SurfaceLayer; i++)
            world.Step();

        Assert.Equal(SimWorld.UndergroundLayer, truck.Layer);
        Assert.True(world.IsSightNight);
        Assert.True(world.LightsOff(truck));
        Assert.True(world.IsCellVisible(2, 10, 30, SimWorld.UndergroundLayer));
        Assert.True(world.IsVisibleTo(2, truck)); // right after the step that took it down: the surface's mark is not read
        Run(world, SimWorld.VisionInterval);
        Assert.True(world.IsVisibleTo(2, truck));
    }

    // ---------------------------------------------------------------- slower with the lights off

    /// <summary>The ticks a move one cell east takes: staged on the tick of the order, then the start and the stop, each a straight step.</summary>
    private static int StepTicks(SimWorld world, Unit unit)
    {
        var to = unit.Position.Cell.X + 1;
        world.Issue(new MoveCommand(unit.Owner, [unit.Id], to, unit.Position.Cell.Y));
        var ticks = 0;
        do
        {
            world.Step();
            ticks++;
        }
        while (ticks < 200 && unit.IsMoving);
        return ticks;
    }

    [Fact]
    public void With_its_lights_off_a_vehicle_takes_twice_as_long_by_the_movements_night()
    {
        var world = World();
        var tank = Spawn(world, 1, 10, 10);
        SwitchLights(world, tank, PlatoonLights.Off);
        Assert.Equal(25, StepTicks(world, tank)); // 09:00: day

        world.ScriptSetTime(60); // below 70: the movement's night
        Assert.Equal(49, StepTicks(world, tank));
        world.ScriptSetTime(75); // night for sight (up to 80), day for movement (from 70)
        Assert.Equal(25, StepTicks(world, tank));

        SwitchLights(world, tank, PlatoonLights.On);
        world.ScriptSetTime(60);
        Assert.Equal(25, StepTicks(world, tank));
    }

    [Fact]
    public void A_cost_that_changes_during_the_turn_holds_the_segment_under_way_and_slows_what_follows()
    {
        // Sent south from (10, 10) facing east, the unit turns 90° in two 45° segments, each fixed in whole ticks by the cost when it
        // begins (⌊3 × 12 / 8⌋ = 4 ticks by day), and then starts. The night falls (lights off, straight step 12 → 24) in the middle of
        // the first segment: that one ends as it was fixed, on the 4th tick after the order's (tick 5). The second begins on tick 5 at
        // the new cost (⌊3 × 24 / 8⌋ = 9 ticks: 6 to 14), and so do the start (24 ticks: 15 to 38, its time fixed when it begins to
        // drive, not when the cell was reserved) and the stop (24: 39 to 62).
        var world = World();
        var tank = Spawn(world, 1, 10, 10);
        SwitchLights(world, tank, PlatoonLights.Off);
        world.Issue(new MoveCommand(1, [tank.Id], 10, 11));
        var ticks = 0;

        void StepTo(int tick)
        {
            while (ticks < tick)
            {
                world.Step();
                ticks++;
            }
        }

        StepTo(3);
        world.ScriptSetTime(60); // the movement's night
        StepTo(5);
        Assert.Equal(8192, tank.Heading); // the first segment: 4 ticks of 2048, as fixed by day
        StepTo(14);
        Assert.Equal(16384, tank.Heading); // the second: 9 ticks
        Assert.Equal(FixVec2.CellCenter(10, 10), tank.Position); // still on its centre
        StepTo(15);
        Assert.NotEqual(FixVec2.CellCenter(10, 10), tank.Position); // the start counts from tick 15
        while (ticks < 200 && tank.IsMoving)
            StepTo(ticks + 1);
        Assert.Equal(62, ticks);
        Assert.Equal(FixVec2.CellCenter(10, 11), tank.Position);
    }

    [Fact]
    public void Without_night_sight_the_lights_slow_nobody()
    {
        var world = World(PlayRules.None);
        var tank = Spawn(world, 1, 10, 10);
        SwitchLights(world, tank, PlatoonLights.Off);
        world.ScriptSetTime(0);
        Assert.Equal(25, StepTicks(world, tank));
    }

    [Fact]
    public void Underground_a_vehicle_with_its_lights_off_takes_twice_as_long_even_by_day()
    {
        var world = World();
        world.SetUnderground(new NavGrid(60, 60));
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank, layer: SimWorld.UndergroundLayer);
        Assert.False(world.IsSightNight); // 09:00
        Assert.Equal(25, StepTicks(world, tank));
        SwitchLights(world, tank, PlatoonLights.Off);
        Assert.Equal(49, StepTicks(world, tank));
        SwitchLights(world, tank, PlatoonLights.On);
        Assert.Equal(25, StepTicks(world, tank));
    }

    [Fact]
    public void In_rain_a_step_takes_twice_as_long_and_with_the_lights_off_at_night_three_times()
    {
        var world = World();
        var tank = Spawn(world, 1, 10, 10);
        world.ScriptPrecipitation(snow: false, 10, 10, 30, 1, 5000, 1, 10);
        Run(world, 5);
        Assert.True(world.IsRainingAt(10, 10));
        Assert.Equal(49, StepTicks(world, tank)); // rain by day: twice

        SwitchLights(world, tank, PlatoonLights.Off);
        Assert.Equal(49, StepTicks(world, tank)); // lights off by day: no darker

        world.ScriptSetTime(60); // the movement's night
        Assert.True(world.IsRainingAt(tank.Position.Cell.X, tank.Position.Cell.Y));
        Assert.Equal(73, StepTicks(world, tank)); // (factor > 1) + 2 = three times: 36 ticks to the edge, 36 to the centre and the order's

        SwitchLights(world, tank, PlatoonLights.Auto);
        Assert.Equal(49, StepTicks(world, tank)); // rain alone
    }

    [Fact]
    public void An_aircraft_with_its_lights_off_is_slowed_at_night_too_but_not_by_rain()
    {
        // The original's 0x4B50C0 applies the lights factor to aircraft as well. It applies the rain factor too; the port does not yet (issue #211).
        var heli = new UnitStats { MaxHp = 100, Speed = Fix.FromRatio(20, 12), MoveDelay = 12, Movement = MovementClass.Air, TurnRate = 65536, SightRadius = 8 };

        static int Ticks(UnitStats stats, PlatoonLights lights, bool night, bool rain)
        {
            var world = World();
            var aircraft = world.SpawnUnit("HELI", 1, FixVec2.CellCenter(10, 10), stats: stats);
            if (rain)
            {
                world.ScriptPrecipitation(snow: false, 10, 10, 30, 1, 5000, 1, 10);
                Run(world, 5);
                Assert.True(world.IsRainingAt(10, 10));
            }

            SwitchLights(world, aircraft, lights);
            if (night)
                world.ScriptSetTime(60);
            return StepTicks(world, aircraft);
        }

        var day = Ticks(heli, PlatoonLights.Off, night: false, rain: false);
        var dark = Ticks(heli, PlatoonLights.Off, night: true, rain: false);
        var lit = Ticks(heli, PlatoonLights.On, night: true, rain: false);
        Assert.Equal(25, day); // a start and a stop of 12 ticks each, and the order's
        Assert.Equal(day, lit); // the lights on: night changes nothing
        Assert.Equal(2 * (day - 1) + 1, dark); // twice as long (the order's tick not counted)
        Assert.Equal(dark, Ticks(heli, PlatoonLights.Off, night: true, rain: true)); // rain adds no factor in the air
    }

    // ---------------------------------------------------------------- the target search

    [Theory]
    [InlineData(PlatoonLights.Auto, true)]
    [InlineData(PlatoonLights.Off, false)]
    public void A_tank_picks_an_enemy_in_its_whole_sight_but_not_a_dark_one_beyond_half_of_it_at_night(PlatoonLights lights, bool picked)
    {
        // 14 cells: beyond the 12 the tank sees at night, but its search keeps the whole 16 (0x40ED30); what it finds must be
        // seen by its side, here by a watcher of its own 7 cells from the enemy: within its 12 cells of night sight, beyond
        // half of them.
        var (world, tank) = NightScene(scoutStats: Tank);
        Spawn(world, 2, 41, 30, Watcher);
        var truck = Spawn(world, 1, 34, 30, Truck);
        SwitchLights(world, truck, lights);
        Run(world, SimWorld.VisionInterval + 30);
        Assert.Equal(picked, world.IsVisibleTo(2, truck));
        Assert.Equal(picked, tank.Behaviour.Anchor != null); // a fight began
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void A_veterans_search_reaches_as_far_as_its_larger_sight(bool veteran, bool picked)
    {
        // Sight 8, the weapons' level above it 12 (Unit.SightRadius with the experience bonus): an enemy 10 cells away is seen
        // and searched for by the veteran only.
        var stats = new UnitStats
        {
            MaxHp = 300, Speed = Fix.FromRatio(20, 12), MoveDelay = 12, TurnRate = 65536, SightRadius = 8, VeteranSightRadius = 12, Weapons = [Gun],
        };
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(20, 30), stats: stats);
        if (veteran)
            world.SetExperienceLevel(tank, 4);
        Assert.Equal(veteran ? 12 : 8, tank.SightRadius);
        Spawn(world, 2, 30, 30, Truck);
        Run(world, SimWorld.VisionInterval + 30);
        Assert.Equal(picked, tank.Behaviour.Anchor != null);
    }

    [Fact]
    public void Snow_leaves_the_search_radius_whole()
    {
        // Snow takes a sight level (4 cells) off the vision of a tank with 16 cells: 12 left. Its search keeps the 16
        // (0x40ED30 reads no weather), so it picks an enemy 14 cells away that a watcher of its side sees. The enemy comes
        // only once the snow lowered the tank's vision, so every search for it runs under snow.
        var world = World();
        var tank = Spawn(world, 1, 20, 30);
        Spawn(world, 1, 41, 30, Watcher);
        world.ScriptPrecipitation(snow: true, 30, 30, 40, 1, 5000, 1, 10);
        Run(world, SimWorld.VisionInterval + 30);
        Assert.True(world.IsSnowingAt(20, 30));
        Assert.Equal(12, world.SightNow(tank, tank.SightRadius));
        Assert.Null(tank.Behaviour.Anchor);

        Spawn(world, 2, 34, 30, Truck);
        Run(world, SimWorld.VisionInterval + 30);
        Assert.True(world.IsSnowingAt(20, 30));
        Assert.NotNull(tank.Behaviour.Anchor); // a fight began
    }
    // ---------------------------------------------------------------- buildings' lights

    /// <summary>A gun tower (Works None, like UCSBLT): one cell, no sight of its own needed here.</summary>
    private static readonly UnitStats Tower = new() { MaxHp = 800, Speed = Fix.Zero, Cost = 100, Weapons = [Gun], Structure = new StructureStats() };

    /// <summary>A wall segment (Works Wall): a building with no lights of its own [port: the port keeps walls and bridges out].</summary>
    private static readonly UnitStats Wall = new() { MaxHp = 800, Speed = Fix.Zero, Works = WorksKind.Wall, Structure = new StructureStats() };

    [Fact]
    public void A_finished_tower_switches_its_lights_and_a_site_or_a_wall_does_not()
    {
        var world = World();
        world.StatsResolver = id => id == "TOWER" ? Tower : Tank;
        world.SetMoney(1, 1000);
        var tower = world.SpawnStructure("TOWER", 1, (10, 10), 0, Tower, [(10, 10)]);
        var wall = world.SpawnStructure("WALL", 1, (14, 10), 0, Wall, [(14, 10)]);
        world.Issue(new BuildCommand(1, [], "TOWER", 20, 10, 0));
        world.Step();
        var site = Assert.Single(world.Units, u => u.UnderConstruction);
        Assert.True(world.Offers(tower, StanceKind.Lights, (int)PlatoonLights.Off));
        Assert.False(world.Offers(site, StanceKind.Lights, (int)PlatoonLights.Off));
        Assert.False(world.Offers(wall, StanceKind.Lights, (int)PlatoonLights.Off));

        SwitchLights(world, tower, PlatoonLights.Off);
        Assert.Equal(PlatoonLights.Off, tower.Behaviour.Lights);
        Assert.True(world.LightsOff(tower));
    }

    [Theory]
    [InlineData(26, true)] // 6 cells: half of the scout's 12 at night
    [InlineData(27, false)] // 7: in its sight, but beyond half of it
    public void At_night_a_tower_with_its_lights_off_is_seen_only_within_half_the_sight_of_who_looks(int x, bool seen)
    {
        // The darkness rule (0x40F192) tests the class bits buildings pass too (0x10101, 0x45D530), with the lights byte +0xCE they
        // also have (0x410BF0).
        var (world, _) = NightScene();
        var tower = world.SpawnStructure("TOWER", 1, (x, 30), 0, Tower, [(x, 30)]);
        SwitchLights(world, tower, PlatoonLights.Off);
        Assert.True(world.LightsOff(tower));
        Run(world, SimWorld.VisionInterval);
        Assert.True(world.IsCellVisible(2, x, 30));
        Assert.Equal(seen, world.IsVisibleTo(2, tower));
    }

    [Fact]
    public void A_dark_tower_destroyed_out_of_half_the_sight_leaves_no_mark_that_hides_its_place_from_who_sees_it()
    {
        // A building's memory asks IsVisibleTo of the removed unit (SimulationView.Forget): its last dark mark must not answer.
        var (world, _) = NightScene();
        world.StatsResolver = id => id == "TOWER" ? Tower : id == "WATCHER" ? Watcher : Tank;
        var tower = world.SpawnStructure("TOWER", 1, (27, 30), 0, Tower, [(27, 30)]); // 7 cells: in the watcher's 12, beyond half of them
        SwitchLights(world, tower, PlatoonLights.Off);
        Run(world, SimWorld.VisionInterval + 1);
        Assert.True(world.IsCellVisible(2, 27, 30));
        Assert.False(world.IsVisibleTo(2, tower)); // the trigger: it is dark to the watcher's side

        // Killed on a tick with no vision pass, so the mark is not cleared before the building is removed.
        while (world.Tick % SimWorld.VisionInterval != 1)
            world.Step();
        Assert.True(world.ScriptKillUnit(tower.Id));
        world.Step();
        Assert.Null(world.Find(tower.Id));
        Assert.True(world.IsCellVisible(2, 27, 30));
        Assert.True(world.IsVisibleTo(2, tower));
    }

    [Fact]
    public void What_a_dark_tower_is_seen_by_survives_a_snapshot_until_the_next_vision_pass()
    {
        var (world, _) = NightScene();
        world.StatsResolver = id => id == "TOWER" ? Tower : id == "WATCHER" ? Watcher : Tank;
        var tower = world.SpawnStructure("TOWER", 1, (27, 30), 0, Tower, [(27, 30)]); // 7 cells: in the watcher's 12, beyond half of them
        SwitchLights(world, tower, PlatoonLights.Off);
        Run(world, SimWorld.VisionInterval + 1);
        Assert.True(world.IsCellVisible(2, 27, 30)); // in sight, so only the darkness hides it
        Assert.False(world.IsVisibleTo(2, tower));

        var copy = World();
        copy.StatsResolver = world.StatsResolver;
        copy.ApplySnapshot(world.CaptureSnapshot());
        var restored = copy.Find(tower.Id)!;
        Assert.True(restored.IsStructure);
        Assert.Equal(PlatoonLights.Off, restored.Behaviour.Lights);
        Assert.Equal(world.IsVisibleTo(2, tower), copy.IsVisibleTo(2, restored));
        Assert.False(copy.IsVisibleTo(2, restored));
        Assert.Equal(world.StateHash(), copy.StateHash());
        Run(world, 40);
        Run(copy, 40);
        Assert.Equal(world.StateHash(), copy.StateHash());
    }
}
