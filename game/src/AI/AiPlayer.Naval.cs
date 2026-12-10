using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// Naval play, kept apart from the land logic: ED and UCS build a shipyard and a modest navy when a sea connects their
/// coast to the enemy, and only then (land-locked maps, ponds and LC cost nothing).
/// <list type="bullet">
/// <item>Survey (every 20 s): the water bodies (<see cref="AiMap.Region"/> for ships) along the coast near home that are
/// big enough to sail (<see cref="MinSeaCells"/>). One is chosen when enemy buildings stand within a ship's reach of it,
/// or enemy ships sail on it. Easy and Normal only know the buildings they have seen; Hard knows them all.</item>
/// <item>Shipyard: like the original's aiBuildShipyard, which the SDK describes as an answer to an enemy shipyard. It
/// needs a factory (one being built counts) and either a known enemy shipyard (not before minute Easy 10, Normal 7,
/// Hard 5) or enemy ships around (at any minute) [port]; it goes on the shore line closest to home with its dock facing
/// the chosen sea.</item>
/// <item>Navy: the script's ship platoons (<see cref="AiFleet"/>: every offensive and defensive platoon full; skirmish
/// Easy 3, Normal 8, Hard 12), without them Easy 2, Normal 4, Hard 6 ships; two more while enemy ships are around. The
/// best value per credit of the faction's armed ship designs, paid only from money the land army does not need.</item>
/// <item>Operations: the navy defends the coast near home and the shipyard first, then strikes with every working ship
/// once one ship platoon's number is ready (without platoons Easy 2, otherwise 3 ships; no strikes without offensive
/// ship platoons) at enemy ships and at the coastal buildings nearest to it, and falls back to its anchorage when beaten (<see cref="AiProfile.WaveRetreat"/>).</item>
/// <item>Anti-ship defence: towers on the shore between home and where enemy ships were seen (Easy 1, Normal 2, Hard 3).</item>
/// </list>
/// Decisions run in <see cref="Think"/> only and iterate in unit id order, so they stay deterministic.
/// </summary>
public sealed partial class AiPlayer
{
    private readonly List<Unit> _shipyards = [];
    private readonly List<Unit> _navy = [];

    /// <summary>Water cells a sea needs before the navy bothers with it.</summary>
    private const int MinSeaCells = 300;
    /// <summary>Shipyard sites and home seas within this distance of home.</summary>
    private const int CoastReach = 26;
    private const int SurveyTicks = 20 * SimWorld.TicksPerSecond;
    private const int EnemyShipMemoryTicks = 90 * SimWorld.TicksPerSecond;

    /// <summary>Naval region the navy works on; 0 = no naval play (no sea at home, or nobody to fight on it).</summary>
    private int _navalRegion;
    private int _lastNavalSurvey = int.MinValue / 2;
    private int _noShipyardSiteUntil;
    private int _navalTargetId;
    private double _navalStrikeStrength;
    private int _navalCooldownUntil;
    private (int X, int Y)? _navalRally;
    private int _lastEnemyShipTick = int.MinValue / 2;
    private (int X, int Y) _lastEnemyShipCell;
    private int _coastalTowers;

    /// <summary>Naval play on (default); off for before/after comparisons (AI runner --no-navy).</summary>
    public bool NavalPlay { get; set; } = true;

    /// <summary>Why the navy plays or not (diagnostics, AI runner).</summary>
    public string NavalStatus { get; private set; } = "not surveyed";

    /// <summary>Ships alive (diagnostics).</summary>
    public int NavySize => _navy.Count;

    private int NavyTarget => _fleet is { } fleet ? fleet.Ships : Difficulty switch { AiDifficulty.Easy => 2, AiDifficulty.Normal => 4, _ => 6 };
    private int NavalGroup => _fleet is { } fleet ? Math.Max(1, fleet.Group) : Difficulty == AiDifficulty.Easy ? 2 : 3;
    /// <summary>Naval strikes of its own (no offensive ship platoons: the navy only guards the coast).</summary>
    private bool NavalStrikes => _fleet is not { Strikes: false };
    /// <summary>An enemy shipyard is known (seen, or Hard's knowledge of the bases).</summary>
    private bool EnemyShipyardKnown => _enemyStructures.Any(e => e.Stats.Structure is { Shipyard: true });
    private int NavalStartMinutes => Difficulty switch { AiDifficulty.Easy => 10, AiDifficulty.Normal => 7, _ => 5 };
    private int MaxCoastalTowers => Difficulty switch { AiDifficulty.Easy => 1, AiDifficulty.Normal => 2, _ => 3 };
    private bool EnemyShipsAround => World.Tick - _lastEnemyShipTick < EnemyShipMemoryTicks;

