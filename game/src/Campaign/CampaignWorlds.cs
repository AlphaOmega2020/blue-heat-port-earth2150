using System.Diagnostics;
using Earth2150.Audio;
using Earth2150.Camera;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Mission;
using Earth2150.Mission.Campaigns;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Campaigns;

/// <summary>
/// The two worlds of a campaign mission (docs/ROADMAP.md, "Two-world campaign"): the mission area as Main set it up, and
/// the faction's home base level as a second world with its base script and its own scene stack (terrain, scenery,
/// units, effects, fog of war, minimap, command HUD, mission panel) under the node <c>BaseWorld</c>.
/// <list type="bullet">
/// <item>Both worlds step together: the mission's <see cref="SimulationView"/> is the clock; at the end of each of its
/// ticks (<see cref="SimulationView.Stepped"/>) the base world steps with its script, then the
/// <see cref="CampaignWorldLink"/> (shared research and its permissions). The carried base's world goes on counting its own
/// ticks from where it was left (<see cref="CampaignWorldLink.BaseTickAtStart"/>). The world not shown steps without
/// presentation.</item>
/// <item>The player switches with the "Basis / Einsatzgebiet" bar under the HUD's Earth (<see cref="WorldSwitchBar"/>), the
/// world map ("Zur Hauptbasis" / "Zum Einsatzgebiet") or the key <see cref="KeyActions.SwitchWorld"/>; the key that jumps
/// to the last alerts (<see cref="KeyActions.JumpToAlert"/>) also switches, to the world and layer of the alert. The switch dips
/// to black, keeps each world's camera, re-attaches the day/night and weather to the world shown and replays its
/// scripted weather.</item>
/// <item>Attacks and losses in the world not shown reach the player as an advisor line and a clickable alert.</item>
/// <item>Saves and replays: the base world's commands are recorded with world tag 1 (<see cref="LinkedWorldIndex"/>),
/// and the mission world's state hash covers the base world (Persistence.GameSession).</item>
/// </list>
/// Only campaign missions started from the base's globe (or the campaign page, or loaded from their saves) get a base
/// world; skirmish, network games, direct <c>--level</c> starts and base worlds opened as missions keep one world.
/// Between missions the base runs on its own as the main scene's world (CampaignWorlds.Home.cs). Debug:
/// <c>--base-world=off</c> keeps one world; <c>--world-switch=base@S</c> switches to the base after S seconds of game time
/// (and <c>,mission@S2</c> back), for hidden captures.
/// </summary>
public partial class CampaignWorlds : Node
{
    /// <summary>World tag of the base world's commands in the command log (the mission world is 0).</summary>
    public const int LinkedWorldIndex = 1;

    private const float DipOutSeconds = 0.14f, DipInSeconds = 0.26f;
    private const int PerfIntervalTicks = 60 * SimWorld.TicksPerSecond;
    private const int AlertCooldownTicks = 20 * SimWorld.TicksPerSecond;

    private static readonly string[] MissionHudItems = ["GameHud", "Minimap", "ResourceBar", "MissionPanel", MissionPanel.FieldName, "GameOver"];
    private static readonly string[] MissionProcessNodes = ["Combat", "LayerView", "TunnelOrders", "Voices", "Simulation/FogOfWar"];

    private Node _host = null!;
    private RtsCamera _camera = null!;
    private CanvasLayer _hudLayer = null!;
    private SimulationView _missionView = null!;
    private MissionBridge? _missionBridge;
    private TerrainGrid _missionGrid = null!;
    private TerrainRenderer? _missionTerrain;
    private Func<float, float, float>? _missionSampler;
    private Rect2 _missionBounds;

    private Node3D _baseRoot = null!;
    private CanvasLayer _baseHud = null!, _baseSelectionLayer = null!;
    private SimulationView _baseView = null!;
    private TerrainRenderer _baseTerrain = null!;
    private TerrainGrid _baseGrid = null!;
    private Minimap _baseMinimap = null!;
    private GameHud _baseGameHud = null!;
    private MissionBridge _baseBridge = null!;
    /// <summary>The layer switches (surface / tunnels) of the base and of the mission, or null without tunnels.</summary>
    private LayerView? _baseLayers, _missionLayers;

    private readonly Dictionary<Node, (bool Visible, ProcessModeEnum Mode)> _hidden = [];
    private (Vector3 Focus, float Distance, float Yaw, float Tilt)? _missionCameraView, _baseCameraView;
    private WorldSwitchBar? _bar;
    private ColorRect _dip = null!;
    private float _dipTime = -1f;
    private bool _target;
    private Vector3? _lookAtAfterSwitch;
    private int? _layerAfterSwitch;
    /// <summary>The places of the last alerts in either world (Space goes through them); the mission's presenter's list once the base is built.</summary>
    private AlertPlaces _alerts = new();
    private int _lastAlertTick = int.MinValue / 2, _lastAlertTickMission = int.MinValue / 2;
    private ParFaction _faction;
    private readonly List<(bool Base, int Tick)> _scriptedSwitches = [];
    /// <summary>The time of day when the base was left last (the campaign's day goes on from there), or null.</summary>
    private double? _startHour;

    /// <summary>The time of day now (hours), for the base carried to the next game of the campaign; null without a day/night.</summary>
    private static double? DayHourNow() => Atmosphere.EnvironmentController.Instance is { } environment ? environment.Hour : null;

