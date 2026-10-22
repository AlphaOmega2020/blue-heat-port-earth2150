using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using Earth2150.AI;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.Menu;

/// <summary>State of a <see cref="MenuBattle"/>.</summary>
public enum MenuBattlePhase
{
    /// <summary>Main thread, while the plain fly-over shows: <see cref="MenuBattle.Prepare"/> reads meshes.</summary>
    Preparing,
    /// <summary>The warm-up thread owns the world.</summary>
    WarmingUp,
    /// <summary>Warm-up done: the world is idle until <see cref="MenuBattle.Attach"/>.</summary>
    Ready,
    Running,
    Failed,
    Disposed,
}

/// <summary>
/// The main menu's background battle (attract mode): 2-4 computer players play a free-for-all skirmish on the showcase
/// map with the normal skirmish AI, presented by <see cref="MenuBackground"/>. Nothing is recorded: no game session,
/// no replay recorder, no saves or settings are touched, and the simulation code is used unchanged.
/// <para>
/// Bases take game minutes to grow, so the battle is pre-warmed. <see cref="Create"/> takes the freshly loaded world;
/// <see cref="Prepare"/> (main thread, a slice per frame) reads the meshes the computer players' catalogs need and
/// builds the catalogs; <see cref="Begin"/> creates the players and steps the world with them on a background thread
/// (below-normal priority) until at least <see cref="MinWarmupTicks"/> have passed and a fight is going on, or
/// <see cref="MaxWarmupTicks"/> (about 1-1.5 s on this PC). Meanwhile the menu shows the frozen starting state; the
/// presentation must not read the world until <see cref="Phase"/> is <see cref="MenuBattlePhase.Ready"/>. Afterwards
/// <see cref="Attach"/> hands the world to the <see cref="SimulationView"/>, which runs it at <see cref="Speed"/> on the
/// main thread (the AI decides after each tick as in a game, see <see cref="SkirmishAI"/>).
/// </para>
/// <para>
/// Thread safety: the simulation has no shared static state, but the AI and the world look up rules through game-layer
/// caches that may decode meshes (<see cref="RulesAdapter.ForBlueprint"/>, <see cref="LevelLoader.FootprintCells"/>).
/// The battle gives the AI and the world memoised copies of those two lookups; a miss on the warm-up thread is run on the
/// main thread (<see cref="Pump"/>) while the warm-up waits.
/// </para>
/// </summary>
public sealed class MenuBattle : IDisposable
{
    /// <summary>Game speed while shown (a mild fast-forward: more happens per minute in the menu).</summary>
    public const double Speed = 1.5;
    /// <summary>The warm-up runs at least this long (bases with a few buildings, first armies)...</summary>
    public const int MinWarmupTicks = 4 * 60 * SimWorld.TicksPerSecond;
    /// <summary>...then until a fight is going on, at most this long.</summary>
    public const int MaxWarmupTicks = 8 * 60 * SimWorld.TicksPerSecond;
    /// <summary>Real-time cap of the warm-up on slow PCs (ignored in capture runs, which must be reproducible).</summary>
    public const double WarmupWallSeconds = 6;
    /// <summary>Starting credits of every computer player (the setup screen's largest option: bases grow quickly).</summary>
    public const int Money = 50000;

