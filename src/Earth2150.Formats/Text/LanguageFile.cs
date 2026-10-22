using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;
using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Text;

/// <summary>
/// The localisation string table <c>Language\language.lan</c>: maps ids such as <c>translateMission111</c>
/// to display text in one language (an install ships exactly one; the GOG copy here is German).
/// <para>
/// Layout (little endian): <c>"LAN\0"</c>, int32 version (1), int32 count, then <c>count</c> pairs of
/// length-prefixed strings (int32 byte length, no terminator): id, value. Ids are ASCII; values are in the
/// release's code page (1252 here; detected, see <see cref="GameEncoding.Detect"/>) with <c>\n</c> line breaks, <c>&amp;</c> accelerator markers, printf tokens (<c>%d</c>, <c>%s</c>)
/// and positional placeholders <c>&lt;%0&gt;</c>..<c>&lt;%4&gt;</c> (e.g. the player name in briefings).
/// </para>
/// </summary>
public sealed partial class LanguageFile
{
    public const string DefaultPath = @"Language\language.lan";
    private static ReadOnlySpan<byte> Magic => "LAN\0"u8;

    private readonly Dictionary<string, string> _map;

    public int Version { get; }

    /// <summary>All entries in file order.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Entries { get; }

    public int Count => Entries.Count;

