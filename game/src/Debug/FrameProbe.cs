using System.Diagnostics;
using System.Globalization;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// DEBUG ONLY: <c>--frame-probe[=SECONDS]</c> finds frame drops in any scene (menu, skirmish, campaign, benchmarks).
/// Every frame it records the frame time, the process and physics time, the GPU and render-CPU time, garbage
/// collections and their pauses, managed allocations, node churn and pipeline compilations, and splits the process time
/// by node class. Every SECONDS (default 10) it prints a <c>PROBE WINDOW</c> line (frame avg/p50/p95/p99/max, frames over
/// 17, 33, 50 and 100 ms, the costliest classes and tick hooks), and a <c>PROBE SPIKE</c> line for every frame over
/// <c>--frame-probe-spike=MS</c> (default 33) with what that frame did.
/// <para>
/// The split by class needs no instrumentation: Godot processes nodes by process priority, then in tree order. The probe
/// gives every processing node's class its own even priority band in order of first appearance (which follows the tree
/// order) and puts a gate node on the odd priority after each band; a gate adds the time since the previous gate to the
/// band before it. Nodes that set their own priority keep it (negative ones run in the first slot, "pre"; positive ones
/// are moved behind every band, "post"). Order changes only between classes, which only matters for presentation within
/// a frame. Time outside the gates (deferred calls and redraws, transform notifications, freeing queued nodes, timers,
/// tweens) is reported as "rest of process". The simulation's tick hooks are timed per subscriber class by
/// <see cref="SimulationView"/> while the probe runs (<see cref="AddHook"/>).
/// </para>
/// <para>
/// <c>--frame-probe-uncapped</c> turns VSync and the frame cap off (the headroom); otherwise VSync stays as configured.
/// <c>--frame-probe-quit=SECONDS</c> quits after that much real time (runs without their own end).
/// <c>--frame-probe-select</c> selects the local player's units every few seconds, as a player with an army in hand
/// (hidden runs select nothing, so the HUD's selection panels and command card would otherwise stay idle).
/// </para>
/// </summary>
public partial class FrameProbe : Node
{
    /// <summary>The probe while it runs (null: every hook is a no-op).</summary>
    public static FrameProbe? Instance { get; private set; }

    public static bool Enabled => Instance != null;

