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

    /// <summary>Single water surface height in world units for the whole map (generated maps), or null.</summary>
    public float? WaterLevel { get; init; }

    /// <summary>Per-vertex water surface height in world units (0 = none); a vertex is wet when its level is above the ground.</summary>
    public float[]? WaterLevels { get; init; }

    /// <summary>
    /// Counts the changes of the heights the presentation draws (ground levelled by builders and sites, bridge decks, the map edge's
    /// seam): <see cref="MarkHeightsChanged"/> is called by whoever writes them, so an overlay that keeps heights compares this number.
    /// </summary>
    public int HeightsRevision { get; private set; }

    public void MarkHeightsChanged() => HeightsRevision++;

    public float HeightAt(int x, int y) =>
        Heights[Math.Clamp(y, 0, VerticesY - 1) * VerticesX + Math.Clamp(x, 0, VerticesX - 1)];

    public float WaterAt(int x, int y) =>
        WaterLevels?[Math.Clamp(y, 0, VerticesY - 1) * VerticesX + Math.Clamp(x, 0, VerticesX - 1)] ?? WaterLevel ?? 0f;

    public bool IsWet(int x, int y) => WaterAt(x, y) > HeightAt(x, y);
}
