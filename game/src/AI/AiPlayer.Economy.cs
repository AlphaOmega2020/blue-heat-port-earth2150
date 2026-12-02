using Earth2150.Simulation;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// Economy: keeps harvesters busy and decides which building to place next (power, ore sites on explored fields that
/// no ally works and no known enemy base sits next to, refineries, factories, research centres, towers and wall lines
/// on the approach). Sells a spare building when broke and short of power or income.
/// </summary>
public sealed partial class AiPlayer
{
    private enum BuildResult
    {
        Built,
        /// <summary>Not affordable now; credits are reserved and lower priorities wait.</summary>
        NoMoney,
        /// <summary>No idle builder, no valid site, locked by research or out of commands: try the next want.</summary>
        Skipped,
    }

    /// <summary>Credits held back for the most urgent building (production only spends above it).</summary>
    private int _reserve;

    /// <summary>
    /// The reserve is for the economy (ore site, refinery, power): unpaid army units waiting at the head of the queues
    /// would take every credit as it comes in, so they are dropped until it is built (see ThinkProduction).
    /// </summary>
    private bool _criticalReserve;

    /// <summary>Ore clusters where no site was found recently (cluster id → retry tick).</summary>
    private readonly Dictionary<int, int> _clusterCooldown = [];

    /// <summary>
    /// Movement class that must reach a building site: builders walk (ground); self-assembling buildings (LC) only
    /// need to be reachable by the faction's hover units.
    /// </summary>
    private MovementClass SiteMovement => Catalog.SelfAssembling ? MovementClass.Hover : MovementClass.Ground;

    private int SiteRegion => Catalog.SelfAssembling ? _homeHoverRegion : _homeRegion;

    private void ThinkEconomy()
    {
        KeepHarvesting();
        SellDrySites();
        SellWhenBroke();
        KeepPowered(); // buildings no power network reaches (AiPlayer.Power.cs)
        PlanBuildings();
        AssistConstruction();
    }

    private int _lastSellTick = int.MinValue / 2;

    /// <summary>
    /// Mined-out mines and mining refineries (no ore left in reach, nothing waiting to be collected) are sold: half
    /// their price back and their power freed; transporters move on to the mines that still produce.
    /// </summary>
    private void SellDrySites()
    {
        if (_commandsLeft <= 0 || World.Tick % (10 * SimWorld.TicksPerSecond) >= Profile.ThinkInterval || !CanBuildEconomy)
            return;
        var dry = _structures.Where(s => IsOreSite(s) && !s.UnderConstruction && s.Containers == 0 &&
                                         _map.OreAround(s.Position.Cell.X, s.Position.Cell.Y, SimWorld.MineRadius) == 0)
            .OrderBy(s => s.Id).FirstOrDefault();
        if (dry == null || !Order(new SellCommand(Player, dry.Id)))
            return;
        Counters.BuildingsSold++;
        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s sells mined-out {dry.TypeId.Split('#')[0].Trim()} at {dry.Position.Cell}");
    }

    /// <summary>
    /// Broke and short of power (everything runs slow and no power plant is affordable), or broke without any income:
    /// sell the least useful building for cash: a second research centre, then an idle research centre, then an idle
    /// factory beyond the first, then a tower far from the action. Never the last factory or economy buildings.
    /// </summary>
    private void SellWhenBroke()
    {
        if (World.Tick - _lastSellTick < 60 * SimWorld.TicksPerSecond || _commandsLeft <= 0 || !CanBuildBase || Minutes < 3)
            return;
        var (produced, needed, _, _) = ProjectedPower();
        var power = Option(AiBuildingKind.Power);
        var unpowered = produced < needed && _money < (power?.Cost ?? 500);
        var harvesterCost = Catalog.Harvesters.Count > 0 ? Catalog.Stats(Catalog.Harvesters[0]).Cost : 0;
        // (Only while there is ore to gather: a mined-out map is no reason to sell.)
        var noIncome = Catalog.Harvesters.Count > 0 && _harvesters.Count == 0 && _money < Math.Max(harvesterCost, 500) && HarvesterTarget() > 0 &&
                       !_factories.Any(f => f.ProductionQueue.Any(bp => Catalog.Stats(bp).Harvest != null));
        // Mines / mining refineries ran dry and the next one is not affordable while a free field is known.
        var siteKind = Catalog.OfKind(AiBuildingKind.Mine).Any() ? AiBuildingKind.Mine
            : Catalog.OfKind(AiBuildingKind.MiningRefinery).Any() ? AiBuildingKind.MiningRefinery : (AiBuildingKind?)null;
        if (siteKind is { } kind && Option(kind) is { } site && ActiveOreSites() == 0 && _money < site.Cost && CandidateClusters(CoveredOre()).Any())
            noIncome = true;
        if (!unpowered && !noIncome)
            return;
        var researching = World.Player(Player).Research.Queue.Count > 0;
        var finished = _structures.Where(s => !s.UnderConstruction).ToList();
        var centres = finished.Where(s => KindOf(s) == AiBuildingKind.ResearchCenter).OrderBy(s => s.Id).ToList();
        var factories = finished.Where(s => KindOf(s) == AiBuildingKind.Factory).OrderBy(s => s.Id).ToList();
        var sell = centres.Count > 1 ? centres[^1]
            : centres.Count == 1 && !researching ? centres[0]
            : factories.Count > 1 ? factories.Skip(1).Where(f => f.ProductionQueue.Count == 0).OrderBy(f => f.Id).LastOrDefault()
            : null;
        sell ??= finished.Where(s => KindOf(s) == AiBuildingKind.Tower && Distance(s, _home) > Profile.DefenceRadius && s.Stats.Structure!.PowerNeeded > 0)
            .OrderBy(s => s.Id).FirstOrDefault();
        if (sell == null || !Order(new SellCommand(Player, sell.Id)))
            return;
        _lastSellTick = World.Tick;
        Counters.BuildingsSold++;
        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s sells {sell.TypeId.Split('#')[0].Trim()} ({(unpowered ? "no power" : "no income")}, {_money} cr)");
    }

