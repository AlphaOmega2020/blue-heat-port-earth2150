using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Buildings whose site completes itself (StructureStats.BuildsAlone, UCS; issue #99): once up, the site grows by one unit of
/// work a tick however many builders stand by, and only the builder that put it up is held, while its scaffold closes. The type
/// without the property (ED's rule) is held by PlannedSiteTests, ProductionTests and the last test here.
/// </summary>
public class SelfBuildingSiteTests
{
    private const int Total = 120;
    private const int Closing = 20;

    private static readonly UnitStats Depot = Building(alone: true);

    /// <summary>The same building, but one that needs its builder.</summary>
    private static readonly UnitStats Manual = Building(alone: false);

    private static readonly UnitStats Builder = new() { MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3), DisableResist = 100 };

    private static UnitStats Building(bool alone) => new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = Total, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Rect(3, 3, 1, 1), BuildsAlone = alone, DomeClosingTicks = alone ? Closing : 0 },
    };

    private static SimWorld World()
    {
        var world = new SimWorld(new NavGrid(64, 64), seed: 5)
        {
            StatsResolver = blueprint => blueprint switch { "DEPOT" => Depot, "MANUAL" => Manual, _ => Builder },
        };
        world.SetMoney(1, 1000);
        return world;
    }

    private static Unit SpawnBuilder(SimWorld world, int x, int y) => world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(x, y), stats: Builder);

    private static Unit? Site(SimWorld world, int x = 21, int y = 21) => world.Units.FirstOrDefault(u => u.IsStructure && u.Position.Cell == (x, y));

    private static Unit RunUntilSite(SimWorld world, int x = 21, int y = 21)
    {
        for (var i = 0; i < 40 * SimWorld.TicksPerSecond; i++)
        {
            if (Site(world, x, y) is { } site)
                return site;
            world.Step();
        }

        throw new Xunit.Sdk.XunitException($"No site went up at ({x},{y}).");
    }

    /// <summary>Steps until the site is done; returns the ticks since it went up, or -1 when it is not done in three times its time.</summary>
    private static int TicksToFinish(SimWorld world, Unit site)
    {
        for (var ticks = 1; ticks <= 3 * Total; ticks++) // the step that put it up did its first unit of work
        {
            if (!site.UnderConstruction)
                return ticks;
            world.Step();
        }

        return -1;
    }

    /// <summary>Steps until the site has done <paramref name="progress"/> ticks of work.</summary>
    private static void RunToProgress(SimWorld world, Unit site, int progress)
    {
        for (var i = 0; i < 3 * Total && site.BuildProgress < Fix.FromInt(progress); i++)
            world.Step();
        Assert.Equal(Fix.FromInt(progress), site.BuildProgress);
    }

    [Theory]
    [InlineData(0)] // assembles itself for two reasons (Unit.SelfBuild too): still one unit of work a tick
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_site_takes_its_build_time_however_many_builders_it_was_ordered_with(int count)
    {
        var world = World();
        var builders = Enumerable.Range(0, count).Select(i => SpawnBuilder(world, 17, 20 + i)).ToList();
        world.Issue(new BuildCommand(1, builders.Select(b => b.Id).ToList(), "DEPOT", 21, 21, 0));
        world.Step();
        Assert.All(builders, b => Assert.NotNull(b.PlannedBuild)); // all of them were given the order
        var site = RunUntilSite(world);
        Assert.Equal(Fix.One, site.BuildProgress); // the first unit of work falls in the tick it goes up
        Assert.Equal(Total, TicksToFinish(world, site));
        Assert.Equal(site.MaxHp, site.Hp);
        Assert.Equal(900, world.Player(1).Money);
    }

    [Fact]
    public void The_builder_is_held_while_the_scaffold_closes_and_then_free()
    {
        var world = World();
        var builder = SpawnBuilder(world, 17, 21);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var site = RunUntilSite(world);
        for (var i = 1; i < Closing; i++) // the site has done one tick already
        {
            Assert.True(builder.Order == UnitOrder.Build, $"{builder.Order} at progress {site.BuildProgress}");
            Assert.Equal(site.Id, builder.BuildSiteId);
            world.Step();
            if (site.BuildProgress < Fix.FromInt(Closing))
                Assert.Equal(world.Tick - 1, builder.LastWorkTick); // it shows its work animation meanwhile
        }

        Assert.Equal(Fix.FromInt(Closing), site.BuildProgress);
        world.Step(); // units go before the site they are on: it reads the full closing on its next tick
        Assert.Equal(UnitOrder.Idle, builder.Order);
        Assert.True(site.UnderConstruction);
    }

    [Fact]
    public void The_next_building_of_the_Shift_list_goes_up_while_the_first_is_under_construction_each_paid_at_its_start()
    {
        var world = World();
        var builder = SpawnBuilder(world, 17, 21);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0, Queue: OrderQueue.Append));
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 25, 0, Queue: OrderQueue.Append));
        world.Step();
        Assert.Equal(1000, world.Player(1).Money);
        var first = RunUntilSite(world);
        Assert.Equal(900, world.Player(1).Money);
        Assert.Null(Site(world, 21, 25));
        var second = RunUntilSite(world, 21, 25);
        Assert.True(first.UnderConstruction, $"the first was done ({first.BuildProgress}) before the second went up");
        Assert.True(second.UnderConstruction);
        Assert.Equal(800, world.Player(1).Money);
    }

    [Fact]
    public void The_other_builders_of_the_order_are_free_when_the_site_goes_up_and_go_on_with_their_lists()
    {
        var world = World();
        var near = SpawnBuilder(world, 17, 21);
        var far = SpawnBuilder(world, 5, 21);
        var third = SpawnBuilder(world, 5, 24);
        world.Issue(new BuildCommand(1, [near.Id, far.Id, third.Id], "DEPOT", 21, 21, 0));
        world.Issue(new MoveCommand(1, [far.Id], 5, 50, Queue: OrderQueue.Append));
        world.Step();
        for (var i = 0; i < 40 * SimWorld.TicksPerSecond && Site(world) == null; i++)
        {
            Assert.NotNull(far.PlannedBuild); // it was on its way to the site until now
            Assert.NotNull(third.PlannedBuild);
            world.Step();
        }

        Assert.NotNull(Site(world));
        Assert.Equal(UnitOrder.Build, near.Order);
        Assert.All([far, third], b => Assert.Equal(UnitOrder.Idle, b.Order));
        Assert.All([far, third], b => Assert.Null(b.PlannedBuild));
        Assert.Empty(third.CurrentPath); // it does not drive on to the site
        Assert.Single(far.Behaviour.QueuedOrders);
        world.Step();
        Assert.Equal(UnitOrder.Move, far.Order);
        Assert.Empty(far.Behaviour.QueuedOrders);
    }

    [Theory]
    [InlineData("stop", 5)]
    [InlineData("stop", 30)]
    [InlineData("move", 5)]
    [InlineData("move", 30)]
    [InlineData("destroy", 5)]
    [InlineData("destroy", 30)]
    public void A_site_goes_on_without_its_builder(string how, int progress)
    {
        var world = World();
        var builder = SpawnBuilder(world, 17, 21);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var site = RunUntilSite(world);
        RunToProgress(world, site, progress);
        switch (how)
        {
            case "stop":
                world.Issue(new StopCommand(1, [builder.Id]));
                break;
            case "move":
                world.Issue(new MoveCommand(1, [builder.Id], 5, 50));
                break;
            default:
                Assert.True(world.ScriptKillUnit(builder.Id));
                break;
        }

        world.Step();
        Assert.True(site.UnderConstruction);
        if (how == "destroy")
            Assert.DoesNotContain(world.Units, u => u.Id == builder.Id);
        else
            Assert.Equal(how == "stop" ? UnitOrder.Idle : UnitOrder.Move, builder.Order);
        Assert.Equal(Total - progress, TicksToFinish(world, site)); // not a tick lost
    }

    [Fact]
    public void A_builder_knocked_out_during_the_closing_is_free_after_it()
    {
        var world = World();
        var builder = SpawnBuilder(world, 17, 21);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var site = RunUntilSite(world);
        typeof(Unit).GetProperty(nameof(Unit.Electronics))!.SetValue(builder, Unit.ElectronicsCap); // non-null: named by nameof; does not recover
        RunToProgress(world, site, Closing);
        Assert.Equal(UnitOrder.Build, builder.Order);
        Assert.True(builder.LastWorkTick < world.Tick - 5); // knocked out it does not work
        world.Step();
        Assert.True(builder.IsDisabled);
        Assert.Equal(UnitOrder.Idle, builder.Order);
    }

    [Fact]
    public void A_jammed_builders_list_goes_on_when_the_jamming_ends()
    {
        var world = World();
        var builder = SpawnBuilder(world, 17, 21);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        world.Issue(new MoveCommand(1, [builder.Id], 17, 40, Queue: OrderQueue.Append));
        world.Step();
        // An enemy screamer in reach: the builder is jammed from before its site goes up until after the closing.
        var screamer = world.SpawnUnit("SCREAMER", 2, FixVec2.CellCenter(14, 21), stats: new UnitStats
        {
            MaxHp = 600, Speed = Fix.FromInt(2), SightRadius = 8, Sensor = new SensorStats(0, 3, 0),
        });
        for (var i = 0; i < SimWorld.LookRoundInterval && !builder.IsJammed; i++)
            world.Step();
        Assert.True(builder.IsJammed);
        var site = RunUntilSite(world);
        Assert.Equal(UnitOrder.Build, builder.Order);
        RunToProgress(world, site, Closing + 10);
        Assert.True(builder.IsJammed);
        Assert.Equal(UnitOrder.Idle, builder.Order);
        Assert.Single(builder.Behaviour.QueuedOrders); // it waits for the end of the jamming

        Assert.True(world.ScriptKillUnit(screamer.Id));
        for (var i = 0; i < 4 * SimWorld.LookRoundInterval && builder.IsJammed; i++)
            world.Step();
        Assert.False(builder.IsJammed);
        for (var i = 0; i < 40 * SimWorld.TicksPerSecond && builder.Position.Cell != (17, 40); i++)
            world.Step();
        Assert.Equal((17, 40), builder.Position.Cell);
    }

    [Fact]
    public void A_site_sold_during_the_closing_frees_its_builder_for_its_list()
    {
        var world = World();
        var builder = SpawnBuilder(world, 17, 21);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        world.Issue(new MoveCommand(1, [builder.Id], 17, 40, Queue: OrderQueue.Append));
        var site = RunUntilSite(world);
        RunToProgress(world, site, 5);
        world.Issue(new SellCommand(1, site.Id));
        world.Step();
        Assert.Null(Site(world));
        world.Step();
        world.Step();
        Assert.Equal(UnitOrder.Move, builder.Order);
        Assert.Empty(builder.Behaviour.QueuedOrders);
    }

    [Theory]
    [InlineData(OrderQueue.Now)]
    [InlineData(OrderQueue.Append)]
    public void An_order_to_help_leaves_the_builders_order_and_list_alone(OrderQueue queue)
    {
        var world = World();
        var builder = SpawnBuilder(world, 17, 21);
        var other = SpawnBuilder(world, 5, 5);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var site = RunUntilSite(world);
        world.Issue(new MoveCommand(1, [other.Id], 60, 5));
        world.Issue(new MoveCommand(1, [other.Id], 60, 60, Queue: OrderQueue.Append));
        world.Step();
        Assert.Equal(UnitOrder.Move, other.Order);
        Assert.Single(other.Behaviour.QueuedOrders);

        world.Issue(new AssistBuildCommand(1, [other.Id], site.Id, queue));
        world.Step();
        Assert.True(site.UnderConstruction);
        Assert.False(SimWorld.TakesHelp(site));
        Assert.Equal(UnitOrder.Move, other.Order);
        Assert.IsType<MoveCommand>(Assert.Single(other.Behaviour.QueuedOrders));
    }

    [Fact]
    public void A_Shift_copy_of_an_order_whose_site_stands_is_dropped()
    {
        var world = World();
        var first = SpawnBuilder(world, 17, 21);
        var second = SpawnBuilder(world, 5, 21);
        world.Issue(new MoveCommand(1, [second.Id], 8, 21));
        world.Issue(new BuildCommand(1, [first.Id, second.Id], "DEPOT", 21, 21, 0, Queue: OrderQueue.Append));
        world.Step();
        Assert.IsType<BuildCommand>(Assert.Single(second.Behaviour.QueuedOrders));
        // The second is kept on its first move until the site stands, then its copy comes up.
        var site = RunUntilSite(world);
        Assert.Equal(UnitOrder.Move, second.Order); // the trigger: its copy has not come up yet
        for (var i = 0; i < 2 * Total && second.Order == UnitOrder.Move && site.UnderConstruction; i++)
        {
            Assert.Single(second.Behaviour.QueuedOrders);
            world.Step();
        }

        world.Step();
        Assert.True(site.UnderConstruction, "the copy came up only after the building was done");
        Assert.Empty(second.Behaviour.QueuedOrders);
        Assert.Equal(UnitOrder.Idle, second.Order);
        Assert.Equal(900, world.Player(1).Money);
    }

    [Fact]
    public void A_restored_site_without_a_builder_goes_on_in_step_with_the_live_world()
    {
        // As a site paused in a save of an older build: under construction, no builder, not marked as assembling itself.
        var a = World();
        var builder = SpawnBuilder(a, 17, 21);
        a.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var site = RunUntilSite(a);
        RunToProgress(a, site, 30);
        Assert.True(a.ScriptKillUnit(builder.Id));
        a.Step();

        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(a.CaptureSnapshot()))!; // non-null: a snapshot just written
        Assert.False(snapshot.Entities.Single(e => e.Id == site.Id).SelfBuild);
        var b = World();
        SpawnBuilder(b, 1, 1);
        b.ApplySnapshot(snapshot);
        Assert.DoesNotContain(b.Units, u => u.TypeId == "BUILDER");
        var copy = Site(b);
        Assert.NotNull(copy);
        Assert.True(copy.UnderConstruction);
        for (var i = 0; i < Total; i++)
        {
            Assert.Equal(a.StateHash(), b.StateHash());
            a.Step();
            b.Step();
        }

        Assert.False(copy.UnderConstruction);
        Assert.Equal(a.StateHash(), b.StateHash());
    }

    [Fact]
    public void A_snapshot_in_the_middle_of_the_closing_keeps_the_builder_held_as_in_the_live_world()
    {
        var a = World();
        var builder = SpawnBuilder(a, 17, 21);
        a.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        a.Issue(new MoveCommand(1, [builder.Id], 17, 40, Queue: OrderQueue.Append));
        RunToProgress(a, RunUntilSite(a), 10);
        var b = World();
        SpawnBuilder(b, 1, 1);
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(a.CaptureSnapshot()))!); // non-null: a snapshot just written
        var copy = b.Units.Single(u => u.TypeId == "BUILDER");
        Assert.Equal(UnitOrder.Build, copy.Order);
        for (var i = 0; i < 2 * Total; i++)
        {
            Assert.Equal(a.StateHash(), b.StateHash());
            a.Step();
            b.Step();
        }

        Assert.NotEqual(UnitOrder.Build, copy.Order);
        Assert.False(Site(b)!.UnderConstruction); // non-null: the site stood in the snapshot and nothing attacks it
    }

    [Fact]
    public void A_building_without_the_property_still_waits_for_its_builder()
    {
        var world = World();
        var builder = SpawnBuilder(world, 17, 21);
        world.Issue(new BuildCommand(1, [builder.Id], "MANUAL", 21, 21, 0));
        var site = RunUntilSite(world);
        for (var i = 0; i < 30; i++)
            world.Step();
        Assert.True(SimWorld.TakesHelp(site));
        Assert.Equal(UnitOrder.Build, builder.Order);
        world.Issue(new StopCommand(1, [builder.Id]));
        world.Step();
        var stopped = site.BuildProgress;
        Assert.InRange(stopped.FloorToInt(), 1, Total - 1);
        for (var i = 0; i < 2 * Total; i++)
            world.Step();
        Assert.Equal(stopped, site.BuildProgress);
        Assert.True(site.UnderConstruction);
    }
}
