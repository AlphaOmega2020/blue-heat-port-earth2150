using System.Diagnostics;
using System.Text;
using Earth2150.Camera;
using Earth2150.Core;
using Earth2150.Mission;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.AI.Debug;

/// <summary>
/// DEBUG ONLY (scene res://scenes/debug/AiSkirmish.tscn): AI-vs-AI fast-forward on an original level, no rendering.
/// Every player gets a <see cref="SkirmishAI"/> brain; the world is stepped as fast as possible and a statistics
/// timeline is printed. Run hidden:
///   godot --path game --headless res://scenes/debug/AiSkirmish.tscn -- --no-save --ai-minutes=20 [--level=_Skirmish8]
///     [--difficulty=Normal | --difficulty=Hard,Normal,Easy,Expert (per player in id order)] [--seed=N]
///     [--report-every=60 (seconds)] [--ai-log] [--map-png=DIR (top-down snapshots at each report)]
///     [--day-length=MIN (the game's day, as the option "Tageslänge"; default the original's 13.65; 0 stops the clock at 09:00)]
///     [--catalog-debug (building roles/research and weapon conversions per faction)]
///     [--skirmish=SPEC (slot setup as in Main, e.g. "_Skirmish8;money=20000;p0=normal/ED/0/0;p1=normal/UCS/1/0;p2=open;p3=open";
///      every active slot, human or computer, gets an AI; used by tools/balance/Run-AiSeries.ps1; with type=... the game
///      type's script runs as in Main and decides the end: "GAMETYPE ... RESULT" lists who won and who was defeated)]
///     [--legacy-rules (the rules conversion before the combat-model review, for before/after comparisons)]
///     [--battery=charge|magazine (energy weapon ammunition model, see RulesAdapter.EnergyAmmoModel)]
///     [--cooling=TICKS] [--shield-regen=POINTS] [--shield-damage=PERCENT] (combat experiments, see SimWorld.CombatTuning)
///     [--ai-profile (milliseconds per AI decision phase)] [--no-navy (no shipyards or ships, for comparisons)] [--list-maps (skirmish maps with their start positions)]
///     [--no-ai-platoons (the computer players form no platoons: the units are ordered one by one, as before the platoons existed)]
///     [--old-defence (the defence before the proportional rules, for comparisons: every reserve unit answers every
///      enemy near any building, also enemies standing on their own side)]
///     [--no-ai-scripts (skirmish levels: no original computer-player scripts, the AI's own settings; for comparisons)]
///     [--ai-stats (stall statistics per report and a STALLS line per player at the end: money banked, factories idle
///      with money, idle builders/harvesters, armed units idle for 3+ minutes, units whose orders did not move them for a minute)]
/// The last line "RESULT ..." summarises the game per player (faction, elimination time, kills, losses, income) for series runs;
/// "WINNER ..." names the winning team (or none) with each player's difficulty and remaining value, and "ai cpu" gives the
/// AI's cost per simulation tick and its slowest single update after the first half minute (JIT warm-up).
/// Quits when one team (skirmish teams; otherwise one player) is left or the time is up; walls and bridges do not keep
/// a player alive (as in the simulation's victory rule).
/// Campaign levels ("!111" ...) run their mission script too (MissionRuntime, ticked after every step); the campaign's
/// local player gets no AI (it stays passive) and the report lists each AI player's mission directives.
/// [--mission-difficulty=0|1|2] is the campaign difficulty the script sees (GetDifficultyLevel; default 1). The
/// scripts load the matching computer-player script, which sets the AI's level (see AiPlayer.ApplyScriptLevel).
/// Visual check of the real wiring (SkirmishAI.Attach to a SimulationView, rendering, effects):
///   godot --path game --position -32000,-32000 res://scenes/debug/AiSkirmish.tscn -- --capture=FILE.png --no-save --visual
///     [--warp=SECONDS (fast-forward before presenting, default 420)] [--capture-frames=N (default 150)]
/// </summary>
public partial class AiSkirmishDebug : Node3D
{
    private readonly Dictionary<string, string> _args = new(StringComparer.OrdinalIgnoreCase);
    private SimWorld _world = null!;
    private readonly List<AiPlayer> _ais = [];
    private readonly Dictionary<int, PlayerStats> _stats = [];
    private readonly Dictionary<int, HashSet<int>> _attackers = [];
    private int _endTick;
    private int _reportTicks;
    private int _nextReport;
    private string? _mapDirectory;
    private readonly Stopwatch _simTime = new();
    private readonly Stopwatch _aiTime = new();
    private bool _done;
    private LoadedLevel _level = null!;
    private readonly List<SkirmishAI> _hosts = [];
    private bool _visual;
    private int _frame;
    private MissionRuntime? _mission;
    private Menu.SkirmishSettings? _skirmish;
    private readonly Dictionary<int, Stopwatch> _aiTimePerPlayer = [];
    private double _aiWorstThinkMs;
    private StallTracker? _stalls;

    private sealed class PlayerStats
    {
        public int Earned;
        public int UnitsLost;
        public int BuildingsLost;
        public int Kills;
        public int Produced;
        public int Completed;
        public int Researched;
        public int EliminatedTick = -1;
    }

