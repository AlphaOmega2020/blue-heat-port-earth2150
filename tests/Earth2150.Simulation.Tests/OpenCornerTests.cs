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
