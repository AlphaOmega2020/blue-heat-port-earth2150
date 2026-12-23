using Earth2150.Audio;
using Earth2150.Campaigns;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Effects;
using Earth2150.Formats.Par;
using Earth2150.Persistence;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// The sounds of the domes over UCS construction sites and the effect at their edges (issue #196), counted on the running players and
/// effects after every tick. Used by "assist" (each moment once), "fog" (nothing out of sight) and "campaign" (a world that is not
/// shown); the scenario "domes" goes through some other ways the looped sound ends or stops (<see cref="DomesScenario"/>), and
/// takes the pictures.
/// </summary>
public partial class QaDriver
{
    private const string DomeEffectMesh = "PYEXP_LCB";

    /// <summary>
    /// A sound or an effect of a dome that started in a tick. The rest only for the effect: <paramref name="Ground"/> is the ground then at
    /// the north or west end of its edge (it is levelled while the site goes up, so it cannot be asked for later).
    /// </summary>
    private readonly record struct DomeStart(int Tick, string What, Vector3 At, Vector3 Facing, float Ground = 0f, float Speed = 0f);

    /// <summary>Notes what a world's domes start, from when it is made until it is disposed of.</summary>
    private sealed class DomeWatch : IDisposable
    {
        private readonly SimulationView _view;
        private readonly Node _combat;
        private readonly AudioStream? _closing = Wave("BS_Copula_Open", false);
        private readonly AudioStream? _opening = Wave("BS_Copula_Close", false);
        private readonly AudioStream? _work = Wave("BS_Build", true);
        private readonly HashSet<AudioStreamPlayer3D> _playing = [];
        private readonly Dictionary<EffectInstance, float> _shown = [];

        public List<DomeStart> Starts { get; } = [];
        /// <summary>The ticks a loop was heard in, with its place.</summary>
        public List<(int Tick, Vector3 At)> Heard { get; } = [];
        public bool HasWaves => _closing != null && _opening != null && _work != null;

        public DomeWatch(SimulationView view, Node combat)
        {
            _view = view;
            _combat = combat;
            Note(false);
            view.TickEvents += OnTick;
        }

        /// <summary>The loops there are now, playing or not.</summary>
        public List<AudioStreamPlayer3D> Loops() =>
            _combat.GetChildren().OfType<AudioStreamPlayer3D>().Where(p => p.Stream == _work && !p.IsQueuedForDeletion()).ToList();

        /// <summary>Whether the site's loop is heard now; other sites may be at work too.</summary>
        public bool Hears(Unit site) => Loops().Any(p => p.Playing && OnSite(site, p.GlobalPosition));

        public int StartsOf(Unit site) => Starts.Count(s => OnSite(site, s.At));

        public void Dispose()
        {
            if (IsInstanceValid(_view))
                _view.TickEvents -= OnTick;
        }

        private static AudioStreamWav? Wave(string pack, bool loop) =>
            AudioService.Instance is { Library: { } library } audio && library.TryGetPack(pack, out var found) && found.Entries.Count == 1
                ? audio.GetStream(found.Entries[0].WavePath, loop)
                : null;

        private void OnTick(IReadOnlyList<SimEvent> events) => Note(true);

        private void Note(bool record)
        {
            var tick = _view.World.Tick;
            foreach (var player in AudioService.Instance?.GetChildren().OfType<AudioStreamPlayer3D>() ?? [])
            {
                var what = !player.Playing ? null : player.Stream == _closing ? "first sound" : player.Stream == _opening ? "last sound" : null;
                if (what == null)
                    _playing.Remove(player);
                else if (_playing.Add(player) && record)
                    Starts.Add(new DomeStart((int)tick, what, player.GlobalPosition, default));
            }

            foreach (var effect in _combat.GetChildren().OfType<EffectInstance>().Where(e => e.EffectName.Contains(DomeEffectMesh, StringComparison.OrdinalIgnoreCase)))
            {
                if (!effect.InUse)
                {
                    _shown.Remove(effect);
                    continue;
                }

                // Given back and taken again since the last tick: it has started anew.
                if ((!_shown.TryGetValue(effect, out var elapsed) || effect.Elapsed < elapsed) && record)
                {
                    var (at, facing) = (effect.GlobalPosition, effect.GlobalBasis.X.Normalized());
                    var end = SideOf(facing) is 0 or 2 ? new Vector2(at.X - 0.5f, at.Z) : new Vector2(at.X, at.Z - 0.5f);
                    Starts.Add(new DomeStart((int)tick, "effect", at, facing, _view.HeightOn(SimWorld.SurfaceLayer, Mathf.Round(end.X), Mathf.Round(end.Y)), effect.SpeedScale));
                }

                _shown[effect] = effect.Elapsed;
            }

            if (record)
                Heard.AddRange(Loops().Where(p => p.Playing).Select(p => ((int)tick, p.GlobalPosition)));
        }
    }

