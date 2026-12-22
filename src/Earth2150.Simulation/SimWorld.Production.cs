using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>Factory production queues and building construction.</summary>
public sealed partial class SimWorld
{
    /// <summary>Health a freshly placed building starts with (fraction of MaxHp, percent).</summary>
    private const int ConstructionStartHpPercent = 10;

    /// <summary>
    /// Resolves stats for blueprints created at runtime (production, construction). Set by the game layer from the
    /// original parameters; must be a pure function of the blueprint so all peers agree.
    /// </summary>
    public Func<string, UnitStats>? StatsResolver { get; set; }

    private UnitStats Resolve(string blueprint) =>
        StatsResolver?.Invoke(blueprint) ?? new UnitStats { MaxHp = 100 };

    private void ApplyProduction(Command command)
    {
        switch (command)
        {
            case ProduceCommand produce when OwnedFactory(produce.Player, produce.FactoryId) is { } factory:
                // The military unit limit does not refuse orders: the factory waits when it starts the item (SimWorld.UnitLimit).
                if (!MeetsRequirements(produce.Player, Resolve(produce.Blueprint).RequiredResearch))
                    Reject(produce.Player, "research required");
                else if (factory.Stats.Structure!.Shipyard != (Resolve(produce.Blueprint).Movement == Navigation.MovementClass.Naval))
                    Reject(produce.Player, factory.Stats.Structure.Shipyard ? "shipyards build ships" : "ships need a shipyard");
                else if (factory.QueueInternal.Count < 20)
                    factory.QueueInternal.Add(produce.Blueprint);
                break;

            case CancelProductionCommand cancel when OwnedFactory(cancel.Player, cancel.FactoryId) is { } factory && factory.QueueInternal.Count > 0:
            {
                var index = cancel.Index ?? factory.QueueInternal.Count - 1;
                if ((uint)index >= (uint)factory.QueueInternal.Count)
                    break;
                // Only the first item can be in production (and paid for).
                if (index == 0 && factory.ProductionPaid)
                {
                    var refund = Resolve(factory.QueueInternal[0]).Cost + (factory.ProductionShield?.Cost ?? 0);
                    Player(factory.Owner).Money += refund;
                    CountSpending(factory.Owner, Economy.Spending.Units, -refund); // SimWorld.Statistics
                    factory.ProductionShield = null;
                    factory.ProductionPaid = false;
                    factory.ProductionProgress = Fix.Zero;
                }

                if (index == 0)
                    factory.LimitReserved = 0;

                factory.QueueInternal.RemoveAt(index);
                break;
            }

            case SetRallyPointCommand rally when OwnedFactory(rally.Player, rally.FactoryId) is { } factory:
                factory.RallyPoint = InMap(rally.X, rally.Y);
                factory.RallyLayer = RallyLayerOf(rally.Layer, factory);
                break;

            // A teleporter's or tunnel entrance's point, where units that come out of it drive on (0xFB takes types 16 and 25 too;
            // SimWorld.Teleport, SimWorld.Underground).
            case SetRallyPointCommand rally when Find(rally.FactoryId) is { IsAlive: true, UnderConstruction: false } passage && passage.Owner == rally.Player &&
                                                 passage.Stats.Structure?.Role is StructureRole.Teleporter or StructureRole.TunnelEntrance:
                passage.RallyPoint = InMap(rally.X, rally.Y);
                passage.RallyLayer = RallyLayerOf(rally.Layer, passage);
                break;

            // A supply centre's rally point, where its transporters wait (building command 0xFB, as for factories; SimWorld.SupplyQueue).
            case SetRallyPointCommand rally when Find(rally.FactoryId) is { IsAlive: true, UnderConstruction: false } centre && centre.Owner == rally.Player &&
                                                 centre.Stats.Structure?.Role == StructureRole.SupplyCenter:
                centre.RallyPoint = InMap(rally.X, rally.Y);
                centre.RallyLayer = RallyLayerOf(rally.Layer, centre);
                break;

            case SetProductionLoopCommand loop when OwnedFactory(loop.Player, loop.FactoryId) is { } factory:
                factory.ProductionLoop = loop.On;
                break;

            case BuildCommand build:
                PlaceBuilding(build);
                break;

            case CancelDeliveryCommand cancel:
                CancelDelivery(cancel); // SimWorld.LcDelivery
                break;

            // A building on its way down from its transporter cannot be sold.
            case SellCommand sell when Find(sell.StructureId) is { IsAlive: true, IsStructure: true, InDelivery: false } building && building.Owner == sell.Player:
            {
                // Half the price, scaled by remaining health; unfinished sites refund their full health share too.
                var refund = (int)((long)building.Stats.Cost / 2 * building.Hp / System.Math.Max(building.Stats.MaxHp, 1));
                Player(sell.Player).Money += refund;
                building.Sold = true;
                building.Hp = 0;
                _events.Add(new StructureSold(Tick, building.Id, building.Owner, refund));
                break;
            }

            case AssistBuildCommand assist when Find(assist.SiteId) is { } site && TakesHelp(site) && site.Owner == assist.Player:
                foreach (var builder in OwnedUnits(assist.Player, assist.BuilderIds).Where(u => u.Stats.CanBuild))
                {
                    // From another site: the crane goes down first. Ordered again to the one it works on, it just goes on [port:
                    // the original starts the work again].
                    if (builder.Order != UnitOrder.Build || builder.BuildTargetId != site.Id)
                        LowerBuildArm(builder);
                    builder.BuildTargetId = site.Id;
                    builder.AttackOrderTargetId = 0;
                    builder.AttackMoving = false;
                    builder.Order = UnitOrder.Build;
                    PlanPath(builder, WorkCell(builder, site), site.Layer);
                }

                break;
        }
    }

