using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// LC buildings delivered by their building transporter (SimWorld.LcDelivery; docs/roadmap/simulation.md "LC building
/// delivery"): the queue paid on its scans, the limit of 6 transporters, cancelling, the site check at the start, the
/// descent and touchdown, losses on the way down and snapshots mid-flight.
/// </summary>
public class LcDeliveryTests
{
    private static readonly UnitStats Carrier = new() { MaxHp = 600, Movement = MovementClass.Air, VehicleSpeed = 5, Speed = Fix.Zero };

    private static readonly UnitStats Headquarters = new()
    {
        MaxHp = 3000, Cost = 1500, BuildTicks = 500, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Rect(2, 2), DeliveredBy = "LCUBU" },
    };

    private static readonly UnitStats Post = new()
    {
        MaxHp = 600, Cost = 100, BuildTicks = 500, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Single, DeliveredBy = "LCUBU" },
    };

    /// <summary>A building with a long build time: its order waits after it is paid.</summary>
    private static readonly UnitStats SlowPost = new()
    {
        MaxHp = 600, Cost = 100, BuildTicks = 2000, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Single, DeliveredBy = "LCUBU" },
    };

    private static readonly UnitStats Tank = new() { MaxHp = 200, Cost = 500, BuildTicks = 20 };

    /// <summary>Ticks from the start to touchdown on flat ground: 4096 down to 768 above the ground at 5 a tick.</summary>
    private const int DescentTicks = 666;

    private static SimWorld World()
    {
        var world = new SimWorld(new NavGrid(48, 48), seed: 5)
        {
            StatsResolver = blueprint => blueprint switch
            {
                "LCUBU" => Carrier,
                "LCBHQ" => Headquarters,
                "LCPOST" => Post,
                "LCSLOW" => SlowPost,
                _ => Tank,
            },
        };
        world.SetMoney(1, 5000);
        return world;
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    private static void Order(SimWorld world, string blueprint, int x, int y) => world.Issue(new BuildCommand(1, [], blueprint, x, y, 0));

    private static IEnumerable<Unit> Alive(SimWorld world, string type) => world.Units.Where(u => u.IsAlive && u.TypeId == type);

    [Fact]
    public void An_order_is_paid_on_a_scan_lowered_by_its_transporter_and_finished_on_touchdown()
    {
        var world = World();
        Order(world, "LCPOST", 10, 10);
        Run(world, 1);
        // The first scan pays it; its build time (500) is shorter than the descent (819), so it starts at once.
        Assert.Equal(4900, world.Player(1).Money);
        Assert.Empty(world.Player(1).Deliveries);
        var flight = Assert.Single(world.DeliveryFlights);
        var post = world.Units.Single(u => u.TypeId == "LCPOST");
        var carrier = Assert.Single(Alive(world, "LCUBU"));
        Assert.True(post is { UnderConstruction: true, InDelivery: true, IsAirborne: true, Hp: SimWorld.DeliveryHullHp });
        Assert.Equal(DeliveryRole.Leader, carrier.DeliveryRole);
        Assert.Equal(4096 - 5, flight.Height);
        Assert.False(world.Nav.IsPassable(10, 10)); // its cell is taken from the start

        Run(world, DescentTicks - 1);
        Assert.Equal(DeliveryPhase.Touchdown, flight.Phase);
        Assert.True(post.UnderConstruction);
        Run(world, 1);
        Assert.Contains(world.Events, e => e is ConstructionCompleted c && c.StructureId == post.Id);
        Assert.True(post is { UnderConstruction: false, InDelivery: false, IsAirborne: false });
        Assert.Equal(post.MaxHp, post.Hp);
        Assert.Equal(DeliveryPhase.Ascent, flight.Phase);

        // The transporter climbs 4096 at 10 a tick and vanishes without a wreck.
        var destroyed = 0;
        for (var i = 0; i < 420; i++)
        {
            world.Step();
            destroyed += world.Events.Count(e => e is UnitDestroyed d && d.UnitId == carrier.Id);
        }

        Assert.Empty(Alive(world, "LCUBU"));
        Assert.Empty(world.DeliveryFlights);
        Assert.Equal(0, destroyed);
        Assert.Equal(4900, world.Player(1).Money);
    }

    [Fact]
    public void An_unpaid_order_waits_for_the_next_scan_without_holding_up_cheaper_ones()
    {
        var world = World();
        world.SetMoney(1, 1000);
        Order(world, "LCBHQ", 10, 10);
        Order(world, "LCPOST", 20, 20);
        Run(world, 1);
        var waiting = Assert.Single(world.Player(1).Deliveries);
        Assert.Equal("LCBHQ", waiting.Blueprint);
        Assert.False(waiting.Paid);
        Assert.Equal(900, world.Player(1).Money);

        // The queue is looked through every 21st tick: money that comes in meanwhile waits for the next scan.
        world.SetMoney(1, 5000);
        Run(world, 20);
        Assert.Equal(5000, world.Player(1).Money);
        Run(world, 1);
        Assert.Equal(3500, world.Player(1).Money);
        Assert.Empty(world.Player(1).Deliveries);
        Assert.Equal(2, world.DeliveryFlights.Count);
        Assert.Equal(4, Alive(world, "LCUBU").Count()); // one over the post, three over the headquarters
    }

    [Fact]
    public void At_most_six_transporters_fly_and_cancelling_takes_back_the_newest_waiting_order()
    {
        var world = World();
        Order(world, "LCBHQ", 10, 10);
        Order(world, "LCBHQ", 20, 10);
        Order(world, "LCBHQ", 30, 10);
        Run(world, 1);
        Assert.Equal(2, world.DeliveryFlights.Count);
        Assert.Equal(6, Alive(world, "LCUBU").Count());
        var third = Assert.Single(world.Player(1).Deliveries);
        Assert.True(third.Paid);
        Assert.Equal(500, world.Player(1).Money);

        world.Issue(new CancelDeliveryCommand(1, "LCBHQ"));
        Run(world, 1);
        Assert.Empty(world.Player(1).Deliveries);
        Assert.Equal(2000, world.Player(1).Money); // paid, so refunded

        // Nothing is left to cancel: the two on their way cannot be.
        world.Issue(new CancelDeliveryCommand(1, "LCBHQ"));
        Run(world, 1);
        Assert.Equal(2000, world.Player(1).Money);
        Assert.Equal(2, world.DeliveryFlights.Count);
    }

    [Fact]
    public void Cancelling_matches_the_type_and_refunds_only_paid_orders()
    {
        var world = World();
        world.SetMoney(1, 100);
        Order(world, "LCSLOW", 10, 10);
        Order(world, "LCSLOW", 12, 10);
        Run(world, 1);
        // The first is paid and waits its time (2000 less the descent); the second waits for money.
        Assert.Collection(world.Player(1).Deliveries, o => Assert.True(o.Paid), o => Assert.False(o.Paid));
        Assert.Equal(0, world.Player(1).Money);

        world.Issue(new CancelDeliveryCommand(1, "LCSLOW # SOMEGUN")); // the type, whatever is mounted
        Run(world, 1);
        Assert.True(Assert.Single(world.Player(1).Deliveries).Paid);
        Assert.Equal(0, world.Player(1).Money); // the newest was not paid

        world.Issue(new CancelDeliveryCommand(1, "LCSLOW"));
        Run(world, 1);
        Assert.Empty(world.Player(1).Deliveries);
        Assert.Equal(100, world.Player(1).Money);
    }

    [Fact]
    public void A_blocked_site_is_found_at_the_start_and_the_order_refunded()
    {
        var world = World();
        world.SpawnUnit("TANK", 2, FixVec2.CellCenter(11, 11), 0, Tank);
        Order(world, "LCBHQ", 10, 10); // its 2×2 cells reach (11, 11)
        Run(world, 1);
        Assert.Contains(world.Events, e => e is CommandRejected { Player: 1, Reason: "site blocked" });
        Assert.Empty(world.DeliveryFlights);
        Assert.Empty(world.Player(1).Deliveries);
        Assert.Equal(5000, world.Player(1).Money);
        Assert.DoesNotContain(world.Units, u => u.TypeId == "LCBHQ");
    }

    [Fact]
    public void A_lost_transporter_drops_the_building_which_is_destroyed_on_the_ground()
    {
        var world = World();
        Order(world, "LCBHQ", 10, 10);
        Run(world, 100);
        var flight = Assert.Single(world.DeliveryFlights);
        var building = world.Units.Single(u => u.TypeId == "LCBHQ");
        world.ScriptKillUnit(flight.EscortA);
        Run(world, 1);
        Assert.True(flight.Falling);
        Assert.Equal(DeliveryPhase.Ascent, flight.Phase);
        Assert.Equal(2, Alive(world, "LCUBU").Count());

        var destroyed = false;
        for (var i = 0; i < 100 && !destroyed; i++)
        {
            world.Step();
            destroyed = world.Events.Any(e => e is UnitDestroyed d && d.UnitId == building.Id);
        }

        Assert.True(destroyed);
        Assert.True(world.Nav.IsPassable(10, 10)); // its cells are free again
        Assert.Equal(3500, world.Player(1).Money); // nothing comes back
    }

    [Fact]
    public void A_building_shot_down_high_up_falls_and_one_low_down_dies_on_the_spot()
    {
        var world = World();
        Order(world, "LCPOST", 10, 10);
        Run(world, 50);
        var flight = Assert.Single(world.DeliveryFlights);
        var post = world.Units.Single(u => u.TypeId == "LCPOST");
        world.ScriptKillUnit(post.Id);
        Run(world, 1);
        Assert.True(post.IsAlive); // falling, not removed
        Assert.True(flight.Falling);
        Assert.True(post.IsAirborne);
        Assert.DoesNotContain(world.Events, e => e is UnitDestroyed d && d.UnitId == post.Id);
        Run(world, 60);
        Assert.False(post.IsAlive);

        var low = World();
        Order(low, "LCPOST", 10, 10);
        Run(low, DescentTicks - 3); // the transporter 781 high, the building 13 above the ground
        var lowPost = low.Units.Single(u => u.TypeId == "LCPOST");
        low.ScriptKillUnit(lowPost.Id);
        Run(low, 1);
        Assert.Contains(low.Events, e => e is UnitDestroyed d && d.UnitId == lowPost.Id);
    }

    [Fact]
    public void A_hanging_building_cannot_be_sold_or_destroyed_by_its_owner_and_its_transporter_takes_no_orders()
    {
        var world = World();
        Order(world, "LCPOST", 10, 10);
        Run(world, 10);
        var post = world.Units.Single(u => u.TypeId == "LCPOST");
        var carrier = Alive(world, "LCUBU").Single();
        world.Issue(new SellCommand(1, post.Id));
        world.Issue(new SelfDestructCommand(1, post.Id, true));
        world.Issue(new MoveCommand(1, [carrier.Id], 30, 30));
        Run(world, 1);
        Assert.True(post.IsAlive);
        Assert.Equal(0, post.SelfDestructTicks);
        Assert.Equal(4900, world.Player(1).Money);
        Assert.Equal(FixVec2.CellCenter(10, 10), carrier.Position);
    }

    [Fact]
    public void A_snapshot_mid_flight_goes_on_exactly()
    {
        var live = World();
        Order(live, "LCBHQ", 10, 10);
        Order(live, "LCSLOW", 30, 30);
        Run(live, 200);
        live.ScriptKillUnit(live.DeliveryFlights[0].EscortB);
        Run(live, 3); // the building is falling

        var json = JsonSerializer.Serialize(live.CaptureSnapshot());
        Assert.Contains("Deliveries", json);
        var restored = World();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(live.StateHash(), restored.StateHash());
        Assert.Equal(json, JsonSerializer.Serialize(restored.CaptureSnapshot()));
        // The slow one waits its 1181 ticks, comes down in 667 and its transporter is gone 410 later.
        for (var i = 0; i < 2300; i++)
        {
            live.Step();
            restored.Step();
            Assert.True(live.StateHash() == restored.StateHash(), $"diverged at tick {live.Tick}");
        }

        Assert.Empty(live.DeliveryFlights);
        Assert.Empty(live.Player(1).Deliveries);
        Assert.Single(live.Units, u => u is { IsAlive: true, TypeId: "LCSLOW", UnderConstruction: false });
    }
}