    // ---- performance (ms per tick for both worlds)
    private TimeSpan _baseTime, _linkTime;
    private long _baseTicks;
    private TimeSpan _missionStepAtLast, _baseStepAtLast, _baseTimeAtLast;
    private long _missionCountAtLast, _baseCountAtLast;

    public CampaignWorldLink Link { get; private set; } = null!;
    /// <summary>The mission area's world, or null while the base runs on its own between missions (<see cref="HasMission"/>).</summary>
    public SimWorld? MissionWorld => Link.Mission;
    public SimWorld BaseWorld => Link.Base;
    public SimulationView MissionView => _missionView;
    public SimulationView BaseView => _baseView;
    /// <summary>The base world's command HUD (the mission's is Main's <c>Hud/GameHud</c>).</summary>
    public GameHud BaseHud => _baseGameHud;

    /// <summary>The base's own voices next to a mission (null between missions: the level's are the base's then).</summary>
    public VoicePresenter? BaseVoices { get; private set; }
    /// <summary>The base world's surface / underground switch (null without tunnels).</summary>
    public LayerView? BaseLayers => _baseLayers;
    public int LocalPlayer => Link.LocalPlayer;
    public string MissionName { get; private set; } = "";
    /// <summary>Level id of the home base (e.g. <c>!baseED</c>).</summary>
    public string BaseLevelId => Link.BaseLevel;
    public string BaseName { get; private set; } = "";

    /// <summary>Whether the home base is shown (else the mission area).</summary>
    public bool BaseShown { get; private set; }

    /// <summary>A switch is under way: the world shown is about to change, or the camera to jump in the dark (a switch turned
    /// back). A new place to look at belongs to the switch then (<see cref="SwitchTo"/>).</summary>
    public bool Switching => HasMission && (BaseShown != _target || _lookAtAfterSwitch != null);

    /// <summary>The world shown changed (true: the base).</summary>
    public event Action<bool>? Switched;

    /// <summary>The world shown, its selection and its script world number (0 the mission, 1-3 the base).</summary>
    public SimWorld ShownWorld => BaseShown || MissionWorld == null ? BaseWorld : MissionWorld;
    public SelectionController? ShownSelection => BaseShown ? _baseSelection : _host.GetNodeOrNull<SelectionController>("SelectionLayer/Selection");
    public int ShownWorldNumber => BaseShown ? Link.BaseWorldNumber : CampaignWorldLink.MissionWorldNumber;
    public int OtherWorldNumber => BaseShown ? CampaignWorldLink.MissionWorldNumber : Link.BaseWorldNumber;

    /// <summary>Credits the campaign has to launch to orbit (the base script's goal), 0 if unknown.</summary>
    public int EvacuationTarget { get; private set; }

    private SelectionController _baseSelection = null!;

    private static readonly NodePath GameHudPath = "GameHud";

    /// <summary>The command HUD of the world shown (toasts go there). Read every frame.</summary>
    public GameHud? ShownHud => BaseShown ? _baseGameHud : _hudLayer.GetNodeOrNull<GameHud>(GameHudPath);

    /// <summary>
    /// Starts the home base world next to the campaign mission Main just loaded, if this launch is one (see the class
    /// summary). Call after the mission bridge and before the game session, so the session's start hash covers both
    /// worlds. Returns null for a single world.
    /// </summary>
    public static CampaignWorlds? Attach(Node host, LoadedLevel level, RtsCamera camera, CanvasLayer hudLayer, int localPlayer)
    {
        // The campaign between missions: the home base on its own (prepared by Main before the level was drawn).
        if (_preparedHome != null)
            return AttachHome(host, level, camera, hudLayer, localPlayer);
        if (!WillRun(GameLaunch.Current, level.Id) || CampaignSession.ContextFor(GameLaunch.Current, level.Id) is not
                { Runtime: { } campaign, Mission: { } mission } context || campaign.State.HomeBase is not { } home)
            return null;
        if (host.GetNodeOrNull<SimulationView>("Simulation") is not { } missionView)
            return null;

        var worldNumber = campaign.State.ActiveWorld is >= 1 and <= 3 ? campaign.State.ActiveWorld : campaign.State.Race;
        var clock = Stopwatch.StartNew();
        var worlds = new CampaignWorlds
        {
            Name = "CampaignWorlds", _host = host, _camera = camera, _hudLayer = hudLayer, _missionView = missionView,
            _missionBridge = host.GetNodeOrNull<MissionBridge>("Mission"), _missionGrid = level.Terrain, _missionLayers = host.GetNodeOrNull<LayerView>("LayerView"),
            _missionTerrain = host.GetNodeOrNull<TerrainRenderer>("Terrain"), _missionSampler = camera.HeightSampler, _missionBounds = camera.Bounds,
            _faction = context.Faction, MissionName = WorldMap.NameOf(level.Id), BaseName = WorldMap.NameOf(home.Level),
        };
        try
        {
            worlds.BuildBase(home.Level, worldNumber, level, localPlayer, context, campaign, mission);
        }
        catch (Exception e)
        {
            GD.PushError($"Campaign worlds: the home base {home.Level} could not be started ({e.GetType().Name}: {e.Message}); the mission runs alone.");
            worlds._baseRoot?.QueueFree();
            level.World.LinkedHash = null;
            // CampaignWorldLink.Create may have shared the player's research with the base already: the mission runs its own
            // again, or it would wait forever for a shared tick that only the link runs.
            level.World.UnshareResearch(localPlayer);
            if (worlds._missionBridge != null)
                worlds._missionBridge.IsPresented = null;
            return null;
        }

        host.AddChild(worlds);
        // The transporters at the mission's landing zones (the base's are set up with its scene).
        host.AddChild(new TransporterPresenter
        {
            Name = "Transporters", Link = worlds.Link, World = level.World, WorldNumber = CampaignWorldLink.MissionWorldNumber, View = missionView,
            Animator = host.GetNodeOrNull<PartAnimator>("PartAnimator"), LocalPlayer = localPlayer,
        });
        GD.Print($"Campaign worlds: {worlds.MissionName} and {worlds.BaseName} run side by side (base world set up in {clock.ElapsedMilliseconds} ms, " +
                 $"{worlds.BaseWorld.Units.Count} entities in the base).");
        return worlds;
    }

