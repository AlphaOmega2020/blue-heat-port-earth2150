namespace Earth2150.Simulation.Vision;

/// <summary>
/// Per-cell vision for all player slots: one bit per player (0..15) for "currently visible" and "explored" (seen at
/// least once). <see cref="SimWorld"/> rebuilds the visible bits every few ticks by stamping a precomputed disc per
/// unit; explored bits only ever accumulate. Read-only outside the simulation.
/// </summary>
public sealed class VisionGrid
{
    /// <summary>Player slots with vision (owners 0..15); the neutral owner and anything else has none.</summary>
    public const int MaxPlayers = 16;

    /// <summary>
    /// Cells per original sight level. The rules give sight as small levels (units 2 or 4, weapons 2..4, radars 6) and
    /// the port reads the scripts' ShowArea range on the same scale (the original takes it in cells); 4 cells is the
    /// smallest factor at which every direct-fire weapon sees at least its own range of fire (see docs/formats/PAR.md).
    /// </summary>
    public const int CellsPerSightLevel = 4;

    /// <summary>Largest stamp radius in cells (longer sight is clamped).</summary>
    public const int MaxRadius = 48;

    // Discs by radius: half-widths per row offset (index dy + r). A cell is inside when its centre offset satisfies
    // dx² + dy² <= r² + r, i.e. within about r + 0.5 cells of the source cell's centre.
    private static readonly int[][] Discs = BuildDiscs();

    private readonly ushort[] _visible;
    private readonly ushort[] _explored;

    public int Width { get; }
    public int Height { get; }

    /// <summary>Incremented after every rebuild (presentation re-uploads its fog texture when it changes).</summary>
    public int Version { get; private set; }

    /// <summary>Tick of the last rebuild.</summary>
    public int UpdatedTick { get; private set; }

    public VisionGrid(int width, int height)
    {
        Width = width;
        Height = height;
        _visible = new ushort[width * height];
        _explored = new ushort[width * height];
    }

    /// <summary>True for player slots that can have vision (0..15).</summary>
    public static bool IsPlayer(int player) => (uint)player < MaxPlayers;

    public bool InBounds(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;

    public bool IsVisible(int player, int x, int y) =>
        IsPlayer(player) && InBounds(x, y) && (_visible[y * Width + x] & (1 << player)) != 0;

    public bool IsExplored(int player, int x, int y) =>
        IsPlayer(player) && InBounds(x, y) && (_explored[y * Width + x] & (1 << player)) != 0;

    /// <summary>Players (bit per slot) that currently see the cell.</summary>
    public ushort VisibleMask(int x, int y) => InBounds(x, y) ? _visible[y * Width + x] : (ushort)0;

    /// <summary>Players (bit per slot) that have explored the cell.</summary>
    public ushort ExploredMask(int x, int y) => InBounds(x, y) ? _explored[y * Width + x] : (ushort)0;

    /// <summary>Row-major visible and explored masks (presentation reads these when <see cref="Version"/> changes).</summary>
    public ReadOnlySpan<ushort> VisibleMasks => _visible;

    public ReadOnlySpan<ushort> ExploredMasks => _explored;

    internal void BeginUpdate() => Array.Clear(_visible);

    /// <summary>Adds explored cells carried over from an earlier game of the same level (world snapshots).</summary>
    internal void RestoreExplored(ReadOnlySpan<ushort> masks)
    {
        for (var i = 0; i < _explored.Length && i < masks.Length; i++)
            _explored[i] |= masks[i];
        Version++;
    }

    /// <summary>Marks every cell as explored by <paramref name="viewers"/> (the ShowMap artefacts, see SimWorld.Artefacts).</summary>
    internal void ExploreAll(ushort viewers)
    {
        if (viewers == 0)
            return;
        for (var i = 0; i < _explored.Length; i++)
            _explored[i] |= viewers;
        Version++;
    }

    /// <summary>Sets the visible cells as they were at the last rebuild of a carried world (world snapshots, version 3).</summary>
    internal void RestoreVisible(ReadOnlySpan<ushort> masks, int tick)
    {
        for (var i = 0; i < _visible.Length; i++)
            _visible[i] = i < masks.Length ? masks[i] : (ushort)0;
        UpdatedTick = tick;
        Version++;
    }

    /// <summary>Whether the cell (dx, dy) from a centre lies in the disc <see cref="Stamp"/> marks with <paramref name="radius"/>.</summary>
    internal static bool InDisc(int dx, int dy, int radius)
    {
        if (radius < 0)
            return false;
        var disc = Discs[System.Math.Min(radius, MaxRadius)];
        var r = disc.Length / 2;
        return dy >= -r && dy <= r && dx >= -disc[dy + r] && dx <= disc[dy + r]; // no Math.Abs: it throws for int.MinValue
    }

    /// <summary>Marks every cell within <paramref name="radius"/> cells of (cx, cy) as visible to <paramref name="viewers"/>.</summary>
    internal void Stamp(int cx, int cy, int radius, ushort viewers)
    {
        if (viewers == 0 || radius < 0)
            return;
        var disc = Discs[System.Math.Min(radius, MaxRadius)];
        var r = disc.Length / 2;
        var y0 = System.Math.Max(cy - r, 0);
        var y1 = System.Math.Min(cy + r, Height - 1);
        for (var y = y0; y <= y1; y++)
        {
            var half = disc[y - cy + r];
            var x0 = System.Math.Max(cx - half, 0);
            var x1 = System.Math.Min(cx + half, Width - 1);
            var row = y * Width;
            for (var x = x0; x <= x1; x++)
                _visible[row + x] |= viewers;
        }
    }

    internal void EndUpdate(int tick)
    {
        for (var i = 0; i < _visible.Length; i++)
            _explored[i] |= _visible[i];
        UpdatedTick = tick;
        Version++;
    }

    private static int[][] BuildDiscs()
    {
        var discs = new int[MaxRadius + 1][];
        for (var r = 0; r <= MaxRadius; r++)
        {
            var disc = new int[2 * r + 1];
            for (var dy = -r; dy <= r; dy++)
            {
                var limit = r * r + r - dy * dy;
                var half = 0;
                while ((half + 1) * (half + 1) <= limit)
                    half++;
                disc[dy + r] = half;
            }

            discs[r] = disc;
        }

        return discs;
    }
}