    /// <summary>Cells from which the faction's ships can hit something (their longest weapon range, minus one for safety).</summary>
    private int ShipReach =>
        Math.Max(3, Catalog.Naval.Select(d => d.Stats.MaxRange.FloorToInt()).DefaultIfEmpty(4).Max() - 1);

    /// <summary>Unit headings (MIS, 256 per turn) and the direction a shipyard's dock faces at each.</summary>
    private static readonly (int Heading, int Dx, int Dy)[] DockDirections = [(0, 0, -1), (64, 1, 0), (128, 0, 1), (192, -1, 0)];

    // ---------------------------------------------------------------- survey

    private void SurveyWaters()
    {
        _lastNavalSurvey = World.Tick;
        _navalRegion = 0;
        if (!NavalPlay)
        {
            NavalStatus = "off";
            return;
        }

        if (Catalog.Shipyard == null || Catalog.Naval.Count == 0)
        {
            NavalStatus = "faction builds no ships";
            return;
        }

        if (!_homeKnown)
            return;

        // Seas along our coast: region → distance of its nearest cell to home.
        var seas = new SortedDictionary<int, int>();
        for (var dy = -CoastReach; dy <= CoastReach; dy++)
        {
            for (var dx = -CoastReach; dx <= CoastReach; dx++)
            {
                var region = _map.Region(MovementClass.Naval, _home.X + dx, _home.Y + dy);
                if (region == 0 || _map.NavalRegionSize(region) < MinSeaCells)
                    continue;
                var d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                if (!seas.TryGetValue(region, out var known) || d < known)
                    seas[region] = d;
            }
        }

        if (seas.Count == 0)
        {
            NavalStatus = "no sea near home";
            return;
        }

        var reach = ShipReach;
        double bestScore = 0;
        string best = "no enemy on our seas";
        foreach (var (region, distance) in seas)
        {
            var targets = _enemyStructures.Count(e => _map.CanReach(MovementClass.Naval, region, Cells(e), reach));
            var ships = _enemyArmy.Count(e => e.Stats.Movement == MovementClass.Naval && _map.Region(MovementClass.Naval, e.Position.Cell.X, e.Position.Cell.Y) == region);
            if (targets + ships == 0)
                continue;
            var score = targets * 2 + ships * 3 + 10 - distance / 5.0;
            if (score > bestScore)
            {
                bestScore = score;
                _navalRegion = region;
                best = $"sea {region} ({_map.NavalRegionSize(region)} cells, {distance} from home): {targets} coastal targets, {ships} enemy ships";
            }
        }

        NavalStatus = best;
    }

    private static IReadOnlyList<(int X, int Y)> Cells(Unit unit) => unit.Footprint.Count > 0 ? unit.Footprint : [unit.Position.Cell];

    // ---------------------------------------------------------------- buildings (PlanBuildings hook)

    private void NavalBuildWants(List<Func<BuildResult>> wants, int factories, bool baseBuildings)
    {
        if (World.Tick - _lastNavalSurvey >= SurveyTicks)
            SurveyWaters();
        if (_navalRegion == 0 || !baseBuildings || Catalog.Shipyard is not { } yard || !BuildingPermitted(yard.Name) || !Allowed(AiFeatures.BuildShips))
            return;
        if (factories > 0 && CountKind(AiBuildingKind.Shipyard) == 0 && CanBuildShipyard && NavyTarget > 0 &&
            (EnemyShipsAround || (EnemyShipyardKnown && Minutes >= NavalStartMinutes)) &&
            _money >= yard.Cost + 1000)
            wants.Add(BuildShipyard);
        if (EnemyShipsAround && _coastalTowers < MaxCoastalTowers && CanBuildReactiveTowers && Option(AiBuildingKind.Tower) is { } tower &&
            _money >= tower.Cost + 500)
            wants.Add(BuildCoastalTower);
    }

