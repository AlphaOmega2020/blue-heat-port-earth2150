using System.Globalization;
using System.Text;
using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Text;

/// <summary>One subtitle cue. <see cref="Time"/> is a fraction (0..1) of the clip duration (inferred: values stay ≤ 0.83
/// while clips last 25–46 s). A blank <see cref="Text"/> clears the subtitle.</summary>
public sealed record SubtitleLine(float Time, string Text)
{
    public bool IsBlank => string.IsNullOrWhiteSpace(Text);
}

/// <summary>Subtitles of one cutscene video (<c>Video\CSxxx.wd1</c>). <see cref="PosY"/> is 0 or 1 (probably top/bottom placement).</summary>
public sealed record CutsceneSubtitles(string Name, int PosY, IReadOnlyList<SubtitleLine> Lines)
{
    /// <summary>The subtitle visible at <paramref name="normalizedTime"/> (0..1 of the clip), or <c>null</c>.</summary>
    public string? TextAt(float normalizedTime)
    {
        SubtitleLine? current = null;
        foreach (var line in Lines)
        {
            if (line.Time > normalizedTime)
                break;
            current = line;
        }

        return current is null || current.IsBlank ? null : current.Text;
    }
}

/// <summary>
/// <c>Language\subtitles.txt</c>: news-reel subtitles for the CSxxx cutscenes. Plain text, <c>//</c> comments:
/// <code>
/// cutscene CS101
/// {
///     PosY 0
///     text 0.15,"Heute früh wurde ..."
///     text 0.35," "
/// }
/// </code>
/// Quoted text may itself contain a plain <c>"</c> (closing a German „quote), so the value runs to the last quote on the line.
/// </summary>
public sealed class SubtitleFile
{
    public const string DefaultPath = @"Language\subtitles.txt";

    public IReadOnlyDictionary<string, CutsceneSubtitles> Cutscenes { get; }

    private SubtitleFile(Dictionary<string, CutsceneSubtitles> cutscenes) => Cutscenes = cutscenes;

    public CutsceneSubtitles? Find(string cutscene) => Cutscenes.GetValueOrDefault(cutscene);

    public static SubtitleFile Load(GameFileSystem fs, string path = DefaultPath, Encoding? encoding = null)
    {
        var data = fs.Read(path);
        return Parse((encoding ?? GameEncoding.Detect(data)).GetString(data));
    }

    public static SubtitleFile Parse(string text)
    {
        var result = new Dictionary<string, CutsceneSubtitles>(StringComparer.OrdinalIgnoreCase);
        string? name = null;
        var posY = 0;
        var lines = new List<SubtitleLine>();
        var lineNo = 0;
        foreach (var rawLine in text.Split('\n'))
        {
            lineNo++;
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal) || line == "{")
                continue;

            if (line.StartsWith("cutscene", StringComparison.OrdinalIgnoreCase))
            {
                name = line["cutscene".Length..].Trim();
                posY = 0;
                lines = [];
            }
            else if (line == "}")
            {
                if (name is null)
                    throw new InvalidDataException($"subtitles: '}}' without cutscene at line {lineNo}.");
                result[name] = new CutsceneSubtitles(name, posY, lines);
                name = null;
            }
            else if (line.StartsWith("PosY", StringComparison.OrdinalIgnoreCase))
            {
                posY = int.Parse(line["PosY".Length..].Trim(), CultureInfo.InvariantCulture);
            }
            else if (line.StartsWith("text", StringComparison.OrdinalIgnoreCase))
            {
                var comma = line.IndexOf(',');
                var open = line.IndexOf('"');
                var close = line.LastIndexOf('"');
                if (comma < 0 || open < 0 || close <= open)
                    throw new InvalidDataException($"subtitles: malformed text line {lineNo}: {line}");
                var time = float.Parse(line.AsSpan(4, comma - 4).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);
                lines.Add(new SubtitleLine(time, line[(open + 1)..close].Trim()));
            }
            else
            {
                throw new InvalidDataException($"subtitles: unknown statement at line {lineNo}: {line}");
            }
        }

        return new SubtitleFile(result);
    }
}
