using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Mission.Campaigns;
using Godot;

namespace Earth2150.Campaigns;

/// <summary>
/// A level of a campaign: the campaign's home base on its own (<see cref="IsBasePhase"/>: where the campaign starts and
/// goes on between missions, with its <see cref="CampaignRuntime"/> as it was when the base was entered), a campaign
/// mission (with its runtime after StartMission and the campaign state from before it, for retries and the mission's
/// saves: the committed state, or the save's for a mission loaded from one), or free play of a
/// campaign level (tutorial, home base, a locked or finished mission) that only needs the campaign's name and
/// difficulty. Matched to the running game by its <see cref="GameLaunch"/> instance, so restarts from the pause menu
/// keep it.
/// </summary>
public sealed class CampaignLaunchContext
{
    public required ParFaction Faction { get; init; }
    public required string LevelId { get; init; }
    /// <summary>Campaign script name (picks the campaign's own base-world scripts).</summary>
    public required string CampaignName { get; init; }
    public required int LocalPlayer { get; init; }
    public int Difficulty { get; init; } = 1;
    /// <summary>The campaign advanced by StartMission (null for free play).</summary>
    public CampaignRuntime? Runtime { get; init; }
    public CampaignMissionLaunch? Mission { get; init; }
    /// <summary>
    /// The campaign from before this mission (this attempt counted): a retry starts from it and the mission's saves carry
    /// it. Not the committed state: that is another one when the mission was loaded from a save. Null without a campaign
    /// mission.
    /// </summary>
    public CampaignState? BeforeMission { get; init; }
    /// <summary>
    /// The mission was loaded from a save (or is a retry of one that was): the committed campaign, which may be further
    /// on, stays as it is until the mission has a result.
    /// </summary>
    public bool FromSave { get; init; }
    /// <summary>Videos to show before the level loads (campaign intro, chapter video).</summary>
    public IReadOnlyList<string> VideosBefore { get; init; } = [];
    public GameLaunch Launch { get; internal set; } = null!;
    /// <summary>Set once the mission's result went into the campaign.</summary>
    public CampaignMissionReport? Report { get; internal set; }

    /// <summary>The campaign's home base on its own, between missions (the globe starts the next one).</summary>
    public bool IsBasePhase { get; init; }

    /// <summary>The mission that was won just before this base phase began ("Missions-Ende" save), or null.</summary>
    public CampaignMissionState? AfterMission { get; init; }

    public bool IsCampaignMission => Runtime != null && Mission != null;
    public bool IsFreePlay => !IsCampaignMission && !IsBasePhase;

    /// <summary>Campaign time before this launch, in ticks (the HUD's countdown adds the launch's own ticks).</summary>
    public long CampaignTicksBefore => Mission?.CarryOver.CampaignTicks ?? Runtime?.State.CampaignTicks ?? 0;
}

/// <summary>
/// The campaigns of this run: the committed (saved) state per faction, the level being played and the flow of the
/// campaign as in the original: the campaign page starts or continues a campaign in its home base (<see cref="EnterBase"/>),
/// the globe there starts the next mission next to the running base (<see cref="StartMissionFromBase"/>), and after the
/// debriefing the player goes back to the base. Writes go through <see cref="CampaignStore"/> (nothing into user://
/// under <c>--no-save</c>; the progress then lives in memory until the game quits).
/// <para>Save points: the state before a mission is saved when the mission starts, with the base as it was then (so
/// quitting or crashing during it keeps the mission available); a won mission is committed when its debriefing opens;
/// a lost one only when the player accepts the defeat; retrying restarts from the state before the mission (the
/// original's "Mission wiederholen?"), for a mission loaded from a save from the state in that save, without committing
/// it; leaving the base for the menu keeps the base as it is (<see cref="CommitBase"/>).</para>
/// </summary>
public static class CampaignSession
{
    private static readonly Dictionary<ParFaction, CampaignState> Committed = new();
    private static ParFaction? _returnTo;
    private static bool _toMainMenu;

    /// <summary>The level currently started from the campaign page (also kept while the menu is shown again).</summary>
    public static CampaignLaunchContext? Active { get; private set; }

    public static string CampaignName(ParFaction faction) => CampaignRuntime.CampaignOf((int)faction);

    /// <summary>Faction of a campaign script name (CampaignUCS → UCS), or null.</summary>
    public static ParFaction? FactionOf(CampaignState state) => state.Race is >= 1 and <= 3 ? (ParFaction)state.Race : null;

