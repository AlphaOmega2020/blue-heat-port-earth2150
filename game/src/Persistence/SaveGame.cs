using System.Globalization;
using System.Text.Json;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Replay;
using Godot;

namespace Earth2150.Persistence;

/// <summary>
/// What a game was started with, as far as it decides the simulation: the level, the skirmish setup (its
/// <see cref="Menu.SkirmishSettings.Serialize"/> text), the local player, the computer players' level for non-skirmish
/// starts, and for campaign levels the campaign context (see <see cref="SaveCampaign"/>).
/// </summary>
public sealed record SaveLaunch(string LevelId, string? Skirmish, int LocalPlayer, string AiLevel, SaveCampaign? Campaign = null, bool UnitLimit = false);

/// <summary>
/// The campaign context of a campaign level: faction, difficulty, and for a campaign mission its number, attempt and
/// the campaign state from before the mission (the mission's carry-over is derived from it again on load, exactly
/// as when the mission was started). The home base between missions (<paramref name="Base"/>) has the campaign state
/// it was entered with and no mission. Free play of a campaign level has no mission number and no state.
/// </summary>
public sealed record SaveCampaign(string Faction, int Difficulty, int? Mission, int Attempts, string? StateJson, bool Base = false);

/// <summary>
/// A save game or a replay (same format): the launch, the recorded live inputs with state-hash checkpoints
/// (<see cref="CommandLog"/>), and display information for the lists. Loading rebuilds the level from the launch and
/// replays the inputs up to <see cref="CommandLog.EndTick"/>; watching plays them from the start.
/// <para>File: one JSON object, <c>{"format":"E2150R-Save","version":1,"kind":"save",...,"launch":{...},"log":{...}}</c>
/// (<c>.e2save</c> in <c>saves/</c>, <c>.e2replay</c> in <c>replays/</c>, see <see cref="SaveStore"/>).</para>
/// </summary>
public sealed class SaveGame
{
    public const string Format = "E2150R-Save";
    public const int CurrentVersion = 1;

    public const string KindSave = "save";
    public const string KindQuickSave = "quicksave";
    /// <summary>Written by the autosave (GameSession.Autosave.cs) into one of its rotating slots.</summary>
    public const string KindAutosave = "autosave";
    public const string KindReplay = "replay";

