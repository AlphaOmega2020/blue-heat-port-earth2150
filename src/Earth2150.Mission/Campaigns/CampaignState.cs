using System.Text.Json;
using System.Text.Json.Serialization;

namespace Earth2150.Mission.Campaigns;

/// <summary>Mission state as set by the campaign script (SetMissionState): stateAccomplished = 1, stateFailed = 2.</summary>
public enum CampaignMissionResult
{
    None = 0,
    Accomplished = 1,
    Failed = 2,
}

/// <summary>How a mission appears in the campaign's mission choice.</summary>
public enum CampaignMissionStatus
{
    /// <summary>Not unlocked yet.</summary>
    Locked,
    /// <summary>Unlocked (EnableMission) but its chapter has not begun (not activated yet).</summary>
    Upcoming,
    /// <summary>Unlocked and activated: can be started now.</summary>
    Available,
    /// <summary>Played and accomplished.</summary>
    Completed,
    /// <summary>Played and failed (the failure was accepted).</summary>
    Failed,
}

/// <summary>How the campaign ended (EndGame).</summary>
public enum CampaignEnding
{
    None,
    Won,
    Lost,
}

/// <summary>
/// Persistent state of one faction campaign: the campaign script's own memory and mission graph, the players' carried
/// research, its permissions and script data, the evacuation money and the mission history. Plain data, JSON serialisable
/// (<see cref="ToJson"/>/<see cref="FromJson"/>); <see cref="CampaignRuntime"/> runs the campaign script on it.
/// </summary>
public sealed class CampaignState
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>Campaign script name, e.g. <c>CampaignUCS</c>.</summary>
    public string Campaign { get; set; } = "";

    /// <summary>Game path of the campaign script.</summary>
    public string ScriptPath { get; set; } = "";

    /// <summary>Race of the local player (1 UCS, 2 ED, 3 LC).</summary>
    public int Race { get; set; }

    /// <summary>Player number of the local (human) player (CreateGamePlayer type 0).</summary>
    public int LocalPlayer { get; set; }

    /// <summary>0 easy, 1 medium, 2 hard (GetDifficultyLevel).</summary>
    public int Difficulty { get; set; } = 1;

    /// <summary>The campaign script instance's countdown and variables (<c>ScriptInstance.SaveState</c>), base64.</summary>
    public string? ScriptState { get; set; }

    /// <summary>Registered missions (RegisterMission), including the base worlds (flags 255).</summary>
    public List<CampaignMissionState> Missions { get; set; } = [];

    /// <summary>Campaign players (CreateGamePlayer) with what they carry from mission to mission.</summary>
    public List<CampaignPlayerState> Players { get; set; } = [];

    /// <summary>Base worlds loaded by the campaign (LoadBase).</summary>
    public List<CampaignBaseWorld> Bases { get; set; } = [];

    public int ActivePlayer { get; set; }
    public int ActiveWorld { get; set; }
    /// <summary>SetAvailableWorlds bit mask (bit n = world n can be visited).</summary>
    public int AvailableWorlds { get; set; }
    /// <summary>SetSeason value (0 winter ... 7 city ruins).</summary>
    public int Season { get; set; }
    /// <summary>EnableChooseMissionButton: the player may pick the next mission.</summary>
    public bool ChooseMissionEnabled { get; set; }

    /// <summary>Mission being played (StartMission raised, EndMission not yet), or null.</summary>
    public int? CurrentMission { get; set; }

    /// <summary>
    /// Game time of the campaign in ticks (GetCampaignTime): the missions and the home base running on its own between
    /// them (it ran from the start in the original).
    /// </summary>
    public long CampaignTicks { get; set; }

    /// <summary>
    /// The campaign script's <c>SetTime(dayTick)</c> (null: none): the home base's clock is set so when the base starts
    /// from its level; a carried base keeps its own clock.
    /// </summary>
    public int? StartTime { get; set; }

    /// <summary>Credits sent to base by finished missions (GetMoneyFromFinishedMissions).</summary>
    public long MoneyFromMissions { get; set; }

    /// <summary>Credits launched to orbit for the evacuation (GetMoneySentToOrbit).</summary>
    public long MoneySentToOrbit { get; set; }

    /// <summary>The home base world: its level, script and what its script sets up (evacuation target, deadline).</summary>
    public CampaignHomeBase? HomeBase { get; set; }

    /// <summary>
    /// The home base world as it was when it was last left: the end of the last mission, the start of the mission being
    /// played, or the player leaving the base for the menu (null: not run yet, the campaign starts it from the level).
    /// Restored by <see cref="CampaignWorldLink"/> when the base runs again (on its own or next to a mission).
    /// </summary>
    public CampaignBaseWorldState? BaseWorld { get; set; }

    /// <summary>
    /// How units travel between the base and the missions in the game being played ("original": the original's one
    /// transporter, "auto": a transporter per flight; see Simulation.TransportMode): set from the options when a game of
    /// the campaign starts, so saves and replays of that game (which carry this state) play it the same way. Null: a
    /// state from before the option (its games had a transporter per flight).
    /// </summary>
    public string? TransportMode { get; set; }

    /// <summary>Videos the campaign asked for that have not been shown yet (ShowVideo), oldest first.</summary>
    public List<string> PendingVideos { get; set; } = [];

    public CampaignEnding Ending { get; set; }

    /// <summary>Outro clip of the ending (EndGame argument without folder and extension), or null.</summary>
    public string? EndVideo { get; set; }

    /// <summary>Why the campaign ended (for the UI and logs).</summary>
    public string? EndReason { get; set; }

    /// <summary>Every finished mission attempt, in order.</summary>
    public List<CampaignMissionRecord> History { get; set; } = [];

    // ------------------------------------------------------------------------------------------- queries

    [JsonIgnore]
    public bool HasEnded => Ending != CampaignEnding.None;

    /// <summary>Whether any mission was played (or is being played): a fresh campaign has none.</summary>
    [JsonIgnore]
    public bool HasProgress => History.Count > 0 || CurrentMission != null;

    /// <summary>Whether the campaign was started: a mission was played or the home base ran (the campaign starts there).</summary>
    [JsonIgnore]
    public bool HasStarted => HasProgress || BaseWorld != null;

    public CampaignMissionState? Mission(int number) => Missions.FirstOrDefault(m => m.Number == number);

    public CampaignMissionState? MissionForLevel(string levelId) =>
        Missions.FirstOrDefault(m => !m.IsBase && string.Equals(m.Level, levelId, StringComparison.OrdinalIgnoreCase));

    public CampaignPlayerState Player(int number)
    {
        var player = Players.FirstOrDefault(p => p.Number == number);
        if (player == null)
        {
            player = new CampaignPlayerState { Number = number };
            Players.Add(player);
            Players.Sort((a, b) => a.Number.CompareTo(b.Number));
        }

        return player;
    }

    /// <summary>
    /// Accomplished beats everything; an unlocked and activated mission is available (also a failed one that another
    /// mission unlocked again); then failed, unlocked-but-not-yet-active (upcoming) and locked.
    /// </summary>
    public CampaignMissionStatus StatusOf(CampaignMissionState mission) => mission switch
    {
        { State: CampaignMissionResult.Accomplished } => CampaignMissionStatus.Completed,
        { Enabled: true, Active: true } when !HasEnded => CampaignMissionStatus.Available,
        { State: CampaignMissionResult.Failed } => CampaignMissionStatus.Failed,
        { Enabled: true } when !HasEnded => CampaignMissionStatus.Upcoming,
        _ => CampaignMissionStatus.Locked,
    };

    /// <summary>
    /// Missions of the campaign, by number: every regular mission, plus base worlds once a mission unlocked them (the
    /// ED campaign's mission 233 opens the UCS main base, !baseUCS, as a mission).
    /// </summary>
    [JsonIgnore]
    public IEnumerable<CampaignMissionState> PlayableMissions =>
        Missions.Where(m => !m.IsBase || m.Enabled || m.State != CampaignMissionResult.None).OrderBy(m => m.Number);

    /// <summary>Missions that can be started now, by number.</summary>
    [JsonIgnore]
    public IEnumerable<CampaignMissionState> AvailableMissions => PlayableMissions.Where(m => StatusOf(m) == CampaignMissionStatus.Available);

    /// <summary>The current chapter (1..7): the lowest chapter with an available mission, else the highest chapter reached.</summary>
    [JsonIgnore]
    public int CurrentChapter
    {
        get
        {
            var available = AvailableMissions.Select(m => m.Chapter).DefaultIfEmpty(0).Min();
            if (available > 0)
                return available;
            return PlayableMissions.Where(m => m.Active || m.State != CampaignMissionResult.None).Select(m => m.Chapter).DefaultIfEmpty(1).Max();
        }
    }

    // ------------------------------------------------------------------------------------------- JSON

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Parses a saved campaign. Throws <see cref="JsonException"/> or <see cref="InvalidDataException"/> on bad data.</summary>
    public static CampaignState FromJson(string json)
    {
        var state = JsonSerializer.Deserialize<CampaignState>(json, Json) ?? throw new InvalidDataException("empty campaign state");
        if (state.Version > CurrentVersion)
            throw new InvalidDataException($"campaign state version {state.Version} is newer than {CurrentVersion}");
        if (string.IsNullOrEmpty(state.Campaign) || state.Missions.Count == 0)
            throw new InvalidDataException("campaign state has no campaign or missions");
        return state;
    }

    /// <summary>Deep copy (via JSON).</summary>
    public CampaignState Clone() => FromJson(ToJson());
}

