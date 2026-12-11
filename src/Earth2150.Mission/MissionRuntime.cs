using System.Text;
using Earth2150.Formats.Mis;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Earth2150.Scripting;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using EarthTool.PAR.Models;

namespace Earth2150.Mission;

/// <summary>
/// Runs the original mission script of a level against a live <see cref="SimWorld"/>. Call <see cref="Tick"/> once
/// per simulation tick, right after <c>world.Step()</c>: it forwards the step's events to the script (UnitDestroyed,
/// BuildingDestroyed, timers, artefacts, custom events) and advances the script's state machine. Presentation
/// (goals, briefings, camera, end of mission, videos, weather) is published through the events and properties below.
/// Deterministic: no wall clock, ordered iteration only.
/// </summary>
public sealed partial class MissionRuntime
{
    private const int TimerCount = 8;
    private const int MissionEventTimer0 = 0, MissionEventArtefact = 10, MissionEventUnitDestroyed = 11,
        MissionEventBuildingDestroyed = 12, MissionEventEndMission = 13, MissionEventCustom0 = 14;

    private readonly SortedDictionary<int, MissionGoal> _goals = new();
    private readonly SortedDictionary<int, (string TextId, object?[] Args)> _goalTexts = new();
    private readonly List<MissionMessage> _messages = [];
    private readonly (int Interval, int Next)[] _timers = new (int, int)[TimerCount];
    private readonly Queue<(int Event, int P1, int P2, int P3, int P4)> _customEvents = new();
    private readonly SortedDictionary<int, bool> _nextMissions = new();
    private readonly SortedDictionary<string, int> _recorded = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, int> _nativeCalls = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, int> _unimplemented = new(StringComparer.Ordinal);
    private readonly SortedDictionary<int, int> _earned = new();
    private readonly Dictionary<int, int> _redirect = new();
    private readonly Dictionary<int, (bool Structure, int Owner)> _known = new();
    private readonly Dictionary<int, int> _destroyedThisTick = new();
    private readonly Dictionary<int, int> _killers = new();
    private readonly Dictionary<int, int> _killerOwners = new();
    private readonly Dictionary<string, int> _buildingTypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _faults = [];
    private readonly LanguageFile? _language;
    private readonly GameFileSystem? _fs;
    private ParDatabase? _rules;
    private ScriptInstance? _script;
    /// <summary>Computer-player configuration scripts loaded by LoadScript, by player (see <see cref="AiPlayerScript"/>).</summary>
    private readonly SortedDictionary<int, AiPlayerScript> _aiScripts = new();
    private bool _goalsDirty;
    private bool _initialized;

    public SimWorld World { get; }
    public MisFile Mission { get; }
    public string LevelId { get; }
    public MissionContext Context { get; }
    /// <summary>Catalog entry the script came from (null for explicit scripts, game types or levels without a script).</summary>
    public MissionEntry? Entry { get; }
    public EcoFile? Script { get; }
    public ScriptInstance? Instance => _script;
    public int LocalPlayer { get; }
    /// <summary>The world this script runs in (GetWorldNum, <see cref="MissionContext.WorldNumber"/>).</summary>
    public int WorldNumber => Context.WorldNumber;
    /// <summary>
    /// The campaign's link to the other world running in lockstep (a mission and its home base), or null for a single
    /// world. Set by <see cref="Campaigns.CampaignWorldLink"/>.
    /// </summary>
    public Campaigns.CampaignWorldLink? Link { get; internal set; }
    /// <summary>Ticks since the mission started (GetMissionTime).</summary>
    public int MissionTime { get; private set; }
    public bool HasScript => _script != null;
    public bool Ended => Outcome != null;
    public MissionOutcome? Outcome { get; private set; }
    public bool EndMissionButtonEnabled { get; private set; }
    public IReadOnlyList<MissionGoal> Goals => _goals.Values.ToList();
    public IReadOnlyList<MissionMessage> Messages => _messages;

    /// <summary>The mission artefacts on the map (the script's Artefact event decides their pickup; see SimWorld.Artefacts).</summary>
    public IReadOnlyList<Artefact> Artefacts => World.Artefacts.Where(a => (a.Stats.Effects & ArtefactEffects.Special) != 0).ToList();

    /// <summary>The game type this script is (skirmish and multiplayer), or null for campaign missions and explicit scripts.</summary>
    public GameType? GameType { get; private init; }

    /// <summary>A game-type script: it decides the game per player and keeps running for everyone (see <see cref="Start"/>).</summary>
    public bool IsGameType => GameType != null;