    /// <summary>The committed campaign of a faction (memory first, then the save), or null if none was started.</summary>
    public static CampaignState? Get(ParFaction faction)
    {
        if (Committed.TryGetValue(faction, out var state))
            return state;
        if (CampaignStore.Load(faction) is not { } loaded)
            return null;
        Committed[faction] = loaded;
        return loaded;
    }

    /// <summary>The campaign of a faction to show: the committed one, else a fresh one (not committed until played).</summary>
    public static CampaignState Preview(ParFaction faction, int difficulty = 1) =>
        Get(faction) ?? CampaignRuntime.New(GameAssets.RequireFiles(), CampaignName(faction), difficulty, Log).State;

    /// <summary>Starts over: a fresh campaign with this difficulty replaces the faction's save.</summary>
    public static CampaignState NewCampaign(ParFaction faction, int difficulty)
    {
        var state = CampaignRuntime.New(GameAssets.RequireFiles(), CampaignName(faction), difficulty, Log).State;
        Commit(faction, state);
        return state;
    }

    /// <summary>
    /// Starts an available mission of the faction's campaign (a fresh campaign with <paramref name="difficulty"/> when there
    /// is none yet). Saves the state from before the mission and returns the launch (videos to play first, then
    /// <see cref="GameLaunch.Start"/> with <see cref="CampaignLaunchContext.Launch"/>).
    /// </summary>
    public static CampaignLaunchContext StartMission(ParFaction faction, int missionNumber, int difficulty = 1)
    {
        var committed = Get(faction) ?? NewCampaign(faction, difficulty);
        return LaunchMission(faction, committed, missionNumber, fresh: !committed.HasStarted);
    }

    /// <summary>
    /// Starts an available mission from the running home base (the globe, as in the original): the base goes on from
    /// <paramref name="captured"/> (it ran <paramref name="baseTicks"/> on its own, with the local player's
    /// <paramref name="research"/>) next to the mission. Saves that as the state before the mission and returns the launch.
    /// </summary>
    public static CampaignLaunchContext StartMissionFromBase(CampaignLaunchContext basePhase, int missionNumber, CampaignBaseWorldState captured, long baseTicks,
        IEnumerable<string> research)
    {
        var state = WithBase(basePhase, captured, baseTicks, research);
        return LaunchMission(basePhase.Faction, state, missionNumber, fresh: false);
    }

    /// <summary>
    /// The campaign's home base on its own: where a campaign starts (a fresh one with <paramref name="difficulty"/> and
    /// its intro video) and goes on between missions, from the committed state. <paramref name="afterMission"/> names the
    /// mission just won (the base phase then saves "Missions-Ende" as the original did). Returns the launch (videos to play
    /// first, then <see cref="GameLaunch.Start"/>).
    /// </summary>
    public static CampaignLaunchContext EnterBase(ParFaction faction, int difficulty = 1, CampaignMissionState? afterMission = null)
    {
        var committed = Get(faction) ?? NewCampaign(faction, difficulty);
        var fresh = !committed.HasStarted;
        if (fresh && committed.Difficulty != difficulty)
        {
            committed.Difficulty = Math.Clamp(difficulty, 0, 2);
            Commit(faction, committed);
        }

        var context = BaseContext(faction, committed.Clone(), fresh ? [IntroVideo(faction)] : [], afterMission);
        Active = context;
        GD.Print($"Campaign {context.CampaignName}: home base {context.LevelId}{(fresh ? " (new campaign)" : "")}, " +
                 $"{context.Runtime!.State.AvailableMissions.Count()} mission(s) to choose on the globe");
        return context;
    }

    /// <summary>Save games: the home base phase rebuilt from a save's campaign state (nothing is committed).</summary>
    public static CampaignLaunchContext ResumeBase(ParFaction faction, CampaignState state, GameLaunch launch)
    {
        var context = BaseContext(faction, state, [], null, launch);
        Active = context;
        return context;
    }

    /// <summary>
    /// The player leaves the running home base for the menu (or quits): the campaign keeps the base as it is now, so
    /// "Fortsetzen" on the campaign page goes on from here.
    /// </summary>
    public static void CommitBase(CampaignLaunchContext basePhase, CampaignBaseWorldState captured, long baseTicks, IEnumerable<string> research) =>
        Commit(basePhase.Faction, WithBase(basePhase, captured, baseTicks, research));

