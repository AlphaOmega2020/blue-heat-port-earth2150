using Earth2150.Camera;
using Earth2150.Campaigns;
using Earth2150.Core;
using Earth2150.Menu;
using Earth2150.Mission;
using Earth2150.Mission.Campaigns;
using Earth2150.Simulation;
using Earth2150.UI;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Runs the original mission script of a loaded level (campaign missions, tutorials, base worlds): ticks the
/// <see cref="MissionRuntime"/> right after every simulation step and feeds the <see cref="MissionPanel"/> and the
/// camera. Created by <see cref="Attach"/>; inert levels (skirmish without a game type) get no bridge.
/// <para>Skirmish and multiplayer: the setup's game type (<see cref="SkirmishSettings.GameType"/>, Scripts\Gametypes) with
/// its options. It decides the game per player (the simulation's PlayerWon/PlayerDefeated, shown by GameOverOverlay) and
/// runs on for everyone; there is no mission end, banner or debriefing of the bridge.</para>
/// <para>Campaign flow: a level started from the campaign page (<see cref="CampaignSession.ContextFor"/>) gets the
/// campaign's difficulty and base-world scripts, and campaign missions get the carried research, its permissions,
/// script data and evacuation money (<see cref="CampaignCarryOver"/>). When the mission ends, a won campaign mission is
/// committed to the campaign at once, and a <see cref="DebriefingScreen"/> follows the result banner. Direct starts
/// (<c>--level=!NNN</c>) keep the banner only. Mission videos (ShowVideo) play when converted.</para>
/// <para>The home-base stand-in's deliveries and the local player's mission artefacts ("Artefakt gefunden.") are
/// presented here too; the artefacts themselves are the simulation's (<see cref="ArtefactPresenter"/>).</para>
/// <para>Debug: <c>--mission-end=won|lost[@SECONDS]</c> ends the mission after SECONDS of mission time (default 1), as a
/// forced script end (a forced win unlocks the mission's registered next missions); it also shows the debriefing on
/// direct starts.</para>
/// </summary>
public partial class MissionBridge : Node
{
    private static MissionCatalog? _catalog;
    private readonly List<(int DueTick, CameraRequest Request)> _delayedCamera = [];
    private SimulationView _view = null!;
    private RtsCamera _camera = null!;
    private MissionPanel _panel = null!;
    private Action<IReadOnlyList<SimEvent>>? _onTick;
    private CampaignLaunchContext? _campaign;
    private MissionStatistics? _statistics;
    private (bool Won, int Tick)? _forcedEnd;
    private bool _debriefingShown;

    public MissionRuntime Runtime { get; private set; } = null!;

    /// <summary>The script is a skirmish or multiplayer game type (not a campaign mission).</summary>
    public bool IsGameType => Runtime.IsGameType;

    /// <summary>
    /// The bridge of a world that runs in the background of another (a campaign's home base, see
    /// Campaigns.CampaignWorlds): no debriefing and no result banner; the script's end codes go to the campaign.
    /// </summary>
    public bool Background { get; private init; }

    /// <summary>
    /// Whether this world is shown (null: always). A world that is not shown keeps its scripted weather for when it is
    /// shown again (<see cref="ReplayWeather"/>) and hands script camera requests to <see cref="HiddenLookAt"/>.
    /// </summary>
    public Func<bool>? IsPresented { get; set; }

    /// <summary>A script camera request while the world is not shown (its world position): the camera goes there on the next switch.</summary>
    public Action<Vector3>? HiddenLookAt { get; set; }

    private readonly List<PresentationRequest> _weather = [];

    /// <summary>Level → script mapping from the campaign scripts (built once per installation).</summary>
    public static MissionCatalog Catalog => _catalog ??= MissionCatalog.Build(GameAssets.RequireFiles());

    /// <summary>The campaign's local player for a campaign level (e.g. 1 for "!111", 2 for "!211"), or null.</summary>
    public static int? CampaignLocalPlayer(string levelId, string? campaign = null) =>
        levelId.StartsWith('!') ? Catalog.Find(levelId, campaign)?.LocalPlayer : null;