    /// <summary>The game type's RemoveUnits and RemoveResources answers at the start (both false for missions).</summary>
    public (bool RemoveUnits, bool RemoveResources) Removals { get; private set; }
    /// <summary>Campaign missions unlocked by EnableNextMission (mission number → enabled).</summary>
    public IReadOnlyDictionary<int, bool> NextMissions => _nextMissions;
    /// <summary>Calls per native name (for reports).</summary>
    public IReadOnlyDictionary<string, int> NativeCalls => _nativeCalls;
    /// <summary>Natives the host does not implement, with call counts (each logged once).</summary>
    public IReadOnlyDictionary<string, int> UnimplementedNatives => _unimplemented;
    /// <summary>Script faults (the script stops after the first one; the game keeps running).</summary>
    public IReadOnlyList<string> Faults => _faults;

    /// <summary>Goals changed (registered, enabled, re-texted or state changed); raised at most once per tick.</summary>
    public event Action<IReadOnlyList<MissionGoal>>? GoalsChanged;
    /// <summary>A briefing, console line or message box was added.</summary>
    public event Action<MissionMessage>? MessageAdded;
    public event Action<CameraRequest>? CameraRequested;
    public event Action<MissionOutcome>? MissionEnded;
    public event Action<bool>? EndMissionButtonChanged;
    /// <summary>Videos, weather, revealed/hidden areas, artefacts, selection, time of day, ...</summary>
    public event Action<PresentationRequest>? PresentationRequested;

    private MissionRuntime(SimWorld world, GameFileSystem? fs, MisFile mission, string levelId, MissionContext context,
        MissionEntry? entry, EcoFile? script, LanguageFile? language, int localPlayer)
    {
        World = world;
        _fs = fs;
        Mission = mission;
        LevelId = levelId;
        Context = context;
        Entry = entry;
        Script = script;
        _language = language;
        _rules = context.Rules;
        LocalPlayer = localPlayer;
    }

    /// <summary>
    /// Prepares the mission script of <paramref name="levelId"/> (e.g. <c>!111</c>). Resolution order: explicit
    /// <see cref="MissionContext.ScriptPath"/>, the campaign catalog, then <see cref="MissionContext.GameType"/>.
    /// Levels without a script get an inert runtime (<see cref="HasScript"/> false).
    /// </summary>
    public static MissionRuntime Create(SimWorld world, GameFileSystem fs, MisFile mission, string levelId, MissionContext ctx)
    {
        MissionEntry? entry = null;
        string? path = ctx.ScriptPath;
        if (path == null)
        {
            entry = (ctx.Catalog ?? MissionCatalog.Build(fs)).Find(levelId, ctx.Campaign);
            path = entry?.ScriptPath;
        }

        // Skirmish and multiplayer: the game type's script (Scripts\Gametypes\[Single\]NAME.eco).
        var gameType = path == null ? GameTypeCatalog.Find(fs, ctx.GameType) : null;
        if (gameType != null)
            path = gameType.ScriptPath;

        var script = gameType?.Script ?? (path != null && fs.Find(path) is { } scriptEntry ? EcoLoader.FromEntry(scriptEntry) : null);
        LanguageFile? language = ctx.Language;
        if (language == null && fs.Exists(LanguageFile.DefaultPath))
            language = LanguageFile.Load(fs);

        var local = ctx.LocalPlayer ?? entry?.LocalPlayer ?? mission.Players.FirstOrDefault(p => p.Active)?.Index ?? 1;
        var rt = new MissionRuntime(world, fs, mission, levelId, ctx, entry, script, language, local) { GameType = gameType };
        if (script != null)
            rt.Start(script);
        return rt;
    }

    /// <summary>Runs a game type's script (tests and tools without an installation's catalog; see <see cref="GameType"/>).</summary>
    public static MissionRuntime Create(SimWorld world, MisFile mission, string levelId, GameType gameType, MissionContext ctx,
        GameFileSystem? fs = null)
    {
        var language = ctx.Language ?? (fs != null && fs.Exists(LanguageFile.DefaultPath) ? LanguageFile.Load(fs) : null);
        var local = ctx.LocalPlayer ?? mission.Players.FirstOrDefault(p => p.Active)?.Index ?? 1;
        var rt = new MissionRuntime(world, fs, mission, levelId, ctx, null, gameType.Script, language, local) { GameType = gameType };
        rt.Start(gameType.Script);
        return rt;
    }