    /// <summary>
    /// The player leaves the debriefing of a campaign mission whose result went into the campaign (or closes the game
    /// there): the base ran on since the end of the mission (the seconds before the debriefing, and the debriefing itself
    /// while the game runs), so the campaign takes it as it is now and is committed again. Returns whether it did.
    /// </summary>
    public static bool KeepBaseAfterMission(CampaignLaunchContext context, CampaignBaseWorldState captured)
    {
        if (context is not { IsCampaignMission: true, Report: not null, Runtime: { State.HasEnded: false } runtime })
            return false;
        runtime.RefreshBase(captured);
        Commit(context.Faction, runtime.State);
        return true;
    }

    /// <summary>
    /// The base script decided the campaign while the base ran on its own (code 4 the evacuation is paid, 5 lost, 6 the LC
    /// hero died): the campaign ends at once as in the original and is committed. Returns the report for the end screen,
    /// or null when the code ends nothing.
    /// </summary>
    public static CampaignMissionReport? EndInBase(CampaignLaunchContext basePhase, int code, CampaignBaseWorldState captured, long baseTicks,
        IEnumerable<string> research)
    {
        var runtime = basePhase.Runtime!;
        if (runtime.State.HasEnded)
            return null;
        runtime.ContinueBase(captured, baseTicks, research);
        if (runtime.EndFromBase(code) == CampaignEnding.None)
            return null;
        Commit(basePhase.Faction, runtime.State);
        var record = new CampaignMissionRecord { Mission = runtime.HomeBaseMission?.Number ?? -1, Level = basePhase.LevelId, CampaignTicks = runtime.State.CampaignTicks };
        basePhase.Report = new CampaignMissionReport(record, [], runtime.State.Ending, runtime.State.EndVideo, []);
        return basePhase.Report;
    }

    /// <summary>The base phase's campaign state (a copy) going on from the base as captured now.</summary>
    private static CampaignState WithBase(CampaignLaunchContext basePhase, CampaignBaseWorldState captured, long baseTicks, IEnumerable<string> research)
    {
        var state = basePhase.Runtime!.State.Clone();
        CampaignRuntime.Load(GameAssets.RequireFiles(), state, Log).ContinueBase(captured, baseTicks, research);
        return state;
    }

    private static CampaignLaunchContext BaseContext(ParFaction faction, CampaignState state, IReadOnlyList<string> videos, CampaignMissionState? afterMission,
        GameLaunch? launch = null)
    {
        var level = state.HomeBase?.Level is { Length: > 0 } home ? home : throw new InvalidOperationException($"campaign {state.Campaign} has no home base");
        var runtime = CampaignRuntime.Load(GameAssets.RequireFiles(), state, Log);
        var context = new CampaignLaunchContext
        {
            Faction = faction, LevelId = level, CampaignName = state.Campaign, LocalPlayer = state.LocalPlayer, Difficulty = state.Difficulty,
            Runtime = runtime, IsBasePhase = true, VideosBefore = videos, AfterMission = afterMission,
        };
        context.Launch = launch ?? new GameLaunch(level, LocalPlayer: state.LocalPlayer) { OriginalUnitLimit = GameSettings.OriginalUnitLimit };
        return context;
    }

    /// <summary>
    /// Starts an available mission of <paramref name="before"/> (kept by the context): the save point, then the campaign
    /// script's StartMission. <paramref name="fromSave"/>: a retry of a mission loaded from a save, which commits nothing.
    /// </summary>
    private static CampaignLaunchContext LaunchMission(ParFaction faction, CampaignState before, int missionNumber, bool fresh, bool fromSave = false)
    {
        var target = before.Mission(missionNumber) ?? throw new ArgumentException($"no mission {missionNumber}", nameof(missionNumber));
        if (before.StatusOf(target) != CampaignMissionStatus.Available)
            throw new InvalidOperationException($"mission {target.Level} is not available");
        target.Attempts++; // the save point counts the attempt, so retries add up
        if (!fromSave)
            Commit(faction, before); // save point: the campaign as it was before this mission

        var runtime = CampaignRuntime.Load(GameAssets.RequireFiles(), before.Clone(), Log);
        var mission = runtime.StartMission(missionNumber);
        mission.Mission.Attempts = target.Attempts;
        var videos = new List<string>();
        if (fresh)
            videos.Add(IntroVideo(faction));
        videos.AddRange(mission.Videos);
        var context = new CampaignLaunchContext
        {
            Faction = faction, LevelId = mission.Mission.Level, CampaignName = runtime.State.Campaign, LocalPlayer = runtime.State.LocalPlayer,
            Difficulty = runtime.State.Difficulty, Runtime = runtime, Mission = mission, BeforeMission = before, FromSave = fromSave, VideosBefore = videos,
        };
        context.Launch = new GameLaunch(context.LevelId, LocalPlayer: context.LocalPlayer) { OriginalUnitLimit = GameSettings.OriginalUnitLimit };
        Active = context;
        GD.Print($"Campaign {context.CampaignName}: starting mission {missionNumber} ({context.LevelId}), attempt {mission.Mission.Attempts}" +
                 (videos.Count > 0 ? $", videos {string.Join(", ", videos)}" : ""));
        return context;
    }