    /// <summary>
    /// Idle builders resume abandoned sites (builder lost) first, then help the site with the most work left.
    /// </summary>
    private void AssistConstruction()
    {
        if (Catalog.SelfAssembling || _commandsLeft <= 0)
            return;
        var idle = IdleBuilders().ToList();
        if (idle.Count == 0)
            return;
        var sites = _structures.Where(s => s.UnderConstruction).ToList();
        if (sites.Count == 0)
            return;
        var site = sites.Where(s => _stalled.Contains(s.Id)).OrderBy(s => s.Id).FirstOrDefault()
                   ?? sites.OrderBy(s => s.BuildProgress.Raw - (long)s.Stats.BuildTicks * Simulation.Math.Fix.OneRaw).ThenBy(s => s.Id).First();
        var builder = idle.OrderBy(b => AiMap.DistanceSquared(b.Position.Cell, site.Position.Cell)).ThenBy(b => b.Id).First();
        if (!Order(new AssistBuildCommand(Player, [builder.Id], site.Id)))
            return;
        _builderBusyUntil[builder.Id] = World.Tick + 5;
        _stalled.Remove(site.Id);
        _siteProgress[site.Id] = (site.BuildProgress.Raw, World.Tick);
    }

    /// <summary>Harvesters stopped by a move/stop order or parked at the rally point go back to work.</summary>
    private void KeepHarvesting()
    {
        if (!CanControlHarvesters)
            return;
        var lazy = _harvesters.Where(h => !h.AutoHarvest || (h.Order == UnitOrder.Move && h.Harvest == HarvestState.Idle)).Select(h => h.Id).ToList();
        if (lazy.Count > 0)
            Order(new HarvestCommand(Player, lazy));
    }

    private void PlanBuildings()
    {
        if (_commandsLeft <= 0)
            return;
        var (produced, needed, daily, solar) = ProjectedPower();
        var hasMines = Catalog.OfKind(AiBuildingKind.Mine).Any();
        var hasMiningRefineries = Catalog.OfKind(AiBuildingKind.MiningRefinery).Any();
        var activeOreSites = ActiveOreSites();
        var refineries = CountKind(AiBuildingKind.Refinery);
        var factories = CountKind(AiBuildingKind.Factory);
        var research = CountKind(AiBuildingKind.ResearchCenter);
        var towers = CountKind(AiBuildingKind.Tower);
        var minutes = Minutes;
        var concurrent = Catalog.SelfAssembling ? 1 + Math.Min((int)Difficulty, (int)AiDifficulty.Hard) : int.MaxValue;

        // The script's feature bits decide which groups may be built (no directives: all).
        var economy = CanBuildEconomy;
        var baseBuildings = CanBuildBase;
        var power = CanBuildPower;
        var factoriesAllowed = CanBuildFactories;
        var wants = new List<Func<BuildResult>>();
        // With the clock stopped, the solar cells give what the frozen daylight lets them (a dawn's half), not their nominal power.
        var supply = SolarPlanning.SupplyToPlanWith(produced, daily, World.DayLengthTicks);
        if (supply < needed + 50 && power)
            wants.Add(BuildPower);
        // Solar power gives none at night (Simulation.SimWorld.SolarDaylight): a base on it needs batteries for the night
        // (right after the power itself: without them everything stops at dusk) and enough cells that a day's sun also
        // fills them (below, after the first factory; AiPlayer.Power.cs). With the clock stopped there is no day to average
        // and by a frozen night no solar power helps: BuildPower orders none (SolarPlanning.GivesPower).
        if (power && Catalog.Battery != null && daily < produced && CountKind(AiBuildingKind.Battery) < BatteriesWanted(needed, produced, solar))
            wants.Add(BuildBattery);
        if (hasMines && activeOreSites == 0 && economy)
            wants.Add(() => BuildOreSite(AiBuildingKind.Mine));
        if (hasMiningRefineries && activeOreSites == 0 && economy)
            wants.Add(() => BuildOreSite(AiBuildingKind.MiningRefinery));
        if (!hasMiningRefineries && refineries == 0 && economy)
            wants.Add(BuildRefinery);
        // The worked fields run low: open the next one now, before the army (credits are saved for it and unpaid army
        // units leave the queues), and for ED its refinery right after, so the income never stops. No free field known
        // yet (fog of war): the scout goes out now to find one.
        if (economy && (activeOreSites > 0 || (!hasMines && !hasMiningRefineries && refineries > 0)) && OreRunningLow())
        {
            if (World.Tick - _lookingForOreTick >= 10 * SimWorld.TicksPerSecond)
            {
                _lookingForOreTick = World.Tick;
                _lookingForOre = !CandidateClusters(CoveredOre()).Any();
            }

            if (World.Tick - _lastScoutTick >= 90 * SimWorld.TicksPerSecond && _lookingForOre)
                _nextScoutTick = Math.Min(_nextScoutTick, World.Tick);
            if (hasMines)
                wants.Add(() => BuildOreSite(AiBuildingKind.Mine));
            else if (hasMiningRefineries)
                wants.Add(() => BuildOreSite(AiBuildingKind.MiningRefinery));
            else
                wants.Add(() => BuildOutpostRefinery(expand: true));
        }
        else if (World.Tick - _lookingForOreTick >= 10 * SimWorld.TicksPerSecond)
        {
            // No site at all and no field known (fog of war): the scouts look for one near home first (checked every
            // 10 seconds: the candidate search weighs the defence at every field).
            _lookingForOreTick = World.Tick;
            _lookingForOre = economy && activeOreSites == 0 && (hasMines || hasMiningRefineries) && !Profile.KnowsMap && !CandidateClusters(CoveredOre()).Any();
        }

        if (hasMines && economy && MineWithoutRefinery() != null)
            wants.Add(() => BuildOutpostRefinery());
        if (factories == 0 && factoriesAllowed)
            wants.Add(() => BuildNearHome(AiBuildingKind.Factory));
        if (power && SolarPlanning.WantsDailyPower(produced, daily, needed, World.DayLengthTicks) && Catalog.Battery != null)
            wants.Add(BuildPower);
        if (supply >= needed + 50 && supply < needed + 50 + Profile.PowerMargin && power)
            wants.Add(BuildPower);
        if (research < Profile.MaxResearchCenters && minutes >= Profile.ResearchStartMinutes && factories > 0 && _money >= 2500 + 4000 * research &&
            CanBuildResearchCentres && CanResearch)
            wants.Add(() => BuildNearHome(AiBuildingKind.ResearchCenter));

        // A mine gives one container in 218 ticks at the most, so ED's income grows with mines alone: it opens them twice as fast.
        var desiredSites = Math.Min(Profile.MaxOreSites, 1 + (hasMines ? 2 : 1) * minutes / Math.Max(Profile.ExpandMinutes, 1));
        if (activeOreSites > 0 && activeOreSites < desiredSites && economy)
        {
            if (hasMines)
                wants.Add(() => BuildOreSite(AiBuildingKind.Mine, anotherMine: true));
            else if (hasMiningRefineries)
                wants.Add(() => BuildOreSite(AiBuildingKind.MiningRefinery));
        }

        if (!hasMiningRefineries && refineries > 0 && economy)
            wants.Add(() => BuildOutpostRefinery());
        // More factories only while the money and the income can keep them busy.
        var incomeSources = hasMines || hasMiningRefineries ? activeOreSites : _harvesters.Count / 2;
        var factoryCost = Option(AiBuildingKind.Factory)?.Cost ?? int.MaxValue / 4;
        if (factories < Math.Min(Profile.MaxFactories, 2 + incomeSources + _money / Math.Max(Profile.FactoryMoneyStep, 1)) && minutes >= 1 && _money >= 2 * factoryCost + 2000 && factoriesAllowed)
            wants.Add(() => BuildNearHome(AiBuildingKind.Factory));
        if (towers < Profile.MaxTowers + _money / 10000 && minutes >= 3 && _money >= Profile.TowerMoneyThreshold && CanBuildTowers)
            wants.Add(BuildTower);
        if (_wallLines < Profile.MaxWallLines && minutes >= 6 && _money >= Profile.TowerMoneyThreshold && factories > 0 && towers > 0 && CanBuildTowers)
            wants.Add(BuildWall);
        SupportBuildWants(wants, factories, baseBuildings && CanBuildSupplyCentre); // repair/supply hook (AiPlayer.Support.cs)
        NavalBuildWants(wants, factories, baseBuildings); // shipyard and coastal towers (AiPlayer.Naval.cs)

        foreach (var want in wants)
        {
            if (_commandsLeft <= 0 || Building >= concurrent)
                break;
            if (want() == BuildResult.NoMoney)
                break;
        }
    }

