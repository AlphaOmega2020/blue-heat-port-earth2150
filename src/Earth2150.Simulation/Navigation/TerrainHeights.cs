namespace Earth2150.Simulation.Navigation;

/// <summary>
/// Deterministic terrain heights of a level for builder terraforming (flatten, trenches): one height per grid vertex in
/// the LND's 8.8 fixed point units (256 = one cell), plus each vertex's water level (a vertex is wet when its level is
/// above the ground). Cell (x, y) spans vertices (x..x+1, y..y+1). Changes bump <see cref="Revision"/>, which is part
/// of the state hash.
/// </summary>
public sealed class TerrainHeights
{
    /// <summary>Slope across a cell (highest minus lowest corner, raw units) from which ground units can't enter it (1.1 cells).</summary>
    public const int BlockedSlope = 282;
    /// <summary>Slope from which a cell is passable but slow and avoided (0.66 cells).</summary>
    public const int SteepSlope = 169;
    /// <summary>Ground cost of steep cells (<see cref="NavGrid.Normal"/> is 10).</summary>
    public const byte SteepCost = 16;
    /// <summary>Slope from which a dry soil cell is of the slope class (the movement delays' sand speeds; 94 of 256, Earth2150.exe 0x6ABD00).</summary>
    public const int SlopeClassLimit = 94;

    private readonly int[] _heights;
    private readonly int[] _water;
    private readonly SortedSet<int> _changed = [];

    public int VerticesX { get; }
    public int VerticesY { get; }

    /// <summary>Running hash of every change (zero while untouched).</summary>
    public long Revision { get; private set; }

    /// <param name="heights">Vertex heights, row-major (raw 8.8 units).</param>
    /// <param name="waterLevels">Vertex water levels (raw 8.8 units, 0 = none), or null for a dry map.</param>
    public TerrainHeights(int verticesX, int verticesY, IReadOnlyList<int> heights, IReadOnlyList<int>? waterLevels = null)
    {
        if (heights.Count != verticesX * verticesY || (waterLevels != null && waterLevels.Count != heights.Count))
            throw new ArgumentException("Height plane size mismatch.");
        VerticesX = verticesX;
        VerticesY = verticesY;
        _heights = heights.ToArray();
        _water = waterLevels?.ToArray() ?? new int[heights.Count];
    }

    public bool InBounds(int x, int y) => (uint)x < (uint)VerticesX && (uint)y < (uint)VerticesY;

    /// <summary>Height of a vertex (clamped to the grid).</summary>
    public int this[int x, int y] => _heights[Index(x, y)];

    public int WaterAt(int x, int y) => _water[Index(x, y)];

    public bool IsWet(int x, int y) => WaterAt(x, y) > this[x, y];

    internal void Set(int x, int y, int height)
    {
        if (!InBounds(x, y))
            return;
        var i = y * VerticesX + x;
        if (_heights[i] == height)
            return;
        _heights[i] = height;
        _changed.Add(i);
        Revision = Revision * 1099511628211L + (i * 65599L) + height;
    }

    /// <summary>
    /// Vertices changed since the level was loaded (index y * <see cref="VerticesX"/> + x, current height), in index
    /// order: what a world snapshot carries of the terraformed ground.
    /// </summary>
    public IEnumerable<(int Index, int Height)> Changes => _changed.Select(i => (i, _heights[i]));

    /// <summary>
    /// Gives the vertices of a carried terrain (<see cref="Changes"/>) their heights and takes over its
    /// <see cref="Revision"/>, so the restored ground hashes like the one captured. Indices outside the grid and heights
    /// outside 0 to 0xFFFF (the LND's range) are skipped.
    /// </summary>
    internal void Restore(IEnumerable<(int Index, int Height)> changes, long revision)
    {
        foreach (var (index, height) in changes)
        {
            if ((uint)index >= (uint)_heights.Length || (uint)height > 0xFFFF)
                continue;
            _heights[index] = height;
            _changed.Add(index);
        }

        Revision = revision;
    }

    /// <summary>
    /// Ground rules of a cell as the level loader derives them from the terrain: wet (any corner under water) blocks
    /// ground units; otherwise the slope gives normal, steep or blocked.
    /// </summary>
    public (byte Cost, bool Wet) CellRule(int x, int y)
    {
        var wet = IsWet(x, y) || IsWet(x + 1, y) || IsWet(x, y + 1) || IsWet(x + 1, y + 1);
        var slope = Slope(x, y);
        var cost = wet || slope >= BlockedSlope ? NavGrid.Blocked : slope >= SteepSlope ? SteepCost : NavGrid.Normal;
        return (cost, wet);
    }

    /// <summary>The slope across cell (<paramref name="x"/>, <paramref name="y"/>): its highest minus its lowest corner (raw units).</summary>
    public int Slope(int x, int y)
    {
        int h0 = this[x, y], h1 = this[x + 1, y], h2 = this[x, y + 1], h3 = this[x + 1, y + 1];
        return System.Math.Max(System.Math.Max(h0, h1), System.Math.Max(h2, h3)) - System.Math.Min(System.Math.Min(h0, h1), System.Math.Min(h2, h3));
    }

    private int Index(int x, int y) => System.Math.Clamp(y, 0, VerticesY - 1) * VerticesX + System.Math.Clamp(x, 0, VerticesX - 1);
}
