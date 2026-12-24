using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// LC buildings delivered by their building transporter (SimWorld.LcDelivery; docs/roadmap/simulation.md "LC building
/// delivery"): the queue paid on its scans, the limit of 6 transporters, cancelling, the site check at the start, the
/// descent and touchdown, losses on the way down, laser fences post by post, add-ons under their master and snapshots
/// mid-flight.
/// </summary>
public class LcDeliveryTests
{
    private static readonly UnitStats Carrier = new() { MaxHp = 600, Movement = MovementClass.Air, VehicleSpeed = 5, Speed = Fix.Zero };

    /// <summary>A laser fence post (LCLASERWALL).</summary>
    private static readonly UnitStats FencePost = new()
    {
        MaxHp = 600, Cost = 100, BuildTicks = 500, Speed = Fix.Zero, Works = WorksKind.LaserWall,
        Structure = new StructureStats { Footprint = FootprintShape.Single, DeliveredBy = "LCUBU" },
    };

    /// <summary>A solar power plant taking two solar cells (LCBPP takes 10 LCBSB).</summary>
    private static readonly UnitStats SolarPlant = new()
    {
        MaxHp = 3000, Cost = 700, BuildTicks = 500, Speed = Fix.Zero,
        Structure = new StructureStats
        {
            Role = StructureRole.PowerPlant, Footprint = FootprintShape.Rect(2, 2), AddOn = "LCCELL", MaxAddOns = 2, PowerRange = 500,
            ConnectRange = 500, DeliveredBy = "LCUBU",
        },
    };

