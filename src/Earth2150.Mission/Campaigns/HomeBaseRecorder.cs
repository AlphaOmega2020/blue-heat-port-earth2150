using Earth2150.Formats.Wd;
using Earth2150.Scripting;

namespace Earth2150.Mission.Campaigns;

/// <summary>
/// Runs a campaign's home base script (e.g. <c>UCS\Missions\UCSbaseUCSscript</c>) without a world, up to its first
/// evaluation of the evacuation (the first GetMoneySentToOrbit call), and records what it sets up at the start of the
/// campaign: the evacuation target (script data slot 0 and goal 0), the report timer, the phase goals, the opening
/// briefings, and the players' research/building permissions and script data. In the original the base world ran for
/// the whole campaign; here it does too (<see cref="CampaignWorldLink"/>; with <c>--base-world=off</c> only between
/// missions), and these values seed the campaign state before it starts. The building permissions do not: they are the
/// base world's own, and only a base carried from before it kept them needs them from here
/// (<see cref="CampaignWorldLink.Create"/>).
/// </summary>
public sealed class HomeBaseRecorder : IScriptHost
{
    /// <summary>Marker passed for GetName(); the UI replaces it with the commander's name.</summary>
    public const string PlayerNameMarker = "{player}";

    private bool _stopped;

    public int Difficulty { get; init; } = 1;

    public List<CampaignText> Goals { get; } = [];
    public List<CampaignText> Briefings { get; } = [];
    public SortedDictionary<int, SortedDictionary<int, int>> ScriptData { get; } = new();
    public SortedDictionary<int, SortedDictionary<string, bool>> ResearchPermissions { get; } = new();
    public SortedDictionary<int, SortedDictionary<string, bool>> BuildingPermissions { get; } = new();
    public int ReportInterval { get; private set; }

    /// <summary>Runs <paramref name="script"/> for at most <paramref name="maxTicks"/> ticks. Script faults end the run early.</summary>
    public static HomeBaseRecorder Run(EcoFile script, int difficulty = 1, int maxTicks = 4000, Action<string>? log = null)
    {
        var recorder = new HomeBaseRecorder { Difficulty = difficulty };
        var instance = ScriptInstance.Create(script, recorder, MissionHandles.Mission,
            new ScriptOptions { DivideError = DivideErrorBehavior.ReturnZero });
        try
        {
            instance.Initialize();
            for (var t = 0; t < maxTicks && !recorder._stopped; t++)
                instance.Tick();
        }
        catch (ScriptFaultException e)
        {
            log?.Invoke($"Home base script {script.Name}: {e.Message}");
        }

        return recorder;
    }

    public static HomeBaseRecorder? Run(GameFileSystem fs, string scriptPath, int difficulty = 1, Action<string>? log = null) =>
        fs.Find(scriptPath) is { } entry ? Run(EcoLoader.FromEntry(entry), difficulty, log: log) : null;

    /// <summary>Evacuation target of a player: script data slot 0, else the first argument of goal 0.</summary>
    public int EvacuationTarget(int player)
    {
        if (ScriptData.TryGetValue(player, out var data) && data.TryGetValue(0, out var target) && target > 0)
            return target;
        return Goals.FirstOrDefault(g => g.TextId.Length > 0) is { Args.Count: > 0 } goal && int.TryParse(goal.Args[0], out var value) ? value : 0;
    }

    public int CallNative(in NativeCall call)
    {
        if (_stopped)
            return Default(call);
        var player = call.Function.HasThis && MissionHandles.IsPlayer(call.This) ? MissionHandles.PlayerOf(call.This) : -1;
        switch (call.Name)
        {
            case "GetPlayer":
                return call.Arg(0) is >= 0 and < 16 ? MissionHandles.Player(call.Arg(0)) : 0;
            case "GetDifficultyLevel":
                return Difficulty;
            case "GetName":
                return call.ReturnString(PlayerNameMarker);
            case "RegisterGoal":
            {
                var text = Text(call, 1, 2);
                var id = call.Arg(0);
                while (Goals.Count <= id)
                    Goals.Add(new CampaignText());
                Goals[id] = text;
                break;
            }
            case "AddBriefing":
                Briefings.Add(Text(call, 0, 1));
                break;
            case "SetTimer":
                if (call.Arg(0) == 0)
                    ReportInterval = call.Arg(1);
                break;
            case "SetScriptData" when player >= 0:
                Map(ScriptData, player)[call.Arg(0)] = call.Arg(1);
                break;
            case "EnableResearch" when player >= 0:
                Map(ResearchPermissions, player)[call.GetString(0)] = call.Arg(1) != 0;
                break;
            case "EnableBuilding" when player >= 0:
                Map(BuildingPermissions, player)[call.GetString(0)] = call.Arg(1) != 0;
                break;
            case "GetMoneySentToOrbit" or "GetMoneyFromFinishedMissions":
                // The base script's evaluation loop starts here: everything before it is the campaign set-up.
                _stopped = true;
                break;
        }

        return Default(call);
    }

    private static int Default(in NativeCall call) => call.Function.ReturnsString ? call.ReturnString(string.Empty) : 0;

    private static SortedDictionary<int, TValue> Map<TValue>(SortedDictionary<int, SortedDictionary<int, TValue>> maps, int player)
    {
        if (!maps.TryGetValue(player, out var map))
            maps[player] = map = new SortedDictionary<int, TValue>();
        return map;
    }

    private static SortedDictionary<string, bool> Map(SortedDictionary<int, SortedDictionary<string, bool>> maps, int player)
    {
        if (!maps.TryGetValue(player, out var map))
            maps[player] = map = new SortedDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        return map;
    }

    /// <summary>A text id and its format arguments (string pointers become strings, other values ints).</summary>
    private static CampaignText Text(in NativeCall call, int textArg, int firstArg)
    {
        var text = new CampaignText { TextId = call.GetString(textArg) };
        var inst = call.Instance;
        for (var i = firstArg; i < call.ArgumentCount; i++)
        {
            var value = call.Arg(i);
            var v = (uint)value;
            var isString = (v - ScriptInstance.ReadOnlyBase < (uint)inst.File.ReadOnlyData.Length ||
                            v - ScriptInstance.ArenaBase < (uint)inst.Options.StringArenaSize) && inst.TryReadString(value, out _);
            text.Args.Add(isString ? inst.ReadString(value) : value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return text;
    }
}
