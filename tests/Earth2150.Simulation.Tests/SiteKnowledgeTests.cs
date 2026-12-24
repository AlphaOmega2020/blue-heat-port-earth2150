using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The placement previews' view of the map (<see cref="SiteKnowledge"/>, docs/roadmap/interface.md "Building placement"): the site
/// and line rules judge by what the player has seen, and by the map itself where everything is in sight.
/// </summary>
public class SiteKnowledgeTests
{
    private const int Me = 1, Enemy = 2, Size = 48;

    private static UnitStats Building(StructureStats structure, WorksKind works = WorksKind.None) =>
        new() { MaxHp = 1000, Cost = 100, BuildTicks = 20, Speed = Fix.Zero, Structure = structure, Works = works };

    private static readonly (int X, int Y)[] Square = [(0, 0), (1, 0), (0, 1), (1, 1)];
    private static readonly (int X, int Y)[] Tall = [(0, 0), (1, 0), (0, 1), (1, 1), (0, 2), (1, 2)];
    private static readonly UnitStats House = Building(new StructureStats { Footprint = FootprintShape.Single });
    private static readonly UnitStats Hall = Building(new StructureStats { Footprint = FootprintShape.FromNative(Square) });
    private static readonly UnitStats Factory = Building(new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.FromNative(Square), Exit = (2, 1) });
    private static readonly UnitStats Shipyard = Building(new StructureStats { Role = StructureRole.Factory, Shipyard = true, Footprint = FootprintShape.FromNative(Square), Exit = (2, 1) });
    private static readonly UnitStats Zone = Building(new StructureStats { Role = StructureRole.LandingZone, Landing = (1, 0) });
    private static readonly UnitStats Teleporter = Building(new StructureStats { Role = StructureRole.Teleporter, Footprint = FootprintShape.FromNative(Tall), Entry = (1, 1), Exit = (2, 1) });
    private static readonly UnitStats Entrance = Building(new StructureStats { Role = StructureRole.TunnelEntrance, Footprint = FootprintShape.Single, Exit = (1, 0) });
    private static readonly UnitStats Wall = Building(new StructureStats(), WorksKind.Wall);
    private static readonly UnitStats Piece = Building(new StructureStats(), WorksKind.Bridge);
    private static readonly UnitStats Tower = Building(new StructureStats(), WorksKind.LaserWall);
    private static readonly UnitStats Tank = new() { MaxHp = 200, Speed = Fix.Zero };
    private static readonly UnitStats Radar = new() { MaxHp = 100, Speed = Fix.Zero, SightRadius = 2, Sensor = new SensorStats(15, 0, 0) };
    private static readonly UnitStats Plant = Building(new StructureStats { Footprint = FootprintShape.Rect(2, 2), AddOn = "LCCELL", MaxAddOns = 4 });
    private static readonly UnitStats LcCell = Building(new StructureStats { Footprint = FootprintShape.Single, IsAddOn = true, DeliveredBy = "LCUBU" });
    private static readonly UnitStats Carrier = new() { MaxHp = 600, Movement = MovementClass.Air, VehicleSpeed = 5, Speed = Fix.Zero };
    private static readonly BridgePieces Pieces = new("BR1", "BR2", "BR4", "BR6", "BR7");
    private static readonly UnitStats Builder = new()
    {
        MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(4), Builder = new BuilderStats { Wall = "WALL", Bridge = Pieces },
    };

    /// <summary>48×48 cells, with a river at x 40..45; heights only with <paramref name="heights"/> (flat at 1000, the river's bed wet).</summary>
    private static SimWorld World(bool heights = false)
    {
        var nav = new NavGrid(Size, Size);
        for (var y = 0; y < Size; y++)
        {
            for (var x = 40; x <= 45; x++)
            {
                nav.SetWater(x, y, true);
                nav.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        var world = new SimWorld(nav, seed: 7)
        {
            StatsResolver = blueprint => blueprint switch { "WALL" => Wall, "TOWER" => Tower, "TANK" => Tank, "BUILDER" => Builder, "PLANT" => Plant, "LCCELL" => LcCell, "LCUBU" => Carrier, _ when blueprint.StartsWith("BR", StringComparison.Ordinal) => Piece, _ => House },
        };
        if (heights)
        {
            var ground = new int[(Size + 1) * (Size + 1)];
            Array.Fill(ground, 1000);
            world.Heights = new TerrainHeights(Size + 1, Size + 1, ground);
        }

        return world;
    }

    /// <summary>
    /// The world of <see cref="World"/> with heights, flat at 1000 except where <paramref name="shape"/> changes the heights and the water
    /// levels (by index y * 49 + x), the vertices <paramref name="rock"/> picks being cliff rock.
    /// </summary>
    private static SimWorld Cliffs(Func<int, int, bool> rock, Action<int[], int[]>? shape = null)
    {
        var world = World();
        var ground = new int[(Size + 1) * (Size + 1)];
        var levels = new int[ground.Length];
        var materials = new byte[ground.Length];
        Array.Fill(ground, 1000);
        shape?.Invoke(ground, levels);
        for (var i = 0; i < materials.Length; i++)
            materials[i] = rock(i % (Size + 1), i / (Size + 1)) ? TerrainHeights.MaterialRock : (byte)0;
        world.Heights = new TerrainHeights(Size + 1, Size + 1, ground, levels, materials);
        return world;
    }

    private static bool FourRock(int x, int y) => x is 20 or 21 && y is 20 or 21;

    /// <summary>An enemy site on cell (21, 20), whose start paints the vertices (21..22, 20..21); no height moves.</summary>
    private static void PaintBesideTheRock(SimWorld world, SiteKnowledge known)
    {
        world.SetMoney(Enemy, 10_000);
        world.Issue(new BuildCommand(Enemy, [], "HOUSE", 21, 20, 0));
        Step(world, known, 5);
        Assert.Contains(world.Units, u => u.Owner == Enemy && u.UnderConstruction);
        Assert.Equal(TerrainHeights.MaterialDug, world.Heights!.MaterialAt(21, 20)); // the trigger: painted
        Assert.Empty(world.Heights.Changes); // and no height moved, so nothing of it is drawn
    }

    private static void Look(SimWorld world, int x, int y, int radius, int ticks = 10) => world.ScriptShowArea(1 << Me, x, y, radius, ticks);

    /// <summary>An enemy builder at the river and its order for a bridge across it at y 20; money for that and more.</summary>
    private static void Bridge(SimWorld world)
    {
        world.SetMoney(Enemy, 100_000);
        var builder = world.SpawnUnit("BUILDER", Enemy, FixVec2.CellCenter(38, 20), stats: Builder);
        world.Issue(new BuildBridgeCommand(Enemy, [builder.Id], (39, 20), (46, 20), Wide: false));
    }

    private static void Step(SimWorld world, SiteKnowledge known, int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            known.Follow(world, Me);
        }
    }

    private static string? Site(SimWorld world, UnitStats stats, int x, int y, SiteKnowledge? known) =>
        world.SiteProblem(stats, SimWorld.FootprintOf(stats, (x, y), 0), 0, (x, y), known);

    private static string Line(WorksPlan plan) => string.Concat(plan.Pieces.Select(p => p.Valid ? '.' : 'X'));

    [Fact]
    public void A_building_put_up_out_of_sight_does_not_show_until_its_place_is_seen()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 8);
        Step(world, known, 30);
        Assert.True(world.IsExplored(Me, 20, 20));
        Assert.False(world.IsCellVisible(Me, 20, 20));

        var house = world.SpawnStructure("HOUSE", Enemy, (20, 20), 0, House, [(20, 20)]);
        Step(world, known, 10);
        Assert.Equal("site blocked", Site(world, House, 20, 20, null)); // the order's own rule
        Assert.Null(Site(world, House, 20, 20, known));
        Assert.False(world.SiteCellBlocked(House, 20, 20, known));
        Assert.Equal("..X..", Line(world.PlanWall(Me, (18, 20), (22, 20), "WALL")));
        Assert.Equal(".....", Line(world.PlanWall(Me, (18, 20), (22, 20), "WALL", known)));

        // Seen, it stays known out of sight, and as it was when it goes.
        Look(world, 20, 20, 3);
        Step(world, known, 30);
        Assert.Equal("site blocked", Site(world, House, 20, 20, known));
        Assert.True(world.SiteCellBlocked(House, 20, 20, known));
        world.ScriptRemoveUnit(house.Id);
        Step(world, known, 10);
        Assert.Null(Site(world, House, 20, 20, null));
        Assert.Equal("site blocked", Site(world, House, 20, 20, known));
        Assert.Equal("..X..", Line(world.PlanWall(Me, (18, 20), (22, 20), "WALL", known)));

        Look(world, 20, 20, 3);
        Step(world, known, 10);
        Assert.Null(Site(world, House, 20, 20, known));
        Assert.Equal(0, known.BuildingCount);
    }

    [Fact]
    public void Land_never_explored_takes_nothing()
    {
        var world = World(heights: true);
        var known = new SiteKnowledge();
        Look(world, 20, 20, 6);
        Step(world, known, 10);
        Assert.Null(Site(world, Hall, 8, 8, null));
        Assert.Equal("unexplored", Site(world, Hall, 8, 8, known));
        Assert.True(world.SiteCellBlocked(Hall, 8, 8, known));
        Assert.Equal("unexplored", Site(world, Hall, 26, 20, known)); // its second column lies in the mist
        Assert.Null(Site(world, Hall, 20, 20, known));
        Assert.Equal("site blocked", world.SiteProblem(House, [(-1, 4)], known: known)); // off the map is no land

        Assert.Equal("unexplored", world.PlanWall(Me, (4, 8), (8, 8), "WALL", known).Problem);
        Assert.Equal("...XX", Line(world.PlanWall(Me, (24, 20), (28, 20), "WALL", known)));
        Assert.Null(world.PlanWall(Me, (24, 20), (28, 20), "WALL", known).Problem);
        Assert.Equal("unexplored", world.PlanFlatten(Me, (8, 8), (10, 10), known).Problem);
        Assert.Equal("unexplored", world.PlanTrench(Me, (8, 8), (12, 8), known).Problem);
        Assert.Equal("unexplored", world.PlanBridge(Me, (39, 8), (46, 8), Pieces, wide: false, known).Problem);
        Assert.Null(world.PlanBridge(Me, (39, 8), (46, 8), Pieces, wide: false).Problem);
    }

    [Fact]
    public void Rock_painted_out_of_sight_opens_a_cell_for_the_order_but_not_for_the_preview_until_it_is_seen()
    {
        var world = Cliffs(FourRock);
        var known = new SiteKnowledge();
        Look(world, 20, 20, 8);
        Step(world, known, 30);
        Assert.True(world.IsExplored(Me, 20, 20));
        Assert.False(world.IsCellVisible(Me, 20, 20));
        Assert.Equal("X", Line(world.PlanFlatten(Me, (20, 20), (20, 20)))); // four rock corners: refused, and the preview agrees
        Assert.Equal("X", Line(world.PlanFlatten(Me, (20, 20), (20, 20), known)));
        Assert.Equal("X", Line(world.PlanTrench(Me, (20, 20), (20, 20))));
        Assert.Equal("X", Line(world.PlanTrench(Me, (20, 20), (20, 20), known)));

        PaintBesideTheRock(world, known);
        Assert.Equal(".", Line(world.PlanFlatten(Me, (20, 20), (20, 20)))); // the order judges the map
        Assert.Equal(".", Line(world.PlanTrench(Me, (20, 20), (20, 20))));
        Assert.Equal("X", Line(world.PlanFlatten(Me, (20, 20), (20, 20), known))); // the preview tells nothing of it
        Assert.Equal("X", Line(world.PlanTrench(Me, (20, 20), (20, 20), known)));

        Look(world, 20, 20, 3);
        Step(world, known, 10);
        Assert.True(world.IsCellVisible(Me, 20, 20));
        Assert.Equal(".", Line(world.PlanFlatten(Me, (20, 20), (20, 20), known)));
        Assert.Equal(".", Line(world.PlanTrench(Me, (20, 20), (20, 20), known)));
    }

    [Fact]
    public void Exploring_a_cell_without_seeing_it_leaves_the_rock_remembered_at_the_vertices_it_shares()
    {
        var world = Cliffs(FourRock);
        var known = new SiteKnowledge();
        Look(world, 20, 20, 0);
        Step(world, known, 30);
        Assert.True(world.IsExplored(Me, 20, 20));
        Assert.False(world.IsExplored(Me, 21, 20)); // the cell the site goes up on, still in the mist

        PaintBesideTheRock(world, known);
        world.PlaceArtefact("NEASHOWMAP0", 2, 2, stats: new ArtefactStats(ArtefactEffects.ShowMap, 0, -1));
        world.SpawnUnit("TANK", Me, FixVec2.CellCenter(2, 2), stats: Tank);
        Step(world, known, 2 * SimWorld.ArtefactCheckInterval);
        Assert.True(world.IsExplored(Me, 21, 20));
        Assert.False(world.IsCellVisible(Me, 20, 20) || world.IsCellVisible(Me, 21, 20)); // the trigger: explored, not seen
        Assert.Equal(".", Line(world.PlanFlatten(Me, (20, 20), (20, 20))));
        Assert.Equal("X", Line(world.PlanFlatten(Me, (20, 20), (20, 20), known)));
    }

    [Fact]
    public void A_vertex_painted_out_of_sight_keeps_the_water_check_it_had_as_rock_in_the_preview()
    {
        // Cell (30, 20) levels to 1050; its vertex (31, 20) is dry, 1200 high, with water at 1150: above the level, so levelling would
        // sink it under. As rock it does not move and is not checked. The vertices (31..32, 19..20) lie at 1200 too, so that the
        // building put down on cell (31, 19) paints them and moves none.
        var world = Cliffs((x, y) => (x, y) == (31, 20), (ground, levels) =>
        {
            foreach (var (x, y) in new[] { (31, 20), (31, 19), (32, 19), (32, 20) })
                ground[y * (Size + 1) + x] = 1200;
            levels[20 * (Size + 1) + 31] = 1150;
        });
        var known = new SiteKnowledge();
        Look(world, 30, 20, 8);
        Step(world, known, 30);
        Assert.False(world.IsCellVisible(Me, 30, 20));
        Assert.Equal(".", Line(world.PlanFlatten(Me, (30, 20), (30, 20))));
        Assert.Equal(".", Line(world.PlanFlatten(Me, (30, 20), (30, 20), known)));

        // A building put down out of sight and gone again: its paint stays, nothing holds the vertices.
        var house = world.SpawnStructure("HOUSE", Enemy, (31, 19), 0, House, [(31, 19)]);
        Assert.NotNull(world.LevelBuildingGround(house));
        world.ScriptRemoveUnit(house.Id);
        Step(world, known, 5);
        Assert.Equal(TerrainHeights.MaterialDug, world.Heights!.MaterialAt(31, 20)); // the trigger
        Assert.Empty(world.Heights.Changes);
        Assert.Equal("X", Line(world.PlanFlatten(Me, (30, 20), (30, 20)))); // now the vertex would sink
        Assert.Equal(".", Line(world.PlanFlatten(Me, (30, 20), (30, 20), known)));

        Look(world, 30, 20, 3);
        Step(world, known, 10);
        Assert.Equal("X", Line(world.PlanFlatten(Me, (30, 20), (30, 20), known)));
    }

    [Fact]
    public void A_copy_started_after_the_paint_or_over_a_loaded_game_takes_the_ground_as_the_map_has_it_then()
    {
        var world = Cliffs(FourRock);
        var first = new SiteKnowledge();
        Look(world, 20, 20, 8);
        Step(world, first, 30);

        // A copy started over ground explored before and out of sight now: the rock that is there is known at once.
        var overRock = new SiteKnowledge();
        Step(world, overRock, 1);
        Assert.False(world.IsCellVisible(Me, 20, 20));
        Assert.Equal("X", Line(world.PlanFlatten(Me, (20, 20), (20, 20), overRock)));

        PaintBesideTheRock(world, first);
        Assert.Equal("X", Line(world.PlanFlatten(Me, (20, 20), (20, 20), first)));

        // Another copy of the same game, started now: explored ground, as it is at that moment.
        var later = new SiteKnowledge();
        Step(world, later, 1);
        Assert.False(world.IsCellVisible(Me, 20, 20));
        Assert.Equal(".", Line(world.PlanFlatten(Me, (20, 20), (20, 20), later)));
        Assert.Equal(".", Line(world.PlanTrench(Me, (20, 20), (20, 20), later)));

        // The game saved and loaded: the copy that followed the old world follows the new one from what the player has explored.
        var loaded = Cliffs(FourRock);
        loaded.ApplySnapshot(world.CaptureSnapshot());
        Look(loaded, 20, 20, 8);
        Step(loaded, first, 30);
        Assert.False(loaded.IsCellVisible(Me, 20, 20));
        Assert.Equal(TerrainHeights.MaterialDug, loaded.Heights!.MaterialAt(21, 20));
        Assert.Equal(".", Line(loaded.PlanFlatten(Me, (20, 20), (20, 20))));
        Assert.Equal(".", Line(loaded.PlanFlatten(Me, (20, 20), (20, 20), first)));
    }

    [Fact]
    public void A_copy_starts_over_when_the_world_gets_other_terrain()
    {
        var world = Cliffs(FourRock);
        var known = new SiteKnowledge();
        Look(world, 20, 20, 8);
        Step(world, known, 30);
        Assert.Equal("X", Line(world.PlanFlatten(Me, (20, 20), (20, 20), known)));

        world.Heights = Cliffs((_, _) => false).Heights; // a map without rock
        Step(world, known, 1);
        Assert.Equal(".", Line(world.PlanFlatten(Me, (20, 20), (20, 20))));
        Assert.Equal(".", Line(world.PlanFlatten(Me, (20, 20), (20, 20), known)));
    }

    [Fact]
    public void A_bridge_end_is_judged_by_the_land_beyond_it_only_as_far_as_that_is_explored()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 42, 20, 4);
        Step(world, known, 10);
        Assert.True(world.IsExplored(Me, 46, 20) && world.IsExplored(Me, 38, 20)); // both ends and the cell beyond the west one
        Assert.False(world.IsExplored(Me, 47, 20)); // the cell beyond the east end lies in the mist

        // Open or closed beyond, the preview says the same word: the mist tells nothing. The order judges the map.
        Assert.Equal("unexplored", world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false, known).Problem);
        Assert.Null(world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false).Problem);
        world.Nav.SetTerrainCost(47, 20, NavGrid.Blocked);
        Assert.Equal("unexplored", world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false, known).Problem);
        Assert.Equal("site blocked", world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false).Problem);

        // Explored, it is judged as it is.
        Look(world, 47, 20, 3);
        Step(world, known, 10);
        Assert.True(world.IsExplored(Me, 47, 20));
        Assert.Equal("site blocked", world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false, known).Problem);
        world.Nav.SetTerrainCost(47, 20, NavGrid.Normal);
        Look(world, 47, 20, 3);
        Step(world, known, 10);
        Assert.True(world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false, known).CanBuild);
    }

    [Theory]
    [InlineData(950, "X")] // the vertex's water stands above the level the cell is levelled to (325): the order refuses
    [InlineData(300, ".")] // under it: both allow
    public void Levelling_next_to_unexplored_land_keeps_the_water_check_of_the_vertex_it_shares_with_the_mist(int water, string line)
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 6);
        Step(world, known, 10);
        Assert.True(world.IsExplored(Me, 26, 20)); // the cell to level lies in sight, the cell beside it in the mist
        Assert.False(world.IsExplored(Me, 27, 20));

        // Corners of cell (26, 20): the shared vertex (27, 20) is high with water standing below its ground, the others low: the cell levels to 325.
        var ground = new int[(Size + 1) * (Size + 1)];
        var levels = new int[ground.Length];
        Array.Fill(ground, 100);
        ground[20 * (Size + 1) + 27] = 1000;
        levels[20 * (Size + 1) + 27] = water;
        world.Heights = new TerrainHeights(Size + 1, Size + 1, ground, levels);

        var order = world.PlanFlatten(Me, (26, 20), (26, 20));
        var preview = world.PlanFlatten(Me, (26, 20), (26, 20), known);
        Assert.Equal(line, Line(order));
        Assert.Equal(line, Line(preview));
        Assert.Equal(order.Problem, preview.Problem);
    }

    [Fact]
    public void A_unit_counts_only_while_the_player_sees_it()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 5);
        Step(world, known, 30);
        world.SpawnUnit("TANK", Enemy, FixVec2.CellCenter(20, 20), stats: Tank);
        Step(world, known, 2);
        Assert.Equal("site blocked", Site(world, House, 20, 20, null));
        Assert.Null(Site(world, House, 20, 20, known));
        Look(world, 20, 20, 5);
        Step(world, known, 8);
        Assert.Equal("site blocked", Site(world, House, 20, 20, known));
        Step(world, known, 30);
        Assert.Null(Site(world, House, 20, 20, known)); // out of sight again: units are not remembered
    }

    [Fact]
    public void Walls_bridges_beams_and_a_buildings_access_stay_as_last_seen()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 30, 24, 40);
        Step(world, known, 30);

        world.Issue(new BuildWallCommand(Enemy, [], (10, 10), (12, 10), "WALL"));
        world.Issue(new BuildWallCommand(Enemy, [], (10, 14), (14, 14), "TOWER"));
        Bridge(world);
        var zone = world.SpawnStructure("ZONE", Enemy, (20, 30), 0, Zone);
        Step(world, known, 400);
        Assert.Contains(world.LaserLinks, l => l.Active);
        Assert.True(world.Nav.IsDeck(42, 20));

        Assert.Equal("XXX", Line(world.PlanWall(Me, (10, 10), (12, 10), "WALL")));
        Assert.Equal("...", Line(world.PlanWall(Me, (10, 10), (12, 10), "WALL", known)));
        Assert.Equal("site blocked", Site(world, House, 12, 14, null)); // under the beam
        Assert.Null(Site(world, House, 12, 14, known));
        Assert.Equal("site blocked", world.PlanBridge(Me, (42, 16), (42, 24), Pieces, wide: false).Problem);
        Assert.True(world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false, known).CanBuild);
        Assert.Equal("keep a building's access clear", Site(world, House, 21, 30, null));
        Assert.Null(Site(world, House, 21, 30, known));

        // One look at it all, then everything is torn down out of sight: the previews keep what was seen.
        Look(world, 30, 24, 40);
        Step(world, known, 30);
        foreach (var unit in world.Units.Where(u => u.Owner == Enemy).ToList())
            world.ScriptKillUnit(unit.Id);
        Step(world, known, 10);
        Assert.Empty(world.Units);
        Assert.False(world.Nav.IsDeck(42, 20));
        Assert.Null(Site(world, House, 12, 14, null));
        Assert.Equal("XXX", Line(world.PlanWall(Me, (10, 10), (12, 10), "WALL", known)));
        Assert.Equal("site blocked", Site(world, House, 12, 14, known));
        Assert.Equal("site blocked", world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false, known).Problem);
        Assert.Equal("keep a building's access clear", Site(world, House, zone.Position.Cell.X + 1, 30, known));

        Look(world, 30, 24, 40);
        Step(world, known, 10);
        AssertAsTheMap(world, known);
        Assert.Equal(0, known.BuildingCount);
    }

    [Fact]
    public void A_wall_joins_only_the_walls_the_player_knows_of()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 12, 10, 8);
        Step(world, known, 30);
        world.SetMoney(Enemy, 10_000);
        world.Issue(new BuildWallCommand(Enemy, [], (10, 10), (12, 10), "WALL"));
        Step(world, known, 100);
        Assert.True(world.WallStandsAt(12, 10, "WALL", null));
        Assert.False(world.WallStandsAt(12, 10, "TOWER", null));
        Assert.False(world.WallStandsAt(12, 10, "WALL", known));
        Look(world, 12, 10, 8);
        Step(world, known, 30);
        Assert.True(world.WallStandsAt(12, 10, "WALL", known));
        Assert.False(world.WallStandsAt(12, 10, "TOWER", known));
        foreach (var unit in world.Units.ToList())
            world.ScriptKillUnit(unit.Id);
        Step(world, known, 10);
        Assert.False(world.WallStandsAt(12, 10, "WALL", null));
        Assert.True(world.WallStandsAt(12, 10, "WALL", known));
    }

    [Fact]
    public void A_building_under_the_radar_goes_at_once_when_it_is_destroyed()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 24, 24, 48);
        Step(world, known, 30);
        world.SpawnUnit("RADAR", Me, FixVec2.CellCenter(10, 20), stats: Radar);
        var house = world.SpawnStructure("HOUSE", Enemy, (20, 20), 0, House, [(20, 20)]);
        Step(world, known, 40);
        Assert.False(world.IsCellVisible(Me, 20, 20));
        Assert.True(world.IsVisibleTo(Me, house));
        Assert.Equal("site blocked", Site(world, House, 20, 20, known));
        world.ScriptRemoveUnit(house.Id);
        Step(world, known, 1);
        Assert.Null(Site(world, House, 20, 20, known)); // its model is gone from the screen as well
    }

    [Fact]
    public void A_trench_only_ordered_counts_when_the_order_is_the_players_own()
    {
        var world = World(heights: true);
        var known = new SiteKnowledge();
        Look(world, 24, 24, 48);
        Step(world, known, 30);
        world.SpawnUnit("BUILDER", Me, FixVec2.CellCenter(4, 4), stats: Builder);
        var enemy = world.SpawnUnit("BUILDER", Enemy, FixVec2.CellCenter(4, 40), stats: Builder);
        world.Issue(new DigTrenchCommand(Me, [world.Units[0].Id], (25, 10), (28, 10)));
        world.Issue(new DigTrenchCommand(Enemy, [enemy.Id], (25, 34), (28, 34)));
        Step(world, known, 2);
        Assert.Equal("XXXX", Line(world.PlanTrench(Me, (25, 10), (28, 10), known)));
        Assert.Equal("XXXX", Line(world.PlanTrench(Me, (25, 34), (28, 34))));
        Assert.Equal("....", Line(world.PlanTrench(Me, (25, 34), (28, 34), known)));

        // The own order dropped out of sight gives its cells back.
        world.Issue(new StopCommand(Me, [world.Units[0].Id]));
        Step(world, known, 3);
        Assert.Equal("....", Line(world.PlanTrench(Me, (25, 10), (28, 10))));
        Assert.Equal("....", Line(world.PlanTrench(Me, (25, 10), (28, 10), known)));
    }

    [Fact]
    public void Below_a_tunnel_entrance_the_player_knows_only_what_it_saw()
    {
        var world = World();
        world.SetUnderground(new NavGrid(Size, Size));
        var known = new SiteKnowledge();
        Look(world, 24, 24, 48);
        Step(world, known, 30);
        var below = world.SpawnStructure("HOUSE", Enemy, (20, 20), 0, House, [(20, 20)], layer: SimWorld.UndergroundLayer);
        Step(world, known, 10);
        Assert.NotNull(Site(world, Entrance, 20, 20, null));
        Assert.Null(Site(world, Entrance, 20, 20, known));
        world.ScriptShowArea(1 << Me, 20, 20, 3, 10, SimWorld.UndergroundLayer);
        Step(world, known, 30);
        Assert.Equal(Site(world, Entrance, 20, 20, null), Site(world, Entrance, 20, 20, known));
        world.ScriptRemoveUnit(below.Id);
        Step(world, known, 10);
        Assert.Null(Site(world, Entrance, 20, 20, null));
        Assert.NotNull(Site(world, Entrance, 20, 20, known));
    }

    [Fact]
    public void A_building_that_changes_hands_is_known_once()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 24, 200);
        var hall = world.SpawnStructure("HALL", Enemy, (20, 20), 0, Hall);
        Step(world, known, 10);
        Assert.Equal(1, known.BuildingCount);
        world.ScriptRemoveUnit(hall.Id);
        world.SpawnStructure("HALL", 3, (20, 20), 0, Hall);
        Step(world, known, 10);
        Assert.Equal(1, known.BuildingCount);
        AssertAsTheMap(world, known, explored: false);
    }

    [Fact]
    public void A_building_rebuilt_in_its_place_is_known_once_whatever_reveals_it()
    {
        // The old one destroyed out of sight, the new one found by the radar: the old one is never in sight, but the screen forgets it
        // (SimulationView.ForgetReplaced).
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 8, 20);
        var hall = world.SpawnStructure("HALL", Enemy, (20, 20), 0, Hall);
        Step(world, known, 10);
        Assert.Equal(1, known.BuildingCount);
        Step(world, known, 30);
        Assert.False(world.IsCellVisible(Me, 20, 20));
        world.ScriptRemoveUnit(hall.Id);
        var rebuilt = world.SpawnStructure("HALL", Enemy, (20, 20), 0, Hall);
        world.SpawnUnit("RADAR", Me, FixVec2.CellCenter(10, 20), stats: Radar);
        Step(world, known, 40);
        Assert.True(world.IsVisibleTo(Me, rebuilt));
        Assert.False(world.IsCellVisible(Me, 20, 20));
        Assert.Equal(1, known.BuildingCount);

        // A hand-over to the player out of sight: its own copy is seen at once, the old one (still the enemy's) never.
        var other = new SiteKnowledge();
        var lost = World();
        Look(lost, 20, 20, 8, 20);
        var given = lost.SpawnStructure("HALL", Enemy, (20, 20), 0, Hall);
        Step(lost, other, 10);
        Step(lost, other, 30);
        Assert.Equal(1, other.BuildingCount);
        Assert.False(lost.IsCellVisible(Me, 20, 20));
        Assert.NotNull(lost.ScriptTransferUnit(given.Id, Me));
        Step(lost, other, 1);
        Assert.Equal(1, other.BuildingCount);
        Assert.Equal("site blocked", Site(lost, House, 20, 20, other));
    }

    [Fact]
    public void A_dock_into_water_never_explored_needs_open_water()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 36, 20, 4);
        Step(world, known, 10);
        Assert.True(world.IsExplored(Me, 40, 21));
        Assert.False(world.IsExplored(Me, 41, 20)); // the open water the map has past the dock lies in the mist
        Assert.Null(Site(world, Shipyard, 39, 20, null));
        Assert.Equal("shipyard needs open water", Site(world, Shipyard, 39, 20, known));

        Look(world, 40, 20, 6);
        Step(world, known, 10);
        Assert.Null(Site(world, Shipyard, 39, 20, known));
    }

    [Fact]
    public void A_service_cell_on_land_never_explored_blocks_the_site()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 5);
        Step(world, known, 10);
        Assert.True(world.IsExplored(Me, 25, 20));
        Assert.False(world.IsExplored(Me, 26, 20)); // the factory's exit, where the map has open ground
        Assert.Null(Site(world, Factory, 24, 19, null));
        Assert.Equal("exit blocked", Site(world, Factory, 24, 19, known));
        Look(world, 26, 20, 5);
        Step(world, known, 10);
        Assert.Null(Site(world, Factory, 24, 19, known));
    }

    [Fact]
    public void The_open_ground_round_a_door_counts_only_where_it_is_explored()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 2);
        Step(world, known, 10);
        Assert.Null(Site(world, Factory, 19, 20, null));
        Assert.Equal("exit blocked", Site(world, Factory, 19, 20, known)); // the door's cell is known, the ground it opens onto is not
        Look(world, 20, 20, 8);
        Step(world, known, 10);
        Assert.Null(Site(world, Factory, 19, 20, known));
    }

    [Fact]
    public void Land_explored_out_of_sight_takes_the_ground_it_has_then()
    {
        // A map revealed (the ShowMap artefact) explores cells nobody sees: the copy opens them at once, not when they come in sight.
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 4, 400);
        Step(world, known, 10);
        Assert.Equal("unexplored", Site(world, Shipyard, 39, 20, known));
        world.PlaceArtefact("NEASHOWMAP0", 20, 20, stats: new ArtefactStats(ArtefactEffects.ShowMap, 0, -1));
        world.SpawnUnit("TANK", Me, FixVec2.CellCenter(20, 20), stats: Tank);
        Step(world, known, 2 * SimWorld.ArtefactCheckInterval);
        Assert.True(world.IsExplored(Me, 41, 20));
        Assert.False(world.IsCellVisible(Me, 41, 20));
        Assert.Null(Site(world, Shipyard, 39, 20, null));
        Assert.Null(Site(world, Shipyard, 39, 20, known));
    }

    [Fact]
    public void Land_explored_out_of_sight_takes_no_bridge_deck_put_there_since()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 4);
        Step(world, known, 10);
        Bridge(world);
        Step(world, known, 400);
        Assert.True(world.Nav.IsDeck(42, 20)); // the trigger: a deck on land the player has not explored
        Assert.False(world.IsExplored(Me, 42, 20));
        Assert.False(world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false).CanBuild); // the order's rule: bridged already

        world.PlaceArtefact("NEASHOWMAP0", 20, 20, stats: new ArtefactStats(ArtefactEffects.ShowMap, 0, -1));
        world.SpawnUnit("TANK", Me, FixVec2.CellCenter(20, 20), stats: Tank);
        Step(world, known, 2 * SimWorld.ArtefactCheckInterval);
        Assert.True(world.IsExplored(Me, 42, 20));
        Assert.False(world.IsCellVisible(Me, 42, 20));
        Assert.True(world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false, known).CanBuild); // the copy has the river, not the deck

        Look(world, 42, 20, 6);
        Step(world, known, 10);
        Assert.False(world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false, known).CanBuild); // seen, the deck counts
    }

    [Fact]
    public void Land_explored_out_of_sight_takes_no_trench_dug_there_since()
    {
        var world = World(heights: true);
        var known = new SiteKnowledge();
        Look(world, 20, 20, 4);
        Step(world, known, 10);
        var enemy = world.SpawnUnit("BUILDER", Enemy, FixVec2.CellCenter(4, 40), stats: Builder);
        world.Issue(new DigTrenchCommand(Enemy, [enemy.Id], (25, 34), (28, 34)));
        for (var i = 0; i < 4000 && (i == 0 || world.TerraformJobs.Any(job => job.Kind == WorksKind.Trench)); i++)
            Step(world, known, 1);
        Assert.DoesNotContain(world.TerraformJobs, job => job.Kind == WorksKind.Trench); // dug, not only ordered
        Assert.True(world.Heights![26, 34] < 1000);
        Assert.False(world.IsExplored(Me, 26, 34));
        Assert.Equal("XXXX", Line(world.PlanTrench(Me, (25, 34), (28, 34)))); // the order's rule

        world.PlaceArtefact("NEASHOWMAP0", 20, 20, stats: new ArtefactStats(ArtefactEffects.ShowMap, 0, -1));
        world.SpawnUnit("TANK", Me, FixVec2.CellCenter(20, 20), stats: Tank);
        Step(world, known, 2 * SimWorld.ArtefactCheckInterval);
        Assert.True(world.IsExplored(Me, 26, 34));
        Assert.False(world.IsCellVisible(Me, 26, 34));
        Assert.Equal("....", Line(world.PlanTrench(Me, (25, 34), (28, 34), known)));

        Look(world, 26, 34, 6);
        Step(world, known, 10);
        Assert.Equal("XXXX", Line(world.PlanTrench(Me, (25, 34), (28, 34), known))); // seen, the trench counts
    }

    // The two tests below start the copy over ground explored earlier and out of sight now, as after a load or a switch of player
    // (the copy is not saved): nobody follows while the world steps, so the look is over when the copy starts.
    [Fact]
    public void A_trench_dug_out_of_sight_on_land_explored_before_the_copy_began_is_not_known()
    {
        var world = World(heights: true);
        Look(world, 26, 34, 6);
        for (var i = 0; i < 20; i++)
            world.Step();
        var enemy = world.SpawnUnit("BUILDER", Enemy, FixVec2.CellCenter(4, 40), stats: Builder);
        world.Issue(new DigTrenchCommand(Enemy, [enemy.Id], (25, 34), (28, 34)));
        for (var i = 0; i < 4000 && (i == 0 || world.TerraformJobs.Any(job => job.Kind == WorksKind.Trench)); i++)
            world.Step();
        Assert.DoesNotContain(world.TerraformJobs, job => job.Kind == WorksKind.Trench); // dug, not only ordered
        Assert.True(world.Heights![26, 34] < 1000);
        Assert.True(world.IsExplored(Me, 26, 34)); // the trigger: explored before the copy began, and
        Assert.False(world.IsCellVisible(Me, 26, 34)); // out of sight when it does
        Assert.Equal("XXXX", Line(world.PlanTrench(Me, (25, 34), (28, 34)))); // the order's rule

        var known = new SiteKnowledge();
        known.Follow(world, Me);
        Assert.Equal("....", Line(world.PlanTrench(Me, (25, 34), (28, 34), known)));

        Look(world, 26, 34, 6);
        Step(world, known, 10);
        Assert.Equal("XXXX", Line(world.PlanTrench(Me, (25, 34), (28, 34), known))); // seen, the trench counts
    }

    [Fact]
    public void A_bridge_deck_laid_out_of_sight_on_land_explored_before_the_copy_began_is_not_known()
    {
        var world = World();
        Look(world, 42, 20, 6);
        for (var i = 0; i < 20; i++)
            world.Step();
        Bridge(world);
        for (var i = 0; i < 400; i++)
            world.Step();
        Assert.True(world.Nav.IsDeck(42, 20)); // the trigger: a deck on explored land out of sight
        Assert.True(world.IsExplored(Me, 42, 20));
        Assert.False(world.IsCellVisible(Me, 42, 20));
        Assert.False(world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false).CanBuild); // the order's rule: bridged already

        var known = new SiteKnowledge();
        known.Follow(world, Me);
        Assert.True(world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false, known).CanBuild); // the copy has the river, not the deck

        Look(world, 42, 20, 6);
        Step(world, known, 10);
        Assert.False(world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false, known).CanBuild); // seen, the deck counts
    }

    [Fact]
    public void A_dry_cell_under_a_deck_revealed_out_of_sight_has_the_cost_of_its_live_heights()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 4);
        Step(world, known, 10);
        Bridge(world);
        Step(world, known, 400);
        Assert.True(world.Nav.IsDeck(39, 20)); // the end pieces stand on dry land: the decks were laid over the normal cost
        Assert.True(world.Nav.IsDeck(46, 20));
        Assert.Equal(NavGrid.Normal, world.Nav.TerrainCost(39, 20));
        // The ground under the end piece at 39 has moved since the deck was laid (levelling beside it moves the shared vertices;
        // here the heights are set as they come out): too steep for ground units. The one at 46 stands on flat ground.
        var heights = new int[(Size + 1) * (Size + 1)];
        Array.Fill(heights, 1000);
        heights[21 * (Size + 1) + 39] = heights[21 * (Size + 1) + 40] = 600;
        world.Heights = new TerrainHeights(Size + 1, Size + 1, heights);
        TerrainBake.Bake(world.Heights, world.Nav); // the ground under a deck is baked with the rest
        Assert.Equal(NavGrid.Blocked, world.Nav.GroundCostAt(39, 20));
        Assert.Equal(NavGrid.Normal, world.Nav.GroundCostAt(46, 20));
        Assert.False(world.IsExplored(Me, 39, 20));

        world.PlaceArtefact("NEASHOWMAP0", 20, 20, stats: new ArtefactStats(ArtefactEffects.ShowMap, 0, -1));
        world.SpawnUnit("TANK", Me, FixVec2.CellCenter(20, 20), stats: Tank);
        Step(world, known, 2 * SimWorld.ArtefactCheckInterval);
        Assert.True(world.IsExplored(Me, 39, 20));
        Assert.False(world.IsCellVisible(Me, 39, 20));
        // The cell alone (SiteProblem would refuse it by the live heights' slope as well, whatever the copy's cost): as a cell without the
        // deck and with these heights, not at the cost stored when the deck was laid.
        Assert.True(world.SiteCellBlocked(House, 39, 20, known));
        Assert.False(world.SiteCellBlocked(House, 46, 20, known)); // the control: flat ground under the other end piece, its deck not known either
    }

    /// <summary>A power plant of the owner on the cells (x, y) to (x + 1, y + 1), taking add-ons of LC's kind.</summary>
    private static Unit PlantOf(SimWorld world, int owner, int x, int y) => world.SpawnStructure("PLANT", owner, (x, y), 0, Plant);

    [Fact]
    public void An_add_on_counts_for_its_master_only_when_the_player_has_seen_it()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 8);
        Step(world, known, 30);
        var plant = PlantOf(world, Enemy, 20, 20);
        var cell = world.SpawnStructure("LCCELL", Enemy, (22, 20), 0, LcCell);
        Assert.True(world.AttachAddOn(cell.Id, plant.Id));
        Look(world, 20, 20, 1, 200);
        Step(world, known, 5);
        Assert.True(world.IsVisibleTo(Me, plant));
        Assert.False(world.IsVisibleTo(Me, cell)); // the trigger: the add-on stands, out of sight
        var site = new List<(int X, int Y)> { (23, 20) };
        Assert.Null(world.AddOnSiteProblem(plant, House, site, 0, (23, 20))); // the map: it touches the add-on
        Assert.Equal("add-on must touch its building", world.AddOnSiteProblem(plant, House, site, 0, (23, 20), known));

        Look(world, 22, 20, 1, 200);
        Step(world, known, 5);
        Assert.True(world.IsVisibleTo(Me, cell));
        Assert.Null(world.AddOnSiteProblem(plant, House, site, 0, (23, 20), known));
    }

    [Fact]
    public void Only_the_players_own_add_on_orders_count_for_a_master()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 8);
        Look(world, 10, 10, 8);
        Step(world, known, 30);
        var plant = PlantOf(world, Enemy, 20, 20);
        var mine = PlantOf(world, Me, 10, 10);
        world.Issue(new AddOnCommand(Enemy, plant.Id, 22, 20, 0));
        world.Issue(new AddOnCommand(Me, mine.Id, 12, 10, 0));
        Look(world, 20, 20, 1, 200);
        Step(world, known, 5);
        Assert.Equal(1, world.PendingAddOns(plant.Id)); // the trigger: both are on order
        Assert.Equal(1, world.PendingAddOns(mine.Id));
        Assert.True(world.IsVisibleTo(Me, plant));
        Assert.Equal("site blocked", world.AddOnSiteProblem(plant, House, [(22, 20)], 0, (22, 20))); // the map: the cell is taken
        Assert.Null(world.AddOnSiteProblem(plant, House, [(22, 20)], 0, (22, 20), known)); // the other player's queue is unseen
        Assert.Equal("site blocked", world.AddOnSiteProblem(mine, House, [(12, 10)], 0, (12, 10), known));
    }

    [Fact]
    public void Only_the_players_own_add_on_on_its_way_down_counts_for_a_master()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 8);
        Step(world, known, 30);
        var plant = PlantOf(world, Enemy, 20, 20);
        world.SetMoney(Enemy, 5000);
        world.Issue(new AddOnCommand(Enemy, plant.Id, 22, 20, 0));
        Look(world, 20, 20, 1, 1000);
        for (var i = 0; i < 300 && !world.DeliveryFlights.Any(f => f.BuildingId != 0); i++)
            Step(world, known, 1);
        var flight = Assert.Single(world.DeliveryFlights);
        Assert.NotEqual(0, flight.BuildingId); // the trigger: an add-on of the enemy is on its way down
        Assert.Equal(1, world.PendingAddOns(plant.Id));
        Assert.False(world.IsVisibleTo(Me, world.Find(flight.BuildingId)!));
        Assert.Equal("site blocked", world.AddOnSiteProblem(plant, House, [(22, 20)], 0, (22, 20)));
        Assert.Null(world.AddOnSiteProblem(plant, House, [(22, 20)], 0, (22, 20), known));
    }

    [Fact]
    public void A_building_seen_for_a_few_ticks_is_known_only_to_a_copy_followed_every_tick()
    {
        // The contract GameHud.OnViewStepped relies on: a hidden campaign world's copy follows each tick (its frames do not run), as the
        // screen remembers per tick (SimulationView.RememberTick); one followed only afterwards never learns what was in sight between.
        var world = World();
        var everyTick = new SiteKnowledge();
        var afterwards = new SiteKnowledge();
        world.SpawnStructure("HALL", Enemy, (20, 20), 0, Hall);
        Look(world, 20, 20, 8, 10);
        Step(world, everyTick, 40);
        Assert.False(world.IsCellVisible(Me, 20, 20));
        afterwards.Follow(world, Me);
        Assert.Equal(1, everyTick.BuildingCount);
        Assert.Equal(0, afterwards.BuildingCount);
        Assert.Equal("site blocked", Site(world, House, 20, 20, everyTick));
        Assert.Null(Site(world, House, 20, 20, afterwards));
    }

    [Theory]
    [InlineData(false, "would trap units")] // an enemy tank in sight stands in the cut-off part
    [InlineData(true, "would block a factory exit")] // an enemy factory's exit lane lies in it
    public void A_site_that_cuts_off_a_pocket_is_refused_by_the_preview_when_the_way_out_lies_in_the_mist(bool factory, string problem)
    {
        // A corridor two cells wide between cliffs, closed at its west end (x 15) and open to the map at its east end. The hall at
        // (20, 20) cuts the west part (x 16..19) off from the rest. On the map that is a pocket the building makes (the part is small
        // with the hall, the corridor with it is not). In the known copy the corridor beyond x 25 is mist, which counts as closed: the
        // corridor with the hall in it looks like a small area already, and the preview must not take that for a pocket there already.
        var world = World();
        for (var x = 15; x <= 35; x++)
        {
            world.Nav.SetTerrainCost(x, 19, NavGrid.Blocked);
            world.Nav.SetTerrainCost(x, 22, NavGrid.Blocked);
        }

        world.Nav.SetTerrainCost(15, 20, NavGrid.Blocked);
        world.Nav.SetTerrainCost(15, 21, NavGrid.Blocked);
        if (factory)
            world.SpawnStructure("FACTORY", Enemy, (16, 20), 0, Factory);
        else
            world.SpawnUnit("TANK", Enemy, FixVec2.CellCenter(17, 20), stats: Tank);
        var known = new SiteKnowledge();
        Look(world, 20, 20, 5, 400);
        Step(world, known, 10);

        // The trigger: the pocket and the hall's cells are explored and seen, the corridor's way out lies in the mist, and the
        // corridor is one open area on the map (the hall removed), so that nothing is a pocket there already.
        var footprint = SimWorld.FootprintOf(Hall, (20, 20), 0);
        Assert.Equal([(20, 20), (21, 20), (20, 21), (21, 21)], footprint.OrderBy(c => c.Y).ThenBy(c => c.X));
        foreach (var (x, y) in footprint.Concat([(16, 20), (19, 20), (16, 21), (19, 21), (25, 20)]))
        {
            Assert.True(world.IsExplored(Me, x, y));
            Assert.True(world.IsCellVisible(Me, x, y));
        }

        Assert.False(world.IsExplored(Me, 26, 20));
        Assert.True(world.Nav.IsPassable(26, 20));
        Assert.True(world.AreaSize(19, 20, MovementClass.Ground) >= SimWorld.OpenAreaCells);
        if (!factory)
        {
            var tank = world.Units.Single(u => u.TypeId == "TANK");
            Assert.Equal((17, 20), tank.Position.Cell);
            Assert.True(world.IsVisibleTo(Me, tank));
        }

        // The order's own rule refuses the site, and the preview must not allow what the order refuses.
        Assert.Equal(problem, Site(world, Hall, 20, 20, null));
        Assert.Equal(problem, Site(world, Hall, 20, 20, known));

        // With the whole corridor explored the copy is the map: the same answer.
        Look(world, 28, 20, 10, 400);
        Step(world, known, 10);
        Assert.True(world.IsExplored(Me, 35, 20));
        Assert.Equal(problem, Site(world, Hall, 20, 20, null));
        Assert.Equal(problem, Site(world, Hall, 20, 20, known));
    }

    [Fact]
    public void Where_everything_is_in_sight_the_previews_give_the_orders_answers()
    {
        var random = new Random(150);
        UnitStats[] kinds = [House, Hall, Factory, Shipyard, Zone, Teleporter, Entrance];
        for (var round = 0; round < 6; round++)
        {
            var world = World(heights: round % 2 == 1);
            var known = new SiteKnowledge();
            for (var i = 0; i < 14; i++)
            {
                var stats = kinds[random.Next(kinds.Length)];
                int x = random.Next(4, 42), y = random.Next(4, 42);
                if (Site(world, stats, x, y, null) == null)
                    world.SpawnStructure("HALL", random.Next(1, 4), (x, y), 0, stats);
            }

            world.Issue(new BuildWallCommand(Enemy, [], (5, 5), (15, 5), "WALL"));
            world.Issue(new BuildWallCommand(Enemy, [], (6, 33), (16, 33), "TOWER"));
            Bridge(world);
            for (var i = 0; i < 20; i++)
                world.SpawnUnit("TANK", random.Next(1, 4), FixVec2.CellCenter(random.Next(2, 39), random.Next(2, 46)), stats: Tank);

            // Followed from the start in sight, and begun late over a world already built (a copy begun then must split what stands).
            Look(world, 24, 24, 48, 800);
            Step(world, known, 400);
            AssertAsTheMap(world, known);
            var late = new SiteKnowledge();
            late.Follow(world, Me);
            AssertAsTheMap(world, late);

            // Some of it destroyed in sight.
            foreach (var unit in world.Units.Where(_ => random.Next(3) == 0).ToList())
                world.ScriptKillUnit(unit.Id);
            world.Step();
            known.Follow(world, Me);
            AssertAsTheMap(world, known);
        }
    }

    [Fact]
    public void Following_and_asking_changes_no_state_and_allocates_nothing_while_nothing_changes()
    {
        var world = World(heights: true);
        var twin = World(heights: true);
        var plain = World(heights: true); // the same map without the orders: what the trench preview costs when no order is there
        var known = new SiteKnowledge();
        var plainKnown = new SiteKnowledge();
        foreach (var w in new[] { world, twin, plain })
        {
            w.SpawnStructure("HALL", Enemy, (20, 20), 0, Factory);
            w.SpawnUnit("TANK", Enemy, FixVec2.CellCenter(25, 25), stats: Tank);
            Look(w, 24, 24, 30, 400);
        }

        // The player's trench and levelling orders, far from their builders: both are still in progress after the loops.
        foreach (var w in new[] { world, twin })
        {
            var trencher = w.SpawnUnit("BUILDER", Me, FixVec2.CellCenter(4, 44), stats: Builder);
            var leveller = w.SpawnUnit("BUILDER", Me, FixVec2.CellCenter(4, 4), stats: Builder);
            w.Issue(new DigTrenchCommand(Me, [trencher.Id], (22, 10), (38, 10)));
            w.Issue(new FlattenCommand(Me, [leveller.Id], (10, 30), (17, 37)));
        }

        var footprint = SimWorld.FootprintOf(Factory, (28, 28), 0);
        for (var i = 0; i < 40; i++)
        {
            world.Step();
            twin.Step();
            plain.Step();
            known.Follow(world, Me);
            plainKnown.Follow(plain, Me);
            world.SiteProblem(Factory, footprint, 0, (28, 28), known);
            world.PlanWall(Me, (18, 20), (24, 20), "WALL", known);
            world.PlanTrench(Me, (22, 20), (38, 20), known);
            plain.PlanTrench(Me, (22, 20), (38, 20), plainKnown);
        }

        Assert.Equal(twin.StateHash(), world.StateHash());
        world.SiteProblem(Factory, footprint, 0, (28, 28), known);
        long allocated = 0;
        for (var i = 0; i < 40; i++)
        {
            world.Step();
            var before = GC.GetAllocatedBytesForCurrentThread();
            known.Follow(world, Me); // the tick, and every few ticks the vision, changed: the cells in sight are copied again
            world.SiteProblem(Factory, footprint, 0, (28, 28), known);
            world.SiteCellBlocked(Factory, 28, 28, known);
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
        Assert.Contains(world.TerraformJobs, job => job.Kind == WorksKind.Trench && job.Index < job.Cells.Count);
        Assert.Contains(world.TerraformJobs, job => job.Kind == WorksKind.Flatten && job.Index < job.Cells.Count);

        // The trench preview asks every cell of its line what the player knows of trenches: with the orders in progress it costs what
        // it costs without any (it builds its plan with LINQ, so only the difference says what the knowledge allocates).
        plain.Step();
        plainKnown.Follow(plain, Me);
        known.Follow(world, Me);
        long Cost(SimWorld w, SiteKnowledge k)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            w.PlanTrench(Me, (22, 20), (38, 20), k);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(Line(plain.PlanTrench(Me, (22, 20), (38, 20), plainKnown)), Line(world.PlanTrench(Me, (22, 20), (38, 20), known)));
        Assert.Equal(Cost(plain, plainKnown), Cost(world, known));
    }

    [Fact]
    public void Another_player_or_world_starts_over_and_nobody_is_followed_after_forget()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 8);
        world.SpawnStructure("HALL", Enemy, (20, 20), 0, Hall);
        Step(world, known, 30);
        Assert.Equal(1, known.BuildingCount);
        known.Follow(world, 3);
        Assert.Equal((3, 0), (known.Player, known.BuildingCount));
        Assert.Equal("unexplored", Site(world, House, 20, 20, known));
        known.Follow(world, Enemy);
        Assert.Equal(1, known.BuildingCount);
        known.Follow(World(), Enemy);
        Assert.Equal(0, known.BuildingCount);
        known.Forget();
        Assert.Equal(-1, known.Player);
        known.Follow(world, 99);
        Assert.Equal(-1, known.Player);
    }

    // ---------------------------------------------------------------- the open corners of buildings

    private const byte NorthWest = 1, NorthEast = 2, SouthEast = 4, SouthWest = 8;

    /// <summary>A single-cell building whose mesh keeps the given corners open, whatever its heading.</summary>
    private static UnitStats Post(byte corners) => new()
    {
        MaxHp = 100, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = new FootprintShape([[(0, 0)], [(0, 0)], [(0, 0)], [(0, 0)]], [[corners], [corners], [corners], [corners]]) },
    };

    /// <summary>
    /// A room of 3 × 3 cells (10..12) in cliffs. Its only way out is the diagonal step from (12, 12) to (13, 13) between the cells (13, 12) and
    /// (12, 13), where the tests put buildings: it is open only past a corner each of them keeps open (south-west, north-east). A factory at
    /// (10, 10) takes the room's west half and its door opens onto (12, 11): with the way out the room is part of an open area, without it
    /// the door is closed in ("exit blocked").
    /// </summary>
    private static SimWorld Room()
    {
        var world = World();
        for (var x = 9; x <= 13; x++)
        {
            for (var y = 9; y <= 13; y++)
            {
                if ((x == 9 || x == 13 || y == 9 || y == 13) && (x, y) is not ((13, 13) or (13, 12) or (12, 13)))
                    world.Nav.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        var others = world.StatsResolver!;
        world.StatsResolver = blueprint => blueprint switch { "POSTE" => Post(SouthWest), "POSTS" => Post(NorthEast), _ => others(blueprint) };
        return world;
    }

    private static string? Door(SimWorld world, SiteKnowledge? known) => Site(world, Factory, 10, 10, known);

    /// <summary>The room with its two corner buildings; <paramref name="wall"/>: a wall segment on the east one's cell as well, which keeps it blocked when the building goes.</summary>
    private static (SimWorld World, Unit East) Corners(bool wall = false)
    {
        var world = Room();
        var east = world.SpawnStructure("POSTE", Enemy, (13, 12), 0, Post(SouthWest));
        world.SpawnStructure("POSTS", Enemy, (12, 13), 0, Post(NorthEast));
        if (wall)
            world.SpawnStructure("WALL", Enemy, (13, 12), 0, Wall, [(13, 12)]);
        return (world, east);
    }

    public enum Begin { FromTheStart, OverABuiltWorld, AfterALoad }

    [Theory]
    [InlineData(Begin.FromTheStart)]
    [InlineData(Begin.OverABuiltWorld)]
    [InlineData(Begin.AfterALoad)]
    public void A_site_whose_only_way_out_leads_past_an_open_corner_is_judged_as_the_order_judges_it(Begin begin)
    {
        var (world, _) = Corners();
        var known = new SiteKnowledge();
        if (begin == Begin.AfterALoad)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(world.CaptureSnapshot());
            world = Room();
            world.ApplySnapshot(System.Text.Json.JsonSerializer.Deserialize<WorldSnapshot>(json)!);
            Assert.Equal(2, world.Units.Count);
        }

        if (begin == Begin.FromTheStart)
            known.Follow(world, Me);
        Look(world, 12, 12, 14, 400);
        if (begin == Begin.FromTheStart)
        {
            Step(world, known, 10);
        }
        else
        {
            for (var i = 0; i < 10; i++)
                world.Step();
            known.Follow(world, Me);
        }

        // The trigger: everything the verdict reads is explored and in sight, the two buildings are known, and their corners are on the map.
        Assert.True(world.IsCellVisible(Me, 13, 13) && world.IsCellVisible(Me, 10, 10));
        Assert.Equal(2, known.BuildingCount);
        Assert.True(world.Nav.HasOpenCorners);

        Assert.Null(Door(world, null));
        Assert.Null(Door(world, known));

        // The corners are what opens it: the same room with buildings that keep none open is refused, by the order and by the preview.
        var bare = Room();
        bare.SpawnStructure("POSTE", Enemy, (13, 12), 0, Post(0));
        bare.SpawnStructure("POSTS", Enemy, (12, 13), 0, Post(0));
        var bareKnown = new SiteKnowledge();
        Look(bare, 12, 12, 14, 400);
        Step(bare, bareKnown, 10);
        Assert.Equal("exit blocked", Door(bare, null));
        Assert.Equal("exit blocked", Door(bare, bareKnown));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_building_seen_destroyed_or_taken_away_takes_its_open_corners_from_the_known_grid(bool destroyed)
    {
        // A wall segment on the same cell keeps it blocked when the building goes, and the corners go with the building (SimWorld.ReleaseFootprint).
        var (world, east) = Corners(wall: true);
        var known = new SiteKnowledge();
        Look(world, 12, 12, 14, 400);
        Step(world, known, 10);
        Assert.Equal(3, known.BuildingCount);
        Assert.Null(Door(world, null));
        Assert.Null(Door(world, known));

        if (destroyed)
            world.ScriptKillUnit(east.Id);
        else
            world.ScriptRemoveUnit(east.Id);
        Step(world, known, 2);
        Assert.Null(world.Find(east.Id));
        Assert.True(world.Nav.IsOccupied(13, 12)); // the wall
        Assert.Equal(0, world.Nav.OpenCorners(13, 12));
        Assert.Equal(2, known.BuildingCount);
        Assert.Equal("exit blocked", Door(world, null));
        Assert.Equal("exit blocked", Door(world, known));
    }

    [Fact]
    public void A_building_destroyed_out_of_sight_keeps_the_corners_the_player_last_saw()
    {
        var (world, east) = Corners(wall: true);
        var known = new SiteKnowledge();
        Look(world, 12, 12, 14, 10);
        Step(world, known, 30);
        Assert.False(world.IsCellVisible(Me, 13, 12));
        Assert.True(world.IsExplored(Me, 13, 12));
        Assert.Equal(3, known.BuildingCount);

        world.ScriptKillUnit(east.Id);
        Step(world, known, 2);
        Assert.Equal(0, world.Nav.OpenCorners(13, 12)); // on the map the corners are gone, and so is the way out
        Assert.Equal("exit blocked", Door(world, null));
        Assert.Equal(3, known.BuildingCount);
        Assert.Null(Door(world, known)); // as last seen: nothing tells the player

        Look(world, 12, 12, 14, 400);
        Step(world, known, 10);
        Assert.Equal(2, known.BuildingCount);
        Assert.Equal("exit blocked", Door(world, known));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_open_corners_of_a_levels_own_buildings_are_known_like_its_other_ground(bool exploredLater)
    {
        // The level loader marks them on the grid with the cells of its buildings, which no unit holds (game LevelLoader).
        var world = Room();
        world.Nav.Occupy(13, 12, true);
        world.Nav.SetOpenCorners(13, 12, SouthWest);
        world.Nav.Occupy(12, 13, true);
        world.Nav.SetOpenCorners(12, 13, NorthEast);
        var known = new SiteKnowledge();
        if (exploredLater)
        {
            known.Follow(world, Me);
            Assert.False(world.IsExplored(Me, 13, 12)); // the cells are closed for the copy until they are explored
        }

        Look(world, 12, 12, 14, 400);
        if (exploredLater)
        {
            Step(world, known, 10);
        }
        else
        {
            for (var i = 0; i < 10; i++)
                world.Step();
            Assert.True(world.IsExplored(Me, 13, 12));
            known.Follow(world, Me); // started over cells already explored
        }

        Assert.Equal(0, known.BuildingCount);
        Assert.Null(Door(world, null));
        Assert.Null(Door(world, known));
    }

    [Fact]
    public void A_building_the_player_never_saw_gives_the_copy_no_corners_on_a_cell_a_levels_building_holds()
    {
        var world = Room();
        world.Nav.Occupy(13, 12, true); // a level's building without a corner open
        world.Nav.Occupy(12, 13, true);
        world.Nav.SetOpenCorners(12, 13, NorthEast);
        Look(world, 12, 12, 14, 10);
        for (var i = 0; i < 30; i++)
            world.Step();
        Assert.True(world.IsExplored(Me, 13, 12));
        Assert.False(world.IsCellVisible(Me, 13, 12));

        // The enemy has put another building on the same cell, with its corner open, out of sight.
        world.SpawnStructure("POSTE", Enemy, (13, 12), 0, Post(SouthWest));
        var known = new SiteKnowledge();
        known.Follow(world, Me);
        Assert.Equal(0, known.BuildingCount);
        Assert.Equal(SouthWest, world.Nav.OpenCorners(13, 12));
        Assert.Null(Door(world, null)); // the map: that corner opens the way
        Assert.Equal("exit blocked", Door(world, known)); // the player knows the level's building only
    }

    [Fact]
    public void A_building_left_on_a_cell_the_known_grid_shares_marks_its_own_corners_again()
    {
        // Two buildings on one cell: the one put up last has the mark (the east corner is no use), and when it goes the other's is back.
        var world = Room();
        world.SpawnStructure("POSTE", Enemy, (13, 12), 0, Post(SouthWest));
        var upper = world.SpawnStructure("POSTN", Enemy, (13, 12), 0, Post(NorthEast));
        world.SpawnStructure("POSTS", Enemy, (12, 13), 0, Post(NorthEast));
        var known = new SiteKnowledge();
        Look(world, 12, 12, 14, 400);
        Step(world, known, 10);
        Assert.Equal(3, known.BuildingCount);
        Assert.Equal(NorthEast, world.Nav.OpenCorners(13, 12));
        Assert.Equal("exit blocked", Door(world, null));
        Assert.Equal("exit blocked", Door(world, known));

        world.ScriptRemoveUnit(upper.Id);
        Step(world, known, 2);
        Assert.Equal(SouthWest, world.Nav.OpenCorners(13, 12));
        Assert.Equal(2, known.BuildingCount);
        Assert.Null(Door(world, null));
        Assert.Null(Door(world, known));
    }

    /// <summary>
    /// Whether the cells a site at (x, y) reads are all in sight: its service cells and the floods round it reach a few cells out,
    /// and a cell never explored is closed to the previews (the sight is a disc: its square's corners tell).
    /// </summary>
    private static bool InSightAround(SimWorld world, int x, int y) =>
        world.IsCellVisible(Me, x - 8, y - 8) && world.IsCellVisible(Me, x + 8, y - 8) && world.IsCellVisible(Me, x - 8, y + 8) &&
        world.IsCellVisible(Me, x + 8, y + 8);

    /// <summary>Every site and line of the map judged by the player's knowledge as by the map itself.</summary>
    private static void AssertAsTheMap(SimWorld world, SiteKnowledge known, bool explored = true)
    {
        UnitStats[] kinds = [House, Hall, Factory, Shipyard, Zone, Teleporter, Entrance];
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (!explored && !InSightAround(world, x, y))
                    continue;
                foreach (var stats in kinds)
                {
                    var footprint = SimWorld.FootprintOf(stats, (x, y), 0);
                    if (!explored && footprint.Any(c => !world.IsCellVisible(Me, c.X, c.Y)))
                        continue;
                    Assert.Equal(world.SiteProblem(stats, footprint, 0, (x, y)), world.SiteProblem(stats, footprint, 0, (x, y), known));
                    Assert.Equal(world.SiteCellBlocked(stats, x, y), world.SiteCellBlocked(stats, x, y, known));
                }

                if (!explored)
                    continue;
                Assert.Equal(Line(world.PlanWall(Me, (x, y), (x, y), "WALL")), Line(world.PlanWall(Me, (x, y), (x, y), "WALL", known)));
                Assert.Equal(Line(world.PlanBridge(Me, (x, y), (x + 3, y), Pieces, false)), Line(world.PlanBridge(Me, (x, y), (x + 3, y), Pieces, false, known)));
                Assert.Equal(Line(world.PlanFlatten(Me, (x, y), (x + 1, y + 1))), Line(world.PlanFlatten(Me, (x, y), (x + 1, y + 1), known)));
                Assert.Equal(Line(world.PlanTrench(Me, (x, y), (x + 1, y))), Line(world.PlanTrench(Me, (x, y), (x + 1, y), known)));
            }
        }
    }
}
