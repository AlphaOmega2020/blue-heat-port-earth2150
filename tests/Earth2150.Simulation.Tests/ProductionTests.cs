using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

public class ProductionTests
{
    private static readonly UnitStats Tank = new() { MaxHp = 200, Cost = 500, BuildTicks = 100 };

    private static readonly UnitStats Factory = new()
    {
        MaxHp = 2000, Cost = 1000, BuildTicks = 200, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.Rect(3, 3) },
    };

    private static readonly UnitStats Small = new()
    {
        MaxHp = 2000, Cost = 1000, BuildTicks = 200, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.Rect(2, 2) },
    };

    private static readonly UnitStats Builder = new() { MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3) };

    private static SimWorld World(NavGrid? nav = null)
    {
        var world = new SimWorld(nav ?? new NavGrid(48, 48), seed: 5)
        {
            StatsResolver = blueprint => blueprint switch
            {
                "FACTORY" => Factory,
                "SMALL" => Small,
                "BUILDER" => Builder,
                _ => Tank,
            },
        };
        world.SetMoney(1, 2000);
        return world;
    }

    private static List<(int X, int Y)> Square(int x, int y, int size = 3) =>
        Enumerable.Range(0, size * size).Select(i => (x + i % size, y + i / size)).ToList();

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    /// <summary>Steps until a site of the type is up (a builder puts it up when it gets there); fails if it takes too long.</summary>
    private static Unit RunUntilSite(SimWorld world, string typeId, int maxTicks = 800)
    {
        for (var i = 0; i < maxTicks; i++)
        {
            world.Step();
            var site = world.Units.FirstOrDefault(u => u.TypeId == typeId);
            if (site != null)
                return site;
        }

        throw new Xunit.Sdk.XunitException($"No {typeId} site went up in {maxTicks} ticks.");
    }

    [Fact]
    public void Factory_produces_queued_units_and_charges_for_them()
    {
        var world = World();
        var factory = world.SpawnStructure("FACTORY", 1, (20, 20), 0, Factory, Square(20, 20));
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        world.Issue(new SetRallyPointCommand(1, factory.Id, 30, 30));
        Run(world, 1);
        Assert.Equal(1500, world.Player(1).Money); // first item paid when it starts

        Run(world, 260);
        var tanks = world.Units.Where(u => u.TypeId == "TANK").ToList();
        Assert.Equal(2, tanks.Count);
        Assert.Equal(1000, world.Player(1).Money);
        Assert.Empty(factory.ProductionQueue);
    }

    [Fact]
    public void Production_waits_for_money_and_cancel_refunds()
    {
        var world = World();
        world.SetMoney(1, 300);
        var factory = world.SpawnStructure("FACTORY", 1, (20, 20), 0, Factory, Square(20, 20));
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        Run(world, 150);
        Assert.DoesNotContain(world.Units, u => u.TypeId == "TANK");

        world.SetMoney(1, 600);
        Run(world, 10);
        Assert.Equal(100, world.Player(1).Money);
        world.Issue(new CancelProductionCommand(1, factory.Id));
        Run(world, 1);
        Assert.Equal(600, world.Player(1).Money);
        Assert.Empty(factory.ProductionQueue);
    }

    [Fact]
    public void Builders_construct_a_placed_building()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 5), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "FACTORY", 15, 15, 0));
        Run(world, 1);
        // The site goes up when the builder gets there, and the price is paid then, not at the order.
        Assert.DoesNotContain(world.Units, u => u.TypeId == "FACTORY");
        Assert.Equal(2000, world.Player(1).Money);
        Assert.NotNull(builder.PlannedBuild);

        var site = RunUntilSite(world, "FACTORY");
        Assert.True(site.UnderConstruction);
        Assert.Equal(1000, world.Player(1).Money);
        Assert.Null(builder.PlannedBuild);
        Assert.False(world.Nav.IsPassable(16, 16));

        Run(world, 400);
        Assert.False(site.UnderConstruction);
        Assert.Equal(site.Stats.MaxHp, site.Hp);
        Assert.Equal(UnitOrder.Idle, builder.Order);
    }

    [Fact]
    public void Cancel_removes_the_chosen_queue_item()
    {
        var world = World();
        var factory = world.SpawnStructure("FACTORY", 1, (20, 20), 0, Factory, Square(20, 20));
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        world.Issue(new ProduceCommand(1, factory.Id, "BUILDER"));
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        world.Step();
        world.Issue(new CancelProductionCommand(1, factory.Id, 1));
        world.Step();
        Assert.Equal(["TANK", "TANK"], factory.ProductionQueue);
        Assert.Equal(1500, world.Player(1).Money); // the paid first item is untouched

        world.Issue(new CancelProductionCommand(1, factory.Id, 0));
        world.Step();
        // The cancelled item is refunded and the next tank starts (and is paid) in the same tick.
        Assert.Single(factory.ProductionQueue);
        Assert.True(factory.ProductionPaid);
        Assert.Equal(1500, world.Player(1).Money);
        Assert.True(factory.ProductionProgress < Fix.FromInt(5));
    }

    [Fact]
    public void A_unit_on_a_new_site_stops_it_as_in_the_original()
    {
        // The original's builders give up a site with a unit on one of its cells (Earth2150.exe 0x428630): refused, nothing paid.
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(16, 16), stats: Tank);
        var money = world.Player(1).Money;
        world.Issue(new BuildCommand(1, [], "FACTORY", 15, 15, 0));
        world.Step();
        Assert.Contains(world.Events, e => e is CommandRejected { Reason: "site blocked" });
        Assert.DoesNotContain(world.Units, u => u.TypeId == "FACTORY");
        Assert.Equal(money, world.Player(1).Money);

        // Once it has driven off, the site is accepted.
        world.Issue(new MoveCommand(1, [tank.Id], 30, 30));
        Run(world, 120);
        world.Issue(new BuildCommand(1, [], "FACTORY", 15, 15, 0));
        world.Step();
        Assert.Contains(world.Units, u => u.TypeId == "FACTORY");
    }

    [Fact]
    public void Builders_on_neighbouring_sites_do_not_deadlock()
    {
        var world = World();
        world.SetMoney(1, 5000);
        var a = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 20), stats: Builder);
        var b = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 22), stats: Builder);
        world.Issue(new BuildCommand(1, [a.Id], "SMALL", 20, 18, 0));
        world.Issue(new BuildCommand(1, [b.Id], "SMALL", 20, 21, 0));
        Run(world, 600);
        var sites = world.Units.Where(u => u.TypeId == "SMALL").ToList();
        Assert.Equal(2, sites.Count);
        Assert.All(sites, site => Assert.False(site.UnderConstruction));
    }

    [Fact]
    public void A_builder_ringed_by_units_that_cannot_move_does_not_search_its_way_every_tick()
    {
        // A 3×3 site ringed two cells deep by units that cannot be pushed: the builder cannot get near it. It stops short of the ring
        // and plans its way again a second later at the soonest; it searched for its way almost every tick (949 searches in 1 200
        // ticks).
        var world = World();
        world.Profiler = new Diagnostics.SimProfiler();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 21), stats: Builder);
        var post = new UnitStats { MaxHp = 100, Speed = Fix.Zero };
        for (var y = 18; y <= 24; y++)
        {
            for (var x = 18; x <= 24; x++)
            {
                if (x < 20 || x > 22 || y < 20 || y > 22)
                    world.SpawnUnit("POST", 1, FixVec2.CellCenter(x, y), stats: post);
            }
        }

        world.Issue(new BuildCommand(1, [builder.Id], "FACTORY", 20, 20, 0));
        Run(world, 1200);
        // The builder never gets to a work cell, so the site is never put up (and never paid): it keeps the plan.
        Assert.DoesNotContain(world.Units, u => u.TypeId == "FACTORY");
        Assert.NotNull(builder.PlannedBuild);
        Assert.Equal(2000, world.Player(1).Money);
        Assert.Equal(UnitOrder.Build, builder.Order);
        Assert.InRange(world.Profiler.PathSearches, 1, 70); // about one a second (57), not one a tick (949)
    }

    [Fact]
    public void A_builder_that_cannot_reach_its_site_plans_its_way_again_a_second_later_at_the_soonest()
    {
        // The builder stands in a pocket closed off by cliffs: every way to the site ends at the pocket's cell nearest it, short of
        // the site. It planned that way again every tick.
        var nav = new NavGrid(48, 48);
        for (var y = 3; y <= 9; y++)
        {
            for (var x = 3; x <= 9; x++)
            {
                if (x is 3 or 9 || y is 3 or 9)
                    nav.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        var world = World(nav);
        world.Profiler = new Diagnostics.SimProfiler();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(6, 6), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "FACTORY", 20, 20, 0));
        Run(world, 600);
        Assert.Equal(UnitOrder.Build, builder.Order);
        Assert.NotNull(builder.PlannedBuild); // the site is not up: the builder never gets to its work cell
        Assert.DoesNotContain(world.Units, u => u.TypeId == "FACTORY");
        Assert.InRange(world.Profiler.PathSearches, 1, 40); // one a second (30 in 600 ticks), not one a tick
    }

    [Fact]
    public void Assist_resumes_an_abandoned_site()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 5), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "FACTORY", 15, 15, 0));
        var site = RunUntilSite(world, "FACTORY");
        Run(world, 20);
        world.Issue(new MoveCommand(1, [builder.Id], 2, 2)); // abandon
        Run(world, 120);
        Assert.True(site.UnderConstruction);

        world.Issue(new AssistBuildCommand(1, [builder.Id], site.Id));
        Run(world, 500);
        Assert.False(site.UnderConstruction);
    }

    [Fact]
    public void Building_on_blocked_cells_or_without_money_is_rejected()
    {
        var world = World();
        world.SpawnStructure("FACTORY", 1, (10, 10), 0, Factory, Square(10, 10));
        var log = new List<SimEvent>();
        world.Issue(new BuildCommand(1, [], "FACTORY", 11, 11, 0));
        world.Step();
        log.AddRange(world.Events);
        world.SetMoney(1, 10);
        world.Issue(new BuildCommand(1, [], "FACTORY", 30, 30, 0));
        world.Step();
        log.AddRange(world.Events);

        Assert.Equal(2, log.OfType<CommandRejected>().Count());
        Assert.Single(world.Units, u => u.TypeId == "FACTORY");
    }

    [Fact]
    public void Unfinished_factories_do_not_produce()
    {
        var world = World();
        world.Issue(new BuildCommand(1, [], "FACTORY", 20, 20, 0)); // self-building site
        world.Step();
        var site = world.Units.Single(u => u.TypeId == "FACTORY");
        world.Issue(new ProduceCommand(1, site.Id, "TANK"));
        world.Step();
        Assert.Empty(site.ProductionQueue); // rejected while under construction

        Run(world, 210);
        Assert.False(site.UnderConstruction);
        world.Issue(new ProduceCommand(1, site.Id, "TANK"));
        Run(world, 120);
        Assert.Contains(world.Units, u => u.TypeId == "TANK");
    }
}
