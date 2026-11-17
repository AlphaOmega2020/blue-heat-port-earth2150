using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// Production: keeps every factory's queue short and busy: builders and harvesters first while below target (a raided
/// economy is rebuilt before the army), then armed designs up to the script's platoons (<see cref="AiPlatoons.GroundLimit"/>): legal designer combinations from the
/// <see cref="FactionCatalog"/> that the research done allows (so designs upgrade as research completes), rated against
/// the enemy's seen weapons, anti-air when the enemy flies, hover/air when ground units cannot reach any enemy.
/// </summary>
public sealed partial class AiPlayer
{
    private void ThinkProduction()
    {
        if (_factories.Count == 0)
            return;

        if (_rallyKnown)
        {
            foreach (var factory in _factories)
            {
                if (factory.RallyPoint != _rally)
                    Order(new SetRallyPointCommand(Player, factory.Id, _rally.X, _rally.Y));
            }
        }

        int queuedBuilders = 0, queuedHarvesters = 0;
        foreach (var factory in _factories)
        {
            foreach (var blueprint in factory.ProductionQueue)
            {
                var stats = Catalog.Stats(blueprint);
                if (stats.CanBuild)
                    queuedBuilders++;
                else if (stats.Harvest != null)
                    queuedHarvesters++;
            }
        }

        var harvesterTarget = HarvesterTarget();
        var builder = Catalog.Builder is { } b && Meets(Catalog.Stats(b)) ? b : null;
        var harvester = Catalog.Harvesters.FirstOrDefault(h => Meets(Catalog.Stats(h)));
        // Economy first: with fewer than half the harvesters wanted (raided, say), no new army until one is affordable. ED: nor
        // while a mine has no transporter of its own: it stands there earning nothing.
        var neededHarvesters = Math.Max(Math.Max(1, harvesterTarget / 2), Math.Min(harvesterTarget, WorkingMines().Count()));
        if (harvester != null && CanBuildHarvesters && _harvesters.Count + queuedHarvesters < neededHarvesters)
        {
            var cost = Catalog.Stats(harvester).Cost;
            _reserve = Math.Max(_reserve, cost);
            // Broke: an unpaid army unit at the head of a queue would wait for money forever; drop it for the harvester.
            if (_money < cost && _factories.Where(f => f.ProductionQueue.Count > 0 && !f.ProductionPaid && Catalog.Stats(f.ProductionQueue[0]).Weapons.Count > 0)
                    .OrderBy(f => f.Id).FirstOrDefault() is { } stuck)
                Order(new CancelProductionCommand(Player, stuck.Id, 0));
        }
        // Saving for an ore site, refinery or power plant: unpaid army units at the head of a queue would take each
        // credit as it comes in, so one of them is dropped per decision until the building is affordable.
        if (_criticalReserve && _money < _reserve &&
            _factories.Where(f => f.ProductionQueue.Count > 0 && !f.ProductionPaid && Catalog.Stats(f.ProductionQueue[0]).Weapons.Count > 0)
                .OrderBy(f => f.Id).FirstOrDefault() is { } waiting)
            Order(new CancelProductionCommand(Player, waiting.Id, 0));
        var budget = _money - _reserve;

        foreach (var factory in _factories.OrderBy(f => f.ProductionQueue.Count).ThenBy(f => f.Id))
        {
            var queued = factory.ProductionQueue.Count;
            while (queued < Profile.QueuePerFactory && _commandsLeft > 0)
            {
                string? blueprint = null;
                var builders = _builders.Count + queuedBuilders;
                var harvesters = _harvesters.Count + queuedHarvesters;
                if (builder != null && builders == 0 && CanBuildBuilders)
                {
                    blueprint = builder;
                    queuedBuilders++;
                }
                else if (harvester != null && harvesters < harvesterTarget && _money >= Catalog.Stats(harvester).Cost && CanBuildHarvesters)
                {
                    blueprint = harvester;
                    queuedHarvesters++;
                }
                else if (builder != null && builders < Profile.Builders && _money >= Catalog.Stats(builder).Cost + _reserve && CanBuildBuilders)
                {
                    blueprint = builder;
                    queuedBuilders++;
                }
                else if (NextSupportUnit(budget) is { } support) // repair/supply hook (AiPlayer.Support.cs)
                {
                    blueprint = support;
                    budget -= Catalog.Stats(support).Cost;
                }
                else if (!AtMilitaryLimit() && ChooseDesign(budget) is { } design)
                {
                    blueprint = design.Blueprint;
                    budget -= design.Cost;
                }

                if (blueprint == null || !Order(new ProduceCommand(Player, factory.Id, blueprint)))
                    break;
                Counters.UnitsQueued++;
                queued++;
            }
        }
    }