    /// <summary>
    /// Runs a given script (tools, mods, tests). <paramref name="fs"/> is only needed for the language table and rules
    /// when the context does not provide them.
    /// </summary>
    public static MissionRuntime Create(SimWorld world, MisFile mission, string levelId, EcoFile script, MissionContext ctx,
        GameFileSystem? fs = null)
    {
        var language = ctx.Language ?? (fs != null && fs.Exists(LanguageFile.DefaultPath) ? LanguageFile.Load(fs) : null);
        var local = ctx.LocalPlayer ?? mission.Players.FirstOrDefault(p => p.Active)?.Index ?? 1;
        var rt = new MissionRuntime(world, fs, mission, levelId, ctx, null, script, language, local);
        rt.Start(script);
        return rt;
    }

    private void Start(EcoFile script)
    {
        _script = ScriptInstance.Create(script, new MissionScriptHost(this), MissionHandles.Mission,
            new ScriptOptions { DivideError = DivideErrorBehavior.ReturnZero });
        World.AutoVictory = false; // the script decides
        if (GameType != null)
        {
            StartGameType(GameType);
            return;
        }

        if (Entry != null && Context.BootstrapCampaign)
            BootstrapCampaign(Entry);
        // Campaign play: research, its permissions and script data carried over from the previous missions.
        Context.CarryOver?.ApplyTo(World);
        // Per-level set-up fixes and the units the player would have flown in from the home base (stand-ins, see
        // MissionRuntime.Fixups.cs and MissionRuntime.HomeBase.cs).
        ApplyFixups();
        DeliverFromHomeBase();
        RefreshKnownUnits();
    }

    /// <summary>
    /// A game type starts as in the original (setup dialog 0x63D000, game start 0x640706): its Initialize command sets
    /// the defaults, Combo1..6 the chosen values, then RemoveUnits and RemoveResources decide whether the level's player
    /// units and buildings and its ore go (the game removes them while loading the level; here before the first tick,
    /// which the game layer's loader already did). The script's first state runs on the first tick. The script then
    /// decides the game per player (Victory/Defeat, <see cref="SimWorld.DeclareOutcome"/>) and keeps running until the
    /// game is left, whatever happens to the local player, so every machine of a network game runs the same script.
    /// </summary>
    private void StartGameType(GameType gameType)
    {
        World.ScriptedOutcome = true;
        Removals = gameType.Prepare(_script!, Context.GameTypeOptions);
        _initialized = true;
        if (Removals.RemoveUnits)
        {
            foreach (var unit in World.Units.Where(u => Simulation.Vision.VisionGrid.IsPlayer(u.Owner)).Select(u => u.Id).ToList())
                World.ScriptRemoveUnit(unit);
        }

        if (Removals.RemoveResources)
            World.ScriptRemoveResources();
        Log($"Game type {gameType.Name}: options [{string.Join(", ", gameType.Normalize(Context.GameTypeOptions))}], " +
            $"remove units {Removals.RemoveUnits}, remove resources {Removals.RemoveResources}.");
        RefreshKnownUnits();
    }

    /// <summary>What the campaign script would have set up before loading this mission.</summary>
    private void BootstrapCampaign(MissionEntry entry)
    {
        foreach (var player in entry.Players.OrderBy(p => p.Number))
        {
            if (player.IsAi && player.Number != LocalPlayer)
                World.Scripting.Player(player.Number).Ai.SetEnabled(true);
        }

        // Game-mode gates the engine grants in single-player campaigns (assumed: campaign + single).
        if (Context.Research == ResearchBootstrap.PrerequisitesOfEnabled)
        {
            var players = entry.Players.Select(p => p.Number).Concat(Mission.Players.Where(p => p.Active).Select(p => p.Index)).Distinct().Order();
            foreach (var p in players)
            {
                World.ScriptGrantResearch(p, "RES_CAMPAIGN_ONLY");
                World.ScriptGrantResearch(p, "RES_SINGLE_ONLY");
            }
        }
    }

    // ------------------------------------------------------------------------------------------- per tick

    /// <summary>Advances the mission by one simulation tick. Call after <c>world.Step()</c>.</summary>
    public void Tick()
    {
        if (_script == null || Ended || _faults.Count > 0)
        {
            MissionTime++;
            return;
        }

        _destroyedThisTick.Clear();
        _killers.Clear();
        _killerOwners.Clear();
        try
        {
            if (!_initialized)
            {
                _initialized = true;
                _script.Initialize();
            }

            ForwardWorldEvents();
            CheckHeroReturn();
            RunTimers();
            while (_customEvents.Count > 0 && !Ended)
            {
                var (n, p1, p2, p3, p4) = _customEvents.Dequeue();
                if (n is >= 0 and < 8)
                    Raise(MissionEventCustom0 + n, p1, p2, p3, p4);
            }

            if (!Ended)
                _script.Tick();
        }
        catch (ScriptFaultException e)
        {
            _faults.Add($"tick {MissionTime}: {e.Message}");
            Log($"Mission script fault: {e.Message}");
        }

        TickAiScripts();

        RefreshKnownUnits();
        if (_goalsDirty)
        {
            _goalsDirty = false;
            GoalsChanged?.Invoke(Goals);
        }

        MissionTime++;
    }

