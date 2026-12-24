namespace Earth2150.Formats.Lnd;

/// <summary>
/// Engine-neutral terrain: heights on a vertex grid (game X/Y plane, world units, Z up) and one texture tile per cell.
/// Cell (x, y) spans vertices (x..x+1, y..y+1). Row-major, y = row (south is +y).
/// </summary>
public sealed class TerrainGrid
{
    public required int VerticesX { get; init; }
    public required int VerticesY { get; init; }
    public required float[] Heights { get; init; }

    public int CellsX => VerticesX - 1;
    public int CellsY => VerticesY - 1;

    /// <summary>Tile index into the tile set (0..511) per cell.</summary>
    public required ushort[] Tiles { get; init; }

    /// <summary>Per-cell orientation bits: 0..1 quarter turns, bit 2 mirror U, bit 3 mirror V.</summary>
    public required byte[] TileOrientation { get; init; }

    /// <summary>Per-cell triangle split: 1 = along top-right/bottom-left, 0 = top-left/bottom-right. Null = choose by height.</summary>
    public byte[]? Diagonals { get; init; }

    /// <summary>Tile set number n of Terrains\TERENn.TEX.</summary>
    public int TileSet { get; init; } = 1;

    /// <summary>The width of the map's border in cells (the LND's margin), which the simulation closes; -1: none.</summary>
    public int Margin { get; init; } = -1;

    /// <summary>Single water surface height in world units for the whole map (generated maps), or null.</summary>
    public float? WaterLevel { get; init; }

    /// <summary>Per-vertex water surface height in world units (0 = none); a vertex is wet when its level is above the ground.</summary>
    public float[]? WaterLevels { get; init; }

    /// <summary>
    /// Counts the changes of the heights the presentation draws (ground levelled by builders and sites, bridge decks, the map edge's
    /// seam): <see cref="MarkHeightsChanged()"/> is called by whoever writes them, so an overlay that keeps heights compares this number.
    /// </summary>
    public int HeightsRevision { get; private set; }

    /// <summary>Cells on each side of a block whose height changes are counted on their own (<see cref="BlockHeightsRevision"/>).</summary>
    public const int RevisionBlock = 32;

    // The HeightsRevision each block of RevisionBlock² cells last changed at (row-major by block); made at the first change.
    private int[]? _blockRevisions;

    private int BlocksX => (CellsX + RevisionBlock - 1) / RevisionBlock;

    private int BlocksY => (CellsY + RevisionBlock - 1) / RevisionBlock;

    /// <summary>Every height may have changed (the map edge's seam, or a writer that does not know where).</summary>
    public void MarkHeightsChanged()
    {
        HeightsRevision++;
        if (BlocksX <= 0 || BlocksY <= 0)
            return;
        _blockRevisions ??= new int[BlocksX * BlocksY];
        Array.Fill(_blockRevisions, HeightsRevision);
    }

    /// <summary>
    /// The heights of the vertices <paramref name="x0"/>..<paramref name="x1"/> × <paramref name="y0"/>..<paramref name="y1"/> (inclusive)
    /// changed, or what the presentation draws over the cells between them (a bridge deck): the blocks of the cells that use them
    /// (one cell more on each side) take the new revision.
    /// </summary>
    public void MarkHeightsChanged(int x0, int y0, int x1, int y1)
    {
        HeightsRevision++;
        int blocksX = BlocksX, blocksY = BlocksY;
        if (blocksX <= 0 || blocksY <= 0)
            return;
        _blockRevisions ??= new int[blocksX * blocksY];
        int bx0 = Math.Clamp(x0 - 1, 0, CellsX - 1) / RevisionBlock, bx1 = Math.Clamp(x1, 0, CellsX - 1) / RevisionBlock;
        int by0 = Math.Clamp(y0 - 1, 0, CellsY - 1) / RevisionBlock, by1 = Math.Clamp(y1, 0, CellsY - 1) / RevisionBlock;
        for (var by = by0; by <= by1; by++)
        {
            for (var bx = bx0; bx <= bx1; bx++)
                _blockRevisions[by * blocksX + bx] = HeightsRevision;
        }
    }

    /// <summary>
    /// The <see cref="HeightsRevision"/> at which the heights of the block holding cell (<paramref name="x"/>, <paramref name="y"/>) last
    /// changed (0: never), so an overlay that keeps heights rebuilds only the blocks that changed.
    /// </summary>
    public int BlockHeightsRevision(int x, int y)
    {
        if (_blockRevisions == null)
            return 0;
        return _blockRevisions[Math.Clamp(y, 0, CellsY - 1) / RevisionBlock * BlocksX + Math.Clamp(x, 0, CellsX - 1) / RevisionBlock];
    }

    public float HeightAt(int x, int y) =>
        Heights[Math.Clamp(y, 0, VerticesY - 1) * VerticesX + Math.Clamp(x, 0, VerticesX - 1)];

    public float WaterAt(int x, int y) =>
        WaterLevels?[Math.Clamp(y, 0, VerticesY - 1) * VerticesX + Math.Clamp(x, 0, VerticesX - 1)] ?? WaterLevel ?? 0f;

    public bool IsWet(int x, int y) => WaterAt(x, y) > HeightAt(x, y);
}