    /// <summary>ED's finished mines that still have ore around them.</summary>
    private IEnumerable<Unit> WorkingMines() =>
        _structures.Where(s => KindOf(s) == AiBuildingKind.Mine && !s.UnderConstruction &&
                               _map.OreAround(s.Position.Cell.X, s.Position.Cell.Y, SimWorld.MineRadius) >= MinSiteOre);

    /// <summary>ED: transporters per working mine; UCS: harvesters per refinery (plus one) while ore is reachable.</summary>
    private int HarvesterTarget()
    {
        if (Catalog.Harvesters.Count == 0)
            return 0;
        int target;
        if (Catalog.OfKind(AiBuildingKind.Mine).Any())
        {
            target = WorkingMines().Sum(TransportersFor);
        }
        else
        {
            var refineries = _structures.Count(s => KindOf(s) == AiBuildingKind.Refinery && !s.UnderConstruction);
            var ore = _map.Clusters.Any(c => c.Ore > 0 && _map.CanReach(MovementClass.Ground, _homeRegion, c.Cells, 2));
            target = refineries == 0 || !ore ? 0 : refineries * Profile.HarvestersPerSource + 1;
        }

        return Math.Min(target, Profile.MaxHarvesters);
    }

    private bool MovementAllowed(AiUnitDesign design) => design.Movement switch
    {
        MovementClass.Naval => false,
        MovementClass.Ground => _groundCanReachEnemy,
        _ => true,
    };

    /// <summary>
    /// Picks an armed design within the budget. The price cap grows with the money available ("stronger designs as
    /// money allows"); among the affordable ones the best value per credit wins, with some variety.
    /// </summary>
    private AiUnitDesign? ChooseDesign(int budget)
    {
        var available = Catalog.Combat.Where(d => Meets(d.Stats) && MovementAllowed(d) && FeatureAllows(d)).ToList();
        // Ground units cannot reach what is left of the enemy and no hover/air design is researched yet: a home guard
        // of ground units, then the credits go to research (ThinkResearch aims at a design that gets there) instead of
        // an ever larger army that can only wait at home.
        if (available.Count == 0 && _army.Count < Math.Max(Profile.MaxWaveSize / 2, 6))
            available = Catalog.Combat.Where(d => Meets(d.Stats) && d.Movement != MovementClass.Naval && FeatureAllows(d)).ToList();
        if (available.Count == 0)
            return null;

        // The script's platoons bound the army, as in the original: no ground units once every tank platoon is full,
        // no aircraft once every helicopter platoon is (units in the queues count).
        if (_platoons is { } platoons)
        {
            var (ground, flying) = ArmyAndQueued();
            if (ground >= platoons.GroundLimit)
                available = available.Where(d => d.Movement == MovementClass.Air).ToList();
            if (flying >= platoons.AirLimit)
                available = available.Where(d => d.Movement != MovementClass.Air).ToList();
            if (available.Count == 0)
                return null;
        }

        // Aircraft up to 30 % of the army, or the helicopter platoons' share of all platoons when the script gives them
        // more (Expert: 30 of 60 places).
        var air = _army.Count(u => u.Stats.Movement == MovementClass.Air);
        var (airShare, airOf) = (3, 10);
        if (_platoons is { } shares && shares.AirLimit * 10 > (shares.GroundLimit + shares.AirLimit) * 3)
            (airShare, airOf) = (shares.AirLimit, shares.GroundLimit + shares.AirLimit);
        if (_army.Count >= 4 && air * airOf >= _army.Count * airShare && available.Any(d => d.Movement != MovementClass.Air))
            available = available.Where(d => d.Movement != MovementClass.Air).ToList();

        // Lasers only heat (buildings take 5000-30000 heat): keep at least 40% of the army able to destroy buildings.
        if (_army.Count >= 4 && available.Any(d => !d.HeatOnly) &&
            _army.Count(u => u.Weapons.Count > 0 && u.Weapons.All(w => w.Stats.Effect == Simulation.Units.WeaponEffect.Heat)) * 10 > _army.Count * 6)
            available = available.Where(d => !d.HeatOnly).ToList();

        if (_enemyHasAir && available.Any(d => d.AntiAir))
        {
            _antiAirBlueprints ??= new HashSet<string>(Catalog.Combat.Where(d => d.AntiAir).Select(d => d.Blueprint), StringComparer.OrdinalIgnoreCase);
            var antiAir = _army.Count(u => _antiAirBlueprints.Contains(u.TypeId));
            if (antiAir * 10 < Math.Max(_army.Count, 1) * 3)
                available = available.Where(d => d.AntiAir).ToList();
        }

        var cheapest = available.Min(d => d.Cost);
        var cap = Math.Max(cheapest, budget / 2);
        var pool = available.Where(d => d.Cost <= cap && d.Cost <= budget).OrderByDescending(d => Value(d, budget)).ThenBy(d => d.Blueprint, StringComparer.Ordinal).Take(3).ToList();
        if (pool.Count == 0)
            return null;

        var total = pool.Sum(d => Value(d, budget));
        var roll = _random.NextDouble() * total;
        foreach (var design in pool)
        {
            roll -= Value(design, budget);
            if (roll <= 0)
                return design;
        }

        return pool[0];
    }

