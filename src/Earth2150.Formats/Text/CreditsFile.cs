using System.Text;
using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Text;

/// <summary>A credits section. Groups with no lines (e.g. <c>"- INTRO -"</c>) act as headings; a line of <c>"-"</c> is a spacer.</summary>
public sealed record CreditsGroup(string Title, IReadOnlyList<string> Lines);

/// <summary><c>Language\Credits.txt</c>: localised credits as <c>group TITLE { one name per line }</c> blocks.</summary>
public sealed class CreditsFile
{
    public const string DefaultPath = @"Language\Credits.txt";

    public IReadOnlyList<CreditsGroup> Groups { get; }

    private CreditsFile(List<CreditsGroup> groups) => Groups = groups;

    public static CreditsFile Load(GameFileSystem fs, string path = DefaultPath, Encoding? encoding = null)
    {
        var data = fs.Read(path);
        return Parse((encoding ?? GameEncoding.Detect(data)).GetString(data));
    }

    public static CreditsFile Parse(string text)
    {
        var groups = new List<CreditsGroup>();
        string? title = null;
        List<string>? lines = null;
        var lineNo = 0;
        foreach (var rawLine in text.Split('\n'))
        {
            lineNo++;
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.Trim();
            if (lines is null)
            {
                if (trimmed.Length == 0)
                    continue;
                if (trimmed.StartsWith("group", StringComparison.OrdinalIgnoreCase))
                    title = trimmed["group".Length..].Trim();
                else if (trimmed == "{" && title is not null)
                    lines = [];
                else
                    throw new InvalidDataException($"credits: unexpected '{trimmed}' at line {lineNo}.");
            }
            else if (trimmed == "}")
            {
                groups.Add(new CreditsGroup(title!, lines));
                title = null;
                lines = null;
            }
            else
            {
                lines.Add(trimmed);
            }
        }

        if (lines is not null)
            throw new InvalidDataException("credits: unterminated group at end of file.");

        return new CreditsFile(groups);
    }
}