    private static readonly UnitStats SolarCell = new()
    {
        MaxHp = 600, Cost = 100, BuildTicks = 500, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Single, PowerProduced = 100, IsAddOn = true, DeliveredBy = "LCUBU" },
    };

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

    /// <summary>A post 8 bands tall (512 in 8.8 units).</summary>
    private static readonly UnitStats TallPost = new()
    {
        MaxHp = 600, Cost = 100, BuildTicks = 500, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Single, DeliveredBy = "LCUBU", BodyHeight = 512 },
    };

    /// <summary>A helicopter (6 ticks a cell) and one that cannot move.</summary>
    private static readonly UnitStats Heli = new() { MaxHp = 100, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air, TurnRate = 65536 };
    private static readonly UnitStats StuckHeli = new() { MaxHp = 100, Speed = Fix.Zero, Movement = MovementClass.Air };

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
                "LCWALL" => FencePost,
                "LCBPP" => SolarPlant,
                "LCCELL" => SolarCell,
                "LCTALL" => TallPost,
                "HELI" => Heli,
                "STUCK" => StuckHeli,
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

    private static void Fence(SimWorld world, (int X, int Y) from, (int X, int Y) to) => world.Issue(new BuildWallCommand(1, [], from, to, "LCWALL"));

    private static IEnumerable<(int X, int Y)> Posts(SimWorld world, (int X, int Y) from, (int X, int Y) to) =>
        world.PlanWall(1, from, to, "LCWALL").Pieces.Select(p => (p.X, p.Y));

    private static Unit PostAt(SimWorld world, int x, int y) => world.Units.Single(u => u.IsAlive && u.TypeId == "LCWALL" && u.Position.Cell == (x, y));

    private static bool Linked(SimWorld world, Unit a, Unit b) =>
        world.LaserLinks.Any(l => (l.TowerA == a.Id && l.TowerB == b.Id) || (l.TowerA == b.Id && l.TowerB == a.Id));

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
    public void A_falling_building_hit_again_dies_in_the_air()
    {
        // 0x422480 turns only the hanging hull into a falling one: a second death is final, so its shooters get one kill
        // for each time it is destroyed, not one for every hit on the way down.
        var world = World();
        Order(world, "LCPOST", 10, 10);
        Run(world, 50);
        var flight = Assert.Single(world.DeliveryFlights);
        var post = world.Units.Single(u => u.TypeId == "LCPOST");
        world.ScriptKillUnit(post.Id);
        Run(world, 1);
        Assert.True(flight.Falling);
        Assert.True(post.IsAlive);

        world.ScriptKillUnit(post.Id);
        Run(world, 1);
        Assert.Contains(world.Events, e => e is UnitDestroyed d && d.UnitId == post.Id);
        Assert.False(flight.Falling);
        Assert.Equal(0, flight.BuildingId);
    }

    [Fact]
    public void A_snapshot_on_touchdown_keeps_the_building_in_delivery()
    {
        var live = World();
        Order(live, "LCPOST", 10, 10);
        var tick = 0;
        while (live.DeliveryFlights is not [{ Phase: DeliveryPhase.Touchdown }] && tick++ < 1000)
            live.Step();
        var post = live.Units.Single(u => u.TypeId == "LCPOST");
        Assert.True(post.InDelivery);

        var restored = World();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(live.CaptureSnapshot()))!);
        Assert.True(restored.Find(post.Id)!.InDelivery); // the hull is still on its way until it is finished
        live.Issue(new SellCommand(1, post.Id));
        restored.Issue(new SellCommand(1, post.Id));
        live.Step();
        restored.Step();
        Assert.Equal(live.StateHash(), restored.StateHash());
        Assert.Equal(live.Player(1).Money, restored.Player(1).Money);
        Assert.True(restored.Find(post.Id) is { IsAlive: true, InDelivery: false, UnderConstruction: false });
    }

    [Fact]
    public void A_building_or_transporter_given_away_goes_on_with_its_delivery()
    {
        var world = World();
        Order(world, "LCBHQ", 10, 10);
        Run(world, 100);
        var flight = Assert.Single(world.DeliveryFlights);
        var hull = world.ScriptTransferUnit(flight.BuildingId, 2)!;
        var leader = world.ScriptTransferUnit(flight.LeaderId, 3)!;
        Assert.True(hull.InDelivery);
        Assert.Equal(DeliveryRole.Leader, leader.DeliveryRole);
        Assert.Equal((hull.Id, leader.Id), (flight.BuildingId, flight.LeaderId));

        Run(world, DescentTicks);
        Assert.False(flight.Falling);
        Assert.True(world.Find(hull.Id) is { IsAlive: true, InDelivery: false, UnderConstruction: false, Owner: 2 });
        Run(world, 1000);
        Assert.Empty(world.DeliveryFlights);
        Assert.DoesNotContain(world.Units, u => u is { IsAlive: true, TypeId: "LCUBU" }); // no free transporter is left over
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

    // ---------------------------------------------------------------- laser fences

    [Fact]
    public void The_fence_line_and_its_posts_are_laid_out_as_in_the_original()
    {
        // Cells touch by a side: round each corner along y where the line is at least as steep as 45°, else along x.
        Assert.Equal([(10, 10), (10, 11), (11, 11), (11, 12), (12, 12), (12, 13), (13, 13), (13, 14), (14, 14), (14, 15), (15, 15), (15, 16), (16, 16)],
            SimWorld.FenceLine((10, 10), (16, 16)));
        Assert.Equal([(10, 10), (11, 10), (12, 10), (12, 11), (13, 11), (14, 11), (14, 12), (15, 12)], SimWorld.FenceLine((10, 10), (15, 12)));
        Assert.Equal([(5, 5)], SimWorld.FenceLine((5, 5), (5, 5)));

        // A post every 4 (the longer axis plus half the shorter), and one on the last cell however close.
        var world = World();
        Assert.Equal([(10, 10), (14, 10), (18, 10), (22, 10)], Posts(world, (10, 10), (22, 10)));
        Assert.Equal([(10, 10), (14, 10), (18, 10), (20, 10)], Posts(world, (10, 10), (20, 10)));
        Assert.Equal([(10, 10), (12, 13), (15, 15), (16, 16)], Posts(world, (10, 10), (16, 16)));
        Assert.Equal([(4, 1), (8, 1)], Posts(world, (1, 1), (8, 1))); // the original counts the first from cell (0, 0)
        Assert.Equal(400, world.PlanWall(1, (10, 10), (22, 10), "LCWALL").Cost);

        // A cell that can't take a post is passed over, not refused.
        world.SpawnUnit("TANK", 2, FixVec2.CellCenter(14, 10), stats: Tank);
        Run(world, 1);
        Assert.Equal([(10, 10), (15, 10), (19, 10), (22, 10)], Posts(world, (10, 10), (22, 10)));
    }

    [Fact]
    public void A_fence_comes_post_by_post_and_the_posts_link_up_on_touchdown()
    {
        var world = World();
        Fence(world, (10, 10), (22, 10));
        Run(world, 1);
        Assert.Equal(4, world.DeliveryFlights.Count); // a transporter for each post, all paid on the first scan
        Assert.Equal(4600, world.Player(1).Money);
        Assert.Empty(world.LaserLinks); // nothing links before the posts are down
        Assert.False(world.Nav.IsPassable(14, 10));

        Run(world, DescentTicks + 1);
        Assert.Equal(3, world.LaserLinks.Count);
        Assert.All(world.LaserLinks, l => Assert.True(l.Active));
        Assert.All(new[] { 11, 12, 13, 15, 16, 17, 19, 20, 21 }, x => Assert.False(world.Nav.IsPassable(x, 10)));
        Assert.True(world.Nav.IsPassable(16, 11));
    }

    /// <summary>A factory on four cells with its door two cells along and one across (an ED factory's shape).</summary>
    private static readonly UnitStats Factory = new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 20, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.FromNative([(0, 0), (1, 0), (0, 1), (1, 1)]), Exit = (2, 1) },
    };

    private const int South = 16384;

    /// <summary>A factory of player 2 facing south whose door is <paramref name="door"/>, its cells above that row.</summary>
    private static void FactoryWithDoorAt(SimWorld world, (int X, int Y) door)
    {
        var anchor = (door.X + 1, door.Y - 2);
        var footprint = SimWorld.FootprintOf(Factory, anchor, South);
        Span<ServiceCell> cells = stackalloc ServiceCell[SimWorld.MaxServiceCells];
        Assert.Equal(1, SimWorld.ServiceCells(Factory, anchor, South, footprint, cells));
        Assert.Equal(door, (cells[0].X, cells[0].Y));
        Assert.DoesNotContain(footprint, c => c.Y == door.Y);
        world.SpawnStructure("FACTORY", 2, anchor, South, Factory, footprint);
    }

    [Fact]
    public void No_post_stands_on_a_building_door_as_in_the_original()
    {
        // 0x43FC90 asks 0x42A240: the exit of a building nearby takes no post, which moves on to the next open cell.
        var world = World();
        FactoryWithDoorAt(world, (14, 10));
        Assert.Equal([(10, 10), (15, 10), (19, 10), (22, 10)], Posts(world, (10, 10), (22, 10)));
    }

    [Fact]
    public void A_post_links_up_with_a_neighbour_already_down_past_units_but_not_across_a_building_door()
    {
        var world = World();
        world.SetMoney(1, 100); // the first post now, the others later
        FactoryWithDoorAt(world, (16, 10)); // on the beam between 14 and 18
        Fence(world, (10, 10), (18, 10)); // posts 10, 14, 18
        Run(world, 1 + DescentTicks + 1);
        var first = PostAt(world, 10, 10);
        Assert.False(first.UnderConstruction);
        Assert.Empty(world.LaserLinks); // its neighbour is not there yet

        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(12, 10), stats: Tank); // on the beam between 10 and 14
        world.SetMoney(1, 200);
        Run(world, SimWorld.DeliveryScanTicks + 1 + DescentTicks + 2);
        var second = PostAt(world, 14, 10);
        var third = PostAt(world, 18, 10);
        Assert.False(third.UnderConstruction);
        // The later post links up with the earlier one; a unit on the beam's cells does not keep it off (0x42DAB0 asks
        // only 0x42A240), the beam pushes it aside.
        Assert.True(Linked(world, first, second));
        Assert.True(tank.IsAlive);
        Assert.NotEqual((12, 10), tank.Position.Cell);
        Assert.False(Linked(world, second, third)); // a building's door between: refused, and not tried again
        Assert.Single(world.LaserLinks);
    }

    [Fact]
    public void Posts_too_far_apart_stay_unlinked_and_a_blocked_post_is_refunded_at_the_start()
    {
        var world = World();
        for (var x = 12; x <= 16; x++)
            world.Nav.Occupy(x, 10, true); // something in the way
        Assert.Equal([(10, 10), (17, 10), (20, 10)], Posts(world, (10, 10), (20, 10)));
        Fence(world, (10, 10), (20, 10));
        Run(world, 1 + DescentTicks + 1);
        var link = Assert.Single(world.LaserLinks); // 7 cells is too far for a beam, 3 is not
        Assert.Equal((PostAt(world, 17, 10).Id, PostAt(world, 20, 10).Id), (link.TowerA, link.TowerB));

        var blocked = World();
        blocked.SetMoney(1, 0);
        Fence(blocked, (10, 10), (14, 10));
        Run(blocked, 1);
        blocked.SpawnUnit("TANK", 2, FixVec2.CellCenter(14, 10), stats: Tank);
        blocked.SetMoney(1, 200);
        var rejected = false;
        for (var i = 0; i < SimWorld.DeliveryScanTicks + 2; i++)
        {
            blocked.Step();
            rejected |= blocked.Events.Any(e => e is CommandRejected { Reason: "site blocked" });
        }

        Assert.True(rejected);
        Assert.Single(blocked.DeliveryFlights);
        Assert.Empty(blocked.Player(1).Deliveries);
        Assert.Equal(100, blocked.Player(1).Money);
    }

    // ---------------------------------------------------------------- aircraft

    [Fact]
    public void A_building_coming_down_sends_idle_aircraft_away_and_destroys_those_that_stay_in_its_bands()
    {
        var world = World();
        var heli = world.SpawnUnit("HELI", 2, FixVec2.CellCenter(10, 10), stats: Heli);
        var stuck = world.SpawnUnit("STUCK", 2, FixVec2.CellCenter(10, 10), stats: StuckHeli);
        Order(world, "LCTALL", 10, 10);
        Run(world, 2);
        Assert.NotEqual(0, world.AirBandsAt(10, 10) & SimWorld.DeliveryBandBit); // an LC building in the air over the cell
        Assert.NotEqual(heli.AirBand, stuck.AirBand);

        // Far up nothing happens; 16 bands (1024) above the ground the building starts sweeping.
        Run(world, 400);
        Assert.Equal(UnitOrder.Idle, heli.Order);
        var destroyed = new List<UnitDestroyed>();
        for (var i = 0; i < 300 && stuck.IsAlive; i++)
        {
            world.Step();
            destroyed.AddRange(world.Events.OfType<UnitDestroyed>());
        }

        // The idle helicopter was sent to the cell 5 east and got away; the one that could not move was destroyed.
        Assert.True(heli.IsAlive);
        Assert.Equal((15, 10), heli.Position.Cell);
        Assert.False(stuck.IsAlive);
        Assert.Equal(0, Assert.Single(destroyed, d => d.UnitId == stuck.Id).KillerId);

        Run(world, 300);
        Assert.Equal(0, world.AirBandsAt(10, 10) & SimWorld.DeliveryBandBit); // down
    }

    [Fact]
    public void A_building_coming_down_destroys_an_aircraft_that_sinks_on_the_spot_in_the_highest_band_it_still_holds()
    {
        // On its way from band 9 down to 2 it holds all bands between them until it is there (issue #103).
        var world = World();
        var heli = world.SpawnUnit("HELI", 2, FixVec2.CellCenter(10, 10), stats: Heli);
        Order(world, "LCTALL", 10, 10);
        Run(world, 2);
        var snapshot = world.CaptureSnapshot();
        var activity = snapshot.Entities.Single(e => e.Id == heli.Id).Activity!; // captured with the entity
        activity.Band = 2;
        activity.Step = "10,10,10,10,640000,640000,9,4,0,0";
        activity.Heights = "960,960,512";
        var copy = World();
        copy.ApplySnapshot(snapshot);
        var sinking = copy.Units.Single(u => u.Id == heli.Id);
        Assert.Equal((2, 9), sinking.AirBandsAbove((10, 10)));
        for (var i = 0; i < 700 && sinking.IsAlive; i++)
            copy.Step();
        Assert.False(sinking.IsAlive);
        Assert.Equal(9, copy.DeliveryFlights[0].BuildingHeight / 64);
    }

    [Fact]
    public void A_falling_building_destroys_the_aircraft_in_the_bands_it_falls_through()
    {
        var world = World();
        var stuck = world.SpawnUnit("STUCK", 2, FixVec2.CellCenter(10, 10), stats: StuckHeli);
        Order(world, "LCTALL", 10, 10);
        Run(world, 1);
        var flight = world.DeliveryFlights[0];
        Run(world, 520); // its base 11 bands up: the bands of its body (11 to 14) are swept, band 4 below is not
        Assert.True(stuck.IsAlive);
        world.ScriptKillUnit(flight.LeaderId);
        Run(world, 2);
        Assert.True(flight.Falling);
        Run(world, 60);
        Assert.False(stuck.IsAlive);
    }

    // ---------------------------------------------------------------- add-ons

    [Fact]
    public void An_add_on_comes_down_beside_its_master_and_takes_up_its_room_on_the_way()
    {
        var world = World();
        var plant = world.SpawnStructure("LCBPP", 1, (20, 20), 0, SolarPlant); // cells 20..21
        world.Issue(new AddOnCommand(1, plant.Id, 22, 20, 0));
        world.Issue(new AddOnCommand(1, plant.Id, 23, 20, 0)); // touches only the first, which is still on order
        world.Issue(new AddOnCommand(1, plant.Id, 20, 22, 0)); // the room is taken by the two on order
        Run(world, 1);
        Assert.Contains(world.Events, e => e is CommandRejected { Reason: "no room for add-ons" });
        Assert.Equal(2, world.DeliveryFlights.Count);
        Assert.Equal(4800, world.Player(1).Money);
        Assert.Equal(0, world.AddOnRoom(plant));
        Assert.Empty(world.AddOnsOf(plant)); // not attached on the way down
        Assert.Null(world.AddOnSiteProblem(plant, SolarCell, [(24, 20)], 0)); // next to one on its way counts as next to the plant

        Run(world, DescentTicks + 1);
        Assert.Equal(2, world.AddOnsOf(plant).Count());
        Assert.All(world.AddOnsOf(plant), cell => Assert.False(cell.UnderConstruction));
        Assert.Equal(0, world.AddOnRoom(plant));
    }

    [Fact]
    public void An_add_on_whose_master_is_gone_is_refunded_while_waiting_and_drops_on_the_way_down()
    {
        // Paid and waiting for transporters (two headquarters take all six): refunded on the next scan.
        var world = World();
        var plant = world.SpawnStructure("LCBPP", 1, (20, 20), 0, SolarPlant);
        Order(world, "LCBHQ", 10, 10);
        Order(world, "LCBHQ", 30, 30);
        world.Issue(new AddOnCommand(1, plant.Id, 22, 20, 0));
        Run(world, 1);
        Assert.Equal(5000 - 3000 - 100, world.Player(1).Money);
        Assert.True(Assert.Single(world.Player(1).Deliveries).Paid);
        world.ScriptKillUnit(plant.Id);
        Run(world, SimWorld.DeliveryScanTicks + 1);
        Assert.Empty(world.Player(1).Deliveries);
        Assert.Equal(5000 - 3000, world.Player(1).Money);

        // On its way down: the delivery breaks off, the cell falls and is destroyed, nothing comes back.
        var flying = World();
        var master = flying.SpawnStructure("LCBPP", 1, (20, 20), 0, SolarPlant);
        flying.Issue(new AddOnCommand(1, master.Id, 22, 20, 0));
        Run(flying, 10);
        var cell = flying.Units.Single(u => u.TypeId == "LCCELL");
        flying.ScriptKillUnit(master.Id);
        Run(flying, 2);
        Assert.True(flying.DeliveryFlights[0] is { Falling: true, Phase: DeliveryPhase.Ascent });
        Run(flying, 60);
        Assert.False(cell.IsAlive);
        Assert.Equal(4900, flying.Player(1).Money);
    }

    [Fact]
    public void A_snapshot_keeps_the_fence_neighbours_and_the_add_on_masters()
    {
        var live = World();
        var plant = live.SpawnStructure("LCBPP", 1, (20, 20), 0, SolarPlant);
        live.SetMoney(1, 200);
        live.Issue(new AddOnCommand(1, plant.Id, 22, 20, 0)); // on its way under its master
        Fence(live, (10, 10), (18, 10)); // the first post flies, the other two wait unpaid with their neighbours
        Run(live, 30);

        var json = JsonSerializer.Serialize(live.CaptureSnapshot());
        var restored = World();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(live.StateHash(), restored.StateHash());
        Assert.Equal(json, JsonSerializer.Serialize(restored.CaptureSnapshot()));
        live.SetMoney(1, 1000);
        restored.SetMoney(1, 1000);
        for (var i = 0; i < 1500; i++)
        {
            live.Step();
            restored.Step();
            Assert.True(live.StateHash() == restored.StateHash(), $"diverged at tick {live.Tick}");
        }

        Assert.Equal(2, restored.LaserLinks.Count);
        Assert.Single(restored.AddOnsOf(restored.Find(plant.Id)!));
    }
}
