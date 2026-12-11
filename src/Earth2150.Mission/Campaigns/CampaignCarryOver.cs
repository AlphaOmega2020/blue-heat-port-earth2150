using Earth2150.Simulation;

namespace Earth2150.Mission.Campaigns;

/// <summary>
/// What a campaign mission inherits from the campaign (<see cref="MissionContext.CarryOver"/>): the players' research,
/// research permissions and script data, the evacuation money and the campaign clock. In the original the campaign's
/// player objects lived on across every world, so research, its permissions and script data simply persisted; the remake
/// applies them to the fresh <see cref="SimWorld"/> before the mission script's first tick.
/// <para>Building permissions are not among it: the original's player keeps them for each world. EnableBuilding
/// (0x4733D0 → 0x52D750) changes only the lists of the world its script runs in; a world that is added starts with every
/// building the player knows on offer and nothing forbidden (0x46D030 → 0x5289B0), and unloading a world empties only its
/// own lists (0x46D0D0 → 0x528A30). So a mission starts without bans, only its own script forbids buildings, and the home
/// base, loaded for the whole campaign, keeps its own (<see cref="MissionRuntimeState.BuildingPermissions"/>).</para>
/// </summary>
public sealed class CampaignCarryOver
{
    /// <summary>Campaign script name, e.g. <c>CampaignUCS</c> (picks the campaign's own base-world scripts).</summary>
    public required string Campaign { get; init; }

    /// <summary>Campaign mission number being played (null for base worlds and free play).</summary>
    public int? MissionNumber { get; init; }

    public int LocalPlayer { get; init; }

    public int Difficulty { get; init; } = 1;

    /// <summary>GetMoneySentToOrbit.</summary>
    public long MoneySentToOrbit { get; init; }

    /// <summary>GetMoneyFromFinishedMissions.</summary>
    public long MoneyFromMissions { get; init; }

    /// <summary>GetCampaignTime at the start of the mission (ticks).</summary>
    public long CampaignTicks { get; init; }

    /// <summary>The campaign script's <c>SetTime</c> (<see cref="CampaignState.StartTime"/>), for a base started from its level.</summary>
    public int? StartTime { get; init; }

    /// <summary>Per-player state to apply (copies; the runtime never changes the campaign's own objects).</summary>
    public IReadOnlyList<CampaignPlayerState> Players { get; init; } = [];

    /// <summary>Applies the carried state to a world (research, its permissions, script data). Unknown names are ignored.</summary>
    public void ApplyTo(SimWorld world)
    {
        foreach (var player in Players.OrderBy(p => p.Number))
        {
            var script = world.Scripting.Player(player.Number);
            foreach (var topic in player.Research)
                world.ScriptGrantResearch(player.Number, topic);
            foreach (var (topic, enabled) in player.ResearchPermissions)
                world.ScriptSetResearchEnabled(player.Number, topic, enabled);
            foreach (var (slot, value) in player.ScriptData)
                script.SetScriptData(slot, value);
        }
    }
}

/// <summary>
/// The result of a finished campaign mission, as handed to <see cref="CampaignRuntime.CompleteMission"/>: outcome, the
/// script's ordered EnableNextMission calls, what the players carry on, money and statistics.
/// </summary>
public sealed class CampaignMissionOutcome
{
    public required bool Won { get; init; }

    /// <summary>Mission time in ticks.</summary>
    public long Ticks { get; init; }

    /// <summary>EnableNextMission(next, enable) calls of the mission script, in call order (raw enable values).</summary>
    public IReadOnlyList<(int Next, int Enable)> NextMissionCalls { get; init; } = [];

    /// <summary>Credits the local player sent to base during the mission (GetMoneySentToBase).</summary>
    public long MoneySentToBase { get; init; }

    /// <summary>State of the campaign players at the end of the mission (research, its permissions, script data).</summary>
    public IReadOnlyList<CampaignPlayerState> Players { get; init; } = [];

    public MissionStatistics? Statistics { get; init; }

    /// <summary>
    /// The home base world at the end of the mission when it ran alongside (see <see cref="CampaignWorldLink"/>), else
    /// null (the campaign then keeps its stand-in for the base).
    /// </summary>
    public CampaignBaseWorldState? BaseWorld { get; init; }

    /// <summary>The base script's campaign codes during the mission (4 evacuation done, 5 lost, 6 the LC hero died).</summary>
    public IReadOnlyList<int> BaseCodes { get; init; } = [];

    /// <summary>Builds the outcome from a mission runtime (and its statistics) at the end of the mission.</summary>
    public static CampaignMissionOutcome From(MissionRuntime runtime, MissionStatistics? statistics, bool? won = null)
    {
        var carry = runtime.Context.CarryOver;
        var numbers = carry?.Players.Select(p => p.Number).ToList() ?? [runtime.LocalPlayer];
        if (!numbers.Contains(runtime.LocalPlayer))
            numbers.Add(runtime.LocalPlayer);
        var players = new List<CampaignPlayerState>();
        foreach (var number in numbers.Order())
        {
            var before = carry?.Players.FirstOrDefault(p => p.Number == number);
            players.Add(Harvest(runtime, number, before));
        }

        var result = won ?? runtime.Outcome?.Won ?? false;
        return new CampaignMissionOutcome
        {
            Won = result,
            Ticks = runtime.MissionTime,
            NextMissionCalls = runtime.NextMissionCalls,
            MoneySentToBase = runtime.MoneySentToBase(runtime.LocalPlayer),
            Players = players,
            Statistics = statistics,
            BaseWorld = runtime.Link?.CaptureBase(missionWon: result),
            BaseCodes = runtime.Link?.BaseCodes ?? [],
        };
    }

    /// <summary>A player's carried state at the end of a mission: what it started with plus what the mission changed.</summary>
    private static CampaignPlayerState Harvest(MissionRuntime runtime, int number, CampaignPlayerState? before)
    {
        var world = runtime.World;
        var state = new CampaignPlayerState { Number = number, Race = before?.Race ?? runtime.RaceOf(number), IsAi = before?.IsAi ?? number != runtime.LocalPlayer };
        var research = new SortedSet<string>(before?.Research ?? [], StringComparer.OrdinalIgnoreCase);
        // Only the local player's research carries on: the computer players get theirs from each mission script.
        if (number == runtime.LocalPlayer)
        {
            foreach (var id in world.Player(number).Research.Completed)
            {
                if (world.ResearchCatalog.TryGetValue(id, out var def) && !def.Gate)
                    research.Add(def.Name);
            }
        }

        state.Research = research.ToList();
        foreach (var (topic, enabled) in before?.ResearchPermissions ?? [])
            state.ResearchPermissions[topic] = enabled;
        foreach (var (topic, enabled) in runtime.ResearchPermissionsOf(number))
            state.ResearchPermissions[topic] = enabled;
        foreach (var (slot, value) in before?.ScriptData ?? [])
            state.ScriptData[slot] = value;
        foreach (var (slot, value) in world.Scripting.Player(number).ScriptData)
            state.ScriptData[slot] = value;
        return state;
    }
}