    /// <summary>
    /// Whether a builder can help on <paramref name="site"/>: a site under construction (not one coming down in delivery) whose
    /// building needs its builder. One that builds itself (<see cref="StructureStats.BuildsAlone"/>) takes none, as the original
    /// refuses a second builder's order for a place already taken (Earth2150.exe 0x43CBB0 case 1).
    /// </summary>
    public static bool TakesHelp(Unit site) => site is { IsAlive: true, UnderConstruction: true, InDelivery: false } && !BuildsAlone(site);

    /// <summary>Whether the unit is a building of a type whose site completes itself (<see cref="StructureStats.BuildsAlone"/>).</summary>
    private static bool BuildsAlone(Unit unit) => unit.Stats.Structure is { BuildsAlone: true };

    private Unit? OwnedFactory(int player, int id) =>
        Find(id) is { IsAlive: true, UnderConstruction: false } u && u.Owner == player && u.Stats.Structure?.Role == StructureRole.Factory ? u : null;

    /// <summary>
    /// The layer of a destination order: the one given (the underground only where the level has one), else the building's own. A supply
    /// centre's transporters wait on the centre's own layer (SimWorld.SupplyQueue), so its point keeps that layer whatever is given [port].
    /// </summary>
    private int RallyLayerOf(int? layer, Unit building) =>
        layer is not { } given || building.Stats.Structure?.Role == StructureRole.SupplyCenter ? building.Layer
        : given == UndergroundLayer && HasUnderground ? UndergroundLayer : SurfaceLayer;

    /// <summary>
    /// A building's destination from a command or a snapshot, kept on the map: the numbers are the sender's, and every reader
    /// (the HUD's markers, the paths, the transporters' assembly) takes the point as it is stored.
    /// </summary>
    private (int X, int Y) InMap(int x, int y) => (System.Math.Clamp(x, 0, Nav.Width - 1), System.Math.Clamp(y, 0, Nav.Height - 1));