    /// <summary>The player pressed "end mission" (shown after <see cref="EndMissionButtonChanged"/>).</summary>
    public void PressEndMission()
    {
        if (Ended || !EndMissionButtonEnabled)
            return;
        try
        {
            Raise(MissionEventEndMission);
        }
        catch (ScriptFaultException e)
        {
            _faults.Add(e.Message);
        }

        if (!Ended)
            End(_endButtonResult ?? !_goals.Values.Any(g => g.Enabled && g.State == GoalState.Failed), "EndMissionButton");
    }

    private bool? _endButtonResult;

    private void ForwardWorldEvents()
    {
        foreach (var e in World.Events)
        {
            switch (e)
            {
                case UnitDestroyed d:
                {
                    var structure = _known.TryGetValue(d.UnitId, out var k) && k.Structure;
                    _destroyedThisTick[d.UnitId] = d.Owner;
                    if (d.KillerId != 0)
                    {
                        _killers[d.UnitId] = d.KillerId;
                        if (World.Find(d.KillerId) is { } killer)
                            _killerOwners[d.KillerId] = killer.Owner;
                    }

                    Raise(structure ? MissionEventBuildingDestroyed : MissionEventUnitDestroyed, d.UnitId);
                    break;
                }
                case CreditsEarned c:
                    _earned[c.Owner] = _earned.GetValueOrDefault(c.Owner) + c.Amount;
                    break;
                case CreditsCollectedForShipment collected:
                    _earned[collected.Owner] = _earned.GetValueOrDefault(collected.Owner) + collected.Amount;
                    break;
                case ResourcesShipped shipped:
                    _shipped[shipped.Owner] = _shipped.GetValueOrDefault(shipped.Owner) + shipped.Amount;
                    break;
                case ArtefactVisited visited:
                    OnArtefactVisited(visited);
                    break;
            }

            if (Ended)
                return;
        }
    }

    /// <summary>
    /// A vehicle stands on a mission artefact (SimWorld.Artefacts checks every 11 ticks, any player's vehicle): the
    /// script's Artefact(number, player) event decides, and a true result takes the artefact (Earth2150.exe 0x416746;
    /// the SDK documents it the same way). The scripts check the player themselves and return false for anyone else, so
    /// the artefact stays for the right one. Special types 1 and 2 give the taker's owner the advisor messages about a
    /// new area or the enemy's main base (see the ArtefactTaken event).
    /// </summary>
    private void OnArtefactVisited(ArtefactVisited visited)
    {
        if (World.FindArtefact(visited.ArtefactId) is not { } artefact)
            return;
        var result = Raise(MissionEventArtefact, visited.Number, MissionHandles.Player(visited.Player));
        if (result is not (null or 0) && World.TakeArtefact(visited.ArtefactId, visited.UnitId))
            Present("ArtefactTaken", [artefact.X, artefact.Y, artefact.Number, visited.Player, artefact.Layer], artefact.Type);
    }

    private void RunTimers()
    {
        for (var n = 0; n < TimerCount && !Ended; n++)
        {
            var (interval, next) = _timers[n];
            if (interval <= 0 || MissionTime < next)
                continue;
            _timers[n] = (interval, next + interval);
            Raise(MissionEventTimer0 + n);
        }
    }

    /// <summary>Raises an event of the script; its result (null when the script does not handle it).</summary>
    private int? Raise(int slot, params int[] args)
    {
        if (_script == null || !_script.HasEvent(slot))
            return null;
        var expected = _script.EventArgumentCount(slot);
        if (expected != args.Length)
            Array.Resize(ref args, Math.Max(expected, 0));
        return _script.RaiseEvent(slot, args);
    }

    private void RefreshKnownUnits()
    {
        _known.Clear();
        foreach (var u in World.Units)
            _known[u.Id] = (u.IsStructure, u.Owner);
    }

    // ------------------------------------------------------------------------------------------- used by the host

    internal void CountNative(string name) => _nativeCalls[name] = _nativeCalls.GetValueOrDefault(name) + 1;

