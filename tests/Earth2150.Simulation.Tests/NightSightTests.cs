using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Night sight (PlayRules.NightSight): one sight level less on the surface at night by the original's clock.</summary>
public class NightSightTests
{
    /// <summary>The first tick of clock step 195, the first night step after the start at 09:00 (step 96).</summary>
    private const int NightFalls = 195 * 64 - SimWorld.SolarClockStartTick;

    /// <summary>The first tick of clock step 81 of the next day (07:35), the first day step after that night.</summary>
    private const int DayBreaks = 81 * 64 - SimWorld.SolarClockStartTick + SimWorld.TicksPerDay;

    private static SimWorld World(PlayRules rules) => new(new NavGrid(60, 60), seed: 13) { Rules = rules };

    private static UnitStats Scout(int sight, MovementClass movement = MovementClass.Ground) =>
        new() { MaxHp = 200, SightRadius = sight, Speed = Fix.FromInt(2), Movement = movement };

    /// <summary>Steps until the vision pass of tick <paramref name="tick"/> has run.</summary>
    private static void RunThrough(SimWorld world, int tick)
    {
        while (world.Tick <= tick)
            world.Step();
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(80, true)]
    [InlineData(81, false)]
    [InlineData(96, false)]
    [InlineData(194, false)]
    [InlineData(195, true)]
    [InlineData(255, true)]
    public void Night_is_up_to_clock_step_80_and_from_195(int step, bool night) =>
        Assert.Equal(night, SimWorld.IsNightStep(step));

    [Fact]
    public void Night_starts_on_the_first_tick_of_step_195_and_ends_after_step_80()
    {
        Assert.Equal(195, SimWorld.SolarClockStep(NightFalls));
        Assert.Equal(194, SimWorld.SolarClockStep(NightFalls - 1));
        var world = World(PlayRules.NightSight);
        Assert.False(world.IsSightNight); // 09:00
        while (world.Tick < NightFalls - 1)
            world.Step();
        Assert.False(world.IsSightNight);
        world.Step();
        Assert.True(world.IsSightNight);

        while (world.Tick < DayBreaks - 1)
            world.Step();
        Assert.True(world.IsSightNight);
        world.Step();
        Assert.False(world.IsSightNight);
    }

    [Fact]
    public void At_night_a_unit_on_the_surface_sees_one_level_less_until_day()
    {
        var world = World(PlayRules.NightSight);
        world.SpawnUnit("SCOUT", 1, FixVec2.CellCenter(20, 30), stats: Scout(sight: 12));

        RunThrough(world, NightFalls - SimWorld.VisionInterval); // the last vision pass of the day
        Assert.True(world.IsCellVisible(1, 32, 30));

        RunThrough(world, NightFalls);
        Assert.False(world.IsCellVisible(1, 32, 30));
        Assert.False(world.IsCellVisible(1, 29, 30));
        Assert.True(world.IsCellVisible(1, 28, 30)); // 12 − 4 cells

        RunThrough(world, DayBreaks - SimWorld.VisionInterval); // the last vision pass of the night
        Assert.False(world.IsCellVisible(1, 29, 30));
        RunThrough(world, DayBreaks);
        Assert.True(world.IsCellVisible(1, 32, 30)); // the full radius again
    }

    [Fact]
    public void Night_and_snow_take_a_level_each_on_the_vision_grid()
    {
        var world = World(PlayRules.NightSight);
        world.SpawnUnit("SCOUT", 1, FixVec2.CellCenter(20, 30), stats: Scout(sight: 16));
        RunThrough(world, NightFalls - 200);
        world.ScriptPrecipitation(snow: true, 20, 30, 30, 20, 2000, 20, 10);

        RunThrough(world, NightFalls - SimWorld.VisionInterval);
        Assert.True(world.IsSnowingAt(20, 30));
        Assert.True(world.IsCellVisible(1, 32, 30)); // snow: 16 − 4 cells
        Assert.False(world.IsCellVisible(1, 33, 30));

        RunThrough(world, NightFalls);
        Assert.True(world.IsSnowingAt(20, 30));
        Assert.True(world.IsCellVisible(1, 28, 30)); // night and snow: 16 − 8 cells
        Assert.False(world.IsCellVisible(1, 29, 30));
    }

