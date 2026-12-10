using System.Text.Json;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// ED's container cycle (SimWorld.Containers, issue #38): a mine holds one container, a transporter carries one, a building
/// serves one transporter at a time at two loading points, a refinery takes a container in and pays while it smelts.
/// </summary>
public class ContainerTests
{
    private const int Size = 48;
    private const int Crane = 5, MineTicks = 40, SmeltTicks = 20, GrabDown = 6, GrabUp = 4;

    // A 2×2 building at (10, 10) with its loading points three cells ahead of the anchor, one to each side.
    private static readonly (int X, int Y) Point1 = (13, 9), Point2 = (13, 11);

    private static SimWorld World()
    {
        var ore = new int[Size * Size];
        for (var y = 8; y <= 12; y++)
        {
            for (var x = 8; x <= 12; x++)
                ore[y * Size + x] = 100;
        }

        return new SimWorld(new NavGrid(Size, Size), seed: 3, new ResourceField(Size, Size, ore));
    }

    private static UnitStats Building(StructureRole role, bool sluice = false) => new()
    {
        MaxHp = 1000,
        Speed = Fix.Zero,
        Structure = new StructureStats
        {
            Role = role, TicksPerContainer = role == StructureRole.Mine ? MineTicks : 0, SmeltTicks = SmeltTicks, CraneTicks = Crane, Sluice = sluice,
            Loading1 = (3, -1), Loading1Heading = 0x4000, Loading2 = (3, 1), Loading2Heading = 0xC000,
        },
    };

    private static readonly UnitStats Carrier = new()
    {
        MaxHp = 100,
        Speed = Fix.FromInt(4),
        TurnRate = 0x40000, // four turns a second: a quarter turn takes two ticks
        Harvest = new HarvestStats { Mode = HarvestMode.Carry, Capacity = 1, TicksPerContainer = GrabDown + GrabUp, GrabDownTicks = GrabDown, GrabUpTicks = GrabUp },
    };

    private static List<(int X, int Y)> Square(int x, int y, int size = 2) =>
        Enumerable.Range(0, size * size).Select(i => (x + i % size, y + i / size)).ToList();

    private static Unit Mine(SimWorld world) => world.SpawnStructure("MINE", 1, (10, 10), 0, Building(StructureRole.Mine), Square(10, 10));

    private static Unit Refinery(SimWorld world, bool sluice = false) =>
        world.SpawnStructure("REFINERY", 1, (30, 10), 0, Building(StructureRole.Refinery, sluice), Square(30, 10));

