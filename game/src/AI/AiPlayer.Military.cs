using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// Military: new units gather at a rally point on the way to the enemy; once enough are ready, and strong enough
/// against the defence known at the target (towers and armies seen there, plus part of the enemy's other army), they
/// attack as a wave (wave size grows each time). Waves assemble at a staging point short of the target, then fight:
/// units in reach focus fire on one target (the nearest enemy, or a weaker one next to it) while the others attack-move
/// in (<see cref="Engage"/>). Targets weigh distance against the defence seen around them and prefer the economy
/// (Normal, Hard), or the target our allies attack. Badly damaged units and beaten waves fall back to the rally point.
/// Enemies near our buildings or harvesters (not those standing on their own side) pull enough of the reserve, nearest
/// first (and, when outmatched, the waves) back to defend, but not into a hopeless fight away from home; with no
/// threat at home the reserve helps allies under attack. Hover and air units attack on their own what the ground army
/// cannot reach. Hard also raids the enemy economy with small fast groups and
/// splits overwhelming waves into two prongs. While no enemy building is known the waves search the map.
/// </summary>
public sealed partial class AiPlayer
{
    private enum Role
    {
        Reserve,
        Defend,
        Wave,
        Retreat,
        /// <summary>Exploring the map (see AiPlayer.Intel).</summary>
        Scout,
    }

    private enum WavePhase
    {
        /// <summary>Moving to a staging point short of the target so the group arrives together.</summary>
        Gather,
        Attack,
    }

    private sealed class AttackWave
    {
        public required int Id { get; init; }
        public WavePhase Phase { get; set; }
        public (int X, int Y) Staging { get; set; }
        public int PhaseSince { get; set; }
        public List<int> Units { get; set; } = [];
        public int TargetId { get; set; }
        public int TargetOwner { get; set; }
        public double InitialStrength { get; init; }
        public int TargetSince { get; set; }
        public int TargetHpAtStart { get; set; }
        /// <summary>A small fast group sent against the enemy economy (harvesters, mines, refineries): it leaves earlier.</summary>
        public bool Raid { get; init; }
        /// <summary>No enemy building known: the wave sweeps the map towards this point (attack-move).</summary>
        public (int X, int Y)? Search { get; set; }
        public int SearchSince { get; set; }
    }

    private readonly Dictionary<int, Role> _roles = [];
    private readonly List<AttackWave> _waves = [];
    /// <summary>
    /// Targets a wave could not damage for a long time (unreachable spot, or weapons that cannot hurt it, like lasers
    /// against buildings) → tick until which they are skipped. They are tried again later, when the army may have
    /// changed; kept for good, the last building of an enemy could never be attacked again.
    /// </summary>
    private readonly Dictionary<int, int> _unreachableUntil = [];

    private const int UnreachableRetryTicks = 240 * SimWorld.TicksPerSecond;

    private bool Unreachable(int id) => _unreachableUntil.TryGetValue(id, out var until) && until > World.Tick;
    private int _waveSize;
    private int _nextWaveId = 1;
    private (int X, int Y) _rally;
    private bool _rallyKnown;
    private int _rallyTick = int.MinValue / 2;
    private bool _groundCanReachEnemy = true;
    private int _homeHoverRegion;
    private int _lastThreatTick = int.MinValue / 2;
    private double _lastThreatStrength;
    private bool _alert;

    /// <summary>Defending against attackers right now (diagnostics).</summary>
    public bool Defending => _alert;

    /// <summary>Attack waves under way (diagnostics).</summary>
    public int ActiveWaves => _waves.Count;

    private int _targetOwner = int.MinValue;
    /// <summary>Owner of most units in the last attack on our base (int.MinValue = none yet).</summary>
    private int _lastAttacker = int.MinValue;

    private const int EngageRadius = 12;

    /// <summary>
    /// Ground path from home to the nearest known building of the enemy we fight, refreshed with the rally point every
    /// 15 seconds (towers and walls are placed along it; empty when no enemy building is known or reachable).
    /// </summary>
    private List<(int X, int Y)> _approach = [];

    /// <summary>
    /// A goal cell for path searches: the nearest cell of our ground region next to <paramref name="cell"/> (a
    /// building's own cell is blocked, and A* towards a blocked goal searches the whole map before giving up).
    /// </summary>
    private (int X, int Y) ApproachCell((int X, int Y) cell) =>
        _map.NearestInRegion(MovementClass.Ground, _homeRegion, cell.X, cell.Y, 6) ?? cell;

    private Role RoleOf(Unit unit) => _roles.GetValueOrDefault(unit.Id, Role.Reserve);

