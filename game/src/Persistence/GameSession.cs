using System.Diagnostics;
using Earth2150.Audio;
using Earth2150.Campaigns;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Mission.Campaigns;
using Earth2150.Simulation;
using Earth2150.Simulation.Replay;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Persistence;

/// <summary>
/// Save games and replays for the running level, built on the deterministic simulation (see
/// <see cref="CommandLog"/>): the session records the live inputs (commands issued between ticks, i.e. by the
/// player's HUD and selection; mission scripts and computer players issue theirs during the tick hooks and are not
/// recorded) and a state-hash checkpoint every 10 s.
/// <list type="bullet">
/// <item>Saving writes the launch and the log (<see cref="SaveGame"/>); F5 quick-saves, F9 quick-loads.</item>
/// <item>Loading (<see cref="Load"/>) starts the level again and fast-forwards it to the saved tick behind a loading
/// screen: per tick the recorded inputs are fed, the checkpoint is verified, the world steps and only the simulation
/// side of the tick hooks runs (scripts, computer players; no effects, sounds or HUD feedback). A mismatch is reported
/// with its tick. Then play continues and recording goes on from the loaded log.</item>
/// <item>Watching a replay plays the log from the start at 1×-8× with live input blocked (camera free) and a
/// switchable player view (fog of war).</item>
/// <item>The replay of every game is written to <c>replays/</c> when the game ends (victory, defeat, mission end) or
/// is left after at least a minute.</item>
/// </list>
/// Created by <see cref="Attach"/> from Main.StartLevel after the level, the mission bridge and the computer players.
/// Debug: <c>--load=FILE</c>, <c>--replay=FILE</c>, <c>--replay-selftest[=SECONDS]</c> (see GameSession.SelfTest.cs).
/// </summary>
public partial class GameSession : Node
{
    private enum Mode
    {
        Live,
        Loading,
        Replay,
    }

    private sealed record PendingStart(SaveGame Save, bool Watch);

    /// <summary>Most replays kept in <c>replays/</c> (older automatic ones are deleted).</summary>
    private const int MaxReplays = 30;
    /// <summary>Games shorter than this leave no replay when they are quit (not ended).</summary>
    private const int MinReplayTicks = 60 * SimWorld.TicksPerSecond;
    /// <summary>Fast-forward time per frame (the loading screen updates between slices).</summary>
    private const double LoadSliceMs = 45;

    private static PendingStart? _pending;

    /// <summary>The session of the running level, or null (menu).</summary>
    public static GameSession? Current { get; private set; }

    /// <summary>True while a save is being fast-forwarded: presentation that should not replay (videos) stays away.</summary>
    public static bool FastForwarding { get; private set; }

    /// <summary>
    /// Whether the level being set up is a save or replay being loaded (before the session takes it over): what the game
    /// decides at its start (the campaign's transport mode) then comes from the save.
    /// </summary>
    public static bool StartsFromSave(string levelId) =>
        _pending is { } pending && string.Equals(pending.Save.Launch.LevelId, levelId, StringComparison.OrdinalIgnoreCase);

    /// <summary>The last finished load: ticks, real time and the first desync (tests, UI).</summary>
    public static LoadReport? LastLoad { get; private set; }

    private SimulationView _view = null!;
    private SimWorld _world = null!;
    private CommandRecorder _recorder = null!;
    private SaveLaunch _launch = null!;
    private string _levelName = "";
    private string _faction = "";
    private ulong _startHash;
    /// <summary>
    /// The world's tick when the game began: 0, except for a campaign's home base carried from its last game, whose world
    /// goes on counting from there (saves, replays and checkpoints use the world's ticks as they are).
    /// </summary>
    private int _startTick;
    private Mode _mode = Mode.Live;
    private ReplayCursor? _cursor;
    private SaveGame? _source;
    private Desync? _desync;
    private LoadingOverlay? _overlay;
    private ReplayBar? _bar;
    private MissionBridge? _mission;
    /// <summary>The campaign mission's home base world running alongside (Campaigns.CampaignWorlds), or null.</summary>
    private Campaigns.CampaignWorlds? _worlds;
    private readonly Stopwatch _loadClock = new();
    private bool _replayWritten;
    private string? _result;

