using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The plan of a building being placed (SimWorld.Placement, docs/roadmap/interface.md "Building placement"): the cells
/// its units use outside it (exit, landing pad, loading points), the rule that keeps them drivable and free of buildings,
/// the facing arrow, and the power the plan shows.
/// </summary>
public class PlacementTests
{
    private const int East = 0, South = 16384, West = 32768, North = 49152;
    private static readonly int[] Headings = [East, South, West, North];

    /// <summary>Turns a native (east-facing) offset to <paramref name="heading"/>, as the footprints turn.</summary>
    private static (int X, int Y) Turned((int X, int Y) v, int heading) => heading switch
    {
        East => v,
        South => (-v.Y, v.X),
        West => (-v.X, -v.Y),
        _ => (v.Y, -v.X),
    };

    private static UnitStats Building(StructureStats structure) => new() { MaxHp = 1000, Cost = 100, BuildTicks = 20, Speed = Fix.Zero, Structure = structure };

    // The shapes of docs/formats/MSH.md, facing east, with the cells of docs/roadmap/interface.md.
    private static readonly (int X, int Y)[] Square = [(0, 0), (1, 0), (0, 1), (1, 1)];
    private static readonly (int X, int Y)[] Notched = [(0, 0), (1, 0), (0, 1), (1, 1), (2, 1)]; // ##. / ###
    private static readonly (int X, int Y)[] Tall = [(0, 0), (1, 0), (0, 1), (1, 1), (0, 2), (1, 2)]; // ## / ## / ##
    private static readonly (int X, int Y)[] Big = [(0, 0), (1, 0), (2, 0), (0, 1), (1, 1), (2, 1), (0, 2), (1, 2), (2, 2)];
    private static readonly (int X, int Y)[] Mine = [(0, 0), (1, 0), (2, 0), (0, 1), (1, 1)]; // ### / ##.
    private static readonly (int X, int Y)[] Pair = [(0, 0), (0, 1)]; // # / #
    private static readonly (int X, int Y)[] One = [(0, 0)];

    private static readonly UnitStats EdMine = Building(new StructureStats
    {
        Role = StructureRole.Mine, Footprint = FootprintShape.FromNative(Mine), Loading1 = (2, 1), Loading2 = (2, -1),
    });