    internal void Unimplemented(in NativeCall call)
    {
        var count = _unimplemented.GetValueOrDefault(call.Name);
        _unimplemented[call.Name] = count + 1;
        if (count == 0)
            Log($"Mission native not implemented: {call.Function} (first call: {call})");
    }

    internal void Log(string message) => Context.Log?.Invoke(message);

    internal string Translate(string id) => _language?.GetOrNull(id) ?? id;

    internal void RegisterGoal(int id, string textId, object?[] args)
    {
        _goalTexts[id] = (textId, args);
        var text = Format(textId, args);
        _goals[id] = _goals.TryGetValue(id, out var g) ? g with { TextId = textId, Text = text } : new MissionGoal(id, textId, text, false, GoalState.NotAchieved);
        _goalsDirty = true;
    }

    internal void EnableGoal(int id, bool enabled)
    {
        if (_goals.TryGetValue(id, out var g) && g.Enabled != enabled)
        {
            _goals[id] = g with { Enabled = enabled };
            _goalsDirty = true;
        }
    }

    internal void SetGoalState(int id, GoalState state)
    {
        if (_goals.TryGetValue(id, out var g) && g.State != state)
        {
            _goals[id] = g with { State = state };
            _goalsDirty = true;
        }
    }

    internal GoalState GoalStateOf(int id) => _goals.TryGetValue(id, out var g) ? g.State : GoalState.NotAchieved;

    internal bool IsGoalEnabled(int id) => _goals.TryGetValue(id, out var g) && g.Enabled;

    internal void AddMessage(MessageKind kind, string textId, object?[] args, int color = -1)
    {
        var text = Format(textId, args);
        var message = new MissionMessage(MissionTime, kind, textId, text, SpeakerOf(text), null, color);
        _messages.Add(message);
        MessageAdded?.Invoke(message);
    }

    internal void End(bool won, string reason)
    {
        if (Ended)
            return;
        Outcome = new MissionOutcome(MissionTime, won, reason);
        World.Scripting.MissionWon = won;
        MissionEnded?.Invoke(Outcome);
    }

    internal void SetEndMissionButton(bool enabled, bool? result)
    {
        _endButtonResult = result;
        if (EndMissionButtonEnabled == enabled)
            return;
        EndMissionButtonEnabled = enabled;
        EndMissionButtonChanged?.Invoke(enabled);
    }

    internal void EnableNextMission(int mission, bool enabled) => EnableNextMission(mission, enabled ? 1 : 0);

    /// <summary>EnableNextMission(next, enable): enable 0/1 locks/unlocks the next mission, 2..6 are campaign codes.</summary>
    internal void EnableNextMission(int mission, int enable)
    {
        _nextMissions[mission] = enable != 0;
        _nextMissionCalls.Add((mission, enable));
    }

    private readonly List<(int Next, int Enable)> _nextMissionCalls = [];
    private readonly SortedDictionary<int, SortedDictionary<string, bool>> _researchPermissions = new();

    /// <summary>Every EnableNextMission(next, enable) call in order, with raw enable values (the campaign replays them).</summary>
    public IReadOnlyList<(int Next, int Enable)> NextMissionCalls => _nextMissionCalls;

    /// <summary>The last EnableResearch decision per topic a script made for a player during this mission.</summary>
    public IReadOnlyDictionary<string, bool> ResearchPermissionsOf(int player) =>
        _researchPermissions.TryGetValue(player, out var map) ? map : new SortedDictionary<string, bool>();

    /// <summary>
    /// Credits a player sent to base during this mission (GetMoneySentToBase): with the home base running alongside (the world
    /// ships its resources, <see cref="SimWorld.ShipsResources"/>), what its transport bases shipped; otherwise (direct starts,
    /// the home base's own world) every refined credit counts, as a stand-in. The original counts what its resource transporters
    /// loaded (player +364, read by native 441 0x5869A0): in a mission area only 0x423BC0 raises it, which the transporter's
    /// state machine 0x556690 calls when it takes a load. The home base's space port books its "5000 ein/aus" there too
    /// (category 14, 0x424603, refunded at 0x424661). No base script calls native 441, so the stand-in is never read there.
    /// </summary>
    public int MoneySentToBase(int player) => World.ShipsResources ? _shipped.GetValueOrDefault(player) : EarnedBy(player);

    /// <summary>GetMoneySentToOrbit: the campaign's evacuation money, launches from the running base included (0 outside a campaign).</summary>
    internal int MoneySentToOrbit => (int)Math.Min(int.MaxValue, Link?.MoneySentToOrbit ?? Context.CarryOver?.MoneySentToOrbit ?? 0);

