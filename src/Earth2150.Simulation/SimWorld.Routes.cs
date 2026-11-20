using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Routes the player sets for container transporters and digging harvesters (issue #6, stage 4; units\Carrier.eco and
/// units\Harvester.eco 2.8.7, Earth2150.exe 0x412F80; see docs/formats/PAR.md "Trips" and docs/roadmap/economy.md "Harvesters
/// in the original"):
/// <list type="bullet">
/// <item>A transporter's mine and refinery (or transport base): set by the player, or once a route was given, the nearest the
/// script finds for the missing half (own buildings, switched-on ones first), kept for every later trip. A mined-out mine
/// is waited at; a building that is destroyed or no longer usable is dropped and the nearest taken again.</item>
/// <item>A harvester's point: the cell it works. It digs there, and when that cell is dug out takes new ore only within 12
/// cells of its point or 10 of its refinery; otherwise it stands. Its refinery is kept like a transporter's.</item>
/// </list>
/// Without a route order the port keeps its own way: transporters and harvesters start by themselves and pick mine and
/// refinery anew on every trip (the computer players' too).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>A harvester with a point takes new ore within this many cells of it (Harvester.eco func_003d).</summary>
    private const int HarvestPointReach = 12;
    /// <summary>… or within this many cells of its refinery.</summary>
    private const int HarvestRefineryReach = 10;

    private void ApplyRoutes(Command command)
    {
        switch (command)
        {
            case SetContainerSourceCommand source when Find(source.BuildingId) is { } mine:
                foreach (var unit in OwnedUnits(source.Player, source.UnitIds))
                {
                    if (unit.Stats.Harvest is not { Mode: HarvestMode.Carry } || !IsRouteSource(mine, unit))
                        continue;
                    StartRoute(unit);
                    unit.RouteSource = mine.Id;
                    // Empty: to the mine; with a container: to its refinery, if it has one (Carrier.eco SetContainerSource).
                    if (unit.Containers == 0)
                        SetOutOrWait(unit, mine, HarvestState.ToSource);
                    else if (Find(unit.RouteDestination) is { } refinery && IsRouteDestination(refinery, unit))
                        SetOutOrWait(unit, refinery, HarvestState.ToRefinery);
                }

                break;

            case SetContainerDestinationCommand destination when Find(destination.BuildingId) is { } target:
                foreach (var unit in OwnedUnits(destination.Player, destination.UnitIds))
                {
                    if (unit.Stats.Harvest is not { } h || !IsRouteDestination(target, unit))
                        continue;
                    StartRoute(unit);
                    unit.RouteDestination = target.Id;
                    if (h.Mode == HarvestMode.Carry)
                    {
                        if (unit.Containers > 0)
                            SetOutOrWait(unit, target, HarvestState.ToRefinery);
                        else if (Find(unit.RouteSource) is { } mine && IsRouteSource(mine, unit))
                            SetOutOrWait(unit, mine, HarvestState.ToSource);
                    }
                    else if (unit.Containers > 0)
                    {
                        GoToRefinery(unit); // Harvester.eco SetContainerDestination: with a load, to it; else back to its point
                    }
                }

                break;

            case SetHarvestPointCommand point:
                foreach (var unit in OwnedUnits(point.Player, point.UnitIds))
                {
                    if (unit.Stats.Harvest is not { Mode: HarvestMode.Dig } h || !Nav.InBounds(point.X, point.Y))
                        continue;
                    StartRoute(unit);
                    unit.HarvestPointSet = true;
                    unit.HarvestCell = (point.X, point.Y);
                    unit.HarvestTargetId = 0;
                    if (unit.Containers >= h.Capacity)
                    {
                        GoToRefinery(unit); // full: unload first (Harvester.eco SetHarvestPoint)
                        continue;
                    }

                    PlanPath(unit, unit.HarvestCell, point.Layer);
                    unit.Harvest = HarvestState.ToSource;
                }

                break;
        }
    }

    /// <summary>A route order: the unit harvests again, keeps what it is given or finds from now on, and lets go of a building it held.</summary>
    private void StartRoute(Unit unit)
    {
        EndGrab(unit);
        unit.RouteSet = true;
        unit.AutoHarvest = true;
        unit.Order = UnitOrder.Harvest;
        unit.Harvest = HarvestState.Idle;
        unit.AttackOrderTargetId = 0;
        unit.AttackMoving = false;
        unit.Path.Clear();
        unit.RepathCountdown = 0;
        unit.WorkProgress = Math.Fix.Zero;
    }

    /// <summary>
    /// A mine a transporter may fetch from: alive, finished, not an enemy's (SetSourceBuilding, 0x45B280). A transporter takes its
    /// own player's only: its container cycle treats any other building as lost [port].
    /// </summary>
    public bool IsRouteSource(Unit building, Unit unit) =>
        building is { IsAlive: true, UnderConstruction: false } && building.Stats.Structure?.Role == StructureRole.Mine &&
        building.Owner != NeutralOwner && !AreHostile(unit.Owner, building.Owner) &&
        (unit.Stats.Harvest?.Mode != HarvestMode.Carry || building.Owner == unit.Owner);

    /// <summary>
    /// A refinery or transport base a unit may unload at: alive, finished, not an enemy's (SetDestinationBuilding, 0x45B450);
    /// transporters not at one fed through a sluice, and at their own player's only (as for the mine).
    /// </summary>
    public bool IsRouteDestination(Unit building, Unit unit) =>
        building is { IsAlive: true, UnderConstruction: false } && building.Stats.Structure is { Role: StructureRole.Refinery } s &&
        (unit.Stats.Harvest?.Mode != HarvestMode.Carry || (!s.Sluice && building.Owner == unit.Owner)) &&
        building.Owner != NeutralOwner && !AreHostile(unit.Owner, building.Owner);

    /// <summary>
    /// The mine (<paramref name="source"/>) or refinery of a unit with a route: the one it keeps while it is still there,
    /// otherwise the nearest the script finds, which it keeps from now on (0x412F80: own buildings, switched-on ones first, then
    /// the nearest). Null when there is none.
    /// </summary>
    private Unit? RouteBuilding(Unit unit, bool source)
    {
        var kept = Find(source ? unit.RouteSource : unit.RouteDestination);
        if (kept != null && (source ? IsRouteSource(kept, unit) : IsRouteDestination(kept, unit)))
            return kept;
        Unit? best = null;
        var bestDistance = long.MaxValue;
        var bestWorking = false;
        foreach (var building in _units)
        {
            if (building.Owner != unit.Owner || !(source ? IsRouteSource(building, unit) : IsRouteDestination(building, unit)))
                continue;
            var working = building.HasPower;
            var d = PlaceDistance(unit, building);
            if ((working && !bestWorking) || (working == bestWorking && d < bestDistance))
            {
                best = building;
                bestDistance = d;
                bestWorking = working;
            }
        }

        if (source)
            unit.RouteSource = best?.Id ?? 0;
        else
            unit.RouteDestination = best?.Id ?? 0;
        return best;
    }

    /// <summary>
    /// Sets out for a building of the transporter's route; with both its loading points blocked it waits and tries again (it keeps
    /// its building, as the original's script does).
    /// </summary>
    private void SetOutOrWait(Unit unit, Unit building, HarvestState trip)
    {
        if (CanServe(unit, building))
        {
            SetOut(unit, building, trip);
            return;
        }

        unit.HarvestTargetId = building.Id;
        unit.Harvest = HarvestState.Idle;
        unit.Order = UnitOrder.Harvest;
        unit.RepathCountdown = RepathInterval;
    }

    /// <summary>
    /// Whether a harvester with a point may take ore on <paramref name="cell"/>: within 12 cells of its point or 10 of its refinery.
    /// The original measures the 10 cells from the refinery's unloading point (Harvester.eco); the port measures from the refinery's
    /// anchor cell [port]: the loading point is chosen anew each time (SimWorld.Containers), so there is no fixed cell to measure from.
    /// </summary>
    private bool InHarvestReach(Unit unit, (int X, int Y) point, (int X, int Y) cell)
    {
        if (CellDistance(point, cell) <= HarvestPointReach)
            return true;
        return Find(unit.RouteDestination) is { } refinery && IsRouteDestination(refinery, unit) &&
               CellDistance(refinery.Position.Cell, cell) <= HarvestRefineryReach;
    }

    /// <summary>The original's distance in cells: the larger axis difference plus half the smaller (0x537110).</summary>
    private static int CellDistance((int X, int Y) a, (int X, int Y) b)
    {
        int dx = System.Math.Abs(a.X - b.X), dy = System.Math.Abs(a.Y - b.Y);
        return dx >= dy ? dx + dy / 2 : dy + dx / 2;
    }
}