    private readonly int _mainThread = System.Environment.CurrentManagedThreadId;
    private readonly List<AiPlayer> _brains = [];
    private readonly ConcurrentDictionary<string, UnitStats> _stats = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string, int), (int X, int Y)[]> _footprints = new();
    private readonly ConcurrentQueue<MainCall> _calls = new();
    private readonly CancellationTokenSource _cancel = new();
    private Thread? _thread;
    private int _phase;
    private SimulationView? _view;
    private bool _wallCap;

    public SimWorld World { get; }
    public SkirmishSettings Setup { get; }
    public IReadOnlyList<AiPlayer> Brains => _brains;
    public MenuBattlePhase Phase => (MenuBattlePhase)Volatile.Read(ref _phase);
    public Exception? Error { get; private set; }

    /// <summary>Real time the warm-up took, its game time, and how many lookups it had to run on the main thread.</summary>
    public TimeSpan WarmupTime { get; private set; }
    public int WarmupTicks { get; private set; }
    public int MainThreadCalls => _mainCalls;
    private int _mainCalls;

    /// <summary>Time the computer players took on the main thread since <see cref="Attach"/> (diagnostics, --menu-perf).</summary>
    public TimeSpan AiTime { get; set; }

    /// <summary>
    /// A random setup on <paramref name="levelId"/>: 2-4 neighbouring start positions (so they meet early), each with the
    /// faction the map places there (its own starting base), Normal or Hard, free for all. Null where no battle can be
    /// played (campaign levels, maps with fewer than two start positions).
    /// </summary>
    public static SkirmishSettings? Plan(string levelId, Random random)
    {
        var map = LevelCatalog.Find(levelId);
        if (map is not { IsSkirmish: true } || map.StartPositions.Count < 2)
            return null;
        var starts = map.StartPositions;
        var roll = random.Next(4);
        var count = Math.Min(starts.Count, roll < 2 ? 4 : roll + 1); // 4 (half the time), 2 or 3
        var anchor = starts[random.Next(starts.Count)];
        var chosen = starts.OrderBy(s => (long)(s.StartX - anchor.StartX) * (s.StartX - anchor.StartX) + (long)(s.StartY - anchor.StartY) * (s.StartY - anchor.StartY))
            .ThenBy(s => s.Index).Take(count).Select(s => s.Index).ToHashSet();
        var slots = starts.Select(s =>
        {
            if (!chosen.Contains(s.Index))
                return new SkirmishSlot(s.Index, SlotController.Open, ParFaction.ED, s.Index, 0, AiDifficulty.Normal);
            var faction = s.Race is >= 1 and <= 3 ? (ParFaction)s.Race : (ParFaction)(1 + random.Next(3));
            var difficulty = random.Next(6) switch { 0 => AiDifficulty.Hard, 1 => AiDifficulty.Expert, _ => AiDifficulty.Normal };
            return new SkirmishSlot(s.Index, SlotController.Computer, faction, s.Index, 0, difficulty);
        }).ToList();
        return new SkirmishSettings(levelId, slots.First(s => s.IsActive).Player, slots, Money, Fog: false);
    }

    private MenuBattle(SimWorld world, SkirmishSettings setup, int seed)
    {
        World = world;
        Setup = setup;
        _seed = seed;
        _wallCap = !RunFlags.Capture;
        // The meshes of every building and unit of the factions in play: the computer players' catalogs rate all their
        // designs, and the rules adapter reads each chassis' and building's mesh for its mounts and footprint.
        var factions = setup.ComputerSlots.Select(s => s.Faction).ToHashSet();
        _meshes = new Queue<string>(GameAssets.Rules.Entities
            .Where(e => factions.Contains(e.Faction) && e.Category is ParCategory.Unit or ParCategory.Building)
            .Select(e => $"meshes\\{(string.IsNullOrEmpty(e.Mesh) ? e.Name : e.Mesh)}.msh")
            .Distinct(StringComparer.OrdinalIgnoreCase));
        _catalogs = new Queue<ParFaction>(factions.Order());
    }

    /// <summary>
    /// The battle for a freshly loaded <paramref name="world"/> with the <paramref name="setup"/> it was loaded with.
    /// Next: <see cref="Prepare"/> until it returns true, then <see cref="Begin"/>.
    /// </summary>
    public static MenuBattle Create(SimWorld world, SkirmishSettings setup, int seed) => new(world, setup, seed);

    private readonly int _seed;
    private readonly Queue<string> _meshes;
    private readonly Queue<ParFaction> _catalogs;
    private double _prepareMs;
    private int _prepared;

    /// <summary>
    /// Main thread, a slice per frame while the plain fly-over shows: reads the meshes the computer players' catalogs
    /// will need (decoding a mesh the first time takes up to a few tens of milliseconds), then builds one faction's
    /// catalog per call (building them all at once would stall the menu for most of a second). The world is not
    /// touched. True when done.
    /// </summary>
    public bool Prepare(double budgetMs)
    {
        var started = Stopwatch.GetTimestamp();
        var worked = false;
        while (_meshes.Count > 0 && Stopwatch.GetElapsedTime(started).TotalMilliseconds < budgetMs)
        {
            GameAssets.GetMeshInfo(_meshes.Dequeue());
            _prepared++;
            worked = true;
        }

        // One catalog per frame, in a frame of its own (and Begin in the next one).
        if (_meshes.Count == 0 && _catalogs.Count > 0 && (double.IsPositiveInfinity(budgetMs) || !worked))
        {
            while (_catalogs.TryDequeue(out var faction))
            {
                FactionCatalog.For(faction);
                worked = true;
                if (!double.IsPositiveInfinity(budgetMs))
                    break;
            }
        }

        _prepareMs += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return _meshes.Count == 0 && _catalogs.Count == 0 && (!worked || double.IsPositiveInfinity(budgetMs));
    }

    /// <summary>
    /// Creates the computer players (main thread; their catalogs read the meshes <see cref="Prepare"/> cached) and starts
    /// the warm-up: on a background thread, or right here when <paramref name="blocking"/> (movie captures). From now on
    /// nobody else may step or read the world until <see cref="Phase"/> leaves <see cref="MenuBattlePhase.WarmingUp"/>.
    /// </summary>
    public void Begin(bool blocking)
    {
        var started = Stopwatch.GetTimestamp();
        foreach (var slot in Setup.ComputerSlots)
        {
            if (!World.Units.Any(u => u.Owner == slot.Player))
                continue;
            var catalog = Memoised(FactionCatalog.For(slot.Faction));
            var brain = new AiPlayer(World, slot.Player, catalog, slot.Difficulty, _seed + 31 * slot.Player);
            // The original's computer-player script of the level, as in a skirmish (SkirmishAI.StartSkirmishScript).
            if (Mission.AiPlayerScript.StartSkirmish(GameAssets.RequireFiles(), World, slot.Player, SkirmishAI.RaceOf(slot.Faction),
                    AiProfile.SkirmishScript(slot.Difficulty)) is { } script)
                brain.AttachScript(script);
            // Build in the orientation of the player's existing buildings (as SkirmishAI does).
            if (World.Units.FirstOrDefault(u => u.Owner == slot.Player && u.IsStructure) is { } building)
                brain.BuildingHeading = ((building.Heading >> 8) + 64) & 0xFF;
            _brains.Add(brain);
            Prefill(catalog, brain.BuildingHeading);
        }

        foreach (var type in World.Units.Select(u => u.TypeId).Distinct())
            _stats.TryAdd(type, RulesAdapter.ForBlueprint(type));
        if (_brains.Count < 2)
            throw new InvalidOperationException($"only {_brains.Count} computer player(s) on {Setup.LevelId}");
        World.StatsResolver = Stats;
        BeginTime = Stopwatch.GetElapsedTime(started);

        Volatile.Write(ref _phase, (int)MenuBattlePhase.WarmingUp);
        if (blocking)
        {
            Warmup();
        }
        else
        {
            _thread = new Thread(Warmup) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "MenuBattleWarmup" };
            _thread.Start();
        }
    }

    /// <summary>Main-thread time of <see cref="Begin"/> (catalogs, computer players; diagnostics).</summary>
    public TimeSpan BeginTime { get; private set; }

    /// <summary>The catalog with memoised rules lookups (see the class remarks).</summary>
    private FactionCatalog Memoised(FactionCatalog catalog) => new()
    {
        Faction = catalog.Faction, Buildings = catalog.Buildings, Combat = catalog.Combat, Builder = catalog.Builder,
        Harvesters = catalog.Harvesters, Shipyard = catalog.Shipyard, Naval = catalog.Naval, SimHeading = catalog.SimHeading,
        Stats = Stats, Footprint = Footprint,
    };

    /// <summary>Resolves on the main thread what the AI is likely to ask for, so the warm-up rarely waits for it.</summary>
    private void Prefill(FactionCatalog catalog, int heading)
    {
        void Add(string? blueprint)
        {
            if (blueprint != null)
                _stats.TryAdd(blueprint, RulesAdapter.ForBlueprint(blueprint));
        }

        foreach (var b in catalog.Buildings)
            _stats.TryAdd(b.Blueprint, b.Stats);
        foreach (var d in catalog.Combat.Concat(catalog.Naval))
            _stats.TryAdd(d.Blueprint, d.Stats);
        Add(catalog.Builder);
        foreach (var h in catalog.Harvesters)
            Add(h);
        // Support units (AiPlayer.Support): transporter and repair designs; the supply centre is resolved directly by the
        // AI (not through the catalog), so its stats must be in RulesAdapter's cache before the warm-up starts.
        var (transporter, chassis, repairer) = catalog.Faction switch
        {
            ParFaction.ED => ("EDUAS1", "EDUOH1", "EDREPAIR"),
            ParFaction.UCS => ("UCSUAS1", "UCSUSL1", "UCSREPAIR"),
            _ => ("LCUAS1", "", ""),
        };
        if (GameAssets.Rules.Find(transporter) != null)
            Add(transporter);
        if (chassis.Length > 0 && GameAssets.Rules.Find(chassis) != null)
        {
            Add($"{chassis} # {repairer}1");
            if (GameAssets.Rules.Find(repairer + "2") != null)
                Add($"{chassis} # {repairer}2");
        }

        foreach (var supply in GameAssets.Rules.OfCategory(ParCategory.Building, catalog.Faction)
                     .Where(e => e.Model is EarthTool.PAR.Models.Building b && b.BuildingType.ToString() == "SupplyCenter" && (e.Cost ?? 0) > 0))
            Add(RulesAdapter.BuildingBlueprint(supply.Name, []));

        foreach (var option in catalog.Buildings.Append(catalog.Shipyard))
        {
            if (option == null)
                continue;
            foreach (var h in new[] { heading, 0, 64, 128, 192 })
                Footprint(option.Blueprint, 0, 0, h);
        }
    }

    private UnitStats Stats(string blueprint)
    {
        if (_stats.TryGetValue(blueprint, out var stats))
            return stats;
        stats = OnMain(() => RulesAdapter.ForBlueprint(blueprint));
        _stats.TryAdd(blueprint, stats);
        return stats;
    }

    private IReadOnlyList<(int X, int Y)> Footprint(string blueprint, int x, int y, int misHeading)
    {
        var key = (blueprint, misHeading & 0xFF);
        if (!_footprints.TryGetValue(key, out var offsets))
        {
            offsets = OnMain(() => LevelLoader.FootprintCells(blueprint, 0, 0, misHeading).ToArray());
            _footprints.TryAdd(key, offsets);
        }

        var cells = new List<(int X, int Y)>(offsets.Length);
        foreach (var (dx, dy) in offsets)
            cells.Add((x + dx, y + dy));
        return cells;
    }

    private sealed class MainCall(Func<object> work)
    {
        public Func<object> Work { get; } = work;
        public object? Result;
        public Exception? Error;
        public readonly ManualResetEventSlim Done = new(false);
    }

    /// <summary>Runs <paramref name="work"/> on the main thread (directly when called there) and waits for it.</summary>
    private T OnMain<T>(Func<T> work) where T : notnull
    {
        if (System.Environment.CurrentManagedThreadId == _mainThread)
            return work();
        var call = new MainCall(() => work());
        _calls.Enqueue(call);
        call.Done.Wait(_cancel.Token);
        Interlocked.Increment(ref _mainCalls);
        if (call.Error != null)
            throw new InvalidOperationException("menu battle lookup failed", call.Error);
        return (T)call.Result!;
    }

    /// <summary>Main thread, every frame: runs the lookups the warm-up thread is waiting for.</summary>
    public void Pump()
    {
        while (_calls.TryDequeue(out var call))
        {
            try
            {
                call.Result = call.Work();
            }
            catch (Exception e)
            {
                call.Error = e;
            }

            call.Done.Set();
        }
    }

    private void Warmup()
    {
        var watch = Stopwatch.StartNew();
        var start = World.Tick;
        try
        {
            while (!_cancel.IsCancellationRequested)
            {
                var ticks = World.Tick - start;
                if (ticks >= MaxWarmupTicks)
                    break;
                if (ticks >= MinWarmupTicks && ticks % SimWorld.TicksPerSecond == 0 &&
                    (Fight(World.Tick) is { Heat: >= FightHeat } || (_wallCap && watch.Elapsed.TotalSeconds > WarmupWallSeconds)))
                    break;
                World.Step();
                foreach (var brain in _brains)
                    brain.Update();
                Record(World.Events);
            }

            WarmupTime = watch.Elapsed;
            WarmupTicks = World.Tick - start;
            Volatile.Write(ref _phase, _cancel.IsCancellationRequested ? (int)MenuBattlePhase.Disposed : (int)MenuBattlePhase.Ready);
        }
        catch (OperationCanceledException)
        {
            Volatile.Write(ref _phase, (int)MenuBattlePhase.Disposed);
        }
        catch (Exception e)
        {
            Error = e;
            Volatile.Write(ref _phase, (int)MenuBattlePhase.Failed);
        }
    }

    /// <summary>
    /// After the warm-up (main thread): the view runs the world from now on at <see cref="Speed"/>, and the computer
    /// players decide after each of its ticks. Call <see cref="SimulationView.CatchUp"/> afterwards.
    /// </summary>
    public void Attach(SimulationView view)
    {
        if (Phase != MenuBattlePhase.Ready)
            throw new InvalidOperationException($"menu battle is {Phase}");
        _thread?.Join();
        _thread = null;
        _view = view;
        view.TimeScale = Speed;
        view.TickEvents += OnTick;
        Volatile.Write(ref _phase, (int)MenuBattlePhase.Running);
    }

    private void OnTick(IReadOnlyList<SimEvent> events)
    {
        var start = Stopwatch.GetTimestamp();
        foreach (var brain in _brains)
            brain.Update();
        AiTime += Stopwatch.GetElapsedTime(start);
        Record(events);
    }

    /// <summary>Stops the warm-up (waits for its thread) and detaches from the view. Safe to call more than once.</summary>
    public void Dispose()
    {
        if (Phase == MenuBattlePhase.Disposed && _thread == null)
            return;
        _cancel.Cancel();
        if (_thread != null && !_thread.Join(TimeSpan.FromSeconds(5)))
            GD.PushWarning("Menu battle: the warm-up thread did not stop in time.");
        _thread = null;
        Pump(); // nothing waits any more; just empty the queue
        if (_view != null)
            _view.TickEvents -= OnTick;
        _view = null;
        GD.Print($"Menu battle stopped ({Phase}, game time {World.Tick / SimWorld.TicksPerSecond / 60}:{World.Tick / SimWorld.TicksPerSecond % 60:00})");
        Volatile.Write(ref _phase, (int)MenuBattlePhase.Disposed);
    }

    // ------------------------------------------------------------------ points of interest (main thread once Ready)

    /// <summary>Heat of the hottest fight that counts as a fight for the camera and the warm-up's end.</summary>
    public const float FightHeat = 12f;

    private const int HeatBucket = 8;
    /// <summary>Heat fades with a time constant of 10 game seconds.</summary>
    private const float HeatDecayTicks = 10f * SimWorld.TicksPerSecond;

    private float[]? _heat, _heatX, _heatY;
    private int[]? _heatTick;
    private int _heatColumns;

    private void Record(IReadOnlyList<SimEvent> events)
    {
        foreach (var e in events)
        {
            switch (e)
            {
                case WeaponFired fired when fired.Layer == SimWorld.SurfaceLayer:
                    AddHeat((fired.From.X.ToFloat() + fired.To.X.ToFloat()) / 2, (fired.From.Y.ToFloat() + fired.To.Y.ToFloat()) / 2, 1f, e.Tick);
                    break;
                case UnitDestroyed destroyed when destroyed.Owner >= 0 && destroyed.Layer == SimWorld.SurfaceLayer:
                    AddHeat(destroyed.At.X.ToFloat(), destroyed.At.Y.ToFloat(), 6f, e.Tick);
                    break;
            }
        }
    }

    private void AddHeat(float x, float y, float amount, int tick)
    {
        if (_heat == null)
        {
            _heatColumns = World.Nav.Width / HeatBucket + 1;
            var count = _heatColumns * (World.Nav.Height / HeatBucket + 1);
            _heat = new float[count];
            _heatX = new float[count];
            _heatY = new float[count];
            _heatTick = new int[count];
        }

        var bx = Math.Clamp((int)(x / HeatBucket), 0, _heatColumns - 1);
        var by = Math.Clamp((int)(y / HeatBucket), 0, _heat.Length / _heatColumns - 1);
        var i = by * _heatColumns + bx;
        var decay = MathF.Exp(-(tick - _heatTick![i]) / HeatDecayTicks);
        _heat[i] = _heat[i] * decay + amount;
        _heatX![i] = _heatX[i] * decay + x * amount;
        _heatY![i] = _heatY[i] * decay + y * amount;
        _heatTick[i] = tick;
    }

    /// <summary>
    /// The hottest fight now (centre in cells, heat), or null without combat; only within <paramref name="radius"/> of
    /// <paramref name="near"/>, or farther than <paramref name="awayRadius"/> from <paramref name="away"/>, when given.
    /// </summary>
    public (Vector2 Center, float Heat)? Fight(int tick, Vector2? near = null, float radius = 0, Vector2? away = null, float awayRadius = 0)
    {
        if (_heat == null)
            return null;
        var best = -1;
        var bestHeat = 0f;
        for (var i = 0; i < _heat.Length; i++)
        {
            if (_heat[i] <= 0)
                continue;
            var heat = _heat[i] * MathF.Exp(-(tick - _heatTick![i]) / HeatDecayTicks);
            if (heat <= bestHeat)
                continue;
            var centre = new Vector2(_heatX![i] / _heat[i], _heatY![i] / _heat[i]);
            if ((near is { } n && centre.DistanceTo(n) > radius) || (away is { } a && centre.DistanceTo(a) <= awayRadius))
                continue;
            best = i;
            bestHeat = heat;
        }

        return best < 0 ? null : (new Vector2(_heatX![best] / _heat[best], _heatY![best] / _heat[best]), bestHeat);
    }

    /// <summary>Players that still own something (not walls or bridges).</summary>
    public IEnumerable<int> Players => _brains.Where(b => !b.Eliminated).Select(b => b.Player);

    /// <summary>Centre of a player's base: the building with the most own buildings within 14 cells, averaged with them.</summary>
    public Vector2? Base(int player)
    {
        var buildings = World.Units.Where(u => u.Owner == player && u.IsStructure && u.Layer == SimWorld.SurfaceLayer && u.Stats.Works == WorksKind.None).ToList();
        if (buildings.Count == 0)
            return null;
        Unit? core = null;
        var most = -1;
        foreach (var b in buildings)
        {
            var near = buildings.Count(o => Distance(o, b) < 14f);
            if (near > most)
            {
                most = near;
                core = b;
            }
        }

        var group = buildings.Where(o => Distance(o, core!) < 14f).ToList();
        return new Vector2(group.Average(u => u.Position.X.ToFloat()), group.Average(u => u.Position.Y.ToFloat()));
    }

    /// <summary>
    /// The largest group (at least <paramref name="minimum"/>) of one player's armed units, moving ones first, farther than
    /// <paramref name="awayRadius"/> from <paramref name="away"/> when given.
    /// </summary>
    public List<int>? Army(int minimum = 4, Vector2? away = null, float awayRadius = 0)
    {
        var armed = World.Units.Where(u => u.Owner >= 0 && !u.IsStructure && u.Weapons.Count > 0 && u.Layer == SimWorld.SurfaceLayer &&
                                           (away is not { } a || Cell(u).DistanceTo(a) > awayRadius)).ToList();
        List<int>? best = null;
        var bestScore = 0;
        foreach (var unit in armed)
        {
            var group = armed.Where(o => o.Owner == unit.Owner && Distance(o, unit) < 10f).ToList();
            var score = group.Count * 2 + group.Count(o => o.IsMoving);
            if (group.Count >= minimum && score > bestScore)
            {
                bestScore = score;
                best = group.Select(o => o.Id).ToList();
            }
        }

        return best;
    }

    /// <summary>A harvester or container transporter on its way (a convoy to follow), or null.</summary>
    public int? Convoy(Random random, Vector2? away = null, float awayRadius = 0)
    {
        var moving = World.Units.Where(u => u.Owner >= 0 && u.Stats.Harvest != null && u.IsMoving && u.Layer == SimWorld.SurfaceLayer &&
                                            (away is not { } a || Cell(u).DistanceTo(a) > awayRadius)).ToList();
        return moving.Count == 0 ? null : moving[random.Next(moving.Count)].Id;
    }

    /// <summary>Centre of the units still alive, or null when fewer than <paramref name="minimum"/> are left.</summary>
    public Vector2? Track(IReadOnlyList<int> ids, int minimum = 1)
    {
        float x = 0, y = 0;
        var count = 0;
        foreach (var id in ids)
        {
            if (World.Find(id) is not { } unit)
                continue;
            x += unit.Position.X.ToFloat();
            y += unit.Position.Y.ToFloat();
            count++;
        }

        return count < Math.Max(minimum, 1) ? null : new Vector2(x / count, y / count);
    }

    private static Vector2 Cell(Unit unit) => new(unit.Position.X.ToFloat(), unit.Position.Y.ToFloat());

    private static float Distance(Unit a, Unit b) =>
        new Vector2(a.Position.X.ToFloat() - b.Position.X.ToFloat(), a.Position.Y.ToFloat() - b.Position.Y.ToFloat()).Length();

    /// <summary>One line for the log: setup, warm-up and state.</summary>
    public string Describe() =>
        $"{string.Join(", ", Setup.ComputerSlots.Select(s => $"P{s.Player} {s.Faction} {s.Difficulty}"))}; warm-up {WarmupTicks / SimWorld.TicksPerSecond / 60}:{WarmupTicks / SimWorld.TicksPerSecond % 60:00} " +
        $"game time in {WarmupTime.TotalMilliseconds:0} ms ({MainThreadCalls} main-thread lookups; before it {_prepared} meshes read and catalogs built in {_prepareMs:0} ms, " +
        $"computer players set up in {BeginTime.TotalMilliseconds:0} ms), {World.Units.Count} entities " +
        $"({World.Units.Count(u => u.IsStructure && u.Owner >= 0)} buildings, {World.Units.Count(u => !u.IsStructure && u.Owner >= 0 && u.Weapons.Count > 0)} armed units)";
}