    /// <summary>
    /// Whether a launch of <paramref name="levelId"/> gets the home base as a second world: a campaign mission started from
    /// the campaign page (or loaded from its save) whose campaign has a home base, not a base world itself, not a network
    /// game, and not <c>--base-world=off</c>. The mission runtime then leaves out the home-base stand-ins.
    /// </summary>
    public static bool WillRun(GameLaunch? launch, string levelId) =>
        !Net.NetGame.Active && !OS.GetCmdlineUserArgs().Contains("--base-world=off") &&
        CampaignSession.ContextFor(launch, levelId) is { IsCampaignMission: true, Runtime: { } campaign, Mission: { } mission } &&
        !mission.Mission.IsBase && campaign.State.HomeBase is { Level.Length: > 0 } home &&
        !string.Equals(home.Level, levelId, StringComparison.OrdinalIgnoreCase);

    private void BuildBase(string baseLevel, int worldNumber, LoadedLevel missionLevel, int localPlayer, CampaignLaunchContext context,
        CampaignRuntime campaign, CampaignMissionLaunch mission)
    {
        _baseRoot = new Node3D { Name = "BaseWorld", Visible = false };
        _host.AddChild(_baseRoot);
        var statics = new Node3D { Name = "Objects" };
        _baseRoot.AddChild(statics);
        var underground = new Node3D { Name = "UndergroundObjects", Visible = false };
        _baseRoot.AddChild(underground);
        var level = LevelLoader.Load(baseLevel, statics, undergroundRoot: underground);
        level.World.OriginalUnitLimit = missionLevel.World.OriginalUnitLimit; // one launch setting for both worlds of the game
        var animator = _host.GetNodeOrNull<PartAnimator>("PartAnimator");
        animator?.Register(statics);
        animator?.Register(underground);

        _baseGrid = level.Terrain;

        // The worlds and the base script (continued from the last mission when there was one), before the base is drawn:
        // a carried base brings the ground its player changed.
        Link = CampaignWorldLink.Create(new CampaignWorldSetup
        {
            Mission = missionLevel.World, MissionRuntime = _missionBridge?.Runtime,
            Base = level.World, BaseMission = level.Mission, BaseLevel = baseLevel, BaseWorldNumber = worldNumber,
            Files = GameAssets.RequireFiles(), Catalog = MissionBridge.Catalog, Rules = GameAssets.Rules, Log = message => GD.Print(message),
            Campaign = context.CampaignName, LocalPlayer = localPlayer, Difficulty = context.Difficulty, CarryOver = mission.CarryOver,
            State = campaign.State.BaseWorld,
            FlightDistance = mission.Mission.Distances.ElementAtOrDefault(worldNumber - 1) is > 0 and var distance ? distance : 60,
            TransportMode = TransportModeFor(context),
        });
        Link.DayHour = DayHourNow;
        _startHour = campaign.State.BaseWorld?.Hour;
        CarryGround(level);

        _baseTerrain = new TerrainRenderer { Name = "Terrain", Lava = level.Mission.Mode == 2 };
        _baseRoot.AddChild(_baseTerrain);
        _baseTerrain.Build(level.Terrain);
        if (!Outskirts.Enabled || Outskirts.Attach(_baseTerrain, level.Terrain, baseLevel, statics) == null)
            AddVoid(_baseRoot, level.Terrain);

        _baseView = new SimulationView
        {
            Name = "Simulation", Animator = animator, HeightSampler = _baseTerrain.SampleHeight, WaterSampler = _baseTerrain.SampleWater,
            LocalPlayer = localPlayer, Leader = _missionView, Presenting = false,
        };
        _baseRoot.AddChild(_baseView);
        _baseView.Initialize(level.World);
        var combat = new CombatPresenter { Name = "Combat" };
        _baseRoot.AddChild(combat);
        combat.Attach(_baseView);
        // Its own pools: without a reserve the first fight in the base would build its effects while the shots fly.
        combat.WarmUpWorld(level.World, level.CameraStart, _baseTerrain.SampleHeight);
        var super = new SuperWeaponPresenter { Name = "SuperWeapons" };
        _baseRoot.AddChild(super);
        super.Attach(_baseView); // super weapons and the weather's strikes in the home base (SimWorld.SuperWeapons)
        _baseRoot.AddChild(new TransporterPresenter
        {
            Name = "Transporters", Link = Link, World = level.World, WorldNumber = worldNumber, View = _baseView, Animator = animator, LocalPlayer = localPlayer,
        });

        Vector3? PickGround(Vector2 screen) => _baseLayers is { } layers
            ? layers.PickGround(_camera.Camera.ProjectRayOrigin(screen), _camera.Camera.ProjectRayNormal(screen))
            : _baseTerrain.RayIntersect(_camera.Camera.ProjectRayOrigin(screen), _camera.Camera.ProjectRayNormal(screen));
        _baseSelectionLayer = new CanvasLayer { Name = "SelectionLayer", Layer = 0, Visible = false };
        _baseRoot.AddChild(_baseSelectionLayer);
        var selection = new SelectionController { Name = "Selection", View = _baseView, Camera = _camera, Player = localPlayer, GroundPicker = PickGround };
        _baseSelectionLayer.AddChild(selection);
        _baseSelection = selection;
        EvacuationTarget = campaign.State.HomeBase?.EvacuationTarget ?? 0;

        _baseHud = new CanvasLayer { Name = "Hud", Layer = 2, Visible = false };
        _baseRoot.AddChild(_baseHud);
        _baseMinimap = new Minimap { Name = "Minimap", Camera = _camera, Simulation = _baseView, GroundPicker = PickGround, OrderMove = selection.OrderMoveToCell };
        _baseHud.AddChild(_baseMinimap);
        _baseMinimap.SetAnchorsPreset(Control.LayoutPreset.BottomRight);
        _baseMinimap.SetTerrain(level.Terrain);
        _baseHud.AddChild(new ResourceBar
        {
            Name = "ResourceBar", World = level.World, Player = localPlayer, Instruments = _hudLayer,
        });
        _baseGameHud = new GameHud
        {
            Name = "GameHud", World = level.World, View = _baseView, Selection = selection, Camera = _camera, Player = localPlayer,
            Minimap = _baseMinimap, Terrain = level.Terrain, PickGround = PickGround,
        };
        _baseHud.AddChild(_baseGameHud);
        // One list of alert places for both worlds (Space): the mission's presenter has it.
        _alerts = _host.GetNodeOrNull<VoicePresenter>("Voices")?.Alerts ?? new AlertPlaces();
        BaseVoices = new VoicePresenter
        {
            Name = "Voices", View = _baseView, Selection = selection, Hud = _baseGameHud, Camera = _camera, Player = localPlayer, Alerts = _alerts,
        };
        _baseRoot.AddChild(BaseVoices);
        // The base's tunnels and its surface / underground switch (U, the minimap's tunnel button), active while it is shown.
        if (level.Tunnels is { } tunnels)
            _baseLayers = LayerView.Attach(_baseRoot, tunnels, _baseTerrain, statics, underground, _baseView, _camera, _baseMinimap, selection, localPlayer, standby: true);

        _baseBridge = MissionBridge.AttachRuntime(_baseRoot, _baseView, Link.BaseRuntime, _camera, _baseHud);
        _baseBridge.IsPresented = () => BaseShown;
        _baseBridge.HiddenLookAt = at => _baseCameraView = (at, _baseCameraView?.Distance ?? 28f, _baseCameraView?.Yaw ?? 0f, _baseCameraView?.Tilt ?? 0f);
        if (_missionBridge != null)
        {
            _missionBridge.IsPresented = () => !BaseShown;
            _missionBridge.HiddenLookAt = at => _missionCameraView = (at, _missionCameraView?.Distance ?? 28f, _missionCameraView?.Yaw ?? 0f, _missionCameraView?.Tilt ?? 0f);
        }

        _baseCameraView ??= (level.CameraStart, 28f, 0f, 0f);
        // Hidden until switched to: no processing (the mission's clock steps the base world).
        _baseRoot.ProcessMode = ProcessModeEnum.Disabled;
    }

