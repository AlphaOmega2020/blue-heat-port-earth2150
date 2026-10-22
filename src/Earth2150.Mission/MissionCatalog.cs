using Earth2150.Formats.Wd;
using Earth2150.Scripting;

namespace Earth2150.Mission;

/// <summary>A player created by a campaign script (CreateGamePlayer). Race 1 UCS, 2 ED, 3 LC.</summary>
public sealed record CampaignPlayer(int Number, int Race, bool IsAi);

/// <summary>
/// One level registered by a campaign script (RegisterMission). <see cref="ScriptPath"/> is the full game path of the
/// mission script; <see cref="Flags"/> are the campaign's mission flags (255 marks base worlds).
/// </summary>
public sealed record MissionEntry(
    string LevelId,
    string ScriptPath,
    string Campaign,
    int MissionNumber,
    string? BriefingId,
    int Flags,
    IReadOnlyList<int> NextMissions,
    int LocalPlayer,
    IReadOnlyList<CampaignPlayer> Players)
{
    public bool IsBase => Flags == 255;
}

/// <summary>
/// Level → mission script mapping, taken from the data: every campaign script (Scripts\Campaigns\*\*.eco) is run
/// up to its first state with a recording host, which captures its RegisterMission and CreateGamePlayer calls.
/// Full campaigns win over tutorials, which win over demos. The base worlds (!baseUCS, !baseED, !baseLC) are
/// registered by every campaign with that campaign's own script; <see cref="Find(string, string?)"/> takes the
/// campaign to choose one.
/// </summary>
public sealed class MissionCatalog
{
    private readonly Dictionary<string, MissionEntry> _byLevel = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MissionEntry> _entries = [];
    private readonly List<MissionEntry> _registrations = [];
    private readonly GameFileSystem _fs;

    /// <summary>One entry per level (the highest-priority registration).</summary>
    public IReadOnlyList<MissionEntry> Entries => _entries;

    /// <summary>Every registration of every campaign script, including the same level registered by several campaigns.</summary>
    public IReadOnlyList<MissionEntry> Registrations => _registrations;

    /// <summary>Campaign script names (e.g. CampaignUCS, TutorialED, CampaignED-Demo) in priority order.</summary>
    public IReadOnlyList<string> Campaigns => _registrations.Select(e => e.Campaign).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Problems found while running campaign scripts (they never abort the build).</summary>
    public IReadOnlyList<string> Warnings { get; }

    private MissionCatalog(GameFileSystem fs, List<string> warnings)
    {
        _fs = fs;
        Warnings = warnings;
    }

    public static MissionCatalog Build(GameFileSystem fs)
    {
        var warnings = new List<string>();
        var catalog = new MissionCatalog(fs, warnings);
        var campaigns = fs.List("scripts\\campaigns\\", ".eco")
            .Where(e => !e.Name.Contains("\\missions\\", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => Priority(e.Name))
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var entry in campaigns)
        {
            try
            {
                catalog.Add(EcoLoader.FromEntry(entry));
            }
            catch (Exception e) when (e is ScriptFaultException or EcoFormatException)
            {
                warnings.Add($"{entry.Name}: {e.Message}");
            }
        }

        return catalog;
    }

    private static int Priority(string name)
    {
        var file = Path.GetFileName(name);
        if (file.Contains("demo", StringComparison.OrdinalIgnoreCase))
            return 2;
        return file.StartsWith("Tutorial", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    /// <summary>
    /// The registered mission for a level id such as <c>!111</c>, or null. With <paramref name="campaign"/> (a campaign
    /// script name such as <c>CampaignUCS</c>) that campaign's registration is preferred; this matters for the base
    /// worlds, which every campaign registers with its own script.
    /// </summary>
    public MissionEntry? Find(string levelId, string? campaign = null)
    {
        if (campaign != null && _registrations.FirstOrDefault(e =>
                string.Equals(e.LevelId, levelId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.Campaign, campaign, StringComparison.OrdinalIgnoreCase)) is { } own)
            return own;
        if (_byLevel.TryGetValue(levelId, out var entry))
            return entry;

        // Unregistered campaign-style level ("!NNN"): fall back to a matching MissionNNN script if one exists.
        var digits = levelId.TrimStart('!');
        if (digits.Length == 0 || !digits.All(char.IsDigit))
            return null;
        var script = _fs.List("scripts\\campaigns\\", $"\\missions\\mission{digits}.eco").FirstOrDefault();
        if (script == null)
            return null;
        var race = digits[0] switch { '1' => 1, '2' => 2, '3' => 3, _ => 1 };
        return new MissionEntry(levelId, script.Name, "(by name)", -1, null, 0, [], race,
            [new CampaignPlayer(1, 1, race != 1), new CampaignPlayer(2, 2, race != 2), new CampaignPlayer(3, 3, race != 3)]);
    }

    private void Add(EcoFile campaign)
    {
        var host = new CampaignRecorder();
        var instance = ScriptInstance.Create(campaign, host, MissionHandles.Mission,
            new ScriptOptions { DivideError = DivideErrorBehavior.ReturnZero });
        instance.Tick(); // state 0 registers every mission
        var local = host.Players.FirstOrDefault(p => !p.IsAi)?.Number ?? 1;
        var name = Path.GetFileNameWithoutExtension(campaign.Name);
        foreach (var m in host.Missions)
        {
            var path = $"Scripts\\Campaigns\\{m.Script}.eco";
            if (!_fs.Exists(path))
                continue;
            var entry = new MissionEntry(m.Level, _fs.Find(path)!.Name, name, m.Number, string.IsNullOrEmpty(m.Briefing) ? null : m.Briefing,
                m.Flags, m.Next, local, host.Players);
            _registrations.Add(entry);
            if (_byLevel.TryAdd(m.Level, entry))
                _entries.Add(entry);
        }
    }

    private sealed record Registered(int Number, string Level, string Script, string Briefing, int Flags, IReadOnlyList<int> Next);

    /// <summary>Records CreateGamePlayer and RegisterMission; every other native returns 0.</summary>
    private sealed class CampaignRecorder : IScriptHost
    {
        public List<CampaignPlayer> Players { get; } = [];
        public List<Registered> Missions { get; } = [];

        public int CallNative(in NativeCall call)
        {
            switch (call.Name)
            {
                case "CreateGamePlayer":
                    var number = call.Arg(0);
                    Players.RemoveAll(p => p.Number == number);
                    Players.Add(new CampaignPlayer(call.Arg(0), call.Arg(1), call.Arg(2) != 0));
                    break;
                case "RegisterMission":
                {
                    var next = new List<int>();
                    for (var i = 10; i < call.ArgumentCount; i++)
                        next.Add(call.Arg(i));
                    Missions.Add(new Registered(call.Arg(0), call.GetString(1), call.GetString(2), call.GetString(3), call.Arg(4), next));
                    break;
                }
                case "GetDifficultyLevel":
                    return 1;
            }

            return call.Function.ReturnsString ? call.ReturnString(string.Empty) : 0;
        }
    }
}
