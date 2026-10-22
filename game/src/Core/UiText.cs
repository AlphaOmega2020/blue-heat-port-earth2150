using System.Globalization;
using System.Text;

namespace Earth2150.Core;

/// <summary>
/// The port's own texts in the player's language (Optionen › „Sprache der Oberfläche“), gettext style: German is the
/// source text and the default, and code passes the German literal to get the translation, so a text without an entry
/// stays German. <see cref="L"/> translates a text, <see cref="F"/> a composite format with placeholders
/// (<c>UiText.F("{0} von {1} Dateien umgewandelt", done, total)</c>; whole sentences, never stitched from parts),
/// <see cref="P"/> a text with a count in the language's plural form (<c>UiText.P("{0} Mission", "{0} Missionen", n)</c>),
/// and <see cref="N"/> only marks a literal that is stored first and translated later with <see cref="L"/> (tables built
/// once, texts handed through layers). The tables are <c>game/i18n/&lt;code&gt;.po</c> (en, fr, pl, ru), loaded by
/// <see cref="Select"/> (UiText.Godot.cs). Texts of the game itself (language.lan through MenuText.T, briefings, unit
/// names) are not translated here: they follow the install's language. Log lines stay English and are never wrapped.
/// <para>This part is Godot-free so the tests can compile it: tests/Earth2150.Mission.Tests/UiTextTests.cs checks
/// that every wrapped literal has an entry in every table, that no entry is unused, that placeholders match and that
/// each plural entry has its language's number of forms.</para>
/// </summary>
public static partial class UiText
{
    public const string German = "de";
    public const string English = "en";
    public const string French = "fr";
    public const string Polish = "pl";
    public const string Russian = "ru";

    /// <summary>The option value "follow the install" (<c>[interface] language = auto</c>, <c>--ui-lang=auto</c>).</summary>
    public const string Auto = "auto";

    /// <summary>The UI languages: code and the language's name in itself (shown like that in every UI language).</summary>
    public static readonly (string Code, string Name)[] Languages =
        [(German, "Deutsch"), (English, "English"), (French, "Français"), (Polish, "Polski"), (Russian, "Русский")];

    private static PoCatalog? _catalog;
    private static PoCatalog? _fallback;

    /// <summary>Number formats (declared before <see cref="Culture"/>, whose initializer reads them).</summary>
    private static readonly CultureInfo GermanNumbers = CreateNumbers(".", ",");
    private static readonly CultureInfo EnglishNumbers = CreateNumbers(",", ".");
    /// <summary>
    /// French, Polish and Russian: a space between thousands and a decimal comma („20 000“, „1,5“). The space is
    /// U+00A0 (no-break): the menus' and HUD's Bahnschrift lacks the narrow no-break space U+202F that French typesetting
    /// prefers (Segoe UI, Arial and DejaVu Sans have both).
    /// </summary>
    private static readonly CultureInfo SpaceNumbers = CreateNumbers("\u00A0", ",");

    /// <summary>Current UI language code (one of <see cref="Languages"/>).</summary>
    public static string Language { get; private set; } = German;

    public static bool IsGerman => Language == German;

    /// <summary>Number format of the UI language: German „20.000“ and „1,5“, English "20,000" and "1.5", fr/pl/ru „20 000“ and „1,5“.</summary>
    public static CultureInfo Culture { get; private set; } = GermanNumbers;

    /// <summary>Raised after <see cref="Use"/> switched the language.</summary>
    public static event Action? Changed;

    /// <summary>The text in the UI language (the German text itself when German is on or no table has it).</summary>
    public static string L(string german)
    {
        if (string.IsNullOrEmpty(german) || Language == German)
            return german;
        if (_catalog != null && _catalog.Texts.TryGetValue(german, out var text))
            return text;
        return _fallback != null && _fallback.Texts.TryGetValue(german, out text) ? text : german;
    }

    /// <summary>A composite format ("{0} von {1}") translated, then filled in with the UI language's number format.</summary>
    public static string F(string germanFormat, params object?[] args) => string.Format(Culture, L(germanFormat), args);

    /// <summary>
    /// A text with a count, in the plural form the UI language uses for <paramref name="n"/> (German and English: one
    /// form for 1, one for the rest; French: 0 and 1 alike; Polish and Russian: three forms), filled in like
    /// <see cref="F"/>. <paramref name="args"/> are the format's arguments; without any, <paramref name="n"/> is {0}.
    /// The table entry is keyed by the singular (gettext's msgid / msgid_plural / msgstr[i]).
    /// </summary>
    public static string P(string germanSingular, string germanPlural, long n, params object?[] args) =>
        string.Format(Culture, PluralFormat(germanSingular, germanPlural, n), args.Length == 0 ? [n] : args);

