namespace Earth2150.Simulation.Navigation;

/// <summary>
/// Deterministic terrain of a level: one height per grid vertex in the LND's 8.8 fixed point units (256 = one cell), each vertex's
/// water level (a vertex is wet when its level is above the ground) and material, the width of the map's closed border and whether
/// the level's water is lava. Cell (x, y) spans vertices (x..x+1, y..y+1). <see cref="TerrainBake"/> derives the passability from it.
/// Changes bump <see cref="Revision"/>, which is part of the state hash.
/// </summary>
public sealed class TerrainHeights
{
    /// <summary>The vertex material (the LND terrain byte's bits 0 to 2) of cliff rock: a cell with four such corners is closed.</summary>
    public const byte MaterialRock = 1;
    /// <summary>The vertex material that work on the ground leaves behind: dug soil.</summary>
    public const byte MaterialDug = 3;
    /// <summary><see cref="Margin"/> of a terrain without a closed border.</summary>
    public const int NoMargin = -1;

    private readonly int[] _heights;
    private readonly int[] _water;
    private readonly byte[] _materials;
    private readonly SortedSet<int> _changed = [];
    private readonly SortedSet<int> _painted = [];

    public int VerticesX { get; }
    public int VerticesY { get; }

    /// <summary>The width of the map's border (the LND's margin), which <see cref="TerrainBake"/> closes; <see cref="NoMargin"/>: none.</summary>
    public int Margin { get; }

    /// <summary>Whether the level's water is lava (a level of mode 2): nothing crosses it or its banks.</summary>
    public bool Lava { get; }

    /// <summary>Running hash of every change (zero while untouched).</summary>
    public long Revision { get; private set; }

    /// <param name="heights">Vertex heights, row-major (raw 8.8 units).</param>
    /// <param name="waterLevels">Vertex water levels (raw 8.8 units, 0 = none), or null for a dry map.</param>
    /// <param name="materials">Vertex materials (the LND terrain byte; only its bits 0 to 2 are read), or null for soil everywhere.</param>
    public TerrainHeights(int verticesX, int verticesY, IReadOnlyList<int> heights, IReadOnlyList<int>? waterLevels = null, IReadOnlyList<byte>? materials = null,
        int margin = NoMargin, bool lava = false)
    {
        if (heights.Count != verticesX * verticesY || (waterLevels != null && waterLevels.Count != heights.Count) || (materials != null && materials.Count != heights.Count))
            throw new ArgumentException("Height plane size mismatch.");
        VerticesX = verticesX;
        VerticesY = verticesY;
        _heights = heights.ToArray();
        _water = waterLevels?.ToArray() ?? new int[heights.Count];
        _materials = new byte[heights.Count];
        for (var i = 0; materials != null && i < _materials.Length; i++)
            _materials[i] = (byte)(materials[i] & 7);
        Margin = margin;
        Lava = lava;
    }

    public bool InBounds(int x, int y) => (uint)x < (uint)VerticesX && (uint)y < (uint)VerticesY;

    /// <summary>Height of a vertex (clamped to the grid).</summary>
    public int this[int x, int y] => _heights[Index(x, y)];

    public int WaterAt(int x, int y) => _water[Index(x, y)];

    public bool IsWet(int x, int y) => WaterAt(x, y) > this[x, y];

    /// <summary>Material of a vertex (0 to 7, clamped to the grid).</summary>
    public byte MaterialAt(int x, int y) => _materials[Index(x, y)];

    /// <summary>
    /// Paints a vertex as dug soil (<see cref="MaterialDug"/>), as work on the ground does in the original whether or not its height
    /// changes; it counts for the cells around it from their next bake.
    /// </summary>
    internal void Paint(int x, int y)
    {
        if (!InBounds(x, y))
            return;
        var i = y * VerticesX + x;
        if (_materials[i] == MaterialDug)
            return;
        _materials[i] = MaterialDug;
        _painted.Add(i);
        Revision = Revision * 1099511628211L + (i * 65599L) + ~MaterialDug;
    }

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

    /// <summary>Vertices painted since the level was loaded (<see cref="Paint"/>), in index order: a painted vertex need not have moved.</summary>
    public IEnumerable<int> Painted => _painted;

    /// <summary>
    /// Gives the vertices of a carried terrain (<see cref="Changes"/>, <see cref="Painted"/>) their heights and paint and takes over
    /// its <see cref="Revision"/>, so the restored ground hashes like the one captured. The revision is trusted: it is not worked out
    /// again from the lists, so a snapshot whose lists were altered without it hashes as the original. Indices outside the grid and
    /// heights outside 0 to 0xFFFF (the LND's range) are skipped.
    /// </summary>
    internal void Restore(IEnumerable<(int Index, int Height)> changes, IEnumerable<int> painted, long revision)
    {
        foreach (var index in painted)
        {
            if ((uint)index >= (uint)_materials.Length)
                continue;
            _materials[index] = MaterialDug;
            _painted.Add(index);
        }

        foreach (var (index, height) in changes)
        {
            if ((uint)index >= (uint)_heights.Length || (uint)height > 0xFFFF)
                continue;
            _heights[index] = height;
            _changed.Add(index);
        }

        Revision = revision;
    }

    /// <summary>The slope across cell (<paramref name="x"/>, <paramref name="y"/>): its highest minus its lowest corner (raw units).</summary>
    public int Slope(int x, int y)
    {
        int h0 = this[x, y], h1 = this[x + 1, y], h2 = this[x, y + 1], h3 = this[x + 1, y + 1];
        return System.Math.Max(System.Math.Max(h0, h1), System.Math.Max(h2, h3)) - System.Math.Min(System.Math.Min(h0, h1), System.Math.Min(h2, h3));
    }

    private int Index(int x, int y) => System.Math.Clamp(y, 0, VerticesY - 1) * VerticesX + System.Math.Clamp(x, 0, VerticesX - 1);
}
