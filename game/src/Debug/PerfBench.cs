using System.Diagnostics;
using System.Globalization;
using Earth2150.AI;
using Earth2150.Camera;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Diagnostics;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// DEBUG ONLY (scene res://scenes/debug/PerfBench.tscn): large-game performance benchmark with computer players in every
/// slot. Two modes, both run hidden:
/// <para>Headless sim/AI benchmark (per-tick sim and AI time with avg/p95/max, per-phase sim breakdown, pathfinding,
/// allocations and GC per window, and state hashes for determinism checks):</para>
///   godot --path game --headless res://scenes/debug/PerfBench.tscn -- --no-save --level=_Skirmish13 --minutes=25
///     [--seed=2150] [--difficulty=Hard] [--window=300 (seconds per report window)] [--hash-every=60 (seconds)]
///     [--skirmish=SPEC (as in Main)] [--no-profile (plain Step without phase timers)]
///     [--verify-spatial (check every indexed enemy search against the full scan)] [--ai-profile (time per AI decision phase)]
///     [--spike-ms=40 (print ticks slower than this with their top phases and path work)] [--list-maps (skirmish maps by size)]
/// <para>Visual frame-time benchmark (Main scene with HUD, fog, minimap and lights; the sim is fast-forwarded first and
/// the local player gets a computer player too):</para>
///   godot --path game --position -32000,-32000 res://scenes/debug/PerfBench.tscn -- --capture --no-save --visual
///     "--skirmish=SPEC" (or --level=ID --ai=hard) --warp=1200 [--frames=300] [--shots=DIR] [--fog=off]
///     [--node-types (node classes in the unit views, the cost of a position write, the trees of the most common unit
///     types and the visible geometry in the views)] [--diag-no-shadows] [--diag-hide-models] [--diag-hide-glows]
///     [--diag-no-glows] [--diag-no-light-nodes] [--diag-max-lights=N] [--diag-unit-lights=off] (the unit lights' cost)
///     [--diag-check-lights] (the transform the flares and beams are drawn from against the engine's model transform;
///     the check adds to the process time, so its runs are not timed)
///     [--no-far-models] [--no-mesh-batching] [--no-animation-driver] (the render optimisations off, for A/B runs)
///     [--frame-probe=SECONDS] (Debug/FrameProbe: per-class frame split and spikes; its windows follow the stages)
///   It measures frame time (process, GPU), draw calls and objects at whole-map zoom and close to the busiest fight, plus
///   the time the simulation view spends presenting its views and how many views draw their far model.
/// </summary>
public partial class PerfBench : Node
{
    private readonly Dictionary<string, string> _args = new(StringComparer.OrdinalIgnoreCase);
    private SimWorld _world = null!;
    private readonly List<AiPlayer> _ais = [];
    private SimProfiler? _profiler;
    private int _endTick, _windowTicks, _hashTicks;
    private bool _done;

    // Current window.
    private readonly List<double> _simMs = [], _aiMs = [], _totalMs = [];
    private readonly List<double> _allSimMs = [], _allAiMs = [], _allTotalMs = [];
    private readonly long[] _phaseTicks = new long[SimProfiler.PhaseNames.Length];
    private long _pathTicks, _pathExpanded, _allocSim, _allocAi, _oreTicks;
    private int _pathSearches, _maxUnits, _maxProjectiles, _oreSearches;
    private int[] _gcAtWindow = new int[3];
    private TimeSpan _gcPauseAtWindow;
    private int _windowStart;
    private int _spikesShown;
    private double _spikeMs = 40;