    /// <summary>
    /// Power balance including buildings under construction and add-ons just ordered (add-ons count only on their plant,
    /// Simulation.SimWorld.AddOns).
    /// </summary>
    private (int Produced, int Needed, int Daily, int Solar) ProjectedPower()
    {
        int produced = 0, needed = 0, daily = 0, solar = 0;
        foreach (var s in _structures)
        {
            var structure = s.Stats.Structure!;
            // An LC add-on on its way down joins its plant on touchdown (Simulation.SimWorld.LcDelivery).
            var master = s.AddOnOf != 0 ? s.AddOnOf : World.DeliveryOf(s.Id)?.Parent ?? 0;
            if (!structure.IsAddOn || (master != 0 && World.Find(master) is { IsAlive: true }))
                Produce(structure, ref produced, ref daily, ref solar);
            needed += structure.PowerNeeded;
        }

        // An LC add-on just ordered shows in the delivery queue or on its way down at once (counted below and above).
        foreach (var (master, power, _) in _pendingAddOns)
        {
            if (World.PendingAddOns(master) != 0)
                continue;
            if (World.Find(master)?.Stats.Structure?.AddOn is { } addOn &&
                Catalog.Stats(Earth2150.World.RulesAdapter.BuildingBlueprint(addOn, [])).Structure is { } cell)
                Produce(cell, ref produced, ref daily, ref solar); // a solar cell or a reactor
            else
                produced += power;
        }

        foreach (var order in World.Player(Player).Deliveries)
        {
            if (order.Parent != 0 && Catalog.Stats(order.Blueprint).Structure is { } cell) // LC add-ons waiting in the queue
                Produce(cell, ref produced, ref daily, ref solar);
        }

        foreach (var p in _pending)
        {
            if (Catalog.Stats(p.Blueprint).Structure is not { } stats)
                continue;
            Produce(stats, ref produced, ref daily, ref solar);
            needed += stats.PowerNeeded;
        }

        return (produced, needed, daily, solar);
    }

    /// <summary>
    /// Adds a building's power: <paramref name="produced"/> by full day, <paramref name="daily"/> over a whole day (solar:
    /// <see cref="SolarPlanning.ExpectedShare"/>: the day's average, or the daylight now with the clock stopped),
    /// <paramref name="solar"/> the part of <paramref name="produced"/> that is solar (nominal).
    /// </summary>
    private void Produce(StructureStats structure, ref int produced, ref int daily, ref int solar)
    {
        produced += structure.PowerProduced;
        daily += structure.Solar ? SolarPlanning.ExpectedShare(structure.PowerProduced, World.DayLengthTicks, World.SolarDaylight) : structure.PowerProduced;
        if (structure.Solar)
            solar += structure.PowerProduced;
    }

