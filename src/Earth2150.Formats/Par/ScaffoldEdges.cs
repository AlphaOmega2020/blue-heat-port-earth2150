using EarthTool.PAR.Enums;

namespace Earth2150.Formats.Par;

/// <summary>
/// An outer side of a scaffold's cell, where the effect of its closing stands. The cell is an offset from the building's own cell;
/// <paramref name="Side"/> is 0 north, 1 east, 2 south, 3 west, the way the effect faces.
/// </summary>
public readonly record struct ScaffoldEdge(int X, int Y, int Side)
{
    /// <summary>The middle of the edge, in cells from the north-west corner of the building's own cell.</summary>
    public (float X, float Y) Middle => Side switch
    {
        0 => (X + 0.5f, Y),
        1 => (X + 1, Y + 0.5f),
        2 => (X + 0.5f, Y + 1),
        _ => (X, Y + 0.5f),
    };

    /// <summary>The terrain vertex at the edge's north or west end, whose height the effect stands at (Earth2150.exe 0x41AB70).</summary>
    public (int X, int Y) Vertex => Side switch
    {
        1 => (X + 1, Y),
        2 => (X, Y + 1),
        _ => (X, Y),
    };
}

/// <summary>
/// The outer edges of a UCS scaffold in the two passes its closing shows an effect at (Earth2150.exe 0x42B000, 0x42B080 and 0x42B0E0;
/// 0x41A7D0 for a scaffold that closes on all sides).
/// </summary>
public sealed record ScaffoldEdges(IReadOnlyList<ScaffoldEdge> First, IReadOnlyList<ScaffoldEdge> Second)
{
    private const CopulaAnimationFlags AllSides =
        CopulaAnimationFlags.CloseNorth | CopulaAnimationFlags.CloseEast | CopulaAnimationFlags.CloseSouth | CopulaAnimationFlags.CloseWest;

    /// <summary>
    /// The edges of each pass. The scaffold's rules name the side its dome closes to, meant for a building facing north and turned
    /// with it. The first pass takes the edges that face the opposite side and, of the rows of cells counted from that side, the
    /// lateral edges of the nearer half (the middle one of an odd number included); the second pass takes all others. With all four
    /// sides named every edge is in the first pass. Without a named side the original reads west.
    /// </summary>
    /// <param name="cells">The scaffold's own footprint at this quarter turn, as offsets from the building's cell.</param>
    /// <param name="quarter">The building's quarter turn: 0 north, 1 east, 2 south, 3 west.</param>
    public static ScaffoldEdges Of(IReadOnlyList<(int X, int Y)> cells, CopulaAnimationFlags flags, int quarter)
    {
        var first = new List<ScaffoldEdge>();
        var second = new List<ScaffoldEdge>();
        if (cells.Count == 0)
            return new ScaffoldEdges(first, second);
        var all = (flags & AllSides) == AllSides;
        var named = flags.HasFlag(CopulaAnimationFlags.CloseNorth) ? 0
            : flags.HasFlag(CopulaAnimationFlags.CloseEast) ? 1
            : flags.HasFlag(CopulaAnimationFlags.CloseSouth) ? 2
            : 3;
        named = (named + quarter) & 3;
        var opposite = (named + 2) & 3;

        // Rows are counted from the opposite side, along the axis the dome closes on.
        int Row((int X, int Y) cell) => opposite switch { 0 => cell.Y, 1 => -cell.X, 2 => -cell.Y, _ => cell.X };
        var nearest = cells.Min(Row);
        var rows = cells.Max(Row) - nearest + 1;
        var nearHalf = (rows + 1) / 2;
        foreach (var cell in cells)
        {
            for (var side = 0; side < 4; side++)
            {
                var beside = side switch { 0 => (cell.X, cell.Y - 1), 1 => (cell.X + 1, cell.Y), 2 => (cell.X, cell.Y + 1), _ => (cell.X - 1, cell.Y) };
                if (cells.Contains(beside))
                    continue; // inside the scaffold
                var inFirst = all || side == opposite || (side != named && Row(cell) - nearest < nearHalf);
                (inFirst ? first : second).Add(new ScaffoldEdge(cell.X, cell.Y, side));
            }
        }

        return new ScaffoldEdges(first, second);
    }
}
