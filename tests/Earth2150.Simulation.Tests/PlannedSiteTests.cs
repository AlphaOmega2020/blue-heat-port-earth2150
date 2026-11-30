using System.Globalization;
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

    /// <summary>A one-cell building whose cell lies one east of its anchor at heading 0 (a shape's cells need not include the anchor).</summary>
    private static readonly UnitStats Offset = new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 40, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.FromNative([(1, 0)]) },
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
                "EDGE" => Offset,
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
        // The order is accepted without the money (the builder carries only the type and the place); the price is checked when the
        // scaffold goes up.
        var world = World(money: 40);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(15, 21), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        world.Step();
        var rejected = world.Events.OfType<CommandRejected>().ToList();
        Assert.Empty(rejected);
        Assert.NotNull(builder.PlannedBuild);
        Assert.Equal(UnitOrder.Build, builder.Order);

        Assert.Null(RunUntilSite(world, 20 * SimWorld.TicksPerSecond));
        // It reached its cell beside the site and waits there.
        var cell = builder.Position.Cell;
        Assert.Empty(builder.CurrentPath);
        Assert.Contains(builder.PlannedBuild.Footprint, c => System.Math.Abs(c.X - cell.X) + System.Math.Abs(c.Y - cell.Y) == 1);
        Assert.Equal(UnitOrder.Build, builder.Order);
        Assert.NotNull(builder.PlannedBuild);
        Assert.Equal(40, world.Player(1).Money);

        world.SetMoney(1, 140);
        var site = RunUntilSite(world, SimWorld.ScriptCycleTicks + 5);
        Assert.NotNull(site);
        Assert.Equal(40, world.Player(1).Money);

        // Tried again every 20 ticks, not every tick (state 67): the money comes at every phase of the rhythm; the site never goes up
        // later than a cycle after it, and it goes up at once only where a try falls on that very tick.
        var delays = new List<int>();
        for (var phase = 0; phase < SimWorld.ScriptCycleTicks; phase++)
        {
            var other = World(money: 40);
            var walker = other.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(15, 21), stats: Builder);
            other.Issue(new BuildCommand(1, [walker.Id], "DEPOT", 21, 21, 0));
            for (var i = 0; i < 10 * SimWorld.TicksPerSecond + phase; i++)
                other.Step();
            Assert.Null(Site(other));
            other.SetMoney(1, 140);
            var waited = 0;
            while (Site(other) == null && waited <= SimWorld.ScriptCycleTicks + 5)
            {
                other.Step();
                waited++;
            }

            Assert.NotNull(Site(other));
            delays.Add(waited);
        }

        Assert.True(delays.Max() <= SimWorld.ScriptCycleTicks, $"delays {string.Join(",", delays)}");
        Assert.True(delays.Max() - delays.Min() >= SimWorld.ScriptCycleTicks - 2, $"delays {string.Join(",", delays)}");
    }

    [Fact]
    public void A_refused_place_drops_the_order_of_every_builder_given_it()
    {
        var world = World();
        var first = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(15, 21), stats: Builder);
        var second = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 21), stats: Builder);
        world.Issue(new BuildCommand(1, [first.Id, second.Id], "DEPOT", 21, 21, 0));
        world.Step();
        Assert.NotNull(second.PlannedBuild);
        world.SpawnUnit("TANK", 2, FixVec2.CellCenter(21, 21), stats: Tank);
        var rejected = new List<string>();
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond && (first.Order == UnitOrder.Build || second.Order == UnitOrder.Build); i++)
        {
            world.Step();
            rejected.AddRange(world.Events.OfType<CommandRejected>().Where(e => e.Player == 1).Select(e => e.Reason));
        }

        Assert.Null(Site(world));
        Assert.All([first, second], b => Assert.Equal(UnitOrder.Idle, b.Order));
        Assert.All([first, second], b => Assert.Null(b.PlannedBuild));
        Assert.Equal(1000, world.Player(1).Money);
        Assert.Single(rejected);
    }

    [Fact]
    public void A_builder_given_another_order_the_tick_the_place_is_refused_keeps_it()
    {
        // The first builder reaches the site and finds it taken some 25-35 ticks after the order; the second gets its Move a tick
        // earlier in each run, so one of them is applied in the very tick of the refusal (and the others before or after it).
        for (var before = 0; before < 60; before++)
        {
            var world = World();
            var first = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(15, 21), stats: Builder);
            var second = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 21), stats: Builder);
            world.Issue(new BuildCommand(1, [first.Id, second.Id], "DEPOT", 21, 21, 0));
            world.Step();
            world.SpawnUnit("TANK", 2, FixVec2.CellCenter(21, 21), stats: Tank);
            var rejected = 0;
            for (var i = 0; i < 100; i++)
            {
                if (i == before)
                    world.Issue(new MoveCommand(1, [second.Id], 5, 45));
                world.Step();
                rejected += world.Events.OfType<CommandRejected>().Count(e => e.Player == 1);
            }

            Assert.True(rejected == 1, $"Move after {before} ticks: {rejected} rejections");
            Assert.True(first.Order == UnitOrder.Idle, $"Move after {before} ticks: first {first.Order}");
            Assert.True(second.Order == UnitOrder.Move && second.IsMoving, $"Move after {before} ticks: second {second.Order}, path {second.CurrentPath.Count}");
            Assert.Null(second.PlannedBuild);
            Assert.Equal(1000, world.Player(1).Money);
        }
    }

    [Fact]
    public void A_builder_given_a_move_over_its_plan_is_captured_without_it_and_restores_the_same_hash()
    {
        // Covers a live plan (the other builder) and one cleared by a Move (a plan still stale at capture cannot be set up from outside).
        var a = World();
        var builder = a.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 5), stats: Builder);
        var other = a.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 8), stats: Builder);
        a.Issue(new BuildCommand(1, [builder.Id, other.Id], "DEPOT", 21, 21, 0));
        for (var i = 0; i < 10; i++)
            a.Step();
        a.Issue(new MoveCommand(1, [builder.Id], 40, 5));
        a.Step();
        Assert.Equal(UnitOrder.Move, builder.Order);

        var snapshot = a.CaptureSnapshot();
        Assert.Contains(snapshot.Entities, e => e.Id == builder.Id && e.Activity?.PlanType == null);
        Assert.Contains(snapshot.Entities, e => e.Id == other.Id && e.Activity?.PlanType == "DEPOT");
        var b = World();
        b.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(1, 1), stats: Builder);
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!); // non-null: a snapshot just written
        Assert.Equal(a.StateHash(), b.StateHash());
        for (var i = 0; i < 300; i++)
        {
            a.Step();
            b.Step();
            Assert.Equal(a.StateHash(), b.StateHash());
        }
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
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!); // non-null: json was just written from a snapshot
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

    [Theory]
    [InlineData("99999,99999")]
    [InlineData("5")]
    [InlineData("x,5")]
    [InlineData("21,")]
    [InlineData("9999999999,5")]
    [InlineData(null)]
    public void A_plan_without_a_place_on_the_map_is_dropped_on_restore(string? planCell)
    {
        var a = World();
        var builder = a.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 5), stats: Builder);
        a.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        for (var i = 0; i < 10; i++)
            a.Step();
        Assert.NotNull(builder.PlannedBuild);

        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(a.CaptureSnapshot()))!; // non-null: a snapshot just written
        var entity = snapshot.Entities.Single(e => e.Id == builder.Id);
        Assert.NotNull(entity.Activity);
        Assert.Equal("DEPOT", entity.Activity.PlanType);
        entity.Activity.PlanCell = planCell;

        var b = World();
        b.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(1, 1), stats: Builder);
        b.ApplySnapshot(snapshot);
        var copy = b.Units.Single(u => u.TypeId == "BUILDER");
        Assert.Null(copy.PlannedBuild);
        for (var i = 0; i < 40; i++)
            b.Step(); // the builder has a build order with no target: it goes idle, nothing is put up
        Assert.Equal(UnitOrder.Idle, copy.Order);
        Assert.Null(Site(b));
        Assert.Equal(1000, b.Player(1).Money);
    }

    [Fact]
    public void A_plan_naming_a_delivered_building_is_dropped_on_restore_not_put_up_around_the_delivery()
    {
        // A building of a delivered type (an LC building) goes to the delivery queue and never becomes a plan (PlaceBuilding): a
        // tampered save naming one must not get a builder that puts it up itself.
        var delivered = new UnitStats
        {
            MaxHp = 1000, Cost = 100, BuildTicks = 40, Speed = Fix.Zero,
            Structure = new StructureStats { Footprint = FootprintShape.Rect(3, 3, 1, 1), DeliveredBy = "TRANSPORT" },
        };
        var a = World();
        var builder = a.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 5), stats: Builder);
        a.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        for (var i = 0; i < 10; i++)
            a.Step();
        Assert.NotNull(builder.PlannedBuild);

        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(a.CaptureSnapshot()))!; // non-null: a snapshot just written
        var entity = snapshot.Entities.Single(e => e.Id == builder.Id);
        Assert.NotNull(entity.Activity);
        entity.Activity.PlanType = "LCDEPOT";

        var b = World();
        b.StatsResolver = blueprint => blueprint switch { "LCDEPOT" => delivered, "DEPOT" => Depot, _ => Builder };
        b.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(1, 1), stats: Builder);
        b.ApplySnapshot(snapshot);
        var copy = b.Units.Single(u => u.TypeId == "BUILDER");
        Assert.Null(copy.PlannedBuild);
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond; i++)
            b.Step();
        Assert.Equal(UnitOrder.Idle, copy.Order);
        Assert.DoesNotContain(b.Units, u => u.IsStructure);
        Assert.Equal(1000, b.Player(1).Money);
    }

    [Fact]
    public void An_underground_building_of_the_same_type_and_place_is_not_the_one_a_build_order_asks_for()
    {
        var world = World();
        world.SetUnderground(new NavGrid(48, 48));
        var order = new BuildCommand(1, [], "DEPOT", 21, 21, 0);
        world.SpawnStructure("DEPOT", 1, (21, 21), 0, Depot, [], SimWorld.UndergroundLayer);
        Assert.Null(world.BuildingFor(order)); // build orders are surface only
        var onSurface = world.SpawnStructure("DEPOT", 1, (21, 21), 0, Depot, []);
        Assert.Same(onSurface, world.BuildingFor(order));
    }

    [Fact]
    public void A_builder_that_was_attack_moving_starts_its_queued_move_after_the_site_is_finished()
    {
        var world = World();
        // On a cell beside the site's north side, where an attack-move to its own cell leaves it with no way to go.
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(21, 19), stats: Builder);
        world.Issue(new AttackMoveCommand(1, [builder.Id], 21, 19));
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        world.Issue(new MoveCommand(1, [builder.Id], 40, 5, Queue: OrderQueue.Append));
        world.Step();
        Assert.Single(builder.Behaviour.QueuedOrders);

        var site = RunUntilSite(world, 10 * SimWorld.TicksPerSecond);
        Assert.NotNull(site);
        Assert.False(builder.AttackMoving);
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond && site.UnderConstruction; i++)
            world.Step();
        Assert.False(site.UnderConstruction);
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond && builder.Behaviour.QueuedOrders.Count > 0; i++)
            world.Step();
        Assert.Empty(builder.Behaviour.QueuedOrders); // the move after the build has started
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond && builder.Position.Cell != (40, 5); i++)
            world.Step();
        Assert.Equal((40, 5), builder.Position.Cell);
    }

    [Fact]
    public void A_captured_builder_keeps_no_building_queued_by_its_old_owner()
    {
        var world = World();
        world.SetMoney(2, 1000);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 5), stats: Builder);
        world.Issue(new MoveCommand(1, [builder.Id], 40, 5));
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0, Queue: OrderQueue.Append));
        world.Step();
        Assert.Single(builder.Behaviour.QueuedOrders);

        world.Capture(builder, 2);
        Assert.Empty(builder.Behaviour.QueuedOrders);
        for (var i = 0; i < 20 * SimWorld.TicksPerSecond; i++)
            world.Step(); // the old owner's order must neither start nor put a site up in the middle of the tick

        Assert.Null(Site(world));
        Assert.Equal(1000, world.Player(1).Money);
        Assert.Equal(1000, world.Player(2).Money);
        Assert.Empty(builder.Behaviour.QueuedOrders);
    }

    [Fact]
    public void An_order_whose_builders_are_not_the_senders_is_refused_not_assembled_by_itself()
    {
        var world = World();
        var foreign = world.SpawnUnit("BUILDER", 2, FixVec2.CellCenter(5, 5), stats: Builder);
        world.Issue(new BuildCommand(1, [foreign.Id], "DEPOT", 21, 21, 0));
        world.Step();
        Assert.Contains(world.Events.OfType<CommandRejected>(), e => e is { Player: 1, Reason: "no builder" });
        Assert.Null(Site(world));
        Assert.Equal(1000, world.Player(1).Money);

        // Only an order that lists no builder assembles itself.
        world.Issue(new BuildCommand(1, [], "DEPOT", 21, 21, 0));
        world.Step();
        Assert.NotNull(Site(world));
        Assert.Equal(900, world.Player(1).Money);
    }

    [Fact]
    public void A_plan_whose_cells_are_on_the_map_but_whose_anchor_is_not_is_kept_on_restore()
    {
        // The building's one cell is east of its anchor: anchored at x = -1 its cell is (0, 20), on the map, so the order is taken.
        var a = World();
        var builder = a.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(8, 20), stats: Builder);
        a.Issue(new BuildCommand(1, [builder.Id], "EDGE", -1, 20, 0));
        a.Step();
        Assert.Empty(a.Events.OfType<CommandRejected>());
        Assert.NotNull(builder.PlannedBuild);
        Assert.Equal((0, 20), Assert.Single(builder.PlannedBuild.Footprint));
        for (var i = 0; i < 9; i++)
            a.Step();
        Assert.NotNull(builder.PlannedBuild);

        var b = World();
        b.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(1, 1), stats: Builder);
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(a.CaptureSnapshot()))!); // non-null: a snapshot just written
        var copy = b.Units.Single(u => u.TypeId == "BUILDER");
        Assert.NotNull(copy.PlannedBuild);
        Assert.Equal(builder.PlannedBuild.Footprint, copy.PlannedBuild.Footprint);
        Assert.Equal(a.StateHash(), b.StateHash());
        for (var i = 0; i < 10 * SimWorld.TicksPerSecond; i++)
        {
            a.Step();
            b.Step();
            Assert.Equal(a.StateHash(), b.StateHash());
        }

        Assert.Contains(b.Units, u => u.TypeId == "EDGE");
    }

    [Fact]
    public void A_queued_copy_of_an_order_whose_building_another_builder_has_finished_is_dropped()
    {
        var world = World();
        var first = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(17, 21), stats: Builder);
        var second = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 5), stats: Builder);
        world.Issue(new MoveCommand(1, [second.Id], 45, 5)); // a long way: the building is done before the second gets to its copy
        world.Issue(new BuildCommand(1, [first.Id, second.Id], "DEPOT", 21, 21, 0, Queue: OrderQueue.Append));
        world.Step();
        Assert.Equal(UnitOrder.Move, second.Order);
        Assert.Single(second.Behaviour.QueuedOrders);

        var rejected = 0;
        for (var i = 0; i < 60 * SimWorld.TicksPerSecond && Site(world) is not { UnderConstruction: false }; i++)
        {
            world.Step();
            rejected += world.Events.OfType<CommandRejected>().Count();
        }

        var depot = Site(world);
        Assert.NotNull(depot);
        Assert.False(depot.UnderConstruction);
        Assert.Single(second.Behaviour.QueuedOrders); // its copy still waits, the building it asks for stands finished
        Assert.Equal(UnitOrder.Move, second.Order);

        for (var i = 0; i < 40 * SimWorld.TicksPerSecond && (second.Order != UnitOrder.Idle || second.Behaviour.QueuedOrders.Count > 0); i++)
        {
            world.Step();
            rejected += world.Events.OfType<CommandRejected>().Count();
        }

        Assert.Empty(second.Behaviour.QueuedOrders);
        Assert.Equal(UnitOrder.Idle, second.Order);
        Assert.Null(second.PlannedBuild);
        Assert.Equal(0, rejected);
        Assert.Single(world.Units, u => u.TypeId == "DEPOT");
        Assert.Equal(900, world.Player(1).Money);
    }

    [Fact]
    public void A_negative_anchor_survives_a_snapshot_under_a_culture_with_another_minus_sign()
    {
        var a = World();
        var builder = a.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(8, 20), stats: Builder);
        a.Issue(new BuildCommand(1, [builder.Id], "EDGE", -1, 20, 0));
        for (var i = 0; i < 10; i++)
            a.Step();
        Assert.NotNull(builder.PlannedBuild);

        // The anchor is written with the invariant culture whatever the machine's culture formats a minus sign with.
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "−";
        var previous = CultureInfo.CurrentCulture;
        string json;
        try
        {
            CultureInfo.CurrentCulture = culture;
            json = JsonSerializer.Serialize(a.CaptureSnapshot());
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }

        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(json)!; // non-null: json was just written from a snapshot
        Assert.Equal("-1,20", snapshot.Entities.Single(e => e.Id == builder.Id).Activity?.PlanCell);
        var b = World();
        b.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(1, 1), stats: Builder);
        b.ApplySnapshot(snapshot);
        var copy = b.Units.Single(u => u.TypeId == "BUILDER");
        Assert.NotNull(copy.PlannedBuild);
        Assert.Equal((-1, 20), (copy.PlannedBuild.X, copy.PlannedBuild.Y));
        Assert.Equal(a.StateHash(), b.StateHash());
    }

    [Fact]
    public void A_huge_saved_repath_countdown_does_not_keep_a_builder_from_putting_the_site_up()
    {
        var a = World();
        var builder = a.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 5), stats: Builder);
        a.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        for (var i = 0; i < 10; i++)
            a.Step();
        Assert.NotNull(builder.PlannedBuild);

        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(a.CaptureSnapshot()))!; // non-null: a snapshot just written
        var entity = snapshot.Entities.Single(e => e.Id == builder.Id);
        Assert.NotNull(entity.Activity);
        entity.Activity.Repath = int.MaxValue;
        var b = World();
        b.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(1, 1), stats: Builder);
        b.ApplySnapshot(snapshot);

        var untampered = 0;
        while (Site(a) == null && untampered < 30 * SimWorld.TicksPerSecond)
        {
            a.Step();
            untampered++;
        }

        Assert.NotNull(Site(a));
        var tampered = 0;
        while (Site(b) == null && tampered < untampered + SimWorld.ScriptCycleTicks)
        {
            b.Step();
            tampered++;
        }

        Assert.NotNull(Site(b)); // at most one money-wait cycle later than the untampered world
    }

    [Fact]
    public void A_queued_order_for_the_same_building_with_another_heading_is_refused_not_dropped()
    {
        // The finished building has the order's type and anchor; a copy with the same heading is the building asked for (dropped
        // without a word), one with another heading is another order and meets the occupied site (refused at its start).
        int Rejections(int heading)
        {
            var world = World();
            world.SpawnStructure("DEPOT", 1, (21, 21), 0, Depot);
            var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 5), stats: Builder);
            world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, heading, Queue: OrderQueue.Append));
            var rejected = 0;
            for (var i = 0; i < 5; i++)
            {
                world.Step();
                rejected += world.Events.OfType<CommandRejected>().Count(e => e.Player == 1);
            }

            Assert.Empty(builder.Behaviour.QueuedOrders); // started (and dropped or refused) either way
            Assert.Equal(UnitOrder.Idle, builder.Order);
            Assert.Null(builder.PlannedBuild);
            Assert.Single(world.Units, u => u.TypeId == "DEPOT");
            Assert.Equal(1000, world.Player(1).Money);
            return rejected;
        }

        Assert.Equal(0, Rejections(0));
        Assert.Equal(0, Rejections(0x1000)); // the same quarter turn
        Assert.Equal(1, Rejections(0x4000));
    }

    [Fact]
    public void A_builder_underground_goes_up_the_lift_and_puts_the_site_up_itself()
    {
        var world = World();
        world.SetUnderground(new NavGrid(48, 48));
        var entrance = new UnitStats { MaxHp = 750, Structure = new StructureStats { Role = StructureRole.TunnelEntrance } };
        world.SpawnStructure("EDBEN1", 1, (6, 20), 0, entrance, []);
        world.SpawnStructure("EDBEN2", 1, (6, 20), 0, entrance, [], SimWorld.UndergroundLayer);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(12, 20), stats: Builder, layer: SimWorld.UndergroundLayer);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 10, 30, 0));
        world.Step();
        Assert.NotNull(builder.PlannedBuild);
        Assert.Equal(SimWorld.UndergroundLayer, builder.Layer);

        var site = RunUntilSite(world, 60 * SimWorld.TicksPerSecond);
        Assert.NotNull(site);
        Assert.Equal(SimWorld.SurfaceLayer, builder.Layer);
        Assert.Equal(site.Id, builder.BuildSiteId);
        Assert.Null(builder.PlannedBuild);
        Assert.Equal(900, world.Player(1).Money);
    }
}
