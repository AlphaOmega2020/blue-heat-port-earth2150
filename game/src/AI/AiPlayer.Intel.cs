using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// Intelligence: what the AI knows about the other players, under fog of war.
/// <list type="bullet">
/// <item>Enemy units count only while <see cref="SimWorld.IsVisibleTo"/> says this player (or an ally) sees them. Seen
/// armed units are remembered for <see cref="ArmyMemoryTicks"/> (position, damage per second, hit points, weapon kind)
/// to estimate the defence of a target that is out of sight and the enemy's army mix (aircraft, energy weapons).</item>
/// <item>Enemy buildings are remembered once seen, at their last seen place, until they are seen gone. One destroyed
/// out of sight (by an ally, say) stays in memory as a ghost (<see cref="_ghosts"/>): it is no target, but its towers
/// still count in defence estimates and the scouts and searching waves still look there, until its place is in sight
/// again.</item>
/// <item>Ore fields count once their centre has been explored (<see cref="SimWorld.IsExplored"/>), with the ore seen
/// there last (<see cref="KnownOre"/>), not what is left now.</item>
/// <item>Hard keeps limited omniscience (<see cref="AiProfile.KnowsEnemyBases"/>, <see cref="AiProfile.KnowsMap"/>,
/// <see cref="AiProfile.KnowsEnemyStrength"/>): it knows where every enemy building is and where the ore is, as a player
/// who knows the map would, and judges an attack by the real strength of the enemy's armies; but it reacts to, targets
/// and counters only the enemy units it sees.</item>
/// </list>
/// Scouting: from <see cref="AiProfile.ScoutStartTick"/> one fast unit of the reserve explores the map sector by sector
/// (unexplored sectors far from home first, then the ones not seen for the longest time, known ore fields and remembered
/// enemy bases weighted up; while a new ore field is needed and none is known, unexplored sectors near home), and goes
/// again every <see cref="AiProfile.RescoutInterval"/> ticks. While no enemy building is
/// known, attack waves search the map the same way (see <see cref="AiPlayer.LaunchWave"/>).
/// </summary>
public sealed partial class AiPlayer
{
    /// <summary>An enemy building as last seen.</summary>
    private sealed record SeenStructure(int Id, int Owner, (int X, int Y) Cell, IReadOnlyList<(int X, int Y)> Footprint, bool Armed, double Dps, double Hp, int LastSeen);

    /// <summary>An armed enemy unit as last seen.</summary>
    private sealed record SeenUnit(int Id, int Owner, (int X, int Y) Cell, double Dps, double Hp, bool Air, bool EnergyWeapons, int Armour, int LastSeen);

    /// <summary>How long seen enemy units are remembered (for target defence estimates and the enemy's army mix).</summary>
    private const int ArmyMemoryTicks = 120 * SimWorld.TicksPerSecond;

    /// <summary>Cells per side of a scouting sector.</summary>
    private const int SectorSize = 16;

    private readonly Dictionary<int, SeenStructure> _seenStructures = [];
    /// <summary>Remembered enemy buildings destroyed (or taken) out of sight: kept until their place is seen again.</summary>
    private readonly Dictionary<int, SeenStructure> _ghosts = [];
    /// <summary>Ore per cluster as last seen (fog of war; see <see cref="KnownOre"/>).</summary>
    private readonly Dictionary<int, int> _oreSeen = [];
    /// <summary>Ore per cluster when the game started (what a player assumes of a field explored but not watched).</summary>
    private readonly Dictionary<int, int> _oreAtStart = [];
    /// <summary>The economy needs a new ore field and knows none (set by the economy, read by scouting).</summary>
    private bool _lookingForOre;
    private readonly Dictionary<int, SeenUnit> _seenArmy = [];
    /// <summary>Per sector: last tick its centre was in sight (int.MinValue = never seen).</summary>
    private int[] _sectorSeen = [];
    private int _sectorsX, _sectorsY;
    private int _scoutId;
    private (int X, int Y) _scoutTarget;
    private int _scoutTargetTick;
    private int _nextScoutTick = int.MaxValue;
    private int _lastScoutTick = int.MinValue / 2;
    private int _lastEnemyAirTick = int.MinValue / 2;
    /// <summary>Share of the enemy's seen fire power that armour reduces (physical weapons), 0..1.</summary>
    private double _enemyPhysicalShare = 0.5;
    /// <summary>Average armour (percent) of the enemy units seen recently, weighted by hit points.</summary>
    private double _enemyArmour = 35;