    public override void _Ready()
    {
        Current = this;
        // The campaign's day goes on: this game starts at the hour its last game left the base (presentation).
        Atmosphere.EnvironmentController.Instance?.ContinueDay(_startHour);
        if (!HasMission)
        {
            ReadyHome();
        }
        else
        {
            _missionView.Stepped += OnMissionStepped;
            _missionView.BackgroundTickEvents += OnMissionBackground;
            _baseView.BackgroundTickEvents += OnBaseBackground;
            Link.BaseRuntime.MessageAdded += OnBaseMessage;
            if (_missionBridge != null)
                _missionBridge.Runtime.MessageAdded += OnMissionMessage;
        }

        var dipLayer = new CanvasLayer { Name = "WorldDip", Layer = 40 };
        AddChild(dipLayer);
        _dip = new ColorRect { Color = new Color(0, 0, 0, 0), MouseFilter = Control.MouseFilterEnum.Ignore };
        _dip.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        dipLayer.AddChild(_dip);

        _bar = new WorldSwitchBar { Name = "WorldSwitch", Worlds = this };
        _hudLayer.AddChild(_bar);
        GameHud.KeepAbove(_bar); // the mission's windows lie over it; the base's do anyway, its layer comes later in the tree
        ParseScriptedSwitches();
    }

    public override void _ExitTree()
    {
        if (Current == this)
            Current = null;
        if (!HasMission)
        {
            ExitHome();
            return;
        }

        _missionView.Stepped -= OnMissionStepped;
        _missionView.BackgroundTickEvents -= OnMissionBackground;
        _baseView.BackgroundTickEvents -= OnBaseBackground;
        Link.BaseRuntime.MessageAdded -= OnBaseMessage;
        if (_missionBridge != null)
            _missionBridge.Runtime.MessageAdded -= OnMissionMessage;
        PrintPerf("end");
    }

    // ------------------------------------------------------------------------------------------------ ticks