    private void PlaceBuilding(BuildCommand build)
    {
        var stats = Resolve(build.Blueprint);
        if (stats.Structure == null)
        {
            Reject(build.Player, "not a building");
            return;
        }

        // Buildings stand in quarter turns; the cells follow from the shape, not from the sender.
        var heading = FootprintShape.Quarter(build.Heading);
        var footprint = FootprintOf(stats, (build.X, build.Y), heading);

        // Free, passable ground (shipyards: on the shore line, see SimWorld.Naval). An LC building's site is checked when
        // its transporter sets out (SimWorld.LcDelivery).
        var carrier = stats.Structure.DeliveredBy;
        if (carrier == null && SiteProblem(stats, footprint, heading, (build.X, build.Y)) is { } problem)
        {
            Reject(build.Player, problem);
            return;
        }

        if (!MeetsRequirements(build.Player, stats.RequiredResearch))
        {
            Reject(build.Player, "research required");
            return;
        }

        // Missions may forbid building types (EnableBuilding).
        if (_scripting != null && !_scripting.Player(build.Player).IsBuildingEnabled(build.Blueprint.Split('#')[0].Trim()))
        {
            Reject(build.Player, "building not allowed");
            return;
        }

        if (carrier != null)
        {
            // Into the player's delivery queue, paid when there is money (SimWorld.LcDelivery).
            OrderDelivery(build.Player, build.Blueprint, stats, carrier, (build.X, build.Y), heading, footprint.Count);
            return;
        }

        // With builders the site goes up when the first of them gets there, paid then (SimWorld.PlannedSites). [port] The order
        // is taken without the money, so the builders set out and wait beside the site while the price is short, as the original's
        // scaffold waits for money (0x43CBB0, state 67); what the original checks at the moment of the order was not read (the
        // interface still refuses a click without the money).
        // Only an order that lists no builder at all assembles itself; one whose builders are gone (captured, dead, not builders)
        // is refused, not turned into a self-assembling site paid by its sender.
        var builders = OwnedUnits(build.Player, build.BuilderIds).Where(u => u.Stats.CanBuild).ToList();
        if (builders.Count > 0)
        {
            SendBuilders(PlanOf(build.Blueprint, stats, build.X, build.Y, heading), builders);
            return;
        }

        if (build.BuilderIds.Count > 0)
        {
            Reject(build.Player, "no builder"); // the HUD's text for it: GameHud.RejectionText
            return;
        }

        // Without builders the building is paid at once.
        var player = Player(build.Player);
        if (player.Money < stats.Cost)
        {
            Reject(build.Player, "not enough credits");
            return;
        }

        player.Money -= stats.Cost;
        var site = StartSite(build.Blueprint, build.Player, (build.X, build.Y), heading, stats, footprint);
        site.SelfBuild = true;
    }

    /// <summary>
    /// A new construction site (paid already): starts at <see cref="ConstructionStartHpPercent"/> health; units standing
    /// on it step aside to the nearest open cell (ships stay on the water, see SimWorld.Access), those on their way
    /// somewhere carry on from there.
    /// </summary>
    private Unit StartSite(string blueprint, int owner, (int X, int Y) anchor, int heading, UnitStats stats, IReadOnlyList<(int X, int Y)> footprint)
    {
        var site = SpawnStructure(blueprint, owner, anchor, heading, stats, footprint);
        site.UnderConstruction = true;
        site.BuildProgress = Fix.Zero;
        site.Hp = System.Math.Max(1, stats.MaxHp * ConstructionStartHpPercent / 100);
        PrepareSiteGround(site); // its level, reached by the work (SimWorld.SiteGround)
        _events.Add(new ConstructionStarted(Tick, site.Id));

        var occupied = footprint.ToHashSet();
        foreach (var unit in _units)
        {
            if (unit.IsAlive && !unit.IsStructure && unit.Layer == SurfaceLayer && unit.Stats.Movement != Navigation.MovementClass.Air &&
                occupied.Contains(unit.Position.Cell))
            {
                var (x, y) = FreeCellNear(unit.Position.Cell, unit.Stats.Movement) ?? ApproachCell(unit.Position, site, unit.Stats.Movement);
                PlaceUnit(unit, (x, y));
                if (unit.Path.Count > 0 && unit.LiftTicks == 0)
                    ReplanToPathEnd(unit);
                else
                    unit.Path.Clear();
            }
        }

        return site;
    }

    private void Reject(int player, string reason) => _events.Add(new CommandRejected(Tick, player, reason));

    private void UpdateConstruction()
    {
        UpdateSelfDestruct(); // SimWorld.AddOns
        // By index: a builder that puts its scaffold up adds the site to the list (SimWorld.PlannedSites).
        for (var i = 0; i < _units.Count; i++)
        {
            var unit = _units[i];
            // A plan belongs to a build order whose site is not up yet; any other order ends it.
            var livePlan = LivePlanOf(unit);
            if (unit.PlannedBuild != null && livePlan == null)
                unit.PlannedBuild = null;
            if (!unit.IsAlive)
                continue;
            if (LoweringBuildArm(unit))
                continue; // busy until its crane is down (SimWorld.BuildArm)

            if (livePlan != null)
            {
                UpdatePlannedBuild(unit, livePlan);
            }
            else if (unit.Order == UnitOrder.Build)
            {
                UpdateBuildOrder(unit);
            }
            // A building in delivery is not worked here: it is finished when it touches down (SimWorld.LcDelivery).
            else if (unit.UnderConstruction && (unit.SelfBuild || (BuildsAlone(unit) && !unit.InDelivery)))
            {
                Advance(unit);
            }

            SettleBuildArm(unit);
        }
    }

