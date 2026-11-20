using System.Buffers.Binary;
using EarthTool.MSH.Assets;

namespace Earth2150.Formats.Msh;

/// <summary>
/// The cells a mesh occupies on the map, from the four rotated 4×4 occupancy descriptors of the MSH base header
/// (header offset 0x1A8, one u32 per quarter-turn heading bucket). See docs/formats/MSH.md, "Footprint".
/// </summary>
/// <remarks>
/// Descriptor <c>q</c> (selected by <c>heading &gt;&gt; 6</c>, MIS heading 256 per turn clockwise from north; q = 1 is the
/// mesh's native east-facing orientation) holds an X anchor in bits 31..30, a Y anchor in bits 29..28 and the occupied
/// cells in bits 15..0: bit <c>j</c> is physical slot <c>p = 15 - j</c>, row <c>p / 4</c> (+Y, south) and column
/// <c>p % 4</c> (+X, east), so the cell is (x - anchorX + p % 4, y - anchorY + p / 4) for an object at map cell (x, y).
/// </remarks>
public sealed class MeshFootprint
{
    /// <summary>Raw 4×4 box presence mask (header 0x00C): logical bit i is physical slot 15 - i of the native orientation.</summary>
    public uint PresenceMask { get; }

    /// <summary>The four serialized descriptors, indexed by heading bucket (heading &gt;&gt; 6).</summary>
    public IReadOnlyList<uint> Descriptors { get; }

    /// <summary>
    /// The four serialized corner-passage maps (header offset 0x1B8, one u64 per heading bucket): per slot, MSB first, a nibble of
    /// four bits for its north-west, north-east, south-east and south-west corner; a set bit keeps the diagonal step past that corner
    /// of the building open (Earth2150.exe 0x547570).
    /// </summary>
    public IReadOnlyList<ulong> CornerMaps { get; }

    /// <summary>Top elevation of each physical slot above the ground (8.8 fixed point, native orientation; 0 where absent).</summary>
    public IReadOnlyList<int> Heights { get; }

    /// <summary>True when no heading bucket occupies any cell (dynamic meshes, effects, many weapons).</summary>
    public bool IsEmpty => Descriptors.All(d => (d & 0xFFFF) == 0);

    private MeshFootprint(uint presenceMask, uint[] descriptors, int[] heights, ulong[] cornerMaps)
    {
        PresenceMask = presenceMask;
        Descriptors = descriptors;
        Heights = heights;
        CornerMaps = cornerMaps;
    }

