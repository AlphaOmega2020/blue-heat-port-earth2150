using Earth2150.Core;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.World;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// Menu backdrop: a real level (terrain, water, scenery, and the starting bases and units, simulated so harvesters and
/// rotors move) under late-afternoon light, seen by a slowly orbiting cinematic camera. Nothing is interactive.
/// Falls back to terrain only, then to nothing, if the level fails to load.
/// <para>
/// With <see cref="Battle"/> (option "Gefecht im Hintergrund"), 2-4 computer players fight a skirmish on the map
/// (<see cref="MenuBattle"/>). The level loads with their setup, and every effect their weapons can show is spawned
/// once out of sight (behind the menu's black fade-in, so the first shots do not stall a frame). The orbit then shows
/// the starting bases while the battle prepares (meshes and the players' catalogs, a slice per frame) and is pre-warmed
/// on a background thread (the starting state stands still meanwhile, about 1-2 s); the models it needs are built a few
/// per frame, the backdrop dips to black for a moment and comes back with the battle running and the
/// <see cref="MenuDirector"/> camera moving between fights, armies, convoys and bases. Effects are shown, battle sounds
/// are off. If the battle cannot be played (campaign level, fewer than two start positions, a failure in the warm-up)
/// the plain fly-over stays.
/// </para>
/// </summary>
public partial class MenuBackground : Node3D
{
    /// <summary>
    /// Skirmish maps that look good from the fly-over camera (Canyon, Malou Island, Desert Gate, Grey Valley, Volcano,
    /// Worm Way, Lab War). Water-heavy maps are left out: lakes look patchy at grazing angles.
    /// </summary>
    public static readonly string[] Showcase = ["_Skirmish4", "_Skirmish3", "_Skirmish12", "_Skirmish17", "_Skirmish6", "_Skirmish19", "_Skirmish25"];

    public string LevelId { get; set; } = "_Skirmish4";
    /// <summary>Seconds per full orbit.</summary>
    public float OrbitSeconds { get; set; } = 240f;
    /// <summary>Simulate the level (moving harvesters etc.); false keeps it frozen after the first frame.</summary>
    public bool Live { get; set; } = true;
    /// <summary>Computer players fight on the map (see the class remarks); false: the plain fly-over.</summary>
    public bool Battle { get; set; }
    /// <summary>Pre-warm the battle on the main thread instead of a background thread (movie captures).</summary>
    public bool WarmupBlocking { get; set; }
    /// <summary>Seed of the battle's setup, simulation and computer players.</summary>
    public int Seed { get; set; } = 2150;
    /// <summary>Prints frame times, simulation and AI cost every 10 s (--menu-perf).</summary>
    public bool PerfLog { get; set; }
    /// <summary>With <see cref="PerfLog"/>: keep VSync (CPU use as players see it) instead of an uncapped frame rate.</summary>
    public bool PerfVsync { get; set; }

    public string LevelName { get; private set; } = "";
    public bool Loaded { get; private set; }

    /// <summary>The battle while one is set up (warming up or running), else null.</summary>
    public MenuBattle? BattleState => _battle;

    private Camera3D _camera = null!;
    private TerrainRenderer? _terrain;
    private SimulationView? _view;
    private PartAnimator? _animator;
    private Vector3 _center;
    private Vector2 _mapSize;
    private float _radius = 48f;
    private float _angle;
    private float _time;
    private int _frozenFrames;
    private MenuBattle? _battle;
    private MenuDirector? _director;
    private ColorRect? _veil;
    private bool _dipping;
    private Queue<Simulation.Units.Unit>? _modelsToWarm;
    private int _effectsWarmed;
    private double _effectWarmMs;
    // The battle's combat presenter: made for the effect warm-up (its pools), attached and processing once shown.
    private CombatPresenter? _combat;
    private Vector3 _lookTarget;
    private double _warmMs, _warmWorstMs;
    private int _warmCount;

    public override void _Ready()
    {
        _camera = new Camera3D { Name = "MenuCamera", Fov = 42f, Near = 0.3f, Far = 900f, Current = true };
        AddChild(_camera);
        _camera.Position = new Vector3(0, 40, 0);
        _camera.LookAt(new Vector3(1, 0, 1));
    }