    /// <summary>One tick of a builder on a build order whose site is up: it goes there, turns, raises its crane and works.</summary>
    private void UpdateBuildOrder(Unit unit)
    {
        var site = Find(unit.BuildTargetId);
        // A site whose owner changed in place is no longer the builder's to work on. Defensive: the game's own capture
        // and gifts refuse sites under construction (SimWorld.Refit CanCapture, SimWorld.Diplomacy IsGiftable), so only a
        // direct SimWorld.Capture call can get here.
        if (site is not { IsAlive: true, UnderConstruction: true } || site.Owner != unit.Owner)
        {
            unit.Order = UnitOrder.Idle;
            unit.Path.Clear();
            return;
        }

        // A site that builds itself does its own work (below) and holds the builder that put it up only while its scaffold
        // closes (Earth2150.exe 0x43AFB0 states 68-69); then its order is over, also when it is knocked out, and its crane goes down.
        if (BuildsAlone(site))
        {
            if (site.BuildProgress >= Fix.FromInt(site.Stats.Structure?.DomeClosingTicks ?? 0))
            {
                unit.Order = UnitOrder.Idle;
                unit.Path.Clear();
            }
            else if (!unit.IsDisabled && unit.LiftTicks == 0 && unit.Path.Count == 0)
            {
                MarkWorked(unit, UnitOrder.Build);
            }

            return;
        }

        // A builder whose electronics are knocked out, or that rides a tunnel lift (its layer changes on the way), does nothing
        // and keeps its order: it neither turns nor works, and goes on afterwards (as movement and repair stop for it too).
        if (unit.IsDisabled || unit.LiftTicks > 0)
            return;

        // Work on a cell beside the site along a side (SimWorld.WorkCells). The check is made only once the move is over
        // (arrived, or the way given up and cleared), as the original's script checks only once the builder has
        // stopped; then any such cell counts, even short of the one it was sent to, so builders that stall each other
        // on the way still get to work. One that stands on a side cell at the order still drives to the chosen one.
        if (unit.Path.Count == 0 && OnWorkCell(unit, site))
        {
            // First turn to the working angle (straight at the site's cell beside it, the crane at the back reaching
            // over it); the original's builder starts work only once it has turned (states 63-64 of 0x43AFB0).
            var facing = WorkFacing(unit, site);
            if (unit.Heading != facing)
            {
                var step = unit.TurnRate / TicksPerSecond;
                unit.Heading = step > 0 ? BinaryAngle.TurnTowards(unit.Heading, facing, step) : facing;
                return;
            }

            if (!RaiseBuildArm(unit))
                return;
            Advance(site);
            MarkWorked(unit, UnitOrder.Build);
        }
        else if (unit.Path.Count == 0 && --unit.RepathCountdown <= 0)
        {
            // A way given up (units in it that do not move) or ended short (the site out of reach) is planned again a second
            // later at the soonest: a builder ringed by units that stay searched for its way every tick. The cell is
            // chosen again, as the original's builder script asks for the location again when it stopped elsewhere.
            PlanPath(unit, WorkCell(unit, site), site.Layer);
            unit.RepathCountdown = RepathInterval;
        }
    }

    /// <summary>Records that a builder worked this tick (presentation only: its work animation).</summary>
    internal void MarkWorked(Unit builder, UnitOrder kind)
    {
        builder.LastWorkTick = Tick;
        builder.LastWorkKind = kind;
    }

    /// <summary>
    /// One tick of a site, a builder's or its own: over the work (<see cref="UnitStats.WorkTicks"/>) progress plus proportional
    /// health and ground, then, for a site under a dome, progress alone while the dome opens again
    /// (<see cref="StructureStats.DomeOpeningTicks"/>); completes the building at the end.
    /// </summary>
    private void Advance(Unit site)
    {
        if (!site.UnderConstruction)
            return;
        var work = site.Stats.WorkTicks;
        var working = site.BuildProgress < Fix.FromInt(work);
        site.BuildProgress += Fix.One;
        if (working)
        {
            // Health grows from the starting fraction to full over the work.
            var gain = site.Stats.MaxHp * (100 - ConstructionStartHpPercent) / 100 / work;
            site.Hp = System.Math.Min(site.Stats.MaxHp, site.Hp + System.Math.Max(gain, 1));
            StepSiteGround(site); // the ground under it a step closer to its level (SimWorld.SiteGround)
            if (site.BuildProgress < Fix.FromInt(work))
                return;

            // The per-tick gain is rounded down; add back what that lost so an undamaged site ends at full health.
            var lost = site.Stats.MaxHp * (100 - ConstructionStartHpPercent) / 100 - System.Math.Max(gain, 1) * work;
            site.Hp = System.Math.Min(site.Stats.MaxHp, site.Hp + System.Math.Max(lost, 0));
        }

        FinishSiteGround(site); // does nothing once the ground is final
        var total = Fix.FromInt(System.Math.Max(site.Stats.BuildTicks, 1));
        if (site.BuildProgress < total)
            return; // the dome opens (Earth2150.exe 0x427D80, state 22)

        site.UnderConstruction = false;
        site.BuildProgress = total;
        _events.Add(new ConstructionCompleted(Tick, site.Id));
    }