    /// <summary>
    /// The end of each mission tick: the clock a mission script set is shared first, so the base ends its step on it; then the base
    /// world's tick (its script runs in its tick hooks), then the link.
    /// </summary>
    private void OnMissionStepped(bool headless)
    {
        var start = Stopwatch.GetTimestamp();
        Link.ShareClockNow();
        _baseView.StepLinked(headless);
        var linkStart = Stopwatch.GetTimestamp();
        Link.Tick();
        _linkTime += Stopwatch.GetElapsedTime(linkStart);
        _baseTime += Stopwatch.GetElapsedTime(start);
        _baseTicks++;
        if (headless)
            return;
        ReportTransport(MissionWorld!.Events, aboutBase: false);
        ReportTransport(BaseWorld.Events, aboutBase: true);
        if (Link.Ticks % PerfIntervalTicks == 0)
            PrintPerf("running");
    }

    /// <summary>Transporters, shipments and launches as HUD lines (and the evacuation news every few launches).</summary>
    private void ReportTransport(IReadOnlyList<SimEvent> events, bool aboutBase)
    {
        var where = aboutBase ? UiText.L("Hauptbasis") : UiText.L("Einsatzgebiet");
        int boarded = 0, entered = 0;
        foreach (var e in events)
        {
            switch (e)
            {
                case UnitBoarded b when b.Owner == LocalPlayer:
                    boarded++;
                    break;
                case UnitsLanded landed when landed.Owner == LocalPlayer:
                {
                    var text = UiText.F("Transporter gelandet ({0}): {1}", where, UiText.P("{0} Einheit", "{0} Einheiten", landed.UnitIds.Count));
                    ShownHud?.Toast(text, HudStyle.Good);
                    var at = (aboutBase ? _baseView : _missionView).ViewOf(landed.UnitIds[0]) is { } view ? view.GlobalPosition : (Vector3?)null;
                    if (aboutBase != BaseShown)
                        _bar?.ShowAlert(text, aboutBase, at);
                    HudMessageLog.Record(HistoryKind.Note, text, WorldOf(aboutBase), at, HistoryTone.Good);
                    GD.Print($"Campaign worlds: {text} at tick {Link.Ticks}.");
                    break;
                }
                case ResourcesReceived received when received.Owner == LocalPlayer:
                    ShownHud?.Toast(UiText.F("Raumhafen: +{0} CR aus dem Einsatzgebiet", HudStyle.Number(received.Amount)), HudStyle.Credits);
                    break;
                case ResourcesShipped shipped when shipped.Owner == LocalPlayer && !BaseShown:
                    ShownHud?.Toast(UiText.F("Transportbasis: {0} CR zur Hauptbasis unterwegs", HudStyle.Number(shipped.Amount)), HudStyle.Credits);
                    break;
                case ShuttleLaunched launch when launch.Owner == LocalPlayer:
                    OnLaunch(launch);
                    break;
                default:
                    ReportTransporter(e, aboutBase, ref entered); // the original model's transporter (CampaignWorlds.Transport.cs)
                    break;
            }
        }

        if (entered > 0)
            ShownHud?.Toast(UiText.F("An Bord des Transporters ({0}): {1}", where, UiText.P("{0} Einheit", "{0} Einheiten", entered)), HudStyle.Accent);
        if (boarded > 0)
        {
            var text = UiText.F("An Bord des Transporters ({0}): {1} → {2}", where, UiText.P("{0} Einheit", "{0} Einheiten", boarded),
                aboutBase ? MissionName : BaseName);
            ShownHud?.Toast(text, HudStyle.Accent);
            GD.Print($"Campaign worlds: {text} at tick {Link.Ticks}.");
        }
    }

    private void OnLaunch(ShuttleLaunched launch)
    {
        var target = EvacuationTarget > 0 ? $" / {HudStyle.Number(EvacuationTarget)}" : "";
        ShownHud?.Toast(UiText.F("Raumhafen: Start {0}, {1} CR in den Orbit ({2}{3})", launch.Launches, HudStyle.Number(launch.Amount),
            HudStyle.Number((int)Link.MoneySentToOrbit), target), HudStyle.Good);
        GD.Print($"Campaign worlds: shuttle {launch.Launches} launched {launch.Amount} CR (orbit {Link.MoneySentToOrbit}) at tick {Link.Ticks}.");
        // The evacuation news (CS101-105, CS201-205, CS301-305): one clip every few launches, as the shuttles' rules say.
        var every = GameAssets.Rules.Entities.FirstOrDefault(e => e.Model is EarthTool.PAR.Models.ResourceTransporter { ResourceVehicleType: not EarthTool.PAR.Enums.ResourceVehicleType.BaseResourceTransporter } &&
                                                                  e.Faction == _faction)?.Model is EarthTool.PAR.Models.ResourceTransporter shuttle ? shuttle.ShowVideoPerTransportersCount : 0;
        if (every <= 0 || launch.Launches % every != 0 || launch.Launches / every is not (>= 1 and <= 5) || Persistence.GameSession.FastForwarding)
            return;
        var clip = $"CS{(int)_faction switch { 1 => 1, 3 => 3, _ => 2 }}0{launch.Launches / every}";
        GD.Print($"Campaign worlds: evacuation news {clip}.");
        CutsceneSequence.Play(this, [clip], () => { }, pauseGame: true);
    }

