using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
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
    [InlineData(100, 100)] // 09:00 (step 96) → 09:22 the same day
    [InlineData(96, 96)] // now: a whole day on, the same step
    [InlineData(10, 10)] // behind: the next day
    [InlineData(200, 200)]
    public void SetTime_moves_the_clock_forward_to_the_step_and_not_the_tick(int dayTick, int step)
    {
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
        var world = World(PlayRules.NightSight | PlayRules.SolarDayNight);
        Assert.False(world.IsSightNight); // 09:00
        Assert.Equal(100, world.SolarDaylight);
        world.ScriptSetTime(0); // midnight
        Assert.True(world.IsSightNight);
        Assert.Equal(0, world.SolarDaylight);
        world.ScriptSetTime(128); // noon
        Assert.False(world.IsSightNight);
        Assert.Equal(100, world.SolarDaylight);
    }

    [Fact]
    public void The_clock_counts_in_the_state_hash_only_while_a_rule_reads_it()
    {
        var plain = World(PlayRules.None);
        var moved = World(PlayRules.None);
        moved.ScriptSetTime(0);
        Assert.Equal(plain.StateHash(), moved.StateHash()); // a campaign's SetTime(100) changes nothing without the rules

        var night = World();
        var nightMoved = World();
        nightMoved.ScriptSetTime(0);
        Assert.NotEqual(night.StateHash(), nightMoved.StateHash());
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

    // ---------------------------------------------------------------- slower with the lights off

    /// <summary>The ticks a straight step east takes (staged on the tick of the order, then the step).</summary>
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
        Assert.Equal(13, StepTicks(world, tank)); // 09:00: day

        world.ScriptSetTime(60); // below 70: the movement's night
        Assert.Equal(25, StepTicks(world, tank));
        world.ScriptSetTime(75); // night for sight (up to 80), day for movement (from 70)
        Assert.Equal(13, StepTicks(world, tank));

        SwitchLights(world, tank, PlatoonLights.On);
        world.ScriptSetTime(60);
        Assert.Equal(13, StepTicks(world, tank));
    }

    [Fact]
    public void Without_night_sight_the_lights_slow_nobody()
    {
        var world = World(PlayRules.None);
        var tank = Spawn(world, 1, 10, 10);
        SwitchLights(world, tank, PlatoonLights.Off);
        world.ScriptSetTime(0);
        Assert.Equal(13, StepTicks(world, tank));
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
}