    private LanguageFile(int version, List<KeyValuePair<string, string>> entries)
    {
        Version = version;
        Entries = entries;
        _map = new Dictionary<string, string>(entries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, value) in entries)
            _map.TryAdd(id, value);
    }

    /// <summary>A table without entries, for an install that lacks language.lan: every lookup falls back.</summary>
    public static LanguageFile Empty { get; } = new(1, []);

    public static bool IsLanguageFile(ReadOnlySpan<byte> data) => data.Length >= 12 && data[..4].SequenceEqual(Magic);

    /// <summary>
    /// Debug hook applied to every value when a file is parsed (the game's <c>--lang-test=upper</c> sets
    /// <see cref="ToUpperKeepingTokens"/>, so captures show which texts come from the game data).
    /// </summary>
    public static Func<string, string>? TestTransform { get; set; }

    /// <summary>The code page the values were decoded with (given, or detected from the values: <see cref="GameEncoding.Detect"/>).</summary>
    public Encoding TextEncoding { get; private init; } = GameEncoding.Default;

    public static LanguageFile Parse(ReadOnlySpan<byte> data, Encoding? encoding = null)
    {
        if (!IsLanguageFile(data))
            throw new InvalidDataException("Not a LAN file (missing 'LAN\\0' magic).");

        var version = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        var count = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        if (count < 0)
            throw new InvalidDataException($"LAN: invalid entry count {count}.");

        // Ids are ASCII; the values' code page depends on the release (1250 Polish/Czech, 1251 Russian, else 1252).
        var pos = 12;
        var raw = new List<(string Id, int Start, int Length)>(count);
        var values = new MemoryStream();
        for (var i = 0; i < count; i++)
        {
            var id = Encoding.ASCII.GetString(ReadBytes(data, ref pos, i));
            var start = pos + 4;
            var value = ReadBytes(data, ref pos, i);
            raw.Add((id, start, value.Length));
            values.Write(value);
            values.WriteByte((byte)'\n');
        }

        if (pos != data.Length)
            throw new InvalidDataException($"LAN: {data.Length - pos} trailing bytes after {count} entries.");

        encoding ??= GameEncoding.Detect(values.GetBuffer().AsSpan(0, (int)values.Length));
        var transform = TestTransform;
        var entries = new List<KeyValuePair<string, string>>(count);
        foreach (var (id, start, length) in raw)
        {
            var value = encoding.GetString(data.Slice(start, length));
            entries.Add(new KeyValuePair<string, string>(id, transform != null ? transform(value) : value));
        }

        return new LanguageFile(version, entries) { TextEncoding = encoding };
    }

    public static LanguageFile Load(GameFileSystem fs, string path = DefaultPath, Encoding? encoding = null) =>
        Parse(fs.Read(path), encoding);

    public bool Contains(string id) => _map.ContainsKey(id);

    public bool TryGet(string id, [NotNullWhen(true)] out string? value) => _map.TryGetValue(id, out value);

    /// <summary>Localised text for <paramref name="id"/> (case-insensitive), or the id itself when missing so gaps stay visible.</summary>
    public string Get(string id) => _map.TryGetValue(id, out var value) ? value : id;

    /// <summary>Localised text, or <c>null</c> when the id is unknown.</summary>
    public string? GetOrNull(string id) => _map.GetValueOrDefault(id);

    public string this[string id] => Get(id);

    /// <summary>Removes Windows accelerator markers: <c>"&amp;Zurück"</c> → <c>"Zurück"</c>, <c>"&amp;&amp;"</c> → <c>"&amp;"</c>.</summary>
    public static string StripAccelerator(string text)
    {
        if (!text.Contains('&'))
            return text;

        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '&' && i + 1 < text.Length)
                i++;
            else if (text[i] == '&')
                continue;
            sb.Append(text[i]);
        }

        return sb.ToString();
    }

    /// <summary>The accelerator key (character after a single <c>&amp;</c>), upper-cased, or <c>null</c>.</summary>
    public static char? GetAccelerator(string text)
    {
        for (var i = 0; i < text.Length - 1; i++)
        {
            if (text[i] != '&')
                continue;
            if (text[i + 1] != '&')
                return char.ToUpperInvariant(text[i + 1]);
            i++;
        }

        return null;
    }

    /// <summary>Substitutes positional placeholders <c>&lt;%N&gt;</c> with <paramref name="args"/>[N]. printf tokens are left alone.</summary>
    public static string FormatPlaceholders(string template, params object?[] args) =>
        PlaceholderRegex().Replace(template, m =>
        {
            var index = int.Parse(m.Groups[1].ValueSpan);
            return index < args.Length ? Convert.ToString(args[index], System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty : m.Value;
        });

    [GeneratedRegex(@"<%(\d+)>")]
    private static partial Regex PlaceholderRegex();

    private static ReadOnlySpan<byte> ReadBytes(ReadOnlySpan<byte> data, ref int pos, int index)
    {
        if (pos + 4 > data.Length)
            throw new InvalidDataException($"LAN: truncated length at entry {index}.");
        var length = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]);
        pos += 4;
        if (length < 0 || pos + length > data.Length)
            throw new InvalidDataException($"LAN: invalid string length {length} at entry {index}.");
        var bytes = data.Slice(pos, length);
        pos += length;
        return bytes;
    }

    /// <summary>
    /// Upper-cases a value for <c>--lang-test=upper</c> but keeps printf tokens (<c>%d</c>, <c>%s</c>, <c>%02d</c>) and
    /// placeholders (<c>&lt;%0&gt;</c>) working.
    /// </summary>
    public static string ToUpperKeepingTokens(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '%')
            {
                // Copy the token as it is: flags, width and the conversion letter.
                sb.Append(c);
                while (i + 1 < text.Length && (char.IsDigit(text[i + 1]) || text[i + 1] is '-' or '.' or '+' or ' ' or '#'))
                    sb.Append(text[++i]);
                if (i + 1 < text.Length && char.IsLetter(text[i + 1]))
                    sb.Append(text[++i]);
                continue;
            }

            sb.Append(char.ToUpperInvariant(c));
        }

        return sb.ToString();
    }

    /// <summary>
    /// The language of the values as an ISO 639-1 code (de, en, fr, pl, cs, ru, it, es, hu), guessed from common short
    /// words; "" when unsure. Only for diagnostics and language-specific cosmetics, never for game logic.
    /// </summary>
    public string GuessLanguage()
    {
        var scores = new Dictionary<string, int>();
        foreach (var (_, value) in Entries)
        {
            foreach (var word in value.Split([' ', '\n', ',', '.', '!', '?', ':', ';', '"', '(', ')'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (word.Length <= 4 && CommonWords.TryGetValue(word.ToLowerInvariant(), out var languages))
                {
                    foreach (var language in languages)
                        scores[language] = scores.GetValueOrDefault(language) + 1;
                }
            }
        }

        var best = scores.OrderByDescending(s => s.Value).FirstOrDefault();
        var second = scores.Where(s => s.Key != best.Key).Select(s => s.Value).DefaultIfEmpty(0).Max();
        return best.Value >= 50 && best.Value > second * 3 / 2 ? best.Key : "";
    }

    private static readonly Dictionary<string, string[]> CommonWords = BuildCommonWords(new()
    {
        ["de"] = "der die das und nicht ist wir mit den ein eine sie auf für",
        ["en"] = "the and you to of is are we our your with this for",
        ["fr"] = "le la les et des vous nous est une pour dans pas du au aux sur qui avec",
        ["pl"] = "i w nie na się jest z do że to jak już dla są lub oraz jej tym też przy",
        ["cs"] = "a se je na že to v jsme jste aby už",
        ["ru"] = "и в не на что это мы вы с для по к из от как но все его их уже так",
        ["it"] = "il di che e non è per una sono gli",
        ["es"] = "el de que y los las es una para no",
        ["hu"] = "a az és hogy nem egy van meg",
    });

    private static Dictionary<string, string[]> BuildCommonWords(Dictionary<string, string> lists)
    {
        var words = new Dictionary<string, List<string>>();
        foreach (var (language, list) in lists)
        {
            foreach (var word in list.Split(' '))
            {
                if (!words.TryGetValue(word, out var languages))
                    words[word] = languages = [];
                languages.Add(language);
            }
        }

        return words.ToDictionary(w => w.Key, w => w.Value.ToArray());
    }
}