    /// <summary>Marks a German literal for the tables without translating it now (translate later with <see cref="L"/>).</summary>
    public static string N(string german) => german;

    /// <summary>The reference table whose msgids are every text the port knows (the English table; set when tables load).</summary>
    private static PoCatalog? _reference;

    /// <summary>
    /// Whether the port's tables have this German source text. <c>MenuText.T</c> uses it to tell the port's fallback
    /// for one of the original's terms (known: translated in every UI language) from game data such as level ids or
    /// computed names (unknown: the install's text stays).
    /// </summary>
    public static bool Knows(string german) =>
        !string.IsNullOrEmpty(german) && _reference != null && (_reference.Texts.ContainsKey(german) || _reference.Plurals.ContainsKey(german));

    /// <summary>Sets the reference table for <see cref="Knows"/> (the English table; the Godot side does it when tables load).</summary>
    public static void UseReference(PoCatalog? reference) => _reference = reference;

    /// <summary>Whole number with the UI language's thousands separator („20.000“ / "20,000" / „20 000“).</summary>
    public static string Number(long value) => value.ToString("#,0", Culture);

    /// <summary>The format of <see cref="P"/> for <paramref name="n"/>, before the arguments are filled in.</summary>
    public static string PluralFormat(string germanSingular, string germanPlural, long n)
    {
        if (Language != German)
        {
            if (_catalog != null && _catalog.TryPlural(germanSingular, PluralCount(Language), out var forms))
                return forms[PluralIndex(Language, n)];
            if (_fallback != null && _fallback.TryPlural(germanSingular, PluralCount(English), out forms))
                return forms[PluralIndex(English, n)];
        }

        return PluralIndex(German, n) == 0 ? germanSingular : germanPlural;
    }

    /// <summary>Number of plural forms of a language (gettext's nplurals).</summary>
    public static int PluralCount(string language) => language is Polish or Russian ? 3 : 2;

    /// <summary>
    /// The plural form a language uses for <paramref name="n"/> (gettext's plural formula): German and English
    /// <c>n != 1</c>; French <c>n > 1</c>; Polish 1 / 2–4, 22–24 … / the rest; Russian 1, 21, 31 … (not 11) / 2–4, 22–24 …
    /// (not 12–14) / the rest.
    /// </summary>
    public static int PluralIndex(string language, long n)
    {
        n = Math.Abs(n);
        var few = n % 10 is >= 2 and <= 4 && (n % 100 < 10 || n % 100 >= 20);
        return language switch
        {
            French => n > 1 ? 1 : 0,
            Polish => n == 1 ? 0 : few ? 1 : 2,
            Russian => n % 10 == 1 && n % 100 != 11 ? 0 : few ? 1 : 2,
            _ => n != 1 ? 1 : 0,
        };
    }

    /// <summary>The gettext "Plural-Forms" header of a language (the formula <see cref="PluralIndex"/> implements).</summary>
    public static string PluralFormsHeader(string language) => language switch
    {
        French => "nplurals=2; plural=(n > 1);",
        Polish => "nplurals=3; plural=(n==1 ? 0 : n%10>=2 && n%10<=4 && (n%100<10 || n%100>=20) ? 1 : 2);",
        Russian => "nplurals=3; plural=(n%10==1 && n%100!=11 ? 0 : n%10>=2 && n%10<=4 && (n%100<10 || n%100>=20) ? 1 : 2);",
        _ => "nplurals=2; plural=(n != 1);",
    };

    /// <summary>
    /// Switches the language: <paramref name="catalog"/> is its table (null for German), <paramref name="fallback"/>
    /// the table used for entries it lacks (English for French, Polish and Russian).
    /// </summary>
    public static void Use(string language, PoCatalog? catalog, PoCatalog? fallback = null)
    {
        var changed = language != Language;
        Language = language;
        _catalog = language == German ? null : catalog;
        _fallback = language == German ? null : fallback;
        Culture = CultureOf(language);
        if (changed)
            Changed?.Invoke();
    }

    /// <summary>The number format of a UI language.</summary>
    public static CultureInfo CultureOf(string language) => language switch
    {
        German => GermanNumbers,
        French or Polish or Russian => SpaceNumbers,
        _ => EnglishNumbers,
    };

    private static CultureInfo CreateNumbers(string group, string decimals)
    {
        // Built from the invariant culture, so it does not depend on the system's culture data.
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        var format = culture.NumberFormat;
        format.NumberDecimalSeparator = format.PercentDecimalSeparator = format.CurrencyDecimalSeparator = decimals;
        format.NumberGroupSeparator = format.PercentGroupSeparator = format.CurrencyGroupSeparator = group;
        return culture;
    }