    private DomeWatch WatchDomes() => new(_view, GetTree().CurrentScene.GetNode("Combat"));

    /// <summary>The side an effect faces, counted as <see cref="ScaffoldEdge.Side"/>: 0 north (-Z), 1 east, 2 south, 3 west.</summary>
    private static int SideOf(Vector3 facing) => Mathf.Abs(facing.X) > Mathf.Abs(facing.Z) ? facing.X > 0 ? 1 : 3 : facing.Z > 0 ? 2 : 0;

    private static bool OnSite(Unit site, Vector3 at) => site.Footprint.Any(c => at.X >= c.X - 0.1f && at.X <= c.X + 1.1f && at.Z >= c.Y - 0.1f && at.Z <= c.Y + 1.1f);

    /// <summary>What a site's dome started, by the site's own tick: its first is 1 (the event names the tick before it was done).</summary>
    private static List<(int Progress, string What)> DomeMoments(DomeWatch watch, Unit site, int upAt) =>
        watch.Starts.Where(s => OnSite(site, s.At)).Select(s => (s.Tick - upAt, s.What)).Distinct().ToList();

    /// <summary>
    /// The effects a site's dome started against what its scaffold demands, from the rules and the scaffold's mesh, not the presenter's: its
    /// edges at the site's own turn, the first pass at the site's tick 6 and the second at <paramref name="closing"/> - 5 (the site's tick as in
    /// <see cref="DomeMoments"/>), each on the ground at the north or west end of its edge, at the game's speed. <c>Spread</c> is how far the
    /// ground at the edges differs: on level ground a wrong height cannot show.
    /// </summary>
    private (bool Same, string Detail, int Quarter, bool TwoPasses, float Spread) DomeEffectsAtEdges(DomeWatch watch, Unit site, int closing)
    {
        var rules = GameAssets.Rules;
        var scaffold = ParScaffold.Of(rules, rules.Find(site.TypeId.Split('#')[0].Trim()));
        var quarter = FootprintShape.Bucket(site.Heading);
        var flags = (scaffold?.Model as EarthTool.PAR.Models.Building)?.CopulaAnimationFlags ?? 0;
        var footprint = GameAssets.GetMeshInfo($"meshes\\{scaffold?.Mesh ?? scaffold?.Name}.msh")?.Footprint;
        var edges = ScaffoldEdges.Of(footprint?.Offsets(quarter * 64) ?? [], flags, quarter);
        var upAt = (int)(_events.OfType<ConstructionStarted>().FirstOrDefault(e => e.StructureId == site.Id)?.Tick ?? 0);
        var (cellX, cellY) = site.Position.Cell;
        var speed = (float)Math.Max(_view.TimeScale, 0.05);
        // The tick, the place in half cells and the side; lists, so that a second effect at an edge shows.
        var due = edges.First.Select(e => (Progress: 6, Edge: e)).Concat(edges.Second.Select(e => (Progress: closing - 5, Edge: e)))
            .Select(p => (p.Progress, Mathf.RoundToInt((cellX + p.Edge.Middle.X) * 2), Mathf.RoundToInt((cellY + p.Edge.Middle.Y) * 2), p.Edge.Side)).Order().ToList();
        // Not OnSite: a scaffold's edge may lie away from the building's own cells.
        var effects = watch.Starts.Where(s => s.What == "effect").ToList();
        var shown = effects.Select(s => (s.Tick - upAt, Mathf.RoundToInt(s.At.X * 2), Mathf.RoundToInt(s.At.Z * 2), SideOf(s.Facing))).Order().ToList();
        var high = effects.Count(s => Math.Abs(s.At.Y - s.Ground) >= 0.01f);
        var slow = effects.Count(s => Math.Abs(s.Speed - speed) >= 0.01f);
        var same = due.Count > 0 && shown.SequenceEqual(due) && high == 0 && slow == 0;
        var spread = effects.Count > 0 ? effects.Max(s => s.Ground) - effects.Min(s => s.Ground) : 0f;
        var detail = $"scaffold {scaffold?.Name}, quarter {quarter}, closing {closing}, up at {upAt}: {shown.Count} effects for {edges.First.Count} + {edges.Second.Count} edges, " +
                     $"{due.Except(shown).Count()} missing, {shown.Except(due).Count()} not expected, " +
                     $"{high} at the wrong height, {slow} at the wrong speed (expected {speed:0.00})";
        return (same, detail, quarter, edges.Second.Count > 0, spread);
    }