    /// <summary>
    /// GetMoneyFromFinishedMissions: credits from missions waiting at the base's space port (with the base running: its
    /// store), else what earlier missions sent to base (0 outside a campaign).
    /// </summary>
    internal int MoneyFromFinishedMissions => (int)Math.Min(int.MaxValue, Link?.SpacePortStore ?? Context.CarryOver?.MoneyFromMissions ?? 0);

    private readonly SortedDictionary<int, int> _shipped = new();

    /// <summary>
    /// Offers the "end mission" button although the script never does (campaign base worlds have no goals; the
    /// original let the player leave any world). Ending then counts as accomplished unless a goal failed.
    /// </summary>
    public void AllowEndMission()
    {
        if (!Ended)
            SetEndMissionButton(true, _endButtonResult);
    }

    /// <summary>
    /// Debug/test: ends the mission now. A forced win also unlocks the mission's registered next missions the script has
    /// not decided on yet (as a regular win would) and marks the enabled open goals achieved.
    /// </summary>
    public void ForceEnd(bool won, string reason = "Debug")
    {
        if (Ended)
            return;
        if (won)
        {
            var decided = _nextMissionCalls.Select(c => c.Next).ToHashSet();
            for (var next = 0; next < (Entry?.NextMissions.Count ?? 0); next++)
            {
                if (!decided.Contains(next))
                    EnableNextMission(next, 1);
            }

            foreach (var goal in _goals.Values.Where(g => g.Enabled && g.State == GoalState.NotAchieved).ToList())
                SetGoalState(goal.Id, GoalState.Achieved);
            if (_goalsDirty)
            {
                _goalsDirty = false;
                GoalsChanged?.Invoke(Goals);
            }
        }

        End(won, reason);
    }

    internal void SetTimer(int n, int interval)
    {
        if (n is >= 0 and < TimerCount)
            _timers[n] = (interval, MissionTime + Math.Max(interval, 1));
    }

    internal void Camera(CameraRequest request)
    {
        if (request.Player < 0 || request.Player == LocalPlayer)
            CameraRequested?.Invoke(request);
    }

    internal void Present(string kind, IReadOnlyList<int> args, string? text = null) =>
        PresentationRequested?.Invoke(new PresentationRequest(MissionTime, kind, args, text));

    /// <summary>
    /// CreateArtefact: places the rules' artefact type on the map (SimWorld.Artefacts; the 7-argument form names the
    /// player that sees it like its own building). Mission artefacts (NEASPECIAL*, the flags) go to the script's
    /// Artefact event when a vehicle stands on them; the others (Arena's ammunition, energy, repair and map artefacts)
    /// work like those placed by the level.
    /// </summary>
    internal void CreateArtefact(string type, int x, int y, int layer, int number, int specialType, int player)
    {
        if (!World.Nav.InBounds(x, y))
            return;
        var artefact = World.PlaceArtefact(type, x, y, layer, number, specialType, player, ArtefactStatsOf(type));
        Present("CreateArtefact", [artefact.X, artefact.Y, artefact.Number, artefact.SpecialType, artefact.Player, artefact.Layer], artefact.Type);
    }

    /// <summary>The rules of an artefact type (world's resolver first, else the original parameters), or null if unknown.</summary>
    internal ArtefactStats? ArtefactStatsOf(string type)
    {
        if (World.ArtefactResolver?.Invoke(type) is { } resolved)
            return resolved;
        if (_rules == null && _fs != null)
            _rules = ParDatabase.Load(_fs);
        return ArtefactRules.Of(_rules, type);
    }

    internal void Record(string name, int value) => _recorded[name] = value;

    internal int Recorded(string name, int fallback) => _recorded.GetValueOrDefault(name, fallback);

    /// <summary>Values stored by recorded natives (SetTimeDivider, ResourcesPerContainer, ...).</summary>
    public IReadOnlyDictionary<string, int> RecordedValues => _recorded;

    internal void QueueCustomEvent(int n, int p1, int p2, int p3, int p4) => _customEvents.Enqueue((n, p1, p2, p3, p4));

    /// <summary>Gives a unit to another player (re-created with a new id; script handles follow it).</summary>
    internal void Transfer(int unitId, int newOwner)
    {
        if (World.ScriptTransferUnit(unitId, newOwner) is { } moved && moved.Id != unitId)
        {
            _redirect[unitId] = moved.Id;
            Link?.Recreated(WorldNumber, unitId, moved.Id); // a unit that travelled stays one traveller under its new id
        }
    }

