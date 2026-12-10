using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// Computer opponent for one player: a player controller that only reads <see cref="SimWorld"/> state and issues the
/// same commands a human can (through <see cref="Issue"/>), so it works unchanged with lockstep networking and replays.
/// Plain C# without Godot; <see cref="SkirmishAI"/> hosts it in the scene tree.
/// <para>
/// Every <see cref="AiProfile.ThinkInterval"/> ticks it takes a snapshot of the world and runs, in priority order:
/// defence (own base, harvesters, allies' bases), scouting, scripted attack orders, economy (buildings, harvesters,
/// selling when broke, walls), research, production and offence (waves, raids). At most
/// <see cref="AiProfile.MaxCommandsPerThink"/> commands are issued per decision. Randomness (design variety) comes from
/// a seeded <see cref="System.Random"/> and all iteration is in unit id order, so a given seed and world replay the same.
/// </para>
/// <para>Partial files:</para>
/// <list type="bullet">
/// <item><c>AiPlayer.Intel</c>: fog of war (what the player has seen, remembered enemy bases and armies), scouting,
/// allies (their focus target, their base under attack), tunnel entrances.</item>
/// <item><c>AiPlayer.Economy</c>/<c>Placement</c>: buildings, ore sites on explored fields not worked by allies,
/// refineries, towers, wall lines across chokepoints, selling buildings when broke and unpowered.</item>
/// <item><c>AiPlayer.Research</c>/<c>Production</c>: research goals, shields and ammunition; designs from the
/// <see cref="FactionCatalog"/> (legal designer combinations, upgraded as research completes), chosen against the
/// enemy's seen weapons (armour vs. energy weapons, anti-air when it flies).</item>
/// <item><c>AiPlayer.Military</c>: defence, waves that gather before attacking and focus fire, retreat of damaged units
/// and beaten waves, raids on the enemy economy and multi-pronged attacks (Hard), map search when no enemy is known.</item>
/// <item><c>AiPlayer.Directives</c>: mission scripts' AI settings (features, points, attack orders, targets, limits).</item>
/// <item><c>AiPlayer.Naval</c>: shipyard, a modest navy and coastal towers when a sea links our coast to the enemy;
/// ships and shipyards stay out of the land army and the generic production.</item>
/// </list>
/// <para>
/// Difficulty (<see cref="AiProfile"/>): Easy and Normal play by the fog of war only; Hard keeps limited omniscience (it
/// knows where enemy buildings and ore are and how strong the enemy armies are, but reacts to and targets enemy units
/// only in sight), reacts four times as fast as Easy and runs a bigger economy, waits for an edge before attacking,
/// retreats earlier, raids and splits overwhelming attacks. The original's computer-player scripts configure it: in
/// missions the one the mission loads (LoadScript, chosen by the campaign difficulty), in skirmish the level's
/// <c>AIPlayers</c> script (<see cref="AttachScript"/>); their platoons, attack frequency and feature bits are followed
/// (<c>AiPlayer.Directives</c>).
/// </para>
/// </summary>
public sealed partial class AiPlayer
{
    public SimWorld World { get; }
    public int Player { get; }
    public FactionCatalog Catalog { get; }
    /// <summary>Skill level; a mission's LoadScript can change it (see <see cref="ApplyScriptLevel"/>).</summary>
    public AiDifficulty Difficulty { get; private set; }
    public AiProfile Profile { get; private set; }

    /// <summary>Players to fight; null = every other player (all owners except this one and the neutral owner).</summary>
    public IReadOnlySet<int>? Opponents { get; set; }

    /// <summary>Command sink; defaults to <see cref="SimWorld.Issue"/> (replace it to route commands through a network layer).</summary>
    public Action<Command> Issue { get; set; }

    /// <summary>Optional diagnostics sink (decisions, failures).</summary>
    public Action<string>? Log { get; set; }

    /// <summary>MIS heading (256 per turn, clockwise from north) used for new buildings.</summary>
    public int BuildingHeading { get; set; } = 128;