    /// <summary>Loads <see cref="LevelId"/> (call after GameAssets is mounted). Takes about a second.</summary>
    public void Load()
    {
        var started = Time.GetTicksMsec();
        _animator = new PartAnimator { Name = "PartAnimator" };
        AddChild(_animator);
        var statics = new Node3D { Name = "Objects" };
        AddChild(statics);
        try
        {
            var setup = Battle ? MenuBattle.Plan(LevelId, new Random(Seed)) : null;
            if (Battle && setup == null)
                GD.Print($"Menu background {LevelId}: no battle on this map; plain fly-over.");
            var level = LevelLoader.Load(LevelId, statics, seed: (ulong)(uint)Seed, skirmish: setup);
            // The setup's colours are the default ones (frame = player); leave no game setup behind for the menu pages.
            GameAssets.SetPlayerColorFrames(null);
            _animator.Register(statics);
            _terrain = new TerrainRenderer { Name = "Terrain", Lava = level.Mission.Mode == 2 };
            AddChild(_terrain);
            _terrain.Build(level.Terrain);
            // The generated landscape beyond the edge (option), so the horizon is land, not the map's end.
            if (Outskirts.Enabled)
                Outskirts.Attach(_terrain, level.Terrain, LevelId, statics);

            _view = new SimulationView
            {
                Name = "Simulation", Animator = _animator, HeightSampler = _terrain.SampleHeight, WaterSampler = _terrain.SampleWater,
                HealthBarsAllowed = () => GameSettings.MenuBattleHealthBars,
            };
            AddChild(_view);
            _view.Initialize(level.World);

            LevelName = LevelCatalog.Find(LevelId)?.Name ?? MenuText.T(level.Land.Name, LevelId);
            SetMapSize(level.Terrain.CellsX, level.Terrain.CellsY);
            if (setup != null)
            {
                _battle = MenuBattle.Create(level.World, setup, Seed);
                GD.Print($"Menu battle on {LevelId}: {string.Join(", ", setup.ComputerSlots.Select(s => $"P{s.Player} {s.Faction} {s.Difficulty}"))}" +
                         (WarmupBlocking ? " (pre-warmed on the main thread)" : " (pre-warming in the background)"));
            }
        }
        catch (Exception e)
        {
            GD.PushWarning($"Menu background {LevelId}: {e.Message}; showing terrain only.");
            _battle?.Dispose();
            _battle = null;
            statics.QueueFree();
            try
            {
                var grid = LevelCatalog.Terrain(LevelId);
                _terrain ??= new TerrainRenderer { Name = "Terrain" };
                if (_terrain.GetParent() == null)
                    AddChild(_terrain);
                _terrain.Build(grid);
                SetMapSize(grid.CellsX, grid.CellsY);
                LevelName = LevelCatalog.Find(LevelId)?.Name ?? LevelId;
            }
            catch (Exception inner)
            {
                GD.PushWarning($"Menu background: {inner.Message}");
                return;
            }
        }

        _angle = (float)(new Random(LevelId.GetHashCode()).NextDouble() * Mathf.Tau);
        Loaded = true;
        UpdateCamera(0f);
        GD.Print($"Menu background '{LevelName}' ({LevelId}) in {Time.GetTicksMsec() - started} ms");
        if (_battle != null)
        {
            try
            {
                WarmEffects();
            }
            catch (Exception e)
            {
                GD.PushWarning($"Menu battle effects: {e.Message}");
            }
        }
        // Movie captures: everything on this thread now, so the battle shows from the first frame (the menu is still black).
        if (_battle != null && WarmupBlocking)
        {
            _battle.Prepare(double.PositiveInfinity);
            BeginBattle(blocking: true);
            if (_battle?.Phase == MenuBattlePhase.Ready)
            {
                WarmModels(double.PositiveInfinity);
                PresentBattle();
            }
        }
    }

    /// <summary>
    /// Sets up the computer players and starts the warm-up. Until it is done the world belongs to the warm-up thread: the
    /// view holds (and nothing under it is processed, e.g. wall models that look up their neighbours), so the starting
    /// bases stand still under the orbiting camera.
    /// </summary>
    private void BeginBattle(bool blocking)
    {
        try
        {
            _view!.Hold = true;
            _view.ProcessMode = ProcessModeEnum.Disabled;
            _battle!.Begin(blocking);
        }
        catch (Exception e)
        {
            GD.PushWarning($"Menu battle on {LevelId}: {e.Message}; plain fly-over.");
            _battle?.Dispose();
            _battle = null;
            DropCombat();
            _view!.Hold = false;
            _view.ProcessMode = ProcessModeEnum.Inherit;
        }
    }

