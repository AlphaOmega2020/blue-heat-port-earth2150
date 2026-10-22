using System.Text;
using System.Text.RegularExpressions;
using Earth2150.Core;
using Earth2150.Formats;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The UI tables (Core.UiText, game/i18n/&lt;code&gt;.po: en, fr, pl, ru): for every table present, every German text
/// the code wraps (UiText.L/F/N/P and the literal fallbacks of MenuText.T) has an entry, no entry is left over,
/// placeholders match, plural entries have their language's number of forms and the file is valid PO. Also the .po
/// reader, the plural rules, the number formats and the choice of the automatic language; and game/i18n/template.pot,
/// which this test rewrites when the code's texts changed. Needs no game install (one check uses it when present).
/// </summary>
public partial class UiTextTests(ITestOutputHelper output)
{
    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Earth2150.sln")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("Earth2150.sln not found above " + AppContext.BaseDirectory);
    }

    private static string I18nDirectory => Path.Combine(RepoRoot(), "game", "i18n");

    /// <summary>The language codes of the tables in game/i18n (en, and fr, pl, ru once they exist).</summary>
    public static IEnumerable<object[]> Tables() =>
        Directory.EnumerateFiles(I18nDirectory, "*.po").Where(f => Path.GetExtension(f) == ".po")
            .Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal).Select(code => new object[] { code });

    private static PoCatalog Table(string language) => UiText.ParsePo(File.ReadAllText(Path.Combine(I18nDirectory, language + ".po")));

    private static readonly Lazy<WrappedTexts.Result> Wrapped = new(() => WrappedTexts.Extract(RepoRoot()));

    [Fact]
    public void Wrapped_texts_are_constants()
    {
        var wrapped = Wrapped.Value;
        foreach (var e in wrapped.Errors)
            output.WriteLine("NOT A CONSTANT: " + e);
        output.WriteLine($"{wrapped.Texts.Count} wrapped texts, {wrapped.Plurals.Count} of them with a plural");
        Assert.Empty(wrapped.Errors);
        Assert.True(wrapped.Texts.Count > 500, $"only {wrapped.Texts.Count} wrapped texts found: is the extraction broken?");
        // German singular and plural carry the same placeholders, so every language's forms can be checked against them.
        var unequal = wrapped.Plurals.Where(p => !Placeholders(p.Key).SequenceEqual(Placeholders(p.Value))).ToList();
        foreach (var (singular, plural) in unequal)
            output.WriteLine($"PLACEHOLDERS DIFFER: \"{singular}\" / \"{plural}\"");
        Assert.Empty(unequal);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void Table_is_valid_po(string language)
    {
        var table = Table(language);
        foreach (var e in table.Errors)
            output.WriteLine(e);
        Assert.Empty(table.Errors);
        Assert.True(UiText.IsSupported(language) && language != UiText.German, $"{language}.po: not a UI language of UiText.Languages");
        Assert.Equal(language, table.HeaderValue("Language"));
        Assert.Equal(UiText.PluralFormsHeader(language), table.HeaderValue("Plural-Forms"));
        Assert.Contains("charset=UTF-8", table.HeaderValue("Content-Type"));
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void Every_wrapped_text_has_an_entry(string language)
    {
        var wrapped = Wrapped.Value;
        var table = Table(language);
        var missing = new List<string>();
        foreach (var (text, places) in wrapped.Texts)
        {
            var plural = wrapped.Plurals.GetValueOrDefault(text);
            var ok = plural == null ? table.Texts.ContainsKey(text) : table.Plurals.ContainsKey(text);
            if (!ok)
                missing.Add(plural == null ? $"\"{text}\" ({places[0]})" : $"\"{text}\" / \"{plural}\" (plural, {places[0]})");
        }

        foreach (var m in missing.Take(60))
            output.WriteLine("MISSING: " + m);
        output.WriteLine($"{language}.po: {wrapped.Texts.Count} wrapped texts, {table.Texts.Count + table.Plurals.Count} translated, {missing.Count} missing");
        Assert.Empty(missing);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void Every_entry_is_used(string language)
    {
        var wrapped = Wrapped.Value;
        var unused = new List<string>();
        foreach (var entry in Table(language).Entries)
        {
            if (!wrapped.Texts.ContainsKey(entry.Id))
                unused.Add($"\"{entry.Id}\" (line {entry.Line})");
            else if (wrapped.Plurals.GetValueOrDefault(entry.Id) is var plural && plural != entry.IdPlural)
                unused.Add(plural == null
                    ? $"\"{entry.Id}\" (line {entry.Line}): the code has no plural for it, the table has msgid_plural \"{entry.IdPlural}\""
                    : $"\"{entry.Id}\" (line {entry.Line}): the code's plural is \"{plural}\", the table has {(entry.IdPlural == null ? "none" : $"\"{entry.IdPlural}\"")}");
        }

        foreach (var u in unused.Take(60))
            output.WriteLine("UNUSED: " + u);
        Assert.Empty(unused);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void Placeholders_match(string language)
    {
        var table = Table(language);
        var wrong = new List<string>();
        foreach (var (german, text) in table.Texts.Where(e => !Placeholders(e.Key).SequenceEqual(Placeholders(e.Value))))
            wrong.Add($"\"{german}\" → \"{text}\"");
        foreach (var (german, forms) in table.Plurals)
        {
            foreach (var form in forms.Where(f => !Placeholders(german).SequenceEqual(Placeholders(f))))
                wrong.Add($"\"{german}\" (plural) → \"{form}\"");
        }

        foreach (var w in wrong)
            output.WriteLine(w);
        Assert.Empty(wrong);
        // A text the code passes to string.Format must stay a valid format in every language.
        var args = Enumerable.Range(0, 10).Select(i => (object)i).ToArray();
        foreach (var (german, text) in table.Texts.Where(e => Placeholders(e.Key).Count > 0))
            _ = string.Format(text, args);
        foreach (var form in table.Plurals.Values.SelectMany(f => f))
            _ = string.Format(form, args);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void Plural_entries_have_the_languages_number_of_forms(string language)
    {
        var count = UiText.PluralCount(language);
        var wrong = Table(language).Entries.Where(e => e.IsPlural && e.Forms.Count != count)
            .Select(e => $"\"{e.Id}\" (line {e.Line}): {e.Forms.Count} forms, {language} has {count}").ToList();
        var empty = Table(language).Entries.Where(e => e.IsPlural && e.Forms.Count == count && e.Forms.Any(f => f.Length == 0))
            .Select(e => $"\"{e.Id}\" (line {e.Line}): an empty form").ToList();
        foreach (var w in wrong.Concat(empty))
            output.WriteLine(w);
        Assert.Empty(wrong);
        Assert.Empty(empty);
    }

    /// <summary>The set of {n} placeholders with their format (escaped braces ignored).</summary>
    private static List<string> Placeholders(string text) =>
        PlaceholderRegex().Matches(text.Replace("{{", "").Replace("}}", "")).Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToList();

    [GeneratedRegex(@"\{\d+(?:,-?\d+)?(?::[^}]*)?\}")]
    private static partial Regex PlaceholderRegex();

    [Fact]
    public void Template_is_current()
    {
        // game/i18n/template.pot lists every msgid (and msgid_plural) with empty translations, for translators and
        // their tools (msgmerge, Poedit). It is rewritten here whenever the code's texts changed.
        var path = Path.Combine(I18nDirectory, "template.pot");
        var template = WrappedTexts.Template(Wrapped.Value);
        var old = File.Exists(path) ? File.ReadAllText(path) : "";
        if (old != template)
        {
            File.WriteAllText(path, template, new UTF8Encoding(false));
            output.WriteLine($"template.pot rewritten ({Wrapped.Value.Texts.Count} msgids)");
        }

        var parsed = UiText.ParsePo(template);
        Assert.Empty(parsed.Errors);
        Assert.Equal(Wrapped.Value.Texts.Count, parsed.Entries.Count);
        Assert.Equal(Wrapped.Value.Plurals.Count, parsed.Entries.Count(e => e.IsPlural));
    }

    [Fact]
    public void Po_reader_and_formats()
    {
        const string po = "# comment\nmsgid \"\"\nmsgstr \"\"\n\"Language: pl\\n\"\n\"Plural-Forms: nplurals=3; plural=(n==1 ? 0 : 1);\\n\"\n\n#: a.cs b.cs\nmsgid \"Zwei \\\"Zeilen\\\"\\n\"\n\"weiter\"\nmsgstr \"Two \\\"lines\\\"\\n\"\n\"on\"\n\nmsgid \"Leer\"\nmsgstr \"\"\n\n" +
                          "#: c.cs\nmsgid \"{0} Mission\"\nmsgid_plural \"{0} Missionen\"\nmsgstr[0] \"{0} misja\"\nmsgstr[1] \"{0} misje\"\nmsgstr[2] \"{0} misji\"\n";
        var table = UiText.ParsePo(po);
        Assert.Empty(table.Errors);
        Assert.Single(table.Texts);
        Assert.Equal("Two \"lines\"\non", table.Texts["Zwei \"Zeilen\"\nweiter"]);
        Assert.Equal("pl", table.HeaderValue("Language"));
        Assert.Equal(3, table.Entries.Count);
        Assert.Equal(new[] { "a.cs", "b.cs" }, table.Entries[0].References);
        Assert.Equal("{0} Missionen", table.Entries[2].IdPlural);
        Assert.Equal(new[] { "{0} misja", "{0} misje", "{0} misji" }, table.Plurals["{0} Mission"]);
        Assert.Equal("\"a\\\\b\\n\"", UiText.Quote("a\\b\n"));
        Assert.NotEmpty(UiText.ParsePo("msgid \"a\"\nmsgid_plural \"b\"\nmsgstr[0] \"x\"\nmsgstr[2] \"y\"\n").Errors);
        Assert.NotEmpty(UiText.ParsePo("msgid \"a\"\nmsgstr \"x\"\n\nmsgid \"a\"\nmsgstr \"y\"\n").Errors);

        try
        {
            UiText.Use(UiText.German, null);
            Assert.Equal("Zwei \"Zeilen\"\nweiter", UiText.L("Zwei \"Zeilen\"\nweiter"));
            Assert.Equal("20.000", UiText.Number(20000));
            Assert.Equal("1,5 von 3", UiText.F("{0:0.0} von {1}", 1.5, 3));
            Assert.Equal("1 Mission", UiText.P("{0} Mission", "{0} Missionen", 1));
            Assert.Equal("0 Missionen", UiText.P("{0} Mission", "{0} Missionen", 0));
            Assert.Equal("Fertig: 2 von 1.200 Dateien", UiText.P("Fertig: {0} von {1:#,0} Datei", "Fertig: {0} von {1:#,0} Dateien", 1200, 2, 1200));

            var english = UiText.ParsePo("msgid \"{0:0.0} von {1}\"\nmsgstr \"{0:0.0} of {1}\"\n\nmsgid \"Nur deutsch\"\nmsgstr \"English only\"\n\n" +
                                         "msgid \"{0} Mission\"\nmsgid_plural \"{0} Missionen\"\nmsgstr[0] \"{0} mission\"\nmsgstr[1] \"{0} missions\"\n");
            UiText.Use(UiText.English, english);
            Assert.Equal("1.5 of 3", UiText.F("{0:0.0} von {1}", 1.5, 3));
            Assert.Equal("20,000", UiText.Number(20000));
            Assert.Equal("Ohne Eintrag", UiText.L("Ohne Eintrag"));
            Assert.Equal("0 missions", UiText.P("{0} Mission", "{0} Missionen", 0));

            // Polish with English for what its table lacks; German where neither has it.
            UiText.Use(UiText.Polish, table, english);
            Assert.Equal("1 misja", UiText.P("{0} Mission", "{0} Missionen", 1));
            Assert.Equal("22 misje", UiText.P("{0} Mission", "{0} Missionen", 22));
            Assert.Equal("12 misji", UiText.P("{0} Mission", "{0} Missionen", 12));
            Assert.Equal("English only", UiText.L("Nur deutsch"));
            Assert.Equal("Ohne Eintrag", UiText.L("Ohne Eintrag"));
            Assert.Equal("1 Tag", UiText.P("{0} Tag", "{0} Tage", 1));
            Assert.Equal("20\u00A0000", UiText.Number(20000));
            Assert.Equal("1,5", UiText.F("{0:0.0}", 1.5));
        }
        finally
        {
            UiText.Use(UiText.German, null);
        }
    }

    [Theory]
    [InlineData("de", "1:0 2:1 0:1 5:1 11:1 21:1")]
    [InlineData("en", "1:0 2:1 0:1 5:1 11:1 21:1")]
    [InlineData("fr", "0:0 1:0 2:1 5:1 21:1 100:1")]
    [InlineData("pl", "1:0 2:1 3:1 4:1 5:2 0:2 11:2 12:2 14:2 21:2 22:1 24:1 25:2 101:2 102:1 112:2 1000:2")]
    [InlineData("ru", "1:0 21:0 101:0 11:2 111:2 2:1 3:1 4:1 22:1 104:1 12:2 14:2 5:2 0:2 20:2 25:2 1000:2")]
    public void Plural_rules(string language, string cases)
    {
        foreach (var pair in cases.Split(' '))
        {
            var parts = pair.Split(':');
            Assert.True(int.Parse(parts[1]) == UiText.PluralIndex(language, long.Parse(parts[0])), $"{language}: n = {parts[0]}");
        }

        Assert.Equal(UiText.PluralCount(language), int.Parse(UiText.PluralFormsHeader(language)["nplurals=".Length..].Split(';')[0]));
    }

    [Theory]
    [InlineData("de", "20.000", "1.234.567", "1,5")]
    [InlineData("en", "20,000", "1,234,567", "1.5")]
    [InlineData("fr", "20\u00A0000", "1\u00A0234\u00A0567", "1,5")]
    [InlineData("pl", "20\u00A0000", "1\u00A0234\u00A0567", "1,5")]
    [InlineData("ru", "20\u00A0000", "1\u00A0234\u00A0567", "1,5")]
    public void Numbers_follow_the_ui_language(string language, string thousands, string millions, string fraction)
    {
        var culture = UiText.CultureOf(language);
        Assert.Equal(thousands, 20000L.ToString("#,0", culture));
        Assert.Equal(millions, 1234567L.ToString("#,0", culture));
        Assert.Equal(fraction, 1.5.ToString("0.0", culture));
    }

    [Theory]
    // The install's language (GOG's info file names it in English; language.lan's guess is a code) wins over the system's.
    [InlineData("German", "en", "de")]
    [InlineData("English", "de", "en")]
    [InlineData("French", "de", "fr")]
    [InlineData("Polish", "en", "pl")]
    [InlineData("Russian", "de", "ru")]
    [InlineData("pl", "de", "pl")]
    [InlineData("ru-RU", "en", "ru")]
    [InlineData("", "fr", "fr")]
    [InlineData("", "pl_PL", "pl")]
    [InlineData("", "de", "de")]
    // A language the port has no table for becomes English, also when the system would have one.
    [InlineData("Czech", "de", "en")]
    [InlineData("it", "de", "en")]
    [InlineData("", "ja", "en")]
    [InlineData("", "", "en")]
    public void Automatic_language(string install, string system, string expected) =>
        Assert.Equal(expected, UiText.Detect(install, system));

    [Fact]
    public void Gog_info_names_the_install_language()
    {
        var dir = GameInstall.Find();
        var gog = GameInstall.GogLanguage(dir);
        output.WriteLine($"{dir}: GOG language \"{gog}\" → {UiText.LanguageCodeOf(gog)}");
        if (dir == null || !Directory.EnumerateFiles(dir, "goggame-*.info").Any())
            return; // no GOG install here
        Assert.Equal("de", UiText.LanguageCodeOf(gog)); // the German GOG copy this was written against

        var temp = Directory.CreateTempSubdirectory("e2150-gog-");
        try
        {
            Assert.Equal("", GameInstall.GogLanguage(temp.FullName));
            File.WriteAllText(Path.Combine(temp.FullName, "goggame-1207661853.info"), "{ \"gameId\": \"1207661853\", \"language\": \"Polish\", \"languages\": [ \"pl-PL\" ] }");
            Assert.Equal("pl", UiText.LanguageCodeOf(GameInstall.GogLanguage(temp.FullName)));
            File.WriteAllText(Path.Combine(temp.FullName, "goggame-1207661853.info"), "{ \"gameId\": \"1207661853\", \"languages\": [ \"ru-RU\" ] }");
            Assert.Equal("ru", UiText.LanguageCodeOf(GameInstall.GogLanguage(temp.FullName)));
            File.WriteAllText(Path.Combine(temp.FullName, "goggame-1207661853.info"), "not json");
            Assert.Equal("", GameInstall.GogLanguage(temp.FullName));
        }
        finally
        {
            temp.Delete(true);
        }
    }
}

/// <summary>
/// Finds the German texts the code wraps: the literal argument of UiText.L / UiText.F / UiText.N (also literals joined
/// with +), the two literals of UiText.P (singular and plural) and the literal fallback of a language.lan lookup: any
/// call whose first argument is a "translate…" id and whose second is a literal, as MenuText.T(id, fallback) and the
/// helpers built on it, which show the fallback through UiText.L when the install lacks the id. A wrapped argument that
/// is not a constant (an interpolated string, a literal joined with a variable) is an error: it could never be found in
/// the table.
/// </summary>
public static class WrappedTexts
{
    private static readonly Regex Call = new(@"\b(UiText\.[LFNP])\(|\((?=\s*\$?""translate[A-Za-z0-9_]*[""{])", RegexOptions.Compiled);

    /// <summary>
    /// <see cref="Texts"/>: every wrapped German text (a plural's singular included) with its places ("file:line"), in
    /// the order found; <see cref="Plurals"/>: singular → plural of the UiText.P texts.
    /// </summary>
    public sealed record Result(Dictionary<string, List<string>> Texts, Dictionary<string, string> Plurals, List<string> Errors);

    public static Result Extract(string root)
    {
        var texts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var plurals = new Dictionary<string, string>(StringComparer.Ordinal);
        var plain = new HashSet<string>(StringComparer.Ordinal);
        var errors = new List<string>();
        foreach (var top in new[] { Path.Combine(root, "game", "src"), Path.Combine(root, "src") })
        {
            foreach (var file in Directory.EnumerateFiles(top, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Split('/').Any(p => p is "bin" or "obj") || relative.EndsWith("Core/UiText.cs") || relative.EndsWith("Core/UiText.Godot.cs"))
                    continue;
                var code = BlankComments(File.ReadAllText(file));
                foreach (Match m in Call.Matches(code))
                {
                    var line = code.Take(m.Index).Count(c => c == '\n') + 1;
                    var i = SkipSpace(code, m.Index + m.Length);
                    var method = m.Groups[1].Success ? m.Groups[1].Value : "lan fallback";
                    if (method == "lan fallback")
                    {
                        if (ScanLiteral(code, i) is not { } id)
                            continue; // dynamic id: no fixed fallback to check
                        var comma = SkipSpace(code, id.End);
                        if (comma >= code.Length || code[comma] != ',')
                            continue;
                        i = SkipSpace(code, comma + 1);
                    }

                    if (ScanLiteral(code, i) is null)
                    {
                        if (method == "UiText.P")
                            errors.Add($"{relative}:{line}: UiText.P needs two literals (singular, plural)");
                        continue; // dynamic argument (marked with UiText.N where it is defined)
                    }

                    var value = Constant(code, ref i, method, relative, line, errors);
                    if (value == null)
                        continue;
                    string? plural = null;
                    if (method == "UiText.P")
                    {
                        i = SkipSpace(code, i + 1); // past the comma
                        plural = ScanLiteral(code, i) is null ? null : Constant(code, ref i, method, relative, line, errors);
                        if (plural == null || code[i] != ',')
                        {
                            errors.Add($"{relative}:{line}: UiText.P needs a literal plural and a count");
                            continue;
                        }

                        if (plurals.TryGetValue(value, out var known) && known != plural)
                            errors.Add($"{relative}:{line}: \"{value}\" has the plurals \"{known}\" and \"{plural}\"");
                        plurals[value] = plural;
                    }
                    else
                    {
                        plain.Add(value);
                    }

                    if (string.IsNullOrWhiteSpace(value))
                        continue;
                    if (!texts.TryGetValue(value, out var files))
                        texts[value] = files = [];
                    files.Add($"{relative}:{line}");
                }
            }
        }

        foreach (var both in plain.Where(plurals.ContainsKey))
            errors.Add($"\"{both}\" is wrapped both as a plain text and as the singular of UiText.P ({string.Join(", ", texts[both])})");
        return new Result(texts, plurals, errors);
    }

    /// <summary>
    /// The constant (literals joined with +) at <paramref name="i"/>, which then points at the character after it (',' or
    /// ')'); null with an error when it is interpolated or joined with something that is not a literal.
    /// </summary>
    private static string? Constant(string code, ref int i, string method, string relative, int line, List<string> errors)
    {
        var (end, items) = Chain(code, i);
        if (items.Any(x => x.Prefix.Contains('$')))
        {
            errors.Add($"{relative}:{line}: interpolated string in {method}");
            return null;
        }

        i = SkipSpace(code, end);
        var allowed = method is "UiText.L" or "UiText.N" ? ")" : ",)";
        if (i >= code.Length || !allowed.Contains(code[i]))
        {
            errors.Add($"{relative}:{line}: {method} argument is not a constant literal");
            return null;
        }

        return string.Concat(items.Select(x => Unescape(x.Prefix, x.Body)));
    }

    /// <summary>
    /// game/i18n/template.pot: every msgid in the order found, with the files that use it, msgid_plural for the plural
    /// texts and empty translations. Translators copy it to &lt;code&gt;.po (or merge it into theirs with msgmerge).
    /// </summary>
    public static string Template(Result wrapped)
    {
        var sb = new StringBuilder();
        sb.Append("# Blue Heat Port: template of the UI tables (game/i18n/<code>.po). Every msgid is the German source text in the C#\n");
        sb.Append("# code (UiText.L / F / N / P, MenuText.T fallbacks). Generated by tests/Earth2150.Mission.Tests/UiTextTests.cs\n");
        sb.Append("# (\"dotnet test\" rewrites it when the code's texts change); do not edit. How to add a language: docs/STYLE.md.\n");
        sb.Append("msgid \"\"\nmsgstr \"\"\n\"Content-Type: text/plain; charset=UTF-8\\n\"\n\"Language: \\n\"\n\"Plural-Forms: nplurals=2; plural=(n != 1);\\n\"\n");
        foreach (var (text, places) in wrapped.Texts)
        {
            var files = places.Select(p => p[..p.LastIndexOf(':')]).Distinct(StringComparer.Ordinal);
            sb.Append('\n').Append("#: ").Append(string.Join(' ', files)).Append('\n');
            sb.Append("msgid ").Append(UiText.Quote(text)).Append('\n');
            if (wrapped.Plurals.TryGetValue(text, out var plural))
                sb.Append("msgid_plural ").Append(UiText.Quote(plural)).Append("\nmsgstr[0] \"\"\nmsgstr[1] \"\"\n");
            else
                sb.Append("msgstr \"\"\n");
        }

        return sb.ToString();
    }

    private sealed record Literal(int Start, int End, string Prefix, string Body);

    private static int SkipSpace(string text, int i)
    {
        while (i < text.Length && char.IsWhiteSpace(text[i]))
            i++;
        return i;
    }

    /// <summary>Literals joined by '+' starting at <paramref name="start"/>.</summary>
    private static (int End, List<Literal> Items) Chain(string text, int start)
    {
        var items = new List<Literal>();
        var i = start;
        while (ScanLiteral(text, i) is { } literal)
        {
            items.Add(literal);
            var j = SkipSpace(text, literal.End);
            if (j < text.Length && text[j] == '+' && j + 1 < text.Length && text[j + 1] is not ('+' or '=') &&
                ScanLiteral(text, SkipSpace(text, j + 1)) is not null)
            {
                i = SkipSpace(text, j + 1);
                continue;
            }

            break;
        }

        return (items.Count > 0 ? items[^1].End : start, items);
    }

    /// <summary>A string literal ("…", @"…", $"…", $@"…") starting at <paramref name="i"/>, or null.</summary>
    private static Literal? ScanLiteral(string text, int i)
    {
        if (i >= text.Length)
            return null;
        var prefix = "";
        var j = i;
        while (j < text.Length && j - i < 2 && text[j] is '$' or '@')
            prefix += text[j++];
        if (j >= text.Length || text[j] != '"' || (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_')))
            return null;
        if (prefix.Length == 0 && text.AsSpan(j).StartsWith("\"\"\""))
            return null; // raw string literal
        var verbatim = prefix.Contains('@');
        var interpolated = prefix.Contains('$');
        j++;
        var bodyStart = j;
        while (j < text.Length)
        {
            var c = text[j];
            if (interpolated && c == '{')
            {
                if (j + 1 < text.Length && text[j + 1] == '{')
                {
                    j += 2;
                    continue;
                }

                j = SkipHole(text, j);
                continue;
            }

            if (verbatim)
            {
                if (c == '"')
                {
                    if (j + 1 < text.Length && text[j + 1] == '"')
                    {
                        j += 2;
                        continue;
                    }

                    break;
                }
            }
            else
            {
                if (c == '\\')
                {
                    j += 2;
                    continue;
                }

                if (c is '"' or '\n')
                    break;
            }

            j++;
        }

        return new Literal(i, j + 1, prefix, text[bodyStart..Math.Min(j, text.Length)]);
    }

    private static int SkipHole(string text, int j)
    {
        var depth = 0;
        while (j < text.Length)
        {
            var c = text[j];
            if (c is '"' or '$' or '@' && ScanLiteral(text, j) is { } nested)
            {
                j = nested.End;
                continue;
            }

            if (c is '{' or '(' or '[')
                depth++;
            else if (c is '}' or ')' or ']' && --depth == 0)
                return j + 1;
            j++;
        }

        return j;
    }

    /// <summary>The source with comments blanked out (same length; string literals untouched).</summary>
    private static string BlankComments(string text)
    {
        var sb = new StringBuilder(text);
        var i = 0;
        while (i < text.Length)
        {
            if (text.AsSpan(i).StartsWith("//"))
            {
                var j = text.IndexOf('\n', i);
                j = j < 0 ? text.Length : j;
                for (var k = i; k < j; k++)
                    sb[k] = ' ';
                i = j;
                continue;
            }

            if (text.AsSpan(i).StartsWith("/*"))
            {
                var j = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                j = j < 0 ? text.Length : j + 2;
                for (var k = i; k < j; k++)
                {
                    if (sb[k] != '\n')
                        sb[k] = ' ';
                }

                i = j;
                continue;
            }

            if (text[i] == '\'')
            {
                var j = i + 1;
                while (j < text.Length && text[j] != '\'')
                    j += text[j] == '\\' ? 2 : 1;
                i = j + 1;
                continue;
            }

            if (text[i] is '"' or '$' or '@' && ScanLiteral(text, i) is { } literal)
            {
                i = literal.End;
                continue;
            }

            i++;
        }

        return sb.ToString();
    }

    private static string Unescape(string prefix, string body)
    {
        if (prefix.Contains('@'))
            return body.Replace("\"\"", "\"");
        var sb = new StringBuilder(body.Length);
        for (var i = 0; i < body.Length; i++)
        {
            var c = body[i];
            if (c != '\\' || i + 1 >= body.Length)
            {
                sb.Append(c);
                continue;
            }

            var d = body[++i];
            switch (d)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case '0': sb.Append('\0'); break;
                case 'u':
                    sb.Append((char)Convert.ToInt32(body.Substring(i + 1, 4), 16));
                    i += 4;
                    break;
                default: sb.Append(d); break;
            }
        }

        return sb.ToString();
    }
}
