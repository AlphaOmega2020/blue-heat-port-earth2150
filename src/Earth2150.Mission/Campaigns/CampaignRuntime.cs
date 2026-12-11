using Earth2150.Formats.Wd;
using Earth2150.Scripting;

namespace Earth2150.Mission.Campaigns;

/// <summary>What the game needs to start a campaign mission (see <see cref="CampaignRuntime.StartMission"/>).</summary>
/// <param name="Videos">Clips the campaign script showed on the way in (the chapter video), to play before loading.</param>
public sealed record CampaignMissionLaunch(CampaignMissionState Mission, string ScriptPath, IReadOnlyList<string> Videos, CampaignCarryOver CarryOver);

/// <summary>What a finished mission changed in the campaign (see <see cref="CampaignRuntime.CompleteMission"/>).</summary>
public sealed record CampaignMissionReport(
    CampaignMissionRecord Record,
    IReadOnlyList<CampaignMissionState> Unlocked,
    CampaignEnding Ending,
    string? EndVideo,
    IReadOnlyList<string> Videos);

/// <summary>
/// Runs an original campaign script (<c>Scripts\Campaigns\{Ucs,Ed,Lc}\Campaign*.eco</c>) on a persistent
/// <see cref="CampaignState"/>, the way the engine did around the worlds it hosted:
/// <list type="bullet">
/// <item>state 0 registers the missions (RegisterMission: chapter bit, globe position, transport distances, next
/// missions), creates the players, loads the three base worlds and unlocks/activates the first missions;</item>
/// <item><see cref="StartMission"/> raises the script's StartMission event (the mission is disabled, the chapter
/// video is queued on the first mission of a chapter);</item>
/// <item><see cref="CompleteMission"/> replays the mission script's EnableNextMission calls as the campaign's
/// EnableNextMission(mission, next, enable) event, raises EndMission(mission, result), which marks the mission
/// accomplished/failed and moves to the next chapter when the current one has no unlocked mission left.</item>
/// </list>
/// The home base world runs in the game (<see cref="CampaignWorldLink"/>): <see cref="ContinueBase"/> takes it along
/// between missions and <see cref="EndFromBase"/> hands its script's verdict to the campaign; <see cref="CompleteMission"/>
/// still applies its end conditions as a stand-in for campaigns without it (see docs/formats/ECO.md, "Campaign flow").
/// </summary>
public sealed class CampaignRuntime
{
    private const int EventStartMission = 0, EventEndMission = 1, EventEnableNextMission = 2;
    /// <summary>Ticks the script gets after StartMission to queue its chapter video (its polling state runs every 51 ticks).</summary>
    private const int StartMissionTicks = 120;
    private const int MaxTicksToChoose = 5000;

    private readonly ScriptInstance _script;
    private readonly List<string> _faults = [];
    private readonly Action<string>? _log;
    private bool _noMissionsLeft;

    public CampaignState State { get; }
    public EcoFile Script { get; }
    public IReadOnlyList<string> Faults => _faults;

    private CampaignRuntime(CampaignState state, EcoFile script, Action<string>? log)
    {
        State = state;
        Script = script;
        _log = log;
        _script = ScriptInstance.Create(script, new CampaignHost(this), MissionHandles.Mission,
            new ScriptOptions { DivideError = DivideErrorBehavior.ReturnZero });
    }

    /// <summary>Campaign script name of a race (1 UCS, 2 ED, 3 LC).</summary>
    public static string CampaignOf(int race) => race switch { 1 => "CampaignUCS", 2 => "CampaignED", 3 => "CampaignLC", _ => throw new ArgumentOutOfRangeException(nameof(race)) };

    /// <summary>Game path of a campaign script (e.g. <c>Scripts\campaigns\Ucs\CampaignUCS.eco</c>), or null if missing.</summary>
    public static string? ScriptPathOf(GameFileSystem fs, string campaign) =>
        fs.List("scripts\\campaigns\\", $"\\{campaign}.eco")
            .FirstOrDefault(e => !e.Name.Contains("\\missions\\", StringComparison.OrdinalIgnoreCase))?.Name;

