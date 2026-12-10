using Earth2150.Formats.Lnd;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>
/// The per-block revisions of the terrain's heights (<see cref="TerrainGrid.BlockHeightsRevision"/>), which the edge grid reads to
/// build again only the chunks whose ground changed.
/// </summary>
public class TerrainGridRevisionTests
{
    // 100 × 100 vertices: 99 × 99 cells, 4 × 4 blocks of TerrainGrid.RevisionBlock cells (the last of 3).
    private static TerrainGrid Grid(int vertices = 100) => new()
    {
        VerticesX = vertices,
        VerticesY = vertices,
        Heights = new float[vertices * vertices],
        Tiles = new ushort[(vertices - 1) * (vertices - 1)],
        TileOrientation = new byte[(vertices - 1) * (vertices - 1)],
    };

    [Fact]
    public void A_block_has_revision_0_before_any_change()
    {
        var grid = Grid();
        Assert.Equal(0, grid.HeightsRevision);
        for (var y = 0; y < grid.CellsY; y += 7)
        {
            for (var x = 0; x < grid.CellsX; x += 7)
                Assert.Equal(0, grid.BlockHeightsRevision(x, y));
        }
    }

    [Fact]
    public void A_vertex_on_a_block_seam_marks_the_blocks_of_the_cells_that_use_it_and_no_other()
    {
        var grid = Grid();
        const int seam = TerrainGrid.RevisionBlock; // vertex 32 is the west edge of cell 32 and the east edge of cell 31
        grid.MarkHeightsChanged(seam, 10, seam, 10);
        Assert.Equal(1, grid.HeightsRevision);
        Assert.Equal(1, grid.BlockHeightsRevision(0, 0)); // cell 31 (block 0) uses vertex 32 on its east edge
        Assert.Equal(1, grid.BlockHeightsRevision(seam, 0)); // cell 32 (block 1) on its west edge
        Assert.Equal(1, grid.BlockHeightsRevision(2 * seam - 1, 31));
        Assert.Equal(0, grid.BlockHeightsRevision(2 * seam, 0)); // block 2 in x: untouched
        Assert.Equal(0, grid.BlockHeightsRevision(0, seam)); // block 1 in y: untouched
        Assert.Equal(0, grid.BlockHeightsRevision(3 * seam, 3 * seam));
    }

    [Fact]
    public void A_later_change_takes_a_later_revision_in_its_own_blocks_only()
    {
        var grid = Grid();
        grid.MarkHeightsChanged(5, 5, 6, 6);
        grid.MarkHeightsChanged(70, 70, 71, 71);
        Assert.Equal(1, grid.BlockHeightsRevision(0, 0));
        Assert.Equal(2, grid.BlockHeightsRevision(70, 70));
        Assert.Equal(0, grid.BlockHeightsRevision(40, 40));
        Assert.Equal(2, grid.HeightsRevision);
    }

    [Fact]
    public void A_rectangle_past_the_map_edge_is_clamped_without_throwing()
    {
        var grid = Grid();
        grid.MarkHeightsChanged(-50, -50, -10, -10); // wholly west and north of the map: the corner block
        Assert.Equal(1, grid.BlockHeightsRevision(0, 0));
        grid.MarkHeightsChanged(90, 90, 500, 500); // runs past the east and south edges: the last blocks
        Assert.Equal(2, grid.BlockHeightsRevision(grid.CellsX - 1, grid.CellsY - 1));
        Assert.Equal(2, grid.BlockHeightsRevision(3 * TerrainGrid.RevisionBlock, 3 * TerrainGrid.RevisionBlock));
        Assert.Equal(0, grid.BlockHeightsRevision(TerrainGrid.RevisionBlock, TerrainGrid.RevisionBlock));
        Assert.Equal(2, grid.BlockHeightsRevision(10_000, 10_000)); // a cell asked past the edge reads the last block
    }

    [Fact]
    public void Marking_everything_changed_marks_every_block()
    {
        var grid = Grid();
        grid.MarkHeightsChanged(0, 0, 3, 3);
        grid.MarkHeightsChanged();
        Assert.Equal(2, grid.HeightsRevision);
        for (var y = 0; y < grid.CellsY; y += 5)
        {
            for (var x = 0; x < grid.CellsX; x += 5)
                Assert.Equal(2, grid.BlockHeightsRevision(x, y));
        }
    }
}
