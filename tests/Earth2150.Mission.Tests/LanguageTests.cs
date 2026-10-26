using System.Text.RegularExpressions;
using Earth2150.Formats;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// Other-language installs: every language.lan id the port's code names exists in the install (the German GOG copy
/// here), fixed ids go through MenuText.T with a fallback, the text encoding of other releases is detected, briefing
/// headers are found by layout instead of German words, and the --lang-test=upper transform keeps format tokens intact.
/// </summary>
public partial class LanguageTests(ITestOutputHelper output)
{
    private static readonly Lazy<LanguageFile?> Install = new(() =>
    {
        var dir = GameInstall.Find();
        if (dir == null)
            return null;
        using var fs = GameFileSystem.Mount(dir);
        return LanguageFile.Load(fs);
    });

    private bool TryLanguage(out LanguageFile language)
    {
        language = Install.Value!;
        if (language != null)
            return true;
        output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
        return false;
    }

    /// <summary>The repository root (the folder with Earth2150.sln), found upwards from the test binaries.</summary>
    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Earth2150.sln")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("Earth2150.sln not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The C# sources of the game and the libraries (no build output).</summary>
    private static IEnumerable<(string Path, string[] Lines)> Sources()
    {
        var root = RepoRoot();
        foreach (var top in new[] { Path.Combine(root, "game", "src"), Path.Combine(root, "src") })
        {
            foreach (var file in Directory.EnumerateFiles(top, "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, file);
                if (relative.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj"))
                    continue;
                yield return (relative, File.ReadAllLines(file));
            }
        }
    }

    /// <summary>Complete id literals in the code: "translate..." with the closing quote right after the id.</summary>
    [GeneratedRegex("\"(translate[A-Za-z0-9_]+)\"")]
    private static partial Regex IdLiteral();

    /// <summary>Ids the code builds from a pattern (interpolated strings), expanded for every value it can take.</summary>
    private static IEnumerable<string> PatternIds()
    {
        string[] factions = ["ED", "UCS", "LC"];
        foreach (var f in factions)
        {
            yield return $"translateCampaign{f}"; // MenuStyle.CampaignName
            yield return $"translatePlayerName{f}"; // SkirmishPage
            yield return $"translateConstructorSuffixes{f}"; // DesignStore.UniqueName
            foreach (var level in new[] { "Easy", "Medium", "Hard" })
            {
                for (var n = 1; n <= 4; n++)
                    yield return $"translateAIName{level}{f}{n}"; // SkirmishPage, LobbyPage
            }
        }

        for (var n = 1; n <= 10; n++)
            yield return $"translateShortcutSelectPlatoon{n}"; // KeyActions
    }

    [Fact]
    public void Every_translation_id_the_code_names_exists_in_the_install()
    {
        if (!TryLanguage(out var language))
            return;

        var used = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, lines) in Sources())
        {
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (Match m in IdLiteral().Matches(lines[i]))
                    used.TryAdd(m.Groups[1].Value, $"{path}:{i + 1}");
            }
        }

        foreach (var id in PatternIds())
            used.TryAdd(id, "(pattern)");