    // ------------------------------------------------------------------ choosing the language

    /// <summary>Whether <paramref name="code"/> is one of <see cref="Languages"/>.</summary>
    public static bool IsSupported(string? code) => code != null && Array.Exists(Languages, l => l.Code == code);

    /// <summary>A language's name in itself („Deutsch“, "English", „Français“, „Polski“, „Русский“); the code when unknown.</summary>
    public static string NameOf(string code) => Array.Find(Languages, l => l.Code == code) is { Name: { } name } ? name : code;

    /// <summary>
    /// The ISO 639-1 code of a language tag or name: "de", "de-DE", "pl_PL", "German", "Deutsch", "Russian", "русский"
    /// → "de", "de", "pl", "de", "de", "ru", "ru"; "" when unknown. Names cover GOG's info file ("language": "German").
    /// </summary>
    public static string LanguageCodeOf(string? tagOrName)
    {
        var value = (tagOrName ?? "").Trim().ToLowerInvariant();
        if (value.Length == 0)
            return "";
        var named = value switch
        {
            "german" or "deutsch" => German,
            "english" => English,
            "french" or "français" or "francais" => French,
            "polish" or "polski" => Polish,
            "russian" or "русский" => Russian,
            "czech" or "čeština" or "cestina" => "cs",
            "italian" or "italiano" => "it",
            "spanish" or "español" or "espanol" => "es",
            "hungarian" or "magyar" => "hu",
            _ => null,
        };
        if (named != null)
            return named;
        var code = value.Split('-', '_', '.', '@')[0];
        return code.Length is 2 or 3 && code.All(char.IsAsciiLetterLower) ? code : "";
    }

    /// <summary>
    /// The UI language of the option "Automatisch": the install's language (<paramref name="installLanguage"/>, from
    /// GOG's info file or language.lan), else the system's (<paramref name="systemLanguage"/>); one the port does not
    /// have becomes English.
    /// </summary>
    public static string Detect(string? installLanguage, string? systemLanguage)
    {
        var install = LanguageCodeOf(installLanguage);
        var code = install.Length > 0 ? install : LanguageCodeOf(systemLanguage);
        return IsSupported(code) ? code : English;
    }

    // ------------------------------------------------------------------ .po files

    /// <summary>Reads a gettext .po file (see <see cref="PoCatalog.Parse"/>).</summary>
    public static PoCatalog ParsePo(string text) => PoCatalog.Parse(text);