    private void UpdateProduction()
    {
        foreach (var factory in _units.ToList())
        {
            if (factory is not { IsAlive: true, UnderConstruction: false } || factory.Stats.Structure?.Role != StructureRole.Factory || factory.QueueInternal.Count == 0)
                continue;

            var blueprint = factory.QueueInternal[0];
            var stats = Resolve(blueprint);
            var player = Player(factory.Owner);
            if (!factory.ProductionPaid)
            {
                // The best shield generator the owner has researched comes with the unit (see SimWorld.BestShield).
                var shield = BestShield(factory.Owner, stats);
                var price = stats.Cost + (shield?.Cost ?? 0);
                if (!ReserveLimit(factory, stats, price))
                    continue; // waits until destroyed units free enough of the military unit limit (SimWorld.UnitLimit)
                if (player.Money < price)
                    continue; // waits until affordable
                player.Money -= price;
                CountSpending(factory.Owner, Economy.Spending.Units, price); // SimWorld.Statistics
                factory.ProductionShield = shield;
                factory.ProductionPaid = true;
                factory.ProductionProgress = Fix.Zero;
            }

            if (!factory.HasPower)
                continue; // a factory without power does not work (its power network, SimWorld.Power)
            factory.ProductionProgress += Fix.One;
            if (factory.ProductionProgress < Fix.FromInt(System.Math.Max(stats.BuildTicks, 1)))
                continue;

            // In front of the door if the unit can get away from there, else on open ground on another side (SimWorld.Access);
            // ships on the dock water nearest to the rally point or the door.
            var movement = stats.Movement;
            (int X, int Y) exit;
            if (movement == Navigation.MovementClass.Naval)
            {
                var door = ExitCell(factory);
                exit = ShipExit(factory, factory.RallyPoint is { } r ? FixVec2.CellCenter(r.X, r.Y) : FixVec2.CellCenter(door.X, door.Y));
            }
            else
            {
                exit = SpawnCell(factory, movement);
            }

            // The finished unit waits inside until the door cell is free; a unit standing there is asked to step aside (aircraft take off).
            if (movement != Navigation.MovementClass.Air && !CellIsFree(factory.Layer, exit.X, exit.Y))
                continue;
            var unit = SpawnUnit(blueprint, factory.Owner, FixVec2.CellCenter(exit.X, exit.Y), factory.Heading, stats, factory.Layer);
            if (HoldsCells(unit))
                ClaimCell(unit, factory.Layer & 1, exit.X, exit.Y); // aircraft take a band, not the cell (SimWorld.Air)
            FitShield(unit, factory.ProductionShield);
            factory.ProductionShield = null;
            // The unit keeps the item's share of the military unit limit until it is destroyed.
            unit.LimitValue = factory.LimitReserved;
            factory.LimitReserved = 0;
            factory.QueueInternal.RemoveAt(0);
            // Production loop ("Wiederholen"): the item goes to the back of the queue, so the queue repeats.
            if (factory.ProductionLoop)
                factory.QueueInternal.Add(blueprint);
            factory.ProductionPaid = false;
            factory.ProductionProgress = Fix.Zero;
            _events.Add(new UnitProduced(Tick, factory.Id, unit.Id));

            if (factory.RallyPoint is { } rally)
            {
                unit.Order = UnitOrder.Move;
                PlanPath(unit, rally, factory.RallyLayer);
            }
            else if (stats.Harvest == null || !unit.AutoHarvest)
            {
                LeaveExit(unit, factory); // harvesters drive off to work by themselves
            }
        }
    }
}
