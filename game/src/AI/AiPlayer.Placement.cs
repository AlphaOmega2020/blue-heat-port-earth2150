using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>Building placement: valid footprints near an anchor that keep lanes free and never cut the base apart.</summary>
public sealed partial class AiPlayer
{
    /// <summary>
    /// A build order sent but not yet seen in the world (commands apply on the next tick). <paramref name="GivenUp"/>: a site
    /// still planned after <see cref="PlanTimeoutTicks"/>, whose builders were told to stop (counted as failed then); it stays
    /// until no builder heads for it any more, as a builder that could not obey (jammed) keeps its plan and the reserve.
    /// </summary>
    private sealed record PendingSite(string Blueprint, (int X, int Y) Anchor, AiBuildingKind Kind, int Tick, IReadOnlyList<(int X, int Y)> Cells,
        bool GivenUp = false);

    private readonly List<PendingSite> _pending = [];
    private readonly Dictionary<(int X, int Y), int> _blacklist = [];
    /// <summary>Construction sites whose progress stopped (builder lost); idle builders resume them (AssistBuildCommand).</summary>
    private readonly HashSet<int> _stalled = [];
    private readonly Dictionary<int, (long Progress, int Tick)> _siteProgress = [];
    /// <summary>Builder id → tick until which it counts as busy (it is walking to a site the world does not show yet).</summary>
    private readonly Dictionary<int, int> _builderBusyUntil = [];

    private const int StallTicks = 15 * SimWorld.TicksPerSecond;

    /// <summary>
    /// How long a building may stay planned (a builder on its way, no scaffold up) before it is given up [port]: a builder that
    /// never reaches its cell beside the site (cut off, stuck, waiting for money for good) would keep the site's cells and its
    /// price reserved for ever.
    /// </summary>
    private const int PlanTimeoutTicks = 120 * SimWorld.TicksPerSecond;

    /// <summary>Building kind and anchor where no site was found recently → tick until which it is not searched again.</summary>
    private readonly Dictionary<(AiBuildingKind Kind, (int X, int Y) Anchor), int> _noSiteUntil = [];

    private void UpdatePendingSites()
    {
        if (World.Tick % (60 * SimWorld.TicksPerSecond) < Profile.ThinkInterval)
        {
            foreach (var key in _noSiteUntil.Where(e => e.Value <= World.Tick).Select(e => e.Key).ToList())
                _noSiteUntil.Remove(key);
        }

        // A human player's assistant places no buildings: the plans of that player's builders are the player's own, and adopting
        // them would let the 120 s give-up stop the player's build. Its pending list stays empty (nothing else adds to it
        // without a build order of its own), so the loop below does nothing for it.
        if (!Assistant)
            AdoptPlans();
        for (var i = 0; i < _pending.Count; i++)
        {
            var site = _pending[i];
            if (StructureStands(site))
            {
                _pending.RemoveAt(i--);
                continue;
            }

            // Given up already: gone once no builder heads for it any more (nothing is counted again); a builder that did not
            // obey the Stop (jammed units take no order) is told again every 5 s, its cells and price stay reserved meanwhile.
            if (site.GivenUp)
            {
                if (!World.IsBuildPlanned(Player, site.Blueprint, site.Anchor))
                {
                    _pending.RemoveAt(i--);
                    continue;
                }

                if (World.Tick - site.Tick > 5 * SimWorld.TicksPerSecond && GiveUpPlan(site))
                    _pending[i] = site with { Tick = World.Tick };
                foreach (var c in site.Cells)
                    _reserved.Add(c);
                AddExpanded(_keepClear, site.Cells, 2);
                continue;
            }

            // An LC building waits in the delivery queue until it starts (Simulation.SimWorld.LcDelivery): pending meanwhile.
            // Gone from the queue without a building, it was refused at the start: UpdateDeliveries decides on it.
            if (World.Tick > site.Tick + 3 && !InDeliveryQueue(site) && Catalog.Stats(site.Blueprint).Structure?.DeliveredBy != null)
            {
                _pending.RemoveAt(i--);
                continue;
            }

            // A builder still on its way: the site goes up when it gets there (Simulation.SimWorld.PlannedSites).
            if (World.Tick > site.Tick + 3 && !InDeliveryQueue(site) && !World.IsBuildPlanned(Player, site.Blueprint, site.Anchor))
            {
                // Rejected (blocked site, missing research, credits spent elsewhere): avoid this spot for a while.
                _blacklist[site.Anchor] = World.Tick + 60 * SimWorld.TicksPerSecond;
                Counters.PlacementFailures++;
                Log?.Invoke($"P{Player} build {site.Blueprint} at {site.Anchor} was rejected");
                _pending.RemoveAt(i--);
            }
            else if (World.Tick - site.Tick > PlanTimeoutTicks && World.IsBuildPlanned(Player, site.Blueprint, site.Anchor) && GiveUpPlan(site))
            {
                // Still only planned after PlanTimeoutTicks: its builders are told to stop (their plan ends with it), and the spot
                // is avoided for a while like a rejected one. Without command budget left it stays pending and is tried next think.
                // The site stays pending (GivenUp) until the plans are gone: a jammed builder ignores the Stop (see above).
                _blacklist[site.Anchor] = World.Tick + 60 * SimWorld.TicksPerSecond;
                Counters.PlacementFailures++;
                Log?.Invoke($"P{Player} build {site.Blueprint} at {site.Anchor} was given up (no scaffold after {PlanTimeoutTicks / SimWorld.TicksPerSecond} s)");
                _pending[i] = site with { GivenUp = true, Tick = World.Tick };
                foreach (var c in site.Cells)
                    _reserved.Add(c);
                AddExpanded(_keepClear, site.Cells, 2);
            }
            else
            {
                foreach (var c in site.Cells)
                    _reserved.Add(c);
                AddExpanded(_keepClear, site.Cells, 2);
            }
        }
    }

