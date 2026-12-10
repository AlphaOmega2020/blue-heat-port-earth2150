using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Diagonal steps past the corner of a building (issue #36): the original closes them except where the building's mesh keeps the corner
/// open (Earth2150.exe 0x547570, `docs/formats/MSH.md`). Terrain that blocks stays closed.
/// </summary>
public class OpenCornerTests
{
    private const byte NorthWest = 1, NorthEast = 2, SouthEast = 4, SouthWest = 8;

    /// <summary>Everything blocked but the two cells a diagonal step joins; the cells beside them are buildings with the given corners open.</summary>
    private static NavGrid Squeeze(byte upperLeftCorners, byte lowerRightCorners)
    {
        var nav = new NavGrid(12, 12, NavGrid.Blocked);
        nav.SetTerrainCost(5, 4, NavGrid.Normal); // P: north of the lower-right building
        nav.SetTerrainCost(4, 5, NavGrid.Normal); // Q: west of it
        nav.SetTerrainCost(4, 4, NavGrid.Normal); // the two buildings stand on open ground
        nav.SetTerrainCost(5, 5, NavGrid.Normal);
        nav.Occupy(4, 4, true);
        nav.Occupy(5, 5, true);
        nav.SetOpenCorners(4, 4, upperLeftCorners);
        nav.SetOpenCorners(5, 5, lowerRightCorners);
        return nav;
    }

    [Fact]
    public void A_diagonal_between_two_buildings_needs_both_corners_open()
    {
        // From P (5, 4) to Q (4, 5): past the south-east corner of the building at (4, 4) and the north-west corner of the one at (5, 5).
        Assert.True(Squeeze(SouthEast, NorthWest).OpenCornerDiagonal(5, 4, -1, 1, true, true));
        Assert.False(Squeeze(0, NorthWest).OpenCornerDiagonal(5, 4, -1, 1, true, true));
        Assert.False(Squeeze(SouthEast, 0).OpenCornerDiagonal(5, 4, -1, 1, true, true));
        Assert.False(Squeeze(NorthWest | NorthEast | SouthWest, NorthEast | SouthEast | SouthWest).OpenCornerDiagonal(5, 4, -1, 1, true, true)); // the wrong corners
        // The same pair seen from Q to P is the same diagonal.
        Assert.True(Squeeze(SouthEast, NorthWest).OpenCornerDiagonal(4, 5, 1, -1, true, true));
    }

    [Fact]
    public void The_pathfinder_cuts_an_open_corner_and_keeps_a_closed_one_shut()
    {
        var open = Squeeze(SouthEast, NorthWest);
        Assert.Equal([(4, 5)], new Pathfinder(open).FindPath((5, 4), (4, 5)));
        var closed = Squeeze(0, NorthWest);
        var path = new Pathfinder(closed).FindPath((5, 4), (4, 5));
        Assert.DoesNotContain((4, 5), path); // unreachable: the way past the corner is closed
        // Cells that are joined only by the open corner share a region.
        Assert.Equal(open.IsPassable(5, 4) ? new Pathfinder(open).Region(5, 4, MovementClass.Ground, out _) : 0, new Pathfinder(open).Region(4, 5, MovementClass.Ground, out _));
        Assert.NotEqual(new Pathfinder(closed).Region(5, 4, MovementClass.Ground, out _), new Pathfinder(closed).Region(4, 5, MovementClass.Ground, out _));
    }

    [Fact]
    public void Terrain_that_blocks_stays_closed_even_beside_a_building_with_an_open_corner()
    {
        var nav = new NavGrid(12, 12, NavGrid.Blocked);
        nav.SetTerrainCost(5, 4, NavGrid.Normal);
        nav.SetTerrainCost(4, 5, NavGrid.Normal);
        nav.SetTerrainCost(5, 5, NavGrid.Normal);
        nav.Occupy(5, 5, true);
        nav.SetOpenCorners(5, 5, NorthWest);
        // (4, 4) is a cliff, not a building: the port keeps that corner shut.
        Assert.False(nav.OpenCornerDiagonal(5, 4, -1, 1, true, true));
    }

    [Fact]
    public void Freeing_the_cell_clears_its_open_corners()
    {
        var nav = Squeeze(SouthEast, NorthWest);
        Assert.True(nav.HasOpenCorners);
        nav.Occupy(4, 4, false);
        nav.Occupy(5, 5, false);
        Assert.False(nav.HasOpenCorners);
        Assert.False(nav.OpenCornerDiagonal(5, 4, -1, 1, true, true));
    }

    /// <summary>A single-cell building whose mesh keeps the given corners open, whatever its heading.</summary>
    private static UnitStats Post(byte corners) => new()
    {
        MaxHp = 100, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = new FootprintShape([[(0, 0)], [(0, 0)], [(0, 0)], [(0, 0)]], [[corners], [corners], [corners], [corners]]) },
    };

    [Fact]
    public void A_building_takes_its_open_corners_with_it_while_a_laser_beam_still_blocks_its_cell()
    {
        // The original keeps no count of what blocks a cell: the ground around a building that goes away is baked again from the
        // terrain and what is left stamps itself again (Earth2150.exe 0x420860 → 0x561180 → 0x6ABD00, 0x54B730); a fence's beam
        // opens no corner (0x42CBA0). Here a diagonal beam crosses the building's cell, so the step past its north-east corner
        // does not cross the beam.
        var fencePost = new UnitStats { MaxHp = 100, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.LaserWall };
        var world = new SimWorld(new NavGrid(20, 20), seed: 1);
        var building = world.SpawnStructure("POST", 1, (10, 10), 0, Post(15));
        var a = world.SpawnStructure("FENCE", 1, (6, 6), 0, fencePost);
        var b = world.SpawnStructure("FENCE", 1, (14, 14), 0, fencePost);
        world.LinkLaserTowers(a.Id, b.Id);
        world.Step();
        Assert.True(world.LaserLinks.Single().Active);
        Assert.True(world.Nav.OpenCornerDiagonal(10, 9, 1, 1, false, true)); // past the building's north-east corner

        world.ScriptKillUnit(building.Id);
        world.Step();
        Assert.Null(world.Find(building.Id));
        Assert.True(world.LaserLinks.Single().Active);
        Assert.True(world.Nav.IsOccupied(10, 10)); // the beam still blocks the cell
        Assert.Equal(0, world.Nav.OpenCorners(10, 10));
        Assert.False(world.Nav.HasOpenCorners);
        Assert.False(world.Nav.OpenCornerDiagonal(10, 9, 1, 1, false, true));
        Assert.DoesNotContain((11, 10), new Pathfinder(world.Nav).FindPath((10, 9), (11, 10)).Take(1)); // not the step past the corner

        // Something else arriving on the cell (a wall) does not bring them back.
        world.Nav.Occupy(10, 10, true);
        Assert.False(world.Nav.OpenCornerDiagonal(10, 9, 1, 1, false, true));
    }

    [Fact]
    public void A_wall_left_on_the_cell_does_not_keep_the_corners_of_a_building_that_was_removed()
    {
        var world = new SimWorld(new NavGrid(20, 20), seed: 1);
        var building = world.SpawnStructure("POST", 1, (10, 10), 0, Post(15));
        world.Nav.Occupy(10, 10, true); // a wall segment put on the same cell
        Assert.True(world.ScriptRemoveUnit(building.Id));
        Assert.True(world.Nav.IsOccupied(10, 10));
        Assert.Equal(0, world.Nav.OpenCorners(10, 10));
        Assert.False(world.Nav.OpenCornerDiagonal(10, 11, -1, -1, false, true)); // past the south-west corner
    }

    [Fact]
    public void A_building_left_on_the_cell_marks_its_own_corners_again()
    {
        // Two buildings on one cell (a few levels place one twice): the one removed takes its corners, the one left stamps its own again.
        var world = new SimWorld(new NavGrid(20, 20), seed: 1);
        var lower = world.SpawnStructure("POST", 1, (10, 10), 0, Post(NorthWest));
        var upper = world.SpawnStructure("POST", 1, (10, 10), 0, Post(NorthWest | NorthEast | SouthEast | SouthWest));
        Assert.True(world.ScriptRemoveUnit(upper.Id));
        Assert.Equal(NorthWest, world.Nav.OpenCorners(10, 10));
        Assert.True(world.Nav.OpenCornerDiagonal(10, 9, -1, 1, false, true)); // past the north-west corner
        Assert.False(world.Nav.OpenCornerDiagonal(10, 9, 1, 1, false, true)); // the north-east one is closed again
        Assert.True(world.ScriptRemoveUnit(lower.Id));
        Assert.False(world.Nav.IsOccupied(10, 10));
        Assert.False(world.Nav.HasOpenCorners);
    }

    [Fact]
    public void A_building_left_marks_again_only_the_cells_it_shared_with_the_one_that_went()
    {
        // In a row: lower on (10, 10) and (11, 10), upper on (10, 10), gone on (11, 10). The mark upper set on (10, 10) after lower's
        // stays when gone goes away: a loaded world, which marks in the units' order, has it too.
        IReadOnlyList<(int X, int Y)> row = [(0, 0), (1, 0)];
        IReadOnlyList<byte> rowCorners = [NorthWest, NorthEast];
        var lower = new UnitStats
        {
            MaxHp = 100, Speed = Fix.Zero,
            Structure = new StructureStats { Footprint = new FootprintShape([row, row, row, row], [rowCorners, rowCorners, rowCorners, rowCorners]) },
        };
        var upper = Post(SouthWest);
        UnitStats Resolve(string id) => id == "ROW" ? lower : upper;
        var world = new SimWorld(new NavGrid(20, 20), seed: 1) { StatsResolver = Resolve };
        world.SpawnStructure("ROW", 1, (10, 10), 0, lower);
        world.SpawnStructure("POST", 1, (10, 10), 0, upper);
        var gone = world.SpawnStructure("GONE", 1, (11, 10), 0, Post(SouthEast));
        Assert.True(world.ScriptRemoveUnit(gone.Id));

        var json = System.Text.Json.JsonSerializer.Serialize(world.CaptureSnapshot());
        var loaded = new SimWorld(new NavGrid(20, 20), seed: 1) { StatsResolver = Resolve };
        loaded.ApplySnapshot(System.Text.Json.JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        foreach (var nav in new[] { world.Nav, loaded.Nav })
        {
            Assert.Equal(SouthWest, nav.OpenCorners(10, 10));
            Assert.Equal(NorthEast, nav.OpenCorners(11, 10));
        }
    }

    [Fact]
    public void A_turned_building_takes_the_corners_of_each_of_its_cells_and_a_loaded_world_has_the_same()
    {
        // Two cells, each quarter turn with its own masks; turned south (0x4000) it stands on (10, 10) and (10, 11). The beam crosses (10, 10) only.
        var shape = new FootprintShape(
            [[(0, 0), (0, -1)], [(0, 0), (1, 0)], [(0, 0), (0, 1)], [(0, 0), (-1, 0)]],
            [[0, 0], [0, NorthEast], [NorthEast, SouthWest], [0, 0]]);
        var building = new UnitStats { MaxHp = 100, Speed = Fix.Zero, Structure = new StructureStats { Footprint = shape } };
        var fencePost = new UnitStats { MaxHp = 100, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.LaserWall };
        UnitStats Resolve(string id) => id == "FENCE" ? fencePost : building;
        var a = new SimWorld(new NavGrid(20, 20), seed: 1) { StatsResolver = Resolve };
        var turned = a.SpawnStructure("HALL", 1, (10, 10), 0x4000, building);
        a.LinkLaserTowers(a.SpawnStructure("FENCE", 1, (6, 6), 0, fencePost).Id, a.SpawnStructure("FENCE", 1, (14, 14), 0, fencePost).Id);
        a.Step();
        Assert.Equal(NorthEast, a.Nav.OpenCorners(10, 10));
        Assert.Equal(SouthWest, a.Nav.OpenCorners(10, 11));

        a.ScriptKillUnit(turned.Id);
        a.Step();
        Assert.True(a.Nav.IsOccupied(10, 10)); // the beam
        Assert.False(a.Nav.IsOccupied(10, 11));
        Assert.False(a.Nav.HasOpenCorners);

        var json = System.Text.Json.JsonSerializer.Serialize(a.CaptureSnapshot());
        var b = new SimWorld(new NavGrid(20, 20), seed: 1) { StatsResolver = Resolve };
        b.ApplySnapshot(System.Text.Json.JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        a.Step();
        b.Step();
        Assert.True(b.Nav.IsOccupied(10, 10));
        Assert.False(b.Nav.HasOpenCorners);
        Assert.Equal(a.StateHash(), b.StateHash());
    }

    [Fact]
    public void A_teleporters_pad_leaves_the_building_without_the_corners_marked_on_it()
    {
        // A finished teleporter gives its pad's cell up; the mark goes with it even while something else blocks the cell.
        IReadOnlyList<(int X, int Y)> cells = [(0, 0), (1, 0), (0, 1), (1, 1)];
        IReadOnlyList<byte> corners = [15, 15, 15, 15];
        var stats = new UnitStats
        {
            MaxHp = 100, Speed = Fix.Zero,
            Structure = new StructureStats
            {
                Role = StructureRole.Teleporter, Entry = (1, 1), Exit = (2, 1),
                Footprint = new FootprintShape([cells, cells, cells, cells], [corners, corners, corners, corners]),
            },
        };
        var world = new SimWorld(new NavGrid(20, 20), seed: 1);
        var teleporter = world.SpawnStructure("TELEPORTER", 1, (10, 10), 0, stats);
        var pad = world.TeleporterPad(teleporter);
        Assert.Contains(pad, teleporter.Footprint);
        Assert.Equal(15, world.Nav.OpenCorners(pad.X, pad.Y));
        world.Nav.Occupy(pad.X, pad.Y, true); // something else on the pad
        world.Step();
        Assert.DoesNotContain(pad, teleporter.Footprint);
        Assert.True(world.Nav.IsOccupied(pad.X, pad.Y));
        Assert.Equal(0, world.Nav.OpenCorners(pad.X, pad.Y));
        Assert.Equal(15, world.Nav.OpenCorners(10, 10)); // the building's other cells keep theirs
    }

    [Fact]
    public void A_shape_hands_its_corners_to_the_cells_of_the_building_it_stands_on()
    {
        // A single-cell post whose four corners are open, as the original's towers are.
        var shape = new FootprintShape([[(0, 0)], [(0, 0)], [(0, 0)], [(0, 0)]], [[(byte)15], [(byte)15], [(byte)15], [(byte)15]]);
        var stats = new UnitStats { MaxHp = 100, Speed = Fix.Zero, Structure = new StructureStats { Footprint = shape } };
        var world = new SimWorld(new NavGrid(20, 20), seed: 1);
        world.SpawnStructure("POST", 1, (10, 10), 0, stats);
        Assert.True(world.Nav.HasOpenCorners);
        Assert.True(world.Nav.OpenCornerDiagonal(10, 9, -1, 1, false, true)); // from the cell north of the post to the one west of it: past its north-west corner
        Assert.Throws<ArgumentException>(() => new FootprintShape([[(0, 0)], [(0, 0)], [(0, 0)], [(0, 0)]], [[(byte)15, (byte)1], [(byte)15], [(byte)15], [(byte)15]]));
    }

    [Fact]
    public void A_loaded_world_keeps_the_corners_its_buildings_keep_open()
    {
        // The corners are not in the snapshot: the restored building marks them again, or a loaded game plans other ways than one
        // that went on.
        var shape = new FootprintShape([[(0, 0)], [(0, 0)], [(0, 0)], [(0, 0)]], [[(byte)15], [(byte)15], [(byte)15], [(byte)15]]);
        var stats = new UnitStats { MaxHp = 100, Speed = Fix.Zero, Structure = new StructureStats { Footprint = shape } };
        var a = new SimWorld(new NavGrid(20, 20), seed: 1) { StatsResolver = _ => stats };
        a.SpawnStructure("POST", 1, (10, 10), 0, stats);
        var json = System.Text.Json.JsonSerializer.Serialize(a.CaptureSnapshot());

        var b = new SimWorld(new NavGrid(20, 20), seed: 1) { StatsResolver = _ => stats };
        b.ApplySnapshot(System.Text.Json.JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.True(b.Nav.HasOpenCorners);
        Assert.True(b.Nav.OpenCornerDiagonal(10, 9, -1, 1, false, true));
        Assert.Equal(a.StateHash(), b.StateHash());
    }
}
