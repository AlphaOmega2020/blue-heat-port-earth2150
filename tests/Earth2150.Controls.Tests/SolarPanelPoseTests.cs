using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>
/// How an LC solar cell's panel stands at the game's clock (World/SolarPanelPose, from the original's state machine at
/// 0x4233C0): folded by night, turning from the dusk's yaw to <c>t − h</c> the shortest way at the equipment's turn rate with
/// the first step of the day, then unfolding a frame a tick, and following the clock once open.
/// </summary>
public class SolarPanelPoseTests
{
    private const int LastFrame = 39;
    private const int TurnRate = 256; // 1/256 of a turn a tick (LCCSB)
    private const int Dawn = 71, LastDay = 210;

    private static readonly UnitStats Plant = new()
    {
        MaxHp = 2400, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.PowerPlant, PowerRange = 10, ConnectRange = 10, AddOn = "SOLARCELL", MaxAddOns = 10 },
    };

    private static readonly UnitStats Cell = new()
    {
        MaxHp = 600, Speed = Fix.Zero, Structure = new StructureStats { PowerProduced = 100, IsAddOn = true, Solar = true },
    };

    private static UnitStats Resolve(string type) => type == "LCBPP" ? Plant : Cell;

    /// <summary>A world with a plant and a solar cell on it whose heading byte (the MIS file's) is <paramref name="heading"/>.</summary>
    private static (SimWorld World, Unit Cell, Unit Plant) Base(int heading = 64, int dayLength = SimWorld.TicksPerDay)
    {
        var world = new SimWorld(new NavGrid(40, 40), seed: 21) { StatsResolver = Resolve };
        var plant = world.SpawnStructure("LCBPP", 1, (10, 10), 0, Plant, [(10, 10)]);
        var cell = world.SpawnStructure("SOLARCELL", 1, (11, 11), (heading - 64) * 256 & 0xFFFF, Cell, [(11, 11)]);
        Assert.True(world.AttachAddOn(cell.Id, plant.Id));
        world.SetDayLength(dayLength);
        return (world, cell, plant);
    }

    /// <summary>Sets the clock to <paramref name="into"/> clock ticks past the start of clock step <paramref name="step"/> (the world tick stays 0).</summary>
    private static void At(SimWorld world, int step, int into = 0)
    {
        world.SetClockTick(step * 64 + into - SimWorld.SolarClockStartTick + SimWorld.TicksPerDay);
        Assert.Equal(step, world.ClockStep);
    }

    private static (int Yaw, int Frame) Pose(SimWorld world, Unit cell) => SolarPanelPose.Of(world, cell, LastFrame, TurnRate);

    private static int Mount(int heading, int step) => ((step - heading) & 255) << 8;

    [Theory]
    [InlineData(64, 0)]
    [InlineData(64, 30)]
    [InlineData(64, 255)]
    [InlineData(200, 5)]
    public void At_night_the_panel_is_folded_where_it_stopped_at_dusk_and_does_not_turn(int heading, int step)
    {
        var (world, cell, _) = Base(heading);
        foreach (var into in new[] { 0, 17, 63 })
        {
            At(world, step, into);
            Assert.Equal((Mount(heading, LastDay), 0), Pose(world, cell)); // yaw of the last day step, frame 0
        }
    }

    [Fact]
    public void After_dusk_the_panel_folds_a_frame_a_tick()
    {
        var (world, cell, _) = Base();
        At(world, LastDay + 1, 0);
        Assert.Equal((Mount(64, LastDay), LastFrame), Pose(world, cell)); // still open at the first night tick
        At(world, LastDay + 1, 10);
        Assert.Equal((Mount(64, LastDay), LastFrame - 10), Pose(world, cell));
        At(world, LastDay + 1, LastFrame);
        Assert.Equal((Mount(64, LastDay), 0), Pose(world, cell));
        At(world, LastDay + 1, LastFrame + 20);
        Assert.Equal((Mount(64, LastDay), 0), Pose(world, cell)); // folded
    }

    [Fact]
    public void The_first_step_of_the_day_turns_the_panel_the_short_way_and_then_unfolds_it()
    {
        // Heading byte 64: dusk yaw 146, dawn yaw 7. 117 steps forward are shorter than 139 back: 117 ticks at 1/256 a tick.
        var (world, cell, _) = Base(64);
        At(world, Dawn, 0);
        Assert.Equal((146 << 8, 0), Pose(world, cell));
        At(world, Dawn, 10);
        Assert.Equal(((146 + 10) << 8, 0), Pose(world, cell)); // forward, a turn rate a tick, still closed
        At(world, Dawn, 63);
        Assert.Equal(((146 + 63) << 8, 0), Pose(world, cell));
        At(world, Dawn + 1, 52); // 116 ticks in
        Assert.Equal(((146 + 116) << 8 & 0xFFFF, 0), Pose(world, cell));
        At(world, Dawn + 1, 53); // 117: arrived at the dawn's yaw, nothing unfolded yet
        Assert.Equal((Mount(64, Dawn), 0), Pose(world, cell));
        At(world, Dawn + 1, 54);
        Assert.Equal((Mount(64, Dawn), 1), Pose(world, cell)); // unfolding a frame a tick
        At(world, Dawn + 1, 63);
        Assert.Equal((Mount(64, Dawn), 10), Pose(world, cell));
        At(world, Dawn + 2, 0); // from the next step on its yaw follows the clock
        Assert.Equal((Mount(64, Dawn + 2), 11), Pose(world, cell));
        At(world, Dawn + 2, 27); // 155 ticks after the dawn: one frame short of the last (117 turning + 39 frames = 156)
        Assert.Equal((Mount(64, Dawn + 2), LastFrame - 1), Pose(world, cell));
        At(world, Dawn + 2, 28);
        Assert.Equal(LastFrame, Pose(world, cell).Frame);
        At(world, Dawn + 2, 60);
        Assert.Equal((Mount(64, Dawn + 2), LastFrame), Pose(world, cell)); // and stays there
    }

    [Fact]
    public void A_longer_day_leaves_the_panels_speeds_as_they_are()
    {
        // At twice the day's length a clock tick takes two world ticks: the turn takes 117 ticks all the same, so it is only
        // half as far along in clock ticks.
        var (world, cell, _) = Base(64, dayLength: 2 * SimWorld.TicksPerDay);
        At(world, Dawn, 5);
        Assert.Equal(((146 + 10) << 8, 0), Pose(world, cell)); // 5 clock ticks = 10 world ticks
        At(world, Dawn, 58);
        Assert.Equal(((146 + 116) << 8 & 0xFFFF, 0), Pose(world, cell)); // 58 clock ticks = 116 world ticks
        At(world, Dawn + 1, 0); // 64 clock ticks = 128 world ticks: 11 frames, and the turn (117 world ticks = 58 clock ticks) was over before this step
        Assert.Equal((Mount(64, Dawn + 1), 11), Pose(world, cell));
    }

    [Theory]
    [InlineData(64, 128)]
    [InlineData(0, 128)]
    [InlineData(200, 100)]
    [InlineData(31, 180)]
    [InlineData(64, LastDay)]
    public void Open_by_day_the_panel_points_the_clock_step_minus_its_heading(int heading, int step)
    {
        var (world, cell, _) = Base(heading);
        foreach (var into in new[] { 0, 31, 63 })
        {
            At(world, step, into);
            Assert.Equal((((step - heading) & 255) << 8, LastFrame), Pose(world, cell));
        }
    }

    [Fact]
    public void Every_open_panel_turns_a_step_further_with_each_step_of_the_clock()
    {
        var (world, cell, _) = Base(64);
        At(world, 128);
        var noon = Pose(world, cell).Yaw;
        At(world, 129);
        Assert.Equal(noon + 256, Pose(world, cell).Yaw);
    }

    [Fact]
    public void A_stopped_clock_shows_the_pose_of_its_hour()
    {
        var (world, cell, _) = Base(64, dayLength: 0);
        At(world, 128, 10);
        Assert.Equal((Mount(64, 128), LastFrame), Pose(world, cell)); // a frozen noon: open
        At(world, Dawn);
        Assert.Equal((Mount(64, Dawn), LastFrame), Pose(world, cell)); // a frozen dawn: open at the dawn's yaw
        At(world, 30);
        Assert.Equal((Mount(64, LastDay), 0), Pose(world, cell)); // a frozen night: folded
        At(world, LastDay + 1);
        Assert.Equal((Mount(64, LastDay), 0), Pose(world, cell));
    }

    [Fact]
    public void A_cell_without_a_finished_plant_stays_folded_at_its_mount()
    {
        var (world, cell, plant) = Base(64);
        At(world, 128);
        Assert.Equal((Mount(64, 128), LastFrame), Pose(world, cell));

        // The plant is gone: the cell's power counts no more (SimWorld.PowerOutput), and its panel folds at the mount.
        Assert.True(world.ScriptDamageUnit(plant.Id, 1_000_000));
        Assert.False(plant.IsAlive);
        Assert.Equal((0, 0), Pose(world, cell));

        // A cell never attached to a plant.
        var orphan = world.SpawnStructure("SOLARCELL", 1, (13, 13), 0, Cell, [(13, 13)]);
        Assert.Equal((0, 0), Pose(world, orphan));
    }

    [Fact]
    public void A_turn_rate_of_nothing_counts_as_the_smallest_one()
    {
        var (world, cell, _) = Base(64);
        At(world, Dawn, 5);
        Assert.Equal(((146 << 8) + 5, 0), SolarPanelPose.Of(world, cell, LastFrame, 0)); // one angle unit a tick, never a division by zero
    }
}