        var missing = used.Where(u => !language.Contains(u.Key)).Select(u => $"{u.Key} ({u.Value})").ToList();
        output.WriteLine($"{used.Count} ids checked, {missing.Count} missing");
        foreach (var line in missing)
            output.WriteLine("  MISSING " + line);
        Assert.True(used.Count > 100, $"only {used.Count} ids found: is the source scan broken?");
        Assert.Empty(missing);
    }

    [Fact]
    public void Fixed_ids_in_the_game_go_through_MenuText_with_a_fallback()
    {
        // GameAssets.Translate / AudioService.Translate return the id itself when an install lacks it; a fixed id must
        // use MenuText.T(id, fallback) so another release's language.lan without it still shows the port's text.
        var direct = new List<string>();
        foreach (var (path, lines) in Sources())
        {
            if (!path.StartsWith("game", StringComparison.Ordinal))
                continue;
            for (var i = 0; i < lines.Length; i++)
            {
                if (Regex.IsMatch(lines[i], @"\.Translate\(\s*(\w+\s*\?\s*)?\$?""translate"))
                    direct.Add($"{path}:{i + 1}: {lines[i].Trim()}");
            }
        }

        foreach (var line in direct)
            output.WriteLine(line);
        Assert.Empty(direct);
    }

    [Fact]
    public void The_install_is_German_in_code_page_1252()
    {
        if (!TryLanguage(out var language))
            return;
        output.WriteLine($"{language.Count} entries, code page {language.TextEncoding.CodePage}, language '{language.GuessLanguage()}'");
        Assert.Equal(1252, language.TextEncoding.CodePage);
        Assert.Equal("de", language.GuessLanguage());
    }

    [Theory]
    // Short texts in each language, repeated like a .lan file's values.
    [InlineData(1250, "Wróć do bazy głównej, załoga czeka. Żołnierze muszą się wycofać, zanim będzie za późno. Ściągnij jednostki.")]
    [InlineData(1250, "Přesuňte jednotky do základny. Nepřítel útočí ze severu, je třeba zničit všechny věže a ochránit těžaře.")]
    [InlineData(1251, "Вернитесь на главную базу. Враг атакует с севера, нужно уничтожить все башни и защитить комбайны.")]
    [InlineData(1252, "Kehren Sie zur Hauptbasis zurück. Der Feind greift aus dem Norden an; zerstören Sie alle Türme.")]
    [InlineData(1252, "Retournez à la base principale. L'ennemi attaque par le nord : détruisez toutes les tours, cœur à l'ouvrage.")]
    [InlineData(1252, "Return to the main base. The enemy attacks from the north; destroy every tower and protect the harvesters.")]
    public void Encoding_of_other_releases_is_detected(int codePage, string sentence)
    {
        var encoding = GameEncoding.ForCodePage(codePage);
        var bytes = encoding.GetBytes(string.Join("\n", Enumerable.Repeat(sentence, 8)));
        Assert.Equal(codePage, GameEncoding.Detect(bytes).CodePage);
        Assert.Equal(sentence, GameEncoding.Detect(bytes).GetString(bytes).Split('\n')[0]);
    }

    /// <summary>A language.lan file with one entry per sentence, repeated (as a release's descriptions and briefings).</summary>
    private static byte[] LanFile(System.Text.Encoding encoding, string[] sentences, int repeat)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("LAN\0"u8.ToArray());
        writer.Write(1);
        writer.Write(sentences.Length * repeat);
        for (var i = 0; i < sentences.Length * repeat; i++)
        {
            var id = System.Text.Encoding.ASCII.GetBytes($"translateSample{i}");
            var value = encoding.GetBytes(sentences[i % sentences.Length]);
            writer.Write(id.Length);
            writer.Write(id);
            writer.Write(value.Length);
            writer.Write(value);
        }

        writer.Flush();
        return stream.ToArray();
    }

    public static IEnumerable<object[]> ReleaseSamples() =>
    [
        [1250, "pl", new[]
        {
            "Wróć do bazy głównej i czekaj na dalsze rozkazy.", "Nie masz wystarczająco dużo pieniędzy, aby zbudować ten budynek.",
            "Jednostka jest gotowa do walki.", "Zniszcz wszystkie wieże wroga, zanim będzie za późno.",
            "Badania nad nową bronią zostały zakończone.", "Transporter wylądował w bazie z zapasami dla żołnierzy.",
            "Czy na pewno chcesz opuścić grę?", "Wróg atakuje nasze kopalnie od północy.",
            "Musisz chronić konwój, który jedzie do portu.", "To jest ostatnia szansa, żeby uratować kolonię.",
        }],
        [1251, "ru", new[]
        {
            "Вернитесь на главную базу и ждите дальнейших приказов.", "У вас не хватает денег для этого здания.",
            "Подразделение готово к бою.", "Уничтожьте все башни врага, пока не поздно.", "Исследование нового оружия завершено.",
            "Транспорт приземлился на базе с припасами для солдат.", "Вы действительно хотите выйти из игры?",
            "Враг атакует наши шахты с севера.", "Вы должны защитить конвой, который идёт к порту.", "Это последний шанс спасти колонию.",
        }],
        [1252, "fr", new[]
        {
            "Retournez à la base principale et attendez les ordres.", "Vous n'avez pas assez d'argent pour construire ce bâtiment.",
            "L'unité est prête au combat.", "Détruisez toutes les tours de l'ennemi avant qu'il ne soit trop tard.",
            "La recherche sur la nouvelle arme est terminée.", "Le transporteur a atterri dans la base avec des vivres pour les soldats.",
            "Voulez-vous vraiment quitter le jeu ?", "L'ennemi attaque nos mines par le nord.",
            "Vous devez protéger le convoi qui va au port.", "C'est la dernière chance de sauver la colonie.",
        }],
        [1252, "en", new[]
        {
            "Return to the main base and wait for further orders.", "You do not have enough money for this building.",
            "The unit is ready for combat.", "Destroy all of the enemy towers before it is too late.",
            "Research on the new weapon is complete.", "The transporter has landed at the base with supplies for the soldiers.",
            "Do you really want to quit the game?", "The enemy attacks our mines from the north.",
            "You have to protect the convoy on its way to the port.", "This is the last chance to save the colony.",
        }],
        [1252, "de", new[]
        {
            "Kehren Sie zur Hauptbasis zurück und warten Sie auf weitere Befehle.", "Sie haben nicht genug Geld für dieses Gebäude.",
            "Die Einheit ist bereit für den Kampf.", "Zerstören Sie alle Türme des Feindes, bevor es zu spät ist.",
            "Die Forschung an der neuen Waffe ist abgeschlossen.", "Der Transporter ist mit Vorräten für die Soldaten gelandet.",
            "Wollen Sie das Spiel wirklich verlassen?", "Der Feind greift unsere Minen aus dem Norden an.",
            "Sie müssen den Konvoi auf dem Weg zum Hafen schützen.", "Das ist die letzte Chance, die Kolonie zu retten.",
        }],
        [1250, "cs", new[]
        {
            "Vraťte se na hlavní základnu a čekejte na další rozkazy.", "Nemáte dost peněz na tuto budovu.",
            "Jednotka je připravena k boji.", "Zničte všechny nepřátelské věže, než bude pozdě.", "Výzkum nové zbraně je dokončen.",
            "Transportér přistál na základně se zásobami pro vojáky.", "Opravdu chcete hru ukončit?", "Nepřítel útočí na naše doly ze severu.",
            "Musíte chránit konvoj, aby dorazil do přístavu.", "To je poslední šance zachránit kolonii.",
        }],
    ];

    [Theory]
    [MemberData(nameof(ReleaseSamples))]
    public void Language_of_other_releases_is_guessed(int codePage, string language, string[] sentences)
    {
        // The automatic UI language falls back to this guess when an install has no GOG info file (Steam).
        var file = LanguageFile.Parse(LanFile(GameEncoding.ForCodePage(codePage), sentences, 6));
        Assert.Equal(codePage, file.TextEncoding.CodePage);
        Assert.Equal(sentences[0], file.Get("translateSample0"));
        Assert.Equal(language, file.GuessLanguage());
    }

    [Theory]
    [InlineData("\nFrom:        NOAH I - Evacuation Coordination Processor\nTo:              President\nSubject:   Rohstoffbeschaffung\n\n\nText", "NOAH I - Evacuation Coordination Processor", "Rohstoffbeschaffung")]
    [InlineData("\nVersenderin:  Alia Tiosh - Mentorin der Lunar Corp.\nEmpfängerin:  <%0> \"THE FANG\"  \nThemenkomplex:  Katharsis/LESOTHO\n\nText", "Alia Tiosh - Mentorin der Lunar Corp.", "Katharsis/LESOTHO")]
    [InlineData("\nDe :    NOAH I\nÀ :     Président\nObjet : Ressources\n\nTexte", "NOAH I", "Ressources")]
    [InlineData("\nOd:     NOAH I\nDo:     Prezydent\nTemat:  Surowce\n\nTekst", "NOAH I", "Surowce")]
    [InlineData("\n++ NACHRICHT DES GENERALSTABES ++\n\nvon:   Major Mychsk\n\nan:    Lunar Corporation\n\nText", null, null)]
    [InlineData("BEFEHL 3:  \nBauen Sie eine \"Mine\".", null, null)]
    [InlineData("Countdown: <%0> Tage", null, null)]
    public void Briefing_headers_are_found_by_layout(string text, string? sender, string? subject)
    {
        Assert.Equal(sender, BriefingHeader.Sender(text));
        Assert.Equal(subject, BriefingHeader.Subject(text));
    }

    [Theory]
    [InlineData("Munition: %d", "MUNITION: %d")]
    [InlineData("Panzerung: %d%%", "PANZERUNG: %d%%")]
    [InlineData("%02d:%02d AM", "%02d:%02d AM")]
    [InlineData("Countdown: <%0> Tage", "COUNTDOWN: <%0> TAGE")]
    [InlineData("%s hat die Geschwindigkeits-Voreinstellung gewählt", "%s HAT DIE GESCHWINDIGKEITS-VOREINSTELLUNG GEWÄHLT")]
    [InlineData("&Zurück", "&ZURÜCK")]
    public void Upper_case_test_keeps_format_tokens(string value, string expected) =>
        Assert.Equal(expected, LanguageFile.ToUpperKeepingTokens(value));
}