    /// <summary>Allied (shared-vision, non-hostile) players' buildings and armed units, from the snapshot.</summary>
    private readonly List<Unit> _allyStructures = [];
    private readonly List<Unit> _allyArmy = [];
    /// <summary>Visible enemy walls, bridges and fence posts (passive works).</summary>
    private readonly List<Unit> _enemyWorks = [];

    private bool IsAlly(int owner) => owner != Player && owner >= 0 && !World.AreHostile(Player, owner) && World.SharesVision(owner, Player);

    /// <summary>Whether this player knows about an enemy entity now (sight, or Hard's base knowledge for buildings).</summary>
    private bool Perceives(Unit enemy) => World.IsVisibleTo(Player, enemy) || (enemy.IsStructure && Profile.KnowsEnemyBases);

    /// <summary>Called from <see cref="Snapshot"/> for every living enemy entity: remembers what is in sight.</summary>
    private void Observe(Unit enemy, bool perceived)
    {
        if (!perceived)
            return;
        if (enemy.IsStructure)
        {
            var armed = enemy.Weapons.Count > 0 && !enemy.UnderConstruction;
            _seenStructures[enemy.Id] = new SeenStructure(enemy.Id, enemy.Owner, enemy.Position.Cell, enemy.Footprint, armed,
                armed ? DpsOf(enemy) : 0, EffectiveHp(enemy), World.Tick);
            return;
        }

        if (enemy.Weapons.Count == 0)
            return;
        if (enemy.Stats.Movement == MovementClass.Air)
            _lastEnemyAirTick = World.Tick;
        _seenArmy[enemy.Id] = new SeenUnit(enemy.Id, enemy.Owner, enemy.Position.Cell, DpsOf(enemy), EffectiveHp(enemy),
            enemy.Stats.Movement == MovementClass.Air, enemy.Weapons.Any(w => w.Stats.Energy), enemy.Stats.Armor, World.Tick);
    }

    /// <summary>
    /// After the snapshot loop: forgets remembered buildings that are gone (destroyed, sold or taken over) and old
    /// sightings, fills <see cref="_enemyStructures"/> from memory and derives the enemy army mix.
    /// </summary>
    private void UpdateMemory()
    {
        List<int>? gone = null;
        foreach (var (id, seen) in _seenStructures)
        {
            if (World.Find(id) is not { IsAlive: true } unit || !IsOpponent(unit.Owner))
            {
                (gone ??= []).Add(id);
                // Gone out of sight: a ghost until its place is seen (Hard knows the bases anyway).
                if (!Profile.KnowsEnemyBases && !World.IsCellVisible(Player, seen.Cell.X, seen.Cell.Y))
                    _ghosts[id] = seen;
            }
        }

        if (_ghosts.Count > 0)
        {
            foreach (var id in _ghosts.Where(g => World.IsCellVisible(Player, g.Value.Cell.X, g.Value.Cell.Y) || !IsOpponent(g.Value.Owner))
                         .Select(g => g.Key).ToList())
                _ghosts.Remove(id);
        }

        foreach (var (id, seen) in _seenArmy)
        {
            if (World.Tick - seen.LastSeen > ArmyMemoryTicks || World.Find(id) is not { IsAlive: true } unit || !IsOpponent(unit.Owner))
                (gone ??= []).Add(id);
        }

        if (gone != null)
        {
            foreach (var id in gone)
            {
                _seenStructures.Remove(id);
                _seenArmy.Remove(id);
            }
        }

        foreach (var id in _seenStructures.Keys.Order())
            _enemyStructures.Add(World.Find(id)!);

        _enemyHasAir = World.Tick - _lastEnemyAirTick < 3 * ArmyMemoryTicks / 2;
        double physical = 0, total = 0, armour = 0, hp = 0;
        foreach (var seen in _seenArmy.Values)
        {
            total += seen.Dps;
            if (!seen.EnergyWeapons)
                physical += seen.Dps;
            armour += seen.Armour * seen.Hp;
            hp += seen.Hp;
        }

        _enemyPhysicalShare = total > 0 ? physical / total : 0.5;
        _enemyArmour = hp > 0 ? armour / hp : 35;
    }

