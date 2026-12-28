using Earth2150.AI;
using Earth2150.Audio;
using Earth2150.Camera;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Debug;
using Earth2150.Formats.Lnd;
using Earth2150.Menu;
using Earth2150.Modding;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150;

/// <summary>
/// Entry point. User arguments (after "--"):
///   --game-dir=PATH       original installation (otherwise auto-detected; "none" shows the first-start screen)
///   (default), --menu     main menu (scenes/Menu.tscn); starting a game there comes back here
///   --level=ID            start a level directly (default _Skirmish8), --player=N, --ai=easy|normal|hard|expert|off
///   --skirmish=SPEC       start a skirmish with setup (see SkirmishSettings.Serialize)
///   --sandbox             generated terrain with simulated units of all factions
///   --sandbox-demo        sandbox issues a move order on its own (for hidden capture runs)
///   --gallery[=PREFIX]    show all static meshes (optionally filtered)
///   --capture[=FILE.png]  hidden automated run (see RunFlags); with FILE, save a screenshot after
///                         --capture-frames=N frames (default 90) and quit. Launch with "--position -32000,-32000".
///   --no-save             never write saves or settings
///   --qa=SCENARIOS        hidden QA driver run with synthetic input (Debug/QaDriver, docs/ROADMAP.md "QA"), --qa-out=DIR
///   --camera=X,Z,DIST     initial camera focus/distance
///   --mods=DIR            extra mods root with replacement models (see ModelOverrides)
///   --export-glb=PREFIX   export original meshes (PREFIX or *) as .glb to --out=DIR (default user://export) and quit
/// </summary>
public partial class Main : Node3D
{
    private readonly Dictionary<string, string> _args = new(StringComparer.OrdinalIgnoreCase);
    private RtsCamera _camera = null!;
    private Label _hud = null!;
    private CanvasLayer _hudLayer = null!;
    private int _frame;
    private string _levelName = "";