    /// <summary>
    /// A finished UCS building's whole dome: each moment once and at its tick, the loop for the work only, and the effect once at every
    /// outer edge of its cells, facing outwards.
    /// </summary>
    private void CheckDomeShow(string name, DomeWatch watch, Unit building, int upAt, int closing, int work)
    {
        Check($"{name}: the waves of the dome are there", watch.HasWaves);
        var moments = DomeMoments(watch, building, upAt);
        var singles = watch.Starts.Count(s => s.What != "effect" && OnSite(building, s.At));
        Check($"{name}: each moment of the dome comes once, at its own tick", singles == 2 &&
                moments.SequenceEqual([(1, "first sound"), (6, "effect"), (closing - 5, "effect"), (work, "last sound")]),
            $"closing {closing}, work {work}: {string.Join(", ", moments)}; {singles} sounds");

        var heard = watch.Heard.Where(h => OnSite(building, h.At)).Select(h => h.Tick - upAt).ToList();
        // It ends with a frame, not with a tick: a frame steps up to 5 ticks.
        Check($"{name}: the loop is heard for the work only, without a gap", heard.Count > 0 && heard[0] == closing && heard[^1] >= work - 1 && heard[^1] < work + 5 &&
                                                                             heard.SequenceEqual(Enumerable.Range(closing, heard.Count)),
            heard.Count == 0 ? "never" : $"{heard[0]}..{heard[^1]}, {heard.Count} ticks, work {closing}..{work - 1}");

        var cells = building.Footprint.ToHashSet();
        var outer = cells.Sum(c => new[] { (c.X - 1, c.Y), (c.X + 1, c.Y), (c.X, c.Y - 1), (c.X, c.Y + 1) }.Count(n => !cells.Contains(n)));
        var effects = watch.Starts.Where(s => s.What == "effect" && OnSite(building, s.At)).ToList();
        static (int, int) CellAt(Vector3 p) => (Mathf.FloorToInt(p.X), Mathf.FloorToInt(p.Z));
        var outwards = effects.Count(e => cells.Contains(CellAt(e.At - e.Facing * 0.5f)) && !cells.Contains(CellAt(e.At + e.Facing * 0.5f)));
        var places = effects.Select(e => (Mathf.RoundToInt(e.At.X * 2), Mathf.RoundToInt(e.At.Z * 2))).Distinct().Count();
        Check($"{name}: the effect stands on every outer edge once and faces outwards", effects.Count == outer && places == outer && outwards == outer,
            $"{outer} edges, {effects.Count} effects at {places} places, {outwards} outwards; first pass {effects.Count(e => e.Tick - upAt == 6)}");
    }

    // ------------------------------------------------------------------ the scenario "domes"

    /// <summary>
    /// Some ways the loop of a site at work ends or stops (not a sale, not a plain removal by a script), one site each: destroyed, blown
    /// up, handed over by a script, the tunnels shown, another player watched, the pause key, the Esc menu, the two together, the
    /// presenter's sounds off, a save loaded. The waves are real players: their place in the sound tells a pause from a stop. A site built
    /// from beginning to end under the tunnels' view is silent. Then the pictures: every shape of dome in both passes.
    /// </summary>
    private async Task DomesScenario()
    {
        if (!await RequireGame())
            return;
        var taken = new List<(int X, int Y)>();
        // First: a load replays the inputs alone, so before it the player pays for the site and is given nothing.
        if (await SiteAtWork(taken) is { } saved)
            await DomeLoaded(saved);
        _world.SetMoney(_player, 5000000);
        if (await SiteAtWork(taken) is { } lost)
            await DomeEndsWith("a site destroyed", lost, 60, () => _world.ScriptKillUnit(lost.Id));
        const int countdown = SimWorld.SelfDestructTicks + 20;
        if (await SiteAtWork(taken, countdown) is { } blown)
            await DomeEndsWith("a site blown up by its owner", blown, countdown, () => _world.Issue(new SelfDestructCommand(_player, blown.Id, true)));

        await DomeHandedOver(taken);
        await DomeUnderTunnels(taken);
        if (await SiteAtWork(taken) is not { } site)
            return;
        await DomeUnseen(site);
        await DomePaused(site);
        await DomePictures();
    }