    public bool IsReplay => _mode == Mode.Replay;
    public bool IsLoading => _mode == Mode.Loading;
    /// <summary>The game began from a save or a replay (also once it is loaded and live): start-only test arguments do not apply.</summary>
    public bool StartedFromSave => _source != null;
    public SimWorld World => _world;
    public SimulationView View => _view;
    public SaveLaunch Launch => _launch;
    public string LevelName => _levelName;
    /// <summary>Live inputs recorded (including those of a loaded save).</summary>
    public int RecordedInputs => _recorder.Log.Entries.Count;
    /// <summary>Saving is possible: a live game (not loading, not a replay).</summary>
    public bool CanSave => _mode == Mode.Live;

    /// <summary>
    /// Creates the session for a level Main just set up and starts a pending load or replay for it.
    /// <paramref name="aiLevel"/> is the computer players' level used for non-skirmish starts.
    /// </summary>
    public static GameSession? Attach(Node host, LoadedLevel level, int localPlayer, GameLaunch? launch, string aiLevel)
    {
        if (host.GetNodeOrNull<SimulationView>("Simulation") is not { } view)
            return null;
        var pending = _pending;
        _pending = null;
        if (pending != null && !string.Equals(pending.Save.Launch.LevelId, level.Id, StringComparison.OrdinalIgnoreCase))
            pending = null; // a different level was started meanwhile
        var session = new GameSession
        {
            Name = "GameSession", _view = view, _world = level.World,
            _launch = pending?.Save.Launch ?? CaptureLaunch(level, localPlayer, launch, aiLevel),
            // The menus' name (without the original's "( 4)" player-count prefix), else the install's raw name.
            _levelName = LevelCatalog.Find(level.Id)?.Name ?? GameAssets.Translate(level.Land.Name),
            _faction = AI.SkirmishAI.FactionOf(level.World, localPlayer)?.ToString() ?? "",
            _startHash = level.World.StateHash(), _startTick = level.World.Tick,
            _mission = host.GetNodeOrNull<MissionBridge>("Mission"),
            _worlds = host.GetNodeOrNull<Campaigns.CampaignWorlds>("CampaignWorlds"),
            _source = pending?.Save,
        };
        // Human players: the skirmish setup's human slots, otherwise the local player.
        var humans = session._launch.Skirmish != null && Menu.SkirmishSettings.TryParse(session._launch.Skirmish, out var setup)
            ? setup.Slots.Where(s => s.IsHuman).Select(s => s.Player).Append(session._launch.LocalPlayer).ToHashSet()
            : [session._launch.LocalPlayer];
        session._recorder = new CommandRecorder(pending is { Watch: false } ? pending.Save.Log : null)
        {
            // Multiplayer turns issue every human's commands at the start of a tick: those are recorded too.
            IsLiveInput = () => !view.InTick || Net.NetGame.Feeding,
            IsRecorded = command => humans.Contains(command.Player),
        };
        host.AddChild(session);
        if (pending != null)
            session.Begin(pending);
        return session;
    }

    /// <summary>The launch of a game started now (campaign context from the campaign session, if any).</summary>
    private static SaveLaunch CaptureLaunch(LoadedLevel level, int localPlayer, GameLaunch? launch, string aiLevel)
    {
        SaveCampaign? campaign = null;
        if (CampaignSession.ContextFor(GameLaunch.Current, level.Id) is { } context)
        {
            if (context is { IsBasePhase: true, Runtime: { } home })
            {
                // The home base between missions: the campaign as it was when the base was entered (with the base then).
                campaign = new SaveCampaign(context.Faction.ToString(), context.Difficulty, null, 0, home.State.ToJson(), Base: true);
            }
            else if (context is { IsCampaignMission: true, Mission: { } mission })
            {
                // The state from before this mission as the context keeps it, not the committed one: a mission loaded from
                // a save and restarted belongs to the campaign in that save.
                campaign = new SaveCampaign(context.Faction.ToString(), context.Difficulty, mission.Mission.Number, mission.Mission.Attempts,
                    context.Report == null ? context.BeforeMission?.ToJson() : null);
            }
            else
            {
                campaign = new SaveCampaign(context.Faction.ToString(), context.Difficulty, null, 0, null);
            }
        }

        return new SaveLaunch(level.Id, launch?.Skirmish?.Serialize(), localPlayer, launch?.AiLevel ?? aiLevel, campaign, level.World.OriginalUnitLimit);
    }