    /// <summary>
    /// True while the player owns nothing but walls and bridges (as of the last decision). Not for good: the next decision
    /// clears it once the player owns something again (units a script creates or hands over, a gift). LC building
    /// transporters do not count, as in the victory rule.
    /// </summary>
    public bool Eliminated { get; private set; }

    public AiCounters Counters { get; } = new();

    private readonly Random _random;
    private readonly AiMap _map;
    private readonly Pathfinder _pathfinder;
    private int _nextThinkTick;
    private int _commandsLeft;
    private int _lastMapRefresh = int.MinValue / 2;
    private int _lastStructureCount = -1;
    private (int X, int Y) _home;
    private bool _homeKnown;
    private int _homeRegion;

    // ---- snapshot (rebuilt every decision)
    private int _money;
    private readonly List<Unit> _structures = [];
    private readonly List<Unit> _factories = [];
    private readonly List<Unit> _builders = [];
    private readonly List<Unit> _harvesters = [];
    private readonly List<Unit> _army = [];
    /// <summary>
    /// Our units in none of the other lists (structures, builders, harvesters, navy, army): LC's probe, the only unit of an
    /// LC only-a-builder start (LC orders its buildings without a builder), units without weapons (repair, supply, screamers,
    /// minelayers, supply aircraft). They keep the player deciding and anchor its home only when it has no buildings
    /// and no builders, harvesters, army or ships. LC building transporters are left out, as in the victory rule.
    /// </summary>
    private readonly List<Unit> _otherUnits = [];
    private readonly List<Unit> _enemyStructures = [];
    private readonly List<Unit> _enemyArmy = [];
    private readonly List<Unit> _enemyOther = [];
    private readonly HashSet<(int X, int Y)> _unitCells = [];
    private readonly HashSet<(int X, int Y)> _keepClear = [];
    private readonly HashSet<(int X, int Y)> _reserved = [];
    private readonly Dictionary<int, int> _lastHp = [];
    private readonly List<Unit> _damagedStructures = [];
    private bool _enemyHasAir;

    public AiPlayer(SimWorld world, int player, FactionCatalog catalog, AiDifficulty difficulty, int seed = 0, bool assistant = false)
    {
        Assistant = assistant; // a human player's headquarters automation (AiPlayer.Headquarters.cs)
        World = world;
        Player = player;
        Catalog = catalog;
        Difficulty = difficulty;
        Profile = AiProfile.For(difficulty);
        Issue = world.Issue;
        _random = new Random(seed != 0 ? seed : AiProfile.SeedFor(world.Seed, player, difficulty));
        _map = new AiMap(world);
        _pathfinder = new Pathfinder(world.Nav);
        // Spread the players' decisions over different ticks.
        _nextThinkTick = world.Tick + player % Math.Max(Profile.ThinkInterval, 1);
        _waveSize = Profile.FirstWaveSize;
        DirectivesSource = DefaultDirectives;
        _roster = new AiPlatoonRoster(world, player);
        // The original gives computer players' units the computer unit scripts (units\Ai\*.eco: their attacker first,
        // flight without ammunition; Simulation.SimWorld.Behaviour). A human's headquarters automation leaves them human.
        if (!assistant)
            world.SetComputerPlayer(player);
    }

    /// <summary>
    /// Call once per simulation tick (or more often); steps the own computer-player script (skirmish) and decides when
    /// the think interval has elapsed.
    /// </summary>
    public void Update()
    {
        TickScript();
        if (World.Tick < _nextThinkTick)
            return;
        _nextThinkTick = World.Tick + Profile.ThinkInterval;
        Think();
    }