    private BuildResult BuildShipyard()
    {
        var yard = Catalog.Shipyard!;
        if (!Meets(yard.Stats) || _money < yard.Cost || _commandsLeft <= 0 || _noShipyardSiteUntil > World.Tick)
            return BuildResult.Skipped;
        var builder = IdleBuilders().OrderBy(b => AiMap.DistanceSquared(b.Position.Cell, _home)).ThenBy(b => b.Id).FirstOrDefault();
        if (builder == null)
            return BuildResult.Skipped;
        if (FindShipyardSite(yard) is not { } site)
        {
            _noShipyardSiteUntil = World.Tick + 60 * SimWorld.TicksPerSecond;
            Counters.PlacementFailures++;
            Log?.Invoke($"P{Player} found no shipyard site on sea {_navalRegion}");
            return BuildResult.Skipped;
        }

        Order(new BuildCommand(Player, [builder.Id], yard.Blueprint, site.X, site.Y, Catalog.SimHeading(site.Heading)));
        _pending.Add(new PendingSite(yard.Blueprint, (site.X, site.Y), AiBuildingKind.Shipyard, World.Tick, site.Cells));
        foreach (var c in site.Cells)
            _reserved.Add(c);
        AddExpanded(_keepClear, site.Cells, 2);
        _builderBusyUntil[builder.Id] = World.Tick + 5;
        _money -= yard.Cost;
        Counters.BuildingsPlaced++;
        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s builds {yard.Name} at ({site.X},{site.Y}) heading {site.Heading} ({NavalStatus})");
        return BuildResult.Built;
    }

