namespace Earth2150.Simulation.Units;

/// <summary>
/// The cells a building covers, relative to its anchor cell, for each of the four quarter turns it can stand in
/// (the original turns buildings in quarter turns only; its footprint comes from the 4×4 masks of the mesh, see
/// docs/formats/MSH.md). The simulation computes a building's cells from this shape, its anchor and its heading
/// (<see cref="SimWorld.FootprintOf"/>), so no client has to say which cells a building takes.
/// </summary>
public sealed class FootprintShape
{
    private readonly (int X, int Y)[][] _offsets;
    private readonly byte[][]? _corners;
    private readonly byte[][]? _clearances;

    /// <summary>One cell, the anchor (what a mesh without a mask gets in the original, and what a unit takes).</summary>
    public static FootprintShape Single { get; } = new([[(0, 0)], [(0, 0)], [(0, 0)], [(0, 0)]]);

    /// <summary>
    /// The shape for each quarter turn, indexed like the original's MIS headings (0 north, 1 east, 2 south, 3 west;
    /// <see cref="Bucket"/>). Each list holds offsets from the anchor cell, in the order the cells are listed.
    /// </summary>
    public FootprintShape(IReadOnlyList<IReadOnlyList<(int X, int Y)>> byQuarter)
    {
        if (byQuarter.Count != 4)
            throw new ArgumentException("A footprint needs one list of cells for each of the four quarter turns.", nameof(byQuarter));
        _offsets = byQuarter.Select(cells => cells.ToArray()).ToArray();
    }

    /// <summary>
    /// A shape with the corners of each cell past which a diagonal step stays open (<paramref name="corners"/> per quarter turn,
    /// one entry per offset: bit 1 north-west, 2 north-east, 4 south-east, 8 south-west).
    /// </summary>
    public FootprintShape(IReadOnlyList<IReadOnlyList<(int X, int Y)>> byQuarter, IReadOnlyList<IReadOnlyList<byte>> corners) : this(byQuarter)
    {
        if (corners.Count != 4 || Enumerable.Range(0, 4).Any(q => corners[q].Count != _offsets[q].Length))
            throw new ArgumentException("Every quarter turn needs one corner mask for each of its cells.", nameof(corners));
        _corners = corners.Select(c => c.ToArray()).ToArray();
    }

    /// <summary>
    /// A shape with open corners (as above) and, per quarter turn and offset, the height bands its box tops take above each cell
    /// (<see cref="Clearances"/>).
    /// </summary>
    public FootprintShape(IReadOnlyList<IReadOnlyList<(int X, int Y)>> byQuarter, IReadOnlyList<IReadOnlyList<byte>> corners,
        IReadOnlyList<IReadOnlyList<byte>> clearances) : this(byQuarter, corners)
    {
        if (clearances.Count != 4 || Enumerable.Range(0, 4).Any(q => clearances[q].Count != _offsets[q].Length))
            throw new ArgumentException("Every quarter turn needs one clearance for each of its cells.", nameof(clearances));
        if (clearances.Any(c => c.Any(b => b > 15)))
            throw new ArgumentException("A clearance is at most 15 bands.", nameof(clearances));
        if (clearances.Any(c => c.Any(b => b != 0)))
            _clearances = clearances.Select(c => c.ToArray()).ToArray();
    }

    /// <summary>The open corners of each cell of <see cref="Offsets"/> for a quarter turn, or null where the building keeps none open.</summary>
    public IReadOnlyList<byte>? Corners(int quarter) => _corners?[quarter & 3];

    /// <summary>
    /// For each cell of <see cref="Offsets"/> for a quarter turn, the height bands from the ground up that the building takes there
    /// (0 to 15; aircraft fly above them), or null where no box of the building reaches above 1.5 cells (docs/roadmap/simulation.md,
    /// "Aircraft").
    /// </summary>
    public IReadOnlyList<byte>? Clearances(int quarter) => _clearances?[quarter & 3];

    /// <summary>Offsets from the anchor cell for a quarter turn (see <see cref="Bucket"/>).</summary>
    public IReadOnlyList<(int X, int Y)> Offsets(int quarter) => _offsets[quarter & 3];

    /// <summary>
    /// A shape given as it stands facing east (the mesh's native orientation), turned for the other three quarters the
    /// way the original's descriptors turn it about the building's own cell: north (y, −x), east (x, y), south (−y, x),
    /// west (−x, −y).
    /// </summary>
    public static FootprintShape FromNative(IReadOnlyList<(int X, int Y)> native) => new(
    [
        native.Select(c => (c.Y, -c.X)).ToArray(),
        native.ToArray(),
        native.Select(c => (-c.Y, c.X)).ToArray(),
        native.Select(c => (-c.X, -c.Y)).ToArray(),
    ]);

    /// <summary>
    /// A <paramref name="width"/> × <paramref name="height"/> block of cells facing east, turned with the building; the anchor
    /// is its cell (<paramref name="anchorX"/>, <paramref name="anchorY"/>) counted from the north-west corner.
    /// </summary>
    public static FootprintShape Rect(int width, int height, int anchorX = 0, int anchorY = 0) =>
        FromNative(Enumerable.Range(0, width * height).Select(i => (i % width - anchorX, i / width - anchorY)).ToArray());

    /// <summary>
    /// The quarter turn of a simulation heading (binary angle, 0 = east, 0x4000 = south), rounded to the nearest: 0 north,
    /// 1 east (the native orientation), 2 south, 3 west, like the original's MIS heading &gt;&gt; 6.
    /// </summary>
    public static int Bucket(int heading) => ((heading & 0xFFFF) + 0x6000 >> 14) & 3;

    /// <summary>A heading rounded to the nearest quarter turn (buildings only stand in quarter turns).</summary>
    public static int Quarter(int heading) => ((heading & 0xFFFF) + 0x2000) & 0xC000;
}