    private void Think()
    {
        if (Assistant)
        {
            ThinkAssistant(); // a human player's headquarters automation (AiPlayer.Headquarters.cs)
            return;
        }

        ReadDirectives();
        if (!Active)
            return;
        _commandsLeft = Profile.MaxCommandsPerThink;
        Measure("snapshot", Snapshot);
        if (_structures.Count == 0 && _army.Count == 0 && _builders.Count == 0 && _harvesters.Count == 0 && _navy.Count == 0 &&
            _otherUnits.Count == 0)
        {
            if (!Eliminated)
                Log?.Invoke($"P{Player} eliminated at tick {World.Tick}");
            Eliminated = true;
            return;
        }

        Eliminated = false;

        // Regions change with buildings (placed, destroyed): refresh then, but at most every 3 seconds (flood fills).
        if (World.Tick - _lastMapRefresh >= 10 * SimWorld.TicksPerSecond ||
            (_structures.Count != _lastStructureCount && World.Tick - _lastMapRefresh >= 3 * SimWorld.TicksPerSecond))
        {
            Measure("map", () =>
            {
                _map.Refresh();
                _lastMapRefresh = World.Tick;
                _lastStructureCount = _structures.Count;
                UpdateHome();
                UpdateOreMemory();
            });
        }

        _reserve = 0;
        _criticalReserve = false;
        Measure("platoons", ThinkPlatoons);
        Measure("defence", ThinkDefence);
        Measure("scouting", ThinkScouting);
        FollowAttackOrders();
        Measure("economy", ThinkEconomy);
        Measure("research", ThinkResearch);
        Measure("refit", ThinkRefit); // buildings' weapon refits, repair units to disabled units (AiPlayer.Refit.cs)
        Measure("production", ThinkProduction);
        Measure("offence", ThinkOffence);
        Measure("super", ThinkSuperWeapons); // missile and plasma control, weather control (AiPlayer.SuperWeapons.cs)
        Measure("naval", ThinkNaval);
        FlushPlatoons(); // new platoon members, after the orders that named the platoons as they were (AiPlayer.Platoons.cs)
    }

    /// <summary>Milliseconds spent per decision phase, when <see cref="ProfilePhases"/> is on (diagnostics).</summary>
    public Dictionary<string, double> PhaseTimes { get; } = [];
    public bool ProfilePhases { get; set; }