    /// <summary>The combat presenter made for the warm-up, before its battle is shown (see <see cref="WarmEffects"/>).</summary>
    private CombatPresenter EnsureCombat()
    {
        if (_combat == null)
        {
            // Not attached and not processed until the battle is shown: until then the world belongs to the warm-up thread.
            _combat = new CombatPresenter { Name = "Combat", Sounds = false, ProcessMode = ProcessModeEnum.Disabled };
            AddChild(_combat);
        }

        return _combat;
    }

    /// <summary>Frees the combat presenter of a battle that will not be shown.</summary>
    private void DropCombat()
    {
        _combat?.QueueFree();
        _combat = null;
    }

    /// <summary>Main thread, once the warm-up is done: the battle runs in the view, effects on, the director takes the camera.</summary>
    private void PresentBattle()
    {
        if (_battle == null || _view == null || _terrain == null)
            return;
        var started = Time.GetTicksUsec();
        _battle.Attach(_view);
        var combat = EnsureCombat();
        combat.ProcessMode = ProcessModeEnum.Inherit;
        combat.Attach(_view);
        _view.Hold = false;
        _view.ProcessMode = ProcessModeEnum.Inherit;
        _view.SetProcess(true);
        _frozenFrames = 0;
        _view.CatchUp();
        _director = new MenuDirector(_battle, _terrain.SampleHeight, _mapSize, Seed) { Log = PerfLog ? line => GD.Print(line) : null };
        _director.Update(_camera, 0f);
        GD.Print($"Menu battle shown: {_battle.Describe()}; views built in {(Time.GetTicksUsec() - started) / 1000.0:0.0} ms " +
                 $"(models warmed before: {_warmCount} in {_warmMs:0} ms, slowest {_warmWorstMs:0.0} ms; effects: {_effectsWarmed} in {_effectWarmMs:0} ms); first shot {_director.Shot}");
    }

    /// <summary>
    /// Before the battle is shown: builds one model of every unit type, owner and construction state in the world once
    /// and throws it away, a few per frame (at most about 8 ms, or one slow first-time mesh), so the meshes, textures and
    /// materials are cached and creating all views at once only copies them. Returns true when done.
    /// </summary>
    private bool WarmModels(double budgetMs = 8)
    {
        if (_view == null || _battle == null)
            return true;
        _modelsToWarm ??= new Queue<Simulation.Units.Unit>(_battle.World.Units
            .GroupBy(u => (u.TypeId, u.Owner, u.UnderConstruction)).Select(g => g.First()));
        var started = Time.GetTicksUsec();
        while (_modelsToWarm.Count > 0 && (Time.GetTicksUsec() - started) / 1000.0 < budgetMs)
        {
            var one = Time.GetTicksUsec();
            _view.ModelFactory(_modelsToWarm.Dequeue())?.Free();
            var ms = (Time.GetTicksUsec() - one) / 1000.0;
            _warmMs += ms;
            _warmWorstMs = Math.Max(_warmWorstMs, ms);
            _warmCount++;
        }

        return _modelsToWarm.Count == 0;
    }

    /// <summary>
    /// While the menu loads (behind its black fade-in): builds the battle's combat presenter and its reserves of every
    /// effect the factions' weapons and losses can show, the plain flash and beam, and the missile bodies, one of each
    /// shown out of sight below the ground in front of the camera (<see cref="CombatPresenter.WarmUp"/>). The first frame
    /// then builds their particles and compiles their shaders (up to 100 ms per effect kind), which would otherwise stall
    /// the menu at the first shots of the battle.
    /// </summary>
    private void WarmEffects()
    {
        var started = Time.GetTicksUsec();
        _effectsWarmed = EnsureCombat().WarmUp(_battle!.Setup.ComputerSlots.Select(s => s.Faction).ToHashSet(), HiddenSpot());
        _effectWarmMs = (Time.GetTicksUsec() - started) / 1000.0;
    }

    /// <summary>A point a few cells below the ground in the middle of the view: drawn (so shaders compile) but hidden.</summary>
    private Vector3 HiddenSpot() => _lookTarget - Vector3.Up * 8f;