    private static double EffectiveHp(Unit unit) => unit.Hp * 100.0 / (100 - unit.Stats.Armor * 0.6);

    /// <summary>
    /// Remembered fighting strength of one opponent around a point: armed units seen there recently and its towers
    /// (sqrt(dps x hp) like <see cref="Strength"/>).
    /// </summary>
    private double RememberedStrength(int owner, (int X, int Y) point, int unitRadius, int towerRadius)
    {
        double dps = 0, hp = 0;
        if (Profile.KnowsEnemyStrength)
        {
            // Hard: estimates from the real armies (its limited omniscience; targets still need sight).
            foreach (var unit in World.Units)
            {
                if (unit.Owner == owner && unit.IsAlive && !unit.IsStructure && unit.Weapons.Count > 0 && AiMap.Distance(unit.Position.Cell, point) <= unitRadius)
                {
                    dps += DpsOf(unit);
                    hp += EffectiveHp(unit);
                }
            }
        }
        else
        {
            foreach (var seen in _seenArmy.Values)
            {
                if (seen.Owner == owner && AiMap.Distance(seen.Cell, point) <= unitRadius)
                {
                    dps += seen.Dps;
                    hp += seen.Hp;
                }
            }
        }

        foreach (var seen in KnownStructures())
        {
            if (seen.Owner == owner && seen.Armed && AiMap.Distance(seen.Cell, point) <= towerRadius)
            {
                dps += seen.Dps;
                hp += seen.Hp;
            }
        }

        return Math.Sqrt(dps * hp);
    }

    /// <summary>Enemy buildings as known: the remembered ones and the ghosts of those that went out of sight.</summary>
    private IEnumerable<SeenStructure> KnownStructures() => _ghosts.Count == 0 ? _seenStructures.Values : _seenStructures.Values.Concat(_ghosts.Values);

    /// <summary>
    /// Ore of a field as this player knows it: all of it live with <see cref="AiProfile.KnowsMap"/>; otherwise what was
    /// there when it was last in sight (refreshed while its centre is visible), or the start amount for a field explored
    /// before it was ever watched.
    /// </summary>
    private int KnownOre(OreCluster cluster)
    {
        if (Profile.KnowsMap)
            return cluster.Ore;
        if (World.IsCellVisible(Player, cluster.Center.X, cluster.Center.Y))
            return _oreSeen[cluster.Id] = cluster.Ore;
        return _oreSeen.TryGetValue(cluster.Id, out var seen) ? seen : _oreAtStart.GetValueOrDefault(cluster.Id, cluster.Ore);
    }

    /// <summary>Records the ore of the fields in sight (fog of war; called after each map refresh).</summary>
    private void UpdateOreMemory()
    {
        if (Profile.KnowsMap)
            return;
        foreach (var c in _map.Clusters)
        {
            _oreAtStart.TryAdd(c.Id, c.Ore);
            if (World.IsCellVisible(Player, c.Center.X, c.Center.Y))
                _oreSeen[c.Id] = c.Ore;
        }
    }

    // ---------------------------------------------------------------- scouting

    /// <summary>Marks sectors whose centre is in sight now.</summary>
    private void UpdateSectors()
    {
        if (_sectorSeen.Length == 0)
        {
            _sectorsX = (World.Nav.Width + SectorSize - 1) / SectorSize;
            _sectorsY = (World.Nav.Height + SectorSize - 1) / SectorSize;
            _sectorSeen = Enumerable.Repeat(int.MinValue, _sectorsX * _sectorsY).ToArray();
            _nextScoutTick = Profile.ScoutStartTick > 0 ? Profile.ScoutStartTick : int.MaxValue;
        }

        for (var sy = 0; sy < _sectorsY; sy++)
        {
            for (var sx = 0; sx < _sectorsX; sx++)
            {
                var (cx, cy) = SectorCenter(sx, sy);
                if (World.IsCellVisible(Player, cx, cy))
                    _sectorSeen[sy * _sectorsX + sx] = World.Tick;
            }
        }
    }

    private (int X, int Y) SectorCenter(int sx, int sy) =>
        (Math.Min(sx * SectorSize + SectorSize / 2, World.Nav.Width - 1), Math.Min(sy * SectorSize + SectorSize / 2, World.Nav.Height - 1));