    /// <summary>A unit handle of a script resolved to a living unit in this world (transfers and the other world followed), or null.</summary>
    public Unit? ResolveUnit(int handle)
    {
        if (ResolveLocal(handle) is { } local)
            return local;
        // A unit that came here from another world (the link knows its id in this world).
        return Link?.Locate(WorldNumber, handle) is { InFlight: false, Unit: { } there } found && found.World == WorldNumber ? there : null;
    }

    /// <summary>A unit handle in this world only (ownership transfers followed), without the other world.</summary>
    public Unit? ResolveLocal(int handle)
    {
        if (!MissionHandles.IsUnit(handle) || MissionHandles.IsForeign(handle))
            return null;
        for (var hops = 0; hops < 16 && _redirect.TryGetValue(handle, out var next); hops++)
            handle = next;
        return World.Find(handle) is { IsAlive: true } u ? u : null;
    }

    /// <summary>
    /// A unit that is not in this world but alive in the campaign's other world or in a transporter between them (null:
    /// here, dead or unknown). Scripts may ask it IsLive, IsInWorld and its owner.
    /// </summary>
    internal Campaigns.CrossWorldUnit? Elsewhere(int handle) =>
        Link?.Locate(WorldNumber, handle) is { } found && found.World != WorldNumber ? found : null;

    internal int? DestroyedOwner(int handle) =>
        _destroyedThisTick.TryGetValue(handle, out var owner) ? owner : _killerOwners.TryGetValue(handle, out var killerOwner) ? killerOwner :
        _known.TryGetValue(handle, out var k) ? k.Owner : null;

    /// <summary>GetAttacker of a unit destroyed this tick: its killer (from <see cref="UnitDestroyed.KillerId"/>), or 0.</summary>
    internal int DestroyedKiller(int handle) => _killers.GetValueOrDefault(handle);

    /// <summary>
    /// Credits a player's refineries made during this mission (GetMoneyCollectedByNow): those for the player's money and
    /// those kept for a resource transporter to the home base alike. The original's player +308 (native 442, Earth2150.exe
    /// 0x586970) is the player's whole income: also the scripts' SetMoney and AddMoney, gifts from allies, credit artefacts and
    /// deliveries into a receiving building, which this does not count. A known deviation, without effect: no shipped script calls 442.
    /// </summary>
    internal int EarnedBy(int player) => _earned.GetValueOrDefault(player);

    internal string PlayerName(int player)
    {
        if (World.Scripting.Player(player).Name is { } name)
            return Translate(name);
        if (Context.PlayerNames?.TryGetValue(player, out var configured) == true)
            return configured;
        return $"Spieler {player}"; // shown in briefings (<%0>) when neither the script nor the setup names the player
    }

    internal int RaceOf(int player)
    {
        // A game type's setup chose each player's race (the map's race only suggests one).
        if (Context.PlayerRaces?.TryGetValue(player, out var chosen) == true && chosen is >= 1 and <= 3)
            return chosen;
        var slot = Mission.Players.FirstOrDefault(p => p.Index == player);
        if (slot is { Active: true } && slot.Race is >= 1 and <= 3)
            return slot.Race;
        return Entry?.Players.FirstOrDefault(p => p.Number == player)?.Race ?? 0;
    }

    // CreateDefaultUnit as Earth2150.exe 0x5895B0 decides by race: the UCS and ED builders, and for LC (which has no
    // builder; it orders buildings from the side's panel) the probe with a detector. Another race spawns nothing there.
    internal string DefaultUnitOf(int player) => RaceOf(player) switch
    {
        2 => "EDUBU1",
        3 => "LCUOB1 # LCSOB1",
        1 => "UCSUBU1",
        _ => "UCSUBU1", // [port: the original spawns nothing for another race; the port gives the UCS builder]
    };

    internal int Spawn(string blueprint, int owner, int x, int y, int layer = 0)
    {
        if (!World.Nav.InBounds(x, y))
            return 0;
        return World.ScriptSpawnUnit(blueprint, owner, x, y, layer: layer).Id;
    }

    internal void EnableResearch(int player, string name, bool enabled)
    {
        if (!World.ScriptSetResearchEnabled(player, name, enabled))
        {
            CountMissing($"research '{name}'");
            return;
        }

        if (!_researchPermissions.TryGetValue(player, out var permissions))
            _researchPermissions[player] = permissions = new SortedDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        permissions[name] = enabled;

        // Directly started mission: what the campaign would have researched to offer this topic.
        if (enabled && MissionTime == 0 && Entry != null && Context.Research == ResearchBootstrap.PrerequisitesOfEnabled)
            World.ScriptGrantPrerequisites(player, name);
    }