    /// <summary>Reads the footprint of a mesh's base header.</summary>
    public static MeshFootprint From(CommonMeshBaseHeader header)
    {
        var raw = header.RotatedOccupancyDescriptors.ToArray();
        var descriptors = new uint[4];
        for (var q = 0; q < 4; q++)
            descriptors[q] = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(q * 4, 4));
        // Heights are stored reverse-indexed: logical box i at 0x196 - 2i, i.e. physical slot p = 15 - i at 0x178 + 2p.
        var elevations = header.BoxTopElevations.ToArray();
        var heights = new int[16];
        for (var p = 0; p < 16; p++)
            heights[p] = BinaryPrimitives.ReadUInt16LittleEndian(elevations.AsSpan(p * 2, 2));
        var corners = new ulong[4];
        var rawCorners = header.RotatedCornerPassageMaps.ToArray();
        for (var q = 0; q < 4; q++)
            corners[q] = BinaryPrimitives.ReadUInt64LittleEndian(rawCorners.AsSpan(q * 8, 8));
        return new MeshFootprint(header.BoxPresenceMask, descriptors, heights, corners);
    }

    /// <summary>Builds a footprint from raw descriptors and, optionally, the 16 box tops of the native slots (tests, tools).</summary>
    public static MeshFootprint FromDescriptors(uint presenceMask, IReadOnlyList<uint> descriptors, IReadOnlyList<int>? heights = null) =>
        new(presenceMask, descriptors.ToArray(), heights?.ToArray() ?? new int[16], new ulong[4]);

    /// <summary>Heading bucket of a MIS heading (256 per turn clockwise from north): 0 north, 1 east (native), 2 south, 3 west.</summary>
    public static int Bucket(int misHeading) => (misHeading & 0xFF) >> 6;

    /// <summary>Occupied cells relative to the object's map cell for a MIS heading, row-major (north to south, west to east).</summary>
    public (int X, int Y)[] Offsets(int misHeading)
    {
        var d = Descriptors[Bucket(misHeading)];
        int anchorX = (int)(d >> 30) & 3, anchorY = (int)(d >> 28) & 3;
        var cells = new List<(int X, int Y)>();
        for (var p = 0; p < 16; p++)
        {
            if ((d & (1u << (15 - p))) != 0)
                cells.Add((p % 4 - anchorX, p / 4 - anchorY));
        }

        return cells.ToArray();
    }

    /// <summary>
    /// For each cell of <see cref="Offsets"/> (same order) the corners of the building's cell past which a diagonal step stays open, one
    /// bit each: 1 north-west, 2 north-east, 4 south-east, 8 south-west. Most buildings keep none open; towers, posts and the LC buildings
    /// keep some.
    /// </summary>
    public byte[] Corners(int misHeading)
    {
        var bucket = Bucket(misHeading);
        var d = Descriptors[bucket];
        var map = CornerMaps[bucket];
        var corners = new List<byte>();
        for (var p = 0; p < 16; p++)
        {
            if ((d & (1u << (15 - p))) == 0)
                continue;
            var shift = 60 - 4 * p;
            var nibble = (int)(map >> shift) & 0xF; // MSB first: north-west, north-east, south-east, south-west
            corners.Add((byte)(((nibble >> 3) & 1) | (((nibble >> 2) & 1) << 1) | (((nibble >> 1) & 1) << 2) | ((nibble & 1) << 3)));
        }

        return corners.ToArray();
    }

    /// <summary>
    /// For each cell of <see cref="Offsets"/> (same order) the height bands aircraft leave free above it: none up to a box top of 384
    /// (1.5 cells), then one per 64 started, at most 15. The original stamps this with the building's cells (Earth2150.exe 0x419E80 →
    /// 0x54BCF0, a nibble per cell at 0x7E00A0); it takes the box tops in the order its descriptor lists the cells, from the native
    /// slot that the quarter turn puts there: north 4c + 3 − r, east 4r + c, south 4(3 − c) + r, west 15 − 4r − c for row r and
    /// column c of the turned 4×4 grid. No shipped building comes near 15 (the tallest box gives 6); the original would carry a larger
    /// value into the neighbouring cell's nibble, the port stops at 15.
    /// </summary>
    public byte[] Clearances(int misHeading)
    {
        var bucket = Bucket(misHeading);
        var d = Descriptors[bucket];
        var clearances = new List<byte>();
        for (var p = 0; p < 16; p++)
        {
            if ((d & (1u << (15 - p))) == 0)
                continue;
            int r = p / 4, c = p % 4;
            var native = bucket switch
            {
                0 => 4 * c + 3 - r,
                1 => p,
                2 => 4 * (3 - c) + r,
                _ => 15 - p,
            };
            clearances.Add(Clearance(Heights[native]));
        }

        return clearances.ToArray();
    }

    /// <summary>The bands a box top of <paramref name="height"/> (8.8, 256 = one cell) takes: ⌈(height − 384) / 64⌉ above 384, at most 15.</summary>
    public static byte Clearance(int height) => height <= 384 ? (byte)0 : (byte)System.Math.Min((height - 384 + 63) / 64, 15);

    /// <summary>The native (east-facing) 4×4 grid as text rows, '#' occupied, '.' free (north row first).</summary>
    public string[] Grid(int misHeading = 64)
    {
        var d = Descriptors[Bucket(misHeading)];
        var rows = new string[4];
        for (var r = 0; r < 4; r++)
        {
            var chars = new char[4];
            for (var c = 0; c < 4; c++)
                chars[c] = (d & (1u << (15 - (4 * r + c)))) != 0 ? '#' : '.';
            rows[r] = new string(chars);
        }

        return rows;
    }
}