    private void PrintPerf(string when)
    {
        if (MissionWorld == null)
            return;
        long missionTicks = _missionView.StepCount - _missionCountAtLast, baseTicks = _baseView.StepCount - _baseCountAtLast;
        if (missionTicks <= 0 || baseTicks <= 0)
            return;
        var mission = (_missionView.StepTime - _missionStepAtLast).TotalMilliseconds / missionTicks;
        var baseSim = (_baseView.StepTime - _baseStepAtLast).TotalMilliseconds / baseTicks;
        var baseAll = (_baseTime - _baseTimeAtLast).TotalMilliseconds / baseTicks;
        GD.Print($"TWO WORLDS PERF ({when}, tick {Link.Ticks}, {(BaseShown ? "base" : "mission")} shown): mission world sim {mission:0.000} ms/tick, " +
                 $"base world {baseAll:0.000} ms/tick (sim {baseSim:0.000}, base script, hooks and link {baseAll - baseSim:0.000}); " +
                 $"over the game: base {_baseTime.TotalMilliseconds / Math.Max(_baseTicks, 1):0.000} ms/tick, link {_linkTime.TotalMilliseconds / Math.Max(_baseTicks, 1):0.0000} ms/tick, " +
                 $"{MissionWorld.Units.Count} + {BaseWorld.Units.Count} entities");
        _missionStepAtLast = _missionView.StepTime;
        _missionCountAtLast = _missionView.StepCount;
        _baseStepAtLast = _baseView.StepTime;
        _baseCountAtLast = _baseView.StepCount;
        _baseTimeAtLast = _baseTime;
    }

    // ------------------------------------------------------------------------------------------------ switching

    /// <summary>Shows the other world (without a mission: a hint where missions are chosen).</summary>
    public void Switch() => SwitchTo(!_target);

    /// <summary>Shows the base (true) or the mission area, with a short dip to black; <paramref name="lookAt"/> moves the
    /// camera there, on <paramref name="layer"/> when the world changes or a switch under way is turned back. Without a layer
    /// the layer stays as it is (a world that comes up is on its surface anyway: the world left goes back to it).</summary>
    public void SwitchTo(bool toBase, Vector3? lookAt = null, int? layer = null)
    {
        if (!HasMission)
        {
            if (!toBase)
                NoMissionHint();
            else if (lookAt is { } point)
                _camera.LookAtPoint(point, instant: false);
            return;
        }

        if (toBase == _target && _dipTime < 0)
        {
            if (lookAt is { } at && toBase == BaseShown)
                _camera.LookAtPoint(at, instant: false);
            return;
        }

        _lookAtAfterSwitch = lookAt;
        _layerAfterSwitch = layer;
        _target = toBase;
        if (_dipTime < 0)
            _dipTime = 0;
        else if (_dipTime > DipOutSeconds)
            _dipTime = DipOutSeconds * (1f - (_dipTime - DipOutSeconds) / DipInSeconds); // fading in: darken again
    }

    /// <summary>Switches at once, without the dip (tests, QA).</summary>
    public void SwitchNow(bool toBase)
    {
        if (!HasMission)
            return;
        _target = toBase;
        _dipTime = -1;
        _dip.Color = new Color(0, 0, 0, 0);
        _lookAtAfterSwitch = null; // the place of a switch that did not finish
        if (toBase != BaseShown)
            Apply(toBase);
    }

    private void Apply(bool toBase)
    {
        if (toBase == BaseShown)
            return;
        // Leaving: keep the camera of the world shown.
        if (BaseShown)
            _baseCameraView = _camera.SaveView();
        else
            _missionCameraView = _camera.SaveView();

        // The world left goes back to the surface (this also ends a dip under way, which would stay frozen over the other
        // world); the world shown takes over the layer switch (U, the minimap's tunnel button).
        LayerView.Active?.SetUnderground(false, instant: true);
        if (toBase)
        {
            HideMission();
            ShowBase(true);
            _baseLayers?.Activate();
            _camera.Bounds = new Rect2(0, 0, _baseGrid.CellsX, _baseGrid.CellsY);
            _camera.HeightSampler = _baseLayers?.HeightSampler ?? _baseTerrain.SampleSurface;
            if (_baseCameraView is { } view)
                _camera.RestoreView(view);
            Atmosphere.EnvironmentController.Instance?.Attach(_baseView, _camera, _baseGrid, _baseTerrain.SampleHeight);
            _baseBridge.ReplayWeather();
        }
        else
        {
            ShowBase(false);
            ShowMission();
            _missionLayers?.Activate();
            _camera.Bounds = _missionBounds;
            _camera.HeightSampler = _missionLayers?.HeightSampler ?? _missionSampler;
            if (_missionCameraView is { } view)
                _camera.RestoreView(view);
            if (_missionTerrain != null)
                Atmosphere.EnvironmentController.Instance?.Attach(_missionView, _camera, _missionGrid, _missionTerrain.SampleHeight);
            _missionBridge?.ReplayWeather();
        }

        BaseShown = toBase;
        LookAfterSwitch();
        _bar?.ClearAlert(toBase);
        _bar?.Refresh();
        GD.Print($"Campaign worlds: {(toBase ? BaseName : MissionName)} shown (tick {Link.Ticks}).");
        Switched?.Invoke(toBase);
    }

    /// <summary>
    /// Takes the camera to the place a switch asked for (<see cref="SwitchTo"/>), on its layer, at the ground height there
    /// (a place has none: the camera would rise to the ground during the fade-in). Does nothing when none is waiting.
    /// </summary>
    private void LookAfterSwitch()
    {
        if (_lookAtAfterSwitch is not { } at)
            return;
        // The layer first: the camera's ground follows it (none given: it stays).
        if (_layerAfterSwitch is { } layer)
            (BaseShown ? _baseLayers : _missionLayers)?.RequestLayer(layer, instant: true);
        if (_camera.HeightSampler is { } sampler)
            at.Y = sampler(at.X, at.Z);
        _camera.LookAtPoint(at, instant: true);
        _lookAtAfterSwitch = null;
    }