    private void Measure(string phase, Action action)
    {
        if (!ProfilePhases)
        {
            action();
            return;
        }

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        action();
        PhaseTimes[phase] = PhaseTimes.GetValueOrDefault(phase) + System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    /// <summary>Issues a command if the per-decision budget allows it.</summary>
    private bool Order(Command command, bool platoon = false)
    {
        _lastOrderIssued = false;
        if (_commandsLeft <= 0)
            return false;
        // A whole platoon is not cut down (its members would be set apart), but held back while a member goes to rearm.
        var order = platoon ? command : WithoutRearming(command);
        if (order == null || (platoon && HoldsForRearming(command)))
            return true; // every unit is rearming, or the platoon waits: no command spent (not an exhausted budget)
        _commandsLeft--;
        Counters.Commands++;
        Issue(order);
        _lastOrderIssued = true;
        return true;
    }

    /// <summary>
    /// A loose units' move or attack-move without the aircraft on their way to rearm (Simulation SimWorld.Rearm): a move breaks the
    /// trip off, and the computer players' moves come every few seconds. Null when no unit is left. An aircraft that waits over a
    /// switched-off centre without an end (<see cref="KeepsToItsPad"/>) is not left out: it is let go, as a platoon's member is. Attacks stay: a computer player's
    /// unit with nothing left in its ammunition weapons, or on a rearm trip while a weapon is dry, refuses one outright
    /// (SimWorld.RefusesAttack, as Ai\Tank.eco does), so an attack does not pull an aircraft off its trip. Whole-platoon orders are not cut down:
    /// naming only some members would set them apart. The simulation skips only members already over a working pad, so a platoon
    /// move or attack-move is held back (<see cref="HoldsForRearming"/>) while a member is on its way to a pad or being served over
    /// a working one, and goes ahead while a member waits over a switched-off centre.
    /// </summary>
    private Command? WithoutRearming(Command command)
    {
        var ids = command switch { MoveCommand m => m.UnitIds, AttackMoveCommand a => a.UnitIds, _ => null };
        if (ids == null || !ids.Any(KeepsToItsPad))
            return command;
        var kept = ids.Where(id => !KeepsToItsPad(id)).ToList();
        if (kept.Count == 0)
            return null;
        return command switch
        {
            MoveCommand m => m with { UnitIds = kept },
            AttackMoveCommand a => a with { UnitIds = kept },
            _ => command,
        };
    }

    /// <summary>
    /// A whole-platoon move or attack-move names a member that is on its way to rearm or about to be served over a working pad: the
    /// move would break its trip off (the simulation leaves out only members already being served), so the order waits and is decided
    /// again later. A member that waits over a switched-off centre, or flies back already rearmed, does not hold it. Attacks go on: a
    /// dry aircraft refuses one outright (SimWorld.RefusesAttack), so it is not pulled off its trip.
    /// </summary>
    private bool HoldsForRearming(Command command)
    {
        var ids = command switch { MoveCommand m => m.UnitIds, AttackMoveCommand a => a.UnitIds, _ => null };
        if (ids == null)
            return false;
        foreach (var id in ids)
        {
            if (IsOnItsWayToPad(id))
                return true;
        }

        return false;
    }

    /// <summary>
    /// An aircraft flying to a supply centre's pad, or down over the pad of a switched-on centre (SimWorld.Rearm: the phase after
    /// the flight is served within a few seconds). Over a switched-off centre, or on its way to one, it waits without an end, so it
    /// does not count. Neither does a paralysed one: it is not served meanwhile (SimWorld.Rearm), so its platoon would wait until it is repaired.
    /// </summary>
    private bool IsOnItsWayToPad(int id) => KeepsToItsPad(id) && World.Find(id) is { IsDisabled: false };

    /// <summary>
    /// An aircraft on its way to, or down over, a switched-on centre's pad, paralysed or not: a loose move leaves it out
    /// (<see cref="WithoutRearming"/>), as a move would break the trip it goes on with once it can move again.
    /// </summary>
    private bool KeepsToItsPad(int id) =>
        World.Find(id) is { IsAircraft: true, Order: UnitOrder.Supply, Stats.Supply: null } unit &&
        unit.SupplyPhase is SupplyPhase.ToCenter or SupplyPhase.Loading && World.Find(unit.SupplyTargetId) is { HasPower: true };

    /// <summary>
    /// An aircraft being served over the pad of a switched-on centre: the simulation leaves it out of a platoon's move or attack-move
    /// (SimWorld.IsRearmingOverWorkingPad), so it is not among the units such an order went out for.
    /// </summary>
    private bool IsServedOverWorkingPad(int id) =>
        World.Find(id) is { IsAircraft: true, Order: UnitOrder.Supply, SupplyPhase: SupplyPhase.Loading, Stats.Supply: null } unit && World.Find(unit.SupplyTargetId) is { HasPower: true };

    /// <summary>Hostile per the simulation's diplomacy (scripts can ally players) and, if set, listed in <see cref="Opponents"/>.</summary>
    private bool IsOpponent(int owner) =>
        owner != Player && World.AreHostile(Player, owner) && (Opponents == null || Opponents.Contains(owner));

    /// <summary>Mission build permissions (EnableBuilding), read without creating script state.</summary>
    private bool BuildingPermitted(string type) =>
        World.Scripting.Players.FirstOrDefault(p => p.Player == Player)?.IsBuildingEnabled(type) ?? true;

    /// <summary>
    /// The original's military unit limit (only with the option, Simulation.SimWorld.UnitLimit) leaves no room for another
    /// combat unit: the credits left, less the military items queued and not yet started, are below the cheapest design.
    /// Without the option nothing limits the army.
    /// </summary>
    private bool AtMilitaryLimit()
    {
        if (World.MilitaryLimitLeft(Player) is not { } left || Catalog.Combat.Count == 0)
            return false;
        var queued = _factories.Concat(_shipyards).Sum(f => f.ProductionQueue.Skip(f.LimitReserved > 0 ? 1 : 0)
            .Select(Catalog.Stats).Where(s => s.Military).Sum(s => (long)s.Cost));
        return left - queued < Catalog.Combat.Min(d => d.Cost);
    }

    private void Snapshot()
    {
        // Research is paid in parts while it runs (SimWorld.ResearchPayment): the next part is kept back, so spending it
        // elsewhere does not hold the research up (never more than there is: research alone does not put the AI in debt).
        var money = World.Player(Player).Money;
        _money = money - Math.Clamp(World.Player(Player).Research.NextPayment, 0, Math.Max(money, 0))
            - UnpaidDeliveries() - UnpaidPlans(); // AiPlayer.Placement.cs
        _structures.Clear();
        _factories.Clear();
        _builders.Clear();
        _harvesters.Clear();
        _army.Clear();
        _otherUnits.Clear();
        _enemyStructures.Clear();
        _enemyArmy.Clear();
        _enemyOther.Clear();
        _unitCells.Clear();
        _keepClear.Clear();
        _reserved.Clear();
        _damagedStructures.Clear();
        _allyStructures.Clear();
        _allyArmy.Clear();
        _enemyWorks.Clear();
        _shipyards.Clear();
        _navy.Clear();

        foreach (var unit in World.Units)
        {
            if (!unit.IsAlive)
                continue;
            if (!unit.IsStructure)
                _unitCells.Add(unit.Position.Cell);
            if (unit.Stats.Works is WorksKind.Wall or WorksKind.Bridge)
            {
                // Wall segments and bridge pieces (anyone's): no building goes there; enemy ones are kept apart
                // (attacked only when they block the way); our own are not buildings to plan with.
                _reserved.Add(unit.Position.Cell);
                if (IsOpponent(unit.Owner) && World.IsVisibleTo(Player, unit))
                    _enemyWorks.Add(unit);
                continue;
            }

            if (unit.Owner == Player)
            {
                if (unit.IsStructure)
                {
                    _structures.Add(unit);
                    // Shipyards build only ships: the naval part (AiPlayer.Naval) runs them, not the generic production.
                    if (unit.Stats.Structure!.Role == StructureRole.Factory && !unit.UnderConstruction)
                        (unit.Stats.Structure.Shipyard ? _shipyards : _factories).Add(unit);
                    if (_lastHp.TryGetValue(unit.Id, out var hp) && unit.Hp < hp && !unit.UnderConstruction)
                        _damagedStructures.Add(unit);
                    _lastHp[unit.Id] = unit.Hp;
                    // Lanes around factories and refineries; space around construction sites so two builders
                    // never compete for the same approach cell.
                    if (unit.Stats.Structure.Role is StructureRole.Factory or StructureRole.Refinery || unit.UnderConstruction)
                        AddExpanded(_keepClear, unit.Footprint, 2);
                }
                else if (unit.Stats.CanBuild)
                    _builders.Add(unit);
                else if (unit.Stats.Harvest != null)
                    _harvesters.Add(unit);
                else if (unit.Stats.Movement == MovementClass.Naval)
                    _navy.Add(unit); // ships: AiPlayer.Naval
                else if (unit.Weapons.Count > 0)
                    _army.Add(unit);
                else if (unit.DeliveryRole == DeliveryRole.None)
                    _otherUnits.Add(unit);
            }
            else if (IsOpponent(unit.Owner))
            {
                // Builder works (walls, bridges, fence posts) are passive: kept apart, attacked only when they block the way.
                if (unit.Stats.Works != WorksKind.None)
                {
                    if (World.IsVisibleTo(Player, unit))
                        _enemyWorks.Add(unit);
                    continue;
                }

                // Fog of war: only what this player (or an ally) sees counts; buildings are remembered (UpdateMemory).
                var perceived = Perceives(unit);
                Observe(unit, perceived);
                if (unit.IsStructure || !perceived)
                    continue;
                if (unit.Weapons.Count > 0)
                    _enemyArmy.Add(unit);
                else
                    _enemyOther.Add(unit);
            }
            else if (IsAlly(unit.Owner))
            {
                if (unit.IsStructure)
                    _allyStructures.Add(unit);
                else if (unit.Weapons.Count > 0 && unit.Stats.Harvest == null && !unit.Stats.CanBuild)
                    _allyArmy.Add(unit);
            }
        }

        UpdateMemory();
        UpdateEntrances();
        UpdatePendingSites();
        UpdateDeliveries(); // LC orders refused or lost on their way: ordered again or forgotten (AiPlayer.Placement.cs)
        UpdateStalledSites();
        UpdateDangerZones();
    }

    /// <summary>Where our buildings were destroyed recently (cell → tick until which we do not build near it again).</summary>
    private readonly Dictionary<(int X, int Y), int> _dangerZones = [];
    private readonly Dictionary<int, (int X, int Y)> _knownStructures = [];

    private void UpdateDangerZones()
    {
        var alive = _structures.Select(s => s.Id).ToHashSet();
        foreach (var (id, cell) in _knownStructures.Where(k => !alive.Contains(k.Key)).ToList())
        {
            _knownStructures.Remove(id);
            _lastHp.Remove(id);
            _dangerZones[cell] = World.Tick + 120 * SimWorld.TicksPerSecond;
        }

        foreach (var s in _structures)
            _knownStructures[s.Id] = s.Position.Cell;
        foreach (var expired in _dangerZones.Where(z => z.Value <= World.Tick).Select(z => z.Key).ToList())
            _dangerZones.Remove(expired);
    }

    /// <summary>Recently lost buildings or enemy troops nearby: not a place to invest in right now.</summary>
    private bool IsDangerous((int X, int Y) cell) =>
        _dangerZones.Keys.Any(z => AiMap.Distance(z, cell) <= 10) ||
        _enemyArmy.Any(e => AiMap.Distance(e.Position.Cell, cell) <= 10);

    /// <summary>
    /// Home: centre of the player's buildings (else of its units). Moves only when nothing of ours is left near it.
    /// The home region (ground connectivity) decides where buildings can be placed and which targets are reachable.
    /// </summary>
    private void UpdateHome()
    {
        var anchors = _structures.Count > 0 ? _structures : _builders.Concat(_harvesters).Concat(_army).ToList();
        // Only when nothing else is left (ships do not anchor home either): such a unit (LC's probe) may hover far out
        // over water, where nothing can be built.
        if (anchors.Count == 0 && _navy.Count == 0)
            anchors = _otherUnits;
        if (anchors.Count == 0)
            return;
        var near = _homeKnown && anchors.Any(u => AiMap.Distance(u.Position.Cell, _home) <= 15);
        if (!near)
        {
            long sx = 0, sy = 0;
            foreach (var u in anchors)
            {
                sx += u.Position.Cell.X;
                sy += u.Position.Cell.Y;
            }

            _home = ((int)(sx / anchors.Count), (int)(sy / anchors.Count));
            _homeKnown = true;
        }

        // Most common ground region next to our buildings and under our units.
        var votes = new Dictionary<int, int>();
        void Vote(int x, int y)
        {
            var region = _map.Region(MovementClass.Ground, x, y);
            if (region != 0)
                votes[region] = votes.GetValueOrDefault(region) + 1;
        }

        foreach (var u in anchors.Where(u => AiMap.Distance(u.Position.Cell, _home) <= 20))
        {
            if (u.IsStructure)
            {
                foreach (var (x, y) in Ring(u.Footprint, 1))
                    Vote(x, y);
            }
            else
                Vote(u.Position.Cell.X, u.Position.Cell.Y);
        }

        if (votes.Count > 0)
            _homeRegion = votes.OrderByDescending(v => v.Value).ThenBy(v => v.Key).First().Key;
        if (_map.NearestInRegion(MovementClass.Ground, _homeRegion, _home.X, _home.Y, 20) is { } start)
            _homeHoverRegion = _map.Region(MovementClass.Hover, start.X, start.Y);
    }

    // ---------------------------------------------------------------- helpers

    private static void AddExpanded(HashSet<(int X, int Y)> set, IReadOnlyList<(int X, int Y)> cells, int margin)
    {
        foreach (var (x, y) in cells)
        {
            for (var dy = -margin; dy <= margin; dy++)
            {
                for (var dx = -margin; dx <= margin; dx++)
                    set.Add((x + dx, y + dy));
            }
        }
    }

    /// <summary>Cells at Chebyshev distance exactly <paramref name="distance"/> from a rectangular footprint, walked clockwise.</summary>
    private static List<(int X, int Y)> Ring(IReadOnlyList<(int X, int Y)> footprint, int distance)
    {
        var ring = new List<(int X, int Y)>();
        if (footprint.Count == 0)
            return ring;
        int minX = footprint.Min(c => c.X) - distance, maxX = footprint.Max(c => c.X) + distance;
        int minY = footprint.Min(c => c.Y) - distance, maxY = footprint.Max(c => c.Y) + distance;
        for (var x = minX; x <= maxX; x++)
            ring.Add((x, minY));
        for (var y = minY + 1; y <= maxY; y++)
            ring.Add((maxX, y));
        for (var x = maxX - 1; x >= minX; x--)
            ring.Add((x, maxY));
        for (var y = maxY - 1; y > minY; y--)
            ring.Add((minX, y));
        return ring;
    }

    private static (int X, int Y) Centroid(IEnumerable<Unit> units)
    {
        long sx = 0, sy = 0;
        var n = 0;
        foreach (var u in units)
        {
            sx += u.Position.Cell.X;
            sy += u.Position.Cell.Y;
            n++;
        }

        return n == 0 ? (0, 0) : ((int)(sx / n), (int)(sy / n));
    }

    private static int Distance(Unit a, (int X, int Y) b) => AiMap.Distance(a.Position.Cell, b);

    private readonly Dictionary<UnitStats, double> _dpsCache = new(ReferenceEqualityComparer.Instance);

    private double DpsOf(Unit unit)
    {
        if (!_dpsCache.TryGetValue(unit.Stats, out var dps))
            _dpsCache[unit.Stats] = dps = FactionCatalog.Dps(unit.Stats);
        return dps;
    }

    /// <summary>Fighting strength of a group: sqrt(total dps x total effective hit points), using current health.</summary>
    private double Strength(IEnumerable<Unit> units)
    {
        double dps = 0, hp = 0;
        foreach (var u in units)
        {
            if (u.UnderConstruction)
                continue;
            dps += DpsOf(u);
            hp += u.Hp * 100.0 / (100 - u.Stats.Armor * 0.6);
        }

        return Math.Sqrt(dps * hp);
    }

    private int Minutes => World.Tick / (60 * SimWorld.TicksPerSecond);

    private bool Meets(UnitStats stats) => World.MeetsRequirements(Player, stats.RequiredResearch);
}

/// <summary>Running totals for diagnostics and tests.</summary>
public sealed class AiCounters
{
    public int Commands { get; set; }
    public int BuildingsPlaced { get; set; }
    public int PlacementFailures { get; set; }
    public int UnitsQueued { get; set; }
    public int WavesLaunched { get; set; }
    /// <summary>World tick of the first wave (-1: none yet).</summary>
    public int FirstWaveTick { get; private set; } = -1;
    /// <summary>Commands for forming, filling and setting up platoons (AiPlatoonRoster).</summary>
    public int PlatoonCommands { get; set; }
    /// <summary>Orders given to whole platoons (moves, gathering).</summary>
    public int PlatoonOrders { get; set; }

    public void NoteWave(int tick)
    {
        if (WavesLaunched++ == 0)
            FirstWaveTick = tick;
    }
    public int Retreats { get; set; }
    public int DefenceAlerts { get; set; }
    public int ResearchQueued { get; set; }
    public int Raids { get; set; }
    public int ScoutTrips { get; set; }
    public int BuildingsSold { get; set; }
    /// <summary>Energy transmitters placed to carry a power network to a site (AiPlayer.Power).</summary>
    public int TransmittersPlaced { get; set; }
    /// <summary>Power plants placed next to a site no network reached (AiPlayer.Power).</summary>
    public int RemotePlants { get; set; }
    /// <summary>Energy batteries placed for the night (AiPlayer.Power).</summary>
    public int BatteriesPlaced { get; set; }
    public int WallsOrdered { get; set; }
    public int AllyAssists { get; set; }
    /// <summary>Super weapon shots and weather made (AiPlayer.SuperWeapons).</summary>
    public int SuperShots { get; set; }
}