    /// <summary>
    /// Starts the mission script of <paramref name="level"/> if it has one. Needs the "Simulation" node created by
    /// Main.SetupGameplay under <paramref name="host"/>. Returns null when the level has no script.
    /// <paramref name="campaign"/> (e.g. "CampaignUCS") picks the campaign's own script for the base worlds;
    /// <paramref name="localPlayer"/> overrides <see cref="LoadedLevel.LocalPlayer"/> (Main's --player).
    /// </summary>
    public static MissionBridge? Attach(Node host, LoadedLevel level, RtsCamera camera, CanvasLayer hudLayer, int? localPlayer = null,
        int difficulty = 1, string? gameType = null, string? campaign = null, SkirmishSettings? skirmish = null)
    {
        var local = localPlayer ?? level.LocalPlayer;
        // Skirmish and multiplayer: the setup's game type with its options, players, races and names.
        gameType ??= skirmish?.GameType;
        var active = gameType != null ? skirmish?.ActiveSlots.ToList() : null;
        // Started from the campaign page: the campaign's difficulty, base-world scripts and carried state.
        var context = CampaignSession.ContextFor(GameLaunch.Current, level.Id);
        // The campaign's home base between missions runs the campaign's base script with its carried state
        // (Campaigns.CampaignWorlds prepares it and attaches its bridge).
        if (context is { IsBasePhase: true } && Campaigns.CampaignWorlds.HomePrepared(level))
            return null;
        if (context != null)
        {
            difficulty = context.Difficulty;
            campaign ??= context.CampaignName;
        }

        var view = host.GetNodeOrNull<SimulationView>("Simulation");
        if (view == null)
        {
            GD.PushWarning("MissionBridge: no Simulation node; mission script not started.");
            return null;
        }

        var runtime = MissionRuntime.Create(level.World, GameAssets.RequireFiles(), level.Mission, level.Id, new MissionContext
        {
            Catalog = Catalog,
            Rules = GameAssets.Rules,
            LocalPlayer = local,
            Difficulty = difficulty,
            GameType = gameType,
            Campaign = campaign,
            Log = message => GD.Print(message),
            GameTypeOptions = gameType != null ? skirmish?.GameOptions : null,
            Players = active?.Select(s => s.Player).ToList(),
            PlayerRaces = active?.ToDictionary(s => s.Player, s => (int)s.Faction),
            PlayerNames = active?.Where(s => s.Name != null).ToDictionary(s => s.Player, s => s.Name!),
            CarryOver = context?.Mission?.CarryOver,
            // The home base runs alongside as a second world (Campaigns.CampaignWorlds): units come by transporter, no stand-in.
            HomeBaseDelivery = !Campaigns.CampaignWorlds.WillRun(GameLaunch.Current, level.Id),
        });
        if (!runtime.HasScript)
            return null;
        if (runtime.Entry is { } entry && entry.LocalPlayer != local)
            GD.PushWarning($"Mission {level.Id}: the campaign plays as player {entry.LocalPlayer}, this session plays as {local}.");

        var panel = new MissionPanel { Name = "MissionPanel", World = level.World, ScriptTime = () => runtime.MissionTime };
        hudLayer.AddChild(panel);
        var bridge = new MissionBridge
        {
            Name = "Mission", Runtime = runtime, _view = view, _camera = camera, _panel = panel, _campaign = context,
            _statistics = new MissionStatistics(level.World, runtime.LocalPlayer), _forcedEnd = ForcedEndArgument(),
        };
        // The script decides the end of a mission: the skirmish victory banner stays away. A game type's Victory and
        // Defeat are the simulation's own results, which the banner shows.
        if (!runtime.IsGameType && hudLayer.GetNodeOrNull<GameOverOverlay>("GameOver") is { } gameOver)
            gameOver.Suppressed = true;
        host.AddChild(bridge);
        if (runtime.GameType is { } type)
            GD.Print($"Game type {type.Name} for {level.Id}: options [{string.Join(", ", type.Normalize(skirmish?.GameOptions))}], players {string.Join(",", active?.Select(s => s.Player) ?? [])}.");
        if (context != null)
            GD.Print($"Mission {level.Id}: {(context.IsCampaignMission ? $"campaign mission {context.Mission!.Mission.Number} of {context.CampaignName}" : $"free play ({context.CampaignName})")}, difficulty {difficulty}.");
        GD.Print($"Mission script {runtime.Script!.Name} started for {level.Id} (local player {runtime.LocalPlayer}).");
        return bridge;
    }