    /// <summary>
    /// The shore site nearest to home where the shipyard stands as on the original maps: dock towards the chosen sea,
    /// back on our land (builders reach it from home), accepted by the simulation's rule (<see cref="SimWorld.SiteProblem"/>).
    /// </summary>
    private (int X, int Y, int Heading, IReadOnlyList<(int X, int Y)> Cells)? FindShipyardSite(AiBuildingOption yard)
    {
        var nav = World.Nav;
        for (var r = 0; r <= CoastReach; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                        continue;
                    int x = _home.X + dx, y = _home.Y + dy;
                    if (!nav.InBounds(x, y) || _blacklist.GetValueOrDefault((x, y)) > World.Tick || IsDangerous((x, y)))
                        continue;
                    foreach (var (heading, hx, hy) in DockDirections)
                    {
                        // Water ahead of the dock, our land behind it.
                        if (_map.Region(MovementClass.Naval, x + 2 * hx, y + 2 * hy) != _navalRegion ||
                            _map.Region(MovementClass.Ground, x - 2 * hx, y - 2 * hy) != _homeRegion)
                            continue;
                        var cells = Catalog.Footprint(yard.Blueprint, x, y, heading);
                        if (cells.Any(c => _reserved.Contains(c) || _unitCells.Contains(c) || _keepClear.Contains(c)) ||
                            World.SiteProblem(yard.Stats, cells, Catalog.SimHeading(heading), (x, y)) != null)
                            continue;
                        var ring = Ring(cells, 1);
                        if (ring.Any(c => nav.IsOccupied(c.X, c.Y)) ||
                            !ring.Any(c => _map.Region(MovementClass.Ground, c.X, c.Y) == _homeRegion) ||
                            !ring.Any(c => _map.Region(MovementClass.Naval, c.X, c.Y) == _navalRegion))
                            continue;
                        return (x, y, heading, cells);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>A tower on our shore between home and where enemy ships were last seen.</summary>
    private BuildResult BuildCoastalTower()
    {
        if (Option(AiBuildingKind.Tower) is not { } option)
            return BuildResult.Skipped;
        // Walk from home towards the enemy ships; the last cell of our land before the water is the anchor.
        var anchor = _home;
        var (tx, ty) = _lastEnemyShipCell;
        var steps = Math.Max(Math.Abs(tx - _home.X), Math.Abs(ty - _home.Y));
        for (var i = 1; i <= steps; i++)
        {
            int x = _home.X + (tx - _home.X) * i / steps, y = _home.Y + (ty - _home.Y) * i / steps;
            if (World.Nav.IsWater(x, y))
                break;
            if (_map.Region(MovementClass.Ground, x, y) == _homeRegion)
                anchor = (x, y);
        }

        if (AiMap.Distance(anchor, _home) > Profile.DefenceRadius + 12)
            return BuildResult.Skipped;
        var built = TryBuild(option, anchor, 6);
        if (built)
        {
            _coastalTowers++;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s coastal tower near {anchor} against ships seen at {_lastEnemyShipCell}");
        }

        return Result(built, option);
    }

    // ---------------------------------------------------------------- production and operations (after ThinkOffence)

    private void ThinkNaval()
    {
        // Enemy ships in sight: remember where (coastal towers, earlier shipyard).
        foreach (var e in _enemyArmy)
        {
            if (e.Stats.Movement != MovementClass.Naval)
                continue;
            if (!EnemyShipsAround || Distance(e, _home) < AiMap.Distance(_lastEnemyShipCell, _home))
                _lastEnemyShipCell = e.Position.Cell;
            _lastEnemyShipTick = World.Tick;
        }

        if ((_navy.Count == 0 && _shipyards.Count == 0) || !NavalPlay)
            return;
        if (_shipGoals.Count > _navy.Count)
        {
            foreach (var id in _shipGoals.Keys.Where(id => World.Find(id) is not { IsAlive: true }).ToList())
                _shipGoals.Remove(id);
        }

        if (World.Tick - _lastNavalSurvey >= SurveyTicks)
            SurveyWaters();
        UpdateNavalRally();
        NavalProduction();
        NavalOperations();
    }

    private void UpdateNavalRally()
    {
        if (_shipyards.Count == 0)
            return;
        var yard = _shipyards.OrderBy(s => s.Id).First();
        var (x, y) = yard.Position.Cell;
        var region = _navalRegion;
        if (region == 0)
        {
            // No target sea (yet): the shipyard's own water (open water starts a cell or two off the shallow shore).
            region = Enumerable.Range(1, 3).SelectMany(d => Ring(yard.Footprint, d)).Select(c => _map.Region(MovementClass.Naval, c.X, c.Y))
                .FirstOrDefault(r => r != 0);
            if (region == 0)
                return;
        }

        // A few cells out from the dock, so new ships leave the exit free.
        if (_map.NearestInRegion(MovementClass.Naval, region, x, y, 10) is not { } water)
            return;
        var out3 = (X: water.X + Math.Sign(water.X - x) * 3, Y: water.Y + Math.Sign(water.Y - y) * 3);
        _navalRally = _map.NearestInRegion(MovementClass.Naval, region, out3.X, out3.Y, 6) ?? water;
        foreach (var s in _shipyards)
        {
            if (s.RallyPoint != _navalRally)
                Order(new SetRallyPointCommand(Player, s.Id, _navalRally.Value.X, _navalRally.Value.Y));
        }
    }

    private void NavalProduction()
    {
        if (_shipyards.Count == 0 || !Allowed(AiFeatures.BuildShips) || AtMilitaryLimit())
            return;
        var queued = _shipyards.Sum(s => s.ProductionQueue.Count);
        var target = NavyTarget + (EnemyShipsAround ? 2 : 0);
        if (_navy.Count + queued >= target || queued >= _shipyards.Count || (_navalRegion == 0 && !EnemyShipsAround))
            return;
        var budget = _money - _reserve;
        var design = Catalog.Naval.Where(d => Meets(d.Stats) && FeatureAllows(d) && World.ProductionCost(Player, d.Stats) <= budget)
            .OrderByDescending(d => Value(d, budget)).ThenBy(d => d.Blueprint, StringComparer.Ordinal).FirstOrDefault();
        if (design == null)
            return;
        var yard = _shipyards.OrderBy(s => s.ProductionQueue.Count).ThenBy(s => s.Id).First();
        if (!Order(new ProduceCommand(Player, yard.Id, design.Blueprint)))
            return;
        Counters.UnitsQueued++;
        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s queues ship {design.Blueprint} ({_navy.Count} afloat)");
    }

    private void NavalOperations()
    {
        if (_navy.Count == 0)
            return;
        var region = _navalRegion != 0 ? _navalRegion
            : _navy.Select(u => _map.Region(MovementClass.Naval, u.Position.Cell.X, u.Position.Cell.Y)).FirstOrDefault(r => r != 0);
        if (region == 0)
            return;
        var reach = ShipReach;

        // Defence: enemies on or by the water near home or the shipyard.
        if (CanDefend)
        {
            var threats = _enemyArmy.Where(e => !e.IsAirborne &&
                                               (Distance(e, _home) <= Profile.DefenceRadius + 12 || _shipyards.Any(y => Distance(e, y.Position.Cell) <= 12)) &&
                                               _map.CanReach(MovementClass.Naval, region, [e.Position.Cell], reach))
                .ToList();
            if (threats.Count > 0)
            {
                NavalEngage(Focus(threats, _home), region);
                _navalTargetId = 0;
                return;
            }
        }

        if (!CanAttack || !NavalStrikes)
            return;

        if (_navalTargetId != 0)
        {
            var target = World.Find(_navalTargetId);
            if (Strength(_navy) < _navalStrikeStrength * Profile.WaveRetreat)
            {
                Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s navy falls back ({_navy.Count} ships left)");
                _navalTargetId = 0;
                _navalCooldownUntil = World.Tick + 90 * SimWorld.TicksPerSecond;
                if (_navalRally is { } home)
                    Order(new MoveCommand(Player, _navy.Select(u => u.Id).ToList(), home.X, home.Y));
                return;
            }

            if (target is { IsAlive: true } && IsOpponent(target.Owner) && (target.IsStructure || Perceives(target)))
            {
                NavalEngage(target, region);
                return;
            }

            // Target down: the next one nearby, or back to the anchorage.
            _navalTargetId = NextNavalTarget(region, Centroid(_navy), Strength(_navy))?.Id ?? 0;
            if (_navalTargetId != 0)
            {
                NavalEngage(World.Find(_navalTargetId)!, region);
                return;
            }
        }

        var ready = _navy.Where(u => u.Hp * 2 >= u.Stats.MaxHp).ToList();
        if (World.Tick >= _navalCooldownUntil && ready.Count >= NavalGroup && NextNavalTarget(region, Centroid(ready), Strength(ready)) is { } next)
        {
            _navalTargetId = next.Id;
            _navalStrikeStrength = Strength(_navy);
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s navy ({_navy.Count} ships) strikes {next.TypeId.Split('#')[0].Trim()} at {next.Position.Cell}");
            NavalEngage(next, region);
            return;
        }

        // Idle ships wait at the anchorage.
        if (_navalRally is { } rally)
        {
            var idle = _navy.Where(u => u.Order == UnitOrder.Idle && Distance(u, rally) > 4).Select(u => u.Id).ToList();
            if (idle.Count > 0)
                Order(new MoveCommand(Player, idle, rally.X, rally.Y));
        }
    }

    /// <summary>
    /// Enemy ships first, then the enemy building at the water's edge nearest to the navy (its economy before the rest),
    /// leaving out targets whose towers and seen troops nearby outgun the navy (they only sink ships).
    /// </summary>
    private Unit? NextNavalTarget(int region, (int X, int Y) from, double strength)
    {
        var reach = ShipReach;
        var ship = _enemyArmy.Where(e => e.Stats.Movement is MovementClass.Naval or MovementClass.Hover && World.Nav.IsWater(e.Position.Cell.X, e.Position.Cell.Y) &&
                                         _map.CanReach(MovementClass.Naval, region, [e.Position.Cell], reach))
            .OrderBy(e => AiMap.DistanceSquared(e.Position.Cell, from)).ThenBy(e => e.Id).FirstOrDefault();
        if (ship != null)
            return ship;
        var towers = _enemyStructures.Where(e => e.Weapons.Count > 0 && !e.UnderConstruction).ToList();
        return _enemyStructures.Where(e => e.IsAlive && _map.CanReach(MovementClass.Naval, region, Cells(e), reach) &&
                                           Strength(towers.Where(t => AiMap.Distance(t.Position.Cell, e.Position.Cell) <= 9)
                                               .Concat(_enemyArmy.Where(a => !a.IsAirborne && AiMap.Distance(a.Position.Cell, e.Position.Cell) <= 9))) * 1.3 < strength)
            .OrderBy(e => AiMap.DistanceSquared(e.Position.Cell, from) + (IsEconomic(e) ? 0 : 400)).ThenBy(e => e.Id).FirstOrDefault();
    }

    /// <summary>
    /// Ships in reach of the target fire on it together; the rest attack-move to the water nearest to it (fighting what
    /// they meet). Ships already heading there are left alone (no re-planning every decision).
    /// </summary>
    private void NavalEngage(Unit target, int region)
    {
        var (tx, ty) = target.Position.Cell;
        var spot = _map.NearestInRegion(MovementClass.Naval, region, tx, ty, ShipReach + 2) ?? (tx, ty);
        var focus = new List<int>();
        var approach = new List<int>();
        foreach (var u in _navy)
        {
            if (u.IsDisabled)
                continue;
            var reach = World.MaxRangeOf(u).FloorToInt() + 2;
            if (AiMap.DistanceSquared(u.Position.Cell, (tx, ty)) <= reach * reach)
            {
                if (u.AttackOrderTargetId != target.Id || u.Order == UnitOrder.Idle)
                    focus.Add(u.Id);
            }
            else if (u.Order == UnitOrder.Idle || (u.Order == UnitOrder.Move && (!u.AttackMoving || _shipGoals.GetValueOrDefault(u.Id) != spot)) ||
                     (u.Order == UnitOrder.Attack && u.AttackOrderTargetId != target.Id && World.Find(u.AttackOrderTargetId) is not { IsAlive: true }))
                approach.Add(u.Id);
        }

        if (focus.Count > 0)
            Order(new AttackCommand(Player, focus, target.Id));
        if (approach.Count > 0 && Order(new AttackMoveCommand(Player, approach, spot.X, spot.Y)))
        {
            foreach (var id in approach)
                _shipGoals[id] = spot;
        }
    }

    /// <summary>Where each ship was last sent by an attack-move (so it is not re-ordered there every decision).</summary>
    private readonly Dictionary<int, (int X, int Y)> _shipGoals = [];
}