    public override void _Ready()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            var trimmed = arg.TrimStart('-');
            var eq = trimmed.IndexOf('=');
            _args[eq < 0 ? trimmed : trimmed[..eq]] = eq < 0 ? "" : trimmed[(eq + 1)..];
        }

        if (_args.ContainsKey("visual"))
        {
            StartVisual();
            return;
        }

        if (!GameAssets.Mount(_args.GetValueOrDefault("game-dir"), out var error))
        {
            GD.PushError(error);
            GetTree().Quit(1);
            return;
        }

        Menu.SkirmishSettings? skirmish = null;
        if (_args.GetValueOrDefault("skirmish") is { Length: > 0 } spec && !Menu.SkirmishSettings.TryParse(spec, out skirmish))
            GD.PushError($"Bad --skirmish spec '{spec}'");
        if (_args.ContainsKey("list-maps"))
        {
            foreach (var m in Menu.LevelCatalog.Skirmish.OrderByDescending(m => m.Width * m.Height).ThenByDescending(m => m.StartPositions.Count))
                GD.Print($"MAP {m.Id} '{m.Name}' {m.Width}x{m.Height} starts {m.StartPositions.Count}: " +
                         string.Join(" ", m.StartPositions.Select(p => $"p{p.Index}(race {p.Race})")));
            GetTree().Quit();
            return;
        }

        var root = new Node3D { Name = "Level" };
        AddChild(root);
        var seed = ulong.Parse(_args.GetValueOrDefault("seed", "2150"));
        var load = Stopwatch.StartNew();
        var level = LevelLoader.Load(skirmish?.LevelId ?? _args.GetValueOrDefault("level", "_Skirmish8"), root, seed: seed, skirmish: skirmish);
        _world = level.World;
        GD.Print($"BENCH level {level.Id} '{GameAssets.Translate(level.Land.Name)}' {_world.Nav.Width}x{_world.Nav.Height} loaded in {load.Elapsed.TotalSeconds:0.0}s, " +
                 $"{_world.Units.Count} entities");

        var difficulty = Enum.Parse<AiDifficulty>(_args.GetValueOrDefault("difficulty", "Hard"), ignoreCase: true);
        var players = _world.Units.Select(u => u.Owner).Where(o => o != SimWorld.NeutralOwner).Distinct().Order().ToList();
        if (skirmish != null)
            players = players.Where(p => skirmish.Slot(p)?.IsActive == true).ToList();
        foreach (var player in players)
        {
            if (SkirmishAI.FactionOf(_world, player) is not { } faction)
                continue;
            var host = new SkirmishAI(_world, player, faction, skirmish?.Slot(player)?.Difficulty ?? difficulty, (int)seed + player);
            if (!_args.ContainsKey("no-ai-scripts"))
                host.StartSkirmishScript(); // the original's computer-player script of the level, as in Main
            AddChild(host);
            host.SetProcess(false); // this driver updates the brains itself, right after each step
            host.Brain.ProfilePhases = _args.ContainsKey("ai-profile");
            _ais.Add(host.Brain);
        }

        if (skirmish == null)
        {
            foreach (var ai in _ais)
                ai.Opponents = _ais.Select(a => a.Player).Where(p => p != ai.Player).ToHashSet();
        }

        GD.Print($"BENCH players {string.Join(" ", _ais.Select(a => $"P{a.Player}/{a.Catalog.Faction}/{a.Difficulty}"))}");
        SimWorld.VerifySpatialSearches = _args.ContainsKey("verify-spatial");
        if (!_args.ContainsKey("no-profile"))
            _world.Profiler = _profiler = new SimProfiler();
        _endTick = (int)(double.Parse(_args.GetValueOrDefault("minutes", "25"), CultureInfo.InvariantCulture) * 60 * SimWorld.TicksPerSecond);
        _windowTicks = int.Parse(_args.GetValueOrDefault("window", "300")) * SimWorld.TicksPerSecond;
        _hashTicks = int.Parse(_args.GetValueOrDefault("hash-every", "60")) * SimWorld.TicksPerSecond;
        _spikeMs = double.Parse(_args.GetValueOrDefault("spike-ms", "40"), CultureInfo.InvariantCulture);
        StartWindow();
    }

    public override void _Process(double delta)
    {
        if (_args.ContainsKey("visual"))
        {
            ProcessVisual(delta);
            return;
        }

        if (_done || _world == null)
            return;
        var budget = Stopwatch.StartNew();
        while (budget.ElapsedMilliseconds < 500)
        {
            if (_world.Tick >= _endTick || (_world.Tick % 200 == 0 && _world.Tick > 0 && AlivePlayers() <= 1))
            {
                Finish();
                return;
            }

            _profiler?.Reset();
            var allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var t0 = Stopwatch.GetTimestamp();
            _world.Step();
            var t1 = Stopwatch.GetTimestamp();
            var allocMid = GC.GetAllocatedBytesForCurrentThread();
            foreach (var ai in _ais)
                UpdateAi(ai);
            var t2 = Stopwatch.GetTimestamp();
            _allocSim += allocMid - allocBefore;
            _allocAi += GC.GetAllocatedBytesForCurrentThread() - allocMid;

            var sim = SimProfiler.Milliseconds(t1 - t0);
            var aiMs = SimProfiler.Milliseconds(t2 - t1);
            _simMs.Add(sim);
            _aiMs.Add(aiMs);
            _totalMs.Add(sim + aiMs);
            if (_profiler != null)
            {
                for (var i = 0; i < _phaseTicks.Length; i++)
                    _phaseTicks[i] += _profiler.PhaseTicks[i];
                _pathTicks += _profiler.PathTicks;
                _pathSearches += _profiler.PathSearches;
                _pathExpanded += _profiler.PathExpanded;
                _oreTicks += _profiler.OreSearchTicks;
                _oreSearches += _profiler.OreSearches;
            }

            if (_profiler != null && sim >= _spikeMs && _spikesShown < 40)
            {
                _spikesShown++;
                var top = _profiler.PhaseTicks.Select((t, i) => (Name: SimProfiler.PhaseNames[i], Ms: SimProfiler.Milliseconds(t)))
                    .OrderByDescending(p => p.Ms).Take(3);
                GD.Print(string.Create(CultureInfo.InvariantCulture,
                    $"SPIKE t={Clock(_world.Tick)} tick={_world.Tick} sim {sim:0.0} ms ai {aiMs:0.0} ms: {string.Join(", ", top.Select(p => $"{p.Name} {p.Ms:0.0}"))}; " +
                    $"paths {_profiler.PathSearches} ({SimProfiler.Milliseconds(_profiler.PathTicks):0.0} ms, {_profiler.PathExpanded} nodes), ore {_profiler.OreSearches}"));
            }

            _maxUnits = Math.Max(_maxUnits, _world.Units.Count);
            _maxProjectiles = Math.Max(_maxProjectiles, _world.Projectiles.Count);
            if (_world.Tick % _hashTicks == 0)
                GD.Print($"HASH t={Clock(_world.Tick)} tick={_world.Tick} hash={_world.StateHash():X16} units={_world.Units.Count}");
            if (_world.Tick - _windowStart >= _windowTicks)
            {
                ReportWindow();
                StartWindow();
            }
        }
    }

    private readonly Dictionary<AiPlayer, Dictionary<string, double>> _phasesBefore = [];
    private int _aiSpikesShown;

    /// <summary>One computer player's update; a slow one (over --spike-ms) prints an AI SPIKE line with its phases (--ai-profile).</summary>
    private void UpdateAi(AiPlayer ai)
    {
        if (ai.ProfilePhases)
        {
            if (!_phasesBefore.TryGetValue(ai, out var copy))
                _phasesBefore[ai] = copy = [];
            copy.Clear();
            foreach (var (phase, ms) in ai.PhaseTimes)
                copy[phase] = ms;
        }

        var start = Stopwatch.GetTimestamp();
        ai.Update();
        var elapsed = SimProfiler.Milliseconds(Stopwatch.GetTimestamp() - start);
        if (elapsed < _spikeMs || _aiSpikesShown >= 40)
            return;
        _aiSpikesShown++;
        var phases = ai.ProfilePhases
            ? string.Join(", ", ai.PhaseTimes.Select(p => (p.Key, Ms: p.Value - _phasesBefore[ai].GetValueOrDefault(p.Key))).Where(p => p.Ms >= 0.5)
                .OrderByDescending(p => p.Ms).Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Key} {p.Ms:0.0}")))
            : "(phases with --ai-profile)";
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"AI SPIKE t={Clock(_world.Tick)} tick={_world.Tick} P{ai.Player}/{ai.Difficulty} {elapsed:0.0} ms: {phases}; GC gen0 {GC.CollectionCount(0)} gen2 {GC.CollectionCount(2)}"));
    }

    private int AlivePlayers() => _world.Units.Where(u => u.Owner >= 0 && u.Stats.Works is not (Simulation.Units.WorksKind.Wall or Simulation.Units.WorksKind.Bridge))
        .Select(u => u.Owner).Distinct().Count();

    private void StartWindow()
    {
        _windowStart = _world.Tick;
        _simMs.Clear();
        _aiMs.Clear();
        _totalMs.Clear();
        Array.Clear(_phaseTicks);
        _pathTicks = _pathExpanded = _allocSim = _allocAi = _oreTicks = 0;
        _pathSearches = _maxUnits = _maxProjectiles = _oreSearches = 0;
        _gcAtWindow = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
        _gcPauseAtWindow = GC.GetTotalPauseDuration();
    }

    private static (double Avg, double P95, double P99, double Max) Stats(List<double> values)
    {
        if (values.Count == 0)
            return (0, 0, 0, 0);
        var sorted = values.Order().ToList();
        return (values.Average(), sorted[(int)(0.95 * (sorted.Count - 1))], sorted[(int)(0.99 * (sorted.Count - 1))], sorted[^1]);
    }

    private static double Median(List<double> values) => values.Count == 0 ? 0 : values.Order().ElementAt(values.Count / 2);

    private static string Format((double Avg, double P95, double P99, double Max) s) =>
        string.Create(CultureInfo.InvariantCulture, $"avg {s.Avg:0.00} p95 {s.P95:0.00} p99 {s.P99:0.00} max {s.Max:0.0}");

    private void ReportWindow()
    {
        var ticks = Math.Max(_simMs.Count, 1);
        var army = _world.Units.Count(u => !u.IsStructure && u.Owner >= 0);
        GD.Print($"WINDOW {Clock(_windowStart)}-{Clock(_world.Tick)} entities {_world.Units.Count} (max {_maxUnits}), mobile {army}, projectiles max {_maxProjectiles}");
        GD.Print($"  sim   ms/tick {Format(Stats(_simMs))}");
        GD.Print($"  ai    ms/tick {Format(Stats(_aiMs))}");
        GD.Print($"  total ms/tick {Format(Stats(_totalMs))}");
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"  alloc sim {_allocSim / 1024.0 / ticks:0.0} KB/tick, ai {_allocAi / 1024.0 / ticks:0.0} KB/tick; GC gen0 {GC.CollectionCount(0) - _gcAtWindow[0]} gen1 {GC.CollectionCount(1) - _gcAtWindow[1]} gen2 {GC.CollectionCount(2) - _gcAtWindow[2]}, pause {(GC.GetTotalPauseDuration() - _gcPauseAtWindow).TotalMilliseconds:0} ms"));
        if (_profiler != null)
        {
            var phases = _phaseTicks.Select((t, i) => (Name: SimProfiler.PhaseNames[i], Ms: SimProfiler.Milliseconds(t) / ticks))
                .Where(p => p.Ms >= 0.005).OrderByDescending(p => p.Ms);
            GD.Print("  phases ms/tick " + string.Join(", ", phases.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Name} {p.Ms:0.000}"))));
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"  paths {_pathSearches / (double)ticks:0.00}/tick, {SimProfiler.Milliseconds(_pathTicks) / ticks:0.000} ms/tick, {(_pathSearches > 0 ? _pathExpanded / _pathSearches : 0)} nodes/search; " +
                $"ore searches {_oreSearches / (double)ticks:0.00}/tick, {SimProfiler.Milliseconds(_oreTicks) / ticks:0.000} ms/tick"));
        }

        _allSimMs.AddRange(_simMs);
        _allAiMs.AddRange(_aiMs);
        _allTotalMs.AddRange(_totalMs);
    }

    private void Finish()
    {
        _done = true;
        if (_world.Tick > _windowStart)
            ReportWindow();
        GD.Print($"HASH t={Clock(_world.Tick)} tick={_world.Tick} hash={_world.StateHash():X16} units={_world.Units.Count} (end)");
        GD.Print($"BENCH END t={Clock(_world.Tick)} sim {Format(Stats(_allSimMs))} | ai {Format(Stats(_allAiMs))} | total {Format(Stats(_allTotalMs))}");
        var lateFrom = Math.Max(0, _allSimMs.Count - 10 * 60 * SimWorld.TicksPerSecond);
        GD.Print($"BENCH LATE (last 10 min) sim {Format(Stats(_allSimMs.Skip(lateFrom).ToList()))} | ai {Format(Stats(_allAiMs.Skip(lateFrom).ToList()))} | " +
                 $"total {Format(Stats(_allTotalMs.Skip(lateFrom).ToList()))}");
        foreach (var ai in _ais.Where(a => a.ProfilePhases))
            GD.Print($"AI PHASES P{ai.Player}: " + string.Join(", ", ai.PhaseTimes.OrderByDescending(t => t.Value).Take(8).Select(t => $"{t.Key} {t.Value:0} ms")));
        GetTree().Quit();
    }

    private static string Clock(int tick) => $"{tick / SimWorld.TicksPerSecond / 60:00}:{tick / SimWorld.TicksPerSecond % 60:00}";

    // ------------------------------------------------------------------------------------------------ visual benchmark

    private Node? _main;
    private SimulationView? _view;
    private RtsCamera? _camera;
    private int _frame, _stageFrame, _stage;
    private readonly List<double> _frameMs = [], _processMs = [], _gpuMs = [], _cpuRenderMs = [], _setupMs = [], _drawMs = [];
    private readonly List<double> _drawCalls = [], _objects = [], _primitives = [];
    private long _gcFrameStart, _gc2FrameStart;
    private TimeSpan _pauseStart;

    private void StartVisual()
    {
        // Diagnosis of the unit lights' cost (issue #22): rigs without flares and beams, or without real light nodes.
        Atmosphere.UnitLights.DiagNoGlows = _args.ContainsKey("diag-no-glows");
        Atmosphere.UnitLights.DiagNoLightNodes = _args.ContainsKey("diag-no-light-nodes");
        Atmosphere.UnitLights.TimeFill = true; // the LIGHTS line
        // Main reads the same command line (--level, --ai, --fog, --capture ...).
        _main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
        AddChild(_main);
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        Engine.MaxFps = 0;
        RenderingServer.ViewportSetMeasureRenderTime(GetViewport().GetViewportRid(), true);
        // The process time of a frame: from this node, which runs first, to the start of rendering. (Godot's TIME_PROCESS
        // monitor is the slowest frame of the last second, not the frame's own.)
        ProcessPriority = int.MinValue + 1;
        RenderingServer.FramePreDraw += OnPreDraw;
        RenderingServer.FramePostDraw += OnPostDraw;
    }

    private long _processStart, _processEnd, _drawEnd;
    private int _lightCheckViews;
    private float _lightCheckWorst;
    private Simulation.Units.Unit? _lightCheckWorstUnit;

    private void OnPreDraw() => _processEnd = Stopwatch.GetTimestamp();

    /// <summary>
    /// The end of the frame's drawing: the time from the start of drawing includes the renderer's own updates of moved
    /// instances and lights, which the viewport's measured CPU time leaves out (issue #22).
    /// </summary>
    private void OnPostDraw() => _drawEnd = Stopwatch.GetTimestamp();

    public override void _ExitTree()
    {
        if (!_args.ContainsKey("visual"))
            return;
        RenderingServer.FramePreDraw -= OnPreDraw;
        RenderingServer.FramePostDraw -= OnPostDraw;
    }

    private static bool IsSimulationSide(Delegate handler)
    {
        for (var type = handler.Target?.GetType() ?? handler.Method.DeclaringType; type != null; type = type.DeclaringType)
        {
            if (type == typeof(CombatPresenter) || type == typeof(Audio.VoicePresenter) || type == typeof(UI.GameHud))
                return false;
        }

        return true;
    }

    private void ProcessVisual(double delta)
    {
        // The previous frame's process time (this node runs first in every frame).
        var processMs = _processEnd > _processStart ? Stopwatch.GetElapsedTime(_processStart, _processEnd).TotalMilliseconds : 0;
        var drawMs = _drawEnd > _processEnd ? Stopwatch.GetElapsedTime(_processEnd, _drawEnd).TotalMilliseconds : 0;
        _processStart = Stopwatch.GetTimestamp();
        _frame++;
        if (_frame == 2)
        {
            _view = _main!.GetNodeOrNull<SimulationView>("Simulation");
            _camera = _main.GetChildren().OfType<RtsCamera>().FirstOrDefault();
            if (_view == null || _camera == null)
            {
                GD.PushError("PerfBench: no simulation view or camera in Main");
                GetTree().Quit(1);
                return;
            }

            _world = _view.World;
            // The local player plays too (all slots are computer players).
            if (_view.LocalPlayer is { } local && SkirmishAI.FactionOf(_world, local) is { } faction &&
                !_main.GetChildren().OfType<SkirmishAI>().Any(a => a.Player == local))
            {
                var host = new SkirmishAI(_world, local, faction, Enum.Parse<AiDifficulty>(_args.GetValueOrDefault("ai", "hard"), ignoreCase: true));
                _main.AddChild(host);
                host.Attach(_view);
            }

            // Diagnosis of the unit lights' cost (issue #22): --diag-max-lights=N caps the real lights (0: built, never on),
            // --diag-unit-lights=off is the options menu's switch (the settings file is read before this frame).
            if (_args.GetValueOrDefault("diag-max-lights") is { Length: > 0 } maxLights)
                Atmosphere.EnvironmentSettings.MaxUnitLights = int.Parse(maxLights, CultureInfo.InvariantCulture);
            if (_args.GetValueOrDefault("diag-unit-lights") is { } unitLights && unitLights.Equals("off", StringComparison.OrdinalIgnoreCase))
                Atmosphere.EnvironmentSettings.UnitLights = false;

            var warpTicks = _warpTicks = int.Parse(_args.GetValueOrDefault("warp", "1200")) * SimWorld.TicksPerSecond;
            var warp = Stopwatch.StartNew();
            _view.Hold = true;
            while (_world.Tick < warpTicks)
                _view.StepHeadless(IsSimulationSide);
            _view.Hold = false;
            _view.CatchUp();
            GD.Print($"VISUAL warped to {Clock(_world.Tick)} in {warp.Elapsed.TotalSeconds:0.0}s: {_world.Units.Count} entities, " +
                     $"{_world.Units.Count(u => !u.IsStructure && u.Owner >= 0)} mobile, hash {_world.StateHash():X16}");
            _world.Profiler = _profiler = new SimProfiler();
            // Diagnosis: --diag-no-shadows turns off the sun's shadows (is the frame bound by shadow rendering?).
            if (_args.ContainsKey("diag-no-shadows"))
            {
                foreach (var light in GetTree().Root.FindChildren("*", nameof(DirectionalLight3D), true, false).OfType<DirectionalLight3D>())
                    light.ShadowEnabled = false;
            }

            // Scene size per unit view (every node in a view's subtree is touched when its transform changes).
            var counts = new Dictionary<string, (int Views, int Nodes)>();
            foreach (var view in _view.Views)
            {
                var kind = view.Unit.IsStructure ? "structure" : "mobile";
                var c = counts.GetValueOrDefault(kind);
                counts[kind] = (c.Views + 1, c.Nodes + CountNodes(view));
            }

            GD.Print("VISUAL nodes per view: " + string.Join(", ", counts.Select(c => $"{c.Key} {c.Value.Nodes / (double)Math.Max(c.Value.Views, 1):0.0} ({c.Value.Views} views)")));
            if (_args.ContainsKey("node-types"))
            {
                var types = new Dictionary<string, int>();
                void Count(Node node)
                {
                    types[node.GetClass()] = types.GetValueOrDefault(node.GetClass()) + 1;
                    foreach (var child in node.GetChildren())
                        Count(child);
                }

                var mobile = _view.Views.Where(v => !v.Unit.IsStructure).ToList();
                foreach (var view in mobile)
                    Count(view);
                GD.Print("VISUAL node types in mobile views: " + string.Join(", ", types.OrderByDescending(t => t.Value).Select(t => $"{t.Key} {t.Value}")));
                // Cost of one position write per mobile view (as Present does for moving units).
                var watch = Stopwatch.StartNew();
                for (var round = 0; round < 10; round++)
                {
                    foreach (var view in mobile)
                        view.OffsetPosition(new Vector3(0, round % 2 == 0 ? 0.001f : -0.001f, 0));
                }

                GD.Print($"VISUAL position write: {watch.Elapsed.TotalMilliseconds * 1000 / (10.0 * Math.Max(mobile.Count, 1)):0.0} us per mobile view");
                // One view per unit type, most common first: its node tree (what each model is made of).
                foreach (var group in mobile.GroupBy(v => v.Unit.TypeId).OrderByDescending(g => g.Count()).Take(6))
                {
                    GD.Print($"VISUAL tree of {group.Key} ({group.Count()} views):");
                    void Dump(Node node, string indent)
                    {
                        var metas = string.Join(",", node.GetMetaList().Select(m => m.ToString()));
                        var surfaces = node is MeshInstance3D { Mesh: { } m } ? $" surfaces {m.GetSurfaceCount()}" : "";
                        GD.Print($"  {indent}{node.Name} [{node.GetClass()}]{surfaces}{(metas.Length > 0 ? " meta " + metas : "")}");
                        foreach (var child in node.GetChildren())
                            Dump(child, indent + "  ");
                    }

                    Dump(group.First(), "");
                }
            }

            BeginStage(0);
            return;
        }

        if (_view == null || _stage >= 2)
            return;
        // Diagnosis: --diag-hide-models hides every unit model (views still move): the render share of the models.
        if (_args.ContainsKey("diag-hide-models"))
        {
            foreach (var view in _view.Views)
            {
                if (view.Model is { Visible: true } model)
                    model.Visible = false;
            }

            // The flares and beams belong to the models in older runs' numbers, so they go too (once).
            if (_stageFrame == 30)
                Atmosphere.EnvironmentController.Instance?.Lights.DiagHideGlows();
        }

        // Check: --diag-check-lights compares the transform the unit lights draw from (UnitView.ModelTransform) with the
        // engine's model transform for every view presented last frame (this node runs first, before the views move), in
        // the measured frames only (after the warm-up).
        if (_args.ContainsKey("diag-check-lights") && _stageFrame >= 60)
        {
            var root = _view.GlobalTransform;
            foreach (var view in _view.Views)
            {
                if (view.Model is not { } model || !view.PresentedIn(_view.PresentFrame) || !(view.OnScreen || view.MovedAfterPresent))
                    continue;
                var mirror = root * view.ModelTransform;
                var engine = model.GlobalTransform;
                var error = Math.Max((mirror.Origin - engine.Origin).Length(),
                    Math.Max((mirror.Basis.X - engine.Basis.X).Length(), Math.Max((mirror.Basis.Y - engine.Basis.Y).Length(), (mirror.Basis.Z - engine.Basis.Z).Length())));
                _lightCheckViews++;
                if (error > _lightCheckWorst)
                {
                    _lightCheckWorst = error;
                    _lightCheckWorstUnit = view.Unit;
                }
            }
        }

        // Diagnosis: --diag-hide-glows hides the headlight flares and beams (UnitLights; still filled every frame).
        if (_args.ContainsKey("diag-hide-glows") && _stageFrame == 30)
            Atmosphere.EnvironmentController.Instance?.Lights.DiagHideGlows();

        _stageFrame++;
        if (_stageFrame <= 60)
        {
            // The measured frames record the previous frame's process time, so the lights' fill and hand-over times of the
            // frames before this one are dropped (the LIGHTS line covers the same frames as the MEDIAN line).
            if (_stageFrame == 60)
                Atmosphere.EnvironmentController.Instance?.Lights.TakeFillTimes();
            _view.PresentTime = TimeSpan.Zero;
            Rendering.MeshAnimation.ProcessTime = TimeSpan.Zero;
            Rendering.MeshAnimation.PosesApplied = 0;
            return; // warm-up: new models, shaders, effects
        }
        _frameMs.Add(delta * 1000);
        _drawMs.Add(drawMs);
        _processMs.Add(processMs);
        _gpuMs.Add(RenderingServer.ViewportGetMeasuredRenderTimeGpu(GetViewport().GetViewportRid()));
        _cpuRenderMs.Add(RenderingServer.ViewportGetMeasuredRenderTimeCpu(GetViewport().GetViewportRid()));
        // The frame setup's CPU time is shared by the viewports; it holds the updates of moved instances and lights that the
        // viewport's measured render CPU time leaves out.
        _setupMs.Add(RenderingServer.GetFrameSetupTimeCpu());
        _drawCalls.Add(Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame));
        _objects.Add(Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame));
        _primitives.Add(Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame));
        if (_stageFrame < 60 + int.Parse(_args.GetValueOrDefault("frames", "300")))
            return;

        var name = _stage == 0 ? "whole-map" : "close";
        var fps = 1000.0 / _frameMs.Average();
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"FRAME {name} t={Clock(_world.Tick)} entities {_world.Units.Count}: {fps:0} FPS | frame {Format(Stats(_frameMs))}, over 33 ms {_frameMs.Count(f => f > 33.3)}, over 50 ms {_frameMs.Count(f => f > 50)} | process {Format(Stats(_processMs))} | " +
            $"gpu avg {_gpuMs.Average():0.00} | render cpu avg {_cpuRenderMs.Average():0.00} | draw calls {_drawCalls.Average():0} objects {_objects.Average():0} " +
            $"primitives {_primitives.Average() / 1000:0}k | GC gen0 {GC.CollectionCount(0) - _gcFrameStart} gen2 {GC.CollectionCount(2) - _gc2FrameStart} pause {(GC.GetTotalPauseDuration() - _pauseStart).TotalMilliseconds:0} ms | " +
            $"sim {SimProfiler.Milliseconds(_profiler!.PhaseTicks.Sum()) / Math.Max(1, _world.Tick - _stageTick):0.00} ms/tick | present {_view!.PresentTime.TotalMilliseconds / Math.Max(1, _frameMs.Count):0.00} ms/frame, animations {Rendering.MeshAnimation.ProcessTime.TotalMilliseconds / Math.Max(1, _frameMs.Count):0.00} ms/frame ({Rendering.MeshAnimation.PosesApplied / Math.Max(1, _frameMs.Count)} poses) | views on screen {_view!.ViewsOnScreen}, detail step {_view.DetailStep}, far models {_view.Views.Count(v => v.ShowsFarModel)} ({FarModels.Count} meshes built in {FarModels.BuildTime.TotalMilliseconds:0} ms), " +
            $"visible meshes {_view.Views.Where(v => v.Visible).Sum(v => v.FindChildren("*", nameof(MeshInstance3D), true, false).Count(m => ((MeshInstance3D)m).IsVisibleInTree()))}"));
        // Medians resist the bursts of other programs sharing the machine better than the averages.
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"MEDIAN {name}: frame {Median(_frameMs):0.00} process {Median(_processMs):0.00} draw {Median(_drawMs):0.00} gpu {Median(_gpuMs):0.00} render cpu {Median(_cpuRenderMs):0.00} setup {Median(_setupMs):0.00}"));
        if (Atmosphere.EnvironmentController.Instance is { } environment)
            GD.Print($"LIGHTS {name}: {environment.Lights.DescribeForBench()}; {environment.Lights.TakeFillTimes()}");
        if (_args.ContainsKey("diag-check-lights"))
        {
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"LIGHTS CHECK {name}: {_lightCheckViews} view frames, worst difference {_lightCheckWorst:0.000000} ({(_lightCheckWorstUnit is { } worst ? $"{worst.TypeId} #{worst.Id}" : "-")})"));
            _lightCheckViews = 0;
            _lightCheckWorst = 0;
            _lightCheckWorstUnit = null;
        }
        if (_args.ContainsKey("node-types"))
        {
            // Visible geometry in the unit views by node name (what is drawn besides the models).
            var names = _view!.Views.Where(v => v.Visible).SelectMany(v => v.FindChildren("*", nameof(GeometryInstance3D), true, false))
                .OfType<GeometryInstance3D>().Where(g => g.IsVisibleInTree()).GroupBy(g => $"{g.Name}/{g.GetParent()?.Name}/{g.GetClass()}")
                .OrderByDescending(g => g.Count()).Take(15);
            GD.Print("VISUAL visible geometry: " + string.Join(", ", names.Select(g => $"{g.Key} {g.Count()}")));
        }

        if (_args.GetValueOrDefault("shots") is { Length: > 0 } dir)
        {
            System.IO.Directory.CreateDirectory(dir);
            GetViewport().GetTexture().GetImage().SavePng(System.IO.Path.Combine(dir, $"bench_{name}.png"));
        }

        BeginStage(_stage + 1);
        if (_stage >= 2)
            GetTree().Quit();
    }

    private int _stageTick, _warpTicks;

    private static int CountNodes(Node node)
    {
        var count = 1;
        foreach (var child in node.GetChildren())
            count += CountNodes(child);
        return count;
    }

    private void BeginStage(int stage)
    {
        _stage = stage;
        _stageFrame = 0;
        _frameMs.Clear();
        _processMs.Clear();
        _drawMs.Clear();
        _gpuMs.Clear();
        _cpuRenderMs.Clear();
        _setupMs.Clear();
        _drawCalls.Clear();
        _objects.Clear();
        _primitives.Clear();
        _gcFrameStart = GC.CollectionCount(0);
        _gc2FrameStart = GC.CollectionCount(2);
        _pauseStart = GC.GetTotalPauseDuration();
        _profiler?.Reset();
        if (_view != null)
            _view.PresentTime = TimeSpan.Zero;
        Rendering.MeshAnimation.ProcessTime = TimeSpan.Zero;
        Rendering.MeshAnimation.PosesApplied = 0;
        _stageTick = _world.Tick;
        if (stage < 2)
        {
            GD.Print($"STAGE {(stage == 0 ? "whole-map" : "close")} begins (pid {OS.GetProcessId()})");
            FrameProbe.Flush(stage == 0 ? "warp" : "whole-map");
        }
        else
        {
            FrameProbe.Flush("close");
        }
        if (stage == 0)
        {
            var w = _world.Nav.Width;
            var h = _world.Nav.Height;
            _camera!.LookAtPoint(new Vector3(w / 2f, 0, h / 2f), _camera.MaxDistance);
        }
        else if (stage == 1)
        {
            // The close-up starts at the same game moment in every run (warp + 60 s): the whole-map stage takes fewer game
            // seconds when it runs faster, and the fight would otherwise be at a different point.
            var closeTick = _warpTicks + 60 * SimWorld.TicksPerSecond;
            if (_world.Tick < closeTick)
            {
                _view!.Hold = true;
                while (_world.Tick < closeTick)
                    _view.StepHeadless(IsSimulationSide);
                _view.Hold = false;
                _view.CatchUp();
            }

            _profiler?.Reset();
            _stageTick = _world.Tick;
            // The busiest fight: the armed unit with the most enemy armed units around it.
            var armed = _world.Units.Where(u => !u.IsStructure && u.Weapons.Count > 0 && u.Owner >= 0).ToList();
            var focus = armed.OrderByDescending(u => armed.Count(o => o.Owner != u.Owner && (o.Position - u.Position).LengthSquared.ToFloat() < 144f))
                .ThenBy(u => u.Id).FirstOrDefault()?.Position.Cell ?? _world.Units.First(u => u.Owner >= 0).Position.Cell;
            _camera!.LookAtPoint(new Vector3(focus.X + 0.5f, 0, focus.Y + 0.5f), 28);
        }
    }
}