    public override void _Ready()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            var trimmed = arg.TrimStart('-');
            var eq = trimmed.IndexOf('=');
            _args[eq < 0 ? trimmed : trimmed[..eq]] = eq < 0 ? "" : trimmed[(eq + 1)..];
        }

        // Balance comparisons: the conversion before the combat-model review (see RulesAdapter.Legacy).
        RulesAdapter.Legacy = _args.ContainsKey("legacy-rules");
        if (_args.GetValueOrDefault("battery") is { Length: > 0 } battery)
            RulesAdapter.EnergyAmmoModel = battery;
        if (!GameAssets.Mount(_args.GetValueOrDefault("game-dir"), out var error))
        {
            GD.PushError(error);
            GetTree().Quit(1);
            return;
        }

        var root = new Node3D { Name = "Level" };
        AddChild(root);
        Menu.SkirmishSettings? skirmish = null;
        if (_args.GetValueOrDefault("skirmish") is { Length: > 0 } spec && !Menu.SkirmishSettings.TryParse(spec, out skirmish))
            GD.PushError($"Bad --skirmish spec '{spec}'");
        _skirmish = skirmish;
        if (_args.ContainsKey("list-maps"))
        {
            foreach (var m in Menu.LevelCatalog.Skirmish)
                GD.Print($"MAP {m.Id} '{m.Name}' {m.Width}x{m.Height} starts {m.StartPositions.Count} slots {string.Join(",", m.StartPositions.Select(p => p.Index))}");
        }

        var level = LevelLoader.Load(skirmish?.LevelId ?? (_args.GetValueOrDefault("level") is { Length: > 0 } id ? id : "_Skirmish8"), root,
            seed: ulong.Parse(_args.GetValueOrDefault("seed", "2150")), skirmish: skirmish);
        _world = level.World;
        _level = level;
        // Balance experiments: combat constants (defaults: the original's, see SimWorld.CombatTuning).
        int Tuning(string name, int fallback) => _args.TryGetValue(name, out var v) ? int.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : fallback;
        _world.Combat = _world.Combat with
        {
            CoolingIntervalTicks = Tuning("cooling", _world.Combat.CoolingIntervalTicks),
            ShieldRegenPoints = Tuning("shield-regen", _world.Combat.ShieldRegenPoints),
            ShieldDamagePercent = Tuning("shield-damage", _world.Combat.ShieldDamagePercent),
            // --ammo-fallback=1: the old timed magazine refill instead of supply only (SimWorld.Support).
            AmmoFallback = Tuning("ammo-fallback", _world.Combat.AmmoFallback ? 1 : 0) != 0,
            // --legacy-behaviour=1: idle units as before the unit scripts (SimWorld.Behaviour), for comparisons.
            LegacyIdleEngage = Tuning("legacy-behaviour", _world.Combat.LegacyIdleEngage ? 1 : 0) != 0,
        };
        // --day-length=MIN: the game's clock as the option "Tageslänge" sets it in games (World.DayClockSync); default the original's day.
        if (_args.TryGetValue("day-length", out var dayLength) &&
            double.TryParse(dayLength, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dayMinutes) && !double.IsNaN(dayMinutes))
            _world.SetDayLength((int)Math.Round(Math.Clamp(dayMinutes, 0, 240) * 60 * SimWorld.TicksPerSecond)); // within four hours: no overflow
        _visual = _args.ContainsKey("visual");
        _endTick = (int)(double.Parse(_args.GetValueOrDefault("ai-minutes", "20"), System.Globalization.CultureInfo.InvariantCulture) * 60 * SimWorld.TicksPerSecond);
        _reportTicks = int.Parse(_args.GetValueOrDefault("report-every", "60")) * SimWorld.TicksPerSecond;
        _mapDirectory = _args.GetValueOrDefault("map-png");
        if (_mapDirectory != null)
            System.IO.Directory.CreateDirectory(_mapDirectory);

        var difficulties = _args.GetValueOrDefault("difficulty", "Normal").Split(',').Select(d => Enum.Parse<AiDifficulty>(d, ignoreCase: true)).ToArray();
        var players = _world.Units.Select(u => u.Owner).Where(o => o != SimWorld.NeutralOwner).Distinct().Order().ToList();
        if (_skirmish != null)
            players = players.Where(p => _skirmish.Slot(p)?.IsActive == true).ToList();
        if (_skirmish?.GameType != null)
        {
            // The setup's game type, as World.MissionBridge runs it: the level's units may be gone (RemoveUnits), the
            // script's first state gives each player its default unit, so the players come from the setup and one step
            // runs before the AIs look at the world.
            var active = _skirmish.ActiveSlots.ToList();
            _mission = MissionRuntime.Create(_world, GameAssets.RequireFiles(), level.Mission, level.Id, new MissionContext
            {
                Rules = GameAssets.Rules, LocalPlayer = _skirmish.LocalPlayer, GameType = _skirmish.GameType, GameTypeOptions = _skirmish.GameOptions,
                Players = active.Select(s => s.Player).ToList(), PlayerRaces = active.ToDictionary(s => s.Player, s => (int)s.Faction),
                Log = message => GD.Print($"  [game type] {message}"),
            });
            if (!_mission.IsGameType)
                GD.PushError($"Game type {_skirmish.GameType} not found");
            _world.Step();
            _mission.Tick();
            players = active.Select(s => s.Player).ToList();
            GD.Print($"Game type {_skirmish.GameType}: options [{string.Join(",", _mission.GameType?.Normalize(_skirmish.GameOptions) ?? [])}], players {string.Join(",", players)}");
        }
        else if (level.Id.StartsWith('!'))
        {
            var local = MissionBridge.CampaignLocalPlayer(level.Id) ?? level.LocalPlayer;
            _mission = MissionRuntime.Create(_world, GameAssets.RequireFiles(), level.Mission, level.Id, new MissionContext
            {
                Catalog = MissionBridge.Catalog, Rules = GameAssets.Rules, LocalPlayer = local,
                Difficulty = int.Parse(_args.GetValueOrDefault("mission-difficulty", "1")),
                Log = _args.ContainsKey("ai-log") ? message => GD.Print($"  [mission] {message}") : null,
            });
            if (!_mission.HasScript)
                _mission = null;
            players.Remove(local);
            GD.Print($"Mission {level.Id}: script {(_mission != null ? "running" : "none")}, local player {local} stays passive");
        }

        var seed = int.Parse(_args.GetValueOrDefault("seed", "2150"));
        for (var i = 0; i < players.Count; i++)
        {
            var player = players[i];
            if (SkirmishAI.FactionOf(_world, player) is not { } faction)
                continue;
            var difficulty = _skirmish?.Slot(player)?.Difficulty ?? difficulties[Math.Min(i, difficulties.Length - 1)];
            var host = new SkirmishAI(_world, player, faction, difficulty, seed + player);
            AddChild(host); // hosted for completeness; this driver calls Update itself right after each step
            host.SetProcess(false);
            _hosts.Add(host);
            var ai = host.Brain;
            // Skirmish levels: the original's computer-player script of the level, as in Main (--no-ai-scripts: without,
            // for before/after comparisons).
            if (_mission is not { IsGameType: false } && !_args.ContainsKey("no-ai-scripts") && !host.StartSkirmishScript())
                GD.PushWarning($"AI P{player}: no computer-player script {AiProfile.SkirmishScript(difficulty)} in the archives");
            if (_args.ContainsKey("ai-log"))
                ai.Log = message => GD.Print($"  [ai] {message}");
            ai.ProfilePhases = _args.ContainsKey("ai-profile");
            ai.NavalPlay = !_args.ContainsKey("no-navy"); // before/after comparisons of the naval part
            ai.ProportionalDefence = !_args.ContainsKey("old-defence"); // before/after comparisons of the defence rules
            ai.UsePlatoons = !_args.ContainsKey("no-ai-platoons"); // before/after comparisons of the platoons (issue #10)
            _ais.Add(ai);
            _stats[player] = new PlayerStats();
            var catalog = ai.Catalog;
            GD.Print($"AI P{player} {faction} {ai.Difficulty}: {catalog.Buildings.Count} building options, {catalog.Combat.Count} designs " +
                     $"({catalog.Combat.Count(d => _world.MeetsRequirements(player, d.Stats.RequiredResearch))} without research), builder {catalog.Builder ?? "-"}, " +
                     $"harvester {catalog.Harvesters.FirstOrDefault() ?? "-"}");
            foreach (var b in catalog.Buildings)
                GD.Print($"    {b.Kind,-15} {b.Name,-8} {b.Cost,5} cr  power {b.PowerProduced}/{b.PowerNeeded}  research {b.Stats.RequiredResearch.Count}" +
                         $"{(_world.MeetsRequirements(player, b.Stats.RequiredResearch) ? "" : " (locked)")}  footprint {catalog.Footprint(b.Blueprint, 0, 0, ai.BuildingHeading).Count}");
            foreach (var d in catalog.Combat.Where(d => _world.MeetsRequirements(player, d.Stats.RequiredResearch)).OrderByDescending(d => d.Score).Take(6))
                GD.Print($"    design {d.Blueprint,-32} {d.Cost,5} cr  dps {d.Dps,6:0.0} hp {d.Stats.MaxHp,5} {d.Movement,-6} score {d.Score * 1000:0.00}");
            foreach (var d in catalog.Combat.Where(d => !_world.MeetsRequirements(player, d.Stats.RequiredResearch)).OrderByDescending(d => d.Score).Take(4))
                GD.Print($"    locked {d.Blueprint,-32} {d.Cost,5} cr  dps {d.Dps,6:0.0} hp {d.Stats.MaxHp,5} {d.Movement,-6} score {d.Score * 1000:0.00}");
        }

        // Skirmish setups fight by the simulation's diplomacy (teams are allies); otherwise every AI fights the others.
        if (_mission == null && _skirmish == null)
        {
            foreach (var ai in _ais)
                ai.Opponents = _ais.Select(a => a.Player).Where(p => p != ai.Player).ToHashSet();
        }

        foreach (var ai in _ais)
            _aiTimePerPlayer[ai.Player] = new Stopwatch();
        if (_args.ContainsKey("ai-stats"))
            _stalls = new StallTracker(_world, _ais);

        if (_args.ContainsKey("catalog-debug"))
        {
            var rules = GameAssets.Rules;
            foreach (var faction in new[] { Formats.Par.ParFaction.ED, Formats.Par.ParFaction.UCS, Formats.Par.ParFaction.LC })
            {
                foreach (var e in rules.OfCategory(Formats.Par.ParCategory.Building, faction))
                {
                    var research = string.Join(",", rules.GetRequiredResearch(e).Select(r => $"{r.Name}{(r.IsSelfReferencing ? "!" : "")}[{string.Join("+", r.RequiredResearch.Select(id => rules.FindResearch(id)?.Name))}]"));
                    var bp = RulesAdapter.BuildingBlueprint(e.Name, []);
                    var stats = RulesAdapter.ForBlueprint(bp);
                    GD.Print($"  bdebug {faction} {e.Name,-10} {(e.Model as EarthTool.PAR.Models.Building)?.BuildingType} cost={e.Cost} role={stats.Structure?.Role} power={stats.Structure?.PowerProduced} weapons={stats.Weapons.Count} research={research}");
                }
            }

            foreach (var w in new[] { "EDWHL1", "EDWCA1", "EDWCH1", "UCSWTSG1", "UCSWBHP1", "LCWCH1", "LCWSL2" })
            {
                var stats = RulesAdapter.ForBlueprint($"EDUST1 # {w}");
                foreach (var ws in stats.Weapons)
                    GD.Print($"  wdebug {w}: damage {ws.Damage} delay {ws.ShootDelay} reload {ws.ReloadDelay} mag {ws.MagazineSize} range {ws.Range} energy {ws.Energy}");
            }
        }

        var map = new AiMap(_world);
        GD.Print($"Map {_world.Nav.Width}x{_world.Nav.Height}{(_world.HasUnderground ? $" with underground ({_world.Units.Count(u => u.IsStructure && u.Stats.Structure?.Role == StructureRole.TunnelEntrance)} entrances placed)" : "")}: {map.Clusters.Count} ore clusters: " +
                 string.Join(", ", map.Clusters.Select(c => $"#{c.Id}@{c.Center.X},{c.Center.Y}:{c.Ore}")));
        foreach (var a in _ais)
        {
            var home = _world.Units.Where(u => u.Owner == a.Player).Select(u => u.Position.Cell).First();
            var reach = string.Join(" ", _ais.Where(b => b != a).Select(b =>
            {
                var other = _world.Units.Where(u => u.Owner == b.Player).Select(u => u.Position.Cell).First();
                return $"P{b.Player}:ground={Same(map, MovementClass.Ground, home, other)},hover={Same(map, MovementClass.Hover, home, other)}";
            }));
            GD.Print($"  P{a.Player} near {home}: {reach}");
        }

        foreach (var c in map.Clusters)
        {
            GD.Print($"  cluster #{c.Id} ground region {RegionNear(map, MovementClass.Ground, c.Center)} hover region {RegionNear(map, MovementClass.Hover, c.Center)}; " +
                     string.Join(" ", _ais.Select(a =>
                     {
                         var home = _world.Units.Where(u => u.Owner == a.Player).Select(u => u.Position.Cell).First();
                         return $"P{a.Player}:g{RegionNear(map, MovementClass.Ground, home)}/h{RegionNear(map, MovementClass.Hover, home)}";
                     })));
        }

        _nextReport = 0;
        if (_visual)
            StartVisual();
    }

    /// <summary>Fast-forwards, then presents the level with the AIs attached to the simulation view (as Main would).</summary>
    private void StartVisual()
    {
        var warpTicks = int.Parse(_args.GetValueOrDefault("warp", "420")) * SimWorld.TicksPerSecond;
        while (_world.Tick < warpTicks)
        {
            _world.Step();
            _mission?.Tick();
            Collect();
            foreach (var ai in _ais)
                ai.Update();
        }

        Report();
        var animator = new PartAnimator { Name = "PartAnimator" };
        AddChild(animator);
        animator.Register(GetNode<Node3D>("Level"));
        var terrain = new TerrainRenderer { Name = "Terrain" };
        AddChild(terrain);
        terrain.Build(_level.Terrain);
        var view = new SimulationView { Name = "Simulation", Animator = animator, HeightSampler = terrain.SampleHeight };
        AddChild(view);
        view.Initialize(_world);
        var combat = new CombatPresenter { Name = "Combat" };
        AddChild(combat);
        combat.Attach(view);
        var super = new SuperWeaponPresenter { Name = "SuperWeapons", LocalPlayer = -2 };
        AddChild(super);
        super.Attach(view); // super weapons (SimWorld.SuperWeapons)
        foreach (var host in _hosts)
            host.Attach(view);

        AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-52, -35, 0), LightEnergy = 1.25f, ShadowEnabled = true });
        AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0.5f, 0.6f, 0.7f),
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color(0.7f, 0.7f, 0.7f), AmbientLightEnergy = 0.8f,
            },
        });

        // Look at the busiest fight: the armed unit with the most enemy armed units around it.
        var armed = _world.Units.Where(u => !u.IsStructure && u.Weapons.Count > 0 && u.Owner >= 0).ToList();
        var focus = armed.OrderByDescending(u => armed.Count(o => o.Owner != u.Owner && (o.Position - u.Position).LengthSquared.ToFloat() < 100f))
            .ThenBy(u => u.Id).FirstOrDefault()?.Position.Cell ?? _world.Units.First(u => u.Owner >= 0).Position.Cell;
        var camera = new RtsCamera { Name = "Camera", HeightSampler = terrain.SampleHeight, Bounds = new Rect2(0, 0, _level.Terrain.CellsX, _level.Terrain.CellsY) };
        AddChild(camera);
        camera.LookAtPoint(new Vector3(focus.X + 0.5f, 0, focus.Y + 0.5f), 30);
        GD.Print($"Visual: presenting from t={Clock(_world.Tick)} around {focus}");
    }

    private static bool Same(AiMap map, MovementClass movement, (int X, int Y) a, (int X, int Y) b)
    {
        var region = RegionNear(map, movement, a);
        return region != 0 && region == RegionNear(map, movement, b);
    }

    private static int RegionNear(AiMap map, MovementClass movement, (int X, int Y) cell)
    {
        for (var r = 0; r <= 6; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    var region = map.Region(movement, cell.X + dx, cell.Y + dy);
                    if (region != 0)
                        return region;
                }
            }
        }

        return 0;
    }

    public override void _Process(double delta)
    {
        if (_done || _world == null)
            return;
        if (_visual)
        {
            // The SimulationView steps the world; the attached SkirmishAI nodes decide after each tick.
            _frame++;
            Collect();
            if (_frame == int.Parse(_args.GetValueOrDefault("capture-frames", "150")))
            {
                Report();
                if (_args.GetValueOrDefault("capture") is { Length: > 0 } capture)
                {
                    GetViewport().GetTexture().GetImage().SavePng(capture);
                    GD.Print($"Captured {capture} at t={Clock(_world.Tick)}");
                }

                _done = true;
                GetTree().Quit();
            }

            return;
        }

        var frameBudget = Stopwatch.StartNew();
        while (frameBudget.ElapsedMilliseconds < 250)
        {
            if (_world.Tick >= _nextReport)
            {
                Report();
                _nextReport += _reportTicks;
            }

            if (_world.Tick >= _endTick || (_mission == null && AliveTeams() <= 1) || GameTypeDecided())
            {
                Finish();
                return;
            }

            RecordAttackers();
            _simTime.Start();
            _world.Step();
            _mission?.Tick();
            _simTime.Stop();
            Collect();
            _stalls?.Sample();
            _aiTime.Start();
            foreach (var ai in _ais)
            {
                var watch = _aiTimePerPlayer[ai.Player];
                var before = watch.Elapsed.TotalMilliseconds;
                watch.Start();
                ai.Update();
                watch.Stop();
                // The first half minute is left out (JIT compilation of the decision code).
                if (_world.Tick > 30 * SimWorld.TicksPerSecond)
                    _aiWorstThinkMs = Math.Max(_aiWorstThinkMs, watch.Elapsed.TotalMilliseconds - before);
            }

            _aiTime.Stop();
        }
    }

    /// <summary>Team of a player: the skirmish team (0 = alone, so the player's own id), else the player itself.</summary>
    private int TeamOf(int player) => _skirmish?.Slot(player) is { Team: > 0 } slot ? 1000 + slot.Team : player;

    /// <summary>Teams with a player that is not eliminated.</summary>
    private int AliveTeams() => _stats.Where(s => s.Value.EliminatedTick < 0).Select(s => TeamOf(s.Key)).Distinct().Count();

    /// <summary>A game type decided the game: someone won (allies together), or everybody is out (a time limit).</summary>
    private bool GameTypeDecided() =>
        _mission is { IsGameType: true } && (_world.Winners.Count > 0 || _ais.All(a => _world.Player(a.Player).Defeated));

    /// <summary>Who is shooting at whom before the step, to credit kills (the simulation does not record the killer).</summary>
    private void RecordAttackers()
    {
        foreach (var set in _attackers.Values)
            set.Clear();
        foreach (var u in _world.Units)
        {
            if (u.TargetId == 0)
                continue;
            if (!_attackers.TryGetValue(u.TargetId, out var set))
                _attackers[u.TargetId] = set = [];
            set.Add(u.Owner);
        }
    }

    private void Collect()
    {
        foreach (var e in _world.Events)
        {
            switch (e)
            {
                case CreditsEarned earned when _stats.TryGetValue(earned.Owner, out var s):
                    s.Earned += earned.Amount;
                    break;
                case UnitDestroyed destroyed:
                    if (_stats.TryGetValue(destroyed.Owner, out var victim))
                    {
                        if (RulesAdapter.ForBlueprint(destroyed.TypeId).Structure != null)
                            victim.BuildingsLost++;
                        else
                            victim.UnitsLost++;
                    }

                    if (_attackers.TryGetValue(destroyed.UnitId, out var killers))
                    {
                        foreach (var k in killers.Where(k => k != destroyed.Owner))
                        {
                            if (_stats.TryGetValue(k, out var killer))
                                killer.Kills++;
                        }
                    }

                    break;
                case UnitProduced produced when _world.Find(produced.UnitId) is { } unit && _stats.TryGetValue(unit.Owner, out var p):
                    p.Produced++;
                    break;
                case ConstructionCompleted completed when _world.Find(completed.StructureId) is { } site && _stats.TryGetValue(site.Owner, out var c):
                    c.Completed++;
                    break;
                case ResearchCompleted research when _stats.TryGetValue(research.Player, out var r):
                    r.Researched++;
                    GD.Print($"  t={_world.Tick / SimWorld.TicksPerSecond}s P{research.Player} researched {_world.ResearchCatalog[research.ResearchId].Name}");
                    break;
                case CommandRejected rejected when _args.ContainsKey("ai-log"):
                    GD.Print($"  [sim] P{rejected.Player} command rejected: {rejected.Reason}");
                    break;
            }
        }

        foreach (var ai in _ais)
        {
            var s = _stats[ai.Player];
            // As the simulation's victory rule: walls and bridge pieces do not keep a player alive.
            if (s.EliminatedTick < 0 && !_world.Units.Any(u => u.Owner == ai.Player && u.Stats.Works is not (WorksKind.Wall or WorksKind.Bridge)))
            {
                s.EliminatedTick = _world.Tick;
                GD.Print($"*** t={Clock(_world.Tick)} P{ai.Player} ELIMINATED");
            }
        }
    }

    private static string Clock(int tick) => $"{tick / SimWorld.TicksPerSecond / 60:00}:{tick / SimWorld.TicksPerSecond % 60:00}";

    private void Report()
    {
        var line = new StringBuilder($"--- t={Clock(_world.Tick)}  (sim {_simTime.Elapsed.TotalSeconds:0.0}s, ai {_aiTime.Elapsed.TotalSeconds:0.00}s cpu)");
        GD.Print(line.ToString());
        foreach (var ai in _ais)
        {
            var p = ai.Player;
            var state = _world.Player(p);
            var own = _world.Units.Where(u => u.Owner == p).ToList();
            var buildings = own.Where(u => u.IsStructure).ToList();
            string Count(Func<Unit, bool> filter)
            {
                var all = buildings.Where(filter).ToList();
                var building = all.Count(b => b.UnderConstruction);
                return building > 0 ? $"{all.Count - building}+{building}" : $"{all.Count}";
            }

            var army = own.Where(u => !u.IsStructure && u.Weapons.Count > 0 && u.Stats.Harvest == null && !u.Stats.CanBuild).ToList();
            var s = _stats[p];
            GD.Print($"P{p} {ai.Catalog.Faction,-3} ${state.Money,6} pw {state.PowerProduced}/{state.PowerNeeded} | " +
                     $"bld {buildings.Count,2} (pp {Count(b => b.Stats.Structure!.PowerProduced > 0)} mine {Count(b => b.Stats.Structure!.Role is StructureRole.Mine or StructureRole.MiningRefinery)} " +
                     $"ref {Count(b => b.Stats.Structure!.Role == StructureRole.Refinery)} fac {Count(b => b.Stats.Structure!.Role == StructureRole.Factory)} " +
                     $"rc {Count(b => b.Stats.Structure!.Role == StructureRole.ResearchCenter)} tow {Count(b => b.Weapons.Count > 0)}) | " +
                     $"bu {own.Count(u => u.Stats.CanBuild)} hv {own.Count(u => u.Stats.Harvest != null)} army {army.Count,3} (hp {army.Sum(u => u.Hp)}) | " +
                     $"earned {s.Earned,6} made {s.Produced,3} built {s.Completed,2} res {s.Researched} | lost u{s.UnitsLost} b{s.BuildingsLost} kills {s.Kills} | " +
                     $"waves {ai.Counters.WavesLaunched} alerts {ai.Counters.DefenceAlerts} cmds {ai.Counters.Commands} fails {ai.Counters.PlacementFailures}" +
                     (ai.Eliminated || s.EliminatedTick >= 0 ? "  [ELIMINATED]" : ""));
            GD.Print($"     platoons: {ai.PlatoonStatus}; {ai.Counters.PlatoonCommands} roster commands, {ai.Counters.PlatoonOrders} platoon orders");
            if (ai.Catalog.Shipyard != null)
                GD.Print($"     naval: {ai.NavalStatus}; shipyards {Count(b => b.Stats.Structure!.Shipyard)}, ships {ai.NavySize}");
            if (_stalls != null)
            {
                GD.Print($"     stats: {_stalls.Window(p)}");
                var mix = army.GroupBy(u => u.TypeId.Replace(" ", "")).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                    .Take(5).Select(g => $"{g.Key} x{g.Count()}");
                var support = own.Count(u => !u.IsStructure && (u.Stats.Repair != null || u.Stats.Supply != null));
                GD.Print($"     army: {army.Count(u => u.Stats.Movement == MovementClass.Ground)} ground, {army.Count(u => u.Stats.Movement == MovementClass.Hover)} hover, " +
                         $"{army.Count(u => u.Stats.Movement == MovementClass.Air)} air, {army.Count(u => u.Stats.Movement == MovementClass.Naval)} ships, {support} repair/supply; " +
                         $"{army.Select(u => u.TypeId).Distinct().Count()} designs: {string.Join(", ", mix)}");
            }
            if (_world.Scripting.Players.FirstOrDefault(sp => sp.Player == p)?.Ai is { } d)
            {
                GD.Print($"     directives rev {d.Revision}: AI level {ai.Difficulty}, enabled {d.Enabled}, features {d.Features:X8}/{d.Features2:X8}, enemy {d.Enemy?.ToString() ?? "-"}, " +
                         $"platoons tank {d.MaxTankPlatoonSize}x{d.OffensiveTankPlatoons}+{d.DefensiveTankPlatoons} air {d.MaxHelicopterPlatoonSize}x{d.OffensiveHelicopterPlatoons}+{d.DefensiveHelicopterPlatoons} " +
                         $"ship {d.MaxShipPlatoonSize}x{d.OffensiveShipPlatoons}+{d.DefensiveShipPlatoons}, attack every {d.MaxAttackFrequency}, " +
                         $"points [{string.Join(" ", d.Points.Select(pt => $"{pt.Kind}{pt.Index}@{pt.X},{pt.Y}"))}], attacks {d.Attacks.Count}, " +
                         $"main targets {d.MainTargets.Count}, script {d.Script ?? "-"}");
            }

            if (_args.ContainsKey("ai-log"))
            {
                foreach (var platoon in _world.Platoons.Where(pl => pl.Owner == p))
                {
                    var leader = _world.Find(platoon.LeaderId);
                    var apart = platoon.Members.Count(m => (m.Flags & PlatoonMemberFlags.Detached) != 0);
                    var blocked = platoon.Members.Count(m => (m.Flags & PlatoonMemberFlags.Blocked) != 0);
                    var arrived = platoon.Members.Count(m => (m.Flags & PlatoonMemberFlags.Arrived) != 0);
                    GD.Print($"     platoon #{platoon.Id} {platoon.Kind} x{platoon.Members.Count}{(platoon.Has(PlatoonFlags.HqDefense) ? " def" : "")}: {platoon.Motion} order {platoon.Order} " +
                             $"-> {platoon.TargetCell} goal {platoon.GoalCell} engage {platoon.Engagement}, leader #{platoon.LeaderId} at {leader?.Position.Cell} {leader?.Order}, " +
                             $"{apart} apart, {blocked} blocked, {arrived} arrived, chunk {platoon.ChunkCount} {platoon.MoveFlags}");
                }

                var sites = buildings.Where(b => b.UnderConstruction).Select(b =>
                    $"{b.TypeId.Split('#')[0].Trim()}@{b.Position.Cell} {b.BuildProgress.FloorToInt()}/{b.Stats.BuildTicks}");
                var builders = own.Where(u => u.Stats.CanBuild).Select(b => $"#{b.Id}@{b.Position.Cell} {b.Order}{(b.IsMoving ? " moving" : "")}");
                GD.Print($"     sites [{string.Join(", ", sites)}] builders [{string.Join(", ", builders)}]");
            }
        }

        if (_mapDirectory != null)
            SaveMap(System.IO.Path.Combine(_mapDirectory, $"map_{_world.Tick / SimWorld.TicksPerSecond / 60:00}min.png"));
    }

    private void Finish()
    {
        _done = true;
        Report();
        GD.Print($"=== END t={Clock(_world.Tick)}: " + string.Join(", ", _stats.OrderBy(s => s.Key).Select(s =>
            $"P{s.Key} {(s.Value.EliminatedTick >= 0 ? "eliminated at " + Clock(s.Value.EliminatedTick) : "alive")}")));
        GD.Print($"Performance: sim {_simTime.Elapsed.TotalSeconds:0.0}s, AI {_aiTime.Elapsed.TotalSeconds:0.00}s for {_world.Tick} ticks");
        var ticks = Math.Max(_world.Tick, 1);
        GD.Print($"ai cpu: {_aiTime.Elapsed.TotalMilliseconds * 1000 / ticks:0} us/tick for {_ais.Count} AIs (" +
                 string.Join(", ", _ais.Select(a => $"P{a.Player} {a.Difficulty} {_aiTimePerPlayer[a.Player].Elapsed.TotalMilliseconds * 1000 / ticks:0}")) +
                 $"), worst single update after 0:30 {_aiWorstThinkMs:0.0} ms");
        foreach (var a in _ais.Where(a => a.ProfilePhases))
            GD.Print($"ai phases P{a.Player}: " + string.Join(", ", a.PhaseTimes.OrderByDescending(t => t.Value).Select(t => $"{t.Key} {t.Value:0} ms")));
        if (_stalls != null)
        {
            foreach (var a in _ais)
                GD.Print($"STALLS P{a.Player}/{a.Catalog.Faction}/{a.Difficulty}: {_stalls.Total(a.Player)}");
        }
        // Winner team (when one is left) with every player's difficulty, for difficulty series.
        var aliveTeams = _stats.Where(s => s.Value.EliminatedTick < 0).Select(s => TeamOf(s.Key)).Distinct().ToList();
        GD.Print("WINNER " + (aliveTeams.Count == 1
            ? string.Join("+", _ais.Where(a => TeamOf(a.Player) == aliveTeams[0]).Select(a => $"P{a.Player}/{a.Difficulty}"))
            : "none") + " | " + string.Join(" ", _ais.Select(a =>
            {
                var own = _world.Units.Where(u => u.Owner == a.Player).ToList();
                return $"P{a.Player}/{a.Catalog.Faction}/{a.Difficulty}/team{_skirmish?.Slot(a.Player)?.Team ?? 0}:" +
                       $"{(_stats[a.Player].EliminatedTick >= 0 ? "out" : "alive")}:value{own.Sum(u => u.Stats.Cost)}";
            })));
        if (_mission is { IsGameType: true, GameType: { } type })
            GD.Print($"GAMETYPE {type.Name} RESULT t={_world.Tick / SimWorld.TicksPerSecond} winners={string.Join(",", _world.Winners)} " +
                     $"defeated={string.Join(",", _ais.Where(a => _world.Player(a.Player).Defeated).Select(a => a.Player))} " +
                     $"decided={GameTypeDecided()} money={string.Join(",", _ais.Select(a => $"P{a.Player}:{_world.Player(a.Player).Money}"))}");
        // One line per game for series runs: per player faction, elimination time (or the army/building value left), kills, losses, income.
        GD.Print($"RESULT level={_level.Id} seed={_args.GetValueOrDefault("seed", "2150")} t={_world.Tick / SimWorld.TicksPerSecond} " + string.Join(" ", _ais.Select(ai =>
        {
            var st = _stats[ai.Player];
            var value = _world.Units.Where(u => u.Owner == ai.Player).Sum(u => u.Stats.Cost);
            return $"P{ai.Player}={ai.Catalog.Faction}:{(st.EliminatedTick >= 0 ? $"out@{st.EliminatedTick / SimWorld.TicksPerSecond}" : $"alive")}:value{value}:kills{st.Kills}:lostU{st.UnitsLost}:lostB{st.BuildingsLost}:earned{st.Earned}:waves{ai.Counters.WavesLaunched}:first{(ai.Counters.FirstWaveTick < 0 ? -1 : ai.Counters.FirstWaveTick / SimWorld.TicksPerSecond)}";
        })));
        GetTree().Quit();
    }

    /// <summary>
    /// <c>--ai-stats</c>: samples every computer player once per game second for signs of a stall: factories idle while
    /// money is banked, idle or stuck builders and harvesters, armed units idle for minutes, and units whose move order
    /// has not moved them for a minute. <see cref="Window"/> reports since the last report, <see cref="Total"/> the game.
    /// </summary>
    private sealed class StallTracker(SimWorld world, IReadOnlyList<AiPlayer> ais)
    {
        private const int StuckSeconds = 60;
        private const int IdleArmySeconds = 180;

        private sealed class Counts
        {
            public int Seconds, FactorySeconds, FactoryIdleSeconds, FactoryIdleRichSeconds, RichSeconds, MaxMoney;
            public long MoneySum;
            public int BuilderSeconds, BuilderIdleSeconds, HarvesterSeconds, HarvesterIdleSeconds, ArmySeconds, ArmyIdleLongSeconds;
            public int DefendingSeconds, WaveSeconds, StuckUnitSeconds, StuckHarvesterSeconds, ArmyIdleDamagedSeconds, ArmyIdleGuardSeconds;
            public readonly HashSet<int> Stuck = [];

            public void Clear()
            {
                Seconds = FactorySeconds = FactoryIdleSeconds = FactoryIdleRichSeconds = RichSeconds = MaxMoney = 0;
                MoneySum = 0;
                BuilderSeconds = BuilderIdleSeconds = HarvesterSeconds = HarvesterIdleSeconds = ArmySeconds = ArmyIdleLongSeconds = 0;
                DefendingSeconds = WaveSeconds = StuckUnitSeconds = StuckHarvesterSeconds = ArmyIdleDamagedSeconds = ArmyIdleGuardSeconds = 0;
                Stuck.Clear();
            }
        }

        /// <summary>Unit id → (cell, layer, harvest state, containers) and the tick it last changed; idle since.</summary>
        private readonly Dictionary<int, ((int X, int Y) Cell, int Layer, HarvestState Harvest, int Containers, int Since)> _last = [];
        private readonly Dictionary<int, int> _idleSince = [];
        /// <summary>Unit id → the tick it got an order that should move it (move, build, harvest, attack-move).</summary>
        private readonly Dictionary<int, int> _movingSince = [];
        private readonly Dictionary<int, Counts> _window = ais.ToDictionary(a => a.Player, _ => new Counts());
        private readonly Dictionary<int, Counts> _total = ais.ToDictionary(a => a.Player, _ => new Counts());
        private readonly Dictionary<int, string> _stuckWhat = [];

        /// <summary>What stands on the eight cells around a unit (to see what holds a stuck one): type, order, harvest state, moving.</summary>
        private string NeighboursOf(Unit u)
        {
            var parts = new List<string>();
            var (cx, cy) = u.Position.Cell;
            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    if ((dx, dy) == (0, 0))
                        continue;
                    if (world.UnitAt(u.Layer, cx + dx, cy + dy) is var id and not 0 && world.Find(id) is { } o)
                        parts.Add($"({dx},{dy}) {o.TypeId.Split('#')[0].Trim()}/P{o.Owner}/{o.Order}{(o.Harvest != HarvestState.Idle ? "/" + o.Harvest : "")}{(o.StepActive ? "/step" : "")}{(o.IsMoving ? "/path" : "")}");
                    else if (!world.Nav.IsPassable(cx + dx, cy + dy, u.Stats.Movement))
                        parts.Add($"({dx},{dy}) blocked");
                }
            }

            return string.Join("; ", parts);
        }

        public void Sample()
        {
            if (world.Tick % SimWorld.TicksPerSecond != 0)
                return;
            var seen = new HashSet<int>();
            foreach (var u in world.Units)
            {
                if (!u.IsAlive || !_window.ContainsKey(u.Owner))
                    continue;
                seen.Add(u.Id);
                var money = world.Player(u.Owner).Money;
                var rich = money >= 3000;
                if (u.IsStructure)
                {
                    if (u.UnderConstruction || u.Stats.Structure is not { Role: StructureRole.Factory, Shipyard: false })
                        continue;
                    var idle = u.ProductionQueue.Count == 0;
                    Add(u.Owner, c =>
                    {
                        c.FactorySeconds++;
                        c.FactoryIdleSeconds += idle ? 1 : 0;
                        c.FactoryIdleRichSeconds += idle && rich ? 1 : 0;
                    });
                    continue;
                }

                var state = (u.Position.Cell, u.Layer, u.Harvest, u.Containers);
                if (!_last.TryGetValue(u.Id, out var last) || (last.Cell, last.Layer, last.Harvest, last.Containers) != state)
                    _last[u.Id] = (u.Position.Cell, u.Layer, u.Harvest, u.Containers, world.Tick);
                if (u.Order == UnitOrder.Idle)
                    _idleSince.TryAdd(u.Id, world.Tick);
                else
                    _idleSince.Remove(u.Id);
                var idleFor = _idleSince.TryGetValue(u.Id, out var since) ? (world.Tick - since) / SimWorld.TicksPerSecond : 0;
                // Stuck: an order that should move the unit (move, build, harvest trip, attack-move) with no change for a minute.
                // The minute counts from the order: a unit that stood idle for minutes is not stuck the second it is sent off.
                // An attack-move counts only while the unit has a way to go: without one it stands and fights what it met, and
                // the count starts again with the order after the fight.
                var moving = u.Order is UnitOrder.Move or UnitOrder.Build or UnitOrder.Harvest || (u.Order == UnitOrder.Attack && u.AttackMoving && u.IsMoving);
                var waiting = u.Harvest is HarvestState.Loading or HarvestState.Unloading || (u.Order == UnitOrder.Build && !u.IsMoving);
                if (moving)
                    _movingSince.TryAdd(u.Id, world.Tick);
                else
                    _movingSince.Remove(u.Id);
                var still = (world.Tick - System.Math.Max(_last[u.Id].Since, _movingSince.GetValueOrDefault(u.Id, world.Tick))) / SimWorld.TicksPerSecond;
                if (moving && !waiting && still >= StuckSeconds)
                {
                    Add(u.Owner, c =>
                    {
                        c.Stuck.Add(u.Id);
                        c.StuckUnitSeconds++;
                        c.StuckHarvesterSeconds += u.Stats.Harvest != null || u.Stats.CanBuild ? 1 : 0;
                    });
                    var path = u.CurrentPath;
                    _stuckWhat[u.Id] = $"#{u.Id} {u.TypeId.Split('#')[0].Trim()} {u.Order}{(u.Harvest != HarvestState.Idle ? "/" + u.Harvest : "")} at {u.Position.Cell} L{u.Layer} " +
                                       $"for {still}s, path {path.Count}{(path.Count > 0 ? $" to {path[^1]}" : "")}, block: {world.DescribeBlock(u)}, around: {NeighboursOf(u)}";
                }

                if (u.Stats.CanBuild)
                    Add(u.Owner, c => { c.BuilderSeconds++; c.BuilderIdleSeconds += u.Order == UnitOrder.Idle && !u.IsMoving ? 1 : 0; });
                else if (u.Stats.Harvest != null)
                    Add(u.Owner, c => { c.HarvesterSeconds++; c.HarvesterIdleSeconds += u.Harvest == HarvestState.Idle && u.Order == UnitOrder.Idle ? 1 : 0; });
                else if (u.Weapons.Count > 0)
                {
                    Add(u.Owner, c =>
                    {
                        c.ArmySeconds++;
                        c.ArmyIdleLongSeconds += idleFor >= IdleArmySeconds ? 1 : 0;
                        // Below half health: not ready for waves (they wait to be repaired or to regenerate).
                        c.ArmyIdleDamagedSeconds += idleFor >= IdleArmySeconds && u.Hp * 2 < u.Stats.MaxHp ? 1 : 0;
                        // The script's defensive platoons wait at home by design.
                        c.ArmyIdleGuardSeconds += idleFor >= IdleArmySeconds && ais.Any(a => a.Player == u.Owner && a.IsHomeGuard(u.Id)) ? 1 : 0;
                    });
                }
            }

            foreach (var ai in ais)
            {
                var money = world.Player(ai.Player).Money;
                Add(ai.Player, c =>
                {
                    c.Seconds++;
                    c.MoneySum += money;
                    c.MaxMoney = Math.Max(c.MaxMoney, money);
                    c.RichSeconds += money >= 10000 ? 1 : 0;
                    c.DefendingSeconds += ai.Defending ? 1 : 0;
                    c.WaveSeconds += ai.ActiveWaves > 0 ? 1 : 0;
                });
            }

            foreach (var id in _last.Keys.Where(id => !seen.Contains(id)).ToList())
            {
                _last.Remove(id);
                _idleSince.Remove(id);
                _movingSince.Remove(id);
            }
        }

        private void Add(int player, Action<Counts> add)
        {
            add(_window[player]);
            add(_total[player]);
        }

        private static string Pct(int part, int whole) => whole == 0 ? "-" : $"{100.0 * part / whole:0}%";

        private string Describe(Counts c) =>
            $"bank avg {(c.Seconds == 0 ? 0 : c.MoneySum / c.Seconds)} max {c.MaxMoney} (>=10k {Pct(c.RichSeconds, c.Seconds)}) | " +
            $"factories idle {Pct(c.FactoryIdleSeconds, c.FactorySeconds)} (with >=3k banked {Pct(c.FactoryIdleRichSeconds, c.FactorySeconds)}) | " +
            $"builders idle {Pct(c.BuilderIdleSeconds, c.BuilderSeconds)} | harvesters idle {Pct(c.HarvesterIdleSeconds, c.HarvesterSeconds)} | " +
            $"army idle >3min {Pct(c.ArmyIdleLongSeconds, c.ArmySeconds)} (below half health {Pct(c.ArmyIdleDamagedSeconds, c.ArmySeconds)}, home guard {Pct(c.ArmyIdleGuardSeconds, c.ArmySeconds)}) | " +
            $"defending {Pct(c.DefendingSeconds, c.Seconds)} attacking {Pct(c.WaveSeconds, c.Seconds)} | " +
            $"stuck unit-s {c.StuckUnitSeconds} (builders/harvesters {c.StuckHarvesterSeconds}), units {c.Stuck.Count}" +
            (c.Stuck.Count > 0 ? " [" + string.Join("; ", c.Stuck.Order().Take(6).Select(id => _stuckWhat.GetValueOrDefault(id, $"#{id}"))) + "]" : "");

        public string Window(int player)
        {
            var text = Describe(_window[player]);
            _window[player].Clear();
            return text;
        }

        public string Total(int player) => Describe(_total[player]);
    }

    private static readonly Color[] Colors =
    [
        new(1f, 0.25f, 0.2f), new(0.25f, 0.5f, 1f), new(0.2f, 0.9f, 0.3f), new(1f, 0.6f, 0.1f), new(0.9f, 0.3f, 0.9f), new(0.3f, 0.9f, 0.9f),
    ];

    /// <summary>Top-down snapshot: ground grey, water blue, cliffs dark, ore yellow, buildings and units in player colours.</summary>
    private void SaveMap(string path)
    {
        const int scale = 4;
        var nav = _world.Nav;
        var image = Image.CreateEmpty(nav.Width * scale, nav.Height * scale, false, Image.Format.Rgb8);
        for (var y = 0; y < nav.Height; y++)
        {
            for (var x = 0; x < nav.Width; x++)
            {
                var color = nav.IsWater(x, y) ? new Color(0.15f, 0.25f, 0.45f)
                    : nav.IsPassable(x, y, MovementClass.Ground) ? new Color(0.45f, 0.45f, 0.42f)
                    : nav.IsOccupied(x, y) ? new Color(0.65f, 0.65f, 0.65f) : new Color(0.2f, 0.2f, 0.2f);
                if (_world.Resources[x, y] > 0)
                    color = new Color(0.9f, 0.8f, 0.2f);
                image.FillRect(new Rect2I(x * scale, y * scale, scale, scale), color);
            }
        }

        foreach (var u in _world.Units)
        {
            if (u.Owner < 0)
                continue;
            var color = Colors[u.Owner % Colors.Length];
            if (u.IsStructure)
            {
                foreach (var (x, y) in u.Footprint)
                    image.FillRect(new Rect2I(x * scale, y * scale, scale, scale), u.UnderConstruction ? color.Darkened(0.5f) : color);
            }
            else
            {
                var px = (int)(u.Position.X.ToFloat() * scale);
                var py = (int)(u.Position.Y.ToFloat() * scale);
                image.FillRect(new Rect2I(px - 1, py - 1, 3, 3), u.Weapons.Count > 0 ? color.Lightened(0.4f) : Godot.Colors.White);
            }
        }

        image.SavePng(path);
    }
}
