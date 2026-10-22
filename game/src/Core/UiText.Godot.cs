using Godot;

namespace Earth2150.Core;

/// <summary>Loading the language tables from the game's resources (the Godot side of <see cref="UiText"/>).</summary>
public static partial class UiText
{
    private static readonly Dictionary<string, PoCatalog?> Loaded = new();

    /// <summary>Table of a language: <c>res://i18n/&lt;code&gt;.po</c> (German needs none: it is the source text).</summary>
    public static string TablePath(string language) => $"res://i18n/{language}.po";

    /// <summary>The languages that can be chosen: German and every language whose table is present.</summary>
    public static IEnumerable<(string Code, string Name)> Available =>
        Languages.Where(l => l.Code == German || Godot.FileAccess.FileExists(TablePath(l.Code)));

    /// <summary>
    /// Switches to <paramref name="language"/> (a code of <see cref="Languages"/>), loading its table once. Entries the
    /// table lacks come from the English table. A missing or empty table falls back to English, then German (with a
    /// warning in the log).
    /// </summary>
    public static void Select(string language)
    {
        UseReference(Load(English));
        if (!IsSupported(language))
            language = English;
        if (language == German)
        {
            Use(German, null);
            return;
        }

        var catalog = Load(language);
        if (catalog == null)
        {
            var fallback = language == English ? German : English;
            GD.PushWarning($"UI language {language}: {TablePath(language)} missing or empty, using {fallback}");
            Select(fallback);
            return;
        }

        if (language == Language && catalog == _catalog)
            return;
        GD.Print($"UI language: {language} ({catalog.Texts.Count + catalog.Plurals.Count} texts)");
        Use(language, catalog, language == English ? null : Load(English));
    }

    /// <summary>The parsed table of a language, or null when it is missing or empty (cached either way).</summary>
    private static PoCatalog? Load(string language)
    {
        if (Loaded.TryGetValue(language, out var cached))
            return cached;
        var path = TablePath(language);
        var catalog = Godot.FileAccess.FileExists(path) ? ParsePo(Godot.FileAccess.GetFileAsString(path)) : null;
        if (catalog is { Texts.Count: 0, Plurals.Count: 0 })
            catalog = null;
        foreach (var error in catalog?.Errors.Take(5) ?? [])
            GD.PushWarning($"{path}: {error}");
        Loaded[language] = catalog;
        return catalog;
    }
}
