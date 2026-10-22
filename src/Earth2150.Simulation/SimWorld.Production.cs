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
                if (!MeetsRequirements(produce.Player, Resolve(produce.Blueprint).RequiredResearch))
                    Reject(produce.Player, "research required");
                else if (AtMilitaryLimit(produce.Player, Resolve(produce.Blueprint)))
                    Reject(produce.Player, "unit limit reached");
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
                    Player(factory.Owner).Money += Resolve(factory.QueueInternal[0]).Cost + (factory.ProductionShield?.Cost ?? 0);
                    factory.ProductionShield = null;
                    factory.ProductionPaid = false;
                    factory.ProductionProgress = Fix.Zero;
                }

                factory.QueueInternal.RemoveAt(index);
                break;
            }

            case SetRallyPointCommand rally when OwnedFactory(rally.Player, rally.FactoryId) is { } factory:
                factory.RallyPoint = (rally.X, rally.Y);
                break;

            case BuildCommand build:
                PlaceBuilding(build);
                break;

            case SellCommand sell when Find(sell.StructureId) is { IsAlive: true, IsStructure: true } building && building.Owner == sell.Player:
            {
                // Half the price, scaled by remaining health; unfinished sites refund their full health share too.
                var refund = (int)((long)building.Stats.Cost / 2 * building.Hp / System.Math.Max(building.Stats.MaxHp, 1));
                Player(sell.Player).Money += refund;
                building.Sold = true;
                building.Hp = 0;
                _events.Add(new StructureSold(Tick, building.Id, building.Owner, refund));
                break;
            }

            case AssistBuildCommand assist when Find(assist.SiteId) is { IsAlive: true, UnderConstruction: true } site && site.Owner == assist.Player:
                foreach (var builder in OwnedUnits(assist.Player, assist.BuilderIds).Where(u => u.Stats.CanBuild))
                {
                    builder.BuildTargetId = site.Id;
                    builder.AttackOrderTargetId = 0;
                    builder.Order = UnitOrder.Build;
                    PlanPath(builder, ApproachCell(builder.Position, site));
                }

                break;
        }
    }

    /// <summary>Mission unit cap (SetMilitaryUnitsLimit): armed units alive plus those queued in factories.</summary>
    private bool AtMilitaryLimit(int player, UnitStats stats)
    {
        if (_scripting == null || stats.Weapons.Count == 0)
            return false;
        var state = _scripting.Player(player);
        if (!state.MilitaryUnitsLimitEnabled || state.MilitaryUnitsLimit <= 0)
            return false;
        var count = 0;
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.Owner != player)
                continue;
            if (!unit.IsStructure && unit.Weapons.Count > 0)
                count++;
            count += unit.QueueInternal.Count(bp => Resolve(bp).Weapons.Count > 0);
        }

        return count >= state.MilitaryUnitsLimit;
    }

    private Unit? OwnedFactory(int player, int id) =>
        Find(id) is { IsAlive: true, UnderConstruction: false } u && u.Owner == player && u.Stats.Structure?.Role == StructureRole.Factory ? u : null;

    private void PlaceBuilding(BuildCommand build)
    {
        var stats = Resolve(build.Blueprint);
        if (stats.Structure == null || build.Footprint.Count == 0)
        {
            Reject(build.Player, "not a building");
            return;
        }

        // Free, passable ground (shipyards: on the shore line, see SimWorld.Naval).
        if (SiteProblem(stats, build.Footprint, build.Heading, (build.X, build.Y)) is { } problem)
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

        var player = Player(build.Player);
        if (player.Money < stats.Cost)
        {
            Reject(build.Player, "not enough credits");
            return;
        }

        player.Money -= stats.Cost;
        var site = SpawnStructure(build.Blueprint, build.Player, (build.X, build.Y), build.Heading, stats, build.Footprint);
        site.UnderConstruction = true;
        site.BuildProgress = Fix.Zero;
        site.Hp = System.Math.Max(1, stats.MaxHp * ConstructionStartHpPercent / 100);
        _events.Add(new ConstructionStarted(Tick, site.Id));

        // Units standing on the new site step aside to the nearest open cell (ships stay on the water, see SimWorld.Access);
        // those on their way somewhere carry on from there.
        var occupied = build.Footprint.ToHashSet();
        foreach (var unit in _units)
        {
            if (unit.IsAlive && !unit.IsStructure && unit.Layer == SurfaceLayer && unit.Stats.Movement != Navigation.MovementClass.Air &&
                occupied.Contains(unit.Position.Cell))
            {
                var (x, y) = FreeCellNear(unit.Position.Cell, unit.Stats.Movement) ?? ApproachCell(unit.Position, site, unit.Stats.Movement);
                unit.Position = FixVec2.CellCenter(x, y);
                if (unit.Path.Count > 0 && unit.LiftTicks == 0)
                    ReplanToPathEnd(unit);
                else
                    unit.Path.Clear();
            }
        }

        var builders = OwnedUnits(build.Player, build.BuilderIds).Where(u => u.Stats.CanBuild).ToList();
        site.SelfBuild = builders.Count == 0;
        foreach (var builder in builders)
        {
            builder.BuildTargetId = site.Id;
            builder.AttackOrderTargetId = 0;
            builder.Order = UnitOrder.Build;
            PlanPath(builder, ApproachCell(builder.Position, site));
        }
    }

    private void Reject(int player, string reason) => _events.Add(new CommandRejected(Tick, player, reason));

    private void UpdateConstruction()
    {
        foreach (var unit in _units)
        {
            if (!unit.IsAlive)
                continue;

            if (unit.Order == UnitOrder.Build)
            {
                var site = Find(unit.BuildTargetId);
                if (site is not { IsAlive: true, UnderConstruction: true })
                {
                    unit.Order = UnitOrder.Idle;
                    unit.Path.Clear();
                    continue;
                }

                // Work as soon as the site is in reach (even mid-path), so neighbouring builders can't stall each other.
                if (IsNear(unit, site))
                {
                    unit.Path.Clear();
                    Advance(site);
                    MarkWorked(unit, UnitOrder.Build);
                    // Turn to the rules' working angle towards the site (the crane at the back reaches over it).
                    var toSite = site.Position - unit.Position;
                    if (toSite != FixVec2.Zero)
                    {
                        var facing = (BinaryAngle.Atan2(toSite.Y, toSite.X) + unit.Stats.BuildFacing) & 0xFFFF;
                        unit.Heading = BinaryAngle.TurnTowards(unit.Heading, facing, unit.TurnRate / TicksPerSecond);
                    }
                }
                else if (unit.Path.Count == 0)
                {
                    PlanPath(unit, ApproachCell(unit.Position, site));
                }
            }
            else if (unit is { UnderConstruction: true, SelfBuild: true })
            {
                Advance(unit);
            }
        }
    }

    /// <summary>Records that a builder worked this tick (presentation only: its work animation).</summary>
    internal void MarkWorked(Unit builder, UnitOrder kind)
    {
        builder.LastWorkTick = Tick;
        builder.LastWorkKind = kind;
    }

    /// <summary>One builder-tick of work: progress plus proportional health; completes the building at the end.</summary>
    private void Advance(Unit site)
    {
        if (!site.UnderConstruction)
            return;
        var total = System.Math.Max(site.Stats.BuildTicks, 1);
        site.BuildProgress += Fix.One;
        // Health grows from the starting fraction to full over the build time.
        var gain = site.Stats.MaxHp * (100 - ConstructionStartHpPercent) / 100 / total;
        site.Hp = System.Math.Min(site.Stats.MaxHp, site.Hp + System.Math.Max(gain, 1));
        if (site.BuildProgress < Fix.FromInt(total))
            return;

        site.UnderConstruction = false;
        site.BuildProgress = Fix.FromInt(total);
        // The per-tick gain is rounded down; add back what that lost so an undamaged site ends at full health.
        var lost = site.Stats.MaxHp * (100 - ConstructionStartHpPercent) / 100 - System.Math.Max(gain, 1) * total;
        site.Hp = System.Math.Min(site.Stats.MaxHp, site.Hp + System.Math.Max(lost, 0));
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
                if (player.Money < price)
                    continue; // waits until affordable
                player.Money -= price;
                factory.ProductionShield = shield;
                factory.ProductionPaid = true;
                factory.ProductionProgress = Fix.Zero;
            }

            factory.ProductionProgress += player.PowerRatio;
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

            var unit = SpawnUnit(blueprint, factory.Owner, FixVec2.CellCenter(exit.X, exit.Y), factory.Heading, stats, factory.Layer);
            FitShield(unit, factory.ProductionShield);
            factory.ProductionShield = null;
            factory.QueueInternal.RemoveAt(0);
            factory.ProductionPaid = false;
            factory.ProductionProgress = Fix.Zero;
            _events.Add(new UnitProduced(Tick, factory.Id, unit.Id));

            if (factory.RallyPoint is { } rally)
            {
                unit.Order = UnitOrder.Move;
                PlanPath(unit, rally);
            }
            else if (stats.Harvest == null || !unit.AutoHarvest)
            {
                LeaveExit(unit, factory); // harvesters drive off to work by themselves
            }
        }
    }
}
