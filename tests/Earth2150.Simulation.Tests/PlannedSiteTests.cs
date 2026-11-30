using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// A building's site goes up when its builder gets there, as in the original (SimWorld.PlannedSites): the builder carries the
/// plan, the scaffold goes up once it stands beside the site and has turned, the place is checked again then, and the price
/// is paid then (port: in full).
/// </summary>
public class PlannedSiteTests
{
    private static readonly UnitStats Depot = new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 40, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Rect(3, 3, 1, 1) },
    };

    private static readonly UnitStats Builder = new() { MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3) };

    private static readonly UnitStats Tank = new() { MaxHp = 200, Speed = Fix.FromInt(3) };

    private static SimWorld World(int money = 1000)
    {
        var world = new SimWorld(new NavGrid(48, 48), seed: 5)
        {
            StatsResolver = blueprint => blueprint switch
            {
                "DEPOT" => Depot,
                "TANK" => Tank,
                _ => Builder,
            },
        };
        world.SetMoney(1, money);
        return world;
    }

    private static Unit? Site(SimWorld world) => world.Units.FirstOrDefault(u => u.TypeId == "DEPOT");

    /// <summary>Steps until the site is up (or the ticks run out); returns it.</summary>
    private static Unit? RunUntilSite(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks && Site(world) == null; i++)
            world.Step();
        return Site(world);
    }

    [Fact]
    public void The_site_goes_up_and_is_paid_only_when_the_builder_stands_beside_it()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 5), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        world.Step();
        Assert.Null(Site(world));
        Assert.Equal(1000, world.Player(1).Money);
        Assert.Equal(UnitOrder.Build, builder.Order);
        Assert.Equal((21, 21), (builder.PlannedBuild!.X, builder.PlannedBuild.Y)); // the order was given: it carries the plan
        Assert.True(world.Nav.IsPassable(21, 21)); // nothing stands there yet

        var site = RunUntilSite(world, 30 * SimWorld.TicksPerSecond);
        Assert.NotNull(site);
        Assert.True(site.UnderConstruction);
        Assert.Equal(900, world.Player(1).Money);
        Assert.Null(builder.PlannedBuild);
        Assert.Equal(site.Id, builder.BuildSiteId);
        // It put the site up from a cell beside one of the site's cells along a side.
        var cell = builder.Position.Cell;
        Assert.DoesNotContain(cell, site.Footprint);
        Assert.Contains(site.Footprint, c => System.Math.Abs(c.X - cell.X) + System.Math.Abs(c.Y - cell.Y) == 1);

        for (var i = 0; i < 400 && site.UnderConstruction; i++)
            world.Step();
        Assert.False(site.UnderConstruction);
        world.Step(); // the builder finds its site finished on its next tick
        Assert.Equal(UnitOrder.Idle, builder.Order);
    }

    [Fact]
    public void A_place_taken_while_the_builder_is_on_its_way_drops_the_order_unpaid()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 5), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        world.Step();
        // A tank parks on the site before the builder gets there (the original refuses a site with a unit on it, 0x428600).
        world.SpawnUnit("TANK", 2, FixVec2.CellCenter(21, 21), stats: Tank);
        var rejected = new List<string>();
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond && builder.Order == UnitOrder.Build; i++)
        {
            world.Step();
            rejected.AddRange(world.Events.OfType<CommandRejected>().Where(e => e.Player == 1).Select(e => e.Reason));
        }

        Assert.Null(Site(world));
        Assert.Equal(UnitOrder.Idle, builder.Order);
        Assert.Null(builder.PlannedBuild);
        Assert.Equal(1000, world.Player(1).Money);
        Assert.Single(rejected);
    }

    [Fact]
    public void Short_of_money_the_builder_waits_beside_the_site_until_it_can_pay()
    {
        var world = World(money: 100);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(15, 21), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        world.Step();
        world.SetMoney(1, 40); // spent elsewhere after the order
        Assert.Null(RunUntilSite(world, 20 * SimWorld.TicksPerSecond));
        Assert.Equal(UnitOrder.Build, builder.Order);
        Assert.NotNull(builder.PlannedBuild);
        Assert.Equal(40, world.Player(1).Money);

        world.SetMoney(1, 140);
        var site = RunUntilSite(world, 5);
        Assert.NotNull(site);
        Assert.Equal(40, world.Player(1).Money);
    }

    [Fact]
    public void Builders_given_one_order_put_one_site_up_and_all_work_on_it()
    {
        var world = World();
        var near = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(17, 21), stats: Builder);
        var far = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 21), stats: Builder);
        world.Issue(new BuildCommand(1, [near.Id, far.Id], "DEPOT", 21, 21, 0));
        var site = RunUntilSite(world, 30 * SimWorld.TicksPerSecond);
        Assert.NotNull(site);
        Assert.Single(world.Units, u => u.TypeId == "DEPOT");
        Assert.Equal(900, world.Player(1).Money);
        Assert.All([near, far], b => Assert.Equal(site.Id, b.BuildSiteId));
        Assert.All([near, far], b => Assert.Null(b.PlannedBuild));

        var lastWork = near.LastWorkTick;
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond && site.UnderConstruction; i++)
            world.Step();
        Assert.False(site.UnderConstruction);
        Assert.NotEqual(lastWork, near.LastWorkTick);
    }

    [Fact]
    public void A_builder_on_its_way_keeps_its_plan_through_a_snapshot()
    {
        var a = World();
        var builder = a.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 5), stats: Builder);
        a.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        for (var i = 0; i < 10; i++)
            a.Step();
        Assert.NotNull(builder.PlannedBuild);

        var json = JsonSerializer.Serialize(a.CaptureSnapshot());
        var b = World();
        b.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(1, 1), stats: Builder);
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        var copy = b.Units.Single(u => u.TypeId == "BUILDER");
        Assert.NotNull(copy.PlannedBuild);
        Assert.Equal(builder.PlannedBuild.Footprint, copy.PlannedBuild.Footprint);
        Assert.Equal(a.StateHash(), b.StateHash());
        for (var i = 0; i < 20 * SimWorld.TicksPerSecond; i++)
        {
            a.Step();
            b.Step();
            Assert.Equal(a.StateHash(), b.StateHash());
        }

        Assert.NotNull(Site(b));
    }
}