    /// <summary>Starts a new campaign: runs the script's set-up until it lets the player choose the first mission.</summary>
    public static CampaignRuntime New(GameFileSystem fs, string campaign, int difficulty = 1, Action<string>? log = null)
    {
        var path = ScriptPathOf(fs, campaign) ?? throw new FileNotFoundException($"campaign script {campaign} not found");
        var state = new CampaignState { Campaign = campaign, ScriptPath = path, Difficulty = Math.Clamp(difficulty, 0, 2) };
        var rt = new CampaignRuntime(state, EcoLoader.FromEntry(fs.Find(path)!), log);
        rt.RunUntilChooseMission();
        var local = state.Players.FirstOrDefault(p => !p.IsAi);
        state.LocalPlayer = local?.Number ?? state.ActivePlayer;
        state.Race = local?.Race ?? 0;
        rt.RecordHomeBase(fs);
        rt.SaveScript();
        return rt;
    }

    /// <summary>Continues a saved campaign (the script resumes from its saved memory; state 0 is not run again).</summary>
    public static CampaignRuntime Load(GameFileSystem fs, CampaignState state, Action<string>? log = null)
    {
        var entry = fs.Find(state.ScriptPath) ?? (ScriptPathOf(fs, state.Campaign) is { } p ? fs.Find(p) : null)
                    ?? throw new FileNotFoundException($"campaign script {state.Campaign} not found");
        var rt = new CampaignRuntime(state, EcoLoader.FromEntry(entry), log);
        if (state.ScriptState is { Length: > 0 } saved)
        {
            var bytes = Convert.FromBase64String(saved);
            if (bytes.Length == 4 + rt.Script.DataSize)
                rt._script.LoadState(bytes);
            else
                rt.Log($"Campaign {state.Campaign}: saved script state has the wrong size ({bytes.Length}); script memory reset.");
        }

        return rt;
    }

    /// <summary>The home base world's mission (the base the local player owns), or null.</summary>
    public CampaignMissionState? HomeBaseMission =>
        State.Bases.FirstOrDefault(b => b.World == State.ActiveWorld) is { } home ? State.Mission(home.Mission) : null;

    // ------------------------------------------------------------------------------------------- flow

    /// <summary>
    /// Starts an available mission: raises StartMission, lets the script queue its chapter video, and returns what the
    /// game needs to load the mission. The state is not saved here; keep a copy from before for retries.
    /// </summary>
    public CampaignMissionLaunch StartMission(int number)
    {
        var mission = State.Mission(number) ?? throw new ArgumentException($"no campaign mission {number}", nameof(number));
        if (State.StatusOf(mission) != CampaignMissionStatus.Available)
            throw new InvalidOperationException($"mission {number} ({mission.Level}) is not available ({State.StatusOf(mission)})");

        State.CurrentMission = number;
        mission.Attempts++;
        Raise(EventStartMission, number);
        for (var t = 0; t < StartMissionTicks && _faults.Count == 0; t++)
            Tick();
        var videos = TakeVideos();
        SaveScript();
        return new CampaignMissionLaunch(mission, $"Scripts\\Campaigns\\{mission.Script}.eco", videos, CarryOver(number));
    }

    /// <summary>What a mission of this campaign inherits (also used for base worlds with <paramref name="mission"/> null).</summary>
    public CampaignCarryOver CarryOver(int? mission) => new()
    {
        Campaign = State.Campaign,
        MissionNumber = mission,
        LocalPlayer = State.LocalPlayer,
        Difficulty = State.Difficulty,
        MoneySentToOrbit = State.MoneySentToOrbit,
        // With the base world running: what waits at its space port; else what earlier missions sent to base.
        MoneyFromMissions = State.BaseWorld?.SpacePortStore ?? State.MoneyFromMissions,
        CampaignTicks = State.CampaignTicks,
        StartTime = State.StartTime,
        Players = State.Players.Select(Copy).ToList(),
    };