    public string Kind { get; set; } = KindSave;
    public string Name { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.UtcNow;
    /// <summary>Build fingerprint of the simulation and game code (a different build may replay differently).</summary>
    public string Build { get; set; } = CurrentBuild;
    public required SaveLaunch Launch { get; init; }
    public string LevelName { get; set; } = "";
    /// <summary>Faction of the local player (ED, UCS, LC), for the lists.</summary>
    public string Faction { get; set; } = "";
    /// <summary>State hash right after the level was set up (tick 0): a different value means other level data or rules.</summary>
    public ulong StartHash { get; set; }
    public required CommandLog Log { get; init; }
    /// <summary>Outcome for replays ("Sieg", "Niederlage", ...), optional.</summary>
    public string? Result { get; set; }

    /// <summary>
    /// The message history at the moment of saving (a JSON array of UI.MessageHistory), optional. Presentation only:
    /// loading shows it again; the replayed inputs and the checkpoints do not depend on it.
    /// </summary>
    public string? Messages { get; set; }

    /// <summary>
    /// What the player had seen at the moment of saving (a JSON object of Audio.SightingMemory), optional, so that loading
    /// does not report it again; <see cref="SeenHomeBase"/>: of a campaign's home base next to a mission. Presentation only,
    /// as <see cref="Messages"/>.
    /// </summary>
    public string? Seen { get; set; }

    public string? SeenHomeBase { get; set; }

    /// <summary>The file it was read from (not stored).</summary>
    public string? Path { get; set; }

    public int Ticks => Log.EndTick;
    public bool IsReplay => Kind == KindReplay;

    /// <summary>Game time as m:ss or h:mm:ss.</summary>
    public static string FormatTime(int ticks)
    {
        var time = TimeSpan.FromSeconds(ticks / (double)SimWorld.TicksPerSecond);
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    public static string CurrentBuild =>
        $"sim-{Short(typeof(SimWorld).Assembly)}/game-{Short(typeof(SaveGame).Assembly)}";

    private static string Short(System.Reflection.Assembly assembly) => assembly.ManifestModule.ModuleVersionId.ToString("N")[..8];

    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("format", Format);
            w.WriteNumber("version", CurrentVersion);
            w.WriteString("kind", Kind);
            w.WriteString("name", Name);
            w.WriteString("created", Created.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
            w.WriteString("build", Build);
            w.WriteString("levelName", LevelName);
            w.WriteString("faction", Faction);
            w.WriteNumber("ticks", Ticks);
            if (Result != null)
                w.WriteString("result", Result);
            w.WriteString("startHash", CommandLog.Hex(StartHash));
            w.WriteStartObject("launch");
            w.WriteString("level", Launch.LevelId);
            if (Launch.Skirmish != null)
                w.WriteString("skirmish", Launch.Skirmish);
            w.WriteNumber("localPlayer", Launch.LocalPlayer);
            w.WriteString("ai", Launch.AiLevel);
            if (Launch.UnitLimit)
                w.WriteBoolean("unitLimit", true); // the original's military unit limit (skirmish setups carry it themselves too)
            if (Launch.Campaign is { } c)
            {
                w.WriteStartObject("campaign");
                w.WriteString("faction", c.Faction);
                w.WriteNumber("difficulty", c.Difficulty);
                if (c.Mission is { } mission)
                    w.WriteNumber("mission", mission);
                w.WriteNumber("attempts", c.Attempts);
                if (c.Base)
                    w.WriteBoolean("base", true);
                if (c.StateJson != null)
                    w.WriteString("state", c.StateJson);
                w.WriteEndObject();
            }

            w.WriteEndObject();
            if (Messages != null)
            {
                w.WritePropertyName("messages");
                w.WriteRawValue(Messages);
            }

            if (Seen != null)
            {
                w.WritePropertyName("seen");
                w.WriteRawValue(Seen);
            }

            if (SeenHomeBase != null)
            {
                w.WritePropertyName("seenHomeBase");
                w.WriteRawValue(SeenHomeBase);
            }

            w.WritePropertyName("log");
            Log.Write(w);
            w.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Reads a save; throws <see cref="InvalidDataException"/> (or a JSON error) for other files.</summary>
    public static SaveGame FromJson(string json, string? path = null)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("format", out var format) || format.GetString() != Format)
            throw new InvalidDataException("not a save game");
        var version = root.GetProperty("version").GetInt32();
        if (version > CurrentVersion)
            throw new InvalidDataException($"save version {version} is newer than this game ({CurrentVersion})");
        var l = root.GetProperty("launch");
        SaveCampaign? campaign = null;
        if (l.TryGetProperty("campaign", out var c))
        {
            campaign = new SaveCampaign(c.GetProperty("faction").GetString() ?? "", c.GetProperty("difficulty").GetInt32(),
                c.TryGetProperty("mission", out var m) ? m.GetInt32() : null, c.TryGetProperty("attempts", out var a) ? a.GetInt32() : 0,
                c.TryGetProperty("state", out var s) ? s.GetString() : null, c.TryGetProperty("base", out var b) && b.ValueKind == JsonValueKind.True);
        }

        var launch = new SaveLaunch(l.GetProperty("level").GetString() ?? "", l.TryGetProperty("skirmish", out var sk) ? sk.GetString() : null,
            l.GetProperty("localPlayer").GetInt32(), l.TryGetProperty("ai", out var ai) ? ai.GetString() ?? "normal" : "normal", campaign,
            l.TryGetProperty("unitLimit", out var unitLimit) && unitLimit.ValueKind == JsonValueKind.True);
        return new SaveGame
        {
            Kind = Text(root, "kind") ?? KindSave,
            Name = Text(root, "name") ?? "",
            Created = DateTime.TryParse(Text(root, "created"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var created) ? created : DateTime.MinValue,
            Build = Text(root, "build") ?? "",
            LevelName = Text(root, "levelName") ?? launch.LevelId,
            Faction = Text(root, "faction") ?? "",
            Result = Text(root, "result"),
            Messages = root.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array ? messages.GetRawText() : null,
            Seen = root.TryGetProperty("seen", out var seen) && seen.ValueKind == JsonValueKind.Object ? seen.GetRawText() : null,
            SeenHomeBase = root.TryGetProperty("seenHomeBase", out var seenBase) && seenBase.ValueKind == JsonValueKind.Object ? seenBase.GetRawText() : null,
            StartHash = CommandLog.ParseHex(Text(root, "startHash")),
            Launch = launch,
            Log = CommandLog.Read(root.GetProperty("log")),
            Path = path,
        };
    }

    private static string? Text(JsonElement root, string name) => root.TryGetProperty(name, out var value) ? value.GetString() : null;
}

/// <summary>
/// Save and replay files: <c>user://saves/*.e2save</c> and <c>user://replays/*.e2replay</c>, or under the directory given
/// with <c>--save-dir=DIR</c> (tests). Under <c>--no-save</c> nothing is written into user://; an explicit
/// <c>--save-dir</c> stays writable (like <c>--campaign-dir</c>). Files are written to a temporary name and moved.
/// </summary>
public static class SaveStore
{
    public const string SaveExtension = ".e2save";
    public const string ReplayExtension = ".e2replay";
    public const string QuickSaveFile = "quicksave" + SaveExtension;

    private static string? _root;

    /// <summary>Base directory (absolute).</summary>
    public static string Root => _root ??= OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--save-dir=", StringComparison.Ordinal)) is { } arg
        ? System.IO.Path.GetFullPath(arg["--save-dir=".Length..])
        : ProjectSettings.GlobalizePath("user://");

    public static bool IsRedirected => OS.GetCmdlineUserArgs().Any(a => a.StartsWith("--save-dir=", StringComparison.Ordinal));

    /// <summary>False under <c>--no-save</c> unless <c>--save-dir</c> redirected the files.</summary>
    public static bool IsWritable => !RunFlags.NoSave || IsRedirected;

    public static string SaveDirectory => System.IO.Path.Combine(Root, "saves");
    public static string ReplayDirectory => System.IO.Path.Combine(Root, "replays");

    public static string QuickSavePath => System.IO.Path.Combine(SaveDirectory, QuickSaveFile);

    /// <summary>A file name for a save called <paramref name="name"/> (letters, digits, spaces, - and _ kept).</summary>
    public static string PathForName(string name, bool replay = false)
    {
        var clean = new string(name.Trim().Select(ch => char.IsLetterOrDigit(ch) || ch is ' ' or '-' or '_' ? ch : '_').ToArray()).Trim();
        if (clean.Length == 0)
            clean = "Spielstand";
        if (clean.Length > 60)
            clean = clean[..60];
        return System.IO.Path.Combine(replay ? ReplayDirectory : SaveDirectory, clean + (replay ? ReplayExtension : SaveExtension));
    }

    /// <summary>Writes a save (returns the path), or null when saving is not allowed or fails (logged).</summary>
    public static string? Write(SaveGame save, string path)
    {
        if (!IsWritable)
        {
            GD.Print($"Save skipped (--no-save): {path}");
            return null;
        }

        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, save.ToJson());
            File.Move(temp, path, overwrite: true);
            save.Path = path;
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            GD.PushError($"Could not write {path}: {e.Message}");
            return null;
        }
    }

    public static SaveGame? Read(string path)
    {
        try
        {
            return SaveGame.FromJson(File.ReadAllText(path), path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException
                                      or FormatException or NotSupportedException or InvalidOperationException)
        {
            GD.PushWarning($"Save {path} could not be read: {e.Message}");
            return null;
        }
    }

    /// <summary>The saves (or replays), newest first; unreadable files are skipped.</summary>
    public static List<SaveGame> List(bool replays = false)
    {
        var directory = replays ? ReplayDirectory : SaveDirectory;
        if (!Directory.Exists(directory))
            return [];
        return Directory.GetFiles(directory, "*" + (replays ? ReplayExtension : SaveExtension))
            .Select(Read).OfType<SaveGame>()
            .OrderByDescending(s => s.Created).ToList();
    }

    public static bool Delete(string path)
    {
        if (!IsWritable)
            return false;
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Could not delete {path}: {e.Message}");
            return false;
        }
    }
}
