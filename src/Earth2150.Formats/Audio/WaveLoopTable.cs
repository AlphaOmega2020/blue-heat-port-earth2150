using System.Globalization;
using System.Text;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Audio;

/// <summary>
/// One <c>waveloop.inf</c> line: <c>wave path, number, number</c>. The numbers are read as loop start and loop
/// length in seconds (the second value is smaller than the first, so it cannot be an absolute end). Unverified:
/// the only line in every shipped copy is commented out and names a wave that does not exist.
/// </summary>
public sealed record WaveLoopEntry(string WavePath, float LoopStart, float LoopLength, bool Disabled);

/// <summary>
/// <c>Sounds\waveloop.inf</c>: per-wave loop overrides. Plain text, one <c>path,start,length</c> per line,
/// <c>//</c> disables a line. Every shipped version (Sounds.wd and Update002–007) is the single disabled line
/// <c>//units\s_dd.wav,1.280,0.674</c>, so in practice the table is empty and looping is decided by game code.
/// </summary>
public sealed class WaveLoopTable
{
    public const string DefaultPath = @"Sounds\waveloop.inf";

    /// <summary>Active entries (what the engine would apply).</summary>
    public IReadOnlyList<WaveLoopEntry> Entries { get; }

    /// <summary>Commented-out lines that still parse as entries (kept for documentation).</summary>
    public IReadOnlyList<WaveLoopEntry> DisabledEntries { get; }

    private WaveLoopTable(List<WaveLoopEntry> entries, List<WaveLoopEntry> disabled)
    {
        Entries = entries;
        DisabledEntries = disabled;
    }

    public static WaveLoopTable Empty { get; } = new([], []);

    public WaveLoopEntry? Find(string wavePath) =>
        Entries.FirstOrDefault(e => string.Equals(e.WavePath, wavePath, StringComparison.OrdinalIgnoreCase));

    public static WaveLoopTable Load(GameFileSystem fs, string path = DefaultPath, Encoding? encoding = null) =>
        fs.Exists(path) ? Parse((encoding ?? GameEncoding.Default).GetString(fs.Read(path))) : Empty;

    public static WaveLoopTable Parse(string text)
    {
        var entries = new List<WaveLoopEntry>();
        var disabled = new List<WaveLoopEntry>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            var isDisabled = line.StartsWith("//", StringComparison.Ordinal);
            if (isDisabled)
                line = line[2..].Trim();

            var parts = line.Split(',');
            if (parts.Length == 3 &&
                float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var start) &&
                float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var length))
            {
                (isDisabled ? disabled : entries).Add(new WaveLoopEntry(parts[0].Trim(), start, length, isDisabled));
            }
            else if (!isDisabled)
            {
                throw new InvalidDataException($"waveloop.inf: malformed line '{rawLine.Trim()}'.");
            }
        }

        return new WaveLoopTable(entries, disabled);
    }
}