    private void ThinkDefence()
    {
        if (World.Tick % 600 < Profile.ThinkInterval)
        {
            foreach (var id in _roles.Keys.Where(id => World.Find(id) == null).ToList())
                _roles.Remove(id);
            foreach (var id in _lastHp.Keys.Where(id => World.Find(id) == null).ToList())
                _lastHp.Remove(id);
            foreach (var id in _unreachableUntil.Where(e => e.Value <= World.Tick || World.Find(e.Key) == null).Select(e => e.Key).ToList())
                _unreachableUntil.Remove(id);
        }

        if (World.Tick - _rallyTick >= 15 * SimWorld.TicksPerSecond || !_rallyKnown)
            UpdateRally();
        RetreatWounded();
        if (!CanDefend)
            return;

        var threats = Threats();
        var forAlly = false;
        if (threats.Count == 0 && (threats = AllyThreats()).Count > 0)
        {
            // Our base is quiet but an ally's is attacked: the reserve helps out (waves keep going).
            forAlly = true;
            var helpers = _army.Where(u => RoleOf(u) is Role.Reserve or Role.Defend).ToList();
            if (helpers.Count == 0)
                return;
        }

        if (threats.Count == 0)
        {
            if (_alert)
            {
                _alert = false;
                foreach (var u in _army.Where(u => RoleOf(u) == Role.Defend))
                    _roles[u.Id] = Role.Reserve;
                // Defenders that chased an attacker far out come back instead of running into the enemy's towers.
                var chasing = _army.Where(u => RoleOf(u) == Role.Reserve && u.Order == UnitOrder.Attack && Distance(u, _home) > Profile.DefenceRadius + 8)
                    .ToList();
                if (chasing.Count > 0 && _rallyKnown)
                    OrderMove(WithPlatoonMates(chasing), _rally, false);
            }

            return;
        }

        if (!_alert)
        {
            _alert = true;
            Counters.DefenceAlerts++;
            if (forAlly)
                Counters.AllyAssists++;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s {(forAlly ? "helps an ally against" : "base under attack by")} {threats.Count} units");
        }
        else if (Log != null && World.Tick % (30 * SimWorld.TicksPerSecond) < Profile.ThinkInterval)
            Log($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s still defending against {threats.Count} units around {Centroid(threats)} " +
                $"(nearest P{threats[0].Owner} #{threats[0].Id} {threats[0].TypeId.Split('#')[0].Trim()} at {threats[0].Position.Cell})");

        if (!forAlly)
        {
            _lastThreatTick = World.Tick;
            _lastThreatStrength = Strength(threats);
            _lastAttacker = threats.GroupBy(t => t.Owner).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        }
        var target = Focus(threats, _home);
        var defenders = _army.Where(u => RoleOf(u) is Role.Reserve or Role.Defend).ToList();
        var towers = _structures.Where(s => s.Weapons.Count > 0 && !s.UnderConstruction && Distance(s, target.Position.Cell) <= 12).ToList();
        // The enemy's towers next to the attackers fight too (an outpost of ours under their guns).
        var threatStrength = Strength(threats) + (ProportionalDefence ? EnemyCover(target) : 0);
        var homeStrength = Strength(defenders) + Strength(towers);
        if (threatStrength > homeStrength * 0.8 && _waves.Count > 0 && !forAlly)
        {
            // Pull back the wave units closest to the attack until the defence clearly outweighs it.
            var recalled = new List<Unit>();
            var candidates = _waves.SelectMany(w => w.Units).Select(World.Find).Where(u => u is { IsAlive: true }).Cast<Unit>()
                .OrderBy(u => AiMap.DistanceSquared(u.Position.Cell, target.Position.Cell)).ThenBy(u => u.Id).ToList();
            foreach (var u in candidates)
            {
                if (Strength(defenders.Concat(recalled)) + Strength(towers) >= threatStrength * 1.5)
                    break;
                recalled.Add(u);
            }

            // A platoon comes back as a whole.
            foreach (var u in WithPlatoonMates(recalled).Where(u => RoleOf(u) == Role.Wave))
            {
                _roles[u.Id] = Role.Defend;
                defenders.Add(u);
                if (!recalled.Contains(u))
                    recalled.Add(u);
            }

            if (recalled.Count > 0)
                Log?.Invoke($"P{Player} recalls {recalled.Count} wave unit(s) to defend");
        }

        if (ProportionalDefence)
        {
            // Away from home and hopelessly outgunned (say, an outpost under the enemy's towers): keep the army instead of
            // feeding it in piece by piece; the outpost may fall. At home everything defends.
            if (Distance(target, _home) > Profile.DefenceRadius + 4 && Strength(defenders) + Strength(towers) < threatStrength * 0.7)
            {
                // (Defensive platoons the simulation sent out against something far from home come back too.)
                var back = defenders.Where(u => u.Order == UnitOrder.Attack && (RoleOf(u) == Role.Defend || (RosterOn && _roster.InDefensivePlatoon(u)))).ToList();
                foreach (var u in defenders.Where(u => RoleOf(u) == Role.Defend))
                    _roles[u.Id] = Role.Reserve;
                if (back.Count > 0 && _rallyKnown)
                    OrderMove(WithPlatoonMates(back), _rally, false);
                if (Log != null && World.Tick % (30 * SimWorld.TicksPerSecond) < Profile.ThinkInterval)
                    Log($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s does not defend at {target.Position.Cell}: outgunned ({threatStrength:0} vs {homeStrength:0})");
                return;
            }

            // Enough to win clearly, nearest first (a lone scout at an outpost does not pull the whole army across the map).
            // (A platoon that is sent goes as a whole.)
            var sent = WithPlatoonMatesIn(Proportional(defenders, target.Position.Cell, threatStrength * 1.5 - Strength(towers)), defenders);
            foreach (var u in defenders.Where(u => RoleOf(u) == Role.Defend && !sent.Contains(u)))
                _roles[u.Id] = Role.Reserve;
            defenders = sent;
        }

        foreach (var u in defenders)
            _roles[u.Id] = Role.Defend;
        Engage(defenders, target, threats);
    }

    /// <summary>
    /// Proportional defence (default on; off only for before/after comparisons, AI runner <c>--old-defence</c>): enemies
    /// on their own side of the map are not attackers, the defence sends enough units (nearest first) rather than all of
    /// them, and does not feed units into a hopeless fight away from home.
    /// </summary>
    public bool ProportionalDefence { get; set; } = true;

    /// <summary>The nearest units whose strength reaches <paramref name="needed"/> (at least two, or all there are).</summary>
    private List<Unit> Proportional(List<Unit> units, (int X, int Y) at, double needed)
    {
        var sent = new List<Unit>();
        double dps = 0, hp = 0;
        foreach (var u in units.OrderBy(u => AiMap.DistanceSquared(u.Position.Cell, at)).ThenBy(u => u.Id))
        {
            if (sent.Count >= 2 && Math.Sqrt(dps * hp) >= needed)
                break;
            sent.Add(u);
            dps += DpsOf(u);
            hp += EffectiveHp(u);
        }

        return sent;
    }

    /// <summary>Strength of the attackers' own armed buildings (as known) that cover <paramref name="enemy"/>.</summary>
    private double EnemyCover(Unit enemy)
    {
        double dps = 0, hp = 0;
        foreach (var s in _seenStructures.Values)
        {
            if (s.Owner == enemy.Owner && s.Armed && AiMap.Distance(s.Cell, enemy.Position.Cell) <= 10)
            {
                dps += s.Dps;
                hp += s.Hp;
            }
        }

        return Math.Sqrt(dps * hp);
    }

    /// <summary>
    /// An enemy nearer to one of its own (known) buildings than to any of ours holds its own ground (its rally point or
    /// tower line, close to our outposts on small maps): not an attack until it hits something (see <see cref="Threats"/>).
    /// </summary>
    private bool OnOwnGround(Unit enemy, int ourDistance)
    {
        foreach (var s in _seenStructures.Values)
        {
            if (s.Owner == enemy.Owner && AiMap.Distance(s.Cell, enemy.Position.Cell) < ourDistance)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Focus fire without running past the enemy: units within reach of <paramref name="target"/> attack it together;
    /// the others attack-move towards it and fight whatever they meet on the way (an attack order makes a unit hold
    /// fire on everything but its target). Units already busy with another visible enemy nearby keep fighting it.
    /// </summary>
    private void Engage(List<Unit> group, Unit target, List<Unit> enemies)
    {
        if (RosterOn)
        {
            // Platoons in the group as a whole get one order each (EngagePlatoon); the other units are ordered one by one.
            var free = new List<Unit>();
            foreach (var (platoon, members) in SplitPlatoons(group, free))
                EngagePlatoon(platoon, members, target, enemies);
            group = free;
        }

        EngageUnits(group, target, enemies);
    }

    private void EngageUnits(List<Unit> group, Unit target, List<Unit> enemies)
    {
        var focus = new List<int>();
        var approach = new List<int>();
        foreach (var u in group.OrderBy(u => u.Id))
        {
            var reach = World.MaxRangeOf(u).ToFloat() + 3; // with experience and researched ammunition
            var distance = Math.Sqrt(AiMap.DistanceSquared(u.Position.Cell, target.Position.Cell));
            // Units without anti-air weapons do not chase aircraft: they sweep the area for ground targets instead.
            var canHit = !target.IsAirborne || u.Weapons.Any(w => w.Stats.CanTargetAir);
            if (distance <= reach && canHit)
            {
                if (u.AttackOrderTargetId != target.Id || u.Order == UnitOrder.Idle)
                    focus.Add(u.Id);
            }
            else if (u.Order == UnitOrder.Idle || (u.Order == UnitOrder.Move && !u.AttackMoving) ||
                     (u.Order == UnitOrder.Attack && u.AttackOrderTargetId != target.Id &&
                      !enemies.Any(e => e.Id == u.AttackOrderTargetId && AiMap.Distance(e.Position.Cell, u.Position.Cell) <= reach)))
                approach.Add(u.Id);
        }

        if (focus.Count > 0)
            Order(new AttackCommand(Player, focus, target.Id));
        if (approach.Count > 0)
        {
            var (x, y) = target.Position.Cell;
            Order(target.Layer == SimWorld.UndergroundLayer
                ? new AttackCommand(Player, approach, target.Id)
                : new AttackMoveCommand(Player, approach, x, y));
        }
    }

    /// <summary>
    /// Armed enemies close to our buildings or to scripted guard points, near a building that just lost health, and
    /// whoever shot that building (long-range attackers).
    /// </summary>
    private List<Unit> Threats()
    {
        var guards = DirectivePoints(AiPointKind.Guard).ToList();
        var threats = new List<Unit>();
        foreach (var enemy in _enemyArmy)
        {
            var cell = enemy.Position.Cell;
            var nearest = int.MaxValue;
            foreach (var s in _structures)
                nearest = Math.Min(nearest, AiMap.Distance(s.Position.Cell, cell));
            if ((nearest <= Profile.DefenceRadius + 1 && !(ProportionalDefence && OnOwnGround(enemy, nearest))) ||
                _damagedStructures.Any(s => AiMap.Distance(s.Position.Cell, cell) <= Profile.DefenceRadius + 5) ||
                guards.Any(g => AiMap.Distance(g, cell) <= Profile.DefenceRadius))
                threats.Add(enemy);
        }

        // Raids on harvesters and container transporters: whoever just shot one.
        foreach (var harvester in _harvesters)
        {
            if (_lastHp.TryGetValue(harvester.Id, out var hp) && harvester.Hp < hp && World.Find(harvester.LastAttackerId) is { IsAlive: true, IsStructure: false } raider &&
                IsOpponent(raider.Owner) && raider.Weapons.Count > 0 && World.IsVisibleTo(Player, raider) && Distance(harvester, _home) <= 40 && !threats.Contains(raider))
                threats.Add(raider);
            _lastHp[harvester.Id] = harvester.Hp;
        }

        foreach (var building in _damagedStructures)
        {
            if (World.Find(building.LastAttackerId) is { IsAlive: true, IsStructure: false } attacker && IsOpponent(attacker.Owner) &&
                attacker.Weapons.Count > 0 && !threats.Contains(attacker) && World.IsVisibleTo(Player, attacker))
                threats.Add(attacker);
        }

        return threats;
    }

    /// <summary>Focus fire: the enemy nearest to <paramref name="point"/>, or a weaker one right next to it.</summary>
    private static Unit Focus(List<Unit> enemies, (int X, int Y) point)
    {
        var nearest = enemies.OrderBy(e => AiMap.DistanceSquared(e.Position.Cell, point)).ThenBy(e => e.Id).First();
        return enemies.Where(e => AiMap.Distance(e.Position.Cell, nearest.Position.Cell) <= 3)
            .OrderBy(e => e.Hp).ThenBy(e => e.Id).First();
    }

    /// <summary>Focus fire for a group: the enemy closest to any of our units, or a weaker one right next to it.</summary>
    private static Unit Focus(List<Unit> enemies, List<Unit> group)
    {
        var nearest = enemies
            .OrderBy(e => group.Min(u => AiMap.DistanceSquared(e.Position.Cell, u.Position.Cell))).ThenBy(e => e.Id).First();
        return enemies.Where(e => AiMap.Distance(e.Position.Cell, nearest.Position.Cell) <= 3)
            .OrderBy(e => e.Hp).ThenBy(e => e.Id).First();
    }

    /// <summary>Where a wave assembles: about 14 cells short of the target along the ground path (straight line for hover/air).</summary>
    private (int X, int Y) StagingPoint(List<Unit> group, Unit target)
    {
        var from = Centroid(group);
        if (group.Any(u => u.Stats.Movement == MovementClass.Ground) &&
            _map.NearestInRegion(MovementClass.Ground, _homeRegion, from.X, from.Y, 8) is { } start)
        {
            var path = _pathfinder.FindPath(start, ApproachCell(target.Position.Cell), MovementClass.Ground);
            if (path.Count > 0)
                return path[Math.Max(0, path.Count - 15)];
        }

        return Toward(target.Position.Cell, from, 14);
    }

    /// <summary>Units below the retreat threshold head home; back home they rejoin the reserve.</summary>
    private void RetreatWounded()
    {
        foreach (var u in _army)
        {
            if (RoleOf(u) == Role.Retreat && (Distance(u, _home) <= 8 || u.Order == UnitOrder.Idle))
                _roles[u.Id] = Role.Reserve;
        }

        if (Profile.RetreatHealth <= 0)
            return;
        var wounded = _army.Where(u => RoleOf(u) is Role.Wave or Role.Defend && u.Hp < u.Stats.MaxHp * Profile.RetreatHealth && Distance(u, _home) > 10 &&
                                       !(u.IsAircraft && u.Order == UnitOrder.Supply)) // an aircraft rearming finishes that first (SimWorld.Rearm)
            .ToList();
        if (wounded.Count == 0)
            return;
        // They leave their platoon (which goes on as a whole); an order for some members would set them apart for good.
        Detach(wounded);
        if (!Order(new MoveCommand(Player, wounded.Select(u => u.Id).ToList(), _rally.X, _rally.Y)))
            return;
        foreach (var u in wounded)
            _roles[u.Id] = Role.Retreat;
        Counters.Retreats++;
    }

    /// <summary>Rally point: <see cref="AiProfile.RallyDistance"/> cells from home along the ground path to the enemy we fight.</summary>
    private void UpdateRally()
    {
        _rallyTick = World.Tick;
        var start = _map.NearestInRegion(MovementClass.Ground, _homeRegion, _home.X, _home.Y, 15);
        if (start == null)
            return;
        _homeHoverRegion = _map.Region(MovementClass.Hover, start.Value.X, start.Value.Y);
        _groundCanReachEnemy = _enemyStructures.Count == 0
            ? _enemyArmy.Count == 0 || _enemyArmy.Any(e => _map.CanReach(MovementClass.Ground, _homeRegion, [e.Position.Cell], 3))
            : _enemyStructures.Any(e => _map.CanReach(MovementClass.Ground, _homeRegion, e.Footprint, 3));

        var rally = start.Value;
        var owner = ChooseTargetOwner();
        _approach = [];
        if (NearestEnemyStructure(_home, owner) is { } enemy && _groundCanReachEnemy && _map.CanReach(MovementClass.Ground, _homeRegion, enemy.Footprint.Count > 0 ? enemy.Footprint : [enemy.Position.Cell], 3))
        {
            var path = _pathfinder.FindPath(start.Value, ApproachCell(enemy.Position.Cell), MovementClass.Ground);
            _approach = path;
            if (path.Count > 0)
                rally = path[Math.Min(path.Count - 1, Profile.RallyDistance)];
        }

        _rally = DirectivePoint(AiPointKind.Assemble) ?? rally;
        _rallyKnown = true;
        _guardSpot = GuardSpot(start.Value);
    }

    /// <summary>
    /// Where the home guard (the script's defensive platoons) waits: beside the rally point, off the way out (parked on
    /// it, it blocked every wave leaving from there; behind home it got wedged between the buildings), on whichever side
    /// has more open ground.
    /// </summary>
    private (int X, int Y) GuardSpot((int X, int Y) start)
    {
        double dx = _rally.X - _home.X, dy = _rally.Y - _home.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1)
            return _rally;
        (int X, int Y)? best = null;
        var bestOpen = -1;
        foreach (var side in new[] { 1, -1 })
        {
            var x = _rally.X + (int)Math.Round(-dy / length * 5 * side);
            var y = _rally.Y + (int)Math.Round(dx / length * 5 * side);
            if (_map.NearestInRegion(MovementClass.Ground, _homeRegion, x, y, 4) is not { } cell)
                continue;
            var open = 0;
            for (var oy = -2; oy <= 2; oy++)
            {
                for (var ox = -2; ox <= 2; ox++)
                {
                    if (World.Nav.InBounds(cell.X + ox, cell.Y + oy) && _map.Region(MovementClass.Ground, cell.X + ox, cell.Y + oy) == _homeRegion &&
                        !_unitCells.Contains((cell.X + ox, cell.Y + oy)))
                        open++;
                }
            }

            if (open > bestOpen)
            {
                best = cell;
                bestOpen = open;
            }
        }

        return best ?? start;
    }

    /// <summary>Where the home guard waits (see <see cref="UpdateRally"/>).</summary>
    private (int X, int Y) _guardSpot;

    private void ThinkOffence()
    {
        UpdateWaves();
        GatherReserve();
        LaunchWave();
        LaunchRaid();
    }

    private int _lastRaidTick = int.MinValue / 2;
    private int _lastHoldLog = int.MinValue / 2;

    /// <summary>Whether an enemy entity is part of its economy (raid targets).</summary>
    private static bool IsEconomic(Unit e) =>
        e.Stats.Harvest != null || e.Stats.Structure?.Role is StructureRole.Mine or StructureRole.Refinery or StructureRole.MiningRefinery or StructureRole.PowerPlant ||
        (e.Stats.Structure?.PowerProduced ?? 0) > 0;

    /// <summary>
    /// Harassment (<see cref="AiProfile.RaidInterval"/>): a few of the fastest reserve units go for the least defended
    /// known piece of the enemy economy (harvesters, mines, refineries, power plants) while the main army keeps
    /// gathering. Raids give up earlier than waves.
    /// </summary>
    private void LaunchRaid()
    {
        if (Profile.RaidInterval <= 0 || World.Tick < Profile.RaidStartTick || World.Tick - _lastRaidTick < Profile.RaidInterval || _commandsLeft <= 0 || !CanAttack)
            return;
        if (_waves.Any(w => w.Raid) || World.Tick - _lastThreatTick < 30 * SimWorld.TicksPerSecond)
            return;
        var reserve = _army.Where(u => RoleOf(u) == Role.Reserve)
            .OrderByDescending(u => AiMap.DistanceSquared(u.Position.Cell, _home)).ThenBy(u => u.Id).ToList();
        var ready = WithoutHomeGuard(reserve).Where(u => u.Hp * 4 >= u.Stats.MaxHp * 3)
            .OrderByDescending(u => u.Stats.Speed.Raw).ThenBy(u => u.Id).ToList();
        if (ready.Count < Profile.RaidSize + 4)
            return;
        var group = ready.Take(Profile.RaidSize).ToList();
        var strength = Strength(group);
        var movement = group.Any(u => u.Stats.Movement == MovementClass.Ground) ? MovementClass.Ground
            : group.Any(u => u.Stats.Movement == MovementClass.Hover) ? MovementClass.Hover : MovementClass.Air;
        var from = Centroid(group);
        var target = _enemyStructures.Concat(_enemyOther).Where(IsEconomic)
            .Where(e => !Unreachable(e.Id) && CanReach(movement, e))
            .Select(e => (Unit: e, Defence: RememberedStrength(e.Owner, e.Position.Cell, 12, 9)))
            .Where(t => t.Defence < strength * 0.6)
            .OrderBy(t => AiMap.Distance(t.Unit.Position.Cell, from) + 60 * t.Defence / Math.Max(strength, 1)).ThenBy(t => t.Unit.Id)
            .Select(t => t.Unit).FirstOrDefault();
        _lastRaidTick = World.Tick;
        if (target == null)
            return;
        var wave = new AttackWave
        {
            Id = _nextWaveId++, Units = group.Select(u => u.Id).ToList(), TargetId = target.Id, TargetOwner = target.Owner, Raid = true,
            InitialStrength = strength, TargetSince = World.Tick, TargetHpAtStart = target.Hp, Phase = WavePhase.Attack, Staging = target.Position.Cell,
            PhaseSince = World.Tick,
        };
        Detach(group); // raiders go on their own, not with their platoon
        if (!Order(new AttackCommand(Player, wave.Units, target.Id)))
            return;
        foreach (var u in group)
            _roles[u.Id] = Role.Wave;
        _waves.Add(wave);
        Counters.Raids++;
        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s raids P{target.Owner} {target.TypeId.Split('#')[0].Trim()} with {group.Count} units");
    }

    /// <summary>Idle reserve units drift back to the rally point, the home guard to its spot beside it.</summary>
    private void GatherReserve()
    {
        if (!_rallyKnown)
            return;
        if (RosterOn)
            GatherPlatoons();
        // Units in platoons are gathered with them (GatherPlatoons).
        var idle = _army.Where(u => RoleOf(u) == Role.Reserve && u.Order == UnitOrder.Idle && !u.IsMoving && !(RosterOn && u.PlatoonId != 0)).ToList();
        var stray = idle.Where(u => !IsHomeGuard(u.Id) && Distance(u, _rally) > 7).Select(u => u.Id).ToList();
        if (stray.Count > 0)
            Order(new MoveCommand(Player, stray, _rally.X, _rally.Y));
        var guards = idle.Where(u => IsHomeGuard(u.Id) && Distance(u, _guardSpot) > 5).Select(u => u.Id).ToList();
        if (guards.Count > 0)
            Order(new MoveCommand(Player, guards, _guardSpot.X, _guardSpot.Y));
    }

    /// <summary>
    /// The opponent to attack: keep the current one while it owns anything, else the nearest one. Opponents that
    /// lost all their buildings are finished off first (a builder could otherwise rebuild).
    /// </summary>
    private int? ChooseTargetOwner()
    {
        if (DirectiveEnemy is { } scripted)
            return _targetOwner = scripted;
        // Teams: fight the enemy our allies are fighting.
        if (AllyFocusOwner() is { } focus && _enemyStructures.Any(e => e.Owner == focus))
        {
            if (_targetOwner != focus)
                Log?.Invoke($"P{Player} joins its allies against P{focus}");
            return _targetOwner = focus;
        }

        // Free for all: hit back at whoever attacks our base (between waves), instead of a third party.
        if (_lastAttacker != int.MinValue && _lastAttacker != _targetOwner && _waves.Count == 0 && World.Tick - _lastThreatTick < 180 * SimWorld.TicksPerSecond &&
            IsOpponent(_lastAttacker) && _enemyStructures.Any(e => e.Owner == _lastAttacker) &&
            _enemyStructures.Select(e => e.Owner).Distinct().Count() >= 2)
        {
            Log?.Invoke($"P{Player} strikes back at P{_lastAttacker}");
            return _targetOwner = _lastAttacker;
        }

        bool Owns(int owner) => _enemyStructures.Any(e => e.Owner == owner) || _enemyArmy.Any(e => e.Owner == owner) || _enemyOther.Any(e => e.Owner == owner);
        if (_targetOwner != int.MinValue && Owns(_targetOwner))
            return _targetOwner;
        var candidates = _enemyStructures.Concat(_enemyArmy).Concat(_enemyOther)
            .Where(e => !_groundCanReachEnemy || _map.CanReach(MovementClass.Ground, _homeRegion, e.IsStructure ? e.Footprint : [e.Position.Cell], 4))
            .ToList();
        if (candidates.Count == 0)
            candidates = _enemyStructures.Concat(_enemyArmy).Concat(_enemyOther).ToList();
        if (candidates.Count == 0)
            return null;
        var homeless = candidates.Select(e => e.Owner).Where(o => !_enemyStructures.Any(s => s.Owner == o)).ToHashSet();
        var nearest = candidates
            .OrderBy(e => Math.Sqrt(AiMap.DistanceSquared(e.Position.Cell, _home)) - (homeless.Contains(e.Owner) ? 60 : 0) + (e.IsStructure ? 0 : 5))
            .ThenBy(e => e.Id).First();
        if (_targetOwner != nearest.Owner)
            Log?.Invoke($"P{Player} now targets P{nearest.Owner}");
        _targetOwner = nearest.Owner;
        return _targetOwner;
    }

    /// <summary>
    /// The original checks for an attack when the game tick modulo the attack frequency is 50, so a frequency of 50 ticks
    /// or less (Hard's scripts set 20 or 5 for a while) means no attacks at all for that time.
    /// </summary>
    private const int NoAttackFrequency = 50;

    /// <summary>Since when an attack force has been ready but held back for want of an edge (int.MinValue: not holding).</summary>
    private int _holdingSince = int.MinValue;

    /// <summary>
    /// Waves. With the script's platoons (<see cref="AiPlatoons"/>), as in the original's attack routine (read from the
    /// executable): an attack needs the first offensive platoon full (half full with the rush bit; the remake counts all its
    /// ready units outside the defensive platoons against that size), the attack frequency
    /// (<see cref="AttackInterval"/>) spaces the attacks (50 ticks or less: none), and an attack takes every offensive
    /// platoon; with the rush bit the defensive platoons go too, otherwise they stay home; no offensive platoons, no
    /// attack waves. The original then attacks with a 1 in 8 chance at each check (always with the rush bit); the remake
    /// has no such roll but waits for an edge over the known defence (its own design), never for more than three attack
    /// periods (at least 20 s each) once a force is ready.
    /// Without platoons the AI's own growing wave size applies. The first wave waits for
    /// <see cref="AiProfile.FirstAttackTick"/> unless the rush bit is on.
    /// </summary>
    private void LaunchWave()
    {
        if (_platoons is { Offence: false })
            return; // every platoon is defensive: no waves, scripted attack orders still go out
        if (_platoons != null && AttackInterval is > 0 and <= NoAttackFrequency)
            return; // the original never reaches its attack check at such a frequency
        var firstAttack = Rush ? 0 : Profile.FirstAttackTick;
        if (World.Tick < firstAttack || _commandsLeft <= 0 || !CanAttack || World.Tick - _lastWaveTick < AttackInterval)
            return;
        var waveSize = _platoons?.MinWave(Rush) ?? _waveSize;
        // A full force (every offensive platoon, with the rush bit every platoon, or the AI's largest wave) attacks
        // whatever the defence.
        var fullWave = _platoons is { } platoons ? (Rush ? platoons.GroundLimit + platoons.AirLimit : platoons.MaxWave)
            : Math.Max(Profile.MaxWaveSize, _waveSize);
        DetachWounded(); // so that the platoons that go out are whole
        // Defensive platoons stay home: the units nearest to it.
        var ready = WithoutHomeGuard(_army.Where(u => RoleOf(u) == Role.Reserve && u.Hp * 2 >= u.Stats.MaxHp)
            .OrderByDescending(u => AiMap.DistanceSquared(u.Position.Cell, _home)).ThenBy(u => u.Id).ToList());
        // With platoons the ready units must fill the first offensive platoon (half of it with the rush bit); the
        // defensive platoons that go along with the rush bit do not count towards it.
        if ((RosterOn ? ready.Count(u => !_roster.InDefensivePlatoon(u)) : ready.Count) < waveSize)
        {
            _holdingSince = int.MinValue; // no force ready: nothing held back
            return;
        }

        if (ChooseTargetOwner() is not { } owner)
        {
            LaunchSearch(ready);
            return;
        }

        // Stay home while a real attack was going on recently (a lone raider does not hold the army back).
        if (World.Tick - _lastThreatTick < 15 * SimWorld.TicksPerSecond && _lastThreatStrength > Strength(ready) * 0.3)
            return;

        var target = NextTarget(ready, Centroid(ready), owner);
        if (target == null && ready.Any(u => u.Stats.Movement == MovementClass.Ground))
        {
            // Nothing the ground units can get to (an outpost on a plateau or across water): the hover and air units go
            // on their own; otherwise a mixed army would never attack again (production already turns to them then).
            var mobile = ready.Where(u => u.Stats.Movement is MovementClass.Hover or MovementClass.Air).ToList();
            if (mobile.Count > 0 && NextTarget(mobile, Centroid(mobile), owner) is { } far)
            {
                target = far;
                ready = mobile;
            }
        }

        if (target == null)
            return;
        ready = FilterReach(ready, target);
        if (ready.Count < Math.Min(waveSize, 4))
            return;
        // The script's platoons: at most every offensive platoon per attack (the farthest from home, at the rally point).
        if (_platoons != null && ready.Count > fullWave)
            ready = TakeGroups(ready, fullWave);
        // Only attack with an edge over what defends the target: armed units around it and its towers, as far as seen
        // (in sight now, or remembered from the last two minutes).
        var defence = Math.Max(
            Strength(_enemyArmy.Where(e => e.Owner == target.Owner && AiMap.Distance(e.Position.Cell, target.Position.Cell) <= 25)
                .Concat(_enemyStructures.Where(e => e.Owner == target.Owner && e.Weapons.Count > 0 && !e.UnderConstruction &&
                                                    AiMap.Distance(e.Position.Cell, target.Position.Cell) <= 15))),
            RememberedStrength(target.Owner, target.Position.Cell, 25, 15));
        // Its other units will come to help: count the rest of its remembered army in part.
        defence += Profile.ReinforcementWeight * RememberedStrength(target.Owner, target.Position.Cell, int.MaxValue / 2, -1);
        var strength = Strength(ready);
        // Waiting for an edge, but with the script's platoons not longer than three attack periods: the original
        // does not weigh the defence (see the summary).
        var patience = _platoons != null && _holdingSince != int.MinValue &&
                       World.Tick - _holdingSince >= 3 * Math.Max(AttackInterval, 20 * SimWorld.TicksPerSecond);
        if (!patience && ready.Count < fullWave && strength < defence * Profile.AttackAdvantage)
        {
            if (_holdingSince == int.MinValue)
                _holdingSince = World.Tick;
            if (Log != null && World.Tick - _lastHoldLog >= 60 * SimWorld.TicksPerSecond)
            {
                _lastHoldLog = World.Tick;
                Log($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s holds: {ready.Count} ready (full wave {fullWave}, guard {_homeGuard.Count}), strength {strength:0} vs defence {defence:0} x {Profile.AttackAdvantage}");
            }

            return;
        }

        _holdingSince = int.MinValue;

        // Multi-pronged attack (Hard): a big wave sends a third of its units at a second, distant target of the same
        // enemy so the defence has to split.
        if (Profile.MultiPronged && ready.Count >= 20 && strength >= 2.5 * Math.Max(defence, 1))
        {
            var flank = _enemyStructures.Where(e => e.Owner == target.Owner && AiMap.Distance(e.Position.Cell, target.Position.Cell) >= 18 &&
                                                    !Unreachable(e.Id) && CanReach(MovementClass.Ground, e))
                .Select(e => (Unit: e, Defence: RememberedStrength(e.Owner, e.Position.Cell, 15, 10)))
                .OrderBy(t => t.Defence).ThenBy(t => AiMap.Distance(t.Unit.Position.Cell, _home)).ThenBy(t => t.Unit.Id).Select(t => t.Unit).FirstOrDefault();
            if (flank != null)
            {
                // (A platoon goes to one prong as a whole.)
                var second = Groups(ready).Where((_, index) => index % 3 == 2).SelectMany(g => g).ToList();
                var prong = new AttackWave
                {
                    Id = _nextWaveId++, Units = second.Select(u => u.Id).ToList(), TargetId = flank.Id, TargetOwner = flank.Owner,
                    InitialStrength = Strength(second), TargetSince = World.Tick, TargetHpAtStart = flank.Hp,
                    Phase = WavePhase.Gather, Staging = StagingPoint(second, flank), PhaseSince = World.Tick,
                };
                if (OrderMove(second, prong.Staging, true))
                {
                    ReleaseGuard(second);
                    foreach (var u in second)
                        _roles[u.Id] = Role.Wave;
                    _waves.Add(prong);
                    ready = ready.Except(second).ToList();
                    Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s second prong wave {prong.Id} ({second.Count} units) at {flank.TypeId.Split('#')[0].Trim()}");
                }
            }
        }

        var wave = new AttackWave
        {
            Id = _nextWaveId++, Units = ready.Select(u => u.Id).ToList(), TargetId = target.Id, TargetOwner = target.Owner,
            InitialStrength = Strength(ready), TargetSince = World.Tick, TargetHpAtStart = target.Hp,
            Phase = WavePhase.Gather, Staging = StagingPoint(ready, target), PhaseSince = World.Tick,
        };
        if (!OrderMove(ready, wave.Staging, true))
            return;
        ReleaseGuard(ready);
        foreach (var u in ready)
            _roles[u.Id] = Role.Wave;
        _waves.Add(wave);
        _lastWaveTick = World.Tick;
        Counters.NoteWave(World.Tick);
        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s launches {(patience ? "overdue " : "")}wave {wave.Id} ({ready.Count} units, strength {wave.InitialStrength:0} vs defence {defence:0}) at P{target.Owner} {target.TypeId.Split('#')[0].Trim()}" +
                    (AttackInterval > 0 ? $", next attack in {AttackInterval / SimWorld.TicksPerSecond}s at the earliest" : ""));
        _waveSize = Math.Min(Profile.MaxWaveSize, _waveSize + Profile.WaveGrowth);
    }

    private void UpdateWaves()
    {
        for (var i = 0; i < _waves.Count; i++)
        {
            var wave = _waves[i];
            var units = wave.Units.Select(World.Find).Where(u => u is { IsAlive: true } && RoleOf(u) == Role.Wave).Cast<Unit>().ToList();
            wave.Units = units.Select(u => u.Id).ToList();
            if (units.Count == 0)
            {
                Log?.Invoke($"P{Player} wave {wave.Id} is gone");
                _waves.RemoveAt(i--);
                continue;
            }

            var centroid = Centroid(units);
            var local = _enemyArmy.Concat(_enemyStructures.Where(s => s.Weapons.Count > 0 && !s.UnderConstruction))
                .Where(e => !Unreachable(e.Id) && units.Any(u => AiMap.Distance(e.Position.Cell, u.Position.Cell) <= EngageRadius)).ToList();
            var strength = Strength(units);
            if (strength < wave.InitialStrength * (wave.Raid ? 0.6 : Profile.WaveRetreat) && local.Count > 0 && Strength(local) > strength)
            {
                var retreating = new List<int>();
                if (OrderMove(units, _rally, false, retreating))
                {
                    // Only the units an order went out for retreat; a platoon held back for a rearming member stays in the wave, which
                    // retreats again at the next think (the others no longer count as its units).
                    foreach (var id in retreating)
                        _roles[id] = Role.Retreat;
                    Counters.Retreats++;
                    Log?.Invoke($"P{Player} wave {wave.Id} retreats ({retreating.Count} of {units.Count} units left)");
                    if (retreating.Count == units.Count)
                        _waves.RemoveAt(i--);
                }

                continue;
            }

            if (wave.Phase == WavePhase.Gather)
            {
                // Platoons stand around the staging point in places of their own (a platoon's rows reach some cells out).
                var radius = RosterOn && units.Any(u => u.PlatoonId != 0) ? 12 : 7;
                var arrived = units.Count(u => AiMap.Distance(u.Position.Cell, wave.Staging) <= radius);
                if (local.Count == 0 && arrived * 10 < units.Count * 7 && World.Tick - wave.PhaseSince < 60 * SimWorld.TicksPerSecond)
                    continue;
                wave.Phase = WavePhase.Attack;
                wave.PhaseSince = World.Tick;
                wave.TargetSince = World.Tick;
                wave.TargetId = 0; // re-issue the attack order below
            }

            var target = local.Count > 0 ? Focus(local, units) : null;
            if (target == null && World.Find(wave.TargetId) is { IsAlive: true } current && IsOpponent(current.Owner) && !Unreachable(current.Id))
                target = current;
            target ??= NextTarget(units, centroid, wave.TargetOwner);
            if (target == null && ContinueSearch(wave, units, centroid))
                continue;
            if (target == null)
            {
                foreach (var u in units)
                    _roles[u.Id] = Role.Reserve;
                Log?.Invoke($"P{Player} wave {wave.Id} has no targets left");
                _waves.RemoveAt(i--);
                continue;
            }

            wave.Search = null;
            if (target.Id != wave.TargetId)
            {
                wave.TargetId = target.Id;
                wave.TargetOwner = target.Owner;
                wave.TargetSince = World.Tick;
                wave.TargetHpAtStart = target.Hp;
            }
            else if (World.Tick - wave.TargetSince > 90 * SimWorld.TicksPerSecond && target.Hp >= wave.TargetHpAtStart)
            {
                // No damage for a long time: the target sits where we cannot get into range.
                _unreachableUntil[target.Id] = World.Tick + UnreachableRetryTicks;
                Log?.Invoke($"P{Player} wave {wave.Id} gives up on {target.TypeId.Split('#')[0].Trim()} at {target.Position.Cell} for now (no damage for 90 s)");
                continue;
            }

            Engage(units, target, local);
        }
    }

    /// <summary>
    /// No enemy known yet (fog of war): the ready units sweep the map as a wave, attack-moving from one unexplored or
    /// long unseen sector to the next until something turns up.
    /// </summary>
    private void LaunchSearch(List<Unit> ready)
    {
        var movement = ready.Any(u => u.Stats.Movement == MovementClass.Ground) ? MovementClass.Ground
            : ready.Any(u => u.Stats.Movement == MovementClass.Hover) ? MovementClass.Hover : MovementClass.Air;
        var group = ready.Where(u => movement != MovementClass.Ground || u.Stats.Movement is MovementClass.Ground or MovementClass.Hover or MovementClass.Air).ToList();
        if (ExploreTarget(movement, Centroid(group)) is not { } point)
            return;
        var wave = new AttackWave
        {
            Id = _nextWaveId++, Units = group.Select(u => u.Id).ToList(), TargetOwner = int.MinValue, InitialStrength = Strength(group),
            TargetSince = World.Tick, Phase = WavePhase.Attack, Staging = point, PhaseSince = World.Tick, Search = point, SearchSince = World.Tick,
        };
        if (!OrderMove(group, point, true))
            return;
        foreach (var u in group)
            _roles[u.Id] = Role.Wave;
        _waves.Add(wave);
        _lastWaveTick = World.Tick;
        Counters.NoteWave(World.Tick);
        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s no enemy known: wave {wave.Id} ({group.Count} units) searches towards {point}");
    }

    /// <summary>A searching wave with nothing to attack moves on to the next sector; false when the search is over.</summary>
    private bool ContinueSearch(AttackWave wave, List<Unit> units, (int X, int Y) centroid)
    {
        if (wave.Search is not { } point || _enemyStructures.Count > 0)
            return false;
        var arrived = units.Count(u => AiMap.Distance(u.Position.Cell, point) <= 6) * 2 >= units.Count || units.All(u => u.Order == UnitOrder.Idle);
        if (!arrived && World.Tick - wave.SearchSince < 120 * SimWorld.TicksPerSecond)
            return true;
        var movement = units.Any(u => u.Stats.Movement == MovementClass.Ground) ? MovementClass.Ground
            : units.Any(u => u.Stats.Movement == MovementClass.Hover) ? MovementClass.Hover : MovementClass.Air;
        if (ExploreTarget(movement, centroid, point) is not { } next)
            return false;
        if (OrderMove(units, next, true))
        {
            wave.Search = next;
            wave.SearchSince = World.Tick;
        }

        return true;
    }

    /// <summary>Nearest reachable structure of the preferred opponent, else of anyone, else the nearest enemy unit.</summary>
    private Unit? NextTarget(List<Unit> group, (int X, int Y) from, int preferredOwner)
    {
        var movement = group.Any(u => u.Stats.Movement == MovementClass.Ground) ? MovementClass.Ground
            : group.Any(u => u.Stats.Movement == MovementClass.Hover) ? MovementClass.Hover : MovementClass.Air;
        // Normal and Hard weigh the distance against the defence seen around a target (towers, armies) and prefer the
        // enemy's economy and production; Easy takes the nearest.
        var strength = Profile.SmartTargets ? Math.Max(Strength(group), 1) : 1;
        double Cost(Unit e)
        {
            var distance = Math.Sqrt(AiMap.DistanceSquared(e.Position.Cell, from));
            if (!Profile.SmartTargets)
                return distance;
            var defence = RememberedStrength(e.Owner, e.Position.Cell, 10, 8);
            var bonus = IsEconomic(e) || e.Stats.Structure?.Role is StructureRole.Factory or StructureRole.ResearchCenter ? 8 : 0;
            return distance + 40 * defence / strength - bonus;
        }

        Unit? Nearest(IEnumerable<Unit> candidates) => candidates
            .Where(e => !Unreachable(e.Id) && CanReach(movement, e))
            .OrderBy(Cost).ThenBy(e => e.Id).FirstOrDefault();

        return Nearest(MainTargets())
               ?? (AllyTargetStructure(preferredOwner) is { } joint && Nearest([joint]) is { } shared ? shared : null)
               ?? Nearest(PreferredTargets(_enemyStructures.Where(e => e.Owner == preferredOwner)))
               ?? Nearest(_enemyStructures.Where(e => e.Owner == preferredOwner))
               ?? Nearest(_enemyArmy.Where(e => e.Owner == preferredOwner))
               ?? Nearest(_enemyOther.Where(e => e.Owner == preferredOwner))
               ?? Nearest(_enemyStructures)
               ?? Nearest(_enemyArmy)
               ?? Nearest(_enemyOther)
               ?? (_enemyStructures.Count > 0 ? Nearest(_enemyWorks.Where(w => w.Stats.Works != WorksKind.Bridge)) : null);
    }

    private bool CanReach(MovementClass movement, Unit target)
    {
        // Underground targets: through tunnel entrances (paths cross layers on their own); air units cannot follow.
        if (target.Layer == SimWorld.UndergroundLayer)
            return movement is MovementClass.Ground or MovementClass.Hover && _entranceCells.Count > 0;
        var region = movement switch
        {
            MovementClass.Ground => _homeRegion,
            MovementClass.Hover => _homeHoverRegion,
            _ => 1,
        };
        return _map.CanReach(movement, region, target.IsStructure && target.Footprint.Count > 0 ? target.Footprint : [target.Position.Cell], 4);
    }
}