    /// <summary>
    /// The bridge of a runtime created elsewhere, for a world that runs in the background (a campaign's home base, see
    /// Campaigns.CampaignWorlds): its own mission panel in <paramref name="hudLayer"/>, ticked by
    /// <paramref name="view"/>'s tick events.
    /// </summary>
    public static MissionBridge AttachRuntime(Node host, SimulationView view, MissionRuntime runtime, RtsCamera camera, CanvasLayer hudLayer)
    {
        var panel = new MissionPanel { Name = "MissionPanel", World = view.World, ScriptTime = () => runtime.MissionTime };
        hudLayer.AddChild(panel);
        var bridge = new MissionBridge { Name = "Mission", Runtime = runtime, _view = view, _camera = camera, _panel = panel, Background = true };
        host.AddChild(bridge);
        // The runtime may have run (or been restored) before the panel existed: show its goals and the messages of that
        // run now (a new campaign's opening briefings in its home base).
        if (runtime.Goals.Count > 0)
            panel.ShowGoals(runtime.Goals);
        foreach (var message in runtime.Messages)
            panel.AddMessage(message);
        return bridge;
    }

    public override void _Ready()
    {
        Runtime.GoalsChanged += _panel.ShowGoals;
        Runtime.MessageAdded += _panel.AddMessage;
        Runtime.EndMissionButtonChanged += _panel.SetEndMissionButton;
        Runtime.MissionEnded += OnMissionEnded;
        Runtime.CameraRequested += OnCamera;
        Runtime.PresentationRequested += OnPresentation;
        _panel.EndMissionPressed = Runtime.PressEndMission;
        if (!Background)
            _panel.EndMissionQuestion = EndMissionQuestion;
        // The world's artefacts (Main adds the presenter to the game's view; a campaign's base view gets it here).
        if (_view.GetNodeOrNull("Artefacts") == null)
            _view.AddChild(new ArtefactPresenter { Name = "Artefacts", View = _view, Player = Runtime.LocalPlayer });
        if (_view.GetNodeOrNull("Mines") == null)
            _view.AddChild(new MinePresenter { Name = "Mines", View = _view, Player = Runtime.LocalPlayer }); // SimWorld.Mines
        if (_view.GetNodeOrNull("Stealth") == null)
        {
            var stealth = new StealthPresenter { Name = "Stealth", Player = Runtime.LocalPlayer }; // SimWorld.Stealth, SimWorld.Teleport
            _view.AddChild(stealth);
            stealth.Attach(_view);
        }
        // Units flown in from the home base (stand-in; delivered before the script's first tick).
        if (Runtime.Delivered.Count > 0)
            _panel.AddMessage(ConsoleLine(Runtime.Hero != 0
                ? UiText.F("Transporter von der Basis gelandet: {0}, darunter der Held.", Units(Runtime.Delivered.Count))
                : UiText.F("Transporter von der Basis gelandet: {0}.", Units(Runtime.Delivered.Count))));
        // Base worlds opened as campaign missions have no goals: let the player leave them (as the original did).
        if (_campaign?.Mission?.Mission.IsBase == true)
        {
            Runtime.AllowEndMission();
            GD.Print($"Mission {Runtime.LevelId}: base world opened as a campaign mission; the end-mission button is available.");
        }

        _onTick = _ =>
        {
            _statistics?.Observe();
            if (_forcedEnd is { } forced && !Runtime.Ended && Runtime.MissionTime >= forced.Tick)
            {
                GD.Print($"Mission {Runtime.LevelId}: forced {(forced.Won ? "win" : "defeat")} (--mission-end).");
                Runtime.ForceEnd(forced.Won, "--mission-end");
            }

            Runtime.Tick();
            for (var i = 0; i < _delayedCamera.Count; i++)
            {
                if (_delayedCamera[i].DueTick > Runtime.MissionTime)
                    continue;
                Apply(_delayedCamera[i].Request);
                _delayedCamera.RemoveAt(i--);
            }
        };
        _view.TickEvents += _onTick;
    }

    public override void _ExitTree()
    {
        if (_onTick != null)
            _view.TickEvents -= _onTick;
    }

    /// <summary>Debug: <c>--mission-camera=off</c> keeps the camera where <c>--camera=X,Z,DIST</c> put it (hidden captures).</summary>
    private static readonly bool ScriptCameraOff = OS.GetCmdlineUserArgs().Contains("--mission-camera=off");