    public override void _Ready()
    {
        Current = this;
        ProcessMode = ProcessModeEnum.Always; // the loading screen keeps going while the tree is paused
        _recorder.Attach(_world);
        // The base world's commands go into the same log, tagged with its world (replays feed them back there). Between
        // missions the base is this session's own world.
        if (_worlds is { HasMission: true })
        {
            _recorder.AttachLinked(_worlds.BaseWorld, Campaigns.CampaignWorlds.LinkedWorldIndex, _world);
            GD.Print($"Session: the home base world's commands are recorded too (world {Campaigns.CampaignWorlds.LinkedWorldIndex}).");
        }
        _view.PreTick += OnPreTick;
        _view.TickEvents += OnTickEvents;
        if (_mission != null)
        {
            _mission.Runtime.MissionEnded += OnMissionEnded;
            // The mission's "end mission" button is an input outside the command stream: record it as a marker.
            if (GetParent().GetNodeOrNull<MissionPanel>("Hud/MissionPanel") is { } panel)
            {
                var original = panel.EndMissionPressed;
                panel.EndMissionPressed = () =>
                {
                    if (_mode != Mode.Live)
                        return;
                    _recorder.Marker(_world, MarkerEndMission);
                    // The script's reaction is regenerated by the marker on replay: whatever it issues is not recorded.
                    _recorder.Suspended = true;
                    try
                    {
                        original?.Invoke();
                    }
                    finally
                    {
                        _recorder.Suspended = false;
                    }
                };
            }
        }

        ReadySelfTest();
    }

    public override void _ExitTree()
    {
        _view.PreTick -= OnPreTick;
        _view.TickEvents -= OnTickEvents;
        if (_mission != null)
            _mission.Runtime.MissionEnded -= OnMissionEnded;
        if (_mode == Mode.Live && !_replayWritten && _world.Tick - _startTick >= MinReplayTicks)
            WriteReplay(null);
        if (_mode == Mode.Loading)
            GetViewport().Disable3D = false; // left during a load
        FastForwarding = false;
        if (Current == this)
            Current = null;
    }

    // ------------------------------------------------------------------------------------------------ ticks

    private const string MarkerEndMission = "EndMission";

    private void OnPreTick(SimWorld world)
    {
        if (_cursor != null && _mode != Mode.Live)
        {
            _cursor.Feed(world, OnMarker);
            if (_cursor.Verify(world) is { } desync && _desync == null)
                ReportDesync(desync);
        }

        if (_mode == Mode.Live)
            _recorder.BeginTick(world);
    }

    private void OnMarker(LogEntry entry)
    {
        if (entry.Marker == MarkerEndMission)
            _mission?.Runtime.PressEndMission();
        else
            GD.PushWarning($"Replay: unknown marker '{entry.Marker}' at tick {entry.Tick}");
    }

    private void ReportDesync(Desync desync)
    {
        _desync = desync;
        GD.PushWarning($"REPLAY DESYNC {_levelName} ({_launch.LevelId}): {desync}");
        var text = UiText.F("Abweichung bei {0} (Tick {1}): Der Spielstand läuft in dieser Spielversion anders ab.", SaveGame.FormatTime(desync.Tick), desync.Tick);
        _overlay?.ShowProblem(text);
        _bar?.ShowProblem(text);
        Notify(text, HudStyle.Bad);
    }

    private void OnTickEvents(IReadOnlyList<SimEvent> events)
    {
        if (_mode != Mode.Live || _mission != null)
            return; // missions end through their script (OnMissionEnded)
        // Written after the frame's ticks (a save is always taken between ticks, never inside the tick hooks).
        foreach (var e in events)
        {
            if (e is PlayerWon won && won.Player == _launch.LocalPlayer)
                Callable.From(() => WriteReplay(UiText.N("Sieg"))).CallDeferred();
            else if (e is PlayerDefeated defeated && defeated.Player == _launch.LocalPlayer)
                Callable.From(() => WriteReplay(UiText.N("Niederlage"))).CallDeferred();
        }
    }