    private HashSet<string>? _antiAirBlueprints;

    private int _armyCountTick = -1;
    private (int Ground, int Air) _armyCount;

    /// <summary>
    /// Armed land units (ground, hover) and aircraft, alive or in a factory queue; counted once per decision (orders
    /// given now reach the queues only with the next simulation step anyway).
    /// </summary>
    private (int Ground, int Air) ArmyAndQueued()
    {
        if (_armyCountTick == World.Tick)
            return _armyCount;
        _armyCountTick = World.Tick;
        var air = _army.Count(u => u.Stats.Movement == MovementClass.Air);
        var ground = _army.Count - air;
        foreach (var factory in _factories)
        {
            foreach (var blueprint in factory.ProductionQueue)
            {
                var stats = Catalog.Stats(blueprint);
                if (stats.Weapons.Count == 0 || stats.Harvest != null || stats.CanBuild || stats.Movement == MovementClass.Naval)
                    continue;
                if (stats.Movement == MovementClass.Air)
                    air++;
                else
                    ground++;
            }
        }

        return _armyCount = (ground, air);
    }

    /// <summary>Credits above which factory time, not money, limits the army.</summary>
    private const int RichBudget = 8000;

    /// <summary>
    /// How much a design is worth building now: fighting value per credit normally; once rich, fighting value per
    /// tick of factory time (so the factories turn the money into the strongest army they can). With
    /// <see cref="AiProfile.CounterComposition"/> the fighting value is rated against what the enemy was seen with:
    /// armour counts only against physical weapons and shields only against the rest, physical damage is cut by the
    /// enemy's average armour, and anti-air counts extra while the enemy flies.
    /// </summary>
    private double Value(AiUnitDesign design, int budget)
    {
        var (power, perCredit) = Rating(design);
        return budget >= RichBudget ? power / Math.Max(design.Stats.BuildTicks, 1) : perCredit;
    }

    private readonly Dictionary<AiUnitDesign, (double Power, double PerCredit)> _ratings = new(ReferenceEqualityComparer.Instance);
    private (int Physical, int Armour, bool Air, int Research) _ratingKey = (-1, -1, false, -1);

    /// <summary>Fighting value and value per credit (price with the shield production fits), cached until the enemy mix or our research changes.</summary>
    private (double Power, double PerCredit) Rating(AiUnitDesign design)
    {
        var key = Profile.CounterComposition
            ? ((int)(_enemyPhysicalShare * 5), (int)(_enemyArmour / 10), _enemyHasAir, World.Player(Player).Research.Completed.Count)
            : (0, 0, false, World.Player(Player).Research.Completed.Count);
        if (key != _ratingKey)
        {
            _ratings.Clear();
            _ratingKey = key;
        }

        if (_ratings.TryGetValue(design, out var cached))
            return cached;
        var power = Profile.CounterComposition ? CounterPower(design) : design.Power;
        var cost = Math.Max(World.ProductionCost(Player, design.Stats), 1);
        return _ratings[design] = (power, power / FactionCatalog.CostWeight(cost));
    }

    private double CounterPower(AiUnitDesign design)
    {
        var stats = design.Stats;
        var physical = _enemyPhysicalShare;
        var hp = stats.MaxHp * 100.0 / Math.Max(100 - stats.Armor * physical, 1);
        hp += (World.BestShield(Player, stats)?.Max ?? 0) * (1 - physical) * 1.5;
        double dps = 0;
        foreach (var w in stats.Weapons)
        {
            var shots = w.ReloadDelay > 0 ? Math.Max(w.MagazineSize, 1) : 1;
            var cycle = w.ReloadDelay > 0 ? (shots - 1) * w.ShootDelay + Math.Max(w.ShootDelay, w.ReloadDelay) : Math.Max(w.ShootDelay, 1);
            var damage = w.Damage * Math.Max(w.Projectiles, 1) * (w.Energy ? 1.0 : (100 - _enemyArmour) / 100.0) * (w.AreaRadius > Simulation.Math.Fix.Zero ? 1.3 : 1.0);
            if (_enemyHasAir && w.CanTargetAir)
                damage *= 1.3;
            dps += damage * shots * SimWorld.TicksPerSecond / Math.Max(cycle, 1);
        }

        return dps * hp;
    }
}