    /// <summary>Adds the probe to the root when the command line asks for it (RunFlags).</summary>
    public static void Install(SceneTree tree, string[] args)
    {
        var arg = args.FirstOrDefault(a => a == "--frame-probe" || a.StartsWith("--frame-probe=", StringComparison.Ordinal));
        if (arg == null)
            return;
        var probe = new FrameProbe { Name = "FrameProbe", ProcessMode = ProcessModeEnum.Always };
        if (arg.Contains('=') && double.TryParse(arg[(arg.IndexOf('=') + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            probe._windowSeconds = Math.Max(1, seconds);
        foreach (var a in args)
        {
            if (a.StartsWith("--frame-probe-spike=", StringComparison.Ordinal))
                probe._spikeMs = double.Parse(a["--frame-probe-spike=".Length..], CultureInfo.InvariantCulture);
            else if (a.StartsWith("--frame-probe-quit=", StringComparison.Ordinal))
                probe._quitSeconds = double.Parse(a["--frame-probe-quit=".Length..], CultureInfo.InvariantCulture);
        }

        probe._uncapped = args.Contains("--frame-probe-uncapped");
        probe._select = args.Contains("--frame-probe-select");
        Instance = probe;
        tree.Root.CallDeferred(Node.MethodName.AddChild, probe);
    }

    /// <summary>Selects the local player's mobile units (and a factory with them), as a player would (--frame-probe-select).</summary>
    private void SelectArmy()
    {
        if (GetTree().Root.FindChild("Selection", true, false) is not Controls.SelectionController { View.World: { } world } selection)
            return;
        var units = world.Units.Where(u => u.Owner == selection.Player && u.IsAlive && !u.IsStructure).Select(u => u.Id).ToList();
        if (units.Count == 0)
            units = world.Units.Where(u => u.Owner == selection.Player && u.IsAlive).Select(u => u.Id).Take(1).ToList();
        selection.Select(units);
    }

    /// <summary>A tick hook's time (see <see cref="SimulationView"/>): summed per frame under <paramref name="name"/>.</summary>
    public static void AddHook(string name, long stopwatchTicks)
    {
        if (Instance is not { } probe)
            return;
        CollectionsMarshalAdd(probe._hooksFrame, name, stopwatchTicks);
    }

    /// <summary>The class name a tick hook is reported under (the subscriber's type, cached).</summary>
    public static string HookName(Delegate handler)
    {
        var type = handler.Target?.GetType() ?? handler.Method.DeclaringType;
        if (type == null)
            return "?";
        lock (HookNames)
        {
            if (!HookNames.TryGetValue(type, out var name))
                HookNames[type] = name = (type.DeclaringType is { } outer ? outer.Name + "." : "") + type.Name;
            return name;
        }
    }

    private static readonly Dictionary<Type, string> HookNames = [];

    /// <summary>Starts a new window now (benchmarks call this between their stages), labelled in the next WINDOW line.</summary>
    public static void Flush(string label)
    {
        if (Instance is not { } probe)
            return;
        probe.PrintWindow();
        probe._windowLabel = label;
    }

    private static void CollectionsMarshalAdd(Dictionary<string, long> map, string key, long value) =>
        map[key] = map.GetValueOrDefault(key) + value;

    // ---------------------------------------------------------------------------------------------------- bands

    private const int PostPriority = 1_000_000;
    private readonly Dictionary<string, int> _bandOf = new(StringComparer.Ordinal);
    private readonly List<string> _regionNames = ["pre"];
    private readonly List<Node> _pending = [];
    private long[] _regionFrame = new long[64], _regionAlloc = new long[64];
    private long _lastGateAlloc;
    private readonly Dictionary<string, long> _allocStats = new(StringComparer.Ordinal);
    private int _regionCount = 1; // "pre", then one per band; "post" is the last region (index _regionCount)
    private long _lastGate;
    private double _windowSeconds = 10, _spikeMs = 33.3, _quitSeconds;
    private bool _uncapped, _select;
    private int _selectFrames;

    public override void _Ready()
    {
        AddGate(int.MinValue, 0, start: true);
        AddGate(1, 0); // closes "pre"
        AddGate(int.MaxValue, -1); // closes "post" (region index resolved at frame end)
        GetTree().NodeAdded += OnNodeAdded;
        RenderingServer.FramePreDraw += OnPreDraw;
        RenderingServer.FramePostDraw += OnPostDraw;
        Walk(GetTree().Root);
        if (_uncapped)
        {
            DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
            Engine.MaxFps = 0;
        }

        RenderingServer.ViewportSetMeasureRenderTime(GetViewport().GetViewportRid(), true);
        _windowStart = _started = Stopwatch.GetTimestamp();
        GD.Print($"PROBE started: window {_windowSeconds:0} s, spikes over {_spikeMs:0.0} ms, {(_uncapped ? "uncapped" : $"VSync {DisplayServer.WindowGetVsyncMode()}, max FPS {Engine.MaxFps}")}, " +
                 $"{_pending.Count} nodes to place");
    }

    public override void _ExitTree()
    {
        GetTree().NodeAdded -= OnNodeAdded;
        RenderingServer.FramePreDraw -= OnPreDraw;
        RenderingServer.FramePostDraw -= OnPostDraw;
        PrintWindow();
        if (Instance == this)
            Instance = null;
    }

    private void AddGate(int priority, int region, bool start = false)
    {
        var gate = new FrameProbeGate { Probe = this, Region = region, Start = start, ProcessPriority = priority, ProcessMode = ProcessModeEnum.Always, Name = $"Gate{priority}" };
        AddChild(gate);
    }

    private void Walk(Node node)
    {
        _pending.Add(node);
        foreach (var child in node.GetChildren())
            Walk(child);
    }

    private void OnNodeAdded(Node node) => _pending.Add(node);

    // The frame's process ends where rendering starts; rendering ends with FramePostDraw.
    private long _preDraw, _postDraw;

    private void OnPreDraw() => _preDraw = Stopwatch.GetTimestamp();

    private void OnPostDraw() => _postDraw = Stopwatch.GetTimestamp();

    /// <summary>Places the nodes added since the last frame into their class band (after their _Ready).</summary>
    private void PlacePending()
    {
        if (_pending.Count == 0)
            return;
        // New gates are added below (and reported back through NodeAdded): place from a copy.
        _placing.Clear();
        _placing.AddRange(_pending);
        _pending.Clear();
        foreach (var node in _placing)
        {
            if (!IsInstanceValid(node) || node is FrameProbeGate || node == this || !node.IsInsideTree() || !_placed.Add(node.GetInstanceId()))
                continue;
            if (node is SimulationView view && !_views.Contains(view))
                _views.Add(view);
            var priority = node.ProcessPriority;
            if (priority > 0 && priority < PostPriority)
            {
                node.ProcessPriority = PostPriority + priority; // runs after every band, as after the default 0
                _postNames.Add(ClassName(node));
                continue;
            }

            if (priority != 0 || !(node.IsProcessing() || node.IsProcessingInternal()))
                continue;
            var name = ClassName(node);
            if (!_bandOf.TryGetValue(name, out var band))
            {
                band = _bandOf[name] = _regionCount;
                _regionNames.Add(name);
                _regionCount++;
                if (_regionFrame.Length <= _regionCount + 1)
                {
                    Array.Resize(ref _regionFrame, _regionFrame.Length * 2);
                    Array.Resize(ref _regionAlloc, _regionAlloc.Length * 2);
                }
                AddGate(1 + 2 * band, band); // closes this band
            }

            node.ProcessPriority = 2 * band;
        }

        _placing.Clear();
    }

    private readonly List<Node> _placing = [];
    private readonly HashSet<ulong> _placed = [];

    private readonly HashSet<string> _postNames = [];

    private static string ClassName(Node node) => node.GetType().Name;

    internal void Pass(int region)
    {
        var now = Stopwatch.GetTimestamp();
        var index = region < 0 ? _regionCount : region;
        _regionFrame[index] += now - _lastGate;
        _lastGate = now;
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        _regionAlloc[index] += allocated - _lastGateAlloc;
        _lastGateAlloc = allocated;
        if (region < 0)
        {
            // The last gate: a deferred call marks the end of the message queue's flush (deferred calls and the redraws
            // queued while processing); from there to rendering go transform notifications, frees, timers and tweens.
            _endGate = now;
            _markDeferred ??= Callable.From(() => _deferredMark = Stopwatch.GetTimestamp());
            _markDeferred.Value.CallDeferred();
        }
    }

    private long _endGate, _deferredMark;
    private Callable? _markDeferred;

    // ---------------------------------------------------------------------------------------------------- frames

    private long _frameStart, _windowStart, _started;
    private bool _haveFrame;
    private readonly Dictionary<string, long> _hooksFrame = new(StringComparer.Ordinal);
    private readonly List<SimulationView> _views = [];

    // Per frame, finalised when the next one starts.
    private readonly List<double> _frameMs = [], _processMs = [], _gpuMs = [];
    private readonly List<double> _drawMs = [];
    private double _drawSum, _flushSum, _afterSum, _flushMax, _afterMax;
    private double _physicsSum, _renderCpuSum, _restSum, _gpuMax, _renderCpuMax, _processMax;
    private int _frames;
    private readonly Dictionary<string, (double Sum, double Max)> _regionStats = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (double Sum, double Max)> _hookStats = new(StringComparer.Ordinal);
    private int _gc0, _gc1, _gc2;
    private TimeSpan _gcPause;
    private long _allocated;
    private int _ticksWindow;
    private double _stepMsWindow, _presentMsWindow;
    private int _spikes, _windowIndex;
    private string _windowLabel = "";

    // Running totals read at frame boundaries.
    private int _lastGc0 = GC.CollectionCount(0), _lastGc1 = GC.CollectionCount(1), _lastGc2 = GC.CollectionCount(2);
    private TimeSpan _lastPause = GC.GetTotalPauseDuration();
    private long _lastAllocated = GC.GetTotalAllocatedBytes();
    private double _lastNodes = -1, _lastPipelines = -1;
    private readonly Dictionary<SimulationView, (long Steps, TimeSpan Step, TimeSpan Present)> _lastView = [];

    internal void FrameStart()
    {
        var now = Stopwatch.GetTimestamp();
        if (_haveFrame)
            EndFrame(now);
        _haveFrame = true;
        _frameStart = now;
        _lastGate = now;
        Array.Clear(_regionAlloc);
        _lastGateAlloc = GC.GetAllocatedBytesForCurrentThread();
        Array.Clear(_regionFrame);
        _hooksFrame.Clear();
        PlacePending();
        _lastGate = Stopwatch.GetTimestamp(); // the placement is the probe's own cost
        _lastGateAlloc = GC.GetAllocatedBytesForCurrentThread();
        if (_select && ++_selectFrames % 300 == 0)
            SelectArmy();
        if (_quitSeconds > 0 && Stopwatch.GetElapsedTime(_started).TotalSeconds >= _quitSeconds)
        {
            GD.Print("PROBE quit");
            GetTree().Quit();
        }
    }

    private void EndFrame(long now)
    {
        var frameMs = Stopwatch.GetElapsedTime(_frameStart, now).TotalMilliseconds;
        // Godot's TIME_PROCESS monitor is the worst frame of the last second, so the probe times the frame itself: process
        // from its first gate to the start of rendering, rendering to its end, and the rest (the next frame's physics,
        // input, audio, waiting) up to the next first gate.
        var drawn = _preDraw > _frameStart && _postDraw >= _preDraw;
        var processMs = drawn ? Stopwatch.GetElapsedTime(_frameStart, _preDraw).TotalMilliseconds : frameMs;
        var drawMs = drawn ? Stopwatch.GetElapsedTime(_preDraw, _postDraw).TotalMilliseconds : 0;
        var physicsMs = drawn ? Stopwatch.GetElapsedTime(_postDraw, now).TotalMilliseconds : 0;
        var rid = GetViewport().GetViewportRid();
        var gpuMs = RenderingServer.ViewportGetMeasuredRenderTimeGpu(rid);
        var renderCpuMs = RenderingServer.ViewportGetMeasuredRenderTimeCpu(rid);

        int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
        var pause = GC.GetTotalPauseDuration();
        var allocated = GC.GetTotalAllocatedBytes();
        var nodes = Performance.GetMonitor(Performance.Monitor.ObjectNodeCount);
        var pipelines = Performance.GetMonitor(Performance.Monitor.PipelineCompilationsCanvas) + Performance.GetMonitor(Performance.Monitor.PipelineCompilationsMesh) +
                        Performance.GetMonitor(Performance.Monitor.PipelineCompilationsSurface) + Performance.GetMonitor(Performance.Monitor.PipelineCompilationsDraw) +
                        Performance.GetMonitor(Performance.Monitor.PipelineCompilationsSpecialization);
        var dGc0 = gc0 - _lastGc0;
        var dGc1 = gc1 - _lastGc1;
        var dGc2 = gc2 - _lastGc2;
        var dPause = pause - _lastPause;
        var dAlloc = allocated - _lastAllocated;
        var dNodes = _lastNodes < 0 ? 0 : nodes - _lastNodes;
        var dPipelines = _lastPipelines < 0 ? 0 : pipelines - _lastPipelines;
        (_lastGc0, _lastGc1, _lastGc2, _lastPause, _lastAllocated, _lastNodes, _lastPipelines) = (gc0, gc1, gc2, pause, allocated, nodes, pipelines);

        // Simulation views: ticks, step and present time in this frame.
        var ticks = 0;
        double stepMs = 0, presentMs = 0;
        _views.RemoveAll(v => !IsInstanceValid(v));
        foreach (var view in _views)
        {
            if (!_lastView.TryGetValue(view, out var last))
                last = (view.StepCount, view.StepTime, view.PresentTime);
            ticks += (int)(view.StepCount - last.Steps);
            stepMs += (view.StepTime - last.Step).TotalMilliseconds;
            presentMs += (view.PresentTime - last.Present).TotalMilliseconds;
            _lastView[view] = (view.StepCount, view.StepTime, view.PresentTime);
        }

        // Regions and hooks of this frame.
        double banded = 0;
        for (var i = 0; i <= _regionCount; i++)
        {
            var ms = SimMs(_regionFrame[i]);
            banded += ms;
            if (ms <= 0)
                continue;
            var name = i == _regionCount ? "post" : _regionNames[i];
            _allocStats[name] = _allocStats.GetValueOrDefault(name) + _regionAlloc[i];
            var s = _regionStats.GetValueOrDefault(name);
            _regionStats[name] = (s.Sum + ms, Math.Max(s.Max, ms));
        }

        foreach (var (name, t) in _hooksFrame)
        {
            var ms = SimMs(t);
            var s = _hookStats.GetValueOrDefault(name);
            _hookStats[name] = (s.Sum + ms, Math.Max(s.Max, ms));
        }

        var restMs = Math.Max(0, processMs - banded);
        var flushMs = drawn && _deferredMark > _endGate && _endGate > _frameStart && _deferredMark <= _preDraw ? Stopwatch.GetElapsedTime(_endGate, _deferredMark).TotalMilliseconds : 0;
        var afterMs = flushMs > 0 ? Stopwatch.GetElapsedTime(_deferredMark, _preDraw).TotalMilliseconds : 0;
        _flushSum += flushMs;
        _afterSum += afterMs;
        _flushMax = Math.Max(_flushMax, flushMs);
        _afterMax = Math.Max(_afterMax, afterMs);
        _frames++;
        _frameMs.Add(frameMs);
        _processMs.Add(processMs);
        _gpuMs.Add(gpuMs);
        _processMax = Math.Max(_processMax, processMs);
        _physicsSum += physicsMs;
        _renderCpuSum += renderCpuMs;
        _drawSum += drawMs;
        _drawMs.Add(drawMs);
        _renderCpuMax = Math.Max(_renderCpuMax, renderCpuMs);
        _gpuMax = Math.Max(_gpuMax, gpuMs);
        _restSum += restMs;
        _gc0 += dGc0;
        _gc1 += dGc1;
        _gc2 += dGc2;
        _gcPause += dPause;
        _allocated += dAlloc;
        _ticksWindow += ticks;
        _stepMsWindow += stepMs;
        _presentMsWindow += presentMs;

        if (frameMs >= _spikeMs && _spikes++ < 400)
        {
            var top = Enumerable.Range(0, _regionCount + 1).Select(i => (Name: i == _regionCount ? "post" : _regionNames[i], Ms: SimMs(_regionFrame[i])))
                .Where(r => r.Ms >= 0.3).OrderByDescending(r => r.Ms).Take(6);
            var hooks = _hooksFrame.Select(h => (h.Key, Ms: SimMs(h.Value))).Where(h => h.Ms >= 0.3).OrderByDescending(h => h.Ms).Take(5);
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"PROBE SPIKE {frameMs:0.0} ms at {Stopwatch.GetElapsedTime(_started).TotalSeconds:0.00} s: process {processMs:0.0} [{string.Join(", ", top.Select(r => $"{r.Name} {r.Ms:0.0}"))}; rest {restMs:0.0} (flush {flushMs:0.0}, after {afterMs:0.0})] " +
                $"| ticks {ticks} step {stepMs:0.0} present {presentMs:0.0} hooks [{string.Join(", ", hooks.Select(h => $"{h.Key} {h.Ms:0.0}"))}] " +
                $"| draw {drawMs:0.0} (render cpu {renderCpuMs:0.0} gpu {gpuMs:0.0}) other {physicsMs:0.0} | gc {dGc0}/{dGc1}/{dGc2} pause {dPause.TotalMilliseconds:0.0} alloc {dAlloc / 1024.0:0} KB " +
                $"| nodes {dNodes:+0;-0;0} pipelines {dPipelines:+0;-0;0}"));
        }

        if (Stopwatch.GetElapsedTime(_windowStart, now).TotalSeconds >= _windowSeconds)
            PrintWindow();
    }

    private static double SimMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    private static double Pct(List<double> sorted, double p) => sorted.Count == 0 ? 0 : sorted[(int)(p * (sorted.Count - 1))];

    private void PrintWindow()
    {
        if (_frames > 0)
        {
            var seconds = Stopwatch.GetElapsedTime(_windowStart).TotalSeconds;
            var sorted = _frameMs.Order().ToList();
            var process = _processMs.Order().ToList();
            var gpu = _gpuMs.Order().ToList();
            var draw = _drawMs.Order().ToList();
            var culture = CultureInfo.InvariantCulture;
            var post = _postNames.Count > 0 ? $" | post: {string.Join(",", _postNames)}" : "";
            var regions = _regionStats.OrderByDescending(r => r.Value.Sum).Take(12)
                .Select(r => string.Create(culture, $"{r.Key} {r.Value.Sum / _frames:0.00}/{r.Value.Max:0.0}"));
            var hooks = _hookStats.OrderByDescending(r => r.Value.Sum).Take(8)
                .Select(r => string.Create(culture, $"{r.Key} {r.Value.Sum / _frames:0.00}/{r.Value.Max:0.0}"));
            var allocs = _allocStats.Where(a => a.Value > 0).OrderByDescending(a => a.Value).Take(8)
                .Select(a => string.Create(culture, $"{a.Key} {a.Value / 1024.0 / _frames:0.0}"));
            GD.Print(string.Create(culture,
                $"PROBE WINDOW {_windowIndex}{(_windowLabel.Length > 0 ? " " + _windowLabel : "")} {seconds:0.0} s, {_frames} frames, {_frames / seconds:0} FPS | frame avg {_frameMs.Average():0.00} p50 {Pct(sorted, 0.5):0.00} p95 {Pct(sorted, 0.95):0.00} p99 {Pct(sorted, 0.99):0.00} max {sorted[^1]:0.0} " +
                $"| over 17 ms {_frameMs.Count(f => f > 17)}, 33 ms {_frameMs.Count(f => f > 33.3)}, 50 ms {_frameMs.Count(f => f > 50)}, 100 ms {_frameMs.Count(f => f > 100)} " +
                $"| process avg {_processMs.Average():0.00} p95 {Pct(process, 0.95):0.00} p99 {Pct(process, 0.99):0.00} max {_processMax:0.0} (rest of process {_restSum / _frames:0.00}: deferred calls and redraws {_flushSum / _frames:0.00}/{_flushMax:0.0}, then transforms, frees, timers {_afterSum / _frames:0.00}/{_afterMax:0.0}) " +
                $"| draw avg {_drawSum / _frames:0.00} p99 {Pct(draw, 0.99):0.00} max {draw[^1]:0.0} (gpu avg {_gpuMs.Average():0.00} p99 {Pct(gpu, 0.99):0.00} max {_gpuMax:0.0}, render cpu avg {_renderCpuSum / _frames:0.00} max {_renderCpuMax:0.0}) " +
                $"| other avg {_physicsSum / _frames:0.00} " +
                $"| gc {_gc0}/{_gc1}/{_gc2} pause {_gcPause.TotalMilliseconds:0} ms, alloc {_allocated / 1048576.0 / seconds:0.0} MB/s ({_allocated / 1024.0 / _frames:0} KB/frame) " +
                $"| ticks {_ticksWindow} ({_ticksWindow / seconds:0.0}/s) step {_stepMsWindow / Math.Max(1, _ticksWindow):0.00} ms/tick, present {_presentMsWindow / _frames:0.00} ms/frame " +
                $"| nodes {_lastNodes:0} | classes avg/max ms: {string.Join(", ", regions)} | hooks avg/max ms per frame: {string.Join(", ", hooks)} | main-thread KB/frame by class: {string.Join(", ", allocs)}{post}"));
            // Combat effects and projectiles: spawn time per frame and the pools (issue #23).
            if (CombatPresenter.PoolReport() is { } pools)
                GD.Print($"PROBE {pools}");
        }

        _windowIndex++;
        _windowLabel = "";
        _windowStart = Stopwatch.GetTimestamp();
        _frames = 0;
        _frameMs.Clear();
        _processMs.Clear();
        _gpuMs.Clear();
        _drawMs.Clear();
        _drawSum = _flushSum = _afterSum = _flushMax = _afterMax = 0;
        _physicsSum = _renderCpuSum = _restSum = _gpuMax = _renderCpuMax = _processMax = 0;
        _regionStats.Clear();
        _hookStats.Clear();
        _allocStats.Clear();
        _gc0 = _gc1 = _gc2 = 0;
        _gcPause = TimeSpan.Zero;
        _allocated = 0;
        _ticksWindow = 0;
        _stepMsWindow = _presentMsWindow = 0;
    }
}

/// <summary>A <see cref="FrameProbe"/> gate: closes the region before it (or starts the frame).</summary>
public partial class FrameProbeGate : Node
{
    public FrameProbe Probe = null!;
    /// <summary>The region this gate closes (-1: "post").</summary>
    public int Region;
    public bool Start;

    public override void _Process(double delta)
    {
        if (Start)
            Probe.FrameStart();
        else
            Probe.Pass(Region);
    }
}