    private void OnMissionEnded(Mission.MissionOutcome outcome)
    {
        if (_mode == Mode.Live)
            Callable.From(() => WriteReplay(outcome.Won ? UiText.N("Mission erfüllt") : UiText.N("Mission gescheitert"))).CallDeferred();
    }

    // ------------------------------------------------------------------------------------------------ saving

    /// <summary>The current game as a save (not written).</summary>
    public SaveGame Snapshot(string name, string kind = SaveGame.KindSave) => new()
    {
        Kind = kind, Name = name, Launch = _launch, LevelName = _levelName, Faction = _faction, StartHash = _source?.StartHash ?? _startHash,
        Log = _recorder.Snapshot(_world), Result = _result,
        // The message history comes back when a save is loaded; a replay is watched from the start and builds its own.
        Messages = kind == SaveGame.KindReplay ? null : UI.HudMessageLog.Current?.History.ToJson(),
        Seen = kind == SaveGame.KindReplay ? null : Voices?.SeenToJson(),
        SeenHomeBase = kind == SaveGame.KindReplay ? null : _worlds?.BaseVoices?.SeenToJson(),
    };

    /// <summary>The voices of the level's own world (a campaign mission's home base has its own, see CampaignWorlds.BaseVoices).</summary>
    private Audio.VoicePresenter? Voices => GetParent()?.GetNodeOrNull<Audio.VoicePresenter>("Voices");

    /// <summary>Saves the running game under <paramref name="name"/> (file name from the name). Returns the path or null.</summary>
    public string? Save(string name, string? path = null, string kind = SaveGame.KindSave)
    {
        if (!CanSave || _view.InTick)
            return null; // saves are taken between ticks (the end hash must not see half a tick's hooks)
        var save = Snapshot(name, kind);
        var written = SaveStore.Write(save, path ?? SaveStore.PathForName(name));
        if (written != null)
            GD.Print($"Saved {_launch.LevelId} at tick {save.Ticks} ({save.Log.Entries.Count} inputs, {save.Log.Checkpoints.Count} checkpoints) to {written}");
        return written;
    }

    public string? QuickSave()
    {
        var path = Save("Schnellspeicherung", SaveStore.QuickSavePath, SaveGame.KindQuickSave);
        var load = InputBindings.Label(KeyActions.QuickLoad);
        Notify(path != null ? (load.Length > 0 ? UiText.F("Spiel gespeichert ({0}: laden)", load) : UiText.L("Spiel gespeichert")) : SaveStore.IsWritable ? UiText.L("Speichern fehlgeschlagen") : UiText.L("Speichern ist abgeschaltet (--no-save)"),
            path != null ? HudStyle.Good : HudStyle.Bad);
        return path;
    }