    private void ShowBase(bool shown)
    {
        _baseRoot.Visible = shown;
        _baseHud.Visible = shown;
        _baseSelectionLayer.Visible = shown;
        _baseRoot.ProcessMode = shown ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
        _baseView.Presenting = shown;
        if (shown)
            LayoutMinimap();
    }

    /// <summary>Hides the mission's scene (its 3D nodes, selection and HUD) and stops presenting it; it keeps stepping as the clock.</summary>
    private void HideMission()
    {
        _hidden.Clear();
        foreach (var child in _host.GetChildren())
        {
            if (child == _baseRoot || child == this || child == _camera || child is Atmosphere.EnvironmentController || child is PartAnimator)
                continue;
            if (child is Node3D node)
            {
                Remember(node, node.Visible);
                node.Visible = false;
            }
            else if (child is CanvasLayer { Name: var name } layer && name == "SelectionLayer")
            {
                Remember(layer, layer.Visible);
                layer.Visible = false;
                layer.ProcessMode = ProcessModeEnum.Disabled;
            }
        }

        foreach (var name in MissionHudItems)
        {
            if (_hudLayer.GetNodeOrNull<CanvasItem>(name) is not { } item)
                continue;
            Remember(item, item.Visible);
            item.Visible = false;
            item.ProcessMode = ProcessModeEnum.Disabled;
        }

        foreach (var path in MissionProcessNodes)
        {
            if (_host.GetNodeOrNull(path) is not { } node)
                continue;
            if (!_hidden.ContainsKey(node))
                Remember(node, node is Node3D n3 ? n3.Visible : node is CanvasItem c && c.Visible);
            node.ProcessMode = ProcessModeEnum.Disabled;
        }

        _missionView.Presenting = false;
    }

    private void Remember(Node node, bool visible) => _hidden.TryAdd(node, (visible, node.ProcessMode));

    private void ShowMission()
    {
        foreach (var (node, (visible, mode)) in _hidden)
        {
            if (!IsInstanceValid(node))
                continue;
            node.ProcessMode = mode;
            switch (node)
            {
                case Node3D n3:
                    n3.Visible = visible;
                    break;
                case CanvasItem item:
                    item.Visible = visible;
                    break;
                case CanvasLayer layer:
                    layer.Visible = visible;
                    break;
            }
        }

        _hidden.Clear();
        _missionView.Presenting = true;
    }

    /// <summary>The base minimap follows the screen height like Main's (280 px at 1080p).</summary>
    private void LayoutMinimap()
    {
        var size = Mathf.Round(280f * Mathf.Max(GetViewport().GetVisibleRect().Size.Y / 1080f, 0.75f));
        var margin = Mathf.Round(16f * size / 280f);
        _baseMinimap.OffsetLeft = -size - margin;
        _baseMinimap.OffsetTop = -size - margin;
        _baseMinimap.OffsetRight = -margin;
        _baseMinimap.OffsetBottom = -margin;
    }

    public override void _Process(double delta)
    {
        if (!HasMission)
        {
            ProcessHome();
            return;
        }

        if (BaseShown)
            LayoutMinimap();
        ProcessScriptedSwitches();
        if (_dipTime < 0)
            return;
        _dipTime += (float)delta;
        float darkness;
        if (_dipTime < DipOutSeconds)
        {
            darkness = _dipTime / DipOutSeconds;
        }
        else
        {
            if (BaseShown != _target)
                Apply(_target);
            else
                LookAfterSwitch(); // a switch turned back in the dark: the world shown stays, the camera goes to its place
            darkness = 1f - (_dipTime - DipOutSeconds) / DipInSeconds;
        }

        _dip.Color = new Color(0, 0, 0, Mathf.SmoothStep(0f, 1f, Mathf.Clamp(darkness, 0f, 1f)));
        if (_dipTime >= DipOutSeconds + DipInSeconds)
        {
            _dipTime = -1f;
            _dip.Color = new Color(0, 0, 0, 0);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput || @event is not InputEventKey { Pressed: true, Echo: false } key || !InputBindings.Is(KeyActions.SwitchWorld, key))
            return;
        Switch();
        GetViewport().SetInputAsHandled();
    }

    // ------------------------------------------------------------------------------------------------ alerts of the world not shown

    private void OnMissionBackground(IReadOnlyList<SimEvent> events) => OnBackground(events, aboutBase: false);

    private void OnBaseBackground(IReadOnlyList<SimEvent> events) => OnBackground(events, aboutBase: true);

