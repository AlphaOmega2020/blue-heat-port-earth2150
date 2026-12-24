using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Units must be able to move after they appear (SimWorld.Access): factory exits facing cliffs or pockets, units inside
/// footprints or on blocked cells, and building placement that would seal units or exits in.
/// </summary>
public class AccessTests
{
    private static readonly UnitStats Tank = new() { MaxHp = 200, Cost = 100, BuildTicks = 20 };
    private static readonly UnitStats Hover = new() { MaxHp = 200, Cost = 100, BuildTicks = 20, Movement = MovementClass.Hover };

    private static readonly UnitStats Factory = new()
    {
        MaxHp = 2000, Cost = 100, BuildTicks = 20, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.Factory },
    };

    private static readonly UnitStats Depot = new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 20, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Rect(3, 3, 1, 1) },
    };

    private static readonly UnitStats Builder = new() { MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3) };

    /// <summary>Heading of a building whose door faces +Y (south): the HUD's default.</summary>
    private const int South = 16384;

    private static SimWorld World(NavGrid? grid = null)
    {
        var world = new SimWorld(grid ?? new NavGrid(48, 48), seed: 7)
        {
            StatsResolver = blueprint => blueprint switch
            {
                "FACTORY" => Factory,
                "DEPOT" => Depot,
                "BUILDER" => Builder,
                "HOVER" => Hover,
                _ => Tank,
            },
        };
        world.SetMoney(1, 100_000);
        return world;
    }

    /// <summary>Cells of a size×size square centred on (x, y) (odd sizes).</summary>
    private static List<(int X, int Y)> Centred(int x, int y, int size = 3) =>
        Enumerable.Range(0, size * size).Select(i => (x - size / 2 + i % size, y - size / 2 + i / size)).ToList();

    private static void Block(NavGrid grid, params (int X, int Y)[] cells)
    {
        foreach (var (x, y) in cells)
            grid.SetTerrainCost(x, y, NavGrid.Blocked);
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    /// <summary>
    /// 48×48 map; a 3×3 factory centred on (21, 21) with its door to the south (exit cell (21, 23)), and a cliff closing
    /// the 3×2 strip below it (20..22, 23..24) into a pocket: the situation of the user's screenshot.
    /// </summary>
    private static (SimWorld World, Unit Factory) FactoryFacingAPocket()
    {
        var grid = new NavGrid(48, 48);
        Block(grid, (19, 23), (19, 24), (19, 25), (20, 25), (21, 25), (22, 25), (23, 25), (23, 24), (23, 23));
        var world = World(grid);
        var factory = world.SpawnStructure("FACTORY", 1, (21, 21), South, Factory, Centred(21, 21));
        return (world, factory);
    }

    private static readonly (int X, int Y)[] Pocket = [(20, 23), (21, 23), (22, 23), (20, 24), (21, 24), (22, 24)];

    private static Unit Produce(SimWorld world, Unit factory, string blueprint = "TANK")
    {
        world.Issue(new ProduceCommand(1, factory.Id, blueprint));
        for (var i = 0; i < 200; i++)
        {
            world.Step();
            if (world.Events.OfType<UnitProduced>().FirstOrDefault() is { } produced)
                return world.Find(produced.UnitId)!;
        }

        throw new InvalidOperationException("nothing produced");
    }

    private static bool Reaches(SimWorld world, Unit unit, (int X, int Y) goal, int seconds = 60)
    {
        world.Issue(new MoveCommand(unit.Owner, [unit.Id], goal.X, goal.Y));
        for (var i = 0; i < seconds * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            if (unit.Position.Cell == goal && !unit.IsMoving)
                return true;
        }

        return false;
    }

    [Fact]
    public void Exit_cell_follows_the_building_heading()
    {
        var stats = new UnitStats { MaxHp = 1, Structure = new StructureStats { Role = StructureRole.Factory, Exit = (2, 1) } };
        // A 4×4 footprint (offsets -1..2 at heading 0, turned with the building like LevelLoader.FootprintCells does).
        List<(int X, int Y)> Footprint(int heading) =>
            Enumerable.Range(0, 16).Select(i => (X: -1 + i % 4, Y: -1 + i / 4)).Select(o => heading switch
            {
                0 => o,
                16384 => (X: -o.Y, Y: o.X),
                32768 => (X: -o.X, Y: -o.Y),
                _ => (X: o.Y, Y: -o.X),
            }).Select(o => (10 + o.X, 10 + o.Y)).ToList();

        Assert.Equal((13, 11), SimWorld.ExitCellOf(stats, (10, 10), 0, Footprint(0)));
        Assert.Equal((9, 13), SimWorld.ExitCellOf(stats, (10, 10), 16384, Footprint(16384)));
        Assert.Equal((7, 9), SimWorld.ExitCellOf(stats, (10, 10), 32768, Footprint(32768)));
        Assert.Equal((11, 7), SimWorld.ExitCellOf(stats, (10, 10), 49152, Footprint(49152)));
        Assert.Equal((0, 1), SimWorld.ExitDirection(16384));
    }

    [Fact]
    public void Units_appear_in_front_of_the_door_and_drive_on()
    {
        var world = World();
        var factory = world.SpawnStructure("FACTORY", 1, (21, 21), South, Factory, Centred(21, 21));
        var tank = Produce(world, factory);
        Assert.Equal((21, 23), tank.Position.Cell);
        Assert.Equal(UnitOrder.Move, tank.Order); // clears the exit for the next unit

        Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.False(tank.IsMoving);
        Assert.Equal((21, 26), tank.Position.Cell);
    }

    [Fact]
    public void A_factory_facing_a_cliff_pocket_puts_its_units_on_open_ground()
    {
        var (world, factory) = FactoryFacingAPocket();
        Assert.Equal((21, 23), world.ExitCell(factory));
        Assert.Contains(world.AuditAccess(), i => i.Kind == AccessIssueKind.ExitBlocked && i.UnitId == factory.Id);

        var tank = Produce(world, factory);
        Assert.DoesNotContain(tank.Position.Cell, Pocket);
        Assert.True(world.IsOpenCell(tank.Position.Cell.X, tank.Position.Cell.Y, MovementClass.Ground));
        Assert.True(Reaches(world, tank, (40, 40)), $"stuck at {tank.Position.Cell}");
    }

    [Fact]
    public void Units_produced_one_after_another_keep_the_exit_clear()
    {
        var world = World();
        var factory = world.SpawnStructure("FACTORY", 1, (21, 21), South, Factory, Centred(21, 21));
        for (var i = 0; i < 5; i++)
            world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        Run(world, 10 * SimWorld.TicksPerSecond);

        var tanks = world.Units.Where(u => u.TypeId == "TANK").ToList();
        Assert.Equal(5, tanks.Count);
        Assert.All(tanks, t => Assert.False(t.IsMoving));
        Assert.Equal(5, tanks.Select(t => t.Position.Cell).Distinct().Count());
        Assert.DoesNotContain(tanks, t => t.Position.Cell == world.ExitCell(factory));
        Assert.All(tanks, t => Assert.True(Reaches(world, t, (5 + t.Id % 7, 40)), $"tank {t.Id} stuck at {t.Position.Cell}"));
    }

    [Fact]
    public void A_sealed_in_factory_puts_its_units_on_the_nearest_open_ground()
    {
        var grid = new NavGrid(48, 48);
        // A cliff ring two cells around the 3×3 factory: the one-cell strip around it is a pocket of 16 cells.
        for (var i = 18; i <= 24; i++)
            Block(grid, (i, 18), (i, 24), (18, i), (24, i));
        var world = World(grid);
        var factory = world.SpawnStructure("FACTORY", 1, (21, 21), South, Factory, Centred(21, 21));
        Assert.Contains(world.AuditAccess(), i => i.Kind == AccessIssueKind.FactorySealed && i.UnitId == factory.Id);

        var tank = Produce(world, factory);
        var (x, y) = tank.Position.Cell;
        Assert.True(world.IsOpenCell(x, y, MovementClass.Ground), $"spawned at {(x, y)}");
        Assert.Equal((21, 25), (x, y)); // straight on from the door, beyond the cliff
        Assert.True(Reaches(world, tank, (40, 40)));
    }

    [Fact]
    public void Hover_units_may_leave_over_water()
    {
        var grid = new NavGrid(48, 48);
        for (var y = 23; y < 48; y++)
        {
            for (var x = 0; x < 48; x++)
            {
                grid.SetWater(x, y, true);
                grid.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        var world = World(grid);
        var factory = world.SpawnStructure("FACTORY", 1, (21, 21), South, Factory, Centred(21, 21));
        var hover = Produce(world, factory, "HOVER");
        Assert.Equal((21, 23), hover.Position.Cell); // the door opens onto water: fine for a hover unit
        var tank = Produce(world, factory);
        Assert.False(grid.IsWater(tank.Position.Cell.X, tank.Position.Cell.Y));
        Assert.True(world.IsOpenCell(tank.Position.Cell.X, tank.Position.Cell.Y, MovementClass.Ground));
    }

    [Fact]
    public void Idle_units_inside_a_footprint_drive_out()
    {
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(21, 21), stats: Tank);
        world.SpawnStructure("DEPOT", 1, (21, 21), 0, Depot, Centred(21, 21, 5)); // placed over it (e.g. by a level)
        Assert.Contains(world.AuditAccess(), i => i.Kind == AccessIssueKind.UnitOnBlockedCell && i.UnitId == tank.Id);

        Run(world, 5 * SimWorld.TicksPerSecond);
        var (x, y) = tank.Position.Cell;
        Assert.True(world.Nav.IsPassable(x, y));
        Assert.Equal(UnitOrder.Idle, tank.Order);
        Assert.Empty(world.AuditAccess());
    }

    [Fact]
    public void A_move_order_from_inside_a_footprint_leaves_it_first()
    {
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(21, 21), stats: Tank);
        world.SpawnStructure("DEPOT", 1, (21, 21), 0, Depot, Centred(21, 21, 5));
        // Every neighbour of the start cell is blocked too: the pathfinder alone would find nothing.
        Assert.True(Reaches(world, tank, (40, 5)));
    }

    [Fact]
    public void Units_a_level_placed_in_pockets_drive_out_at_the_start()
    {
        var grid = new NavGrid(48, 48);
        // A 2×2 pool between cliffs (as ships end up in pools our depth rule makes too small), one cell from open ground.
        Block(grid, (9, 9), (10, 9), (11, 9), (12, 9), (9, 10), (12, 10), (9, 11), (12, 11), (9, 12), (10, 12), (11, 12), (12, 12));
        var world = World(grid);
        var stranded = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank);
        var free = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(30, 30), stats: Tank);
        Assert.Contains(world.AuditAccess(), i => i.Kind == AccessIssueKind.UnitInPocket && i.UnitId == stranded.Id && i.Area == 4);

        Assert.Equal(1, world.ReleaseStrandedUnits());
        Assert.Equal((10, 10), stranded.Position.Cell); // still there for scripts looking it up by its cell
        Assert.Equal(UnitOrder.Idle, free.Order);
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.True(world.IsOpenCell(stranded.Position.Cell.X, stranded.Position.Cell.Y, MovementClass.Ground));
        Assert.Empty(world.AuditAccess());
    }

    [Fact]
    public void Script_spawns_on_a_building_appear_next_to_it()
    {
        var world = World();
        world.SpawnStructure("DEPOT", 1, (21, 21), 0, Depot, Centred(21, 21, 5));
        var tank = world.ScriptSpawnUnit("TANK", 1, 21, 21);
        var (x, y) = tank.Position.Cell;
        Assert.True(world.IsOpenCell(x, y, MovementClass.Ground));
        Assert.Equal(3, System.Math.Max(System.Math.Abs(x - 21), System.Math.Abs(y - 21))); // right next to the 5×5 footprint
    }

    [Fact]
    public void Placement_keeps_factory_exits_clear()
    {
        var world = World();
        var factory = world.SpawnStructure("FACTORY", 1, (21, 21), South, Factory, Centred(21, 21));
        // On the exit lane (door cell (21, 23) and (21, 24)).
        Assert.Equal("keep the factory exit clear", world.SiteProblem(Depot, Centred(21, 25), South, (21, 25)));
        // Beside it is fine.
        Assert.Null(world.SiteProblem(Depot, Centred(26, 25), South, (26, 25)));

        world.Issue(new BuildCommand(1, [], "DEPOT", 21, 25, South));
        world.Step();
        Assert.Contains(world.Events, e => e is CommandRejected { Reason: "keep the factory exit clear" });
        Assert.DoesNotContain(world.Units, u => u.IsStructure && u != factory);
    }

    [Fact]
    public void A_factory_whose_door_faces_a_cliff_or_pocket_cannot_be_placed()
    {
        var grid = new NavGrid(48, 48);
        Block(grid, (19, 23), (19, 24), (19, 25), (20, 25), (21, 25), (22, 25), (23, 25), (23, 24), (23, 23));
        var world = World(grid);
        Assert.Equal("exit blocked", world.SiteProblem(Factory, Centred(21, 21), South, (21, 21)));
        // Turned east, the door opens onto open ground.
        Assert.Null(world.SiteProblem(Factory, Centred(21, 21), 0, (21, 21)));
        // Without an anchor (old callers) only the other rules apply.
        Assert.Null(world.SiteProblem(Factory, Centred(21, 21), South));
    }

    [Fact]
    public void Placement_may_not_seal_a_unit_into_a_pocket()
    {
        var grid = new NavGrid(48, 48);
        // A dead end three cells deep between cliffs; a 3×3 building at its mouth would close it.
        Block(grid, (19, 10), (19, 11), (19, 12), (19, 13), (23, 10), (23, 11), (23, 12), (23, 13), (20, 9), (21, 9), (22, 9));
        var world = World(grid);
        var mouth = Centred(21, 15);
        Assert.Null(world.SiteProblem(Depot, mouth, 0, (21, 15))); // empty pocket: allowed

        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(21, 11), stats: Tank);
        Assert.Equal("would trap units", world.SiteProblem(Depot, mouth, 0, (21, 15)));
        world.Issue(new BuildCommand(1, [], "DEPOT", 21, 15, 0));
        world.Step();
        Assert.Contains(world.Events, e => e is CommandRejected { Reason: "would trap units" });
        Assert.True(Reaches(world, tank, (40, 40)));
    }

    [Fact]
    public void Placement_may_not_seal_a_unit_into_a_ledge_joined_to_the_site_by_a_corner_only()
    {
        // A baked surface, where a diagonal step passes closed cells: a ledge of four cells (18..19, 23..24) shut in by cliff rock, whose one
        // way out is the diagonal from (19, 23) to (20, 22), past the closed cells (19, 22) and (20, 23). That cell is a corner of a 3×3 site
        // on (20..22, 20..22), so that no cell of the ledge shares a side with it.
        (int X, int Y)[] ledge = [(18, 23), (19, 23), (18, 24), (19, 24)];
        (int X, int Y)[] rock = [(17, 22), (18, 22), (19, 22), (17, 23), (17, 24), (17, 25), (18, 25), (19, 25), (20, 25), (20, 23), (20, 24)];
        var materials = new byte[49 * 49];
        foreach (var (cx, cy) in rock)
        {
            foreach (var v in new[] { (cx, cy), (cx + 1, cy), (cx, cy + 1), (cx + 1, cy + 1) })
                materials[v.Item2 * 49 + v.Item1] = TerrainHeights.MaterialRock;
        }

        var heights = new int[49 * 49];
        Array.Fill(heights, 1000);
        var grid = TerrainBake.CreateGrid(new TerrainHeights(49, 49, heights, null, materials));
        Assert.All(ledge, c => Assert.True(grid.IsPassable(c.X, c.Y), $"{c}"));
        Assert.All(rock, c => Assert.False(grid.IsPassable(c.X, c.Y), $"{c}"));
        Assert.True(SimWorld.CanStepTo(grid, MovementClass.Ground, (19, 23), 20, 22)); // the way out, by a corner

        var world = World(grid);
        var site = Centred(21, 21);
        Assert.Null(world.SiteProblem(Depot, site, 0, (21, 21))); // nobody on the ledge: allowed

        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(18, 24), stats: Tank);
        Assert.Equal("would trap units", world.SiteProblem(Depot, site, 0, (21, 21)));
        world.Issue(new BuildCommand(1, [], "DEPOT", 21, 21, 0));
        world.Step();
        Assert.Contains(world.Events, e => e is CommandRejected { Reason: "would trap units" });
        Assert.True(Reaches(world, tank, (40, 40)));
    }

    [Fact]
    public void Placement_may_not_seal_a_factory_exit_into_a_dead_end()
    {
        var grid = new NavGrid(48, 48);
        // The factory's door opens onto a corridor three cells wide between cliffs, leading south to open ground.
        for (var y = 23; y <= 30; y++)
            Block(grid, (19, y), (23, y));
        var world = World(grid);
        world.SpawnStructure("FACTORY", 1, (21, 21), South, Factory, Centred(21, 21));
        Assert.Null(world.SiteProblem(Depot, Centred(30, 30), 0, (30, 30)));
        // A building across the corridor would leave the exit in a dead end.
        Assert.Equal("would block a factory exit", world.SiteProblem(Depot, Centred(21, 29), 0, (21, 29)));
    }

    [Fact]
    public void Builders_approach_a_site_from_the_side_they_can_reach()
    {
        var grid = new NavGrid(48, 48);
        // The site's east side is a pocket (cliffs at x 24 and the corners), and a cliff wall at x 30 (open south of
        // y 30) keeps the builder, coming from the east, from the shortcut: the cell next to the site closest to the
        // builder cannot be reached at all.
        Block(grid, (24, 19), (24, 20), (24, 21), (24, 22), (24, 23), (23, 19), (23, 23));
        for (var y = 0; y <= 30; y++)
            Block(grid, (30, y));
        var world = World(grid);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(40, 21), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        // The site goes up when the builder gets to a cell it can reach beside it.
        Unit? site = null;
        for (var i = 0; i < 40 * SimWorld.TicksPerSecond && site == null; i++)
        {
            world.Step();
            site = world.Units.FirstOrDefault(u => u.IsStructure);
        }

        Assert.NotNull(site);
        Run(world, 40 * SimWorld.TicksPerSecond);
        Assert.False(site.UnderConstruction, $"builder stuck at {builder.Position.Cell}");
    }

    [Fact]
    public void A_unit_moved_off_a_shared_cell_is_not_put_through_a_blocked_corner()
    {
        var grid = new NavGrid(30, 30);
        // (10, 10) is a one-cell pocket that touches (11, 11) only at the corner. Two units on (11, 11): the one moved off it gets a cell
        // it can reach from there (SimWorld.Cells), not the pocket.
        Block(grid, (9, 10), (10, 9), (11, 10), (10, 11), (9, 9), (11, 9), (9, 11));
        var world = World(grid);
        var a = world.SpawnUnit("TANK", 1, new FixVec2(Fix.FromInt(11) + Fix.FromRatio(5, 100), Fix.FromInt(11) + Fix.FromRatio(5, 100)), stats: Tank);
        var b = world.SpawnUnit("TANK", 1, new FixVec2(Fix.FromInt(11) + Fix.FromRatio(30, 100), Fix.FromInt(11) + Fix.FromRatio(30, 100)), stats: Tank);
        Run(world, 40);
        Assert.NotEqual((10, 10), a.Position.Cell);
        Assert.NotEqual((10, 10), b.Position.Cell);
    }

    [Fact]
    public void Spawning_and_escaping_are_deterministic()
    {
        ulong Play()
        {
            var (world, factory) = FactoryFacingAPocket();
            world.SpawnUnit("TANK", 1, FixVec2.CellCenter(21, 21), stats: Tank); // inside the factory
            for (var i = 0; i < 4; i++)
                world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
            Run(world, 400);
            return world.StateHash();
        }

        Assert.Equal(Play(), Play());
    }
}
