using System.Globalization;
using System.Text;
using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Lnd;

/// <summary>
/// One point of a tunnel wall cross-section, bottom to top: <see cref="X"/> how far the wall lies behind the tunnel
/// cell's edge (into the rock), <see cref="Z"/> height above the floor (cells), <see cref="V"/> wall texture coordinate
/// (0 at the floor, 1 at the rim), <see cref="Light"/> brightness and <see cref="Alpha"/> (meaning unconfirmed).
/// </summary>
public readonly record struct TunnelPoint(float X, float Z, float V, float Light, float Alpha);

/// <summary>A coloured light of a tunnel profile (<c>Light1</c>/<c>Light2</c>): offset behind the edge, height and colour.</summary>
public readonly record struct TunnelLight(float X, float Z, float R, float G, float B);

/// <summary>Wall cross-section and lights of one tunnel id.</summary>
public sealed record TunnelProfile(int Id, IReadOnlyList<TunnelPoint> Points, IReadOnlyList<TunnelLight> Lights)
{
    /// <summary>Height of the wall's rim above the floor.</summary>
    public float Top => Points.Count == 0 ? 1f : Points[^1].Z;
}

/// <summary>
/// <c>Terrains\Tunnels.atd</c>: the wall profiles of the underground layer, keyed by the LND tunnel id
/// (docs/formats/LND.md §2.6). The file is plain text:
/// <code>
/// Tunnels { Tunnel 16 { Light1 x, z, r, g, b   Light2 ...   Point nr, x, z, textureZ, light, transparency ... } ... }
/// </code>
/// Only some ids are defined (the families' first one or two); <see cref="Get"/> resolves the others to the closest
/// lower id of the same family. Textures come from <c>Textures\TunnelWall/TunnelFloor/TunnelCeiling.tex</c>, which hold
/// one frame per id (64 each).
/// </summary>
public sealed class TunnelProfiles
{
    public const string Path = @"Terrains\Tunnels.atd";

    /// <summary>Used for ids without any defined profile in their family: a plain cave wall, 1.5 cells high.</summary>
    public static readonly TunnelProfile Fallback = new(-1,
    [
        new(0f, 0f, 0f, 0.9f, 0.5f), new(0.2f, 0.1f, 0.15f, 0.8f, 0.5f), new(0.3f, 0.3f, 0.35f, 0.6f, 0.5f),
        new(0.2f, 0.6f, 0.5f, 0.8f, 0.5f), new(0.2f, 1.2f, 0.85f, 0.5f, 0.5f), new(0f, 1.5f, 1f, 0.9f, 0.5f),
    ], []);

    private readonly Dictionary<int, TunnelProfile> _defined;

    private TunnelProfiles(Dictionary<int, TunnelProfile> defined) => _defined = defined;

    /// <summary>Profiles defined in the file, by id.</summary>
    public IReadOnlyDictionary<int, TunnelProfile> Defined => _defined;

    public static TunnelProfiles Load(GameFileSystem fs) => Parse(Encoding.Latin1.GetString(fs.Read(Path)));

    public static TunnelProfiles Parse(string text)
    {
        var profiles = new Dictionary<int, TunnelProfile>();
        int? id = null;
        var points = new List<(int Number, TunnelPoint Point)>();
        var lights = new List<TunnelLight>();

        void Finish()
        {
            if (id is { } done)
                profiles[done] = new TunnelProfile(done, points.OrderBy(p => p.Number).Select(p => p.Point).ToList(), lights.ToList());
            id = null;
            points.Clear();
            lights.Clear();
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = raw;
            var comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0)
                line = line[..comment];
            line = line.Trim();
            if (line.Length == 0)
                continue;

            var space = line.IndexOfAny([' ', '\t']);
            var keyword = space < 0 ? line : line[..space];
            var values = space < 0 ? [] : Numbers(line[(space + 1)..]);
            switch (keyword)
            {
                case "Tunnel" when values.Length >= 1:
                    Finish();
                    id = (int)values[0];
                    break;
                case "Point" when id != null && values.Length >= 6:
                    points.Add(((int)values[0], new TunnelPoint(values[1], values[2], values[3], values[4], values[5])));
                    break;
                case "Light1" or "Light2" when id != null && values.Length >= 5:
                    lights.Add(new TunnelLight(values[0], values[1], values[2], values[3], values[4]));
                    break;
                case "}" when id != null:
                    Finish();
                    break;
            }
        }

        Finish();
        return new TunnelProfiles(profiles);
    }

    /// <summary>
    /// The profile of a tunnel id: its own, else the closest lower defined id of its family (ids come in families of
    /// four; the file defines only the first one or two), else <see cref="Fallback"/>.
    /// </summary>
    public TunnelProfile Get(int id)
    {
        for (var candidate = id; candidate >= (id & ~3); candidate--)
        {
            if (_defined.TryGetValue(candidate, out var profile))
                return profile;
        }

        return Fallback;
    }

    private static float[] Numbers(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0f)
            .ToArray();
}