    public static TheoryData<string, UnitStats, (int X, int Y)[], (int X, int Y)> Plans => new()
    {
        { "ED factory", Building(new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.FromNative(Square), Exit = (2, 1) }), [(2, 1)], (2, 0) },
        { "UCS factory", Building(new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.FromNative(Notched), Exit = (2, 0) }), [(2, 0)], (3, 1) },
        { "UCS base", Building(new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.FromNative(Tall), Exit = (2, 1) }), [(2, 1)], (3, 1) },
        { "LC base", Building(new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.FromNative(Big), Exit = (3, 1) }), [(3, 1)], (4, 1) },
        { "shipyard", Building(new StructureStats { Role = StructureRole.Factory, Shipyard = true, Footprint = FootprintShape.FromNative(Notched), Exit = (3, 1) }), [(3, 1)], (4, 1) },
        { "tunnel entrance", Building(new StructureStats { Role = StructureRole.TunnelEntrance, Footprint = FootprintShape.FromNative(Pair), Exit = (1, 0) }), [(1, 0)], (2, 0) },
        { "teleporter", Building(new StructureStats { Role = StructureRole.Teleporter, Footprint = FootprintShape.FromNative(Tall), Entry = (1, 1), Exit = (2, 1) }), [(2, 1)], (3, 1) },
        { "landing zone", Building(new StructureStats { Role = StructureRole.LandingZone, Footprint = FootprintShape.FromNative(One), Landing = (1, 0) }), [(1, 0)], (2, 0) },
        { "ED mine", EdMine, [(2, 1), (2, -1)], (3, 0) },
        { "UCS refinery", Building(new StructureStats { Role = StructureRole.Refinery, Footprint = FootprintShape.FromNative(Square), Loading1 = (2, 1) }), [(2, 1)], (2, 0) },
        { "LC mining refinery", Building(new StructureStats { Role = StructureRole.MiningRefinery, Footprint = FootprintShape.FromNative(Square) }), [], (2, 0) },
    };

    [Theory]
    [MemberData(nameof(Plans))]
    public void Service_cells_and_the_arrow_turn_with_the_building(string name, UnitStats stats, (int X, int Y)[] service, (int X, int Y) arrow)
    {
        var anchor = (X: 20, Y: 20);
        Span<ServiceCell> cells = stackalloc ServiceCell[SimWorld.MaxServiceCells];
        foreach (var heading in Headings)
        {
            var footprint = SimWorld.FootprintOf(stats, anchor, heading);
            var count = SimWorld.ServiceCells(stats, anchor, heading, footprint, cells);
            var expected = service.Select(c => Turned(c, heading)).Select(c => (anchor.X + c.X, anchor.Y + c.Y)).ToArray();
            Assert.Equal(expected, cells[..count].ToArray().Select(c => (c.X, c.Y)).ToArray());

            Assert.True(SimWorld.FacingArrow(footprint, heading, cells[..count], out var cell, out var direction), name);
            var turned = Turned(arrow, heading);
            Assert.Equal((anchor.X + turned.X, anchor.Y + turned.Y), cell);
            Assert.Equal(heading switch { East => 1, South => 2, West => 3, _ => 0 }, direction);
        }
    }

    [Fact]
    public void Arrow_and_service_cells_allocate_nothing()
    {
        var footprint = SimWorld.FootprintOf(EdMine, (20, 20), East);
        Span<ServiceCell> cells = stackalloc ServiceCell[SimWorld.MaxServiceCells];
        var count = SimWorld.ServiceCells(EdMine, (20, 20), East, footprint, cells);
        SimWorld.FacingArrow(footprint, East, cells[..count], out _, out _);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            count = SimWorld.ServiceCells(EdMine, (20, 20), East, footprint, cells);
            SimWorld.FacingArrow(footprint, East, cells[..count], out _, out _);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    // ---------------------------------------------------------------- the placement rule

    private static readonly UnitStats Tank = new() { MaxHp = 200, Cost = 100, BuildTicks = 20 };
    private static readonly UnitStats Wall = Building(new StructureStats { Footprint = FootprintShape.Single });
    private static readonly UnitStats Entrance = Building(new StructureStats { Role = StructureRole.TunnelEntrance });
    private static readonly UnitStats Zone = Building(new StructureStats { Role = StructureRole.LandingZone, Landing = (1, 0) });
    private static readonly UnitStats Teleporter = Building(new StructureStats
    {
        Role = StructureRole.Teleporter, Footprint = FootprintShape.FromNative(Tall), Entry = (1, 1), Exit = (2, 1),
    });

    private static SimWorld World(NavGrid grid) => new(grid, seed: 5) { StatsResolver = _ => Tank };

    /// <summary>Why the ED mine (loading points (2, 1) and (2, −1) facing east) cannot stand at (20, 20) facing <paramref name="heading"/>.</summary>
    private static string? MineProblem(SimWorld world, int heading = East, UnitStats? stats = null, bool anchor = true)
    {
        stats ??= EdMine;
        return world.SiteProblem(stats, SimWorld.FootprintOf(stats, (20, 20), heading), heading, anchor ? (20, 20) : null);
    }

    [Fact]
    public void Loading_points_must_be_drivable_and_free_of_buildings()
    {
        var grid = new NavGrid(48, 48);
        var world = World(grid);
        Assert.Null(MineProblem(world));

        grid.SetTerrainCost(22, 19, NavGrid.Blocked);
        Assert.Equal("loading point blocked", MineProblem(world));
        // Only with the anchor, like the door rule; a mine without loading points does not care.
        Assert.Null(MineProblem(world, anchor: false));
        Assert.Null(MineProblem(world, stats: Building(new StructureStats { Role = StructureRole.Mine, Footprint = FootprintShape.FromNative(Mine) })));

        grid.SetTerrainCost(22, 19, 1);
        world.SpawnStructure("WALL", 1, (22, 21), East, Wall, [(22, 21)]);
        Assert.Equal("loading point blocked", MineProblem(world));
    }

    [Fact]
    public void A_unit_on_a_loading_point_does_not_stop_the_site()
    {
        var world = World(new NavGrid(48, 48));
        world.SpawnUnit("TANK", 1, FixVec2.CellCenter(22, 21), stats: Tank);
        world.SpawnUnit("TANK", 1, FixVec2.CellCenter(22, 19), stats: Tank);
        Assert.Null(MineProblem(world));
    }

    [Fact]
    public void Loading_points_turn_with_the_heading()
    {
        var grid = new NavGrid(48, 48);
        var world = World(grid);
        // Facing south, (2, 1) and (2, −1) lie at (−1, 2) and (1, 2) from the anchor.
        grid.SetTerrainCost(19, 22, NavGrid.Blocked);
        Assert.Equal("loading point blocked", MineProblem(world, South));
        Assert.Null(MineProblem(world, East));
        Assert.Null(MineProblem(world, North));
    }

    [Fact]
    public void Tunnel_entrances_and_teleporter_pads_count_as_buildings()
    {
        var world = World(new NavGrid(48, 48));
        // A finished tunnel entrance keeps no footprint, so the grid lets units onto it.
        world.SpawnStructure("ENTRANCE", 1, (22, 19), East, Entrance, []);
        Assert.Equal("loading point blocked", MineProblem(world));

        // A finished teleporter's pad leaves its footprint so vehicles can drive on.
        var other = World(new NavGrid(48, 48));
        var teleporter = other.SpawnStructure("TELEPORTER", 1, (24, 18), East, Teleporter, SimWorld.FootprintOf(Teleporter, (24, 18), East));
        for (var i = 0; i < 5; i++)
            other.Step();
        var pad = other.TeleporterPad(teleporter);
        Assert.True(other.Nav.IsPassable(pad.X, pad.Y));
        Assert.True(other.ServiceCellBlocked(pad.X, pad.Y));
        Assert.False(other.ServiceCellBlocked(pad.X, pad.Y + 3));
    }

    [Fact]
    public void Landing_pads_and_teleporter_exits_must_be_free()
    {
        var grid = new NavGrid(48, 48);
        var world = World(grid);
        grid.SetTerrainCost(21, 20, NavGrid.Blocked);
        Assert.Equal("landing pad blocked", world.SiteProblem(Zone, [(20, 20)], East, (20, 20)));
        Assert.Equal("landing pad blocked", world.SiteProblem(Zone, [(22, 20)], West, (22, 20)));
        Assert.Null(world.SiteProblem(Zone, [(20, 20)], South, (20, 20)));

        // The teleporter's door (2, 1) facing east from (19, 19): the blocked (21, 20).
        Assert.Equal("exit blocked", world.SiteProblem(Teleporter, SimWorld.FootprintOf(Teleporter, (19, 19), East), East, (19, 19)));
    }

    private static readonly UnitStats EdFactory = Building(new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.FromNative(Square), Exit = (2, 1) });

    [Fact]
    public void A_factory_door_may_not_open_onto_a_finished_tunnel_entrance()
    {
        var world = World(new NavGrid(48, 48));
        Assert.Null(world.SiteProblem(EdFactory, SimWorld.FootprintOf(EdFactory, (20, 20), East), East, (20, 20)));

        // The door (2, 1) facing east from (20, 20): the grid lets units onto the entrance, the original counts it as a building.
        world.SpawnStructure("ENTRANCE", 1, (22, 21), East, Entrance, []);
        Assert.Equal("exit blocked", world.SiteProblem(EdFactory, SimWorld.FootprintOf(EdFactory, (20, 20), East), East, (20, 20)));
    }

    private static readonly UnitStats Shipyard = Building(new StructureStats
    {
        Role = StructureRole.Factory, Shipyard = true, Footprint = FootprintShape.FromNative(Notched), Exit = (3, 1),
    });

    /// <summary>Land on x &lt; 20, a sea on x ≥ 20 whose first column is shallow shore.</summary>
    private static SimWorld Coast()
    {
        var grid = new NavGrid(48, 48);
        for (var y = 0; y < 48; y++)
        {
            for (var x = 20; x < 48; x++)
            {
                grid.SetWater(x, y, true);
                grid.SetTerrainCost(x, y, NavGrid.Blocked);
                grid.SetShallow(x, y, x == 20);
            }
        }

        return World(grid);
    }

    [Fact]
    public void A_shipyards_exit_on_the_water_must_be_free_of_buildings()
    {
        var world = Coast();
        var footprint = SimWorld.FootprintOf(Shipyard, (18, 10), East); // the notch's cell (20, 11) over the shore
        Assert.Null(world.SiteProblem(Shipyard, footprint, East, (18, 10)));

        // A ship on the exit (21, 11) does not count; a building there does (Earth2150.exe 0x4292D0).
        world.SpawnUnit("TANK", 1, FixVec2.CellCenter(21, 11), stats: Tank);
        Assert.Null(world.SiteProblem(Shipyard, footprint, East, (18, 10)));
        world.SpawnStructure("WALL", 1, (21, 11), East, Wall, [(21, 11)]);
        Assert.Equal("exit blocked", world.SiteProblem(Shipyard, footprint, East, (18, 10)));
        Assert.True(world.ServiceCellBlocked(Shipyard, new ServiceCell(21, 11, ServiceKind.Exit)));
        Assert.False(world.ServiceCellBlocked(Shipyard, new ServiceCell(21, 12, ServiceKind.Exit)));
        // Without the anchor (the HUD's scans) the exit is not looked at, like a factory's door.
        Assert.Null(world.SiteProblem(Shipyard, footprint, East));
    }

    private static readonly UnitStats SurfaceEntrance = Building(new StructureStats
    {
        Role = StructureRole.TunnelEntrance, Footprint = FootprintShape.FromNative(Pair), Exit = (1, 0),
    });

    [Fact]
    public void A_tunnel_entrances_exit_is_checked_underground_too()
    {
        // The entrance at (20, 20) facing east: its exit (21, 20). Without an underground nothing is checked below.
        var footprint = SimWorld.FootprintOf(SurfaceEntrance, (20, 20), East);
        Assert.Null(World(new NavGrid(48, 48)).SiteProblem(SurfaceEntrance, footprint, East, (20, 20)));

        static SimWorld Below(byte exitCell)
        {
            var underground = new NavGrid(48, 48, NavGrid.Blocked);
            var plane = new byte[48 * 48];
            Array.Fill(plane, (byte)0x40);
            plane[20 * 48 + 21] = exitCell;
            if (exitCell < 0x40)
                underground.SetTerrainCost(21, 20, 1);
            var world = World(new NavGrid(48, 48));
            world.SetUnderground(underground, plane);
            return world;
        }

        // Rock under the exit: fine (a builder may dig there); hard rock: refused (Earth2150.exe 0x428630, type 25).
        Assert.Null(Below(0x40).SiteProblem(SurfaceEntrance, footprint, East, (20, 20)));
        Assert.Equal("exit blocked", Below(0x41).SiteProblem(SurfaceEntrance, footprint, East, (20, 20)));

        // A tunnel under the exit: fine, unless a building stands there below (another entrance's lower end).
        var tunnel = Below(8);
        Assert.Null(tunnel.SiteProblem(SurfaceEntrance, footprint, East, (20, 20)));
        tunnel.SpawnStructure("ENTRANCE", 1, (21, 20), East, Entrance, [], SimWorld.UndergroundLayer);
        Assert.Equal("exit blocked", tunnel.SiteProblem(SurfaceEntrance, footprint, East, (20, 20)));
        Assert.False(tunnel.ServiceCellBlocked(21, 20)); // on the surface it is free
    }

    [Fact]
    public void A_tunnel_entrances_own_cells_are_checked_underground_too()
    {
        // The entrance at (20, 20) facing east stands on (20, 20) and (20, 21); the lift goes down through both.
        var footprint = SimWorld.FootprintOf(SurfaceEntrance, (20, 20), East);
        Assert.Equal(new[] { (20, 20), (20, 21) }, footprint);

        static SimWorld Below(byte under)
        {
            var underground = new NavGrid(48, 48, NavGrid.Blocked);
            var plane = new byte[48 * 48];
            Array.Fill(plane, (byte)0x40);
            plane[21 * 48 + 20] = under;
            if (under < 0x40)
                underground.SetTerrainCost(20, 21, 1);
            var world = World(new NavGrid(48, 48));
            world.SetUnderground(underground, plane);
            return world;
        }

        // Rock under a cell: fine (the lift digs its room); hard rock without a tunnel: refused (Earth2150.exe 0x428630, type 25).
        Assert.Null(Below(0x40).SiteProblem(SurfaceEntrance, footprint, East, (20, 20)));
        var hard = Below(0x41);
        Assert.Equal("site blocked", hard.SiteProblem(SurfaceEntrance, footprint, East, (20, 20)));
        Assert.Equal("site blocked", hard.SiteProblem(SurfaceEntrance, footprint)); // also without the anchor: the site's own cells
        Assert.True(hard.SiteCellBlocked(SurfaceEntrance, 20, 21));
        Assert.False(hard.SiteCellBlocked(SurfaceEntrance, 20, 20));
        Assert.False(hard.SiteCellBlocked(Wall, 20, 21)); // other buildings do not reach below
        Assert.Null(hard.SiteProblem(Wall, [(20, 21)]));

        // A tunnel below: fine, unless a unit or a building stands there below.
        Assert.Null(Below(8).SiteProblem(SurfaceEntrance, footprint, East, (20, 20)));
        var unit = Below(8);
        unit.SpawnUnit("TANK", 1, FixVec2.CellCenter(20, 21), stats: Tank, layer: SimWorld.UndergroundLayer);
        unit.Step(); // units take their cells in the tick
        Assert.NotEqual(0, unit.UnitAt(SimWorld.UndergroundLayer, 20, 21));
        Assert.Equal("site blocked", unit.SiteProblem(SurfaceEntrance, footprint, East, (20, 20)));
        var building = Below(8);
        building.SpawnStructure("ENTRANCE", 1, (20, 21), East, Entrance, [], SimWorld.UndergroundLayer);
        Assert.Equal("site blocked", building.SiteProblem(SurfaceEntrance, footprint, East, (20, 20)));

        // Or when the cell is the exit of a building below (0x42A240 on level 1): a lower end at (19, 21) whose exit is (20, 21).
        var exit = Below(8);
        exit.SpawnStructure("ENTRANCE", 1, (19, 21), East, SurfaceEntrance, [], SimWorld.UndergroundLayer);
        Assert.Equal("site blocked", exit.SiteProblem(SurfaceEntrance, footprint, East, (20, 20)));
    }

    [Fact]
    public void No_building_may_stand_on_another_buildings_exit_landing_pad_or_loading_point()
    {
        // Earth2150.exe 0x428630 asks 0x42A240 for every footprint cell: a building's MV, LN, TR1 or TR2 cell refuses it.
        var world = World(new NavGrid(48, 48));
        world.SpawnStructure("MINE", 1, (20, 20), East, EdMine, SimWorld.FootprintOf(EdMine, (20, 20), East)); // loading (22, 21), (22, 19)
        world.SpawnStructure("ZONE", 1, (10, 10), South, Zone, [(10, 10)]); // pad (10, 11)
        world.SpawnStructure("TELEPORTER", 1, (30, 30), East, Teleporter, SimWorld.FootprintOf(Teleporter, (30, 30), East)); // exit (32, 31)
        foreach (var cell in new[] { (22, 21), (22, 19), (10, 11), (32, 31) })
        {
            Assert.Equal("keep a building's access clear", world.SiteProblem(Wall, [cell]));
            Assert.True(world.SiteCellBlocked(Wall, cell.Item1, cell.Item2));
        }

        // The cells next to them are free, and so are those of a building out of reach.
        Assert.Null(world.SiteProblem(Wall, [(23, 21)]));
        Assert.Null(world.SiteProblem(Wall, [(10, 12)]));
        Assert.False(world.SiteCellBlocked(Wall, 23, 19));

        // A bigger footprint over one of them, with its heading and anchor: refused as well.
        Assert.Equal("keep a building's access clear", world.SiteProblem(EdMine, SimWorld.FootprintOf(EdMine, (22, 18), East), East, (22, 18)));

        // A factory's door keeps its own message (its exit lane, SimWorld.Access).
        world.SpawnStructure("FACTORY", 1, (40, 10), East, EdFactory, SimWorld.FootprintOf(EdFactory, (40, 10), East)); // door (42, 11)
        Assert.Equal("keep the factory exit clear", world.SiteProblem(Wall, [(42, 11)]));

        // A shipyard over a landing zone's pad: the zone at (17, 11) facing east lands on (18, 11), a cell of the shipyard.
        var coast = Coast();
        var footprint = SimWorld.FootprintOf(Shipyard, (18, 10), East);
        Assert.Null(coast.SiteProblem(Shipyard, footprint, East, (18, 10)));
        coast.SpawnStructure("ZONE", 1, (17, 11), East, Zone, [(17, 11)]);
        Assert.Equal("keep a building's access clear", coast.SiteProblem(Shipyard, footprint, East, (18, 10)));
        Assert.True(coast.SiteCellBlocked(Shipyard, 18, 11));
    }

    [Fact]
    public void No_building_may_stand_on_a_finished_tunnel_entrance_or_a_teleporters_pad()
    {
        // The grid lets units onto both, so only the buildings themselves tell (Earth2150.exe 0x428630 refuses a building's cell).
        var world = World(new NavGrid(48, 48));
        Assert.Null(world.SiteProblem(Wall, [(22, 19)]));
        world.SpawnStructure("ENTRANCE", 1, (22, 19), East, Entrance, []);
        Assert.Equal("site blocked", world.SiteProblem(Wall, [(22, 19)]));
        Assert.True(world.SiteCellBlocked(Wall, 22, 19));
        Assert.Null(world.SiteProblem(Wall, [(23, 19)]));

        var other = World(new NavGrid(48, 48));
        var teleporter = other.SpawnStructure("TELEPORTER", 1, (24, 18), East, Teleporter, SimWorld.FootprintOf(Teleporter, (24, 18), East));
        for (var i = 0; i < 5; i++)
            other.Step();
        var pad = other.TeleporterPad(teleporter);
        Assert.True(other.Nav.IsPassable(pad.X, pad.Y));
        Assert.Equal("site blocked", other.SiteProblem(Wall, [pad]));

        // A shipyard's land cells too: the entrance at (19, 11) under the notched footprint's back row.
        var coast = Coast();
        var footprint = SimWorld.FootprintOf(Shipyard, (18, 10), East);
        Assert.Null(coast.SiteProblem(Shipyard, footprint, East, (18, 10)));
        coast.SpawnStructure("ENTRANCE", 1, (19, 11), East, Entrance, []);
        Assert.Equal("site blocked", coast.SiteProblem(Shipyard, footprint, East, (18, 10)));
        Assert.True(coast.SiteCellBlocked(Shipyard, 19, 11));
    }

    [Fact]
    public void A_landing_zone_without_an_LN_slot_keeps_its_transporters_cell_free()
    {
        // No pad in the rules: the transporter hovers one cell ahead (PadCellOf), so the plan marks and checks that cell.
        var bare = Building(new StructureStats { Role = StructureRole.LandingZone });
        var grid = new NavGrid(48, 48);
        var world = World(grid);
        var zone = world.SpawnStructure("ZONE", 1, (10, 10), East, bare, [(10, 10)]);
        Span<ServiceCell> cells = stackalloc ServiceCell[SimWorld.MaxServiceCells];
        Assert.Equal(1, SimWorld.ServiceCells(bare, (10, 10), East, [(10, 10)], cells));
        Assert.Equal(world.PadCellOf(zone), (cells[0].X, cells[0].Y));

        Assert.Null(world.SiteProblem(bare, [(20, 20)], East, (20, 20)));
        grid.SetTerrainCost(21, 20, NavGrid.Blocked);
        Assert.Equal("landing pad blocked", world.SiteProblem(bare, [(20, 20)], East, (20, 20)));
    }

    [Fact]
    public void Site_checks_allocate_nothing_also_next_to_a_pocket()
    {
        // A corridor (30..33, 30) walled in on three sides; a wall at its mouth (33, 30) closes it into a pocket of three
        // empty cells, which the check floods and keeps (an empty pocket is allowed).
        var grid = new NavGrid(48, 48);
        for (var y = 29; y <= 31; y++)
        {
            for (var x = 29; x <= 33; x++)
            {
                if (y != 30 || x == 29)
                    grid.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        var world = World(grid);
        List<(int X, int Y)> mouth = [(33, 30)];
        Assert.Null(world.SiteProblem(Wall, mouth, East, (33, 30)));
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
            world.SiteProblem(Wall, mouth, East, (33, 30));
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    // ---------------------------------------------------------------- power

    private static readonly UnitStats Plant = Building(new StructureStats { Role = StructureRole.PowerPlant, PowerProduced = 200, PowerRange = 10, ConnectRange = 10 });
    private static readonly UnitStats Consumer = Building(new StructureStats { PowerNeeded = 150 });
    private static readonly UnitStats Transmitter = Building(new StructureStats { Transmitter = true, PowerRange = 8, ConnectRange = 16 });
    private static readonly UnitStats Plain = Building(new StructureStats());

    [Fact]
    public void The_plan_shows_whether_the_building_gets_power()
    {
        var world = new SimWorld(new NavGrid(80, 80), seed: 21)
        {
            StatsResolver = type => type switch { "PLANT" => Plant, "CONSUMER" => Consumer, _ => Plain },
        };
        world.SpawnStructure("PLANT", 1, (10, 10), East, Plant, [(10, 10)]);
        for (var i = 0; i < 40; i++)
            world.Step();

        Assert.Equal(SitePower.Ok, world.PlacementPower(1, FixVec2.CellCenter(14, 10), Consumer));
        Assert.Equal(SitePower.NoNetwork, world.PlacementPower(1, FixVec2.CellCenter(40, 40), Consumer));
        Assert.Equal(SitePower.NoNetwork, world.PlacementPower(2, FixVec2.CellCenter(14, 10), Consumer));
        Assert.Equal(SitePower.Ok, world.PlacementPower(1, FixVec2.CellCenter(40, 40), Plain));
        Assert.Equal(SitePower.Ok, world.PlacementPower(1, FixVec2.CellCenter(18, 10), Transmitter)); // within the plant's connect range
        Assert.Equal(SitePower.NoNetwork, world.PlacementPower(1, FixVec2.CellCenter(40, 40), Transmitter));

        // A consumer takes 150 of the 200: the next one finds no power to spare.
        world.SpawnStructure("CONSUMER", 1, (12, 10), East, Consumer, [(12, 10)]);
        for (var i = 0; i < 40; i++)
            world.Step();
        Assert.Equal(SitePower.NoRoom, world.PlacementPower(1, FixVec2.CellCenter(14, 12), Consumer));
    }

    [Fact]
    public void Plants_batteries_transmitters_and_tunnel_entrances_as_the_original_shows_them()
    {
        var world = new SimWorld(new NavGrid(80, 80), seed: 21)
        {
            StatsResolver = type => type switch { "PLANT" => Plant, "CONSUMER" => Consumer, _ => Plain },
        };
        world.SpawnStructure("PLANT", 1, (10, 10), East, Plant, [(10, 10)]);
        world.SpawnStructure("CONSUMER", 1, (12, 10), East, Consumer, [(12, 10)]);
        for (var i = 0; i < 40; i++)
            world.Step();

        // A plant: fine in reach of a network or as its player's first; out of reach of the player's networks, the lightning.
        Assert.Equal(SitePower.Ok, world.PlacementPower(1, FixVec2.CellCenter(18, 10), Plant));
        Assert.Equal(SitePower.NoNetwork, world.PlacementPower(1, FixVec2.CellCenter(40, 40), Plant));
        Assert.Equal(SitePower.Ok, world.PlacementPower(2, FixVec2.CellCenter(40, 40), Plant));

        // A battery needs a network in reach, not power to spare (the network has 50 left).
        var battery = Building(new StructureStats { BatteryCapacity = 1000 });
        Assert.Equal(SitePower.Ok, world.PlacementPower(1, FixVec2.CellCenter(14, 12), battery));
        Assert.Equal(SitePower.NoNetwork, world.PlacementPower(1, FixVec2.CellCenter(40, 40), battery));

        // A transmitter that needs power needs room for it, like a consumer.
        var hungry = Building(new StructureStats { Transmitter = true, PowerNeeded = 80, PowerRange = 8, ConnectRange = 16 });
        Assert.Equal(SitePower.NoRoom, world.PlacementPower(1, FixVec2.CellCenter(18, 10), hungry));

        // A tunnel entrance needs room for twice its need: 40 fits into the 50 left, 2 × 40 does not.
        var entrance = Building(new StructureStats { Role = StructureRole.TunnelEntrance, PowerNeeded = 40 });
        Assert.Equal(SitePower.Ok, world.PlacementPower(1, FixVec2.CellCenter(14, 12), Building(new StructureStats { PowerNeeded = 40 })));
        Assert.Equal(SitePower.NoRoom, world.PlacementPower(1, FixVec2.CellCenter(14, 12), entrance));
    }
}