    /// <summary>
    /// Finishes the mission started last: replays its EnableNextMission calls, raises EndMission, takes over the
    /// players' carried state, money, time and statistics, and applies the home base's end conditions.
    /// </summary>
    public CampaignMissionReport CompleteMission(CampaignMissionOutcome outcome)
    {
        var number = State.CurrentMission ?? throw new InvalidOperationException("no mission is being played");
        var mission = State.Mission(number)!;
        var before = State.AvailableMissions.Select(m => m.Number).ToHashSet();
        _noMissionsLeft = false;

        foreach (var (next, enable) in outcome.NextMissionCalls)
            Raise(EventEnableNextMission, number, next, enable);
        // result: stateAccomplished = 1; anything else fails the mission (the script only tests == 1).
        Raise(EventEndMission, number, outcome.Won ? 1 : 2);
        State.CurrentMission = null;

        State.CampaignTicks += outcome.Ticks;
        State.MoneyFromMissions += outcome.MoneySentToBase;
        if (outcome.BaseWorld != null)
        {
            // The home base world ran alongside: it goes on from where it is at the end of this mission, and its space
            // port launched what reached it (GetMoneySentToOrbit).
            State.BaseWorld = outcome.BaseWorld;
            State.MoneySentToOrbit = outcome.BaseWorld.MoneySentToOrbit;
        }
        else
        {
            // Stand-in without a base world: the transport bases' deliveries reach the space port and are launched at once.
            State.MoneySentToOrbit += outcome.MoneySentToBase;
        }
        foreach (var carried in outcome.Players)
        {
            var player = State.Player(carried.Number);
            player.Research = carried.Research.ToList();
            player.ResearchPermissions = new SortedDictionary<string, bool>(carried.ResearchPermissions, StringComparer.OrdinalIgnoreCase);
            player.BuildingPermissions = new SortedDictionary<string, bool>(carried.BuildingPermissions, StringComparer.OrdinalIgnoreCase);
            player.ScriptData = new SortedDictionary<int, int>(carried.ScriptData);
        }

        var stats = outcome.Statistics;
        var record = new CampaignMissionRecord
        {
            Mission = number, Level = mission.Level, Won = outcome.Won, Attempt = mission.Attempts, Ticks = outcome.Ticks,
            CampaignTicks = State.CampaignTicks, MoneySentToBase = outcome.MoneySentToBase,
            UnitsBuilt = stats?.UnitsBuilt ?? 0, UnitsLost = stats?.UnitsLost ?? 0, BuildingsBuilt = stats?.BuildingsBuilt ?? 0,
            BuildingsLost = stats?.BuildingsLost ?? 0, EnemyUnitsDestroyed = stats?.EnemyUnitsDestroyed ?? 0,
            EnemyBuildingsDestroyed = stats?.EnemyBuildingsDestroyed ?? 0, ResearchCompleted = stats?.Researches ?? 0,
        };
        State.History.Add(record);

        // The base script's own verdict during the mission (evacuation done, deadline, space port or hero lost).
        if (outcome.BaseCodes.LastOrDefault() is var code and >= 2 && !State.HasEnded)
        {
            State.EndReason = code switch { 4 => "evacuation target reached", 6 => "the hero died", _ => "the home base lost the campaign" };
            Raise(EventEnableNextMission, HomeBaseMission?.Number ?? 0, 0, code);
            if (!State.HasEnded && code is 4 or 5 or 6)
                State.Ending = code == 4 ? CampaignEnding.Won : CampaignEnding.Lost;
        }

        ApplyHomeBaseConditions();
        RunUntilChooseMission();
        var unlocked = State.AvailableMissions.Where(m => !before.Contains(m.Number)).ToList();
        record.Unlocked = unlocked.Select(m => m.Number).ToList();
        var videos = TakeVideos();
        SaveScript();
        Log($"Campaign {State.Campaign}: mission {number} ({mission.Level}) {(outcome.Won ? "accomplished" : "failed")}; " +
            $"available now: {string.Join(", ", State.AvailableMissions.Select(m => m.Level))}" +
            (State.HasEnded ? $"; campaign {State.Ending} ({State.EndReason})" : ""));
        return new CampaignMissionReport(record, unlocked, State.Ending, State.EndVideo, videos);
    }