    /// <summary>
    /// A UCS power plant of the player at work, with the camera over it and its loop heard, at least <paramref name="left"/> ticks before
    /// its work ends. It is ordered without a builder, as it needs none once it stands.
    /// </summary>
    private async Task<Unit?> SiteAtWork(List<(int X, int Y)> taken, int left = 60)
    {
        if (await OwnDomeSite("UCSBPP", taken) is not { } site)
            return null;
        using var watch = WatchDomes();
        await FastForward(() => site.BuildProgress.ToFloat() >= site.Stats.WorkTicks - left - 60, 120, 4);
        await Frames(5);
        var heard = watch.Loops().Count(p => p.Playing && OnSite(site, p.GlobalPosition));
        var ready = heard == 1 && site.BuildProgress.ToFloat() < site.Stats.WorkTicks - left;
        Check("a site at work is heard", ready, $"{heard} loops, progress {site.BuildProgress} of {site.Stats.WorkTicks}");
        return ready ? site : null;
    }

    private async Task<Unit?> OwnDomeSite(string type, List<(int X, int Y)> taken, byte turn = 128, float distance = 14, bool slope = false)
    {
        var blueprint = RulesAdapter.BuildingBlueprint(type, []);
        var stats = RulesAdapter.ForBlueprint(blueprint);
        var heading = LevelLoader.SimHeading(turn);
        foreach (var research in stats.RequiredResearch.Where(r => !_world.Player(_player).Research.Has(r)))
            _world.GrantResearch(_player, research);
        var home = Home().Cell;
        var places = Enumerable.Range(5, Math.Max(_world.Nav.Width, _world.Nav.Height)).SelectMany(r => Ring(home, r))
            .Where(c => taken.All(t => Math.Max(Math.Abs(t.X - c.X), Math.Abs(t.Y - c.Y)) >= 7) &&
                        _world.SiteProblem(stats, SimWorld.FootprintOf(stats, c, heading), heading, c) == null);
        // On a slope: the steepest of the nearest places, else the nearest.
        (int X, int Y)? found = (slope ? places.Take(1500).OrderByDescending(Rise) : places).Select(c => ((int X, int Y)?)c).FirstOrDefault();
        float Rise((int X, int Y) c)
        {
            var heights = SimWorld.FootprintOf(stats, c, heading).SelectMany(f => new[] { (f.X, f.Y), (f.X + 1, f.Y), (f.X, f.Y + 1), (f.X + 1, f.Y + 1) })
                .Select(v => _view.HeightSampler(v.Item1, v.Item2)).ToList();
            return heights.Max() - heights.Min();
        }

        if (found is not { } cell)
        {
            GD.Print($"QA NOTE {_scenario}: no place for {type} on this map");
            return null;
        }

        taken.Add(cell);
        LookCell(cell.X, cell.Y, distance);
        var known = _world.Units.Select(u => u.Id).ToHashSet();
        _world.Issue(new BuildCommand(_player, [], blueprint, cell.X, cell.Y, heading));
        Unit? site = null;
        await FastForward(() => (site = _world.Units.FirstOrDefault(u => !known.Contains(u.Id) && u.Owner == _player && u.UnderConstruction && u.TypeId == blueprint)) != null, 5, 1);
        Check($"a construction site of {type}", site != null, $"at {cell}");
        return site;
    }

    /// <summary>The site goes before its work is done: its loop ends with it, and its last sound never comes, not even when it was due.</summary>
    private async Task DomeEndsWith(string name, Unit site, int within, Action end)
    {
        using var watch = WatchDomes();
        var due = _world.Tick + site.Stats.WorkTicks - site.BuildProgress.FloorToInt();
        end();
        await FastForward(() => _world.Find(site.Id) == null, within / (double)SimWorld.TicksPerSecond, 4);
        await Frames(3);
        var gone = _world.Find(site.Id) == null && _world.Tick < due;
        var loops = watch.Loops().Count;
        await FastForward(() => _world.Tick > due + 5, 30, 4);
        var last = watch.Starts.Count(s => s.What == "last sound");
        Check($"{name}: its loop ends and its last sound never comes", gone && loops == 0 && _world.Tick > due && last == 0,
            $"gone before its work was done {gone}, {loops} loops, {last} last sounds at tick {_world.Tick}, due at {due}");
    }

