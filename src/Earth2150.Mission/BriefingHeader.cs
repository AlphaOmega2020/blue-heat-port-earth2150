using System.Text.RegularExpressions;

namespace Earth2150.Mission;

/// <summary>
/// The mail-style header block a briefing starts with, found by its layout instead of its words: the first lines of the
/// text that read "Label:  value" (a single word before the colon). The German release writes "From:/To:/Subject:" in
/// the UCS and ED briefings and "Versenderin:/Empfängerin:/Themenkomplex:" in the LC ones; other releases use their own
/// words, so no label is matched by name. Sender is the first value, subject the third.
/// </summary>
public static partial class BriefingHeader
{
    /// <summary>The header values in order (sender, recipient, subject, ...); empty when the text has fewer than two.</summary>
    public static IReadOnlyList<string> Values(string text)
    {
        var values = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            if (values.Count == 0 && string.IsNullOrWhiteSpace(line))
                continue;
            var m = HeaderLine().Match(line);
            if (!m.Success)
                break;
            values.Add(m.Groups[1].Value.Trim());
        }

        return values.Count >= 2 ? values : [];
    }

    /// <summary>Who the briefing is from, or null when it has no header block.</summary>
    public static string? Sender(string text) => Values(text) is { Count: > 0 } values ? values[0] : null;

    /// <summary>The subject line (third header value), or null.</summary>
    public static string? Subject(string text) => Values(text) is { Count: >= 3 } values ? values[2] : null;

    // A word of letters (any script; French "À" has one), an optional space before the colon (French "De :"), the value.
    [GeneratedRegex(@"^\s*\p{L}{1,20} ?:[ \t]+(\S.*?)\s*$")]
    private static partial Regex HeaderLine();
}
