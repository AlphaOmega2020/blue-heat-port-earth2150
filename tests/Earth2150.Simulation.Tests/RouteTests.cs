using System.Text.Json;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Routes set for transporters and harvesters (issue #6, stage 4, SimWorld.Routes; units\Carrier.eco and units\Harvester.eco,
/// Earth2150.exe 0x412F80).
/// </summary>
public class RouteTests
{
    private const int Size = 64;
    private const int Crane = 5, MineTicks = 40, SmeltTicks = 20, GrabDown = 6, GrabUp = 4;

    private static readonly UnitStats Carrier = new()
    {
        MaxHp = 100, Speed = Fix.FromInt(4), TurnRate = 0x40000,
        Harvest = new HarvestStats { Mode = HarvestMode.Carry, Capacity = 1, TicksPerContainer = GrabDown + GrabUp, GrabDownTicks = GrabDown, GrabUpTicks = GrabUp },
    };

    private static readonly UnitStats Digger = new()
    {
        MaxHp = 100, Speed = Fix.FromInt(4), TurnRate = 0x40000,
        Harvest = new HarvestStats { Mode = HarvestMode.Dig, Capacity = 2, TicksPerContainer = 10 },
    };

    private static UnitStats Building(StructureRole role) => new()
    {
        MaxHp = 1000, Speed = Fix.Zero,
        Structure = new StructureStats
        {
            Role = role, TicksPerContainer = role == StructureRole.Mine ? MineTicks : 0, SmeltTicks = SmeltTicks, CraneTicks = Crane,
            Loading1 = (3, -1), Loading1Heading = 0x4000, Loading2 = (3, 1), Loading2Heading = 0xC000,
        },
    };

    /// <summary>A world with ore patches of the given amount per cell around the given centres (5×5 each).</summary>
    private static SimWorld World(params ((int X, int Y) Centre, int Amount)[] patches)
    {
        var ore = new int[Size * Size];
        foreach (var ((cx, cy), amount) in patches)
        {
            for (var y = cy - 2; y <= cy + 2; y++)
            {
                for (var x = cx - 2; x <= cx + 2; x++)
                    ore[y * Size + x] = amount;
            }
        }

        return new SimWorld(new NavGrid(Size, Size), seed: 5, new ResourceField(Size, Size, ore))
        {
            StatsResolver = type => type switch
            {
                "MINE" => Building(StructureRole.Mine),
                "REFINERY" => Building(StructureRole.Refinery),
                "CARRIER" => Carrier,
                _ => Digger,
            },
        };
    }

    private static List<(int X, int Y)> Square(int x, int y) => [(x, y), (x + 1, y), (x, y + 1), (x + 1, y + 1)];

    private static Unit Spawn(SimWorld world, string type, (int X, int Y) at) =>
        type is "MINE" or "REFINERY"
            ? world.SpawnStructure(type, 1, at, 0, Building(type == "MINE" ? StructureRole.Mine : StructureRole.Refinery), Square(at.X, at.Y))
            : world.SpawnUnit(type, 1, FixVec2.CellCenter(at.X, at.Y), stats: type == "CARRIER" ? Carrier : Digger);

    private static void RunUntil(SimWorld world, Func<bool> done, int maxTicks = 6000)
    {
        for (var i = 0; i < maxTicks && !done(); i++)
            world.Step();
        Assert.True(done(), $"not done by tick {world.Tick}");
    }

    /// <summary>The cells a transporter stands on while its grabber loads, over <paramref name="ticks"/>.</summary>
    private static HashSet<(int X, int Y)> CellsLoadedAt(SimWorld world, Unit transporter, int ticks)
    {
        var cells = new HashSet<(int X, int Y)>();
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            if (transporter.Harvest == HarvestState.Loading && transporter.Grab != GrabPhase.None)
                cells.Add(transporter.Position.Cell);
        }

        return cells;
    }

    [Fact]
    public void A_transporter_given_a_mine_fetches_from_it_on_every_trip()
    {
        var world = World(((10, 10), 1000), ((40, 10), 1000));
        var near = Spawn(world, "MINE", (10, 10));
        var far = Spawn(world, "MINE", (40, 10));
        Spawn(world, "REFINERY", (20, 30));
        var carrier = Spawn(world, "CARRIER", (12, 20));
        world.Issue(new SetContainerSourceCommand(1, [carrier.Id], far.Id));
        var cells = CellsLoadedAt(world, carrier, 3000);
        Assert.NotEmpty(cells);
        Assert.All(cells, c => Assert.Equal(43, c.X)); // the far mine's loading points, (43, 9) and (43, 11)
        Assert.Equal(far.Id, carrier.RouteSource);
        Assert.True(carrier.RouteSet);
        Assert.NotEqual(near.Id, carrier.RouteSource);
    }

    [Fact]
    public void Once_a_route_is_given_the_nearest_refinery_found_is_kept()
    {
        var world = World(((10, 10), 1000));
        var mine = Spawn(world, "MINE", (10, 10));
        var first = Spawn(world, "REFINERY", (30, 10));
        var carrier = Spawn(world, "CARRIER", (14, 14));
        world.Issue(new SetContainerSourceCommand(1, [carrier.Id], mine.Id));
        RunUntil(world, () => carrier.RouteDestination != 0);
        Assert.Equal(first.Id, carrier.RouteDestination);
        var nearer = Spawn(world, "REFINERY", (18, 10)); // built later, nearer: the route keeps the first
        RunUntil(world, () => world.Events.OfType<CreditsEarned>().Any(e => e.StructureId == first.Id));
        Assert.Equal(first.Id, carrier.RouteDestination);
        Assert.Equal(0, nearer.Containers);
    }

    [Fact]
    public void A_transporter_refuses_an_allied_mine_or_refinery_as_its_route()
    {
        var world = World(((10, 10), 1000));
        world.Scripting.SetRelation(1, 2, Scripting.Relation.Ally);
        world.Scripting.SetRelation(2, 1, Scripting.Relation.Ally);
        var mine = world.SpawnStructure("MINE", 2, (10, 10), 0, Building(StructureRole.Mine), Square(10, 10));
        var refinery = world.SpawnStructure("REFINERY", 2, (30, 10), 0, Building(StructureRole.Refinery), Square(30, 10));
        var carrier = Spawn(world, "CARRIER", (14, 14));
        Assert.False(world.IsRouteSource(mine, carrier));
        Assert.False(world.IsRouteDestination(refinery, carrier));

        world.Issue(new SetContainerSourceCommand(1, [carrier.Id], mine.Id));
        world.Issue(new SetContainerDestinationCommand(1, [carrier.Id], refinery.Id));
        world.Step();
        Assert.Equal(0, carrier.RouteSource);
        Assert.Equal(0, carrier.RouteDestination);
        Assert.False(carrier.RouteSet);
    }

    [Fact]
    public void A_mined_out_mine_on_the_route_is_waited_at_for_good()
    {
        var world = World(((10, 10), 1), ((40, 10), 1000)); // the first mine yields one container (25 ore, under one container's 40)
        var poor = Spawn(world, "MINE", (10, 10));
        Spawn(world, "MINE", (40, 10));
        Spawn(world, "REFINERY", (20, 30));
        var routed = Spawn(world, "CARRIER", (12, 20));
        world.Issue(new SetContainerSourceCommand(1, [routed.Id], poor.Id));
        RunUntil(world, () => routed.Containers == 1);
        RunUntil(world, () => routed.Containers == 0 && routed.Harvest == HarvestState.Loading);
        for (var i = 0; i < 1500; i++)
            world.Step();
        Assert.Equal(poor.Id, routed.RouteSource);
        Assert.Equal(HarvestState.Loading, routed.Harvest); // waiting at the mined-out mine for good
        Assert.Equal(13, routed.Position.Cell.X); // at its loading point
    }

    [Fact]
    public void A_destroyed_refinery_is_dropped_and_the_nearest_taken_and_kept()
    {
        var world = World(((10, 10), 1000));
        var mine = Spawn(world, "MINE", (10, 10));
        var refinery = Spawn(world, "REFINERY", (30, 10));
        var spare = Spawn(world, "REFINERY", (10, 40));
        var carrier = Spawn(world, "CARRIER", (14, 14));
        world.Issue(new SetContainerDestinationCommand(1, [carrier.Id], refinery.Id));
        world.Step();
        world.ScriptKillUnit(refinery.Id);
        RunUntil(world, () => world.Events.OfType<CreditsEarned>().Any(e => e.StructureId == spare.Id));
        Assert.Equal(spare.Id, carrier.RouteDestination);
        Assert.Equal(mine.Id, carrier.RouteSource);
    }

    [Fact]
    public void A_harvester_digs_at_its_point_and_does_not_wander_off_beyond_its_reach()
    {
        var world = World(((8, 8), 30), ((50, 50), 1000));
        Spawn(world, "REFINERY", (54, 40));
        var harvester = Spawn(world, "HARVESTER", (10, 12));
        world.Issue(new SetHarvestPointCommand(1, [harvester.Id], 50, 50));
        RunUntil(world, () => harvester.Harvest == HarvestState.Loading);
        Assert.True(System.Math.Abs(harvester.Position.Cell.X - 50) <= 3 && System.Math.Abs(harvester.Position.Cell.Y - 50) <= 3,
            $"at {harvester.Position.Cell}"); // not the near patch

        // A point far from any ore: it stands instead of driving to the patch across the map.
        world.Issue(new SetHarvestPointCommand(1, [harvester.Id], 30, 10));
        for (var i = 0; i < 2000; i++)
            world.Step();
        Assert.False(harvester.AutoHarvest);
        Assert.Equal(UnitOrder.Idle, harvester.Order);
        Assert.True(harvester.Position.Cell.Y < 20, $"at {harvester.Position.Cell}");
    }

    [Fact]
    public void Without_a_route_transporters_keep_picking_anew()
    {
        var world = World(((10, 10), 1000));
        Spawn(world, "MINE", (10, 10));
        Spawn(world, "REFINERY", (30, 10));
        var carrier = Spawn(world, "CARRIER", (14, 14));
        var money = world.Player(1).Money;
        var loaded = CellsLoadedAt(world, carrier, 1500);
        Assert.NotEmpty(loaded); // it fetched on its own: a carrier that never moved would pass the checks below too
        Assert.True(world.Player(1).Money > money, $"money {world.Player(1).Money}"); // and delivered: the refinery paid out
        Assert.False(carrier.RouteSet);
        Assert.Equal(0, carrier.RouteSource);
        Assert.Equal(0, carrier.RouteDestination);
    }

    [Fact]
    public void Routes_survive_a_snapshot_tick_for_tick()
    {
        SimWorld Make()
        {
            var w = World(((10, 10), 1000), ((40, 40), 1000));
            Spawn(w, "MINE", (10, 10));
            Spawn(w, "REFINERY", (30, 10));
            Spawn(w, "CARRIER", (14, 14));
            Spawn(w, "HARVESTER", (36, 36));
            return w;
        }

        var a = Make();
        var mine = a.Units.Single(u => u.TypeId == "MINE");
        a.Issue(new SetContainerSourceCommand(1, [a.Units.Single(u => u.TypeId == "CARRIER").Id], mine.Id));
        a.Issue(new SetHarvestPointCommand(1, [a.Units.Single(u => u.TypeId == "HARVESTER").Id], 40, 40));
        for (var i = 0; i < 300; i++)
            a.Step();
        var json = JsonSerializer.Serialize(a.CaptureSnapshot());
        var b = Make();
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(a.StateHash(), b.StateHash());
        for (var i = 0; i < 600; i++)
        {
            a.Step();
            b.Step();
            Assert.Equal(a.StateHash(), b.StateHash());
        }
    }
}