    /// <summary>A script gives the site to another player: it is a new unit, whose loop takes over from the old one's.</summary>
    private async Task DomeHandedOver(List<(int X, int Y)> taken)
    {
        if (await SiteAtWork(taken) is not { } site)
            return;
        using var watch = WatchDomes();
        var before = watch.Loops();
        var other = _world.Units.First(u => u.Owner != _player && u.IsStructure).Owner;
        // Its new owner's: seen by the player as long as the player sees the place.
        _world.ScriptShowArea(1 << _player, site.Position.Cell.X, site.Position.Cell.Y, 2);
        var copy = _world.ScriptTransferUnit(site.Id, other);
        await FastForward(() => false, 0.5, 1);
        var loops = watch.Loops();
        Check("a site handed over by a script: the new unit's loop takes over", copy != null && copy.Id != site.Id && before.Count == 1 && loops.Count == 1 &&
                                                                                loops[0] != before[0] && loops[0].Playing && OnSite(copy, loops[0].GlobalPosition),
            $"{before.Count} loops before, {loops.Count} after, another player {(loops.Count == 1 && before.Count == 1 ? loops[0] != before[0] : null)}, playing {loops.FirstOrDefault()?.Playing}");
        if (copy != null)
            _world.ScriptRemoveUnit(copy.Id);
        _world.ScriptHideArea(1 << _player, site.Position.Cell.X, site.Position.Cell.Y);
        await Frames(3);
    }

    /// <summary>
    /// A site goes up and its work ends while the tunnels are shown, with the camera over it: the player's own, so only the layer hides it.
    /// None of its moments sounds or shows, and its loop is never heard.
    /// </summary>
    private async Task DomeUnderTunnels(List<(int X, int Y)> taken)
    {
        using var watch = WatchDomes();
        LayerView.Active?.RequestLayer(SimWorld.UndergroundLayer, instant: true); // before the first moment, the site's first tick
        await Frames(4);
        if (await OwnDomeSite("UCSBPP", taken) is { } site)
        {
            var under = LayerView.IsUnderground;
            await FastForward(() => site.BuildProgress.ToFloat() >= site.Stats.WorkTicks + 5, 120, 4);
            var (starts, heard) = (watch.StartsOf(site), watch.Heard.Count(h => OnSite(site, h.At)));
            Check("a site built while the tunnels are shown: no sound, no effect, no loop", under && LayerView.IsUnderground && site.UnderConstruction &&
                                                                                          site.BuildProgress.ToFloat() > site.Stats.WorkTicks && starts == 0 && heard == 0,
                $"progress {site.BuildProgress}, work until {site.Stats.WorkTicks}: {starts} sounds and effects, loop heard in {heard} ticks");
            _world.ScriptRemoveUnit(site.Id);
        }

        LayerView.Active?.RequestLayer(SimWorld.SurfaceLayer, instant: true);
        await Frames(4);
    }

    /// <summary>
    /// The tunnels shown, the presenter's sounds off (as in the menu's battle), then another player watched: the loop stops, and starts
    /// again after it.
    /// </summary>
    private async Task DomeUnseen(Unit site)
    {
        using var watch = WatchDomes();
        bool Heard() => watch.Loops() is [{ Playing: true }];
        async Task Away(string name, Action leave, Func<bool> left, Action back)
        {
            leave();
            await Frames(4);
            var (away, silent) = (left(), !Heard());
            back();
            await Frames(4);
            Check($"{name}: the loop stops, and goes on after it", away && silent && Heard() && site.UnderConstruction, $"away {away}, silent {silent}, back {Heard()}");
        }

        await Away("the tunnels shown", () => LayerView.Active?.RequestLayer(SimWorld.UndergroundLayer, instant: true), () => LayerView.IsUnderground,
            () => LayerView.Active?.RequestLayer(SimWorld.SurfaceLayer, instant: true));
        var combat = GetTree().CurrentScene.GetNode<CombatPresenter>("Combat");
        await Away("the sounds off", () => combat.Sounds = false, () => !combat.Sounds, () => combat.Sounds = true);
        if (GameSession.Current is not { } session)
        {
            Check("a game session", false);
            return;
        }

        var other = _world.Units.First(u => u.Owner != _player && u.IsStructure).Owner;
        await WithFog(async () => await Away("another player watched", () => session.ViewAs(other),
            () => _view.Fog?.Player == other && !_world.IsVisibleTo(other, site), () => session.ViewAs(_player)));
    }