    private void OnCamera(CameraRequest request)
    {
        if (ScriptCameraOff)
            return;
        if (IsPresented?.Invoke() == false)
        {
            if (request.Kind == CameraRequestKind.LookAt)
                HiddenLookAt?.Invoke(new Vector3(request.X + 0.5f, 0, request.Y + 0.5f));
            return;
        }

        if (request.Delay > 0)
            _delayedCamera.Add((Runtime.MissionTime + request.Delay, request));
        else
            Apply(request);
    }

    private void Apply(CameraRequest request)
    {
        if (request.Kind != CameraRequestKind.LookAt)
            return;
        if (IsPresented?.Invoke() == false)
        {
            HiddenLookAt?.Invoke(new Vector3(request.X + 0.5f, 0, request.Y + 0.5f));
            return;
        }

        _camera.LookAtPoint(new Vector3(request.X + 0.5f, 0, request.Y + 0.5f), null, instant: false);
        // LookAt's tunnel argument picks the layer shown.
        LayerView.Active?.RequestLayer(request.Layer);
    }

    private void OnMissionEnded(MissionOutcome outcome)
    {
        if (Background)
        {
            GD.Print($"Mission {Runtime.LevelId} (background world) ended: {(outcome.Won ? "won" : "lost")} ({outcome.Reason}).");
            return;
        }

        _panel.ShowOutcome(outcome);
        GD.Print($"Mission {Runtime.LevelId} ended: {(outcome.Won ? "won" : "lost")} ({outcome.Reason}) at tick {outcome.Tick}.");

        // Direct starts keep the banner only (unless a debug end was requested); menu launches get a debriefing.
        if (GameLaunch.Current == null && _forcedEnd == null)
            return;
        var info = BuildDebriefing(outcome);
        GetTree().CreateTimer(2.5, processAlways: true).Timeout += () => ShowDebriefing(info);
    }

    /// <summary>Collects the debriefing; a won campaign mission goes into the campaign right away (a defeat waits for the player).</summary>
    private DebriefingInfo BuildDebriefing(MissionOutcome outcome)
    {
        var campaign = _campaign is { IsCampaignMission: true, Report: null } ? _campaign : null;
        var result = campaign != null ? CampaignMissionOutcome.From(Runtime, _statistics, outcome.Won) : null;
        var info = new DebriefingInfo
        {
            Won = outcome.Won, LevelId = Runtime.LevelId, Reason = outcome.Reason, Goals = Runtime.Goals, Statistics = _statistics,
            Ticks = Runtime.MissionTime, MoneySentToBase = Runtime.MoneySentToBase(Runtime.LocalPlayer),
            // A campaign mission played again after its result was committed (pause menu restart) counts as free play.
            Context = campaign ?? (_campaign?.IsFreePlay == true ? _campaign : null), Outcome = result,
        };
        if (campaign != null && result is { Won: true })
            info.Report = CampaignSession.Complete(campaign, result);
        return info;
    }

    private void ShowDebriefing(DebriefingInfo info)
    {
        if (_debriefingShown || !IsInsideTree())
            return;
        // Let a mission video finish first.
        if (GetTree().Root.GetNodeOrNull("CutsceneSequence") != null)
        {
            GetTree().CreateTimer(0.5, processAlways: true).Timeout += () => ShowDebriefing(info);
            return;
        }

        _debriefingShown = true;
        _panel.HideOutcome();
        _panel.SkipBriefings(); // an open briefing would show through the debriefing panel
        GetParent().AddChild(new DebriefingScreen { Name = "Debriefing", Info = info });
    }

    /// <summary>
    /// The original's question when the player ends a mission (Earth2150.exe 0x4900C0): "Mission beenden?", and in a
    /// campaign mission whose transport bases hold collected credits, whether the area is secured (no hostile unit or
    /// building left: they go to the main base with the end of the mission) or not (they stay behind).
    /// </summary>
    private string EndMissionQuestion()
    {
        if (Runtime.Link is { HasMission: true } link && link.MissionLeftovers(Runtime.LocalPlayer) is { Credits: > 0 } left)
        {
            var text = left.Secured
                ? MenuText.T("translateEndMissionQuestionGoodResources", "Das Einsatzgebiet ist gesichert: {0} CR gehen zur Hauptbasis.\n\nMission beenden?", stripColon: false, raw: true)
                : MenuText.T("translateEndMissionQuestionResourcesNotSecure", "Das Einsatzgebiet ist nicht gesichert: {0} CR bleiben zurück.\n\nMission trotzdem beenden?", stripColon: false, raw: true);
            var amount = UiText.Number(left.Credits);
            return text.Replace("%d", amount).Replace("{0}", amount).Trim();
        }

        return MenuText.T("translateEndMissionQuestion", "Mission beenden?", stripColon: false);
    }