    /// <summary>
    /// Save games: makes a context rebuilt from a save (Persistence.GameSession) the running campaign level, without
    /// committing anything; the mission's result is committed as usual when it ends.
    /// </summary>
    public static void Resume(CampaignLaunchContext context) => Active = context;

    /// <summary>A campaign level without campaign state (tutorial, home base, locked or finished missions).</summary>
    public static CampaignLaunchContext FreePlay(ParFaction faction, string levelId, int localPlayer, int difficulty = 1)
    {
        var context = new CampaignLaunchContext
        {
            Faction = faction, LevelId = levelId, CampaignName = CampaignName(faction), LocalPlayer = localPlayer, Difficulty = difficulty,
        };
        context.Launch = new GameLaunch(levelId, LocalPlayer: localPlayer) { OriginalUnitLimit = GameSettings.OriginalUnitLimit };
        Active = context;
        return context;
    }

    /// <summary>The context of the running game, if it was started from the campaign page and plays <paramref name="levelId"/>.</summary>
    public static CampaignLaunchContext? ContextFor(GameLaunch? launch, string levelId) =>
        Active is { } active && launch != null && ReferenceEquals(active.Launch, launch) &&
        string.Equals(active.LevelId, levelId, StringComparison.OrdinalIgnoreCase)
            ? active
            : null;

    /// <summary>
    /// Takes the result of the running campaign mission into the campaign and commits it. Returns the report (also
    /// kept on the context); a second call returns the first report.
    /// </summary>
    public static CampaignMissionReport Complete(CampaignLaunchContext context, CampaignMissionOutcome outcome)
    {
        if (context.Report != null)
            return context.Report;
        var report = context.Runtime!.CompleteMission(outcome);
        context.Report = report;
        Commit(context.Faction, context.Runtime.State);
        return report;
    }

    /// <summary>Starts the same mission again from the campaign as it was before it (retry after a defeat).</summary>
    public static CampaignLaunchContext Retry(CampaignLaunchContext context) =>
        context is { Mission: { } mission, BeforeMission: { } before }
            ? LaunchMission(context.Faction, before.Clone(), mission.Mission.Number, fresh: !before.HasStarted, context.FromSave)
            : FreePlay(context.Faction, context.LevelId, context.LocalPlayer, context.Difficulty);

    /// <summary>Asks the menu to open the campaign page of <paramref name="faction"/> when it loads next.</summary>
    public static void ReturnToCampaignPage(ParFaction faction)
    {
        _returnTo = faction;
        _toMainMenu = false;
    }

    /// <summary>Asks the menu to show its main page next, even when leaving a game started from the campaign page.</summary>
    public static void ReturnToMainMenu()
    {
        _returnTo = null;
        _toMainMenu = true;
    }

    /// <summary>
    /// For the menu: the faction whose campaign page to open (after a debriefing, or when leaving a game that was
    /// started from the campaign page), else null. Clears the request.
    /// </summary>
    public static ParFaction? TakeReturnPage()
    {
        var faction = _toMainMenu ? null
            : _returnTo ?? (Active is { } active && GameLaunch.Current != null && ReferenceEquals(active.Launch, GameLaunch.Current) ? active.Faction : null);
        _returnTo = null;
        _toMainMenu = false;
        return faction;
    }

    /// <summary>Intro clip of a faction's campaign (played when its first mission starts).</summary>
    public static string IntroVideo(ParFaction faction) => $"Video{faction}";

    private static void Commit(ParFaction faction, CampaignState state)
    {
        var copy = state.Clone();
        Committed[faction] = copy;
        CampaignStore.Save(faction, copy);
    }

    private static void Log(string message) => GD.Print(message);
}
