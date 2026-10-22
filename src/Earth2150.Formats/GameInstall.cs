using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Earth2150.Formats;

/// <summary>
/// Locates an Earth 2150: Escape from the Blue Planet installation (GOG or Steam). The port never ships original
/// assets; it reads them from the player's own copy.
/// </summary>
public static class GameInstall
{
    public const string EnvironmentVariable = "EARTH2150_DIR";
    /// <summary>HKCU key where the installer stores the folder the player confirmed (value <see cref="RegistryValue"/>).</summary>
    public const string RegistryKey = @"Software\Blue Heat Port";
    public const string RegistryValue = "GameDir";
    private const string GogGameId = "1207661853";

    /// <summary>
    /// An Earth 2150: Escape from the Blue Planet folder: the WD archives plus the game's own executable. The trilogy's
    /// other two games have the same archives under other executables, so a Steam library holds look-alikes.
    /// </summary>
    public static bool IsValid(string? dir) => HasData(dir) && File.Exists(Path.Combine(dir!, "Earth2150.exe"));

    /// <summary>A folder with the WD archives, whichever game of the trilogy; taken only when no folder passes <see cref="IsValid"/>.</summary>
    public static bool HasData(string? dir) =>
        !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "WDFiles", "Meshes.wd"));

    /// <summary>
    /// Returns the first valid directory from: the explicit override (the game passes the player's saved choice here),
    /// the environment variable, the installer's registry entry, the GOG registry key, the default GOG folders, and
    /// the Steam libraries.
    /// </summary>
    public static string? Find(string? overridePath = null) =>
        HasData(overridePath) ? Normalize(overridePath!) : Pick(Candidates(null)); // an explicit choice is taken as it is

    /// <summary>The first candidate with the game's executable, else the first with the archives alone.</summary>
    private static string? Pick(IEnumerable<string?> candidates)
    {
        var list = candidates.ToList();
        var pick = list.FirstOrDefault(IsValid) ?? list.FirstOrDefault(HasData);
        return pick == null ? null : Normalize(pick);
    }

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>
    /// The installation a folder the player picked belongs to: the folder itself, its parent (they picked
    /// <c>WDFiles</c>) or one of its subfolders (a folder holding several Earth 2150 games); null when none fits.
    /// </summary>
    public static string? Resolve(string? chosen)
    {
        if (string.IsNullOrWhiteSpace(chosen))
            return null;
        string full;
        try
        {
            full = Normalize(chosen.Trim().Trim('"'));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        return Pick(new[] { full, Path.GetDirectoryName(full) }.Concat(Subdirectories(full)));
    }

    private static IEnumerable<string?> Candidates(string? overridePath)
    {
        yield return overridePath;
        yield return Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (OperatingSystem.IsWindows())
        {
            yield return RegistryString(Registry.CurrentUser, RegistryKey, RegistryValue);
            yield return GogRegistryPath();
        }

        // Default GOG folders. GOG installs every language edition (English, German, French, Polish, ...) under the same
        // game id and folder name; the Windows folder names are the same in every Windows language (Explorer only
        // shows them translated), but Program Files may be on another drive.
        foreach (var programFiles in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     @"C:\Program Files (x86)",
                 }.Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            yield return Path.Combine(programFiles, "GOG Galaxy", "Games", "Earth 2150");
            yield return Path.Combine(programFiles, "GOG Galaxy", "Games", "Earth 2150 - Escape from the Blue Planet");
        }

        yield return @"C:\GOG Games\Earth 2150";
        yield return @"C:\GOG Games\Earth 2150 - Escape from the Blue Planet";
        if (OperatingSystem.IsWindows())
        {
            foreach (var steam in SteamCandidates())
                yield return steam;
        }
    }

    /// <summary>
    /// The language GOG installed (GOG sells English, German, French, Polish and Russian editions under one game id):
    /// the "language" field of the folder's <c>goggame-*.info</c> ("German"), else the first of its "languages" ("de");
    /// "" when the folder has no such file (Steam, a copied folder). The game's own file is preferred over a DLC's.
    /// </summary>
    public static string GogLanguage(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return "";
        string[] files;
        try
        {
            files = Directory.GetFiles(dir, "goggame-*.info");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }

        foreach (var file in files.OrderBy(f => Path.GetFileName(f).Contains(GogGameId, StringComparison.Ordinal) ? 0 : 1).ThenBy(f => f, StringComparer.Ordinal))
        {
            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                var root = json.RootElement;
                if (root.TryGetProperty("language", out var language) && language.ValueKind == System.Text.Json.JsonValueKind.String &&
                    language.GetString() is { Length: > 0 } name)
                    return name.Trim();
                if (root.TryGetProperty("languages", out var languages) && languages.ValueKind == System.Text.Json.JsonValueKind.Array &&
                    languages.EnumerateArray().Select(l => l.ValueKind == System.Text.Json.JsonValueKind.String ? l.GetString() : null)
                        .FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) is { } first)
                    return first.Trim();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
            }
        }

        return "";
    }

    [SupportedOSPlatform("windows")]
    private static string? GogRegistryPath()
    {
        foreach (var root in new[] { @"SOFTWARE\WOW6432Node\GOG.com\Games\", @"SOFTWARE\GOG.com\Games\" })
        {
            if (RegistryString(Registry.LocalMachine, root + GogGameId, "path") is { } path)
                return path;
        }

        return null;
    }

    /// <summary>Folders named after the game in every Steam library, and their subfolders (a trilogy folder).</summary>
    [SupportedOSPlatform("windows")]
    private static List<string> SteamCandidates()
    {
        var roots = new[]
        {
            RegistryString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
            RegistryString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            RegistryString(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
            @"C:\Program Files (x86)\Steam",
        };
        var libraries = new List<string>();
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;
            libraries.Add(root);
            libraries.AddRange(LibraryFolders(Path.Combine(root, "steamapps", "libraryfolders.vdf")));
        }

        var found = new List<string>();
        foreach (var library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var dir in Subdirectories(Path.Combine(library, "steamapps", "common")))
            {
                if (!Path.GetFileName(dir).Replace(" ", "").Contains("Earth2150", StringComparison.OrdinalIgnoreCase))
                    continue;
                found.Add(dir);
                found.AddRange(Subdirectories(dir));
            }
        }

        return found;
    }

    /// <summary>The "path" entries of Steam's libraryfolders.vdf (a quoted key/value text format).</summary>
    private static List<string> LibraryFolders(string vdf)
    {
        var paths = new List<string>();
        if (!File.Exists(vdf))
            return paths;
        try
        {
            foreach (var raw in File.ReadLines(vdf))
            {
                var line = raw.Trim();
                if (!line.StartsWith("\"path\"", StringComparison.OrdinalIgnoreCase))
                    continue;
                var open = line.IndexOf('"', 6);
                var close = open >= 0 ? line.IndexOf('"', open + 1) : -1;
                if (open >= 0 && close > open)
                    paths.Add(line[(open + 1)..close].Replace(@"\\", @"\"));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return paths;
    }

    private static string[] Subdirectories(string dir)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.GetDirectories(dir) : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? RegistryString(RegistryKey hive, string key, string value)
    {
        try
        {
            using var opened = hive.OpenSubKey(key);
            return opened?.GetValue(value) as string;
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