    /// <summary>
    /// The pause key holds the loop at its place in the sound and lets it go on from there. The Esc menu stops the scene: silent, and
    /// on afterwards; opened over the pause key it must not set the loop going (Godot lets a paused sound go on with the scene).
    /// </summary>
    private async Task DomePaused(Unit site)
    {
        using var watch = WatchDomes();
        if (watch.Loops() is not [{ Playing: true } loop])
        {
            Check("a loop to pause", false);
            return;
        }

        var length = loop.Stream.GetLength();
        // How far the sound has gone on, round its end.
        double Since(double from) => Mathf.PosMod(loop.GetPlaybackPosition() - from, length);
        async Task<double> Went()
        {
            await Frames(5); // the sound's thread takes a pause in with its next buffer
            var from = loop.GetPlaybackPosition();
            await Frames(30);
            return Since(from);
        }

        var pause = InputBindings.PrimaryKey(KeyActions.Pause);
        var running = await Went();
        Check("the loop goes on while the game does", running > 0, $"{running:0.00} s of {length:0.00} s");
        Key(pause);
        await Frames(5);
        var at = loop.GetPlaybackPosition();
        var held = await Went();
        var tick = _world.Tick;
        Check("the pause key holds the loop", _view.TimeScale == 0 && held == 0 && watch.Loops() is [var same] && same == loop, $"{held:0.00} s, at {at:0.00} s");

        await EscMenu();
        held = await Went();
        Check("the Esc menu over the pause key does not set it going", _view.TimeScale == 0 && _world.Tick == tick && held == 0, $"{held:0.00} s, tick {tick} -> {_world.Tick}");
        var pressed = Time.GetTicksMsec();
        Key(pause);
        await Frames(3);
        var since = Since(at);
        var passed = (Time.GetTicksMsec() - pressed) / 1000.0; // the sound runs by the clock: slow frames take it farther
        Check("after the pause it goes on from its place", _view.TimeScale > 0 && loop.Playing && since < passed + 0.3 && await Went() > 0,
            $"held at {at:0.00} s, now {since:0.00} s farther in {passed:0.00} s");

        var (menu, silent) = await EscMenu();
        Check("the Esc menu silences the loop, and it goes on after it", menu && silent == 0 && loop.Playing && await Went() > 0 && site.UnderConstruction, $"open {menu}, {silent:0.00} s meanwhile");

        async Task<(bool Open, double Went)> EscMenu()
        {
            Key(Godot.Key.Escape);
            await Frames(10);
            if (!GetTree().Paused)
            {
                Key(Godot.Key.Escape); // the first one ended a mode or a selection
                await Frames(10);
            }

            var open = GetTree().Paused;
            var went = await Went();
            Key(Godot.Key.Escape);
            await Frames(10);
            return (open && !GetTree().Paused, went);
        }
    }

    /// <summary>A save made while the site is at work: nothing of its dome is heard or shown while it loads, its loop as soon as it is shown.</summary>
    private async Task DomeLoaded(Unit site)
    {
        if (GameSession.Current is not { } session || HudMessageLog.Current is not { } log)
        {
            Check("message history and game session", false);
            return;
        }

        var (id, progress) = (site.Id, site.BuildProgress.FloorToInt());
        var noisy = 0;
        var loading = 0;
        void Listen()
        {
            if (!GameSession.FastForwarding)
                return;
            loading++;
            // By the scene, as the watch would: this one does not exist before the level is there.
            if (GetTree().CurrentScene?.GetNodeOrNull("Combat") is { } combat)
                noisy += combat.GetChildren().OfType<AudioStreamPlayer3D>().Count(p => p.Playing);
        }

        GetTree().ProcessFrame += Listen;
        try
        {
            if (await LoadSave(session.Snapshot("").ToJson(), log, "QA domes") == null)
                return;
        }
        finally
        {
            GetTree().ProcessFrame -= Listen;
        }

        using var watch = WatchDomes();
        await Frames(10);
        var loaded = _world.Find(id);
        var loops = watch.Loops();
        Check("a loaded save: silent while it loads, then the loop of the site at work", loading > 0 && noisy == 0 && loaded is { UnderConstruction: true } &&
                                                                                        loops is [{ Playing: true }] && OnSite(loaded, loops[0].GlobalPosition) && watch.Starts.Count == 0,
            $"{noisy} loops in {loading} frames of loading; saved at {progress}, now {loaded?.BuildProgress} of {loaded?.Stats.WorkTicks}, {loops.Count} loops, {watch.Starts.Count} moments made up");
    }