    private void OnBackground(IReadOnlyList<SimEvent> events, bool aboutBase)
    {
        var world = aboutBase ? BaseWorld : MissionWorld!;
        var view = aboutBase ? _baseView : _missionView;
        foreach (var e in events)
        {
            switch (e)
            {
                case UnitDamaged damaged when world.Find(damaged.UnitId) is { } unit && unit.Owner == LocalPlayer &&
                                              world.Find(unit.LastAttackerId) is { } attacker && world.AreHostile(attacker.Owner, LocalPlayer):
                {
                    var spacePort = unit.IsStructure && HudCatalog.BuildingType(unit.TypeId) == "SpaceStation";
                    var where = aboutBase ? UiText.L("Hauptbasis") : UiText.L("Einsatzgebiet");
                    var text = spacePort ? UiText.L("Raumhafen wird angegriffen!")
                        : unit.IsStructure ? UiText.F("{0}: Basis wird angegriffen!", where) : UiText.F("{0}: Einheiten unter Beschuss!", where);
                    Alert(aboutBase, text, view, unit.Position, unit.Layer, spacePort ? AdvisorEvent.SpacePortUnderAttack : AdvisorEvent.BaseUnderAttack);
                    break;
                }
                case UnitDestroyed destroyed when destroyed.Owner == LocalPlayer:
                    Alert(aboutBase, UiText.F("{0}: {1} verloren", aboutBase ? UiText.L("Hauptbasis") : UiText.L("Einsatzgebiet"), HudCatalog.DisplayName(destroyed.TypeId)),
                        view, destroyed.At, destroyed.Layer, HudCatalog.BuildingType(destroyed.TypeId).Length > 0 ? AdvisorEvent.BuildingLost : AdvisorEvent.UnitLost);
                    break;
            }
        }
    }

    private void Alert(bool aboutBase, string text, SimulationView view, FixVec2 position, int layer, AdvisorEvent advisor)
    {
        var tick = Link.Ticks;
        ref var last = ref aboutBase ? ref _lastAlertTick : ref _lastAlertTickMission;
        if (tick - last < AlertCooldownTicks)
            return;
        last = tick;
        var at = view.ToWorld(position, layer, 0f);
        _alerts.Add(new AlertPlace(aboutBase, layer, position), _missionView.World.Tick, GameClock.TicksPerRealSecond);
        _bar?.ShowAlert(text, aboutBase, at, layer);
        HudMessageLog.Record(HistoryKind.Alert, text, WorldOf(aboutBase), at, HistoryTone.Bad);
        ShownHud?.Toast(aboutBase ? UiText.F("{0} (zur Hauptbasis: {1})", text, SwitchKeyText()) : UiText.F("{0} (zum Einsatzgebiet: {1})", text, SwitchKeyText()),
            HudStyle.Bad);
        if (VoicePresenter.AdvisorEnabled && VoiceCatalog.Default.AdvisorPack(_faction, advisor) is { } pack)
            AudioService.Instance?.PlayVoice(pack);
        GD.Print($"Campaign worlds alert ({(aboutBase ? "base" : "mission")}, tick {tick}): {text}");
    }

    private void OnBaseMessage(MissionMessage message)
    {
        if (!BaseShown && message.Kind is MessageKind.Briefing or MessageKind.MessageBox)
            _bar?.ShowAlert(UiText.L("Neue Nachricht in der Hauptbasis"), toBase: true, null);
    }

    private void OnMissionMessage(MissionMessage message)
    {
        if (BaseShown && message.Kind is MessageKind.Briefing or MessageKind.MessageBox)
            _bar?.ShowAlert(UiText.L("Neue Nachricht im Einsatzgebiet"), toBase: false, null);
    }

    private static string SwitchKeyText() => InputBindings.Label(KeyActions.SwitchWorld) is { Length: > 0 } key ? key : MenuText.T("translateInterfaceBarNextLand", "Basis / Einsatzgebiet");

    // ------------------------------------------------------------------------------------------------ debug

    /// <summary>--world-switch=base@S[,mission@S2]: switches after S seconds of game time (hidden capture runs).</summary>
    private void ParseScriptedSwitches()
    {
        var arg = OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--world-switch=", StringComparison.Ordinal));
        if (arg == null)
            return;
        foreach (var part in arg["--world-switch=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = part.IndexOf('@');
            var seconds = at >= 0 && double.TryParse(part[(at + 1)..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 1;
            _scriptedSwitches.Add((part.StartsWith("base", StringComparison.OrdinalIgnoreCase), (int)(seconds * SimWorld.TicksPerSecond)));
        }
    }

    private void ProcessScriptedSwitches()
    {
        if (_scriptedSwitches.Count == 0 || Link.Ticks < _scriptedSwitches[0].Tick)
            return;
        var (toBase, _) = _scriptedSwitches[0];
        _scriptedSwitches.RemoveAt(0);
        SwitchTo(toBase);
    }

    /// <summary>
    /// A base carried from the last mission (<see cref="SimWorld.ApplySnapshot"/>) brings the ground its player changed:
    /// levelled ground and trenches go into the level's terrain grid and dug tunnels into its tunnel map, before the
    /// terrain, minimap and tunnels are drawn from them.
    /// </summary>
    private static void CarryGround(LoadedLevel level)
    {
        if (level.World.Heights is { } heights)
        {
            var grid = level.Terrain;
            foreach (var (index, height) in heights.Changes)
            {
                int x = index % heights.VerticesX, y = index / heights.VerticesX;
                if (x < grid.VerticesX && y < grid.VerticesY)
                    grid.Heights[y * grid.VerticesX + x] = height / 256f;
            }
        }

        if (level.Tunnels is { } tunnels)
        {
            foreach (var (x, y, id) in level.World.DugCells)
                tunnels.Set(x, y, (byte)id);
        }
    }

    /// <summary>Black ground below and around the base level, like Main's void (without the outskirts).</summary>
    private static void AddVoid(Node3D parent, TerrainGrid grid)
    {
        const float margin = 600f;
        parent.AddChild(new MeshInstance3D
        {
            Name = "Void",
            Mesh = new PlaneMesh { Size = new Vector2(grid.CellsX + margin * 2, grid.CellsY + margin * 2) },
            Position = new Vector3(grid.CellsX / 2f, -2f, grid.CellsY / 2f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = Colors.Black, DisableFog = true },
        });
    }
}