    /// <summary>The backdrop dips to black, the battle appears, and the backdrop comes back (the menu stays visible).</summary>
    private void DipToBattle()
    {
        _dipping = true;
        var layer = new CanvasLayer { Name = "Veil", Layer = 0 };
        AddChild(layer);
        _veil = new ColorRect { Color = new Color(0, 0, 0, 0), MouseFilter = Control.MouseFilterEnum.Ignore };
        _veil.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        layer.AddChild(_veil);
        var quick = RunFlags.Capture;
        var tween = CreateTween();
        tween.TweenProperty(_veil, "color:a", 1f, quick ? 0.05f : 0.45f).SetTrans(Tween.TransitionType.Sine);
        tween.TweenCallback(Callable.From(PresentBattle));
        tween.TweenInterval(quick ? 0.02f : 0.15f);
        tween.TweenProperty(_veil, "color:a", 0f, quick ? 0.05f : 1.1f).SetTrans(Tween.TransitionType.Sine);
        tween.TweenCallback(Callable.From(() =>
        {
            layer.QueueFree();
            _veil = null;
            _dipping = false;
        }));
    }

    /// <summary>Stops the battle (waits for its warm-up thread). Also called when the menu leaves the tree.</summary>
    public override void _ExitTree()
    {
        _battle?.Dispose();
        _battle = null;
    }

    private void SetMapSize(int cellsX, int cellsY)
    {
        _mapSize = new Vector2(cellsX, cellsY);
        _center = new Vector3(cellsX / 2f, 0, cellsY / 2f);
        _radius = Mathf.Min(cellsX, cellsY) * 0.3f;
    }

    public override void _Process(double delta)
    {
        if (!Loaded)
            return;
        if (_battle != null)
        {
            _battle.Pump();
            switch (_battle.Phase)
            {
                case MenuBattlePhase.Preparing:
                    if (_battle.Prepare(8))
                        BeginBattle(blocking: false);
                    break;
                case MenuBattlePhase.Ready when !_dipping:
                    if (WarmModels())
                        DipToBattle();
                    break;
                case MenuBattlePhase.Failed:
                    // The world may be half-stepped: keep the frozen starting state and the orbit.
                    GD.PushWarning($"Menu battle failed in the warm-up: {_battle.Error}");
                    _battle.Dispose();
                    _battle = null;
                    DropCombat();
                    break;
            }
        }

        // Present the first frames (units snap into place), then optionally freeze the simulation.
        if (!Live && _view != null && _view.IsProcessing() && !_view.Hold && ++_frozenFrames > 2)
            _view.SetProcess(false);
        if (_director != null)
            _director.Update(_camera, (float)delta);
        else
            UpdateCamera((float)delta);
        if (PerfLog)
            MeasurePerf(delta);
    }

    /// <summary>
    /// Circles the map centre at a third of the map size, always looking inward over the map (so the horizon is
    /// terrain fading into haze, never the map edge), low enough to feel like a fly-over. The look point is shifted
    /// left so the scenery fills the right side of the screen behind the menu.
    /// </summary>
    private void UpdateCamera(float delta)
    {
        _time += delta;
        _angle += Mathf.Tau / Mathf.Max(OrbitSeconds, 1f) * delta;
        var radius = _radius * (1f + 0.1f * Mathf.Sin(_time * 0.05f));
        var offset = new Vector3(Mathf.Cos(_angle), 0, Mathf.Sin(_angle)) * radius;
        var position = _center + offset;
        // Height over a smoothed ground (sampled around the camera) so hills do not make it jump.
        var ground = 0f;
        for (var i = 0; i < 5; i++)
        {
            var a = i * Mathf.Tau / 5;
            ground = Mathf.Max(ground, Sample(position.X + Mathf.Cos(a) * 6, position.Z + Mathf.Sin(a) * 6));
        }

        position.Y = Mathf.Max(ground, Sample(_center.X, _center.Z)) + 17f + 3f * Mathf.Sin(_time * 0.09f + 1.3f);
        _camera.Position = position;
        var side = new Vector3(-offset.Z, 0, offset.X).Normalized();
        var target = _center - offset * 0.25f + side * radius * 0.22f;
        target.Y = Sample(target.X, target.Z) + 1f;
        _camera.LookAt(target, Vector3.Up);
        _lookTarget = target;
    }

    private float Sample(float x, float z) => _terrain?.SampleHeight(x, z) ?? 0f;

    // ------------------------------------------------------------------ --menu-perf

    private double _perfTime, _perfWorst, _perfFrames, _perfGpu, _perfClock;
    private TimeSpan _perfCpu, _perfAi;
    private int _perfTick;
    private bool _perfStarted;
    private Simulation.Diagnostics.SimProfiler? _perfSim;
    private int _lastTick, _lastViews, _lastNodes, _lastGc;
    private double _lastSim, _lastAi, _perfSimAtWindow;