    /// <summary>
    /// The home base ran on its own between missions (the campaign's main base, where the player lives until the globe
    /// starts the next mission): the campaign goes on from <paramref name="baseWorld"/>, its time grows by the
    /// <paramref name="ticks"/> the base ran, its space port's launches count as money sent to orbit, and the local
    /// player's research there is carried (by original names).
    /// </summary>
    public void ContinueBase(CampaignBaseWorldState baseWorld, long ticks, IEnumerable<string> research)
    {
        State.BaseWorld = baseWorld;
        State.CampaignTicks += Math.Max(ticks, 0);
        State.MoneySentToOrbit = baseWorld.MoneySentToOrbit;
        var player = State.Player(State.LocalPlayer);
        player.Research = new SortedSet<string>(player.Research.Concat(research), StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The home base ran on after the end of the mission whose result is already in the campaign (the seconds before the
    /// debriefing, and the debriefing itself while the game runs): the campaign takes the base as it is now, its time
    /// grows by the ticks the base ran since <see cref="CampaignState.BaseWorld"/> was taken, and its space port's launches
    /// count as money sent to orbit.
    /// </summary>
    public void RefreshBase(CampaignBaseWorldState baseWorld)
    {
        if (State.BaseWorld is { } before && string.Equals(before.Level, baseWorld.Level, StringComparison.OrdinalIgnoreCase))
            State.CampaignTicks += Math.Max(baseWorld.Ticks - before.Ticks, 0);
        State.BaseWorld = baseWorld;
        State.MoneySentToOrbit = Math.Max(State.MoneySentToOrbit, baseWorld.MoneySentToOrbit);
    }

    /// <summary>
    /// The base script decided the campaign while the base ran on its own (<c>EnableNextMission(0, code)</c>: 4 the
    /// evacuation is paid, 5 lost, LC 6 the hero died). As in the original, the campaign script's EnableNextMission event
    /// ends the campaign at once and picks the outro (EndGame; none for code 6). Returns the ending (None for other codes).
    /// </summary>
    public CampaignEnding EndFromBase(int code)
    {
        if (State.HasEnded || code is not (4 or 5 or 6))
            return State.Ending;
        State.EndReason = code switch { 4 => "evacuation target reached", 6 => "the hero died", _ => "the home base lost the campaign" };
        Raise(EventEnableNextMission, HomeBaseMission?.Number ?? 0, 0, code);
        if (!State.HasEnded)
            State.Ending = code == 4 ? CampaignEnding.Won : CampaignEnding.Lost; // script without the code: end anyway
        SaveScript();
        Log($"Campaign {State.Campaign}: the home base ended the campaign (code {code}): {State.Ending} ({State.EndReason}).");
        return State.Ending;
    }

    /// <summary>
    /// The port's own end conditions after a mission, after the home base script's codes: all credits launched → won
    /// (code 4); more campaign time than 20 report intervals → lost (code 5) [port, for all factions: the original's base scripts
    /// lose ED and UCS at the report timer after the 20th and LC never]; no mission left (CustomEvent0 from the campaign) →
    /// remake rule: won if a mission of the final chapter was accomplished, else lost. The codes go through the campaign
    /// script's EnableNextMission event, which picks the outro (EndGame).
    /// </summary>
    private void ApplyHomeBaseConditions()
    {
        if (State.HasEnded)
            return;
        var home = State.HomeBase;
        int? code = null;
        string? reason = null;
        if (home is { EvacuationTarget: > 0 } && State.MoneySentToOrbit >= home.EvacuationTarget)
            (code, reason) = (4, "evacuation target reached");
        else if (home is { DeadlineTicks: > 0 } && State.CampaignTicks > home.DeadlineTicks)
            (code, reason) = (5, "evacuation deadline passed");
        else if (_noMissionsLeft)
        {
            var finalChapter = State.PlayableMissions.Where(m => m.Chapter > 0).Select(m => m.Flags).DefaultIfEmpty(0).Max();
            var won = State.PlayableMissions.Any(m => m.Flags == finalChapter && m.State == CampaignMissionResult.Accomplished);
            (code, reason) = won ? (4, "final chapter accomplished") : (5, "no mission left");
        }

        if (code == null)
            return;
        State.EndReason = reason;
        Raise(EventEnableNextMission, HomeBaseMission?.Number ?? 0, 0, code.Value);
        if (!State.HasEnded)
            State.Ending = code == 4 ? CampaignEnding.Won : CampaignEnding.Lost; // script without the code: end anyway
    }

    // ------------------------------------------------------------------------------------------- script plumbing

    private void RunUntilChooseMission()
    {
        for (var t = 0; t < MaxTicksToChoose && !State.ChooseMissionEnabled && !State.HasEnded && _faults.Count == 0; t++)
            Tick();
    }

    private void Tick()
    {
        try
        {
            _script.Tick();
        }
        catch (ScriptFaultException e)
        {
            _faults.Add(e.Message);
            Log($"Campaign script fault: {e.Message}");
        }
    }

    private void Raise(int slot, params int[] args)
    {
        if (!_script.HasEvent(slot))
            return;
        var expected = _script.EventArgumentCount(slot);
        if (expected != args.Length)
            Array.Resize(ref args, Math.Max(expected, 0));
        try
        {
            _script.RaiseEvent(slot, args);
        }
        catch (ScriptFaultException e)
        {
            _faults.Add(e.Message);
            Log($"Campaign script fault: {e.Message}");
        }
    }

    private void SaveScript() => State.ScriptState = Convert.ToBase64String(_script.SaveState());

    private List<string> TakeVideos()
    {
        var videos = State.PendingVideos.ToList();
        State.PendingVideos.Clear();
        return videos;
    }

    private void Log(string message) => _log?.Invoke(message);

    private void RecordHomeBase(GameFileSystem fs)
    {
        if (HomeBaseMission is not { } base_)
            return;
        var path = $"Scripts\\Campaigns\\{base_.Script}.eco";
        var recorder = HomeBaseRecorder.Run(fs, path, State.Difficulty, Log);
        if (recorder == null)
            return;
        State.HomeBase = new CampaignHomeBase
        {
            Level = base_.Level, Script = base_.Script, EvacuationTarget = recorder.EvacuationTarget(State.LocalPlayer),
            ReportInterval = recorder.ReportInterval, Goals = recorder.Goals, Briefings = recorder.Briefings,
        };
        foreach (var (number, data) in recorder.ScriptData)
        {
            foreach (var (slot, value) in data)
                State.Player(number).ScriptData[slot] = value;
        }

        foreach (var (number, map) in recorder.ResearchPermissions)
        {
            foreach (var (topic, enabled) in map)
                State.Player(number).ResearchPermissions[topic] = enabled;
        }

        foreach (var (number, map) in recorder.BuildingPermissions)
        {
            foreach (var (building, enabled) in map)
                State.Player(number).BuildingPermissions[building] = enabled;
        }
    }

    private static CampaignPlayerState Copy(CampaignPlayerState p) => new()
    {
        Number = p.Number, Race = p.Race, IsAi = p.IsAi, Research = p.Research.ToList(),
        ResearchPermissions = new SortedDictionary<string, bool>(p.ResearchPermissions, StringComparer.OrdinalIgnoreCase),
        BuildingPermissions = new SortedDictionary<string, bool>(p.BuildingPermissions, StringComparer.OrdinalIgnoreCase),
        ScriptData = new SortedDictionary<int, int>(p.ScriptData),
    };

    // ------------------------------------------------------------------------------------------- natives

    /// <summary>The engine side of a campaign script: the campaign-class natives on <see cref="CampaignState"/>.</summary>
    private sealed class CampaignHost(CampaignRuntime rt) : IScriptHost
    {
        private readonly HashSet<string> _unknown = new(StringComparer.Ordinal);

        private CampaignState S => rt.State;

        public int CallNative(in NativeCall c)
        {
            // Lambdas cannot capture an "in" parameter: copy the integer arguments first.
            int a0 = c.ArgumentCount > 0 ? c.Arg(0) : 0, a1 = c.ArgumentCount > 1 ? c.Arg(1) : 0, a2 = c.ArgumentCount > 2 ? c.Arg(2) : 0;
            var argc = c.ArgumentCount;
            switch (c.Name)
            {
                case "RegisterMission":
                {
                    var number = c.Arg(0);
                    S.Missions.RemoveAll(m => m.Number == number);
                    var mission = new CampaignMissionState
                    {
                        Number = number, Level = c.GetString(1), Script = c.GetString(2), Briefing = c.GetString(3), Flags = c.Arg(4),
                        Longitude = c.Arg(5), Latitude = c.Arg(6), Distances = [c.Arg(7), c.Arg(8), c.Arg(9)],
                    };
                    for (var i = 10; i < c.ArgumentCount; i++)
                        mission.Next.Add(c.Arg(i));
                    S.Missions.Add(mission);
                    S.Missions.Sort((a, b) => a.Number.CompareTo(b.Number));
                    return 0;
                }
                case "CreateGamePlayer": // number, race, type (0 local, 1 AI), script
                {
                    var player = S.Player(c.Arg(0));
                    player.Race = c.Arg(1);
                    player.IsAi = c.Arg(2) != 0;
                    return 0;
                }
                case "LoadBase": // world, mission, owner
                    S.Bases.RemoveAll(b => b.World == a0);
                    S.Bases.Add(new CampaignBaseWorld { World = c.Arg(0), Mission = c.Arg(1), Owner = c.Arg(2) });
                    S.Bases.Sort((a, b) => a.World.CompareTo(b.World));
                    return 0;
                case "LoadMission": // world, mission
                    S.CurrentMission = c.Arg(1);
                    return 0;
                case "SetActivePlayerAndWorld":
                    S.ActivePlayer = c.Arg(0);
                    S.ActiveWorld = c.Arg(1);
                    return 0;
                case "SetAvailableWorlds":
                    S.AvailableWorlds = c.Arg(0);
                    return 0;
                case "GetAvailableWorlds":
                    return S.AvailableWorlds;
                case "SetSeason":
                    S.Season = c.Arg(0);
                    return 0;
                case "EnableChooseMissionButton":
                    S.ChooseMissionEnabled = c.Arg(0) != 0;
                    return 0;
                case "EnableMission":
                    if (S.Mission(c.Arg(0)) is { } enabled)
                        Enable(enabled, c.Arg(1) != 0);
                    return 0;
                case "ActivateMission":
                    if (S.Mission(c.Arg(0)) is { } activated)
                        activated.Active = c.Arg(1) != 0;
                    return 0;
                case "EnableMissions": // flagsAnd, enable
                    foreach (var m in S.Missions.Where(m => (m.Flags & a0) != 0))
                        Enable(m, c.Arg(1) != 0);
                    return 0;
                case "EnableMissionsEq": // flagsAnd, flagsEq, enable
                    foreach (var m in S.Missions.Where(m => (m.Flags & a0) == a1))
                        Enable(m, c.Arg(2) != 0);
                    return 0;
                case "ActivateMissions": // flagsAnd, activate
                    foreach (var m in S.Missions.Where(m => (m.Flags & a0) != 0))
                        m.Active = c.Arg(1) != 0;
                    return 0;
                case "ActivateMissionsEq": // flagsAnd, flagsEq, activate
                    foreach (var m in S.Missions.Where(m => (m.Flags & a0) == a1))
                        m.Active = c.Arg(2) != 0;
                    return 0;
                case "IsMissionEnabled":
                    return S.Mission(c.Arg(0))?.Enabled == true ? 1 : 0;
                case "IsMissionActive":
                    return S.Mission(c.Arg(0))?.Active == true ? 1 : 0;
                case "AreMissionsEnabled": // flagsAnd [, flagsEq]
                    return S.Missions.Any(m => m.Enabled && (argc > 1 ? (m.Flags & a0) == a1 : (m.Flags & a0) != 0)) ? 1 : 0;
                case "AreMissionsEnabledEq":
                    return S.Missions.Any(m => m.Enabled && (m.Flags & a0) == a1) ? 1 : 0;
                case "AreMissionsActive":
                    return S.Missions.Any(m => m.Active && (m.Flags & a0) != 0) ? 1 : 0;
                case "AreMissionsActiveEq":
                    return S.Missions.Any(m => m.Active && (m.Flags & a0) == a1) ? 1 : 0;
                case "GetNextMission": // mission, position
                    return S.Mission(c.Arg(0)) is { } from && c.Arg(1) >= 0 && c.Arg(1) < from.Next.Count ? from.Next[c.Arg(1)] : -1;
                case "GetCurrentMission":
                    return S.CurrentMission ?? -1;
                case "SetMissionState":
                    if (S.Mission(c.Arg(0)) is { } finished)
                        finished.State = (CampaignMissionResult)Math.Clamp(c.Arg(1), 0, 2);
                    return 0;
                case "GetCampaignTime":
                    return (int)Math.Min(int.MaxValue, S.CampaignTicks);
                case "GetDifficultyLevel":
                    return S.Difficulty;
                case "ShowVideo":
                    if (c.GetStringOrNull(0) is { Length: > 0 } clip)
                        S.PendingVideos.Add(ClipName(clip));
                    return 0;
                case "EndGame":
                {
                    var outro = c.GetStringOrNull(0) is { Length: > 0 } video ? ClipName(video) : null;
                    S.EndVideo = outro;
                    S.Ending = outro != null && !outro.Equals("OutroLost", StringComparison.OrdinalIgnoreCase) ? CampaignEnding.Won : CampaignEnding.Lost;
                    S.EndReason ??= outro ?? "EndGame";
                    S.ChooseMissionEnabled = false;
                    return 0;
                }
                case "SendCustomEvent":
                    // CustomEvent0 tells the base worlds that no mission is left (their scripts then judge the evacuation).
                    if (c.Arg(0) == 0)
                        rt._noMissionsLeft = true;
                    return 0;
                case "SetTime":
                    // The campaign's start script (always SetTime(100)): the home base's clock when it starts (CampaignWorldLink).
                    S.StartTime = c.Arg(0);
                    return 0;
                case "TraceD":
                    return 0;
            }

            if (_unknown.Add(c.Name))
                rt.Log($"Campaign native not implemented: {c.Function}");
            return c.Function.ReturnsString ? c.ReturnString(string.Empty) : 0;
        }

        /// <summary>
        /// EnableMission. Unlocking an accomplished mission again is ignored (remake decision): UCS 152 and 153 both
        /// unlock 151, so finishing 151 before the second of them would otherwise re-open 151 and, because the
        /// chapter only advances once no unlocked mission is left in it, stall chapter 5.
        /// </summary>
        private static void Enable(CampaignMissionState mission, bool enable)
        {
            if (enable && mission.State == CampaignMissionResult.Accomplished)
                return;
            mission.Enabled = enable;
        }

        /// <summary>"Video\OutroUCS.wd1" → "OutroUCS".</summary>
        private static string ClipName(string path) => Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));
    }
}