    public override void _Ready()
    {
        ParseArgs();
        // --net-selftest=host|join: a two-process lockstep test opens its network session first (Net/NetSelfTest).
        if (Net.NetSelfTest.Intercept(this, _args))
            return;
        // --load=FILE / --replay=FILE: a save game or replay as the first launch (see Persistence.GameSession).
        Persistence.GameSession.PrepareFromArgs(_args);
        // A plain start shows the main menu first; the menu comes back here with a pending launch.
        if (GameLaunch.RedirectToMenu(this, _args))
            return;
        var launch = GameLaunch.ConsumeOrFromArgs(_args);
        SetupEnvironment();

        var animator = new PartAnimator { Name = "PartAnimator" };
        AddChild(animator);

        _camera = new RtsCamera { Name = "RtsCamera" };
        AddChild(_camera);
        SetupHud();

        if (!GameAssets.Mount(_args.GetValueOrDefault("game-dir"), out var error))
        {
            _hud.Text = UiText.L(error); // German source text from GameAssets.Mount
            GD.PushError(error);
            return;
        }

        ModelOverrides.Initialize(_args.GetValueOrDefault("mods"));
        if (_args.TryGetValue("export-glb", out var exportPattern))
        {
            ExportModels(exportPattern, _args.GetValueOrDefault("out", ProjectSettings.GlobalizePath("user://export")));
            GetTree().Quit();
            return;
        }

        if (_args.ContainsKey("smoke-levels"))
        {
            SmokeTestLevels(_args.GetValueOrDefault("smoke-levels", ""));
            GetTree().Quit();
            return;
        }

        // Audio: positional effects, voices and music (music/videos need the one-time ffmpeg conversion, which runs on
        // MediaConverter.Shared on the root, so it goes on during a game; until then music stays silent).
        AddChild(new AudioService { Name = "AudioService" });
        AudioService.Instance!.ListenerFocus = _camera;
        AddChild(new MusicPlayer { Name = "MusicPlayer" });

        if (_args.ContainsKey("gallery"))
        {
            StartGallery(animator);
        }
        else
        {
            if (_args.ContainsKey("sandbox") || _args.ContainsKey("sandbox-demo"))
                StartSandbox(animator);
            else
                StartLevel(animator, launch?.LevelId ?? (_args.GetValueOrDefault("level") is { Length: > 0 } id ? id : DefaultLevel), launch);

            // Player settings (shadows, SSAO, camera speed) and the Esc menu.
            GameSettings.ApplyToScene(this);
            AddChild(new PauseMenu { Name = "PauseMenu", Subtitle = _levelName });
        }

        if (_args.TryGetValue("camera", out var cam))
        {
            var parts = cam.Split(',').Select(p => float.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            _camera.LookAtPoint(new Vector3(parts[0], 0, parts[1]), parts.Length > 2 ? parts[2] : null);
        }
    }

    /// <summary>Opened when no mode is given: "( 4) Summer Bay", a skirmish map with water, islands and all three factions.</summary>
    private const string DefaultLevel = "_Skirmish8";

    private void StartGallery(PartAnimator animator)
    {
        var gallery = new ModelGallery { Name = "Gallery", Filter = _args.GetValueOrDefault("gallery", ""), Animator = animator };
        AddChild(gallery);
        AddGround(gallery.Extent);
        _camera.Bounds = new Rect2(-20, -20, gallery.Extent.X + 40, gallery.Extent.Y + 40);
        _camera.LookAtPoint(new Vector3(20, 0, 10), 30);
    }

    /// <summary>
    /// Loads an original level (Levels\{id}.lnd/.mis) with its terrain, objects and units, following the menu's
    /// <paramref name="launch"/> settings when given.
    /// </summary>
    private void StartLevel(PartAnimator animator, string id, GameLaunch? launch)
    {
        var statics = new Node3D { Name = "Objects" };
        AddChild(statics);
        // Scenery in the tunnels (shown in the underground view, see LayerView).
        var undergroundStatics = new Node3D { Name = "UndergroundObjects", Visible = false };
        AddChild(undergroundStatics);
        LoadedLevel level;
        try
        {
            level = LevelLoader.Load(id, statics, skirmish: launch?.Skirmish, undergroundRoot: undergroundStatics);
            // The original's military unit limit: a launch setting (option "Einheitenlimit wie im Original"; --unit-limit for tests).
            level.World.OriginalUnitLimit = launch?.UnitLimit ?? _args.ContainsKey("unit-limit");
            // A network game's length of day is a launch setting too (setup's daylength=, the host's option): set before the first
            // tick on every peer, replay and loaded save, and locked so no command changes it mid-match (SimWorld.DayClockLocked).
            if (launch?.Skirmish?.DayLengthTicks is { } dayLength)
            {
                level.World.SetDayLength(dayLength);
                level.World.DayClockLocked = true;
            }

            // Menu launches decide fog of war per game (skirmish setup; campaign always on); otherwise --fog applies.
            if (launch != null)
                FogOfWar.Enabled = launch.Skirmish?.Fog ?? true;
        }
        catch (Exception e)
        {
            _hud.Text = UiText.F("Level „{0}“ konnte nicht geladen werden: {1}\nVerfügbar: {2}", id, e.Message, string.Join(", ", LevelLoader.AvailableLevels()));
            GD.PushError(_hud.Text);
            return;
        }

        // The campaign between missions: its home base on its own, continued from where it was left (its units, ground and
        // script) before anything of the level is drawn.
        var home = false;
        try
        {
            home = Campaigns.CampaignWorlds.PrepareHome(level);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or InvalidDataException or Scripting.ScriptFaultException)
        {
            GD.PushError($"Campaign home base {id} could not be continued ({e.GetType().Name}: {e.Message}); it runs from its level.");
        }

        animator.Register(statics);
        animator.Register(undergroundStatics);
        var terrain = new TerrainRenderer { Name = "Terrain", Lava = level.Mission.Mode == 2 };
        AddChild(terrain);
        terrain.Build(level.Terrain);
        // Landscape beyond the map edge (option "Umgebung jenseits des Kartenrands"), otherwise the black void.
        if (!Outskirts.Enabled || Outskirts.Attach(terrain, level.Terrain, id, statics) == null)
            AddVoid(level.Terrain);
        // --player=N plays as another slot (testing, hot-seat).
        var localPlayer = _args.TryGetValue("player", out var p) && int.TryParse(p, out var forced) ? forced : launch?.LocalPlayer ?? level.LocalPlayer;
        _levelId = id;
        SetupGameplay(animator, terrain, level.Terrain, level.World, localPlayer, launch?.Skirmish);
        // The underground layer: tunnels and the surface/underground view switch (U, minimap button, --underground).
        if (level.Tunnels is { } tunnels)
            LayerView.Attach(this, tunnels, terrain, statics, undergroundStatics, GetNode<SimulationView>("Simulation"), _camera, _minimap,
                GetNodeOrNull<SelectionController>("SelectionLayer/Selection"), localPlayer);
        // Original mission/campaign scripts: goals, briefings, triggers, end conditions; skirmish and multiplayer: the
        // setup's game type (Scripts\Gametypes) with its options.
        var bridge = MissionBridge.Attach(this, level, _camera, _hudLayer, localPlayer: localPlayer, skirmish: launch?.Skirmish);
        var missionScript = bridge is { IsGameType: false };
        if (bridge != null && _hudLayer.GetNodeOrNull<Label>("Help") is { } help)
            help.Visible = false; // a mission begins without it, its goals take that place; F1 shows it, above the goals

        // Computer players: the skirmish setup's computer slots, otherwise every other slot (--ai=easy|normal|hard|expert|off).
        // In missions, slots the script does not enable stay passive. Attached after the mission bridge so scripts
        // tick before the AI each tick.
        var simulation = GetNode<SimulationView>("Simulation");
        var computers = new List<SkirmishAI>();
        var aiLevel = launch?.AiLevel ?? _args.GetValueOrDefault("ai", "normal"); // loaded saves bring their own
        if (launch?.Skirmish is { } skirmish)
            computers.AddRange(skirmish.ComputerSlots.Select(s => new SkirmishAI(level.World, s.Player, s.Faction, s.Difficulty)));
        else if (home)
            aiLevel = "off"; // the home base runs its base script only, as next to a mission
        else if (!aiLevel.Equals("off", StringComparison.OrdinalIgnoreCase) && Enum.TryParse<AiDifficulty>(aiLevel, ignoreCase: true, out var difficulty))
            computers.AddRange(SkirmishAI.ForOpponents(level.World, [localPlayer], difficulty));
        foreach (var ai in computers)
        {
            // Without a mission script (a game type is none) each computer player runs the original's skirmish script of
            // its level (Scripts\AIPlayers: platoons, attack frequency, feature bits, money top-up), as the original does.
            if (!missionScript)
                ai.StartSkirmishScript();
            AddChild(ai);
            ai.Attach(simulation);
        }

        // The human players' headquarters automation (AI/AiPlayer.Headquarters.cs): idle until one of their headquarters
        // runs a mode; after the computer players, on every lockstep peer and in replays alike.
        var assistants = launch?.Skirmish != null
            ? AI.HeadquartersAI.ForHumans(level.World, computers.Select(c => c.Player))
            : AI.HeadquartersAI.ForHumans(level.World, level.World.Units.Select(u => u.Owner).Where(o => o != localPlayer));
        foreach (var assistant in assistants)
        {
            AddChild(assistant);
            assistant.Attach(simulation);
        }

        // --player=N playing another slot starts at that slot's base, not at the level's local player's.
        var cameraStart = localPlayer != level.LocalPlayer && level.Mission.Players.FirstOrDefault(s => s.Index == localPlayer && s.Active) is { } slot
            ? new Vector3(slot.StartX + 0.5f, 0, slot.StartY + 0.5f)
            : level.CameraStart;
        _camera.LookAtPoint(cameraStart, 28);
        WarmEffects(level.World, cameraStart);
        _levelName = LevelCatalog.Find(level.Id)?.Name ?? GameAssets.Translate(level.Land.Name); // without the "( 4)" prefix
        // Campaign missions: the home base runs alongside as a second world (before the session: its hashes cover both);
        // between missions the base on its own gets its script, transporter and switch bar here.
        Campaigns.CampaignWorlds.Attach(this, level, _camera, _hudLayer, localPlayer);
        // Save games and replays: records the player's commands; loads a pending save (fast-forward) or replay.
        Persistence.GameSession.Attach(this, level, localPlayer, launch, aiLevel);
        // Multiplayer: lockstep over the network session the menu started (after the session: it wraps its command gate).
        if (Net.NetGame.Attach(this, level.World, localPlayer) is { } netGame)
            Net.NetSelfTest.AttachGame(netGame);
        // Game speed and the pause in which orders can still be given (single player; after the session and the lockstep).
        GameClock.Attach(this);
        // The options' length of day for the game's clock, which the solar power follows (single player; a network game has the host's from its setup, see above).
        DayClockSync.Attach(this, localPlayer);
    }

    /// <summary>
    /// The presenter's reserves of the effects of the factions on the map, built out of sight below the first view while
    /// the level loads, so the first shots of each weapon do not stall (see <see cref="CombatPresenter.WarmUp"/>).
    /// </summary>
    private void WarmEffects(SimWorld world, Vector3 lookAt)
    {
        if (GetNodeOrNull<CombatPresenter>("Combat") is { } combat)
            combat.WarmUpWorld(world, lookAt, GetNode<TerrainRenderer>("Terrain").SampleHeight);
    }

    /// <summary>
    /// Test bed on generated terrain with armed units of all three factions (--sandbox).
    /// --sandbox-demo issues a move order automatically (for hidden capture runs, which ignore input).
    /// </summary>
    private void StartSandbox(PartAnimator animator)
    {
        const int size = 96;
        var grid = SandboxTerrain.Create(size);
        var terrain = new TerrainRenderer { Name = "Terrain" };
        AddChild(terrain);
        terrain.Build(grid);

        var world = new SimWorld(new NavGrid(size, size), seed: 2150) { StatsResolver = RulesAdapter.ForBlueprint, PartResolver = RulesAdapter.PartOf };
        // Armed designer units from the original sample loadouts (objdef.txt), ground units only.
        string[] Blueprints(string prefix, string airPrefix) => GameAssets.Loadouts
            .Where(e => e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !e.Name.StartsWith(airPrefix, StringComparison.OrdinalIgnoreCase) && e.Mounts.Count > 0)
            .Select(UnitComposer.Blueprint).Distinct().ToArray();
        void Spawn(string[] blueprints, int count, int player, int x0, int y0, int columns, int heading)
        {
            for (var i = 0; i < count && blueprints.Length > 0; i++)
            {
                var blueprint = blueprints[i % blueprints.Length];
                world.SpawnUnit(blueprint, player, FixVec2.CellCenter(x0 + i % columns * 2, y0 + i / columns * 2), heading, RulesAdapter.ForBlueprint(blueprint));
            }
        }

        Spawn(Blueprints("EDU", "EDUA"), 12, 1, 20, 30, 4, 0);
        Spawn(Blueprints("UCSU", "UCSUA"), 6, 2, 70, 60, 3, 32768);
        Spawn(Blueprints("LCU", "LCUAS"), 6, 3, 60, 20, 3, 49152);
        // No research in the sandbox: every unit carries its chassis' biggest shield generator, so shield hits show.
        foreach (var unit in world.Units.Where(u => u.Stats.ShieldOptions.Count > 0))
            world.FitShield(unit, unit.Stats.ShieldOptions[^1]);

        SetupGameplay(animator, terrain, grid, world, localPlayer: 1);
        _camera.LookAtPoint(new Vector3(26, 0, 34), 22);
        _levelName = "Sandbox";
        // The options' length of day, --daynight and --time reach the sandbox's clock too (the sky shows the clock of the world it is attached to).
        DayClockSync.Attach(this, 1);

        if (_args.ContainsKey("sandbox-demo"))
            world.Issue(new MoveCommand(1, world.Units.Where(u => u.Owner == 1).Select(u => u.Id).ToList(), 62, 55));

        // --build-demo: self-assembling construction sites (ED's original site mesh, UCS's scaffold).
        if (_args.ContainsKey("build-demo"))
        {
            foreach (var (type, x, owner) in new[] { ("EDBPP", 30, 1), ("UCSBPP", 38, 2) })
            {
                world.SetMoney(owner, 50000);
                var blueprint = RulesAdapter.BuildingBlueprint(type, []);
                world.Issue(new BuildCommand(owner, [], blueprint, x, 40, LevelLoader.SimHeading(64)));
            }
        }
    }

    /// <summary>Simulation view, combat presentation, camera limits, selection/orders and minimap.</summary>
    private void SetupGameplay(PartAnimator animator, TerrainRenderer terrain, TerrainGrid grid, SimWorld world, int localPlayer, SkirmishSettings? skirmish = null)
    {
        var view = new SimulationView { Name = "Simulation", Animator = animator, HeightSampler = terrain.SampleHeight, WaterSampler = terrain.SampleWater, LocalPlayer = localPlayer };
        AddChild(view);
        view.Initialize(world);
        Atmosphere.EnvironmentController.Instance?.Attach(view, _camera, grid, terrain.SampleHeight);

        var combat = new CombatPresenter { Name = "Combat" };
        AddChild(combat);
        combat.Attach(view);
        // Super weapons' missiles, impacts and interceptions, meteors (SimWorld.SuperWeapons, SimWorld.Weather).
        var super = new SuperWeaponPresenter { Name = "SuperWeapons" };
        AddChild(super);
        super.Attach(view);
        // The level's and the scripts' artefacts (SimWorld.Artefacts).
        view.AddChild(new ArtefactPresenter { Name = "Artefacts", View = view });
        // Minelayers' mines, to those who see them (SimWorld.Mines).
        view.AddChild(new MinePresenter { Name = "Mines", View = view });
        // Hidden own vehicles drawn see-through, teleport flashes (SimWorld.Stealth, SimWorld.Teleport).
        var stealth = new StealthPresenter { Name = "Stealth" };
        view.AddChild(stealth);
        stealth.Attach(view);

        _camera.HeightSampler = terrain.SampleSurface; // ground or water surface: the camera never dives under water
        _camera.Bounds = new Rect2(0, 0, grid.CellsX, grid.CellsY);

        // The ground of the layer in view: terrain, or the tunnel floor while the underground is shown.
        Vector3? PickGround(Vector2 screen) => LayerView.Active is { } layers
            ? layers.PickGround(_camera.Camera.ProjectRayOrigin(screen), _camera.Camera.ProjectRayNormal(screen))
            : terrain.RayIntersect(_camera.Camera.ProjectRayOrigin(screen), _camera.Camera.ProjectRayNormal(screen));

        var layer = new CanvasLayer { Name = "SelectionLayer", Layer = 0 };
        AddChild(layer);
        var selection = new SelectionController { Name = "Selection", View = view, Camera = _camera, Player = localPlayer, GroundPicker = PickGround };
        layer.AddChild(selection);

        var minimap = new Minimap { Name = "Minimap", Camera = _camera, Simulation = view, GroundPicker = PickGround, OrderMove = selection.OrderMoveToCell };
        _hudLayer.AddChild(minimap);
        minimap.SetAnchorsPreset(Control.LayoutPreset.BottomRight);
        _minimap = minimap;
        LayoutMinimap();
        minimap.SetTerrain(grid);

        var resources = new ResourceBar
        {
            Name = "ResourceBar", World = world, Player = localPlayer, Instruments = _hudLayer,
        };
        _hudLayer.AddChild(resources);

        var hud = new GameHud
        {
            Name = "GameHud", World = world, View = view, Selection = selection, Camera = _camera, Player = localPlayer, Minimap = minimap,
            Terrain = grid, PickGround = PickGround, ChosenFaction = player => skirmish?.Slot(player) is { IsActive: true } chosenSlot ? chosenSlot.Faction : null,
        };
        _hudLayer.AddChild(hud);
        // Unit voice responses and advisor messages for the local player.
        AddChild(new VoicePresenter { Name = "Voices", View = view, Selection = selection, Hud = hud, Camera = _camera, Player = hud.Player });

        var gameOver = new GameOverOverlay { Name = "GameOver", Player = localPlayer };
        _hudLayer.AddChild(gameOver);
        gameOver.Attach(view);
        // The alliance window (the original's "Verbündete", F5 / F6 there): statuses, offers, gifts to allies.
        AddChild(new DiplomacyPanel { Name = "Diplomacy", View = view, Selection = selection, Hud = hud, Player = localPlayer });

        // The HUD's side: the setup's choice, else the player's units (a map's units may be gone until a game type's script runs).
        // In-game music by the original's rule: day or night by the clock, war when the player is hit (Audio.MusicDirector).
        // The HUD's player (--hud-player may change it), so that the side and the hits that turn the music to war are one player's.
        AddChild(new MusicDirector { Name = "MusicDirector", View = view, Player = hud.Player, Faction = hud.FactionKnown ? hud.Faction.ToString() : null });
        AddInstruments(hud.Faction);
    }

    /// <summary>Level being played (null in the sandbox): in the campaign the globe shows where it lies.</summary>
    private string? _levelId;

    /// <summary>
    /// The original's compass in the top-right corner, scaled with the HUD, and below it on campaign levels the small
    /// Earth that opens the world map. Skirmish and network games have no place on it and get none.
    /// </summary>
    private void AddInstruments(Formats.Par.ParFaction faction)
    {
        var compassSize = HudStyle.Px(HudCompass.BaseSize);
        var margin = HudStyle.Px(14);
        var compass = new HudCompass { Name = "Compass", Camera = _camera, Faction = faction };
        compass.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        compass.OffsetLeft = -margin - compassSize;
        compass.OffsetRight = -margin;
        compass.OffsetTop = HudStyle.Px(6);
        compass.OffsetBottom = HudStyle.Px(6) + compassSize;
        AddBehindHud(compass);

        if (_levelId == null || WorldMap.For(_levelId) is not { } map)
            return;
        var globeSize = HudStyle.Px(HudGlobe.BaseSize);
        var globe = new HudGlobe { Name = "Globe", Map = map };
        globe.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        globe.OffsetLeft = -margin - (compassSize + globeSize) / 2;
        globe.OffsetRight = -margin - (compassSize - globeSize) / 2;
        globe.OffsetTop = compass.OffsetBottom;
        globe.OffsetBottom = compass.OffsetBottom + globeSize;
        AddBehindHud(globe);
    }

    /// <summary>Adds a part of the HUD before the command HUD in the layer: its windows then lie over the part, and get the clicks there (UI/GameHud.Windows).</summary>
    private void AddBehindHud(Control part)
    {
        _hudLayer.AddChild(part);
        GameHud.KeepAbove(part);
    }

    public override void _ExitTree()
    {
        InputBindings.Changed -= RefreshHelp;
        UiText.Changed -= RefreshHelp;
        GameSettings.MouseSchemeChanged -= RefreshHelp;
        GameAssets.Shutdown();
    }

    private Minimap? _minimap;

    /// <summary>Minimap size follows the screen height (280 px at 1080p) like the rest of the HUD.</summary>
    private void LayoutMinimap()
    {
        if (_minimap == null)
            return;
        var size = Mathf.Round(280f * Mathf.Max(GetViewport().GetVisibleRect().Size.Y / 1080f, 0.75f));
        var margin = Mathf.Round(16f * size / 280f);
        _minimap.OffsetLeft = -size - margin;
        _minimap.OffsetTop = -size - margin;
        _minimap.OffsetRight = -margin;
        _minimap.OffsetBottom = -margin;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput)
            return;
        if (@event is InputEventKey { Pressed: true, Echo: false } key && InputBindings.Is(KeyActions.Help, key) && _hudLayer.GetNodeOrNull<Label>("Help") is { } help)
        {
            help.Visible = !help.Visible;
            GetViewport().SetInputAsHandled();
        }
    }