    /// <summary>
    /// Every 10 s: frames per second, the worst frame, GPU time, simulation and AI time per second, and the process's CPU
    /// time (all threads) as a share of one core. Frames over 50 ms are listed (MENU SPIKE). Unless
    /// <see cref="PerfVsync"/>, VSync and the frame cap are turned off so the frame rate shows the headroom.
    /// </summary>
    private void MeasurePerf(double delta)
    {
        _perfClock += delta;
        if (!_perfStarted)
        {
            _perfStarted = true;
            if (!PerfVsync)
            {
                DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
                Engine.MaxFps = 0;
            }

            RenderingServer.ViewportSetMeasureRenderTime(GetViewport().GetViewportRid(), true);
            StartPerfWindow();
            return;
        }

        // The simulation's own timers (the profiler only measures; it changes nothing in the world).
        if (_perfSim == null && _battle?.Phase == MenuBattlePhase.Running)
            _battle.World.Profiler = _perfSim = new Simulation.Diagnostics.SimProfiler();
        // What happened since the last frame (the frame's own process, its rendering, the next frame's start).
        var running = _battle?.Phase == MenuBattlePhase.Running;
        var frameTick = running ? _battle!.World.Tick : 0;
        var frameAi = _battle?.AiTime.TotalMilliseconds ?? 0;
        var frameSim = _perfSim == null ? 0 : Simulation.Diagnostics.SimProfiler.Milliseconds(_perfSim.PhaseTicks.Sum());
        var frameViews = running ? _view!.Views.Count() : 0;
        var frameNodes = (int)Performance.GetMonitor(Performance.Monitor.ObjectNodeCount);
        var frameGc = GC.CollectionCount(0) + 100 * GC.CollectionCount(1) + 10000 * GC.CollectionCount(2);
        if (delta > 0.05)
            GD.Print(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"MENU SPIKE {delta * 1000:0} ms at {_perfClock:0.0} s, phase {_battle?.Phase.ToString() ?? "fly-over"}: ticks {frameTick - _lastTick}, sim {frameSim - _lastSim:0.0} ms, AI {frameAi - _lastAi:0.0} ms, views {frameViews - _lastViews:+0;-0;0}, nodes {frameNodes - _lastNodes:+0;-0;0}, gc {frameGc - _lastGc}"));
        (_lastTick, _lastSim, _lastAi, _lastViews, _lastNodes, _lastGc) = (frameTick, frameSim, frameAi, frameViews, frameNodes, frameGc);
        _perfTime += delta;
        _perfFrames++;
        _perfWorst = Math.Max(_perfWorst, delta);
        _perfGpu += RenderingServer.ViewportGetMeasuredRenderTimeGpu(GetViewport().GetViewportRid());
        if (_perfTime < 10)
            return;
        var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
        var ai = _battle?.AiTime ?? TimeSpan.Zero;
        var tick = _battle?.Phase == MenuBattlePhase.Running ? _battle.World.Tick : _perfTick;
        var sim = frameSim - _perfSimAtWindow;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        GD.Print(string.Create(culture, $"MENU PERF {_perfFrames / _perfTime:0} FPS, worst frame {_perfWorst * 1000:0.0} ms, gpu {_perfGpu / _perfFrames:0.00} ms/frame, ") +
                 string.Create(culture, $"sim {sim / _perfTime:0.0} ms/s, AI {(ai - _perfAi).TotalMilliseconds / _perfTime:0.0} ms/s ({tick - _perfTick} ticks), ") +
                 string.Create(culture, $"process CPU {(cpu - _perfCpu).TotalSeconds / _perfTime * 100:0}% of one core, ") +
                 $"phase {_battle?.Phase.ToString() ?? "fly-over"}, shot {_director?.Shot ?? "orbit"}{(_director != null ? $" bearing {_director.Bearing:0}" : "")}" +
                 (_battle?.Phase == MenuBattlePhase.Running ? $", entities {_battle.World.Units.Count}" : ""));
        StartPerfWindow();
    }

    private void StartPerfWindow()
    {
        _perfTime = _perfFrames = _perfWorst = _perfGpu = 0;
        _perfCpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
        _perfAi = _battle?.AiTime ?? TimeSpan.Zero;
        _perfTick = _battle?.Phase == MenuBattlePhase.Running ? _battle.World.Tick : 0;
        _perfSimAtWindow = _perfSim == null ? 0 : Simulation.Diagnostics.SimProfiler.Milliseconds(_perfSim.PhaseTicks.Sum());
    }
}