    /// <summary>--mission-end=won|lost[@SECONDS] (default 1 s of mission time).</summary>
    private static (bool Won, int Tick)? ForcedEndArgument()
    {
        var arg = OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--mission-end=", StringComparison.Ordinal));
        if (arg == null)
            return null;
        var value = arg["--mission-end=".Length..];
        var at = value.IndexOf('@');
        var seconds = at >= 0 && double.TryParse(value[(at + 1)..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 1;
        var won = !(at >= 0 ? value[..at] : value).Equals("lost", StringComparison.OrdinalIgnoreCase);
        return (won, (int)(seconds * SimWorld.TicksPerSecond));
    }

    private void OnPresentation(PresentationRequest request)
    {
        // Weather of a world that is shown only part of the time is kept for when it is shown (ReplayWeather).
        if (request.Kind is "Rain" or "Snow" or "Storm" or "Wind")
        {
            _weather.Add(request);
            if (IsPresented?.Invoke() == false)
                return;
        }
        else if (request.Kind == "Lighting" && IsPresented?.Invoke() == false)
            return;

        // Weather (Rain, Snow, Storm, Wind, Lighting) and SetTime go to the day/night and weather presentation.
        if (Atmosphere.EnvironmentController.Instance?.OnMissionRequest(request) == true)
            return;
        // Mission videos (e.g. CS111 after a victory) play over the paused game when converted.
        if (request.Kind == "ShowVideo" && request.Text is { Length: > 0 } clip)
        {
            GD.Print($"Mission request ShowVideo {clip}");
            if (Persistence.GameSession.FastForwarding)
                return; // a save being loaded replays the mission up to where it was saved: its videos were seen
            CutsceneSequence.Play(this, [clip], () => { }, pauseGame: true);
            return;
        }

        switch (request.Kind)
        {
            case "CreateArtefact":
                return; // shown by the ArtefactPresenter from the simulation's artefacts
            case "ArtefactTaken" when request.Args.Count >= 4:
                if (request.Args[3] == Runtime.LocalPlayer)
                    _panel.AddMessage(ConsoleLine(UiText.L("Artefakt gefunden.")));
                return;
            case "HeroReturnHint":
                _panel.AddMessage(ConsoleLine(UiText.L("Bringen Sie den Helden zur Landezone: Dort wird er zur Hauptbasis geflogen.")));
                return;
            case "UnitToBase":
                _panel.AddMessage(ConsoleLine(UiText.L("Der Held wurde zur Basis geflogen.")));
                return;
            case "EndGame":
                GD.Print($"Mission request {request.Kind} {request.Text} [{string.Join(", ", request.Args)}]");
                return;
        }
    }

    /// <summary>
    /// Hands the script's weather that is still going on to the weather presentation again (the world is shown again
    /// after another world was: the environment was attached to that one). Up, hold and fade times are shortened by
    /// the time that has passed.
    /// </summary>
    public void ReplayWeather()
    {
        var now = Runtime.MissionTime;
        _weather.RemoveAll(r => r.Tick + Duration(r) < now);
        foreach (var request in _weather)
        {
            var a = request.Args.ToArray();
            var first = request.Kind == "Wind" ? 0 : 3; // up, hold, fade
            if (a.Length < first + 3)
                continue;
            var elapsed = now - request.Tick;
            for (var i = first; i < first + 3 && elapsed > 0; i++)
            {
                var used = Math.Min(a[i], elapsed);
                a[i] -= used;
                elapsed -= used;
            }

            Atmosphere.EnvironmentController.Instance?.OnMissionRequest(request with { Tick = now, Args = a });
        }
    }

    private static int Duration(PresentationRequest r)
    {
        var first = r.Kind == "Wind" ? 0 : 3;
        return r.Args.Count >= first + 3 ? r.Args[first] + r.Args[first + 1] + r.Args[first + 2] : 0;
    }

    private static string Units(int count) => UiText.P("{0} Einheit", "{0} Einheiten", count);

    private MissionMessage ConsoleLine(string text) => new(Runtime.MissionTime, MessageKind.Console, "", text, null, null);
}