    [Fact]
    public void A_building_sees_one_level_less_at_night_too()
    {
        var world = World(PlayRules.NightSight);
        var stats = new UnitStats { MaxHp = 500, Speed = Fix.Zero, SightRadius = 12, Structure = new StructureStats() };
        world.SpawnStructure("TOWER", 1, (20, 30), 0, stats, [(20, 30)]);

        RunThrough(world, NightFalls - SimWorld.VisionInterval);
        Assert.True(world.IsCellVisible(1, 32, 30));

        RunThrough(world, NightFalls);
        Assert.False(world.IsCellVisible(1, 32, 30));
        Assert.True(world.IsCellVisible(1, 28, 30));
    }

    [Fact]
    public void Without_the_rule_night_changes_nothing()
    {
        var world = World(PlayRules.None);
        var scout = world.SpawnUnit("SCOUT", 1, FixVec2.CellCenter(20, 30), stats: Scout(sight: 12));

        RunThrough(world, NightFalls);
        Assert.False(world.IsSightNight);
        Assert.True(world.IsCellVisible(1, 32, 30));
        Assert.Equal(12, world.SightNow(scout, 12));
    }

    [Fact]
    public void Night_keeps_one_level_and_the_cells_beyond_whole_levels()
    {
        var world = World(PlayRules.NightSight);
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(20, 30), stats: Scout(sight: 8));

        // Only the radius counts (radius / 4 levels), whatever moves the unit.
        Assert.Equal(4, world.SightNow(tank, 8, night: true)); // level 2 → 1
        Assert.Equal(4, world.SightNow(tank, 4, night: true)); // level 1 stays
        Assert.Equal(3, world.SightNow(tank, 3, night: true)); // below a level: unchanged
        Assert.Equal(6, world.SightNow(tank, 10, night: true)); // level 2 + 2 cells → level 1 + 2 cells
        Assert.Equal(6, world.SightNow(tank, 6, night: true));
        Assert.Equal(8, world.SightNow(tank, 8, night: false));
    }

    [Fact]
    public void An_aircraft_keeps_its_extra_cells_at_night()
    {
        var world = World(PlayRules.NightSight);
        world.SpawnUnit("PLANE", 1, FixVec2.CellCenter(20, 30), stats: Scout(sight: 10, MovementClass.Air)); // level 2 + 2 cells

        RunThrough(world, NightFalls - SimWorld.VisionInterval);
        Assert.True(world.IsCellVisible(1, 30, 30));

        RunThrough(world, NightFalls);
        Assert.True(world.IsCellVisible(1, 26, 30)); // level 1 + 2 cells
        Assert.False(world.IsCellVisible(1, 27, 30));
    }

    [Fact]
    public void The_rule_is_part_of_Original_its_text_form_and_the_state_hash()
    {
        Assert.True(PlayRuleSet.Original.HasFlag(PlayRules.NightSight));
        Assert.False(PlayRuleSet.BlueHeatPort.HasFlag(PlayRules.NightSight));
        Assert.EndsWith("+night", PlayRuleSet.Format(PlayRuleSet.Original));
        Assert.True(PlayRuleSet.TryParse(PlayRuleSet.Format(PlayRuleSet.Original), out var original));
        Assert.Equal(PlayRuleSet.Original, original);
        Assert.True(PlayRuleSet.TryParse("original", out var preset));
        Assert.True(preset.HasFlag(PlayRules.NightSight));
        // Setups saved before the rule list it without "night" and keep their rules.
        Assert.True(PlayRuleSet.TryParse("solar+repair+neutral+pauselimit", out var older));
        Assert.False(older.HasFlag(PlayRules.NightSight));

        Assert.NotEqual(World(PlayRules.None).StateHash(), World(PlayRules.NightSight).StateHash());
    }

    [Fact]
    public void A_unit_underground_is_not_affected()
    {
        var world = World(PlayRules.NightSight);
        world.SetUnderground(new NavGrid(60, 60));
        var digger = world.SpawnUnit("DIGGER", 1, FixVec2.CellCenter(20, 30), 0, Scout(sight: 12), SimWorld.UndergroundLayer);

        Assert.Equal(12, world.SightNow(digger, 12, night: true));
        RunThrough(world, NightFalls);
        Assert.True(world.IsSightNight);
        Assert.True(world.IsCellVisible(1, 32, 30, SimWorld.UndergroundLayer)); // the full 12 cells below
    }
}
