using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>A building a builder heads for whose site is not up yet (<see cref="Unit.PlannedBuild"/>): its type, place and cells.</summary>
public sealed class BuildPlan
{
    public required string Blueprint { get; init; }
    public required int X { get; init; }
    public required int Y { get; init; }
    /// <summary>Binary angle, a quarter turn.</summary>
    public required int Heading { get; init; }
    public required UnitStats Stats { get; init; }
    /// <summary>The cells the building will take (<see cref="SimWorld.FootprintOf"/>).</summary>
    public required IReadOnlyList<(int X, int Y)> Footprint { get; init; }

    /// <summary>Whether two plans are the same building at the same place (builders given one order carry copies of it).</summary>
    public bool Same(BuildPlan other) =>
        X == other.X && Y == other.Y && Heading == other.Heading && string.Equals(Blueprint, other.Blueprint, StringComparison.Ordinal);
}

/// <summary>
/// Building sites that go up when the builder gets there, as in the original. Earth2150.exe gives the builder only the
/// building's type and place (unit +412, +420..+423); its script drives it to a cell beside the site (units\Builder.eco,
/// SimWorld.WorkCells), the builder turns (0x43AFB0 states 63-64), plays the start of its work, and only then puts the
/// scaffold on the map (state 66 → 0x43CBB0 case 1: the object is placed through its slot +52 at the order's place). The
/// place is checked again then (0x428600): a site refused (a unit or a building on it meanwhile) drops the order (and tells a
/// computer player, 0x4CC8E0). While the player has no money the scaffold waits (0x43CBB0 returns 1 while the side's money,
/// +72, is 0, and state 67 tries again every 20 ticks). Builders given the same order (or a copy of it from their order lists)
/// help on the site the first of them put up; a site that builds itself (<see cref="StructureStats.BuildsAlone"/>) holds only the
/// builder that put it up, while its scaffold closes, and the others are free at once [port: the original refuses each of them on
/// arrival]. A building ordered without builders still assembles itself at once (and needs the money then). Port: an order with
/// builders is taken without the money (SimWorld.Production PlaceBuilding; what the original checks at the order was not read),
/// the price is paid in full when the scaffold goes up, and the builder waits while
/// the money is short of it, checking the place and the money again every 20 ticks (the first try is at once on arrival; the
/// original waits only while the money is 0 and pays a site in parts as it is built, SimWorld.SiteGround's notes). The start
/// of the work before the scaffold is the crane going up (SimWorld.BuildArm).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Sends builders to a building whose site goes up when the first of them gets there.</summary>
    private void SendBuilders(BuildPlan plan, List<Unit> builders)
    {
        foreach (var builder in builders)
        {
            LowerBuildArm(builder); // from a site it worked on (SimWorld.BuildArm)
            builder.BuildTargetId = 0;
            builder.PlannedBuild = plan;
            builder.AttackOrderTargetId = 0;
            builder.AttackMoving = false; // a stale attack-move flag would keep its Shift list from starting after the build (FreeForNextOrder)
            builder.Order = UnitOrder.Build;
            builder.RepathCountdown = RepathInterval;
            PlanPath(builder, WorkCell(builder, plan), SurfaceLayer);
        }
    }

    /// <summary>
    /// One tick of a builder on its way to a building whose site is not up yet: on a cell beside it, turned to work and its
    /// crane up, it puts the scaffold up (paid then) or, the place taken meanwhile, gives the order up; otherwise it drives there. May add a
    /// unit (the site) to the world.
    /// </summary>
    private void UpdatePlannedBuild(Unit unit, BuildPlan plan)
    {
        // Knocked out or riding a lift: keeps the order and does nothing, as on a site.
        if (unit.IsDisabled || unit.LiftTicks > 0)
            return;

        // (Builders of the same plan switch to its site when the first of them puts it up, below; a copy from an order list
        // started later finds the site and helps there or, on one that builds itself, is dropped, SimWorld.Behaviour StartNextOrder.)
        if (unit.Path.Count == 0 && OnWorkCell(unit, plan))
        {
            var facing = WorkFacing(unit, plan);
            if (unit.Heading != facing)
            {
                var step = unit.TurnRate / TicksPerSecond;
                unit.Heading = step > 0 ? BinaryAngle.TurnTowards(unit.Heading, facing, step) : facing;
                return;
            }

            if (!RaiseBuildArm(unit))
                return;

            // Waiting for money (below): the scaffold is tried again every ScriptCycleTicks only. The wait is a countdown above
            // RepathInterval in RepathCountdown, which a builder on its way never holds, so the path's own countdown is unchanged.
            if (unit.RepathCountdown > RepathInterval && --unit.RepathCountdown > RepathInterval)
                return;

            var anchor = (plan.X, plan.Y);
            if (SiteProblem(plan.Stats, plan.Footprint, plan.Heading, anchor) is { } problem)
            {
                Reject(unit.Owner, problem);
                DropPlan(unit.Owner, plan);
                return;
            }

            var player = Player(unit.Owner);
            if (player.Money < plan.Stats.Cost)
            {
                // Waits by the site until the price can be paid, trying again every 20 ticks as state 67 does (port, see the class summary).
                unit.RepathCountdown = RepathInterval + ScriptCycleTicks;
                return;
            }

            player.Money -= plan.Stats.Cost;
            var site = StartSite(plan.Blueprint, unit.Owner, anchor, plan.Heading, plan.Stats, plan.Footprint);
            foreach (var other in _units)
            {
                if (other.Owner != unit.Owner || !HasLivePlan(other) || other.PlannedBuild is not { } held || !held.Same(plan))
                    continue;
                if (other == unit || !BuildsAlone(site))
                    Adopt(other, site);
                else
                    EndPlan(other); // nothing to do for it there; its order list goes on
            }
        }
        else if (unit.Path.Count == 0 && PathCountdownElapsed(unit))
        {
            // As on a site: a way given up or ended short is planned again a second later at the soonest.
            PlanPath(unit, WorkCell(unit, plan), SurfaceLayer);
            unit.RepathCountdown = RepathInterval;
        }
    }

    /// <summary>
    /// Whether the unit's <see cref="Unit.PlannedBuild"/> is still its order: it is alive and on a build order with no site yet.
    /// A plan is cleared lazily (SimWorld.Production UpdateConstruction), so a unit given another order in the commands phase
    /// still holds a stale one until its turn; the plan counts only while it is live (the snapshot and the hash agree).
    /// </summary>
    private static bool HasLivePlan(Unit unit) => LivePlanOf(unit) != null;

    /// <summary>
    /// The unit's plan while it is live (<see cref="HasLivePlan"/>), else null. Everything that decides on plans reads them
    /// through this (computer players too: a stale plan is not carried by snapshots).
    /// </summary>
    public static BuildPlan? LivePlanOf(Unit unit) =>
        unit.IsAlive && unit.Order == UnitOrder.Build && unit.BuildTargetId == 0 ? unit.PlannedBuild : null;

    /// <summary>One tick of the builder's repath countdown; a money wait left over from the work cell (above RepathInterval) ends with it.</summary>
    private static bool PathCountdownElapsed(Unit unit)
    {
        if (unit.RepathCountdown > RepathInterval)
            unit.RepathCountdown = RepathInterval;
        return --unit.RepathCountdown <= 0;
    }

    /// <summary>A builder of a planned building works on its site from now on (it looks for its cell beside it next tick).</summary>
    private static void Adopt(Unit builder, Unit site)
    {
        builder.PlannedBuild = null;
        builder.BuildTargetId = site.Id;
        builder.RepathCountdown = 0;
    }

    /// <summary>Every builder of the player heading for the planned building gives the order up (its site was refused).</summary>
    private void DropPlan(int owner, BuildPlan plan)
    {
        foreach (var unit in _units)
        {
            if (unit.Owner != owner || !HasLivePlan(unit) || unit.PlannedBuild is not { } held || !held.Same(plan))
                continue;
            EndPlan(unit);
        }
    }

    /// <summary>A builder's build order ends without a site to work on; its order list is kept.</summary>
    private static void EndPlan(Unit builder)
    {
        builder.PlannedBuild = null;
        builder.Order = UnitOrder.Idle;
        builder.Path.Clear();
    }

    /// <summary>A plan for a building order (its cells from its shape, anchor and quarter turn).</summary>
    private static BuildPlan PlanOf(string blueprint, UnitStats stats, int x, int y, int heading) => new()
    {
        Blueprint = blueprint, X = x, Y = y, Heading = heading, Stats = stats, Footprint = FootprintOf(stats, (x, y), heading),
    };

    /// <summary>
    /// Whether a builder of the player heads for a building of <paramref name="blueprint"/> at <paramref name="anchor"/> whose
    /// site is not up yet (computer players keep such an order pending).
    /// </summary>
    public bool IsBuildPlanned(int player, string blueprint, (int X, int Y) anchor)
    {
        foreach (var unit in _units)
        {
            if (unit.Owner == player && HasLivePlan(unit) && unit.PlannedBuild is { } plan && plan.X == anchor.X && plan.Y == anchor.Y &&
                string.Equals(plan.Blueprint, blueprint, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