    private static Unit Transporter(SimWorld world, (int X, int Y) at) => world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(at.X, at.Y), stats: Carrier);

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    /// <summary>Steps until the condition holds (fails after a long while) and returns the ticks it took.</summary>
    private static int Until(SimWorld world, Func<bool> condition)
    {
        for (var i = 0; i < 2000; i++)
        {
            if (condition())
                return i;
            world.Step();
        }

        Assert.Fail("the condition never came true");
        return 0;
    }

    [Fact]
    public void A_mine_holds_one_container_and_starts_the_next_when_that_one_is_taken()
    {
        var world = World();
        var mine = Mine(world);
        var before = world.Resources.Total;
        Run(world, MineTicks * 10);
        Assert.Equal(1, mine.Containers);
        Assert.Equal(before - world.OreTakenPerContainer, world.Resources.Total);
    }

    [Fact]
    public void The_crane_runs_a_container_out_before_a_transporter_can_take_it()
    {
        var world = World();
        var mine = Mine(world);
        Refinery(world);
        var transporter = Transporter(world, Point1);
        Until(world, () => mine.Containers == 1);
        Assert.Equal(Crane, mine.CraneTicks);
        Assert.Equal(GrabPhase.None, transporter.Grab);

        var ticks = Until(world, () => transporter.Grab != GrabPhase.None);
        Assert.InRange(ticks, Crane, Crane + 2);
    }

    [Fact]
    public void A_transporter_turns_its_back_to_the_container_before_it_grabs()
    {
        var world = World();
        var mine = Mine(world);
        Refinery(world);
        var transporter = Transporter(world, (13, 5));
        Until(world, () => transporter.Grab != GrabPhase.None);
        Assert.Equal(1, mine.Containers);
        Assert.Equal(Point1, transporter.Position.Cell);
        Assert.Equal(0x4000, transporter.Heading);
    }

    [Fact]
    public void A_transporter_turns_at_its_chassis_turn_rate()
    {
        // TurnRate is binary-angle units a second: half a turn a second takes ten ticks for the quarter turn at Point1.
        var world = World();
        Mine(world);
        Refinery(world);
        var stats = new UnitStats { MaxHp = 100, Speed = Fix.FromInt(4), TurnRate = 0x8000, Harvest = Carrier.Harvest };
        var transporter = world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(Point1.X, Point1.Y), stats: stats);
        Assert.Equal(0, transporter.Heading);
        var ticks = Until(world, () => transporter.Heading == 0x4000);
        Assert.InRange(ticks, 11, 15); // ten turning ticks and the eleventh's remainder, after setting out and arriving
    }

    [Fact]
    public void The_grabber_runs_down_takes_the_container_and_runs_up()
    {
        // As 0x45BFC0/0x45C030 and states 0x1B-0x1E of 0x459C50: the run starts on its first frame with the whole count, steps a
        // frame a tick to the last, reports itself done a tick later, and the container changes hands on the tick after that.
        var world = World();
        var mine = Mine(world);
        Refinery(world);
        var transporter = Transporter(world, Point1);
        Until(world, () => transporter.Grab == GrabPhase.ToHandOver);
        Assert.Equal(GrabDown, transporter.GrabTicks);

        var down = Until(world, () => transporter.Grab == GrabPhase.AtHandOver);
        Assert.Equal(GrabDown + 1, down);
        Assert.Equal(1, mine.Containers);

        Assert.Equal(1, Until(world, () => transporter.Containers == 1));
        Assert.Equal(0, mine.Containers);
        Assert.Equal(GrabPhase.FromHandOver, transporter.Grab);
        Assert.Equal(GrabUp, transporter.GrabTicks);

        var up = Until(world, () => transporter.Grab == GrabPhase.None);
        Assert.Equal(GrabUp + 1, up);
        Assert.Equal(1, transporter.Containers);
    }

    [Fact]
    public void The_mine_is_free_for_the_next_transporter_at_the_hand_over()
    {
        // State 0x1D frees the building as the container changes hands, before the grabber runs back. A grabber slower than the
        // mine shows it: the second transporter starts on the next container while the first is still on its way up.
        var slowUp = new UnitStats
        {
            MaxHp = 100, Speed = Fix.FromInt(4), TurnRate = 0x40000,
            Harvest = new HarvestStats { Mode = HarvestMode.Carry, Capacity = 1, TicksPerContainer = 300, GrabDownTicks = GrabDown, GrabUpTicks = 290 },
        };
        var world = World();
        Mine(world);
        Refinery(world);
        var first = world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(Point1.X, Point1.Y), stats: slowUp);
        var second = world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(Point2.X, Point2.Y), stats: slowUp);
        Until(world, () => first.Containers == 1 || second.Containers == 1);
        var (loaded, next) = first.Containers == 1 ? (first, second) : (second, first);
        Until(world, () => next.Grab == GrabPhase.ToHandOver);
        Assert.Equal(GrabPhase.FromHandOver, loaded.Grab);
    }

    [Fact]
    public void A_transporter_carries_one_container()
    {
        var world = World();
        var mine = Mine(world);
        Refinery(world);
        var transporter = Transporter(world, Point1);
        var most = 0;
        for (var i = 0; i < 90 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            most = System.Math.Max(most, transporter.Containers);
            Assert.InRange(mine.Containers, 0, 1);
        }

        Assert.Equal(1, most);
        Assert.True(world.Player(1).Money >= 3 * SimWorld.CreditsPerContainer, $"money {world.Player(1).Money}");
    }

    [Fact]
    public void Transporters_take_the_two_loading_points_in_turn()
    {
        var world = World();
        Mine(world);
        var first = Transporter(world, (16, 9));
        var second = Transporter(world, (16, 11));
        Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.Equal(new[] { Point1, Point2 }.ToHashSet(), new[] { first.Position.Cell, second.Position.Cell }.ToHashSet());
    }

    [Fact]
    public void A_blocked_loading_point_sends_transporters_to_the_other()
    {
        var world = World();
        world.Nav.SetTerrainCost(Point1.X, Point1.Y, NavGrid.Blocked);
        Mine(world);
        var first = Transporter(world, (16, 9));
        Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.Equal(Point2, first.Position.Cell);
    }

    [Fact]
    public void A_building_without_loading_points_is_served_from_any_side()
    {
        var world = World();
        var stats = new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.Mine, TicksPerContainer = MineTicks },
        };
        world.SpawnStructure("MINE", 1, (10, 10), 0, stats, Square(10, 10));
        world.SpawnStructure("REFINERY", 1, (30, 10), 0, new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.Refinery, SmeltTicks = SmeltTicks },
        }, Square(30, 10));
        Transporter(world, (16, 9));
        Run(world, 60 * SimWorld.TicksPerSecond);
        Assert.True(world.Player(1).Money >= SimWorld.CreditsPerContainer, $"money {world.Player(1).Money}");
    }

    [Fact]
    public void A_mine_serves_one_transporter_at_a_time()
    {
        var world = World();
        Mine(world);
        Refinery(world);
        var first = Transporter(world, Point1);
        var second = Transporter(world, Point2);
        var both = 0;
        var grabbed = 0;
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            if (first.Grab != GrabPhase.None && second.Grab != GrabPhase.None && first.Harvest == HarvestState.Loading && second.Harvest == HarvestState.Loading)
                both++;
            if (first.Harvest == HarvestState.Loading && first.Grab != GrabPhase.None)
                grabbed++;
        }

        Assert.Equal(0, both);
        Assert.True(grabbed > 0);
    }

    [Fact]
    public void An_order_frees_the_mine_for_the_next_transporter()
    {
        var world = World();
        var mine = Mine(world);
        Refinery(world);
        var first = Transporter(world, Point1);
        var second = Transporter(world, Point2);
        Until(world, () => first.Grab != GrabPhase.None || second.Grab != GrabPhase.None);
        var (grabbing, waiting) = first.Grab != GrabPhase.None ? (first, second) : (second, first);
        Assert.Equal(1, mine.Containers);

        world.Issue(new MoveCommand(1, [grabbing.Id], 20, 30));
        Until(world, () => waiting.Containers == 1);
        Assert.Equal(GrabPhase.None, grabbing.Grab);
        Assert.Equal(0, grabbing.Containers);
    }

    [Fact]
    public void A_transporter_lost_at_the_mine_frees_it_after_400_ticks()
    {
        var world = World();
        var mine = Mine(world);
        Refinery(world);
        var first = Transporter(world, Point1);
        var second = Transporter(world, Point2);
        Until(world, () => first.Grab != GrabPhase.None || second.Grab != GrabPhase.None);
        var (grabbing, waiting) = first.Grab != GrabPhase.None ? (first, second) : (second, first);

        world.ScriptKillUnit(grabbing.Id);
        var ticks = Until(world, () => waiting.Grab != GrabPhase.None);
        Assert.InRange(ticks, 395, 405);
        Assert.Equal(1, mine.Containers);
    }

    [Fact]
    public void A_refinery_takes_a_container_in_and_pays_while_it_smelts()
    {
        var world = World();
        var refinery = Refinery(world);
        var mine = Mine(world);
        var transporter = Transporter(world, Point1);
        Until(world, () => transporter.Containers == 1);
        world.ScriptKillUnit(mine.Id); // no second container to count
        Until(world, () => transporter.Containers == 0);
        Assert.Equal(Crane, refinery.CraneTicks);
        Assert.Equal(0, refinery.Containers);
        Assert.Equal(0, world.Player(1).Money);

        Until(world, () => refinery.Containers == 1);
        var seen = new HashSet<int>();
        var earned = world.Events.OfType<CreditsEarned>().Sum(e => e.Amount);
        var shown = world.Events.OfType<CreditsEarned>().Sum(e => e.Total);
        for (var i = 0; i <= SmeltTicks && refinery.Containers > 0; i++) // SmeltTicks shares, then the rest a tick later
        {
            seen.Add(world.Player(1).Money);
            world.Step();
            earned += world.Events.OfType<CreditsEarned>().Sum(e => e.Amount);
            shown += world.Events.OfType<CreditsEarned>().Sum(e => e.Total);
        }

        Assert.Equal(SimWorld.CreditsPerContainer, world.Player(1).Money);
        Assert.Equal(SimWorld.CreditsPerContainer, earned);
        Assert.Equal(SimWorld.CreditsPerContainer, shown); // the HUD shows the whole load once
        Assert.True(seen.Count > SmeltTicks / 2, "the credits came in at once");
        Assert.Equal(0, refinery.Containers);
    }

    [Fact]
    public void A_refinery_pays_equal_shares_and_the_rest_at_the_end()
    {
        // 0x426580: 500 / 30 = 16 credits on each of the 30 ticks, then the 20 left over on the 31st; the first share comes the
        // tick after the crane has taken the container in.
        var world = World();
        var stats = Building(StructureRole.Refinery);
        stats = new UnitStats { MaxHp = stats.MaxHp, Speed = stats.Speed, Structure = new StructureStats
        {
            Role = StructureRole.Refinery, SmeltTicks = 30, CraneTicks = Crane, Loading1 = (3, -1), Loading1Heading = 0x4000, Loading2 = (3, 1), Loading2Heading = 0xC000,
        } };
        var refinery = world.SpawnStructure("REFINERY", 1, (30, 10), 0, stats, Square(30, 10));
        var mine = Mine(world);
        var transporter = Transporter(world, Point1);
        Until(world, () => transporter.Containers == 1);
        world.ScriptKillUnit(mine.Id);
        Until(world, () => refinery.Containers == 1);
        Assert.Equal(0, world.Player(1).Money);

        var amounts = new List<int>();
        for (var i = 0; i < 40 && refinery.Containers > 0; i++)
        {
            world.Step();
            amounts.AddRange(world.Events.OfType<CreditsEarned>().Select(e => e.Amount));
        }

        Assert.Equal(31, amounts.Count);
        Assert.All(amounts.Take(30), a => Assert.Equal(16, a));
        Assert.Equal(20, amounts[30]);
        Assert.Equal(SimWorld.CreditsPerContainer, world.Player(1).Money);
    }

    [Fact]
    public void A_refinery_lost_while_it_smelts_has_reported_what_it_paid()
    {
        var world = World();
        var refinery = Refinery(world);
        var mine = Mine(world);
        var transporter = Transporter(world, Point1);
        Until(world, () => transporter.Containers == 1);
        world.ScriptKillUnit(mine.Id);
        var earned = 0;
        for (var i = 0; i < 2000 && !(refinery.Containers == 1 && world.Player(1).Money > 0); i++)
        {
            world.Step();
            earned += world.Events.OfType<CreditsEarned>().Sum(e => e.Amount);
        }

        Assert.InRange(world.Player(1).Money, 1, SimWorld.CreditsPerContainer - 1);
        world.ScriptKillUnit(refinery.Id);
        Run(world, 10);
        Assert.Equal(world.Player(1).Money, earned);
    }

    [Theory]
    [InlineData(0, 13, 9, 0x4000)]
    [InlineData(0x4000, 11, 13, 0x8000)]
    [InlineData(0x8000, 7, 11, 0xC000)]
    [InlineData(0xC000, 9, 7, 0)]
    public void Loading_points_turn_with_the_building(int heading, int x, int y, int facing)
    {
        var world = World();
        world.SpawnStructure("MINE", 1, (10, 10), heading, Building(StructureRole.Mine), [(10, 10)]);
        var transporter = Transporter(world, (10, 20));
        Until(world, () => transporter.Grab != GrabPhase.None);
        Assert.Equal((x, y), transporter.Position.Cell);
        Assert.Equal(facing, transporter.Heading);
    }

    [Fact]
    public void Aircraft_load_at_their_own_point()
    {
        var world = World();
        var stats = Building(StructureRole.Mine);
        var mine = world.SpawnStructure("MINE", 1, (10, 10), 0, new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero,
            Structure = new StructureStats
            {
                Role = StructureRole.Mine, TicksPerContainer = MineTicks, CraneTicks = Crane, Loading1 = stats.Structure!.Loading1, Loading2 = stats.Structure.Loading2,
                LoadingAir = (3, 0), LoadingAirHeading = 0x8000,
            },
        }, Square(10, 10));
        var aircraft = world.SpawnUnit("THOR", 1, FixVec2.CellCenter(20, 20), stats: new UnitStats
        {
            MaxHp = 100, Speed = Fix.FromInt(4), TurnRate = 4096, Movement = MovementClass.Air, Harvest = Carrier.Harvest,
        });
        Until(world, () => aircraft.Grab != GrabPhase.None);
        Assert.Equal((13, 10), aircraft.Position.Cell);
        Assert.Equal(0x8000, aircraft.Heading);
        Assert.Equal(1, mine.Containers);
        // It went down over TR3 before its grabber ran (states 0x19 and 0x21 of 0x459C50), without a ground cell (issue #6).
        Assert.Equal(AirPhase.OnPad, aircraft.AirPhase);
        Assert.True(aircraft.AirBand < SimWorld.CruiseBand, $"band {aircraft.AirBand}");
        Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, 13, 10));
    }

    [Fact]
    public void An_aircraft_stopped_over_tr3_flies_on_and_settles_at_its_cruising_band()
    {
        // Nothing plans a path after a Stop: the pad phase belongs to the harvest order and ends with it (issue #6).
        var world = World();
        var stats = Building(StructureRole.Mine);
        world.SpawnStructure("MINE", 1, (10, 10), 0, new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero,
            Structure = new StructureStats
            {
                Role = StructureRole.Mine, TicksPerContainer = MineTicks, CraneTicks = Crane, Loading1 = stats.Structure!.Loading1, Loading2 = stats.Structure.Loading2,
                LoadingAir = (3, 0), LoadingAirHeading = 0x8000,
            },
        }, Square(10, 10));
        var aircraft = world.SpawnUnit("THOR", 1, FixVec2.CellCenter(20, 20), stats: new UnitStats
        {
            MaxHp = 100, Speed = Fix.FromInt(4), TurnRate = 4096, Movement = MovementClass.Air, Harvest = Carrier.Harvest,
        });
        Until(world, () => aircraft.AirPhase == AirPhase.OnPad);
        world.Issue(new StopCommand(1, [aircraft.Id]));
        Run(world, 10 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Idle, aircraft.Order);
        Assert.Equal(AirPhase.Flying, aircraft.AirPhase);
        Assert.Equal(SimWorld.CruiseBand, aircraft.AirBand);
    }

    [Fact]
    public void An_aircraft_goes_down_over_tr3_at_the_refinery_too_and_lifts_off_for_its_next_trip()
    {
        var world = World();
        var tr3 = new StructureStats
        {
            Role = StructureRole.Mine, TicksPerContainer = MineTicks, CraneTicks = Crane, LoadingAir = (3, 0), LoadingAirHeading = 0x8000,
        };
        world.SpawnStructure("MINE", 1, (10, 10), 0, new UnitStats { MaxHp = 1000, Speed = Fix.Zero, Structure = tr3 }, Square(10, 10));
        world.SpawnStructure("REFINERY", 1, (30, 10), 0, new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero,
            Structure = new StructureStats { Role = StructureRole.Refinery, CraneTicks = Crane, LoadingAir = (3, 0), LoadingAirHeading = 0x8000 },
        }, Square(30, 10));
        var aircraft = world.SpawnUnit("THOR", 1, FixVec2.CellCenter(20, 20), stats: new UnitStats
        {
            MaxHp = 100, Speed = Fix.FromInt(4), TurnRate = 4096, Movement = MovementClass.Air, Harvest = Carrier.Harvest,
        });
        Until(world, () => aircraft.Containers > 0);
        Until(world, () => aircraft.Harvest == HarvestState.ToRefinery && aircraft.AirPhase == AirPhase.Flying);
        Assert.Equal(AirPhase.Flying, aircraft.AirPhase); // the next trip lifted it off
        Until(world, () => aircraft.Harvest == HarvestState.Unloading && aircraft.Grab != GrabPhase.None);
        Assert.Equal((33, 10), aircraft.Position.Cell);
        Assert.Equal(AirPhase.OnPad, aircraft.AirPhase);
        Assert.True(aircraft.AirBand < SimWorld.CruiseBand, $"band {aircraft.AirBand}");
    }

    [Fact]
    public void Both_loading_points_blocked_the_transporter_takes_another_mine()
    {
        var ore = new int[Size * Size];
        foreach (var x in new[] { 10, 24 })
            ore[10 * Size + x] = 100;
        var world = new SimWorld(new NavGrid(Size, Size), seed: 3, new ResourceField(Size, Size, ore));
        world.Nav.SetTerrainCost(Point1.X, Point1.Y, NavGrid.Blocked);
        world.Nav.SetTerrainCost(Point2.X, Point2.Y, NavGrid.Blocked);
        Mine(world);
        world.SpawnStructure("MINE", 1, (24, 10), 0, Building(StructureRole.Mine), Square(24, 10));
        var transporter = Transporter(world, (16, 12)); // the first mine is the nearer one
        Until(world, () => transporter.Grab != GrabPhase.None);
        Assert.Contains(transporter.Position.Cell, new[] { (27, 9), (27, 11) });
    }

    [Fact]
    public void With_every_loading_point_blocked_nobody_loads_from_another_side()
    {
        var world = World();
        world.Nav.SetTerrainCost(Point1.X, Point1.Y, NavGrid.Blocked);
        world.Nav.SetTerrainCost(Point2.X, Point2.Y, NavGrid.Blocked);
        var mine = Mine(world);
        var transporter = Transporter(world, (16, 12));
        Run(world, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(0, transporter.Containers);
        Assert.Equal(1, mine.Containers);
        Assert.Equal(GrabPhase.None, transporter.Grab);
    }

    [Fact]
    public void Loading_cells_are_those_transporters_would_use()
    {
        var cells = new (int X, int Y)[SimWorld.MaxLoadingCells];
        Assert.Equal(2, SimWorld.LoadingCells(Building(StructureRole.Mine), (10, 10), 0, cells));
        Assert.Equal(new[] { Point1, Point2 }, cells);
        Assert.Equal(2, SimWorld.LoadingCells(Building(StructureRole.Refinery), (10, 10), 0x8000, cells));
        Assert.Equal(new[] { (7, 11), (7, 9) }, cells); // turned round, on the other side

        // No transporter works at a refinery with a sluice, at any other building, or at a building without points.
        Assert.Equal(0, SimWorld.LoadingCells(Building(StructureRole.Refinery, sluice: true), (10, 10), 0, cells));
        Assert.Equal(0, SimWorld.LoadingCells(Building(StructureRole.Factory), (10, 10), 0, cells));
        Assert.Equal(0, SimWorld.LoadingCells(new UnitStats { MaxHp = 100, Structure = new StructureStats { Role = StructureRole.Mine } }, (10, 10), 0, cells));
    }

    [Theory]
    [InlineData(1599, 1, false)] // 800 ore per mine at the default 40 ore a container
    [InlineData(1600, 1, true)]
    [InlineData(2399, 2, false)]
    [InlineData(2400, 2, true)]
    public void A_field_takes_another_mine_while_it_holds_enough_for_all(int ore, int mines, bool room) =>
        Assert.Equal(room, MinePlanning.FieldHoldsAnotherMine(ore, mines, 40));

    [Fact]
    public void A_field_holds_fewer_mines_when_a_container_takes_more_ore() =>
        Assert.False(MinePlanning.FieldHoldsAnotherMine(1600, 1, 80));

    [Fact]
    public void Only_the_mines_that_reach_a_field_count_as_on_it()
    {
        IReadOnlyList<(int X, int Y)> field = [(50, 50), (51, 50), (60, 50)];
        Assert.Equal(1, MinePlanning.MinesOn(field, [(47, 50)])); // three cells: in reach
        Assert.Equal(0, MinePlanning.MinesOn(field, [(46, 50)])); // four cells: not, however near the field's centre
        Assert.Equal(1, MinePlanning.MinesOn(field, [(63, 53)])); // far from the centre, in reach of the field's far end
        Assert.Equal(2, MinePlanning.MinesOn(field, [(47, 50), (40, 40), (63, 53)])); // a mine of another field does not count
    }

    [Theory]
    [InlineData(8, 2, 50, 218, 3, 2)]  // 160 + 100 = 260 ticks: a second transporter pays
    [InlineData(4, 2, 50, 218, 3, 1)]  // 80 + 100 = 180: one is back in time
    [InlineData(18, 2, 50, 218, 3, 3)] // 360 + 100 = 460
    [InlineData(40, 2, 50, 218, 3, 3)] // never more than the profile's limit
    [InlineData(40, 2, 50, 218, 1, 1)]
    [InlineData(61, 4, 0, 610, 3, 1)]  // a trip of exactly one container's time: one will do
    public void Transporters_follow_the_round_trip(int haul, int speed, int load, int containerTicks, int most, int expected) =>
        Assert.Equal(expected, MinePlanning.Transporters(haul, Fix.FromInt(speed), load, containerTicks, most));

    [Fact]
    public void The_round_trip_keeps_a_speed_between_whole_cells()
    {
        // 20/7 cells a second are 7 ticks a cell: 8 cells there and back 112 ticks + 100 = 212, one transporter. Rounded down to
        // 2 cells a second it would be 260 ticks and two.
        Assert.Equal(1, MinePlanning.Transporters(8, Fix.FromInt(20) / 7, 50, 218, 3));
    }

    [Fact]
    public void A_mine_without_speed_or_pace_data_keeps_the_limit() =>
        Assert.Equal(3, MinePlanning.Transporters(8, Fix.Zero, 50, 218, 3));

    [Fact]
    public void A_transporter_in_a_tunnel_does_not_load_through_the_ceiling()
    {
        var world = World();
        world.SetUnderground(new NavGrid(Size, Size));
        var mine = Mine(world);
        var transporter = world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(Point1.X, Point1.Y), stats: Carrier, layer: SimWorld.UndergroundLayer);
        Run(world, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(0, transporter.Containers);
        Assert.Equal(1, mine.Containers);
    }

    [Fact]
    public void A_mine_taken_over_is_left_alone_by_the_old_owner()
    {
        // The transporter waits at the mine for its first container while an ion gun disables the mine and a repair unit takes it.
        var world = World();
        var stats = Building(StructureRole.Mine).Structure!;
        var mine = world.SpawnStructure("MINE", 1, (10, 10), 0, new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero, DisableResist = 200,
            Structure = new StructureStats
            {
                Role = StructureRole.Mine, TicksPerContainer = 400, CraneTicks = Crane, Loading1 = stats.Loading1, Loading1Heading = stats.Loading1Heading,
                Loading2 = stats.Loading2, Loading2Heading = stats.Loading2Heading,
            },
        }, Square(10, 10));
        var transporter = Transporter(world, Point1);
        var ion = new WeaponStats { Id = "ION", Range = Fix.FromInt(6), Damage = 100, ShootDelay = 5, Energy = true, Effect = WeaponEffect.Disable };
        var gun = world.SpawnUnit("IONGUN", 2, FixVec2.CellCenter(7, 8), stats: new UnitStats { MaxHp = 100000, Weapons = [ion] });
        world.Issue(new AttackCommand(2, [gun.Id], mine.Id));
        Until(world, () => mine.IsDisabled);
        world.ScriptKillUnit(gun.Id);
        var repairer = world.SpawnUnit("REPAIRER", 2, FixVec2.CellCenter(9, 8), stats: new UnitStats
        {
            MaxHp = 600, Speed = Fix.FromInt(2), SightRadius = 10, Repair = new RepairStats { Id = "REPAIR", CapturesBuildings = true, CaptureTicks = 25 },
        });
        world.Issue(new CaptureCommand(2, [repairer.Id], mine.Id));
        Until(world, () => mine.Owner == 2);

        Run(world, 600);
        Assert.Equal(1, mine.Containers); // the new owner's, and no transporter of the old one took it
        Assert.Equal(0, transporter.Containers);
    }

    [Fact]
    public void A_container_on_the_crane_stays_when_a_script_hands_the_refinery_over()
    {
        var world = World();
        var refinery = Refinery(world);
        var mine = Mine(world);
        var transporter = Transporter(world, Point1);
        Until(world, () => transporter.Containers == 1);
        world.ScriptKillUnit(mine.Id);
        Until(world, () => refinery.CraneTicks > 0);

        var moved = world.ScriptTransferUnit(refinery.Id, 2);
        Assert.NotNull(moved);
        Assert.True(moved.CraneTicks > 0);
        Run(world, Crane + SmeltTicks + 5);
        Assert.Equal(SimWorld.CreditsPerContainer, world.Player(2).Money);
    }

    [Fact]
    public void A_transport_bases_store_goes_with_it_when_a_script_hands_it_over()
    {
        // The credits collected for the next resource transporter belong to the building, which the original hands over itself.
        var world = World();
        world.ShipsResources = true;
        Mine(world);
        var station = world.SpawnStructure("TRANSPORTBASE", 1, (30, 10), 0, new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero,
            Structure = new StructureStats
            {
                Role = StructureRole.Refinery, SmeltTicks = SmeltTicks, CraneTicks = Crane, ShipsResources = true, ShipmentSize = 2000,
                Loading1 = (3, -1), Loading1Heading = 0x4000, Loading2 = (3, 1), Loading2Heading = 0xC000,
            },
        }, Square(30, 10));
        Transporter(world, Point1);
        Until(world, () => world.ShipStore(station.Id) > 0);
        var held = world.ShipStore(station.Id);
        Assert.InRange(held, 1, 1999);

        var moved = world.ScriptTransferUnit(station.Id, 2);
        Assert.NotNull(moved);
        Assert.Equal(held, world.ShipStore(moved.Id));
        Assert.Equal(0, world.ShipStore(station.Id));
    }

    [Fact]
    public void Without_power_cranes_stand_still()
    {
        var world = World();
        var plant = world.SpawnStructure("PLANT", 1, (40, 40), 0, new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero,
            Structure = new StructureStats { Role = StructureRole.PowerPlant, PowerProduced = 500, PowerRange = 500, ConnectRange = 500 },
        }, Square(40, 40));
        var needs = Building(StructureRole.Mine).Structure!;
        var mine = world.SpawnStructure("MINE", 1, (10, 10), 0, new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero,
            Structure = new StructureStats { Role = StructureRole.Mine, TicksPerContainer = MineTicks, CraneTicks = Crane, PowerNeeded = 100, Loading1 = needs.Loading1, Loading2 = needs.Loading2 },
        }, Square(10, 10));
        Until(world, () => mine.CraneTicks == Crane - 1);
        world.ScriptKillUnit(plant.Id);
        Run(world, 40);
        Assert.False(mine.HasPower);
        Assert.InRange(mine.CraneTicks, 1, Crane - 1);
        var stopped = mine.CraneTicks;
        Run(world, 40);
        Assert.Equal(stopped, mine.CraneTicks);
    }

    [Fact]
    public void A_claim_that_ran_out_stays_with_the_transporter_that_has_it_now()
    {
        // A mod's grabber slower than the 400-tick claim: the second transporter takes over, and the first, when it is done, must
        // not free the mine under it.
        var slow = new UnitStats
        {
            MaxHp = 100, Speed = Fix.FromInt(4), TurnRate = 4096,
            Harvest = new HarvestStats { Mode = HarvestMode.Carry, Capacity = 1, TicksPerContainer = 1000, GrabDownTicks = 500, GrabUpTicks = 500 },
        };
        var world = World();
        var mine = Mine(world);
        var first = world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(Point1.X, Point1.Y), stats: slow);
        var second = world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(Point2.X, Point2.Y), stats: slow);
        var third = world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(Point1.X, Point1.Y - 1), stats: slow);
        Until(world, () => first.Grab != GrabPhase.None || second.Grab != GrabPhase.None);
        for (var i = 0; i < 1500; i++)
        {
            world.Step();
            Assert.InRange(mine.Containers, 0, 1);
            Assert.InRange(new[] { first, second, third }.Count(u => u.Grab == GrabPhase.ToHandOver), 0, 2);
        }
    }

    [Fact]
    public void An_old_snapshot_pays_the_whole_container_in_hand()
    {
        // Until version 4 a refinery paid when it was done, so a container half smelted has paid nothing yet.
        SimWorld Make()
        {
            var world = World();
            world.StatsResolver = type => type switch
            {
                "MINE" => Building(StructureRole.Mine),
                "REFINERY" => Building(StructureRole.Refinery),
                _ => Carrier,
            };
            return world;
        }

        var a = Make();
        var refinery = Refinery(a);
        var mine = Mine(a);
        var transporter = Transporter(a, Point1);
        Until(a, () => transporter.Containers == 1);
        a.ScriptKillUnit(mine.Id);
        Until(a, () => refinery.Containers == 1 && a.Player(1).Money > 0);
        var snapshot = a.CaptureSnapshot();
        var money = a.Player(1).Money;
        snapshot.Version = 4;

        var b = Make();
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!);
        Run(b, SmeltTicks + 5);
        Assert.Equal(money + SimWorld.CreditsPerContainer, b.Player(1).Money);
    }

    [Fact]
    public void The_state_hash_sees_a_transporter_s_heading_at_the_loading_point()
    {
        // Two worlds alike but for the heading the transporter will take when it arrives: they must not hash alike on the way.
        static ulong HashWith(int heading)
        {
            var world = World();
            world.SpawnStructure("MINE", 1, (10, 10), 0, new UnitStats
            {
                MaxHp = 1000, Speed = Fix.Zero,
                Structure = new StructureStats { Role = StructureRole.Mine, TicksPerContainer = 1_000_000, Loading1 = (3, -1), Loading1Heading = heading, Loading2 = (3, 1), Loading2Heading = heading },
            }, Square(10, 10));
            Transporter(world, (30, 30));
            Run(world, 5);
            return world.StateHash();
        }

        Assert.NotEqual(HashWith(0x4000), HashWith(0x8000));
    }

    [Fact]
    public void No_transporter_unloads_at_a_sluice()
    {
        var world = World();
        var mine = Mine(world);
        var refinery = Refinery(world, sluice: true);
        var transporter = Transporter(world, Point1);
        Until(world, () => transporter.Containers == 1);
        world.ScriptKillUnit(mine.Id);
        Run(world, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(1, transporter.Containers);
        Assert.Equal(0, refinery.Containers);
        Assert.Equal(0, world.Player(1).Money);
    }

    [Fact]
    public void The_cycle_survives_a_snapshot_in_the_middle_of_a_grab()
    {
        static SimWorld Make(out Unit transporter)
        {
            var world = World();
            world.StatsResolver = type => type switch
            {
                "MINE" => Building(StructureRole.Mine),
                "REFINERY" => Building(StructureRole.Refinery),
                _ => Carrier,
            };
            Mine(world);
            Refinery(world);
            transporter = Transporter(world, Point1);
            return world;
        }

        void Check(SimWorld a)
        {
            var json = JsonSerializer.Serialize(a.CaptureSnapshot());
            var b = Make(out _);
            b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
            Assert.Equal(json, JsonSerializer.Serialize(b.CaptureSnapshot())); // carried again unchanged
            Assert.Equal(a.StateHash(), b.StateHash());
            for (var i = 0; i < 400; i++)
            {
                a.Step();
                b.Step();
                Assert.Equal(a.StateHash(), b.StateHash());
            }
        }

        var world = Make(out var unit);
        Until(world, () => unit.Grab == GrabPhase.ToHandOver && unit.GrabTicks == 3); // the grabber on its way
        Check(world);
        var refinery = world.Units.First(u => u.TypeId == "REFINERY");
        Until(world, () => refinery.CraneTicks == 3); // a container on the refinery's crane
        Check(world);
        Assert.True(world.Player(1).Money > 0);
    }
}