    private BuildResult Result(bool built, AiBuildingOption option) =>
        built ? BuildResult.Built : _money < option.Cost && Meets(option.Stats) ? BuildResult.NoMoney : BuildResult.Skipped;

    /// <summary>The available option of a kind with the best value (power per credit, else cheapest).</summary>
    private AiBuildingOption? Option(AiBuildingKind kind)
    {
        var options = Catalog.OfKind(kind).Where(o => Meets(o.Stats) && BuildingPermitted(o.Name));
        return kind switch
        {
            AiBuildingKind.Power => options.OrderByDescending(o => (double)o.FullPower / Math.Max(o.FullCost, 1)).ThenBy(o => o.Cost).FirstOrDefault(),
            AiBuildingKind.Refinery => options.OrderBy(o => o.BuildingType == "Refinery" ? 0 : 1).ThenBy(o => o.Cost).FirstOrDefault(),
            AiBuildingKind.Tower => options.OrderByDescending(o => FactionCatalog.Dps(o.Stats) * o.Stats.MaxHp / FactionCatalog.CostWeight(Math.Max(o.Cost, 1))).FirstOrDefault(),
            _ => options.OrderBy(o => o.Cost).FirstOrDefault(),
        };
    }

    /// <summary>A point a few cells from home away from the enemy (power plants, research), or towards it.</summary>
    private (int X, int Y) HomeOffset(int cells)
    {
        if (NearestEnemyStructure(_home) is not { } enemy)
            return _home;
        var (ex, ey) = enemy.Position.Cell;
        double dx = ex - _home.X, dy = ey - _home.Y;
        var length = Math.Max(Math.Sqrt(dx * dx + dy * dy), 1);
        return (_home.X + (int)Math.Round(dx / length * cells), _home.Y + (int)Math.Round(dy / length * cells));
    }

    /// <summary>
    /// Whether a building of <paramref name="stats"/> gives power from now on: solar power gives none by a frozen night (the
    /// clock stopped at night, <see cref="SolarPlanning.GivesPower"/>), and building more of it would only spend the money.
    /// </summary>
    private bool GivesPower(UnitStats stats) =>
        SolarPlanning.GivesPower(stats.Structure is { Solar: true }, World.DayLengthTicks, World.SolarDaylight);

    private BuildResult BuildPower()
    {
        // A free slot on a plant first: a solar cell (100 CR for 100) or a reactor (500 CR for 200) is cheaper power than
        // a new plant, and an LC solar power plant gives none without cells.
        if (AddPowerAddOn() is { } added)
            return added;
        if (Option(AiBuildingKind.Power) is not { } option || !GivesPower(option.Stats))
            return BuildResult.Skipped;
        // Where it joins the base's power network (AiPlayer.Power.cs), else near home as before.
        var (x, y, filter) = PlantSite();
        if (filter != null && TryBuild(option, (x, y), 12, cellFilter: filter))
            return BuildResult.Built;
        return Result(TryBuild(option, HomeOffset(-4), 16), option);
    }

    /// <summary>Add-ons ordered and not seen yet: (master id, power, tick ordered).</summary>
    private readonly List<(int Master, int Power, int Tick)> _pendingAddOns = [];

    /// <summary>
    /// Orders the next power add-on (solar cell, reactor) for a finished plant with room, one at a time per plant, on the
    /// free site touching the plant or its add-ons nearest to home. Null when no plant has room or no site fits.
    /// </summary>
    private BuildResult? AddPowerAddOn()
    {
        _pendingAddOns.RemoveAll(p => World.Tick > p.Tick + 3); // applied (the add-on shows as a site) or rejected
        if (!CanBuildPower || _commandsLeft <= 0)
            return null;
        foreach (var plant in _structures.Where(s => !s.UnderConstruction && s.Stats.Structure is { AddOn: not null } && World.AddOnRoom(s) > 0).OrderBy(s => s.Id))
        {
            var type = plant.Stats.Structure!.AddOn!;
            var blueprint = Earth2150.World.RulesAdapter.BuildingBlueprint(type, []);
            var stats = Catalog.Stats(blueprint);
            // One at a time per plant: none being built, ordered just now, or (LC) waiting in the queue or on its way down.
            if (stats.Structure is not { PowerProduced: > 0 } addOn || World.AddOnsOf(plant).Any(a => a.UnderConstruction) ||
                _pendingAddOns.Any(p => p.Master == plant.Id) || World.PendingAddOns(plant.Id) > 0 || !GivesPower(stats))
                continue;
            if (_money < stats.Cost)
            {
                _reserve = Math.Max(_reserve, stats.Cost);
                _criticalReserve = true;
                return BuildResult.NoMoney;
            }

            if (AddOnSite(plant, blueprint, stats) is not { } site)
                continue;
            if (!Order(new AddOnCommand(Player, plant.Id, site.X, site.Y, Catalog.SimHeading(BuildingHeading))))
                return null;
            _pendingAddOns.Add((plant.Id, addOn.PowerProduced, World.Tick));
            WatchDelivery(blueprint, (site.X, site.Y), null, plant.Id); // AiPlayer.Placement.cs
            foreach (var c in site.Cells)
                _reserved.Add(c);
            _money -= stats.Cost;
            Counters.BuildingsPlaced++;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s adds {type} to {plant.TypeId.Split('#')[0].Trim()} at ({site.X},{site.Y}), {_money} cr left");
            return BuildResult.Built;
        }

        return null;
    }

