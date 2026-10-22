using System.Text;
using System.Text.RegularExpressions;
using Earth2150.Formats.Lnd;
using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Mis;

/// <summary>Player slot: races are 1 UCS, 2 ED, 3 LC.</summary>
public sealed record MisPlayer(int Index, uint Flags, int StartX, int StartY)
{
    public bool Active => (Flags & 1) != 0;
    public int Race => (int)((Flags >> 2) & 3);
}

public sealed record MisMarker(int Id, int X, int Y, int Layer);

/// <summary>
/// A pre-placed object or building. <paramref name="Heading"/> is 256 units per turn, clockwise from north;
/// 64 (east, +x) is a mesh's native orientation.
/// </summary>
public sealed record MisObject(
    int X, int Y, int Layer, int Heading, int Player, int HpPercent, string Type, IReadOnlyList<string> Addons,
    bool IsBuilding, (int X, int Y)? LinkA, (int X, int Y)? LinkB);

/// <summary>Bridge piece; <paramref name="DeckHeight"/> in 8.8 height units; part -1 span, 0..3 end pieces.</summary>
public sealed record MisBridge(string Type, int X, int Y, int Heading, int DeckHeight, int Part);

/// <summary>Level mission data (Levels\*.mis), versions 6 and 7. See docs/formats/MIS.md.</summary>
public sealed partial class MisFile
{
    private const int Tag = 0x444D; // 'M','D'

    public int Version { get; private init; }
    public string LevelId { get; private init; } = "";
    public int Mode { get; private init; }
    public uint TotalResources { get; private init; }
    public int Width { get; private init; }
    public int Height { get; private init; }
    public IReadOnlyList<MisPlayer> Players { get; private init; } = [];
    public IReadOnlyList<MisMarker> Markers { get; private init; } = [];
    public IReadOnlyList<MisObject> Objects { get; private init; } = [];
    public IReadOnlyList<MisBridge> Bridges { get; private init; } = [];

    public static MisFile Load(GameFileSystem fs, string level)
    {
        var entry = fs.Find($"Levels\\{level}.mis") ?? throw new FileNotFoundException($"Mission '{level}' not found.");
        return Parse(entry.Read(), entry.ResourceType);
    }

    public static MisFile Parse(byte[] data, int? resourceType)
    {
        var (version, offset) = Magic.Read(data, resourceType, Tag);
        using var r = new BinaryReader(new MemoryStream(data, offset, data.Length - offset), Encoding.Latin1);
        r.ReadUInt32(); // reserved, always 0
        var levelId = version >= 7 ? new Guid(r.ReadBytes(16)).ToString() : LndFile.ReadString(r);
        var mode = r.ReadByte();
        var totalResources = r.ReadUInt32();
        int width = r.ReadUInt16(), height = r.ReadUInt16();
        r.ReadUInt32(); // always 1

        var players = new List<MisPlayer>(16);
        for (var i = 0; i < 16; i++)
        {
            var flags = r.ReadUInt32();
            var start = r.ReadUInt16();
            players.Add(new MisPlayer(i, flags, start & 0xFF, start >> 8));
        }

        r.ReadUInt16(); // always 0
        var markerCount = r.ReadUInt16();
        var markers = new List<MisMarker>(markerCount);
        for (var i = 0; i < markerCount; i++)
        {
            var id = r.ReadInt32();
            var packed = r.ReadUInt32();
            markers.Add(new MisMarker(id, (int)(packed & 0xFF), (int)((packed >> 8) & 0xFF), (int)(packed >> 16)));
        }

        var objects = new List<MisObject>();
        var bridges = new List<MisBridge>();
        while (r.BaseStream.Position + 4 <= r.BaseStream.Length)
        {
            var length = r.ReadInt32();
            if (length <= 0)
                break;
            ParseRecord(Encoding.Latin1.GetString(r.ReadBytes(length)), objects, bridges);
        }

        return new MisFile
        {
            Version = version, LevelId = levelId, Mode = mode, TotalResources = totalResources, Width = width, Height = height,
            Players = players, Markers = markers, Objects = objects, Bridges = bridges,
        };
    }

    private static void ParseRecord(string line, List<MisObject> objects, List<MisBridge> bridges)
    {
        if (line.StartsWith("bridge ", StringComparison.Ordinal))
        {
            var bridge = BridgeRecord().Match(line);
            if (!bridge.Success)
                throw new InvalidDataException($"Unrecognised bridge record '{line}'.");
            int I(int g) => int.Parse(bridge.Groups[g].Value);
            bridges.Add(new MisBridge(bridge.Groups[1].Value, I(2), I(3), I(4), I(5), I(6)));
            return;
        }

        var match = ObjectRecord().Match(line);
        if (!match.Success)
            throw new InvalidDataException($"Unrecognised MIS record '{line}'.");

        var ints = match.Groups[1].Value.Split(", ").Select(int.Parse).ToArray();
        var addons = match.Groups[3].Success
            ? match.Groups[3].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            : [];
        var building = ints.Length >= 13;
        (int, int)? Link(int i) => building && ints[i] >= 0 ? (ints[i], ints[i + 1]) : null;
        objects.Add(new MisObject(ints[0], ints[1], ints[2], ints[3], ints[4], ints[5], match.Groups[2].Value, addons,
            building, Link(9), Link(11)));
    }

    [GeneratedRegex(@"^(-?\d+(?:, -?\d+)*) ([A-Za-z0-9_]+)(?: # (.*))?$")]
    private static partial Regex ObjectRecord();

    [GeneratedRegex(@"^bridge ([A-Za-z0-9_]+) (-?\d+), (-?\d+), (-?\d+), (-?\d+), (-?\d+)$")]
    private static partial Regex BridgeRecord();
}