    internal void GrantResearch(int player, string name)
    {
        if (!World.ScriptGrantResearch(player, name))
            CountMissing($"research '{name}'");
    }

    private void CountMissing(string what)
    {
        var count = _unimplemented.GetValueOrDefault(what);
        _unimplemented[what] = count + 1;
        if (count == 0)
            Log($"Mission: unknown {what}");
    }

    /// <summary>Original building type (buildingNormal = 0 ... buildingBaseFactory = 32) of a structure, or -1.</summary>
    internal int BuildingTypeOf(Unit unit)
    {
        var type = unit.TypeId.Split('#')[0].Trim();
        if (_buildingTypes.TryGetValue(type, out var cached))
            return cached;
        if (_rules == null && _fs != null)
            _rules = ParDatabase.Load(_fs);
        var value = _rules?.Find(type)?.Model is Building b ? (int)b.BuildingType : -1;
        _buildingTypes[type] = value;
        return value;
    }

    private string Format(string textId, object?[] args)
    {
        var template = Translate(textId);
        return args.Length == 0 ? template : LanguageFile.FormatPlaceholders(template, args);
    }

    /// <summary>The sender of a briefing's header block, found by layout so every release's labels work (<see cref="BriefingHeader"/>).</summary>
    private static string? SpeakerOf(string text) => BriefingHeader.Sender(text);

    /// <summary>The computer-player scripts loaded by the mission (LoadScript), by player.</summary>
    public IReadOnlyDictionary<int, AiPlayerScript> AiScripts => _aiScripts;

    /// <summary>
    /// LoadScript: starts the computer-player script <paramref name="name"/> (<c>Scripts\AIPlayers\{name}.eco</c>) for
    /// <paramref name="player"/>, replacing an earlier one, and runs its first state now, as the original's native does
    /// (the mission's AI calls right after LoadScript then override the script's settings). Without the archives (tests
    /// with synthetic scripts) or the file, only the name is recorded (<see cref="Simulation.Scripting.AiDirectives.Script"/>).
    /// </summary>
    internal void LoadAiScript(int player, string? name)
    {
        _aiScripts.Remove(player);
        if (string.IsNullOrWhiteSpace(name) || _fs == null || _script == null)
            return;
        if (AiPlayerScript.TryLoad(_fs, name, player, _script.Host) is not { } ai)
        {
            CountMissing($"AI script '{name}'");
            return;
        }

        _aiScripts[player] = ai;
        ai.Start();
        if (ai.Fault != null)
            Log($"AI script {name} (P{player}) fault: {ai.Fault}");
    }

    /// <summary>One scheduler tick for every loaded computer-player script (after the mission script, by player).</summary>
    private void TickAiScripts()
    {
        if (_aiScripts.Count == 0)
            return;
        foreach (var ai in _aiScripts.Values.ToList())
        {
            if (ai.Fault != null)
                continue;
            ai.Tick();
            if (ai.Fault != null)
                Log($"AI script {ai.Name} (P{ai.Player}) fault: {ai.Fault}");
        }
    }

    /// <summary>Human-readable summary: natives used (by support level), unimplemented natives, goals and messages.</summary>
    public string Report()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Mission {LevelId}: script {Script?.Name ?? "(none)"}, local player {LocalPlayer}, time {MissionTime} ticks, outcome {Outcome?.ToString() ?? "running"}");
        foreach (var group in _nativeCalls.GroupBy(kv => MissionScriptHost.SupportOf(kv.Key)).OrderBy(g => g.Key))
            sb.AppendLine($"  {group.Key} ({group.Count()}): {string.Join(", ", group.Select(kv => $"{kv.Key}×{kv.Value}"))}");
        if (_unimplemented.Count > 0)
            sb.AppendLine($"  Unimplemented hits: {string.Join(", ", _unimplemented.Select(kv => $"{kv.Key}×{kv.Value}"))}");
        foreach (var g in _goals.Values)
            sb.AppendLine($"  Goal {g.Id} [{(g.Enabled ? "on" : "off")}, {g.State}]: {g.Text.Replace('\n', ' ')}");
        sb.AppendLine($"  Messages: {_messages.Count} ({string.Join(", ", _messages.Select(m => m.TextId).Take(12))}{(_messages.Count > 12 ? ", …" : "")})");
        foreach (var ai in _aiScripts.Values)
            sb.AppendLine($"  AI script P{ai.Player}: {ai.Name}{(ai.Fault != null ? $" FAULT {ai.Fault}" : "")}");
        foreach (var f in _faults)
            sb.AppendLine($"  FAULT {f}");
        return sb.ToString();
    }
}
