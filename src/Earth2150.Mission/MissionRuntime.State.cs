using System.Globalization;

namespace Earth2150.Mission;

/// <summary>A goal of a carried mission runtime (text id, arguments as "i:123" / "s:text", enabled, state).</summary>
public sealed class MissionGoalState
{
    public int Id { get; set; }
    public string TextId { get; set; } = "";
    public List<string> Args { get; set; } = [];
    public bool Enabled { get; set; }
    public GoalState State { get; set; }
}

/// <summary>
/// The state of a mission script that lives on across missions (a campaign's home base script): the script's memory,
/// its clock, timers, goals, the end-mission button, recorded values, the research permissions it decided and its world's
/// building permissions. Plain data, JSON serialisable. Unit handles in the script's memory are not remapped (the base
/// scripts keep only player handles and counters; script units travel with the world snapshot, or on board a transporter
/// with CampaignBaseWorldState.ScriptUnitsOnBoard).
/// </summary>
public sealed class MissionRuntimeState
{
    public string Script { get; set; } = "";
    public int MissionTime { get; set; }
    /// <summary>[interval, next] per timer 0..7.</summary>
    public List<int[]> Timers { get; set; } = [];
    public List<MissionGoalState> Goals { get; set; } = [];
    public bool EndMissionButton { get; set; }
    public SortedDictionary<string, int> Recorded { get; set; } = new(StringComparer.Ordinal);
    public SortedDictionary<int, SortedDictionary<string, bool>> ResearchPermissions { get; set; } = new();
    /// <summary>
    /// The EnableBuilding decisions of this world per player: the original keeps them for each world (0x52D750), so they
    /// travel with the script and not with the campaign's players (<see cref="Campaigns.CampaignCarryOver"/>). Null: a state
    /// written before they were kept here.
    /// </summary>
    public SortedDictionary<int, SortedDictionary<string, bool>>? BuildingPermissions { get; set; }
}

public sealed partial class MissionRuntime
{
    /// <summary>The runtime's carried state (see <see cref="MissionRuntimeState"/>), or null without a script.</summary>
    public MissionRuntimeState? SaveState()
    {
        if (_script == null)
            return null;
        var state = new MissionRuntimeState
        {
            Script = Convert.ToBase64String(_script.SaveState()), MissionTime = MissionTime, EndMissionButton = EndMissionButtonEnabled,
            Timers = _timers.Select(t => new[] { t.Interval, t.Next }).ToList(),
            Recorded = new SortedDictionary<string, int>(_recorded, StringComparer.Ordinal),
        };
        foreach (var goal in _goals.Values)
        {
            var (textId, args) = _goalTexts.TryGetValue(goal.Id, out var text) ? text : (goal.TextId, []);
            state.Goals.Add(new MissionGoalState
            {
                Id = goal.Id, TextId = textId, Enabled = goal.Enabled, State = goal.State,
                Args = args.Select(a => a is string s ? "s:" + s : "i:" + Convert.ToString(a, CultureInfo.InvariantCulture)).ToList(),
            });
        }

        foreach (var (player, map) in _researchPermissions)
            state.ResearchPermissions[player] = new SortedDictionary<string, bool>(map, StringComparer.OrdinalIgnoreCase);
        state.BuildingPermissions = new SortedDictionary<int, SortedDictionary<string, bool>>();
        foreach (var player in World.ScriptingIfPresent?.Players ?? [])
        {
            if (player.BuildingPermissions.Count > 0)
                state.BuildingPermissions[player.Player] = new SortedDictionary<string, bool>(player.BuildingPermissions.ToDictionary(), StringComparer.OrdinalIgnoreCase);
        }

        return state;
    }

    /// <summary>
    /// Continues a script from a carried state instead of starting it (call right after <see cref="Create"/>, before the
    /// first <see cref="Tick"/>): the script's Initialize is not run again. A state of another script size is ignored
    /// (logged); returns whether it was applied.
    /// </summary>
    public bool RestoreState(MissionRuntimeState state)
    {
        if (_script == null)
            return false;
        var bytes = Convert.FromBase64String(state.Script);
        if (bytes.Length != 4 + _script.File.DataSize)
        {
            Log($"Mission {LevelId}: carried script state has the wrong size ({bytes.Length}); the script starts over.");
            return false;
        }

        _script.LoadState(bytes);
        _initialized = true;
        MissionTime = state.MissionTime;
        for (var i = 0; i < TimerCount; i++)
            _timers[i] = i < state.Timers.Count && state.Timers[i] is [var interval, var next] ? (interval, next) : (0, 0);
        _goals.Clear();
        _goalTexts.Clear();
        foreach (var goal in state.Goals.OrderBy(g => g.Id))
        {
            var args = goal.Args.Select(a => a.StartsWith("s:", StringComparison.Ordinal) ? a[2..]
                : (object?)(int.TryParse(a.AsSpan(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0)).ToArray();
            RegisterGoal(goal.Id, goal.TextId, args);
            _goals[goal.Id] = _goals[goal.Id] with { Enabled = goal.Enabled, State = goal.State };
        }

        _goalsDirty = true;
        foreach (var (key, value) in state.Recorded)
            _recorded[key] = value;
        foreach (var (player, map) in state.ResearchPermissions)
        {
            var permissions = new SortedDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var (topic, enabled) in map)
            {
                permissions[topic] = enabled;
                World.ScriptSetResearchEnabled(player, topic, enabled);
            }

            _researchPermissions[player] = permissions;
        }

        RestoreBuildingPermissions(state.BuildingPermissions);
        SetEndMissionButton(state.EndMissionButton, null);
        RefreshKnownUnits();
        return true;
    }

    /// <summary>Sets this world's building permissions as a continued script had decided them (none for null).</summary>
    internal void RestoreBuildingPermissions(SortedDictionary<int, SortedDictionary<string, bool>>? permissions)
    {
        foreach (var (player, map) in permissions ?? [])
        {
            var script = World.Scripting.Player(player);
            foreach (var (building, enabled) in map ?? []) // a damaged file may have null here
                script.SetBuildingEnabled(building, enabled);
        }
    }
}