    /// <summary>Writes the replay of this game (once): at game end, or when the game is left.</summary>
    private void WriteReplay(string? result)
    {
        if (_replayWritten || _mode != Mode.Live || !SaveStore.IsWritable || _view.InTick)
            return;
        _replayWritten = true;
        _result = result;
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture);
        var save = Snapshot($"{_levelName} {stamp}", SaveGame.KindReplay);
        var path = SaveStore.Write(save, SaveStore.PathForName($"{_launch.LevelId.TrimStart('!', '_')} {stamp}", replay: true));
        if (path == null)
            return;
        GD.Print($"Replay written: {path} ({SaveGame.FormatTime(save.Ticks)}, {save.Log.Entries.Count} inputs)");
        // Keep the newest replays only.
        foreach (var old in SaveStore.List(replays: true).Skip(MaxReplays))
            SaveStore.Delete(old.Path!);
    }

    // ------------------------------------------------------------------------------------------------ loading

    /// <summary>
    /// Starts <paramref name="save"/>'s level again (scene change) and then fast-forwards it to the saved point
    /// (<paramref name="watch"/>: plays it as a replay from the start instead). Campaign saves get their campaign
    /// context back. Returns false (with a German reason) if the save cannot be started.
    /// </summary>
    public static bool Load(SceneTree tree, SaveGame save, bool watch, out string? problem)
    {
        problem = null;
        GameLaunch launch;
        try
        {
            launch = LaunchFor(save, watch);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or InvalidDataException or IOException or FileNotFoundException
                                      or System.Text.Json.JsonException or NotSupportedException)
        {
            problem = UiText.F("Der Spielstand kann nicht gestartet werden: {0}", e.Message);
            GD.PushWarning(problem);
            return false;
        }

        if (save.Build != SaveGame.CurrentBuild)
            GD.Print($"Loading a save from another build ({save.Build}, this is {SaveGame.CurrentBuild}); the checkpoints will tell if it still replays.");
        _pending = new PendingStart(save, watch);
        GameLaunch.Start(tree, launch);
        return true;
    }

    /// <summary>The launch that rebuilds the save's level as it was started (skirmish setup, computer players, campaign context).</summary>
    private static GameLaunch LaunchFor(SaveGame save, bool watch)
    {
        var l = save.Launch;
        GameLaunch launch;
        if (l.Skirmish != null)
        {
            if (!SkirmishSettings.TryParse(l.Skirmish, out var settings))
                throw new InvalidDataException("skirmish setup unreadable");
            launch = new GameLaunch(settings.LevelId, settings, l.LocalPlayer) { AiLevel = l.AiLevel };
        }
        else
        {
            launch = new GameLaunch(l.LevelId, LocalPlayer: l.LocalPlayer) { AiLevel = l.AiLevel, OriginalUnitLimit = l.UnitLimit };
        }

        if (l.Campaign is not { } c || !Enum.TryParse<ParFaction>(c.Faction, ignoreCase: true, out var faction))
            return launch;
        if (c is { Base: true, StateJson: { } baseJson })
        {
            // The home base between missions, from the campaign state it was entered with (nothing is committed).
            CampaignSession.ResumeBase(faction, CampaignState.FromJson(baseJson), launch);
        }
        else if (c is { Mission: { } number, StateJson: { } json })
        {
            // As CampaignSession.StartMission, from the saved pre-mission state, without committing anything (the
            // mission's result is committed as usual when it ends).
            var runtime = CampaignRuntime.Load(GameAssets.RequireFiles(), CampaignState.FromJson(json), message => GD.Print(message));
            var mission = runtime.StartMission(number);
            mission.Mission.Attempts = c.Attempts;
            var context = new CampaignLaunchContext
            {
                Faction = faction, LevelId = mission.Mission.Level, CampaignName = runtime.State.Campaign, LocalPlayer = runtime.State.LocalPlayer,
                Difficulty = runtime.State.Difficulty, Runtime = runtime, Mission = mission, Launch = launch,
                BeforeMission = CampaignState.FromJson(json), FromSave = true, // a copy: the runtime above advances its own
            };
            CampaignSession.Resume(context);
        }
        else
        {
            CampaignSession.FreePlay(faction, l.LevelId, l.LocalPlayer, c.Difficulty).Launch = launch;
        }

        return launch;
    }

    private void Begin(PendingStart pending)
    {
        _source = pending.Save;
        _cursor = new ReplayCursor(pending.Save.Log)
        {
            LinkedWorld = world => world == Campaigns.CampaignWorlds.LinkedWorldIndex && _worlds is { HasMission: true } ? _worlds.BaseWorld : null,
        };
        _recorder.Feeder = _cursor;
        _recorder.BlockLiveInput = true;
        if (pending.Save.StartHash != 0 && pending.Save.StartHash != _startHash)
        {
            // The level was set up differently (other rules or level data): the replay will not match.
            Callable.From(() => ReportDesync(new Desync(0, pending.Save.StartHash, _startHash))).CallDeferred();
        }

        if (pending.Watch)
        {
            _mode = Mode.Replay;
            _view.StopAtTick = pending.Save.Ticks; // playback ends exactly where the recording does
            RememberForAll();
            _bar = new ReplayBar { Name = ReplayBar.NodeName.ToString(), Session = this, Save = pending.Save };
            GetParent().AddChild(_bar);
            // Watching: the command HUD is off (orders are dropped anyway), the camera and selection stay free.
            if (GetParent().GetNodeOrNull<Control>("Hud/GameHud") is { } hud)
            {
                hud.Visible = false;
                hud.ProcessMode = ProcessModeEnum.Disabled;
            }

            if (_worlds?.BaseHud is { } baseHud)
            {
                baseHud.Visible = false;
                baseHud.ProcessMode = ProcessModeEnum.Disabled;
            }

            if (GetParent().GetNodeOrNull<Control>("Hud/Help") is { } help)
                help.Visible = false; // the replay bar takes the top

            GD.Print($"Replay: {pending.Save.LevelName}, {SaveGame.FormatTime(pending.Save.Ticks)}, {pending.Save.Log.Entries.Count} inputs");
            return;
        }

        _mode = Mode.Loading;
        _view.Hold = true;
        GetViewport().Disable3D = true; // the loading screen covers the world: skip rendering it
        FastForwarding = true;
        _overlay = new LoadingOverlay { Name = "LoadingOverlay", Title = UiText.F("Spielstand wird geladen: {0}", pending.Save.Name), Total = pending.Save.Ticks - _startTick };
        GetParent().AddChild(_overlay);
        _loadClock.Restart();
        // --load-profile: per-phase simulation times of the fast-forward (see Simulation.Diagnostics.SimProfiler).
        if (OS.GetCmdlineUserArgs().Contains("--load-profile"))
            _world.Profiler ??= new Simulation.Diagnostics.SimProfiler();
        GD.Print($"Loading save '{pending.Save.Name}': {_levelName}, {SaveGame.FormatTime(pending.Save.Ticks)} ({pending.Save.Ticks} ticks), {pending.Save.Log.Entries.Count} inputs");
    }

    public override void _Process(double delta)
    {
        if (_mode == Mode.Loading)
            FastForward();
        else if (_mode == Mode.Replay && _cursor != null)
        {
            if (_cursor.AtEnd(_world) && _view.TimeScale > 0)
            {
                _view.TimeScale = 0;
                _bar?.ShowEnd();
                GD.Print($"Replay finished at tick {_world.Tick}{(_desync != null ? $", {_desync}" : ", all checkpoints matched")}");
                ReplayFinishedSelfTest();
            }
        }

        ProcessSelfTest();
        ProcessSaveDemo();
        ProcessEndMissionSave();
        ProcessAutosave(delta); // GameSession.Autosave.cs
    }

    private int _frames;
    private bool _endSaveChecked;
    private string? _saveDemoArg;

    /// <summary>
    /// Back in the home base after a won mission, the game saves "Missions-Ende …" once, as the original did when a
    /// mission was ended (one save per mission, replaced when it is won again; written only where saves are allowed).
    /// </summary>
    private void ProcessEndMissionSave()
    {
        if (_endSaveChecked || _mode != Mode.Live || _view.InTick)
            return;
        _endSaveChecked = true;
        if (_source != null || CampaignSession.ContextFor(GameLaunch.Current, _launch.LevelId) is not { IsBasePhase: true, AfterMission: { } mission })
            return;
        var name = $"{MenuText.T("translateEndMissionNamePrefix", "Missions-Ende")} {WorldMap.NameOf(mission.Level)}";
        if (Save(name, SaveStore.PathForName(name)) is { } path)
            GD.Print($"Campaign: end-of-mission save {path}");
    }

    /// <summary>--save-demo=save|load: opens the pause menu on that page after a second (hidden screenshot runs).</summary>
    private void ProcessSaveDemo()
    {
        // The command line is read once (it was read every frame: a fresh string array each time).
        _saveDemoArg ??= OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--save-demo=", StringComparison.Ordinal)) ?? "";
        if (++_frames < 45 || _saveDemoArg is not { Length: > 0 } arg)
            return;
        if (_frames == 45)
        {
            var mode = arg.EndsWith("load", StringComparison.Ordinal) ? SaveGamesMode.Load : SaveGamesMode.Save;
            GetParent().GetNodeOrNull<PauseMenu>("PauseMenu")?.OpenSaves(mode);
        }
        else if (_frames == 105 && OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--capture=", StringComparison.Ordinal)) is { } capture)
        {
            // The pause menu pauses Main, which would take the --capture screenshot: take it here.
            var path = capture["--capture=".Length..];
            GetViewport().GetTexture().GetImage().SavePng(path);
            GD.Print($"Captured {path}");
            GetTree().Quit();
        }
    }

    /// <summary>One slice of the load: step headless until the slice time is used up or the saved tick is reached.</summary>
    private void FastForward()
    {
        var target = _source!.Ticks;
        var slice = Stopwatch.StartNew();
        while (_world.Tick < target && slice.Elapsed.TotalMilliseconds < LoadSliceMs)
            _view.StepHeadless(IsSimulationSide);
        _overlay?.Report(_world.Tick - _startTick, _loadClock.Elapsed.TotalSeconds);
        if (_world.Tick < target)
            return;

        // The saved tick itself: its inputs so far and the end hash (the state at the moment of saving).
        _cursor!.Feed(_world, OnMarker);
        if (_cursor.Verify(_world) is { } desync && _desync == null)
            ReportDesync(desync);
        _loadClock.Stop();
        var seconds = _loadClock.Elapsed.TotalSeconds;
        LastLoad = new LoadReport(_source.Name, _launch.LevelId, target - _startTick, seconds, _source.Log.Checkpoints.Count, _desync);
        if (_world.Profiler is { } profiler)
        {
            var phases = Simulation.Diagnostics.SimProfiler.PhaseNames.Select((name, i) => (name, ms: Simulation.Diagnostics.SimProfiler.Milliseconds(profiler.PhaseTicks[i])))
                .OrderByDescending(p => p.ms).Take(6).Select(p => $"{p.name} {p.ms / 1000:0.00} s");
            GD.Print($"LOAD PROFILE {string.Join(", ", phases)}; paths {Simulation.Diagnostics.SimProfiler.Milliseconds(profiler.PathTicks) / 1000:0.00} s in {profiler.PathSearches} searches");
            _world.Profiler = null;
        }

        GD.Print($"LOAD {(_desync == null ? "OK" : "DESYNC")} {_launch.LevelId}: {target - _startTick} ticks ({SaveGame.FormatTime(target - _startTick)}" +
                 (_startTick > 0 ? $", world tick {_startTick} → {target}" : "") + $") in {seconds:0.00} s = " +
                 $"{LastLoad.GameMinutesPerSecond:0.00} game min/s (simulation step {_view.HeadlessStepTime.TotalSeconds:0.00} s, scripts/AI/rest " +
                 $"{seconds - _view.HeadlessStepTime.TotalSeconds:0.00} s), {_source.Log.Checkpoints.Count} checkpoints{(_desync != null ? $", {_desync}" : ", all matched")}");

        // Back to live play; recording continues on the loaded log.
        _mode = Mode.Live;
        _cursor = null;
        _recorder.Feeder = null;
        _recorder.BlockLiveInput = false;
        FastForwarding = false;
        _view.CatchUp();
        _view.Hold = false;
        GetViewport().Disable3D = false;
        _overlay?.Finish(_desync == null);
        _overlay = null;
        if (GetParent().GetNodeOrNull<MissionPanel>("Hud/MissionPanel") is { } panel)
            panel.SkipBriefings(); // the briefings replayed during the load were seen before saving
        // The message history as it was when saved (older saves: the mission messages replayed during the load).
        if (UI.HudMessageLog.Current is { } messages && !messages.Restore(_source.Messages))
            messages.History.MarkRead();
        // What was seen before saving is not reported again. After a deviation the kept ids may be other units' and artefacts'.
        Voices?.RestoreSeen(_desync == null ? _source.Seen : null);
        _worlds?.BaseVoices?.RestoreSeen(_desync == null ? _source.SeenHomeBase : null);
        Notify(_desync == null ? UiText.F("Spielstand geladen ({0})", SaveGame.FormatTime(target)) : UiText.L("Spielstand geladen, aber mit Abweichung"), _desync == null ? HudStyle.Good : HudStyle.Warn);
        LoadFinishedSelfTest();
    }

    /// <summary>
    /// Tick-hook subscribers that run while fast-forwarding: everything but pure presentation (effects and sounds,
    /// voices, HUD feedback). Mission scripts, computer players and the presenters that keep state in step with the
    /// world (terrain changes, tunnels, layers) run.
    /// </summary>
    private static bool IsSimulationSide(Delegate handler) => SimulationView.IsSimulationSide(handler);

    // ------------------------------------------------------------------------------------------------ replay view

    /// <summary>Replay speed (0 = paused).</summary>
    public double Speed
    {
        get => _view.TimeScale;
        set => _view.TimeScale = _cursor != null && _cursor.AtEnd(_world) ? 0 : Math.Max(0, value);
    }

    /// <summary>
    /// Replay: show the game through <paramref name="player"/>'s eyes (fog of war), or everything (null); in a campaign the home base too,
    /// which has a view and a fog of its own. Every player has their own memory of the buildings seen (<see cref="SimulationView.RememberFor"/>).
    /// </summary>
    public void ViewAs(int? player)
    {
        if (_view.Fog is not { } fog)
            return;
        FogOfWar.Enabled = player != null;
        Watch(fog, player);
        if (_worlds is { BaseView.Fog: { } baseFog })
            Watch(baseFog, player);
    }

    private static void Watch(FogOfWar fog, int? player)
    {
        fog.WholeMap = player == null;
        fog.Player = player ?? fog.Player;
    }

    /// <summary>
    /// Every player can be watched (<see cref="ViewAs"/>) and then finds the buildings they have seen, in a campaign in both worlds. The
    /// players there are when the replay starts, as the bar offers them (<see cref="ReplayBar.Views"/>).
    /// </summary>
    private void RememberForAll()
    {
        var baseView = _worlds?.BaseView;
        _view.RememberFor = PlayersOf(_world) | (baseView != null ? PlayersOf(baseView.World) : 0);
        if (baseView != null)
            baseView.RememberFor = _view.RememberFor;

        static int PlayersOf(SimWorld world)
        {
            var players = 0;
            foreach (var player in world.Players)
            {
                if (Simulation.Vision.VisionGrid.IsPlayer(player.Id))
                    players |= 1 << player.Id;
            }

            return players;
        }
    }

    public int ReplayEndTick => _source?.Ticks ?? _world.Tick;

    // ------------------------------------------------------------------------------------------------ input

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.Capture || @event is not InputEventKey { Pressed: true, Echo: false } key)
            return;
        if (InputBindings.Is(KeyActions.QuickSave, key) && _mode == Mode.Live && !GetTree().Paused)
        {
            QuickSave();
            GetViewport().SetInputAsHandled();
        }
        else if (InputBindings.Is(KeyActions.QuickLoad, key) && _mode != Mode.Loading && !Net.NetGame.Active)
        {
            GetViewport().SetInputAsHandled();
            if (File.Exists(SaveStore.QuickSavePath) && SaveStore.Read(SaveStore.QuickSavePath) is { } quick)
            {
                if (!Load(GetTree(), quick, watch: false, out var problem))
                    Notify(problem ?? UiText.L("Laden fehlgeschlagen"), HudStyle.Bad);
            }
            else
            {
                Notify(UiText.L("Keine Schnellspeicherung vorhanden"), HudStyle.Warn);
            }
        }
    }

    public void Notify(string text, Color color)
    {
        if ((_worlds?.ShownHud ?? GetParent()?.GetNodeOrNull<GameHud>("Hud/GameHud")) is { } hud && hud.IsInsideTree())
            hud.Toast(text, color);
        else
            GD.Print(text);
    }

    /// <summary>Debug start from the command line: <c>--load=FILE</c> or <c>--replay=FILE</c> (first boot only). Returns true when a start is pending.</summary>
    public static bool PrepareFromArgs(IReadOnlyDictionary<string, string> args)
    {
        if (GameLaunch.Booted)
            return false;
        var watch = args.TryGetValue("replay", out var replayFile) && replayFile.Length > 0;
        var file = watch ? replayFile : args.GetValueOrDefault("load");
        if (string.IsNullOrEmpty(file))
            return false;
        if (SaveStore.Read(file) is not { } save)
        {
            GD.PushError($"--{(watch ? "replay" : "load")}: cannot read {file}");
            return false;
        }

        try
        {
            GameLaunch.Pending = LaunchFor(save, watch);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or InvalidDataException or IOException
                                      or System.Text.Json.JsonException or NotSupportedException)
        {
            GD.PushError($"--{(watch ? "replay" : "load")}: cannot start {file}: {e.Message}");
            return false;
        }

        _pending = new PendingStart(save, watch);
        return true;
    }
}

/// <summary>Result of a finished load (fast-forward).</summary>
public sealed record LoadReport(string Name, string LevelId, int Ticks, double Seconds, int Checkpoints, Desync? Desync)
{
    /// <summary>Load speed: game minutes per real second.</summary>
    public double GameMinutesPerSecond => Seconds > 0 ? Ticks / (double)SimWorld.TicksPerSecond / 60.0 / Seconds : 0;
}
