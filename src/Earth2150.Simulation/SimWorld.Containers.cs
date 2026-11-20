using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// ED's container cycle, as the original's carrier script (units\Carrier.eco) and engine run it (Earth2150.exe 0x459C50,
/// 0x45A720, 0x423670-0x423850, 0x4260A0, 0x426580, 0x42E850; docs/roadmap/economy.md "Containers"):
/// <list type="bullet">
/// <item>A mine holds one container. It starts the next when that one is taken: TickPerContainer, then the crane runs the
/// new container out (<see cref="StructureStats.CraneTicks"/>). A transporter can take it only when the crane has stopped.</item>
/// <item>A transporter carries one container. It drives to a loading point (TR1 and TR2 in turn, the other when that one is
/// blocked, TR3 for aircraft), turns its back to the container and waits for its turn: a mine or refinery serves one
/// transporter at a time. The grabber runs down, takes the container and runs up; it unloads the same way backwards.</item>
/// <item>A refinery takes a container in (<see cref="StructureStats.CraneTicks"/>) before it counts it as waiting, then
/// smelts one after the other and pays while it smelts.</item>
/// </list>
/// The port has no orders for a transporter's mine and refinery yet (issue #6), so it picks them anew on every trip.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>A transporter keeps a mine or refinery to itself this long at the most (0x4236E0, 0x4237E0): one that is shot there frees it.</summary>
    private const int ContainerLockTicks = 400;

    // ---------------------------------------------------------------- mines and refineries

    private void UpdateMine(Unit mine, StructureStats s, Fix power)
    {
        if (mine.CraneTicks > 0)
        {
            if (mine.HasPower)
                mine.CraneTicks--;
            return;
        }

        if (mine.Containers >= s.Storage)
            return;
        var ticks = Fix.FromInt(s.TicksPerContainer);
        if (mine.WorkProgress < ticks)
            mine.WorkProgress += power;
        if (mine.WorkProgress < ticks || Resources.Take(mine.Position.Cell.X, mine.Position.Cell.Y, MineRadius, OreTakenPerContainer) <= 0)
            return;
        mine.Containers++;
        mine.WorkProgress = Fix.Zero;
        mine.CraneTicks = s.CraneTicks;
    }

    private void UpdateRefinery(Unit refinery, StructureStats s)
    {
        if (!refinery.HasPower)
            return;
        // Smelting before the crane, as 0x426580 pays before it runs the crane: a container the crane brings in pays from the next tick.
        if (refinery.Containers > 0)
            Smelt(refinery, s);
        if (refinery.CraneTicks > 0 && --refinery.CraneTicks == 0)
            refinery.Containers++;
    }

    /// <summary>
    /// One tick of smelting (0x426580): a container pays CreditsPerContainer / SmeltTicks on each of its SmeltTicks ticks, then,
    /// one tick later, what that left of the whole (nothing when SmeltTicks divides it) and is done. <see cref="Unit.WorkProgress"/>
    /// counts the ticks paid.
    /// </summary>
    private void Smelt(Unit refinery, StructureStats s)
    {
        var ticks = System.Math.Max(s.SmeltTicks, 1);
        var share = CreditsPerContainer / ticks;
        var paid = refinery.WorkProgress.FloorToInt();
        if (paid < ticks)
        {
            refinery.WorkProgress = Fix.FromInt(paid + 1);
            if (share != 0)
                Earn(refinery, share, 0);
            return;
        }

        refinery.WorkProgress = Fix.Zero;
        refinery.Containers--;
        Earn(refinery, CreditsPerContainer - share * ticks, CreditsPerContainer);
    }

    /// <summary>Whether a mine or refinery is free for a transporter: nobody has it, or the one who took it has had it too long.</summary>
    private bool ContainerLockFree(Unit building)
    {
        if (building.ContainerLockHolder == 0)
            return true;
        if (Tick <= building.ContainerLockTick + ContainerLockTicks)
            return false;
        building.ContainerLockHolder = 0;
        building.ContainerLockTick = 0;
        return true;
    }

    private bool ContainerReady(Unit mine) => mine.Containers > 0 && mine.CraneTicks == 0 && ContainerLockFree(mine);

    private bool RefineryFree(Unit refinery) => refinery.CraneTicks == 0 && ContainerLockFree(refinery);

    // ---------------------------------------------------------------- transporters

    private void UpdateCarrier(Unit unit, HarvestStats h)
    {
        switch (unit.Harvest)
        {
            case HarvestState.Idle:
                // A trip that ended short (it stopped short of units waiting there, SimWorld.Cells) sets out again a second later
                // at the soonest: in a queue out of reach it planned its way again every other tick. That wait ends as soon as the mine
                // or refinery the trip went for is lost. Without a harvest order the countdown is the stand-by's (StandBy: nothing to
                // drive to), which a transporter waits out; a new harvest order clears it (ApplyCommand).
                if (unit.RepathCountdown > 0)
                {
                    if (unit.Order != UnitOrder.Harvest || !Lost(Find(unit.HarvestTargetId), unit))
                    {
                        unit.RepathCountdown--;
                        break;
                    }

                    unit.RepathCountdown = 0;
                }

                if (unit.Containers > 0)
                    GoToContainerRefinery(unit);
                else
                    GoToMine(unit);
                break;

            case HarvestState.ToSource when !unit.StepActive && (unit.Path.Count == 0 || AtLoadingPoint(unit)):
                ArriveAtBuilding(unit, HarvestState.Loading);
                break;

            case HarvestState.ToRefinery when !unit.StepActive && (unit.Path.Count == 0 || AtLoadingPoint(unit)):
                ArriveAtBuilding(unit, HarvestState.Unloading);
                break;

            case HarvestState.Loading:
                LoadContainer(unit, h);
                break;

            case HarvestState.Unloading:
                UnloadContainer(unit, h);
                break;
        }
    }

    /// <summary>
    /// Picks the mine for the next trip: the nearest with a container, else the nearest with power that still has ore, else
    /// the nearest that still has ore. Mined-out mines are left out: the original's transporter would wait at one for good.
    /// </summary>
    private Unit? PickMine(Unit unit)
    {
        Unit? ready = null, powered = null, unpowered = null;
        Fix readyDistance = Fix.MaxValue, poweredDistance = Fix.MaxValue, unpoweredDistance = Fix.MaxValue;
        foreach (var mine in _units)
        {
            if (!mine.IsAlive || mine.Owner != unit.Owner || mine.UnderConstruction || mine.Stats.Structure?.Role != StructureRole.Mine)
                continue;
            if (mine.Containers > 0)
                Closer(unit, mine, ref ready, ref readyDistance);
            else if (MineCanProduce(mine))
            {
                if (mine.HasPower)
                    Closer(unit, mine, ref powered, ref poweredDistance);
                else
                    Closer(unit, mine, ref unpowered, ref unpoweredDistance);
            }
        }

        return ready ?? powered ?? unpowered;
    }

    /// <summary>Takes a building that is nearer than the best so far, if the transporter can load or unload there.</summary>
    private void Closer(Unit unit, Unit candidate, ref Unit? best, ref Fix bestDistance)
    {
        var distance = (candidate.Position - unit.Position).LengthSquared;
        if (distance >= bestDistance || !CanServe(unit, candidate))
            return;
        best = candidate;
        bestDistance = distance;
    }

    /// <summary>
    /// Whether a transporter can work at a building: one without loading points from any side (mods; the original's all have
    /// them), one with loading points only there. With both blocked it cannot: the original knows no other way to it.
    /// </summary>
    private bool CanServe(Unit unit, Unit building)
    {
        if (building.Stats.Structure is not { } s || unit.Stats.Movement == MovementClass.Air || (s.Loading1 == null && s.Loading2 == null))
            return true;
        return UsablePoint(unit, building, s.Loading1, s.Loading1Heading) != null || UsablePoint(unit, building, s.Loading2, s.Loading2Heading) != null;
    }

    /// <summary>The most cells <see cref="LoadingCells"/> writes.</summary>
    public const int MaxLoadingCells = 2;

    /// <summary>
    /// The cells where transporters would stand at a building placed so, written to <paramref name="cells"/>; returns how many.
    /// 0 for a building no transporter works at: anything but a mine or refinery, a refinery fed through a sluice, a mod's
    /// building without points. For the computer players' choice of a site and of a refinery.
    /// </summary>
    public static int LoadingCells(UnitStats stats, (int X, int Y) anchor, int heading, Span<(int X, int Y)> cells)
    {
        if (stats.Structure is not ({ Role: StructureRole.Mine } or { Role: StructureRole.Refinery, Sluice: false }) || stats.Structure is not { } s)
            return 0;
        var count = 0;
        if (s.Loading1 is { } first)
            cells[count++] = PointOf(first);
        if (s.Loading2 is { } second)
            cells[count++] = PointOf(second);
        return count;

        (int X, int Y) PointOf((int X, int Y) offset)
        {
            var (ox, oy) = Turn(offset, heading);
            return (anchor.X + ox, anchor.Y + oy);
        }
    }

    private void GoToMine(Unit unit)
    {
        if (unit.RouteSet)
        {
            // A route: its own mine, or the nearest the script finds, kept from now on (SimWorld.Routes).
            if (RouteBuilding(unit, source: true) is { } own)
                SetOutOrWait(unit, own, HarvestState.ToSource);
            else
                StandBy(unit);
            return;
        }

        if (PickMine(unit) is { } mine)
            SetOut(unit, mine, HarvestState.ToSource);
        else
            StandBy(unit);
    }

    private void GoToContainerRefinery(Unit unit)
    {
        if (unit.RouteSet)
        {
            if (RouteBuilding(unit, source: false) is { } own)
                SetOutOrWait(unit, own, HarvestState.ToRefinery);
            else
                StandBy(unit);
            return;
        }

        Unit? best = null;
        var bestDistance = Fix.MaxValue;
        foreach (var building in _units)
        {
            if (building.IsAlive && building.Owner == unit.Owner && !building.UnderConstruction && building.Stats.Structure is { Role: StructureRole.Refinery, Sluice: false })
                Closer(unit, building, ref best, ref bestDistance);
        }

        if (best != null)
            SetOut(unit, best, HarvestState.ToRefinery);
        else
            StandBy(unit);
    }

    /// <summary>Nothing to drive to: it looks again a second later.</summary>
    private static void StandBy(Unit unit)
    {
        unit.Order = UnitOrder.Idle;
        unit.RepathCountdown = RepathInterval;
    }

    private void SetOut(Unit unit, Unit building, HarvestState trip)
    {
        unit.HarvestTargetId = building.Id;
        if (LoadingPoint(unit, building) is { } point)
        {
            unit.HarvestCell = point.Cell;
            unit.HarvestFacing = point.Facing;
        }
        else
        {
            // No points on this building (see CanServe): any side will do.
            unit.HarvestCell = ApproachCell(unit.Position, building, unit.Stats.Movement);
            unit.HarvestFacing = -1;
        }

        PlanPath(unit, unit.HarvestCell, building.Layer); // from a tunnel by way of a lift
        unit.Harvest = trip;
        unit.Order = UnitOrder.Harvest;
    }

    /// <summary>
    /// The point a transporter loads or unloads at (0x42E850): aircraft TR3; vehicles TR1 and TR2 in turn, the other one when
    /// this one is blocked. Null: the building has none the transporter can get to.
    /// </summary>
    private ((int X, int Y) Cell, int Facing)? LoadingPoint(Unit unit, Unit building)
    {
        if (building.Stats.Structure is not { } s)
            return null;
        if (unit.Stats.Movement == MovementClass.Air)
            return s.LoadingAir is { } air ? PointOf(building, air, s.LoadingAirHeading) : null;
        var second = building.NextLoadingPoint;
        building.NextLoadingPoint = !second;
        return UsablePoint(unit, building, second ? s.Loading2 : s.Loading1, second ? s.Loading2Heading : s.Loading1Heading)
               ?? UsablePoint(unit, building, second ? s.Loading1 : s.Loading2, second ? s.Loading1Heading : s.Loading2Heading);
    }

    private ((int X, int Y) Cell, int Facing)? UsablePoint(Unit unit, Unit building, (int X, int Y)? offset, int heading)
    {
        if (offset is not { } o)
            return null;
        var point = PointOf(building, o, heading);
        var (x, y) = point.Cell;
        var movement = unit.Stats.Movement;
        if (!NavFor(building.Layer).IsPassable(x, y, movement))
            return null;
        if (unit.Layer != building.Layer)
            return point; // the way there leads over a lift; the regions of a layer say nothing about it
        var area = ReachableArea(unit.Position.Cell, movement, building.Layer);
        return area == 0 || PathfinderFor(building.Layer).Region(x, y, movement, out _) == area ? point : null;
    }

    private static ((int X, int Y) Cell, int Facing) PointOf(Unit building, (int X, int Y) offset, int heading)
    {
        var (ox, oy) = Turn(offset, building.Heading);
        var (ax, ay) = building.Position.Cell;
        // The slot's heading turns with the building and snaps to an eighth of a turn as in 0x42E850: 15 of 32 units and more round up.
        var facing = (building.Heading + heading) >> 8 & 0xFF;
        facing = (facing & 0x1F) >= 15 ? (facing & 0xE0) + 32 : facing & 0xE0;
        return ((ax + ox, ay + oy), (facing & 0xFF) << 8);
    }

    private bool AtLoadingPoint(Unit unit) =>
        unit.Position.Cell == unit.HarvestCell && Find(unit.HarvestTargetId) is { } building && building.Layer == unit.Layer;

    /// <summary>A mine or refinery a transporter cannot go on with: it is gone or has changed hands.</summary>
    private static bool Lost(Unit? building, Unit unit) => building is not { IsAlive: true } || building.Owner != unit.Owner;

    private void ArriveAtBuilding(Unit unit, HarvestState work)
    {
        var building = Find(unit.HarvestTargetId);
        var lost = Lost(building, unit);
        var there = !lost && (AtLoadingPoint(unit) || (unit.HarvestFacing < 0 && unit.Layer == building!.Layer && IsNear(unit, building)));
        unit.Path.Clear();
        unit.Harvest = there ? work : HarvestState.Idle;
        unit.Grab = GrabPhase.None;
        if (!there && !lost)
            unit.RepathCountdown = RepathInterval;
    }

    /// <summary>
    /// An air transporter (Thor) goes down over TR3 before it turns and its grabber runs, for loading and unloading alike (states 0x19
    /// and 0x21 of 0x459C50): the "land" mode with the building's + TR3's height (0x4A8FC0) takes it band by band to the lowest free
    /// band over the point, without a ground cell (SimWorld.Landing, <see cref="AirPhase.PadDescending"/>). True when it is down, and
    /// always for vehicles. It leaves the pad phase with its next trip, or when the harvest order ends (SimWorld.Landing).
    /// </summary>
    private static bool DownOverLoadingPoint(Unit unit)
    {
        if (unit.Stats.Movement != MovementClass.Air || unit.AirPhase == AirPhase.OnPad)
            return true;
        if (unit.AirPhase != AirPhase.PadDescending)
        {
            unit.AirPhase = AirPhase.PadDescending;
            unit.AirTimer = 0;
        }

        return false;
    }

    /// <summary>
    /// Turns to the loading point's heading at the chassis' turn rate (binary-angle units a second, as builders and gunships
    /// turn on the spot); true when it stands that way (or the point has none).
    /// </summary>
    private static bool FaceLoadingPoint(Unit unit)
    {
        if (!DownOverLoadingPoint(unit))
            return false;
        if (unit.HarvestFacing < 0 || unit.Heading == unit.HarvestFacing)
            return true;
        unit.Heading = BinaryAngle.TurnTowards(unit.Heading, unit.HarvestFacing, System.Math.Max(unit.TurnRate / TicksPerSecond, 1));
        return unit.Heading == unit.HarvestFacing;
    }

    private void LoadContainer(Unit unit, HarvestStats h)
    {
        var mine = Find(unit.HarvestTargetId);
        if (Lost(mine, unit))
        {
            EndGrab(unit);
            unit.Harvest = HarvestState.Idle;
            return;
        }

        switch (unit.Grab)
        {
            case GrabPhase.None:
                if (!FaceLoadingPoint(unit))
                    return;
                if (!ContainerReady(mine!))
                {
                    // Its ore is gone and nothing is left on the crane: look for a mine that still produces. One the route keeps is
                    // waited at for good, as the original's transporter does (SimWorld.Routes).
                    if (mine!.Containers == 0 && !MineCanProduce(mine) && !(unit.RouteSet && unit.RouteSource == mine.Id))
                        unit.Harvest = HarvestState.Idle;
                    return;
                }

                StartGrab(unit, mine!, h.GrabDownTicks);
                return;

            case GrabPhase.ToHandOver:
                RunGrabber(unit);
                return;

            case GrabPhase.AtHandOver:
                ReleaseBuilding(unit); // the next transporter may start while this one's grabber runs back (state 0x1D)
                if (mine!.Containers > 0)
                {
                    mine.Containers--;
                    unit.Containers++;
                }

                unit.Grab = GrabPhase.FromHandOver;
                unit.GrabTicks = h.GrabUpTicks;
                return;

            case GrabPhase.FromHandOver:
                if (RunGrabber(unit))
                    return;
                EndGrab(unit);
                unit.Harvest = HarvestState.Idle;
                return;
        }
    }

    /// <summary>
    /// One tick of a grabber's run (0x45C030): the next frame while frames are left, true; on its last frame it reports the run
    /// done, false, one tick after that frame. A run to the hand-over then waits there: the container changes hands on the next
    /// tick (states 0x1C-0x1D and 0x24-0x25 of 0x459C50).
    /// </summary>
    private static bool RunGrabber(Unit unit)
    {
        if (unit.GrabTicks > 0)
        {
            unit.GrabTicks--;
            return true;
        }

        if (unit.Grab == GrabPhase.ToHandOver)
            unit.Grab = GrabPhase.AtHandOver;
        return false;
    }

    private void UnloadContainer(Unit unit, HarvestStats h)
    {
        var refinery = Find(unit.HarvestTargetId);
        if (Lost(refinery, unit) || (unit.Containers == 0 && unit.Grab != GrabPhase.FromHandOver))
        {
            EndGrab(unit);
            unit.Harvest = HarvestState.Idle;
            return;
        }

        switch (unit.Grab)
        {
            case GrabPhase.None:
                if (!FaceLoadingPoint(unit) || !RefineryFree(refinery!))
                    return;
                StartGrab(unit, refinery!, h.GrabUpTicks);
                return;

            case GrabPhase.ToHandOver:
                RunGrabber(unit);
                return;

            case GrabPhase.AtHandOver:
                if (refinery!.CraneTicks > 0)
                    return; // the crane is busy with another's container (a claim that ran out): the container waits on the grabber
                ReleaseBuilding(unit); // as at a mine (state 0x25)
                unit.Containers--;
                var crane = refinery.Stats.Structure?.CraneTicks ?? 0;
                refinery.CraneTicks = crane;
                if (crane == 0)
                    refinery.Containers++;
                unit.Grab = GrabPhase.FromHandOver;
                unit.GrabTicks = h.GrabDownTicks;
                return;

            case GrabPhase.FromHandOver:
                if (RunGrabber(unit))
                    return;
                EndGrab(unit);
                unit.Harvest = HarvestState.Idle;
                return;
        }
    }

    /// <summary>Takes the building and starts the grabber's first run on its first frame (0x45BFC0, 0x45C070).</summary>
    private void StartGrab(Unit unit, Unit building, int ticks)
    {
        building.ContainerLockHolder = unit.Id;
        building.ContainerLockTick = Tick;
        unit.Grab = GrabPhase.ToHandOver;
        unit.GrabTicks = ticks;
    }

    /// <summary>The grabber is done, or the transporter was ordered away: its mine or refinery is free again, if it still has it.</summary>
    private void EndGrab(Unit unit)
    {
        ReleaseBuilding(unit);
        unit.Grab = GrabPhase.None;
        unit.GrabTicks = 0;
    }

    /// <summary>Frees the transporter's mine or refinery, if it still has it (0x423840).</summary>
    private void ReleaseBuilding(Unit unit)
    {
        if (Find(unit.HarvestTargetId) is { } building && building.ContainerLockHolder == unit.Id)
        {
            building.ContainerLockHolder = 0;
            building.ContainerLockTick = 0;
        }
    }
}