    private static readonly NodePath CampaignWorldsPath = "CampaignWorlds";
    private Campaigns.CampaignWorlds? _worlds;
    private double _shownFps = -1;
    private string? _shownName;
    private float _shownRoom;

    /// <summary>A name shown instead of the level's (QA).</summary>
    public string? QaLevelName { get; set; }

    public override void _Process(double delta)
    {
        LayoutMinimap();
        _frame++;
        // Campaign missions: the name of the world shown (mission area or home base, see Campaigns.CampaignWorlds). The
        // line is rebuilt only when the name or the frame rate (counted once a second) changes, not every frame.
        _worlds ??= GetNodeOrNull<Campaigns.CampaignWorlds>(CampaignWorldsPath);
        var baseShown = _worlds != null && IsInstanceValid(_worlds) && _worlds.BaseShown;
        var shownName = QaLevelName ?? (baseShown ? _worlds!.BaseName : _levelName); // not null: baseShown says so
        var fps = Engine.GetFramesPerSecond();
        // No wider than the column of the HUD's texts, so that a long name never reaches the command card (HudCornerLayout.FitName);
        // the column is the shown world's: the other layer's minimap is hidden.
        var room = HudCornerLayout.NameRoom(GameHud.LeftColumnWidth(baseShown ? _worlds!.BaseHud.GetParent() : _hudLayer, GetViewport().GetVisibleRect().Size), HudStyle.Scale);
        if (fps != _shownFps || !ReferenceEquals(shownName, _shownName) || room != _shownRoom)
        {
            _shownFps = fps;
            _shownName = shownName;
            _shownRoom = room;
            var font = _hud.GetThemeFont("font");
            var size = _hud.GetThemeFontSize("font_size");
            _hud.Text = HudCornerLayout.FitName(shownName, $"   {fps} FPS", room, text => font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X);
        }

        // "--capture=FILE" saves one screenshot and quits; bare "--capture" (movie writer runs) only hides the window.
        if (_args.TryGetValue("capture", out var capturePath) && capturePath.Length > 0 &&
            _frame == int.Parse(_args.GetValueOrDefault("capture-frames", "90")))
        {
            var image = GetViewport().GetTexture().GetImage();
            image.SavePng(capturePath);
            GD.Print($"Captured {capturePath}");
            GetTree().Quit();
        }
    }