    /// <summary>
    /// Best sector to look at next for a unit of <paramref name="movement"/> at <paramref name="from"/>: never seen ones
    /// far from home first (enemy bases are rarely next door), then the longest unseen, with ore fields and remembered
    /// enemy bases counting extra. Returns a reachable cell near the sector centre, or null.
    /// </summary>
    private (int X, int Y)? ExploreTarget(MovementClass movement, (int X, int Y) from, (int X, int Y)? avoid = null)
    {
        var region = movement switch
        {
            MovementClass.Ground => _homeRegion,
            MovementClass.Hover => _homeHoverRegion,
            _ => 1,
        };
        (int X, int Y)? best = null;
        var bestScore = double.MinValue;
        var diagonal = Math.Max(World.Nav.Width, World.Nav.Height);
        for (var sy = 0; sy < _sectorsY; sy++)
        {
            for (var sx = 0; sx < _sectorsX; sx++)
            {
                var seen = _sectorSeen[sy * _sectorsX + sx];
                var center = SectorCenter(sx, sy);
                if (avoid is { } a && AiMap.Distance(a, center) < SectorSize)
                    continue;
                var age = seen == int.MinValue ? 20.0 : Math.Min((World.Tick - seen) / (60.0 * SimWorld.TicksPerSecond), 10);
                if (age < 0.5)
                    continue;
                var score = age * 10;
                score += 25.0 * AiMap.Distance(center, _home) / diagonal;
                score -= 15.0 * AiMap.Distance(center, from) / diagonal;
                // Known ore fields are worth a look again. Where unexplored ore lies is not known (fog of war): while the
                // economy needs a new field and knows none, unexplored sectors near home count most instead.
                foreach (var c in _map.Clusters)
                {
                    if (AiMap.Distance(c.Center, center) > SectorSize / 2 || !KnowsOre(c) || KnownOre(c) < 400)
                        continue;
                    score += 6;
                    break;
                }
                if (_lookingForOre && seen == int.MinValue)
                    score += 10 + 20.0 * (1 - (double)AiMap.Distance(center, _home) / diagonal);
                if (KnownStructures().Any(s => AiMap.Distance(s.Cell, center) <= SectorSize))
                    score += 8;
                if (score <= bestScore)
                    continue;
                var cell = movement == MovementClass.Air ? center : _map.NearestInRegion(movement, region, center.X, center.Y, SectorSize / 2);
                if (cell == null)
                {
                    // Nothing reachable there: do not ask again for a while.
                    _sectorSeen[sy * _sectorsX + sx] = World.Tick;
                    continue;
                }

                best = cell;
                bestScore = score;
            }
        }

        return best;
    }

    /// <summary>Sends (and keeps moving) one fast reserve unit around the map; see the class summary.</summary>
    private void ThinkScouting()
    {
        UpdateSectors();
        if (Profile.ScoutStartTick <= 0 || !CanAttack)
            return;
        var scout = _scoutId != 0 && World.Find(_scoutId) is { IsAlive: true } s && s.Owner == Player && RoleOf(s) == Role.Scout ? s : null;
        if (scout == null)
        {
            _scoutId = 0;
            if (World.Tick < _nextScoutTick || _commandsLeft <= 0)
                return;
            // The fastest healthy reserve unit (cheapest on a tie) goes; a lone defender stays home.
            scout = _army.Where(u => RoleOf(u) == Role.Reserve && u.Hp * 4 >= u.Stats.MaxHp * 3 && u.Stats.Movement != MovementClass.Naval)
                .OrderByDescending(u => u.Stats.Speed.Raw).ThenBy(u => u.Stats.Cost).ThenBy(u => u.Id).FirstOrDefault();
            if (scout == null || (_army.Count < 2 && World.Tick > Profile.ScoutStartTick + 60 * SimWorld.TicksPerSecond))
                return;
            _scoutId = scout.Id;
            _roles[scout.Id] = Role.Scout;
            Detach([scout]); // the scout goes alone, not with its platoon
            _scoutTargetTick = int.MinValue / 2;
            _nextScoutTick = World.Tick + Profile.RescoutInterval;
            _lastScoutTick = World.Tick;
            Counters.ScoutTrips++;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s sends scout #{scout.Id}");
        }

        // Done: back to the reserve after a full tour (no unseen sector left) or after three minutes.
        var arrived = AiMap.Distance(scout.Position.Cell, _scoutTarget) <= 4 || scout.Order == UnitOrder.Idle;
        if (!arrived && World.Tick - _scoutTargetTick < 45 * SimWorld.TicksPerSecond)
            return;
        var target = World.Tick - (_nextScoutTick - Profile.RescoutInterval) < 180 * SimWorld.TicksPerSecond
            ? ExploreTarget(scout.Stats.Movement, scout.Position.Cell, arrived ? null : _scoutTarget)
            : null;
        if (target == null)
        {
            _roles[scout.Id] = Role.Reserve;
            _scoutId = 0;
            if (_rallyKnown)
                Order(new MoveCommand(Player, [scout.Id], _rally.X, _rally.Y));
            return;
        }

        if (Order(new MoveCommand(Player, [scout.Id], target.Value.X, target.Value.Y)))
        {
            _scoutTarget = target.Value;
            _scoutTargetTick = World.Tick;
        }
    }