/// <summary>One registered mission (RegisterMission) and its campaign flags.</summary>
public sealed class CampaignMissionState
{
    /// <summary>Campaign mission number (0-based registration number, not the level id).</summary>
    public int Number { get; set; }
    /// <summary>Level id, e.g. <c>!111</c>.</summary>
    public string Level { get; set; } = "";
    /// <summary>Mission script relative to Scripts\Campaigns (without extension).</summary>
    public string Script { get; set; } = "";
    /// <summary>Short briefing text id (translateBriefingShortNNN), empty for base worlds.</summary>
    public string Briefing { get; set; } = "";
    /// <summary>Chapter bit (1, 2, 4 ... 64), 0 for tutorials, 255 for base worlds.</summary>
    public int Flags { get; set; }
    /// <summary>Position on the globe (degrees).</summary>
    public int Longitude { get; set; }
    public int Latitude { get; set; }
    /// <summary>Transport distances from the three base worlds (flight time of transporters).</summary>
    public List<int> Distances { get; set; } = [];
    /// <summary>Missions that the "next mission" positions 0..3 refer to (GetNextMission).</summary>
    public List<int> Next { get; set; } = [];
    /// <summary>EnableMission: unlocked (and not started yet).</summary>
    public bool Enabled { get; set; }
    /// <summary>ActivateMission(s): its chapter has begun, so it shows on the globe.</summary>
    public bool Active { get; set; }
    public CampaignMissionResult State { get; set; }
    /// <summary>How often the mission was started (retries included).</summary>
    public int Attempts { get; set; }