    /// <summary>
    /// --smoke-levels[=PREFIX]: loads every level (terrain, objects, units, rules) and simulates one minute of game
    /// time, logging a one-line summary or the failure per level. Runs headless.
    /// </summary>
    private void SmokeTestLevels(string prefix)
    {
        int ok = 0, failed = 0, sharedLevels = 0, sharedTicks = 0;
        var access = new Debug.SmokeAccessReport();
        foreach (var id in LevelLoader.AvailableLevels().Where(l => l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            var root = new Node3D();
            AddChild(root);
            try
            {
                var level = LevelLoader.Load(id, root);
                var accessAtLoad = level.World.AuditAccess(); // factory exits and stranded units (SimWorld.Access)
                // --smoke-outskirts: also generate the landscape beyond the edge (World/Outskirts), timed per level.
                if (_args.ContainsKey("smoke-outskirts"))
                {
                    var terrain = new TerrainRenderer { Name = "Terrain", Lava = level.Mission.Mode == 2 };
                    root.AddChild(terrain);
                    terrain.Build(level.Terrain);
                    Outskirts.Attach(terrain, level.Terrain, id, root);
                }

                var events = 0;
                var sharing = new HashSet<int>();
                var persistent = 0; // units sharing a cell with a lower id in two ticks running (SimWorld.Cells: one unit to a cell)
                for (var tick = 0; tick < 60 * SimWorld.TicksPerSecond; tick++)
                {
                    level.World.Step();
                    events += level.World.Events.Count;
                    var now = level.World.UnitsSharingCells();
                    persistent += now.Count(sharing.Contains);
                    sharing.Clear();
                    sharing.UnionWith(now);
                }

                if (persistent > 0)
                {
                    sharedLevels++;
                    sharedTicks += persistent;
                    GD.Print($"SMOKE CELLS {id}: {persistent} unit-ticks of units sharing a cell");
                }

                var money = string.Join(" ", level.World.Players.OrderBy(p => p.Id).Select(p => $"P{p.Id}:{p.Money}cr/{p.PowerProduced}-{p.PowerNeeded}pw"));
                GD.Print($"SMOKE OK {id}: {level.World.Units.Count} entities alive, {events} events, {money}");
                access.Add(id, accessAtLoad, level.World.AuditAccess());
                ok++;
            }
            catch (Exception e)
            {
                GD.PushError($"SMOKE FAIL {id}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
                failed++;
            }
            finally
            {
                root.Free();
            }
        }

        GD.Print(access.Summary);
        GD.Print($"SMOKE CELLS SUMMARY levelsWithSharedCells={sharedLevels} unitTicks={sharedTicks}");
        GD.Print($"SMOKE SUMMARY ok={ok} failed={failed}");
    }

    /// <summary>Exports original meshes whose name starts with <paramref name="prefix"/> ("*" for all) as .glb files.</summary>
    private void ExportModels(string prefix, string outDirectory)
    {
        Directory.CreateDirectory(outDirectory);
        var names = GameAssets.RequireFiles().List("meshes\\", ".msh")
            .Select(e => System.IO.Path.GetFileNameWithoutExtension(e.Name))
            .Where(n => prefix == "*" || n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        var count = 0;
        foreach (var name in names)
        {
            var model = GameAssets.InstantiateMesh($"meshes\\{name}.msh", original: true);
            if (model == null)
                continue;
            model.Name = name;
            AddChild(model);
            var path = System.IO.Path.Combine(outDirectory, name + ".glb");
            var error = ModelOverrides.ExportGlb(model, path);
            RemoveChild(model);
            model.Free();
            if (error == Error.Ok)
                count++;
            else
                GD.PushError($"Export {name}: {error}");
        }

        GD.Print($"Exported {count} models to {outDirectory}");
    }

    private void ParseArgs()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            var trimmed = arg.TrimStart('-');
            var eq = trimmed.IndexOf('=');
            if (eq < 0)
                _args[trimmed] = "";
            else
                _args[trimmed[..eq]] = trimmed[(eq + 1)..];
        }
    }

    /// <summary>Sky, sun/moon, ambient light, fog and grading with the day/night cycle and weather (see EnvironmentController).</summary>
    private void SetupEnvironment() => AddChild(new Atmosphere.EnvironmentController { Name = "Environment" });

    /// <summary>
    /// Black void below and around the map, like the original's: otherwise the sky's lower half shows beyond the map
    /// edge and distance fog greys it. Unshaded and unfogged; it lies below all terrain (heights are never negative)
    /// and below the tunnel floor.
    /// </summary>
    private void AddVoid(TerrainGrid grid)
    {
        const float margin = 600f;
        AddChild(new MeshInstance3D
        {
            Name = "Void",
            Mesh = new PlaneMesh { Size = new Vector2(grid.CellsX + margin * 2, grid.CellsY + margin * 2) },
            Position = new Vector3(grid.CellsX / 2f, -2f, grid.CellsY / 2f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = Colors.Black, DisableFog = true,
            },
        });
    }

    private void AddGround(Vector2 extent)
    {
        var size = new Vector2(extent.X + 80, extent.Y + 80);
        var ground = new MeshInstance3D
        {
            Name = "Ground",
            Mesh = new PlaneMesh { Size = size },
            Position = new Vector3(extent.X / 2, -0.01f, extent.Y / 2),
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.33f, 0.34f, 0.32f), Roughness = 1f },
        };
        AddChild(ground);
    }

    private void SetupHud()
    {
        var layer = new CanvasLayer { Name = "Hud", Layer = 2 };
        _hudLayer = layer;
        // The name begins right of the message button. The top bar moves both down when it needs their place, and the help,
        // which it also wraps left of the command card (UI/ResourceBar, UI/HudCornerLayout).
        _hud = new Label
        {
            Name = "LevelName",
            Position = new Vector2(HudCornerLayout.NameLeft(HudStyle.Scale), HudCornerLayout.NameTop),
            Modulate = new Color(1, 1, 1, 0.9f),
        };
        _hud.AddThemeFontSizeOverride("font_size", 16);
        _hud.AddThemeConstantOverride("outline_size", 4);
        _hud.AddThemeColorOverride("font_outline_color", Colors.Black);
        layer.AddChild(_hud);

        var help = new WrappedLabel
        {
            Name = "Help",
            Position = new Vector2(HudWindowLayout.Margin, Mathf.Ceil(HudStyle.TopEdge)),
            Modulate = new Color(1, 1, 1, 0.75f),
        };
        help.Say(HelpText());
        help.AddThemeFontSizeOverride("font_size", 14);
        help.AddThemeConstantOverride("outline_size", 4);
        help.AddThemeColorOverride("font_outline_color", Colors.Black);
        layer.AddChild(help);
        AddChild(layer);
        help.Fit(GetViewport().GetVisibleRect().Size.X - 2 * HudWindowLayout.Margin); // until there is a top bar (none in a level that did not load)
        // "Nachrichten und Meldungen": the message history, on a layer of its own above both worlds' HUDs. Created before
        // the mission scripts start, so their first messages are kept too.
        AddChild(new HudMessageLog { Name = "MessageLog", Camera = _camera });
        InputBindings.Changed += RefreshHelp;
        UiText.Changed += RefreshHelp;
        GameSettings.MouseSchemeChanged += RefreshHelp; // "Maussteuerung" in the pause menu: the help describes the other scheme otherwise
    }

    /// <summary>F1 help with the current key bindings (Controls.KeyActions), on the user's keyboard layout.</summary>
    public static string HelpText()
    {
        static string K(string action) => InputBindings.Label(action) is { Length: > 0 } key ? key : "—";
        var pan = string.Concat(new[] { KeyActions.CameraForward, KeyActions.CameraLeft, KeyActions.CameraBack, KeyActions.CameraRight }.Select(K));
        var groups = $"{K(KeyActions.Group(1))}-{K(KeyActions.Group(KeyActions.GroupCount))}";
        if (GameSettings.MouseScheme == MouseScheme.Original)
        {
            return UiText.F("{0} / Bildschirmrand: scrollen   Mausrad / Mitteltaste ziehen: zoomen   Rechte Maustaste ziehen: drehen & neigen   " +
                   "Shift+Mitteltaste: Karte ziehen   {1}/{2}: drehen   {3}/{4}: neigen\n" +
                   "Linksklick: auswählen oder Befehl geben (Shift: hinzufügen, Doppelklick: gleicher Typ)   Kurzer Rechtsklick: abbrechen / Auswahl aufheben   " +
                   "Strg+{5} / {6}: Gruppen   {7}: Konstruktionszentrum   Esc: Menü   {8}: Hilfe ein/aus   Tasten ändern: Optionen › Bedienung › Tastenbelegung",
                pan, K(KeyActions.CameraRotateLeft), K(KeyActions.CameraRotateRight), K(KeyActions.CameraTiltUp), K(KeyActions.CameraTiltDown), groups, groups,
                K(KeyActions.Designer), K(KeyActions.Help));
        }

        return UiText.F("{0} / Bildschirmrand: scrollen   Mausrad: zoomen   Mitteltaste ziehen: drehen & neigen   Shift+Mitteltaste: Karte ziehen   " +
               "{1}/{2}: drehen   {3}/{4}: neigen\n" +
               "Linksklick: auswählen (Shift: hinzufügen, Doppelklick: gleicher Typ)   Rechtsklick: bewegen / angreifen   Strg+{5} / {6}: Gruppen   " +
               "{7}: Konstruktionszentrum   Esc: Menü   {8}: Hilfe ein/aus   Tasten ändern: Optionen › Bedienung › Tastenbelegung", pan, K(KeyActions.CameraRotateLeft), K(KeyActions.CameraRotateRight), K(KeyActions.CameraTiltUp), K(KeyActions.CameraTiltDown), groups, groups, K(KeyActions.Designer), K(KeyActions.Help));
    }

    private void RefreshHelp()
    {
        if (IsInstanceValid(_hudLayer) && _hudLayer.GetNodeOrNull<WrappedLabel>("Help") is { } help)
            help.Say(HelpText());
    }
}