    /// <summary>
    /// Both passes of every shape of scaffold, each turned another way; the effect of each stands at the scaffold's own edges of its pass,
    /// at the pass's tick of the site, on the ground at the edge's end, at the game's speed, facing outwards. A map without a shore leaves
    /// the shipyard out, with a note.
    /// </summary>
    private async Task DomePictures()
    {
        var taken = new List<(int X, int Y)>();
        var quarters = new HashSet<int>(); // of the scaffolds with two passes: the turn makes the edges of each differ
        byte turn = 0;
        var rules = GameAssets.Rules;
        foreach (var type in HudCatalog.Buildings(ParFaction.UCS).DistinctBy(b => ParScaffold.Of(rules, rules.Find(b.Type))?.Name).Select(b => b.Type))
        {
            using var watch = WatchDomes();
            if (await OwnDomeSite(type, taken, turn, 10) is not { } site)
                continue;
            turn += 64;
            var closing = DomeClosingFrame(site);
            await FastForward(() => site.BuildProgress.ToFloat() >= 20, 10, 1);
            await Shot($"{type}_first");
            await FastForward(() => site.BuildProgress.ToFloat() >= closing + 9, 10, 1);
            await Shot($"{type}_second");
            var (same, detail, quarter, twoPasses, _) = DomeEffectsAtEdges(watch, site, closing);
            if (twoPasses)
                quarters.Add(quarter);
            Check($"{type}: the effect of each pass stands at its edges, at its tick, height and speed, facing outwards", same, detail);
            _world.ScriptRemoveUnit(site.Id);
        }

        // Without two turns of scaffolds with two passes, an edge that ignores the turn would pass.
        Check("the passes are seen at more than one turn of the scaffolds that have two", quarters.Count >= 2, $"turns {string.Join(", ", quarters.Order())}");

        // The game faster, and a slope: the effect keeps up with the dome and stands on the ground at each edge.
        while (_view.TimeScale is > 0 and < 2.5)
        {
            var speed = _view.TimeScale;
            Key(InputBindings.PrimaryKey(KeyActions.SpeedUp));
            await Frames(2);
            if (_view.TimeScale <= speed)
                break;
        }

        using var fast = WatchDomes();
        if (await OwnDomeSite("UCSBPP", taken, 128, 10, slope: true) is { } steep)
        {
            var closing = DomeClosingFrame(steep);
            await FastForward(() => steep.BuildProgress.ToFloat() >= 20, 10, 1);
            await Shot("slope_fast_first");
            await FastForward(() => steep.BuildProgress.ToFloat() >= closing + 9, 10, 1);
            await Shot("slope_fast_second");
            // On level ground every height is the same and the check would prove nothing about it.
            var (same, detail, _, _, spread) = DomeEffectsAtEdges(fast, steep, closing);
            Check("a faster game on a slope: the effects run at its speed and stand on the ground at each edge", _view.TimeScale >= 2.5 && same && spread > 0.05f,
                $"game {_view.TimeScale:0.00}, the edges' ground differs by {spread:0.00}: {detail}");
        }

        Key(InputBindings.PrimaryKey(KeyActions.SpeedDefault));
        await Frames(2);
    }

    // ------------------------------------------------------------------ "fog" and "campaign"

    /// <summary>
    /// The dome of a site nobody of the own side sees (<see cref="SiteDomeUntold"/>), with the camera over it: silent up to its work, nothing made
    /// up when it is seen then, and its loop heard only while it is seen (by any cell of the building).
    /// </summary>
    private async Task DomeSilentOutOfSight(DomeWatch watch, Unit site, int upAt)
    {
        var cell = site.Position.Cell;
        LookCell(cell.X, cell.Y, 14);
        await FastForward(() => site.BuildProgress.ToFloat() >= site.Stats.Structure!.DomeClosingTicks + 40, 60, 2); // ! : a building
        var passed = DomeClosingFrame(site);
        var unseen = !_world.IsVisibleTo(_player, site);
        var (starts, heard) = (watch.StartsOf(site), watch.Heard.Count(h => OnSite(site, h.At)));
        Check("a dome closes out of sight: no sound, no effect, no loop", unseen && site.BuildProgress.ToFloat() > passed && starts == 0 && heard == 0,
            $"unseen {unseen}, up at {upAt}, progress {site.BuildProgress} past {passed}: {starts} sounds and effects, loop heard in {heard} ticks");

        // First seen by another cell of the building, the site's own staying dark: radius 0 lights that one cell only.
        var other = site.Footprint.Where(c => c != cell).OrderByDescending(c => Math.Max(Math.Abs(c.X - cell.X), Math.Abs(c.Y - cell.Y))).Select(c => ((int X, int Y)?)c).FirstOrDefault();
        if (other is { } far)
        {
            await Sight(far, true, 0);
            var (ownDark, byCell, heardByCell) = (!_world.IsCellVisible(_player, cell.X, cell.Y), _world.IsVisibleTo(_player, site), watch.Hears(site));
            await Sight(far, false);
            Check("a site seen by another cell of its building is seen and its loop heard", ownDark && byCell && heardByCell, $"own cell dark {ownDark}, site seen {byCell}, loop heard {heardByCell}, seen by {far}");
        }
        else
        {
            Check("a site of more than one cell", false, $"{site.Footprint.Count} cells");
        }

        var loops = new List<bool>();
        foreach (var sees in new[] { true, false, true, false })
        {
            await Sight(cell, sees);
            loops.Add(watch.Hears(site));
        }

        Check("the loop of the work is heard in sight only", loops.SequenceEqual([true, false, true, false]) && site.BuildProgress.ToFloat() < site.Stats.WorkTicks,
            $"seen, lost, seen, lost: {string.Join(", ", loops)}, progress {site.BuildProgress} of {site.Stats.WorkTicks}");
        Check("what was missed is not made up when the site is seen", watch.StartsOf(site) == 0, $"{watch.StartsOf(site)} sounds and effects");
    }