    /// <summary>The content of a "…" line of a .po file with its escapes resolved.</summary>
    public static string Unquote(string quoted)
    {
        quoted = quoted.Trim();
        if (quoted.Length < 2 || quoted[0] != '"' || quoted[^1] != '"')
            return "";
        var sb = new StringBuilder(quoted.Length);
        for (var i = 1; i < quoted.Length - 1; i++)
        {
            var c = quoted[i];
            if (c == '\\' && i + 1 < quoted.Length - 1)
            {
                c = quoted[++i];
                sb.Append(c switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => c });
                continue;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>A text as a "…" .po string (escapes for \, ", newline and tab).</summary>
    public static string Quote(string text) =>
        "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\t", "\\t").Replace("\r", "\\r") + "\"";
}

/// <summary>One entry of a .po file: msgid (the German text), optional msgid_plural, msgstr or msgstr[0..n].</summary>
public sealed record PoEntry(string Id, string? IdPlural, string Text, IReadOnlyList<string> Forms, IReadOnlyList<string> References, int Line)
{
    public bool IsPlural => IdPlural != null;
}

/// <summary>
/// A gettext .po file: the header, every entry in file order (<see cref="Entries"/>, also those without a translation)
/// and the lookup tables of the translated ones: <see cref="Texts"/> (msgid → msgstr) and <see cref="Plurals"/>
/// (msgid → msgstr[0..n]). Strings may continue on following "…" lines and use the C escapes \n \t \" \\. Lines that are
/// not understood are listed in <see cref="Errors"/> (the tests require none).
/// </summary>
public sealed class PoCatalog
{
    public List<PoEntry> Entries { get; } = [];
    public Dictionary<string, string> Texts { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string[]> Plurals { get; } = new(StringComparer.Ordinal);
    public List<string> Errors { get; } = [];

    /// <summary>The header's msgstr (the entry with the empty msgid): "Language: fr\nPlural-Forms: …".</summary>
    public string Header { get; private set; } = "";

    /// <summary>A header field ("Language", "Plural-Forms"), or "" when absent.</summary>
    public string HeaderValue(string name)
    {
        foreach (var line in Header.Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                return line[(colon + 1)..].Trim();
        }

        return "";
    }

    /// <summary>The translated plural forms of <paramref name="id"/> when there are exactly <paramref name="count"/>, all non-empty.</summary>
    public bool TryPlural(string id, int count, out string[] forms)
    {
        if (Plurals.TryGetValue(id, out forms!) && forms.Length == count)
            return true;
        forms = [];
        return false;
    }

    public static PoCatalog Parse(string text)
    {
        var catalog = new PoCatalog();
        string? id = null, idPlural = null, value = null;
        var forms = new SortedDictionary<int, string>();
        var references = new List<string>();
        var startLine = 0;
        // What the current "…" continuation lines belong to: 1 msgid, 2 msgstr, 3 msgid_plural, 10+i msgstr[i].
        var target = 0;
        var current = new StringBuilder();

        void Flush()
        {
            switch (target)
            {
                case 1: id = current.ToString(); break;
                case 2: value = current.ToString(); break;
                case 3: idPlural = current.ToString(); break;
                case >= 10: forms[target - 10] = current.ToString(); break;
            }

            current.Clear();
            target = 0;
        }

        void Commit()
        {
            Flush();
            if (id != null)
            {
                if (id.Length == 0 && idPlural == null)
                {
                    catalog.Header = value ?? "";
                }
                else
                {
                    var formList = forms.Count > 0 && forms.Keys.Last() == forms.Count - 1 ? forms.Values.ToArray() : [];
                    if (idPlural != null && forms.Count > 0 && formList.Length == 0)
                        catalog.Errors.Add($"line {startLine}: plural forms of \"{id}\" are not numbered 0..{forms.Count - 1}");
                    if (idPlural == null && forms.Count > 0)
                        catalog.Errors.Add($"line {startLine}: msgstr[i] without msgid_plural (\"{id}\")");
                    if (idPlural != null && value != null)
                        catalog.Errors.Add($"line {startLine}: plain msgstr in the plural entry \"{id}\"");
                    if (idPlural == null ? value == null : forms.Count == 0)
                        catalog.Errors.Add($"line {startLine}: msgid \"{id}\" without msgstr");
                    var entry = new PoEntry(id, idPlural, value ?? "", formList, references.ToArray(), startLine);
                    if (catalog.Entries.Any(e => e.Id == id))
                        catalog.Errors.Add($"line {startLine}: duplicate msgid \"{id}\"");
                    catalog.Entries.Add(entry);
                    if (idPlural == null && !string.IsNullOrEmpty(value))
                        catalog.Texts[id] = value;
                    else if (idPlural != null && formList.Length > 0 && formList.All(f => f.Length > 0))
                        catalog.Plurals[id] = formList;
                }
            }
            else if (value != null || forms.Count > 0 || idPlural != null)
            {
                catalog.Errors.Add($"line {startLine}: msgstr without msgid");
            }

            if (id != null || value != null || forms.Count > 0 || idPlural != null)
                references.Clear(); // the "#:" lines read so far belong to the next entry otherwise
            id = idPlural = value = null;
            forms.Clear();
        }

        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var n = 0; n < lines.Length; n++)
        {
            var line = lines[n].Trim();
            if (line.Length == 0)
            {
                Commit();
                continue;
            }

            if (line.StartsWith('#'))
            {
                if (id != null || target != 0)
                    Commit(); // a comment starts the next entry
                if (line.StartsWith("#:", StringComparison.Ordinal))
                    references.AddRange(line[2..].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                continue;
            }

            if (line.StartsWith("msgid_plural ", StringComparison.Ordinal))
            {
                Flush();
                target = 3;
                current.Append(UiText.Unquote(line["msgid_plural ".Length..]));
            }
            else if (line.StartsWith("msgid ", StringComparison.Ordinal))
            {
                Commit();
                startLine = n + 1;
                target = 1;
                current.Append(UiText.Unquote(line["msgid ".Length..]));
            }
            else if (line.StartsWith("msgstr[", StringComparison.Ordinal))
            {
                Flush();
                var close = line.IndexOf(']');
                if (close < 0 || !int.TryParse(line["msgstr[".Length..close], NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index > 9)
                {
                    catalog.Errors.Add($"line {n + 1}: bad plural index: {line}");
                    continue;
                }

                target = 10 + index;
                current.Append(UiText.Unquote(line[(close + 1)..]));
            }
            else if (line.StartsWith("msgstr ", StringComparison.Ordinal))
            {
                Flush();
                target = 2;
                current.Append(UiText.Unquote(line["msgstr ".Length..]));
            }
            else if (line.StartsWith('"') && target != 0)
            {
                current.Append(UiText.Unquote(line));
            }
            else
            {
                catalog.Errors.Add($"line {n + 1}: not understood: {line}");
            }
        }

        Commit();
        return catalog;
    }
}