    /// <summary>The free add-on site of <paramref name="plant"/> nearest to home (rings around the plant, the simulation's rule).</summary>
    private (int X, int Y, IReadOnlyList<(int X, int Y)> Cells)? AddOnSite(Unit plant, string blueprint, UnitStats stats)
    {
        var (px, py) = plant.Position.Cell;
        var heading = Catalog.SimHeading(BuildingHeading);
        (int X, int Y, IReadOnlyList<(int X, int Y)> Cells)? best = null;
        var bestDistance = long.MaxValue;
        for (var r = 1; r <= 7; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                        continue;
                    int x = px + dx, y = py + dy;
                    var cells = Catalog.Footprint(blueprint, x, y, BuildingHeading);
                    if (cells.Any(c => _reserved.Contains(c) || _unitCells.Contains(c) || World.Resources[c.X, c.Y] > 0) ||
                        World.AddOnSiteProblem(plant, stats, cells, heading, (x, y)) != null)
                        continue;
                    var distance = AiMap.DistanceSquared((x, y), _home);
                    if (distance < bestDistance)
                    {
                        best = (x, y, cells);
                        bestDistance = distance;
                    }
                }
            }

            if (best != null)
                return best;
        }

        return null;
    }

    private BuildResult BuildNearHome(AiBuildingKind kind)
    {
        if (Option(kind) is not { } option)
            return BuildResult.Skipped;
        return Result(TryBuild(option, kind == AiBuildingKind.Factory ? HomeOffset(3) : HomeOffset(-2), 18), option);
    }

    // ---------------------------------------------------------------- ore

    private bool IsOreSite(Unit s) => KindOf(s) is AiBuildingKind.Mine or AiBuildingKind.MiningRefinery;

    /// <summary>Ore units a site needs left around it to count as working (a nearly mined-out field calls for the next one).</summary>
    private const int MinSiteOre = 150;

    /// <summary>Our mines / mining refineries (finished or being built) that still have ore around them.</summary>
    private int ActiveOreSites() =>
        _structures.Count(s => IsOreSite(s) && _map.OreAround(s.Position.Cell.X, s.Position.Cell.Y, SimWorld.MineRadius) >= MinSiteOre) +
        _pending.Count(p => p.Kind is AiBuildingKind.Mine or AiBuildingKind.MiningRefinery);

    private int _lookingForOreTick = int.MinValue / 2;

    /// <summary>(tick, ore left in the worked fields) every 20 seconds over the last three minutes.</summary>
    private readonly List<(int Tick, int Ore)> _oreSamples = [];

    /// <summary>
    /// Ore left in the fields we work: around our mines / mining refineries (and sites under way), or for harvesters
    /// that dig (UCS) in the fields within reach of our refineries. Each cell counts once.
    /// </summary>
    private int WorkingOre()
    {
        if (Catalog.OfKind(AiBuildingKind.Mine).Any() || Catalog.OfKind(AiBuildingKind.MiningRefinery).Any())
            return CoveredOre().Sum(c => World.Nav.InBounds(c.X, c.Y) ? World.Resources[c.X, c.Y] : 0);
        var refineries = _structures.Where(s => KindOf(s) == AiBuildingKind.Refinery).Select(s => s.Position.Cell)
            .Concat(_pending.Where(p => p.Kind == AiBuildingKind.Refinery).Select(p => p.Anchor)).ToList();
        return _map.Clusters.Where(c => refineries.Any(r => AiMap.Distance(c.Center, r) <= 14)).Sum(c => c.Ore);
    }

    /// <summary>
    /// Whether the worked fields will run dry within <see cref="AiProfile.ExpandLeadMinutes"/> at the rate they went
    /// down over the last three minutes (or hold less than 600 ore units, about 7500 credits).
    /// </summary>
    private bool OreRunningLow()
    {
        if (Profile.ExpandLeadMinutes <= 0)
            return false;
        var ore = WorkingOre();
        if (_oreSamples.Count == 0 || World.Tick - _oreSamples[^1].Tick >= 20 * SimWorld.TicksPerSecond)
        {
            _oreSamples.Add((World.Tick, ore));
            _oreSamples.RemoveAll(s => World.Tick - s.Tick > 180 * SimWorld.TicksPerSecond);
        }

        if (ore < 600)
            return true;
        var oldest = _oreSamples[0];
        var minutes = (World.Tick - oldest.Tick) / (60.0 * SimWorld.TicksPerSecond);
        if (minutes < 1)
            return false;
        var perMinute = (oldest.Ore - ore) / minutes; // new fields raise the sum: then no rate (no alarm) for a while
        return perMinute > 0 && ore / perMinute < Profile.ExpandLeadMinutes;
    }

    /// <summary>ED: a working mine more than 18 cells from every refinery (built or under way), or null.</summary>
    private (int X, int Y)? MineWithoutRefinery()
    {
        // (A refinery with a sluice, taken from UCS, is no use to a transporter.)
        var refineries = _structures.Where(s => KindOf(s) == AiBuildingKind.Refinery && s.Stats.Structure is { Sluice: false }).Select(s => s.Position.Cell)
            .Concat(_pending.Where(p => p.Kind == AiBuildingKind.Refinery).Select(p => p.Anchor)).ToList();
        return _structures.Where(s => KindOf(s) == AiBuildingKind.Mine && _map.OreAround(s.Position.Cell.X, s.Position.Cell.Y, SimWorld.MineRadius) >= MinSiteOre)
            .Select(s => ((int X, int Y)?)s.Position.Cell)
            .FirstOrDefault(m => refineries.All(r => AiMap.Distance(r, m!.Value) > 18));
    }

    /// <summary>Cells already mined by one of our sites (or one under way).</summary>
    private HashSet<(int X, int Y)> CoveredOre()
    {
        var covered = new HashSet<(int X, int Y)>();
        var anchors = _structures.Where(IsOreSite).Select(s => s.Position.Cell)
            .Concat(_pending.Where(p => p.Kind is AiBuildingKind.Mine or AiBuildingKind.MiningRefinery).Select(p => p.Anchor));
        foreach (var a in anchors)
            AddExpanded(covered, [a], SimWorld.MineRadius);
        return covered;
    }

    private int UncoveredOre(int x, int y, HashSet<(int X, int Y)> covered)
    {
        var total = 0;
        for (var dy = -SimWorld.MineRadius; dy <= SimWorld.MineRadius; dy++)
        {
            for (var dx = -SimWorld.MineRadius; dx <= SimWorld.MineRadius; dx++)
            {
                if (!covered.Contains((x + dx, y + dy)))
                    total += World.Resources[x + dx, y + dy];
            }
        }

        return total;
    }

    /// <summary>Ore fields this player knows of: explored ones (fog of war), or all with <see cref="AiProfile.KnowsMap"/>.</summary>
    private bool KnowsOre(OreCluster cluster) => Profile.KnowsMap || World.IsExplored(Player, cluster.Center.X, cluster.Center.Y);

    /// <summary>An ally works this field already (its buildings stand next to it): leave it to them.</summary>
    private bool AllyOre(OreCluster cluster) =>
        _allyStructures.Any(s => AiMap.Distance(s.Position.Cell, cluster.Center) <= 10 && s.Stats.Structure!.Role is StructureRole.Mine or StructureRole.MiningRefinery or StructureRole.Refinery);

    /// <summary>
    /// A field we should not build on: an enemy building stands right at it, or the known defence around it (towers and
    /// armies within 12 cells) is more than a third of our army's strength.
    /// </summary>
    private bool ContestedBy(OreCluster cluster)
    {
        if (_enemyStructures.Any(e => AiMap.Distance(e.Position.Cell, cluster.Center) <= 6))
            return true;
        var owners = _enemyStructures.Where(e => AiMap.Distance(e.Position.Cell, cluster.Center) <= 12).Select(e => e.Owner).Distinct().ToList();
        if (owners.Count == 0)
            return false;
        var defence = owners.Sum(o => RememberedStrength(o, cluster.Center, 12, 12));
        return defence > Strength(_army) / 3;
    }

    /// <summary>Ore clusters we know, can reach and safely use, nearest (and richest) first.</summary>
    private IEnumerable<OreCluster> CandidateClusters(HashSet<(int X, int Y)> covered) =>
        SafeClusters(_map.Clusters.Where(c => UncoveredKnownOre(c, covered) >= 400));

    /// <summary>
    /// ED: worked fields whose ore all lies in reach of our mines but that hold enough for another mine. Apart from
    /// <see cref="CandidateClusters"/>, which means new ground: scouting and selling ask about that, and another mine on an old
    /// field finds no new ore.
    /// </summary>
    private IEnumerable<OreCluster> FieldsForAnotherMine(HashSet<(int X, int Y)> covered) =>
        SafeClusters(_map.Clusters.Where(c => UncoveredKnownOre(c, covered) < 400 && RoomForAnotherMine(c)));

    private IEnumerable<OreCluster> SafeClusters(IEnumerable<OreCluster> clusters) =>
        clusters
            .Where(c => KnowsOre(c) && !AllyOre(c) && KnownOre(c) >= 400)
            .Where(c => _map.CanReach(SiteMovement, SiteRegion, c.Cells, 2))
            .Where(c => !ContestedBy(c) && (AiMap.Distance(c.Center, _home) <= 12 || !IsDangerous(c.Center)))
            .OrderBy(c => AiMap.Distance(c.Center, _home) - KnownOre(c) / 1500)
            .ThenBy(c => c.Id);

    /// <summary>
    /// Ore of a field that our sites do not cover yet: counted cell by cell while the field is in sight (or with
    /// <see cref="AiProfile.KnowsMap"/>), else the amount last seen (fields we work are in sight of our buildings).
    /// </summary>
    private int UncoveredKnownOre(OreCluster c, HashSet<(int X, int Y)> covered) =>
        Profile.KnowsMap || World.IsCellVisible(Player, c.Center.X, c.Center.Y)
            ? c.Cells.Sum(cell => covered.Contains(cell) ? 0 : World.Resources[cell.X, cell.Y])
            : KnownOre(c);

    /// <summary>
    /// How far from a field's centre another mine looks for a site: the ground at the centre is taken by then, and a mine
    /// reaches ore three cells away, so it can stand beyond the field's edge.
    /// </summary>
    private const int AnotherMineSearch = 11;

    /// <summary>A longer haul than this gets a refinery of its own (<see cref="MineWithoutRefinery"/>): what a mine without one reckons with.</summary>
    private const int LongestHaul = 18;

    /// <summary>ED: the field holds enough ore for one mine more than those that reach it (Simulation MinePlanning).</summary>
    private bool RoomForAnotherMine(OreCluster cluster)
    {
        if (!Catalog.OfKind(AiBuildingKind.Mine).Any())
            return false;
        var anchors = _structures.Where(s => KindOf(s) == AiBuildingKind.Mine).Select(s => s.Position.Cell)
            .Concat(_pending.Where(p => p.Kind == AiBuildingKind.Mine).Select(p => p.Anchor));
        return MinePlanning.FieldHoldsAnotherMine(KnownOre(cluster), MinePlanning.MinesOn(cluster.Cells, anchors), World.OreTakenPerContainer);
    }

    /// <summary>
    /// ED: the transporters a mine can use (Simulation MinePlanning), for the design production would build and the nearest
    /// refinery a transporter from this mine can unload at: no sluice, on the same ground. At most
    /// <see cref="AiProfile.HarvestersPerSource"/>.
    /// </summary>
    private int TransportersFor(Unit mine)
    {
        var design = Catalog.Harvesters.FirstOrDefault(d => Meets(Catalog.Stats(d)));
        if (design == null || mine.Stats.Structure is not { } s || Catalog.Stats(design) is not { Harvest: { } h } stats)
            return Profile.HarvestersPerSource;
        var region = LoadingRegion(mine);
        var haul = LongestHaul;
        foreach (var refinery in _structures)
        {
            if (KindOf(refinery) == AiBuildingKind.Refinery && !refinery.UnderConstruction && refinery.Stats.Structure is { Sluice: false } && LoadingRegion(refinery) == region)
                haul = Math.Min(haul, AiMap.Distance(refinery.Position.Cell, mine.Position.Cell));
        }

        // A mine's next container starts at the hand-over: the grabber's run down and two ticks (it reports done, then takes it).
        return MinePlanning.Transporters(haul, stats.Speed, h.TicksPerContainer, s.TicksPerContainer + s.CraneTicks + h.GrabDownTicks + 2, Profile.HarvestersPerSource);
    }

    /// <summary>
    /// Mine (ED) or mining refinery (LC) on the richest uncovered spot of the best cluster; with <paramref name="anotherMine"/>
    /// ED's mine may share the ore of a rich field when no new ground is left.
    /// </summary>
    private BuildResult BuildOreSite(AiBuildingKind kind, bool anotherMine = false)
    {
        if (Option(kind) is not { } option)
            return BuildResult.Skipped;
        var covered = CoveredOre();
        var clusters = anotherMine ? CandidateClusters(covered).Concat(FieldsForAnotherMine(covered)) : CandidateClusters(covered);
        foreach (var cluster in clusters.Where(c => _clusterCooldown.GetValueOrDefault(c.Id) <= World.Tick).Take(3))
        {
            if (_money < option.Cost)
            {
                _reserve = Math.Max(_reserve, option.Cost);
                _criticalReserve = true;
                return BuildResult.NoMoney;
            }

            var share = anotherMine && RoomForAnotherMine(cluster);
            if (TryBuild(option, cluster.Center, share ? AnotherMineSearch : 6, (x, y) =>
                {
                    var ore = UncoveredOre(x, y, covered);
                    var distance = 40 * AiMap.Distance((x, y), _home) / 10.0;
                    if (ore >= 300)
                        return ore - distance;
                    // A second mine on a worked field: new ground first, then the ore it shares.
                    var around = share ? _map.OreAround(x, y, SimWorld.MineRadius) : 0;
                    return around < 300 ? double.MinValue / 2 : around / 4.0 - distance;
                }))
                return BuildResult.Built;
            if (_commandsLeft <= 0 || (!Catalog.SelfAssembling && !IdleBuilders().Any()) || _powerBlockedTick == World.Tick)
                return BuildResult.Skipped; // (waiting for power to reach the field, AiPlayer.Power.cs)
            // No room left on this field (or it is mined out around every free spot): look elsewhere for a while.
            _clusterCooldown[cluster.Id] = World.Tick + 90 * SimWorld.TicksPerSecond;
        }

        return BuildResult.Skipped;
    }

    /// <summary>First refinery: next to the nearest mine, else next to the nearest ore (UCS harvesters dig anywhere).</summary>
    private BuildResult BuildRefinery()
    {
        if (Option(AiBuildingKind.Refinery) is not { } option)
            return BuildResult.Skipped;
        var mine = _structures.Where(IsOreSite).OrderBy(s => Distance(s, _home)).FirstOrDefault();
        var target = mine?.Position.Cell ?? CandidateClusters(CoveredOre()).FirstOrDefault()?.Center ?? _home;
        return Result(TryBuild(option, Toward(target, _home, 5), 10), option);
    }

    /// <summary>
    /// Extra refineries where the haul is long: ED next to a mine far from every refinery, UCS next to ore fields
    /// the harvesters work far away from home.
    /// </summary>
    private BuildResult BuildOutpostRefinery(bool expand = false)
    {
        if (Option(AiBuildingKind.Refinery) is not { } option)
            return BuildResult.Skipped;
        var refineries = _structures.Where(s => KindOf(s) == AiBuildingKind.Refinery).Select(s => s.Position.Cell)
            .Concat(_pending.Where(p => p.Kind == AiBuildingKind.Refinery).Select(p => p.Anchor)).ToList();
        // Refineries next to mined-out fields do not count against the limit.
        var working = refineries.Count(r => _map.Clusters.Any(c => c.Ore >= 400 && AiMap.Distance(c.Center, r) <= 18));
        if (working >= Profile.MaxOreSites)
            return BuildResult.Skipped;

        (int X, int Y)? target = null;
        if (Catalog.OfKind(AiBuildingKind.Mine).Any())
        {
            // ED: next to a working mine that has no refinery near it (transporters would haul across the map).
            target = MineWithoutRefinery();
        }
        else
        {
            // UCS: harvesters dig the nearest ore; once the fields near our refineries run low, follow the ore.
            var nearOre = refineries.Any(r => _map.Clusters.Any(c => c.Ore >= 800 && AiMap.Distance(c.Center, r) <= 14));
            var desired = Math.Min(Profile.MaxOreSites, 1 + Minutes / Math.Max(Profile.ExpandMinutes * 2, 1));
            if (expand || !nearOre || working < desired)
            {
                target = _map.Clusters
                    .Where(c => KnowsOre(c) && KnownOre(c) >= 1000 && !AllyOre(c) && refineries.All(r => AiMap.Distance(c.Center, r) > 14))
                    .Where(c => _map.CanReach(MovementClass.Ground, _homeRegion, c.Cells, 2))
                    .Where(c => !ContestedBy(c))
                    .OrderBy(c => AiMap.Distance(c.Center, _home)).ThenBy(c => c.Id)
                    .Select(c => ((int X, int Y)?)c.Center).FirstOrDefault();
            }
        }

        if (target is not { } t)
            return BuildResult.Skipped;
        return Result(TryBuild(option, Toward(t, _home, 4), 9), option);
    }

    private static (int X, int Y) Toward((int X, int Y) from, (int X, int Y) to, int cells)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1)
            return from;
        var step = Math.Min(cells, length);
        return (from.X + (int)Math.Round(dx / length * step), from.Y + (int)Math.Round(dy / length * step));
    }

    // ---------------------------------------------------------------- defence

    /// <summary>
    /// Tower on the way to the nearest enemy: about 9-14 cells from home along the ground path, off the path itself
    /// so our own units keep their lane.
    /// </summary>
    private BuildResult BuildTower()
    {
        if (Option(AiBuildingKind.Tower) is not { } option)
            return BuildResult.Skipped;
        if (NearestEnemyStructure(_home) == null)
            return BuildResult.Skipped;
        var path = _approach;
        var towers = CountKind(AiBuildingKind.Tower);
        (int X, int Y) anchor;
        var lane = new HashSet<(int X, int Y)>();
        if (path.Count >= 12)
        {
            anchor = path[Math.Min(path.Count - 1, 8 + 2 * (towers % 4))];
            AddExpanded(lane, path.Take(30).ToList(), 1);
        }
        else
            anchor = HomeOffset(8);

        return Result(TryBuild(option, anchor, 5, cellFilter: (x, y) => !lane.Contains((x, y))), option);
    }

    private int _wallLines;
    private int _lastWallTry = int.MinValue / 2;

    /// <summary>
    /// Builder works (Normal/Hard, ED/UCS): a wall across the narrowest point of the main approach, 8 to 18 cells out
    /// along the ground path towards the nearest known enemy base, where passable ground is at most 13 cells wide
    /// between cliffs or water. A 3-cell gap stays open on the path itself as the gate for our own units (the original
    /// has no gate pieces), so the wall funnels attackers into our towers' fire without cutting the base off.
    /// LC laser fences are not used.
    /// </summary>
    private BuildResult BuildWall()
    {
        if (Catalog.SelfAssembling || Catalog.Builder == null || World.Tick - _lastWallTry < 60 * SimWorld.TicksPerSecond)
            return BuildResult.Skipped;
        _lastWallTry = World.Tick;
        if (Catalog.Stats(Catalog.Builder).Builder?.Wall is not { } blueprint)
        {
            _wallLines = Profile.MaxWallLines; // this faction's builders have no wall
            return BuildResult.Skipped;
        }

        var builder = IdleBuilders().OrderBy(b => b.Id).FirstOrDefault();
        var path = _approach;
        if (builder == null || path.Count < 30)
            return BuildResult.Skipped;

        var nav = World.Nav;
        // Passable cells from the path cell along a direction, up to 7 (8 = open ground: no chokepoint on that side).
        int Walk((int X, int Y) from, int dx, int dy)
        {
            var n = 0;
            while (n < 8 && nav.IsPassable(from.X + dx * (n + 1), from.Y + dy * (n + 1), MovementClass.Ground))
                n++;
            return n;
        }

        (int Index, int Plus, int Minus, int Px, int Py)? best = null;
        for (var i = 8 + _wallLines * 4; i <= Math.Min(18 + _wallLines * 4, path.Count - 3); i++)
        {
            var c = path[i];
            int dx = Math.Sign(path[i + 2].X - path[i - 2].X), dy = Math.Sign(path[i + 2].Y - path[i - 2].Y);
            int px = -dy, py = dx;
            if (px == 0 && py == 0)
                continue;
            int plus = Walk(c, px, py), minus = Walk(c, -px, -py);
            if (plus >= 8 || minus >= 8 || plus < 2 || minus < 2)
                continue;
            if (best == null || plus + minus < best.Value.Plus + best.Value.Minus)
                best = (i, plus, minus, px, py);
        }

        if (best is not { } b)
        {
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s no chokepoint to wall on the approach");
            return BuildResult.Skipped;
        }

        var center = path[b.Index];
        var parts = new List<((int X, int Y) From, (int X, int Y) To)>();
        if (b.Plus >= 2)
            parts.Add(((center.X + b.Px * 2, center.Y + b.Py * 2), (center.X + b.Px * b.Plus, center.Y + b.Py * b.Plus)));
        if (b.Minus >= 2)
            parts.Add(((center.X - b.Px * 2, center.Y - b.Py * 2), (center.X - b.Px * b.Minus, center.Y - b.Py * b.Minus)));
        var cost = 0;
        foreach (var (from, to) in parts)
        {
            var plan = World.PlanWall(Player, from, to, blueprint);
            if (!plan.CanBuild || plan.Pieces.Any(p => p.Valid && (_keepClear.Contains((p.X, p.Y)) || _reserved.Contains((p.X, p.Y)) || World.Resources[p.X, p.Y] > 0)))
                return BuildResult.Skipped;
            cost += plan.Cost;
        }

        if (_money - cost < Profile.ProductionReserve)
            return BuildResult.NoMoney;
        var queue = false;
        foreach (var (from, to) in parts)
        {
            if (!Order(new BuildWallCommand(Player, [builder.Id], from, to, Queue: queue)))
                return BuildResult.Skipped;
            queue = true;
        }

        _builderBusyUntil[builder.Id] = World.Tick + 5;
        _money -= cost;
        _wallLines++;
        Counters.WallsOrdered++;
        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s walls the approach at {center} ({b.Plus + b.Minus + 1} cells wide, {cost} cr)");
        return BuildResult.Built;
    }

    private Unit? NearestEnemyStructure((int X, int Y) from, int? owner = null)
    {
        Unit? best = null;
        var bestDistance = int.MaxValue;
        foreach (var e in _enemyStructures)
        {
            if (owner != null && e.Owner != owner)
                continue;
            var d = AiMap.DistanceSquared(e.Position.Cell, from);
            if (d < bestDistance)
            {
                best = e;
                bestDistance = d;
            }
        }

        return best;
    }
}