    [JsonIgnore]
    public bool IsBase => Flags == 255;

    /// <summary>Chapter 1..7 from the chapter bit (0 for tutorials and base worlds).</summary>
    [JsonIgnore]
    public int Chapter => Flags is > 0 and < 255 && (Flags & (Flags - 1)) == 0 ? System.Numerics.BitOperations.Log2((uint)Flags) + 1 : 0;
}

/// <summary>
/// A campaign player (CreateGamePlayer) and what carries over between missions. Building permissions do not (see
/// <see cref="CampaignCarryOver"/>): states written before that was found have a list of them here, which is ignored.
/// </summary>
public sealed class CampaignPlayerState
{
    public int Number { get; set; }
    public int Race { get; set; }
    public bool IsAi { get; set; }
    /// <summary>Researched topics (original names, e.g. RES_UCS_USL2), sorted.</summary>
    public List<string> Research { get; set; } = [];
    /// <summary>Last EnableResearch decision per topic.</summary>
    public SortedDictionary<string, bool> ResearchPermissions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>SetScriptData slots (e.g. slot 0 = evacuation target, set by the home base script).</summary>
    public SortedDictionary<int, int> ScriptData { get; set; } = new();
}

/// <summary>A base world (LoadBase): world number, the mission number of its level and its owner.</summary>
public sealed class CampaignBaseWorld
{
    public int World { get; set; }
    public int Mission { get; set; }
    public int Owner { get; set; }
}

/// <summary>A localized text with its format arguments (briefings recorded from a script).</summary>
public sealed class CampaignText
{
    public string TextId { get; set; } = "";
    /// <summary>Arguments: ints or strings, as the script passed them.</summary>
    public List<string> Args { get; set; } = [];
}

/// <summary>What the home base script sets up at the start of the campaign (recorded, see <see cref="HomeBaseRecorder"/>).</summary>
public sealed class CampaignHomeBase
{
    public string Level { get; set; } = "";
    public string Script { get; set; } = "";
    /// <summary>Credits to launch to orbit (goal 0, also script data slot 0 of the local player).</summary>
    public int EvacuationTarget { get; set; }
    /// <summary>Interval of the progress reports (Timer0), ticks.</summary>
    public int ReportInterval { get; set; }
    /// <summary>
    /// Report intervals of campaign time after which a mission's result loses the campaign unless the base script has
    /// decided it or the evacuation target is reached [port, for all factions: the original's base scripts lose ED and UCS
    /// at the report timer after the 20th and LC never].
    /// </summary>
    public int ReportLimit { get; set; } = 20;
    /// <summary>Goals of the base world: the evacuation (0) and its phases (1..5).</summary>
    public List<CampaignText> Goals { get; set; } = [];
    /// <summary>Campaign start briefings of the base world, in order.</summary>
    public List<CampaignText> Briefings { get; set; } = [];