    /// <summary>
    /// Takes the building plans of our builders that no pending site stands for into the pending list: a loaded game's computer
    /// player is created anew and knows nothing of builders already on their way, whose buildings would not be counted
    /// (<see cref="CountKind"/>), whose cells not reserved and whose give-up timeout (<see cref="PlanTimeoutTicks"/>, counted
    /// from now) never applied. Allocates only for a plan that is adopted.
    /// </summary>
    private void AdoptPlans()
    {
        var units = World.Units;
        for (var i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (unit.Owner != Player || SimWorld.LivePlanOf(unit) is not { } plan || IsPending(plan.Blueprint, (plan.X, plan.Y)) ||
                KindOf(plan.Stats) is not { } kind)
                continue;
            _pending.Add(new PendingSite(plan.Blueprint, (plan.X, plan.Y), kind, World.Tick, plan.Footprint));
        }
    }

    /// <summary>Whether one of our structures of the pending building's type stands at its anchor (no allocation: runs per site per think).</summary>
    private bool StructureStands(PendingSite site)
    {
        for (var i = 0; i < _structures.Count; i++)
        {
            var s = _structures[i];
            // On the surface only, as build orders are (SimWorld.BuildingFor): a building of the type below the anchor is not the one.
            if (s.Layer == SimWorld.SurfaceLayer && s.Position.Cell == site.Anchor && string.Equals(s.TypeId, site.Blueprint, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private bool IsPending(string blueprint, (int X, int Y) anchor)
    {
        for (var i = 0; i < _pending.Count; i++)
        {
            if (_pending[i].Anchor == anchor && string.Equals(_pending[i].Blueprint, blueprint, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Stops our builders that still head for the pending building (their plan matches it). False when the order could not be given
    /// (no command budget left).
    /// </summary>
    private bool GiveUpPlan(PendingSite site)
    {
        List<int>? builders = null;
        var units = World.Units;
        for (var i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (unit.Owner == Player && SimWorld.LivePlanOf(unit) is { } plan && plan.X == site.Anchor.X && plan.Y == site.Anchor.Y &&
                string.Equals(plan.Blueprint, site.Blueprint, StringComparison.OrdinalIgnoreCase))
                (builders ??= []).Add(unit.Id);
        }

        return builders == null || Order(new StopCommand(Player, builders));
    }

    /// <summary>Whether a build order waits in our delivery queue (an LC building not started yet).</summary>
    private bool InDeliveryQueue(PendingSite site) => InDeliveryQueue(site.Blueprint, site.Anchor);

    /// <summary>Two blueprints of the same building type (an add-on's type may come with or without its weapon part).</summary>
    private static bool SameType(string a, string b) =>
        string.Equals(a.Split('#')[0].Trim(), b.Split('#')[0].Trim(), StringComparison.OrdinalIgnoreCase);

    private bool InDeliveryQueue(string blueprint, (int X, int Y) anchor)
    {
        foreach (var order in World.Player(Player).Deliveries)
        {
            if (order.X == anchor.X && order.Y == anchor.Y && SameType(order.Blueprint, blueprint))
                return true;
        }

        return false;
    }

    // ------------------------------------------------------------------ LC deliveries

    /// <summary>
    /// An LC order of ours not down yet (Simulation.SimWorld.LcDelivery): waiting in the queue, then coming down as
    /// <see cref="BuildingId"/>. <see cref="Site"/> for a building, <see cref="Master"/> for an add-on.
    /// </summary>
    private sealed class DeliveryWatch(string blueprint, (int X, int Y) anchor, PendingSite? site, int master, int tick)
    {
        public string Blueprint { get; } = blueprint;
        public (int X, int Y) Anchor { get; } = anchor;
        public PendingSite? Site { get; } = site;
        public int Master { get; } = master;
        public int Tick { get; set; } = tick;
        public int BuildingId { get; set; }
    }

    private readonly List<DeliveryWatch> _deliveries = [];

    /// <summary>Follows an LC building or add-on just ordered until it is down (see <see cref="UpdateDeliveries"/>).</summary>
    private void WatchDelivery(string blueprint, (int X, int Y) anchor, PendingSite? site, int master)
    {
        if (Catalog.Stats(blueprint).Structure?.DeliveredBy == null || Watching(blueprint, anchor, null))
            return; // one watch per cell and type: a second would order it again twice
        _deliveries.Add(new DeliveryWatch(blueprint, anchor, site, master, World.Tick));
    }

    private bool Watching(string blueprint, (int X, int Y) anchor, DeliveryWatch? except)
    {
        foreach (var watch in _deliveries)
        {
            if (watch != except && watch.Anchor == anchor && SameType(watch.Blueprint, blueprint))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Our LC orders on their way. One refused at the start (gone from the queue without a building) or broken off on the
    /// way down (the building lost or falling) is ordered again on the same cell with a chance of 13 in 17, as the
    /// original's computer player does (Earth2150.exe 0x555B30 / 0x555100 → 0x4CC8E0 → 0x585140: a random number below 17,
    /// up to 12 orders again, an add-on from its master); otherwise the site is forgotten (0x5856A0). The original never
    /// does it for fence posts, which the computer players here do not build.
    /// </summary>
    private void UpdateDeliveries()
    {
        for (var i = 0; i < _deliveries.Count; i++)
        {
            var watch = _deliveries[i];
            bool lost;
            if (watch.BuildingId == 0)
            {
                if (InDeliveryQueue(watch.Blueprint, watch.Anchor))
                    continue;
                // Started: its building hangs over the cell or is down already (one falling from an earlier try is not it).
                if (_structures.FirstOrDefault(s => s.Position.Cell == watch.Anchor && SameType(s.TypeId, watch.Blueprint) &&
                                                    !(s.InDelivery && World.DeliveryOf(s.Id) is { Falling: true })) is { } started)
                    watch.BuildingId = started.Id;
                else if (World.Tick <= watch.Tick + 3)
                    continue; // the order is not applied yet
            }

            if (watch.BuildingId != 0)
            {
                var building = World.Find(watch.BuildingId);
                if (building is { IsAlive: true, InDelivery: false })
                {
                    _deliveries.RemoveAt(i--); // down
                    continue;
                }

                lost = building is not { IsAlive: true } || World.DeliveryOf(building.Id) is { Falling: true };
                if (!lost)
                    continue;
            }

            if (Watching(watch.Blueprint, watch.Anchor, watch) || !OrderAgain(watch))
            {
                Counters.PlacementFailures++;
                Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s gives up {watch.Blueprint} at {watch.Anchor}");
                _deliveries.RemoveAt(i--);
            }
        }
    }

    private bool OrderAgain(DeliveryWatch watch)
    {
        if (_random.Next(17) > 12)
            return false;
        var heading = Catalog.SimHeading(BuildingHeading);
        if (watch.Master != 0)
        {
            if (World.Find(watch.Master) is not { IsAlive: true } || !Order(new AddOnCommand(Player, watch.Master, watch.Anchor.X, watch.Anchor.Y, heading)))
                return false;
        }
        else if (!Order(new BuildCommand(Player, [], watch.Blueprint, watch.Anchor.X, watch.Anchor.Y, heading)))
        {
            return false;
        }

        if (watch.Site != null)
        {
            _pending.Add(watch.Site with { Tick = World.Tick });
            foreach (var c in watch.Site.Cells)
                _reserved.Add(c);
            AddExpanded(_keepClear, watch.Site.Cells, 2);
        }

        watch.Tick = World.Tick;
        watch.BuildingId = 0;
        _money -= Catalog.Stats(watch.Blueprint).Cost;
        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s orders {watch.Blueprint} at {watch.Anchor} again");
        return true;
    }

    /// <summary>
    /// Credits our delivery queue still has to pay (LC orders are paid when the queue gets to them, not when placed): kept
    /// back from what we spend.
    /// </summary>
    private int UnpaidDeliveries()
    {
        var sum = 0;
        foreach (var order in World.Player(Player).Deliveries)
            sum += order.Paid ? 0 : order.Price;
        return sum;
    }

    private readonly List<BuildPlan> _unpaidPlans = [];

    /// <summary>
    /// Credits the buildings our builders head for still cost: a site goes up, and is paid, only when its builder gets there
    /// (Simulation.SimWorld.PlannedSites); kept back from what we spend. Builders given one order count it once.
    /// </summary>
    private int UnpaidPlans()
    {
        _unpaidPlans.Clear();
        var sum = 0;
        var units = World.Units;
        for (var i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (unit.Owner != Player || SimWorld.LivePlanOf(unit) is not { } plan)
                continue;
            var seen = false;
            foreach (var other in _unpaidPlans)
                seen |= other.Same(plan);
            if (seen)
                continue;
            _unpaidPlans.Add(plan);
            sum += plan.Stats.Cost;
        }

        return sum;
    }

    private void UpdateStalledSites()
    {
        if (Catalog.SelfAssembling)
            return;
        foreach (var s in _structures)
        {
            if (!s.UnderConstruction)
            {
                _siteProgress.Remove(s.Id);
                _stalled.Remove(s.Id);
                continue;
            }

            var progress = s.BuildProgress.Raw;
            if (!_siteProgress.TryGetValue(s.Id, out var last) || last.Progress != progress)
            {
                _siteProgress[s.Id] = (progress, World.Tick);
                _stalled.Remove(s.Id);
            }
            else if (World.Tick - last.Tick > StallTicks)
                _stalled.Add(s.Id);
        }
    }

    /// <summary>Kind of one of our buildings (null for HQs, decorations and the like).</summary>
    private static AiBuildingKind? KindOf(Unit structure) => KindOf(structure.Stats);

    /// <summary>Kind of a building type (null for HQs, decorations and the like): also for one a builder only heads for.</summary>
    private static AiBuildingKind? KindOf(UnitStats stats)
    {
        var s = stats.Structure;
        if (s == null)
            return null;
        return s.Role switch
        {
            StructureRole.Mine => AiBuildingKind.Mine,
            StructureRole.Refinery => AiBuildingKind.Refinery,
            StructureRole.MiningRefinery => AiBuildingKind.MiningRefinery,
            StructureRole.Factory when s.Shipyard => AiBuildingKind.Shipyard, // naval part (AiPlayer.Naval.cs)
            StructureRole.Factory => AiBuildingKind.Factory,
            StructureRole.ResearchCenter => AiBuildingKind.ResearchCenter,
            StructureRole.SupplyCenter => AiBuildingKind.SupplyCenter, // repair/supply hook (AiPlayer.Support.cs)
            StructureRole.PowerPlant => AiBuildingKind.Power,
            _ when s.BatteryCapacity > 0 => AiBuildingKind.Battery, // the night's power (AiPlayer.Power.cs)
            _ when s.IsAddOn => null, // solar cells, reactors: part of their plant
            _ when s.PowerProduced > 0 => AiBuildingKind.Power,
            _ when stats.Weapons.Count > 0 => AiBuildingKind.Tower,
            _ => null,
        };
    }

    /// <summary>Our buildings of a kind: finished ones plus live construction sites, plus orders not yet applied.</summary>
    private int CountKind(AiBuildingKind kind, bool includeUnfinished = true) =>
        _structures.Count(s => KindOf(s) == kind && (!s.UnderConstruction || includeUnfinished)) +
        (includeUnfinished ? _pending.Count(p => p.Kind == kind) : 0);

    private int Building => _structures.Count(s => s.UnderConstruction) + _pending.Count;

    private IEnumerable<Unit> IdleBuilders() =>
        _builders.Where(b => b.Order != UnitOrder.Build && _builderBusyUntil.GetValueOrDefault(b.Id) <= World.Tick);

    /// <summary>
    /// Places a building near <paramref name="anchor"/>. With a <paramref name="score"/> every valid site within the
    /// radius is rated and the best wins; otherwise the nearest valid site (spiral order) is taken.
    /// Returns false (and reserves the credits) when it cannot be afforded right now.
    /// </summary>
    private bool TryBuild(AiBuildingOption option, (int X, int Y) anchor, int maxRadius, Func<int, int, double>? score = null,
        Func<int, int, bool>? cellFilter = null, int builders = 1)
    {
        if (!Meets(option.Stats))
            return false;
        // A building that needs power goes where a power network reaches; else the network is carried there first (AiPlayer.Power.cs).
        if (!PowerReady(option, anchor, maxRadius))
            return false;
        if (_money < option.Cost)
        {
            _reserve = Math.Max(_reserve, option.Cost);
            _criticalReserve |= option.Kind is AiBuildingKind.Mine or AiBuildingKind.MiningRefinery or AiBuildingKind.Refinery or AiBuildingKind.Power;
            return false;
        }

        List<int> builderIds = [];
        if (!Catalog.SelfAssembling)
        {
            builderIds = IdleBuilders().OrderBy(b => AiMap.DistanceSquared(b.Position.Cell, anchor)).ThenBy(b => b.Id)
                .Take(Math.Max(builders, 1)).Select(b => b.Id).ToList();
            if (builderIds.Count == 0)
                return false;
        }

        if (_noSiteUntil.GetValueOrDefault((option.Kind, anchor)) > World.Tick)
            return false;
        // Outposts are not placed into an ongoing fight (home is rebuilt regardless).
        if (option.Kind != AiBuildingKind.Tower && AiMap.Distance(anchor, _home) > 12 && IsDangerous(anchor))
            return false;
        if (_commandsLeft <= 0 || FindSite(option, anchor, maxRadius, score, cellFilter) is not { } site)
        {
            if (_commandsLeft > 0)
            {
                Counters.PlacementFailures++;
                Log?.Invoke($"P{Player} found no site for {option.Name} near {anchor}");
                // A full search is expensive: do not repeat it for the same spot for a while.
                _noSiteUntil[(option.Kind, anchor)] = World.Tick + 20 * SimWorld.TicksPerSecond;
            }

            return false;
        }

        Order(new BuildCommand(Player, builderIds, option.Blueprint, site.X, site.Y, Catalog.SimHeading(BuildingHeading)));
        var pending = new PendingSite(option.Blueprint, (site.X, site.Y), option.Kind, World.Tick, site.Cells);
        _pending.Add(pending);
        WatchDelivery(option.Blueprint, (site.X, site.Y), pending, 0);
        foreach (var c in site.Cells)
            _reserved.Add(c);
        AddExpanded(_keepClear, site.Cells, 2);
        foreach (var id in builderIds)
            _builderBusyUntil[id] = World.Tick + 5;
        _money -= option.Cost;
        Counters.BuildingsPlaced++;
        Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s builds {option.Name} at ({site.X},{site.Y}), {_money} cr left");
        return true;
    }

    /// <summary>A site score at or below this refuses the site (<see cref="FindSite"/>).</summary>
    private const double NoSite = double.MinValue / 4;

    private readonly (int X, int Y)[] _loadingCells = new (int X, int Y)[SimWorld.MaxLoadingCells];

    /// <summary>
    /// A mine or refinery must leave a transporter somewhere to stand: a loading point that is free, not planned for another
    /// site and on the ground the player's vehicles can reach, as the transporter itself asks (SimWorld.Containers). Other
    /// buildings have no such points.
    /// </summary>
    private bool TransporterCanWorkAt(AiBuildingOption option, int x, int y)
    {
        var count = SimWorld.LoadingCells(option.Stats, (x, y), Catalog.SimHeading(BuildingHeading), _loadingCells);
        for (var i = 0; i < count; i++)
        {
            var (cx, cy) = _loadingCells[i];
            if (World.Nav.IsPassable(cx, cy, MovementClass.Ground) && !_reserved.Contains((cx, cy)) &&
                (_homeRegion == 0 || _map.Region(MovementClass.Ground, cx, cy) == _homeRegion))
                return true;
        }

        return count == 0;
    }

    /// <summary>The ground a building's transporters stand on: the region of its first open loading point, 0 for none.</summary>
    private int LoadingRegion(Unit building)
    {
        var count = SimWorld.LoadingCells(building.Stats, building.Position.Cell, building.Heading, _loadingCells);
        for (var i = 0; i < count; i++)
        {
            var (cx, cy) = _loadingCells[i];
            if (World.Nav.IsPassable(cx, cy, MovementClass.Ground))
                return _map.Region(MovementClass.Ground, cx, cy);
        }

        return 0;
    }

    private (int X, int Y, IReadOnlyList<(int X, int Y)> Cells)? FindSite(AiBuildingOption option, (int X, int Y) anchor, int maxRadius,
        Func<int, int, double>? score, Func<int, int, bool>? cellFilter)
    {
        var margin = option.Kind is AiBuildingKind.Factory or AiBuildingKind.Refinery or AiBuildingKind.MiningRefinery ? 2 : 1;
        var oreAllowed = option.Kind is AiBuildingKind.Mine or AiBuildingKind.MiningRefinery;
        var reach = NeedsReach(option.Stats) ? ReachSources() : null; // power networks (AiPlayer.Power.cs)
        (int X, int Y, IReadOnlyList<(int X, int Y)> Cells)? best = null;
        var bestScore = double.MinValue;
        for (var r = 0; r <= maxRadius; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                        continue;
                    int x = anchor.X + dx, y = anchor.Y + dy;
                    if (!World.Nav.InBounds(x, y) || _blacklist.GetValueOrDefault((x, y)) > World.Tick)
                        continue;
                    if (reach != null && !PowerCovered((x, y), reach))
                        continue;
                    var cells = Catalog.Footprint(option.Blueprint, x, y, BuildingHeading);
                    if (!ValidSite(cells, margin, oreAllowed, cellFilter))
                        continue;
                    // The simulation's rule too: factory doors open onto open ground, exits and units are not sealed in.
                    if (World.SiteProblem(option.Stats, cells, Catalog.SimHeading(BuildingHeading), (x, y)) != null)
                        continue;
                    if (!TransporterCanWorkAt(option, x, y))
                        continue;
                    if (score == null)
                        return (x, y, cells);
                    var s = score(x, y) - r * 0.01;
                    if (s <= NoSite)
                        continue; // the score refuses this site: better none than a mine with no ore around it
                    if (s > bestScore)
                    {
                        bestScore = s;
                        best = (x, y, cells);
                    }
                }
            }
        }

        return best;
    }

    /// <summary>
    /// A footprint is valid when its cells are free ground (no units, no ore unless it is a mine), it keeps
    /// <paramref name="margin"/> free cells to every other building and the factory/refinery lanes, its surrounding
    /// ring of cells stays one connected stretch (so it never closes a passage) and builders can reach it from home.
    /// </summary>
    private bool ValidSite(IReadOnlyList<(int X, int Y)> cells, int margin, bool oreAllowed, Func<int, int, bool>? cellFilter)
    {
        if (cells.Count == 0)
            return false;
        var nav = World.Nav;
        foreach (var (x, y) in cells)
        {
            if (!nav.IsPassable(x, y, MovementClass.Ground) || _reserved.Contains((x, y)) || _unitCells.Contains((x, y)) || _keepClear.Contains((x, y)))
                return false;
            if (!oreAllowed && World.Resources[x, y] > 0)
                return false;
            if (cellFilter != null && !cellFilter(x, y))
                return false;
        }

        for (var d = 1; d <= margin; d++)
        {
            foreach (var (x, y) in Ring(cells, d))
            {
                if (nav.IsOccupied(x, y) || _reserved.Contains((x, y)))
                    return false;
            }
        }

        // Passable stretches around the building: more than one means it would split the ground around it.
        var ring = Ring(cells, 1);
        var passable = ring.Select(c => nav.IsPassable(c.X, c.Y, MovementClass.Ground)).ToArray();
        var free = passable.Count(p => p);
        if (free < 2)
            return false;
        var transitions = 0;
        for (var i = 0; i < passable.Length; i++)
        {
            if (passable[i] != passable[(i + 1) % passable.Length])
                transitions++;
        }

        if (transitions > 2)
            return false;

        var region = SiteRegion;
        return region == 0 || ring.Any(c => _map.Region(SiteMovement, c.X, c.Y) == region);
    }
}
