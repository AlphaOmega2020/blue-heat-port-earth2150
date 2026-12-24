using System.Text;
using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Lnd;

/// <summary>
/// Level terrain (Levels\*.lnd), versions 3 and 4. See docs/formats/LND.md.
/// All planes are per grid vertex, row-major (i = y * Width + x), x east, y south.
/// </summary>
public sealed class LndFile
{
    private const int Tag = 0x444C; // 'L','D'

    public int Version { get; private init; }
    public int Width { get; private init; }
    public int Height { get; private init; }
    /// <summary>Non-playable border width in cells (16 in all shipped maps but one).</summary>
    public int Margin { get; private init; }
    /// <summary>Translation key (campaign) or display name (skirmish).</summary>
    public string Name { get; private init; } = "";
    /// <summary>Tile set 0..6 (Terrains\TEREN{TileSet+1}).</summary>
    public int TileSet { get; private init; }

    /// <summary>Heights, 8.8 fixed point: 256 = one cell width.</summary>
    public ushort[] Heights { get; private init; } = [];
    /// <summary>0x40 solid rock, 0x41 rock (flagged), 0x00..0x3F open tunnel id (Tunnels.atd).</summary>
    public byte[] Tunnel { get; private init; } = [];
    /// <summary>Bits 0-2 terrain type, bit 3 decorated tile, bit 4 trash marker, bit 7 quad split diagonal.</summary>
    public byte[] Terrain { get; private init; } = [];
    public byte[] Resources { get; private init; } = [];
    public uint WaterDefault { get; private init; }
    /// <summary>Bits 0-12 water surface level (8.8 heights; 0 = none), bit 13 unknown flag.</summary>
    public ushort[] Water { get; private init; } = [];

    public int VertexIndex(int x, int y) => y * Width + x;
    public float HeightAt(int x, int y) => Heights[VertexIndex(x, y)] / 256f;
    public int WaterLevelRaw(int x, int y) => Water[VertexIndex(x, y)] & 0x1FFF;
    public bool IsWet(int x, int y) => WaterLevelRaw(x, y) > Heights[VertexIndex(x, y)];

    public static LndFile Load(GameFileSystem fs, string level)
    {
        var entry = fs.Find($"Levels\\{level}.lnd") ?? throw new FileNotFoundException($"Level '{level}' not found.");
        return Parse(entry.Read(), entry.ResourceType);
    }

    /// <param name="resourceType">The WD item's resource type: v4 files carry their magic there instead of inline.</param>
    public static LndFile Parse(byte[] data, int? resourceType)
    {
        var (version, offset) = Magic.Read(data, resourceType, Tag);
        using var r = new BinaryReader(new MemoryStream(data, offset, data.Length - offset));
        var width = r.ReadInt32();
        var height = r.ReadInt32();
        // A border wider than the map closes all of it, so nothing is lost by cutting a broken file's width to the map's: the simulation
        // doubles it (SimWorld.Border). A negative one stays "no border" (-1).
        var margin = Math.Clamp(r.ReadInt32(), -1, Math.Max(Math.Max(width, height), -1));
        var name = ReadString(r);
        int tileSet;
        if (version >= 4)
        {
            r.ReadBytes(15); // constant, meaning unknown
            tileSet = r.ReadByte();
        }
        else
        {
            var tileSetName = ReadString(r);
            tileSet = tileSetName[^1] - '1';
        }

        var n = width * height;
        var heights = ReadUShorts(r, n);
        var tunnel = r.ReadBytes(n);
        var terrain = r.ReadBytes(n);
        var resources = r.ReadBytes(n);
        var waterDefault = r.ReadUInt32();
        var water = ReadUShorts(r, n);
        if (water.Length != n)
            throw new InvalidDataException("LND file is truncated.");

        return new LndFile
        {
            Version = version, Width = width, Height = height, Margin = margin, Name = name, TileSet = Math.Clamp(tileSet, 0, 6),
            Heights = heights, Tunnel = tunnel, Terrain = terrain, Resources = resources, WaterDefault = waterDefault, Water = water,
        };
    }

    internal static string ReadString(BinaryReader r) => Encoding.Latin1.GetString(r.ReadBytes(r.ReadInt32()));

    private static ushort[] ReadUShorts(BinaryReader r, int count)
    {
        var bytes = r.ReadBytes(count * 2);
        var values = new ushort[bytes.Length / 2];
        Buffer.BlockCopy(bytes, 0, values, 0, values.Length * 2);
        return values;
    }
}

/// <summary>Level/terrain files start with the magic 0x0V00TTTT, either inline or moved into the WD item's resource type.</summary>
internal static class Magic
{
    public static (int Version, int PayloadOffset) Read(byte[] data, int? resourceType, int tag)
    {
        if (resourceType is { } rt && (rt & 0xFFFF) == tag)
            return (rt >>> 24, 0);
        if (data.Length >= 4 && BitConverter.ToUInt16(data, 0) == tag && data[2] == 0)
            return (data[3], 4);
        throw new InvalidDataException($"Missing magic 0x{tag:X4}.");
    }
}