    /// <summary>Campaign deadline in ticks (report interval × report limit), 0 if unknown.</summary>
    [JsonIgnore]
    public long DeadlineTicks => (long)ReportInterval * ReportLimit;
}

/// <summary>
/// The home base world carried from mission to mission (see <see cref="CampaignWorldLink"/>): its level, the world
/// (<see cref="Simulation.WorldSnapshot"/>) and its base script (<see cref="MissionRuntimeState"/>).
/// </summary>
public sealed class CampaignBaseWorldState
{
    public string Level { get; set; } = "";
    /// <summary>The base world's number (LoadBase: 1 UCS, 2 ED, 3 LC).</summary>
    public int WorldNumber { get; set; }
    public Simulation.WorldSnapshot? World { get; set; }
    public MissionRuntimeState? Script { get; set; }
    /// <summary>Game ticks the base world has run, over all missions.</summary>
    public long Ticks { get; set; }
    /// <summary>Missions the base world ran alongside.</summary>
    public int Missions { get; set; }
    /// <summary>Credits launched to orbit from its space port so far (the campaign's GetMoneySentToOrbit).</summary>
    public long MoneySentToOrbit { get; set; }
    /// <summary>Credits waiting in its space port's store (GetMoneyFromFinishedMissions, "CR aus Mission").</summary>
    public long SpacePortStore { get; set; }
    /// <summary>Space port launches so far (an evacuation news clip every few launches).</summary>
    public int Launches { get; set; }
    /// <summary>Units that were in a transporter when the mission ended: they land at the base when it continues.</summary>
    public List<Simulation.EntitySnapshot> PendingArrivals { get; set; } = [];
    /// <summary>
    /// Credits on board the player's transporter at the base ("5000 ein/aus"), including credits that were in the air
    /// when the mission ended (they come back to the base).
    /// </summary>
    public int TransporterCredits { get; set; }
    /// <summary>
    /// The original model's transporter (<see cref="Simulation.TransportMode.Original"/>) when it was not at the base when
    /// the base was left (in the mission area or between the worlds), with what was on board: it comes back to the base
    /// (null: none, at the base, where <see cref="World"/> carries it exactly, or a game with a transporter per flight).
    /// </summary>
    public CampaignTransporterState? Transporter { get; set; }
    /// <summary>
    /// Script units of the base (the LC hero) that were on board a transporter when the base was left, as [player, slot,
    /// unit id in the slot, index among the units on board]. The units on board are <see cref="PendingArrivals"/>, the
    /// cargo of the transporter in <see cref="World"/> or of <see cref="Transporter"/>: only one of them has any. Script
    /// units that stand in the base are in <see cref="World"/>. Empty in states saved before it was added.
    /// </summary>
    public List<int[]> ScriptUnitsOnBoard { get; set; } = [];
    /// <summary>
    /// The time of day (hours, 0..24) in the base when it was left: the day goes on from there in the next game of the
    /// campaign (presentation only; null: the start hour of the options).
    /// </summary>
    public double? Hour { get; set; }
}

/// <summary>The player's one transporter carried with the home base (the original model): itself, units and credits on board.</summary>
public sealed class CampaignTransporterState
{
    /// <summary>The transporter (its type and hit points); null: a new one.</summary>
    public Simulation.EntitySnapshot? Craft { get; set; }
    public List<Simulation.EntitySnapshot> Cargo { get; set; } = [];
    public int Credits { get; set; }
    /// <summary>
    /// Ticks until it is down at the base (it was flying when the base was left: to the base it flies on, to the mission
    /// area that is over it turns back); 0: it waits over the base's landing zone at once (it was in the mission area).
    /// </summary>
    public int ArrivesIn { get; set; }
}

/// <summary>One finished mission attempt.</summary>
public sealed class CampaignMissionRecord
{
    public int Mission { get; set; }
    public string Level { get; set; } = "";
    public bool Won { get; set; }
    public int Attempt { get; set; }
    public long Ticks { get; set; }
    public long CampaignTicks { get; set; }
    public int UnitsBuilt { get; set; }
    public int UnitsLost { get; set; }
    public int BuildingsBuilt { get; set; }
    public int BuildingsLost { get; set; }
    public int EnemyUnitsDestroyed { get; set; }
    public int EnemyBuildingsDestroyed { get; set; }
    public int ResearchCompleted { get; set; }
    public long MoneySentToBase { get; set; }
    /// <summary>Missions that became available through this result.</summary>
    public List<int> Unlocked { get; set; } = [];
}