    /// <summary>
    /// A site in the home base while the mission is shown: its loop is heard in the base only, again after coming back, and not when its work was
    /// done meanwhile.
    /// </summary>
    private async Task DomeInHiddenWorld(CampaignWorlds worlds)
    {
        var world = worlds.BaseWorld;
        var player = worlds.LocalPlayer;
        var blueprint = RulesAdapter.BuildingBlueprint("UCSBPP", []);
        var stats = RulesAdapter.ForBlueprint(blueprint);
        var heading = LevelLoader.SimHeading(128);
        var home = world.Units.Where(u => u.Owner == player && u.IsStructure).OrderBy(u => u.Id).First().Position.Cell;
        var place = Enumerable.Range(4, 40).SelectMany(r => Ring(home, r))
            .Where(c => world.SiteProblem(stats, SimWorld.FootprintOf(stats, c, heading), heading, c) == null).Select(c => ((int X, int Y)?)c).FirstOrDefault();
        if (place is not { } cell || worlds.BaseView.GetParent().GetNodeOrNull("Combat") is not { } combat)
        {
            Check("a place for a site in the home base", false, $"{place}");
            return;
        }

        foreach (var research in stats.RequiredResearch)
            world.GrantResearch(player, research);
        var money = world.Player(player).Money;
        world.SetMoney(player, money + 100000);
        var known = world.Units.Select(u => u.Id).ToHashSet();
        world.Issue(new BuildCommand(player, [], blueprint, cell.X, cell.Y, heading));
        Unit? site = null;
        await FastForward(() => (site = world.Units.FirstOrDefault(u => !known.Contains(u.Id) && u.UnderConstruction && u.TypeId == blueprint)) != null, 5, 1);
        world.SetMoney(player, money);
        if (site == null)
        {
            Check("a site in the home base", false, $"at {cell}");
            return;
        }

        using var watch = new DomeWatch(worlds.BaseView, combat);
        async Task<bool> HeardIn(bool inBase)
        {
            worlds.SwitchNow(inBase);
            if (inBase)
                _camera.LookAtPoint(new Vector3(cell.X, 0f, cell.Y), 14);
            await FastForward(() => false, 0.3, 1);
            return watch.Hears(site);
        }

        worlds.SwitchNow(false);
        await FastForward(() => site.BuildProgress.ToFloat() >= stats.WorkTicks * 0.5f, 60, 4);
        var heard = new List<bool>();
        foreach (var inBase in new[] { false, true, false, true, false })
            heard.Add(await HeardIn(inBase));
        Check("a site in the home base is heard while the base is shown", heard.SequenceEqual([false, true, false, true, false]) && site.BuildProgress.ToFloat() < stats.WorkTicks,
            $"mission, base, mission, base, mission: {string.Join(", ", heard)}, progress {site.BuildProgress} of {stats.WorkTicks}");

        await FastForward(() => site.BuildProgress.ToFloat() >= stats.WorkTicks + 5, 60, 4);
        var stillUp = site.UnderConstruction;
        worlds.SwitchNow(true);
        // From the switch on, not some frames later: a loop left running would be heard for the first of them.
        var resumed = watch.Hears(site);
        await Frames(5);
        Check("its work done while the mission was shown: neither loop nor last sound in the base", stillUp && !resumed && watch.Loops().Count == 0 && watch.Starts.All(s => s.What != "last sound"),
            $"opening {stillUp}, resumed {resumed}, {watch.Loops().Count} loops, moments {string.Join(", ", watch.Starts.Select(s => s.What))}");
        world.ScriptRemoveUnit(site.Id);
        worlds.SwitchNow(false);
        await Frames(5);
    }
}