    // ---------------------------------------------------------------- underground

    /// <summary>Surface cells where the layers connect (finished entrances of anyone), refreshed every 10 seconds.</summary>
    private readonly List<(int X, int Y)> _entranceCells = [];
    private int _entrancesTick = int.MinValue / 2;

    private void UpdateEntrances()
    {
        if (!World.HasUnderground || World.Tick - _entrancesTick < 10 * SimWorld.TicksPerSecond)
            return;
        _entrancesTick = World.Tick;
        _entranceCells.Clear();
        foreach (var unit in World.Units)
        {
            if (unit.IsAlive && unit.Layer == SimWorld.SurfaceLayer && !unit.UnderConstruction && unit.Stats.Structure?.Role == StructureRole.TunnelEntrance &&
                World.IsEntranceCell(unit.Position.Cell.X, unit.Position.Cell.Y))
                _entranceCells.Add(unit.Position.Cell);
        }
    }

    // ---------------------------------------------------------------- allies

    /// <summary>
    /// The enemy player our allies are attacking: the owner of most buildings their armed units have attack orders on
    /// (defending against units does not count), or null. Allies see each other's units, so this is what a human ally
    /// would notice too. The current target owner is kept while it still gets a third of the votes.
    /// </summary>
    private int? AllyFocusOwner()
    {
        Dictionary<int, int>? votes = null;
        var total = 0;
        foreach (var ally in _allyArmy)
        {
            if (ally.AttackOrderTargetId != 0 && _seenStructures.ContainsKey(ally.AttackOrderTargetId) &&
                World.Find(ally.AttackOrderTargetId) is { IsAlive: true } target && IsOpponent(target.Owner))
            {
                votes ??= [];
                votes[target.Owner] = votes.GetValueOrDefault(target.Owner) + 1;
                total++;
            }
        }

        if (votes == null)
            return null;
        if (votes.GetValueOrDefault(_targetOwner) * 3 >= total)
            return _targetOwner;
        return votes.OrderByDescending(v => v.Value).ThenBy(v => v.Key).First().Key;
    }

    /// <summary>A building of <paramref name="owner"/> our allies are attacking (join their attack), or null.</summary>
    private Unit? AllyTargetStructure(int owner) =>
        _allyArmy.Select(a => a.AttackOrderTargetId).Where(id => id != 0 && _seenStructures.ContainsKey(id)).Order()
            .Select(World.Find).FirstOrDefault(t => t is { IsAlive: true } && t.Owner == owner);

    /// <summary>Visible enemies attacking an ally's base (within the defence radius of its buildings).</summary>
    private List<Unit> AllyThreats()
    {
        var threats = new List<Unit>();
        if (_allyStructures.Count == 0 || !Profile.HelpAllies)
            return threats;
        foreach (var enemy in _enemyArmy)
        {
            if (_allyStructures.Any(s => AiMap.Distance(s.Position.Cell, enemy.Position.Cell) <= Profile.DefenceRadius) &&
                CanReach(enemy.Stats.Movement == MovementClass.Air ? MovementClass.Air : MovementClass.Ground, enemy))
                threats.Add(enemy);
        }

        return threats;
    }
}
