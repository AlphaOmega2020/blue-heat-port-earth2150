using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Platoons on the move (issue #10). An order to a whole platoon is not a set of loose unit orders: one path is
/// searched for the group and handed out in chunks. The first member that is under the platoon's control sets the pace;
/// whenever it reaches the end of a chunk the next one is searched from there, and the members follow the same steps from
/// their own cells (or find their own way to their places when they have fallen behind or the steps do not suit them).
/// There is no waiting for the slow, as in the original. At the end of the move, and after Stop, Rotate and Form, the
/// members that are not at their places step to them. Searches use Weighted A* (<see cref="PlatoonPathWeight"/>). Rules of
/// the original: docs/formats/ECO.md, "Platoons in the engine"; where the port differs it is said here.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>
    /// Weight of the heuristic, in percent, of the searches done for platoons (Weighted A*: far fewer cells expanded than
    /// plain A*, at the price of a path that may be up to half as long again). Units outside platoons keep plain A*.
    /// </summary>
    public const int PlatoonPathWeight = 150;
    /// <summary>A member within this many cells of where the chunk expects it may follow the shared steps; farther it finds its own way.</summary>
    private const int PlatoonSyncCells = 2;
    /// <summary>A platoon at rest looks this often (ticks) for members that are not at their places.</summary>
    private const int PlatoonRecheckInterval = 20;
    private const int PlatoonFormTimeout = 30 * TicksPerSecond;
    /// <summary>How many times after an order a platoon at rest sends members that were shoved more than a cell off their places back (the original does it on every tick; the port stops so that a crowded place cannot make them dance for ever).</summary>
    private const int PlatoonMaxSettles = 6;
    /// <summary>Longest wait for the pace setter (ticks ahead of now); a restored snapshot is cut to the same, so a long chunk saves and loads alike.</summary>
    private const int PlatoonMaxWait = 10 * 60 * TicksPerSecond;

    /// <summary>The platoons in id order: the tick, the hash, snapshots and <see cref="Platoons"/> go through them in this order.</summary>
    private readonly List<Platoon> _platoonOrder = [];
    /// <summary>Platoons the command being applied names with every member (see <see cref="NotePlatoonOrder"/>); <c>Renewed</c>: same order again.</summary>
    private readonly List<(Platoon Platoon, bool Renewed)> _orderedPlatoons = [];
    private readonly List<Unit?> _platoonUnits = [];
    private readonly List<(int X, int Y)> _platoonPath = [];

    private void RebuildPlatoonOrder()
    {
        _platoonOrder.Clear();
        foreach (var platoon in _platoons.Values)
            _platoonOrder.Add(platoon);
        _platoonOrder.Sort(PlatoonsById); // the dictionary's order is no rule: every peer goes through the platoons by id
    }

    private static readonly Comparison<Platoon> PlatoonsById = (a, b) => a.Id.CompareTo(b.Id);

    // ---------------------------------------------------------------- orders

    private bool IsOrderedPlatoonMember(Unit unit)
    {
        if (unit.PlatoonId == 0)
            return false;
        foreach (var (platoon, _) in _orderedPlatoons)
        {
            if (platoon.Id == unit.PlatoonId)
                return true;
        }

        return false;
    }

    /// <summary>Takes the members of the platoons that got the order as a whole out of a unit list (the platoon moves them).</summary>
    private void DropOrderedPlatoonMembers(List<Unit> units)
    {
        if (_orderedPlatoons.Count == 0)
            return;
        for (var i = units.Count - 1; i >= 0; i--)
        {
            if (IsOrderedPlatoonMember(units[i]))
                units.RemoveAt(i);
        }
    }

    private void StartPlatoonMoves(int x, int y, int layer, bool attackMove)
    {
        foreach (var (platoon, renewed) in _orderedPlatoons)
        {
            // The computer player renews its attack-moves every second: the march goes on.
            if (renewed && attackMove && platoon.Motion == PlatoonMotion.Moving)
                continue;
            StartPlatoonMove(platoon, x, y, layer, attackMove);
        }
    }

    private void BeginFormingOrdered()
    {
        foreach (var (platoon, _) in _orderedPlatoons)
            BeginForming(platoon);
    }

    /// <summary>The order to move (or attack-move) to a cell: the leader's place goes there, the others stand around it as they are laid out.</summary>
    private void StartPlatoonMove(Platoon platoon, int tx, int ty, int layer, bool attackMove, bool ownOrder = true)
    {
        // ownOrder: false when the platoon sends itself (chasing a target): members set apart or busy are left as they are.
        layer = PlatoonLayer(layer);
        var nav = NavFor(layer);
        platoon.GoalCell = (System.Math.Clamp(tx, 0, nav.Width - 1), System.Math.Clamp(ty, 0, nav.Height - 1));
        platoon.GoalLayer = layer;
        platoon.MoveFlags = PlatoonMoveFlags.None;
        platoon.ChunkCount = 0;
        platoon.Settles = 0;
        var members = platoon.MembersInternal;
        var individual = platoon.Kind == PlatoonKind.Air || platoon.Has(PlatoonFlags.FreeUnits);
        for (var i = 0; i < members.Count; i++)
        {
            if (!ownOrder && (Find(members[i].UnitId) is not { } held || !UnderPlatoonControl(members[i], held)))
                continue;
            members[i] = members[i] with { Flags = PlatoonMemberFlags.None };
            if (Find(members[i].UnitId) is not { IsAlive: true } unit)
                continue;
            if (IsRearmingOverWorkingPad(unit))
                continue; // rearming over a working pad (SimWorld.Rearm): it refuses the order and goes on afterwards
            var slot = PlatoonSlot(platoon.GoalCell, members[i]);
            // A member already fighting its way on an attack-move goes on fighting (as loose units do).
            var fighting = attackMove && unit is { AttackMoving: true, Order: UnitOrder.Attack } && Find(unit.AttackOrderTargetId) is { IsAlive: true };
            if (attackMove)
            {
                unit.AttackMoveGoal = slot;
                unit.AttackMoveLayer = layer;
            }

            if (fighting)
                continue;
            unit.AttackOrderTargetId = 0;
            unit.AutoHarvest = false;
            unit.Harvest = HarvestState.Idle;
            unit.AttackMoving = attackMove;
            unit.Order = UnitOrder.Move;
            if (individual)
            {
                PlanPath(unit, slot, layer, weighted: true);
                members[i] = members[i] with { Flags = PlatoonMemberFlags.Placed | PlatoonMemberFlags.PathValid };
            }
            else
            {
                unit.Path.Clear();
                unit.PathIndex = 0;
            }
        }

        if (individual)
        {
            platoon.Motion = PlatoonMotion.Holding;
            return;
        }

        platoon.ChunkStart = platoon.ChunkEnd = LeaderPlace(platoon);
        platoon.Deadline = Tick; // the first chunk is handed out in this tick's platoon step
        platoon.Motion = PlatoonMotion.Moving;
    }

    /// <summary>
    /// The layer a platoon marches to: the surface, or below it where there are tunnels. A command from another peer may name
    /// any number; the live platoon and the restored one keep the same (SimWorld.Platoons, RestorePlatoons).
    /// </summary>
    private int PlatoonLayer(int layer) => HasUnderground ? layer & 1 : SurfaceLayer;

    /// <summary>Stop, Rotate and Form at rest: every member that is not at its place (around the leader) steps to it.</summary>
    private void BeginForming(Platoon platoon, bool keepDetached = false)
    {
        if (platoon.Motion == PlatoonMotion.None)
            return;
        var members = platoon.MembersInternal;
        var leaderIndex = -1;
        for (var i = 0; i < members.Count; i++)
        {
            if (Find(members[i].UnitId) is { IsAlive: true })
            {
                leaderIndex = i;
                break;
            }
        }

        if (leaderIndex < 0)
            return;
        var leader = Find(members[leaderIndex].UnitId)!;
        var cell = leader.Position.Cell;
        platoon.GoalCell = (cell.X - members[leaderIndex].Dx, cell.Y - members[leaderIndex].Dy);
        platoon.GoalLayer = leader.Layer;
        platoon.MoveFlags = PlatoonMoveFlags.None;
        platoon.ChunkCount = 0;
        platoon.Settles = 0;
        for (var i = 0; i < members.Count; i++)
            members[i] = members[i] with { Flags = keepDetached ? members[i].Flags & PlatoonMemberFlags.Detached : PlatoonMemberFlags.None };
        FormPlatoon(platoon, onlyUnplaced: false);
    }

    /// <summary>Attack and enter orders: the units act on their own and the platoon no longer keeps them in shape.</summary>
    private void FreePlatoon(Platoon platoon)
    {
        if (platoon.Motion == PlatoonMotion.None)
            return;
        platoon.Motion = PlatoonMotion.Holding;
        var members = platoon.MembersInternal;
        for (var i = 0; i < members.Count; i++)
            members[i] = members[i] with { Flags = PlatoonMemberFlags.None };
    }

    // ---------------------------------------------------------------- the platoon step

    private void UpdatePlatoons()
    {
        StartNextPlatoonOrders(); // orders of the platoons' lists (SimWorld.Platoons)
        for (var i = 0; i < _platoonOrder.Count; i++)
            UpdatePlatoon(_platoonOrder[i]);
    }

    /// <summary>A member the platoon moves: alive, with no order of its own, not fighting, not disabled, not on its way to a landing zone.</summary>
    private bool UnderPlatoonControl(in PlatoonMember member, Unit unit) =>
        unit.IsAlive && (member.Flags & PlatoonMemberFlags.Detached) == 0 && unit.Order is UnitOrder.Idle or UnitOrder.Move && !unit.IsDisabled &&
        !(_travelling.Count > 0 && _travelling.ContainsKey(unit.Id));

    private const PlatoonMemberFlags StateFlags = PlatoonMemberFlags.Arrived | PlatoonMemberFlags.PathValid | PlatoonMemberFlags.Blocked |
                                                  PlatoonMemberFlags.OnPlatoonPath | PlatoonMemberFlags.Placed;

    private void UpdatePlatoon(Platoon platoon)
    {
        if (platoon.Motion == PlatoonMotion.None)
            return;
        var members = platoon.MembersInternal;
        _platoonUnits.Clear();
        int pacer = -1, controlled = 0, arrived = 0;
        bool allIdle = true, anyUnplaced = false;
        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            var unit = Find(member.UnitId);
            if (unit == null || !UnderPlatoonControl(member, unit))
            {
                // Out of the platoon's hands (fighting, an order of its own, disabled): it rejoins when it is idle again.
                _platoonUnits.Add(null);
                if ((member.Flags & StateFlags) != 0)
                    members[i] = member with { Flags = member.Flags & ~StateFlags };
                continue;
            }

            _platoonUnits.Add(unit);
            controlled++;
            pacer = pacer < 0 ? i : pacer;
            var flags = member.Flags & ~(PlatoonMemberFlags.Arrived | PlatoonMemberFlags.Blocked);
            if ((flags & PlatoonMemberFlags.PathValid) != 0 && unit.Path.Count == 0 && unit.LiftTicks == 0)
            {
                flags |= PlatoonMemberFlags.Arrived;
                arrived++;
            }

            if (unit.Order != UnitOrder.Idle)
                allIdle = false;
            if ((flags & PlatoonMemberFlags.Placed) == 0)
                anyUnplaced = true;
            if (flags != member.Flags)
                members[i] = member with { Flags = flags };
        }

        if (controlled == 0)
            return;

        switch (platoon.Motion)
        {
            case PlatoonMotion.Moving:
            {
                var pacerArrived = (members[pacer].Flags & PlatoonMemberFlags.Arrived) != 0;
                if (pacerArrived && (platoon.MoveFlags & PlatoonMoveFlags.FinalChunk) != 0)
                {
                    FinishPlatoonMove(platoon);
                    break;
                }

                if (pacerArrived || Tick >= platoon.Deadline)
                {
                    HandOverChunk(platoon, pacer, pacerArrived);
                }
                else
                {
                    // Members that have no path yet (new, back from a fight) catch up with the chunk.
                    for (var i = 0; i < members.Count; i++)
                    {
                        if (_platoonUnits[i] is { } unit && (members[i].Flags & PlatoonMemberFlags.PathValid) == 0)
                            TakeChunk(platoon, i, unit);
                    }
                }

                HoldBlockedMembers(platoon);
                break;
            }

            case PlatoonMotion.Forming:
                if (arrived == controlled || Tick >= platoon.Deadline)
                    platoon.Motion = PlatoonMotion.Holding;
                break;

            case PlatoonMotion.Holding:
                // Members that were away (a fight, an order of their own that is over) come back to their places.
                if (allIdle && (Tick + platoon.Id) % PlatoonRecheckInterval == 0)
                {
                    if (anyUnplaced)
                        FormPlatoon(platoon, onlyUnplaced: true);
                    else if (platoon.Settles < PlatoonMaxSettles && FormPlatoon(platoon, onlyUnplaced: false, slack: 0))
                        platoon.Settles++; // members shoved out of their places by others coming in are sent back, a few times at most
                }

                break;
        }
    }

    /// <summary>The pace setter reached the end of the chunk (or is late): the next chunk is searched from there and every member takes it.</summary>
    private void HandOverChunk(Platoon platoon, int pacer, bool pacerArrived)
    {
        var members = platoon.MembersInternal;
        var pacerUnit = _platoonUnits[pacer]!;
        if (!pacerArrived)
        {
            // Late: go on from where the pace setter really is.
            var cell = pacerUnit.Position.Cell;
            platoon.ChunkEnd = (cell.X - members[pacer].Dx, cell.Y - members[pacer].Dy);
        }

        PlanPlatoonChunk(platoon, pacerUnit);
        for (var i = 0; i < members.Count; i++)
        {
            if (_platoonUnits[i] is { } unit)
                TakeChunk(platoon, i, unit);
        }
    }

    /// <summary>
    /// Searches the next chunk from <see cref="Platoon.ChunkEnd"/> (the leader's place) to the goal for the weakest
    /// movement class of the platoon. Ways the platoon cannot share (another layer, tunnels, a start where nothing can
    /// stand) are left to the members, each planning its own.
    /// </summary>
    private void PlanPlatoonChunk(Platoon platoon, Unit pacerUnit)
    {
        platoon.ChunkStart = platoon.ChunkEnd;
        platoon.ChunkCount = 0;
        platoon.MoveFlags = PlatoonMoveFlags.None;
        // A new leader's place at the goal may lie beyond the edge (SetLeader keeps every place, the old leader's was cut to the map):
        // nothing can be searched to there, so the goal is cut to the map as well.
        var goalNav = NavFor(platoon.GoalLayer);
        platoon.GoalCell =(System.Math.Clamp(platoon.GoalCell.X, 0, goalNav.Width - 1), System.Math.Clamp(platoon.GoalCell.Y, 0, goalNav.Height - 1));
        var movement = PlatoonMovement(platoon);
        if (!CanShareChunk(platoon, movement))
        {
            platoon.MoveFlags = PlatoonMoveFlags.Individual | PlatoonMoveFlags.FinalChunk;
            var cell = pacerUnit.Position.Cell;
            var distance = System.Math.Max(System.Math.Abs(cell.X - platoon.GoalCell.X), System.Math.Abs(cell.Y - platoon.GoalCell.Y));
            platoon.Deadline = Tick + ChunkTicks(pacerUnit, distance * 2);
            return;
        }

        SearchPlatoonPath(platoon.ChunkEnd, platoon.GoalCell, movement);
        var steps = System.Math.Min(_platoonPath.Count, Platoon.ChunkSteps);
        var previous = platoon.ChunkEnd;
        for (var i = 0; i < steps; i++)
        {
            var next = _platoonPath[i];
            platoon.ChunkCodes[i] = (byte)Platoon.StepCode(next.X - previous.X, next.Y - previous.Y);
            previous = next;
        }

        platoon.ChunkCount = steps;
        platoon.ChunkEnd = previous;
        if (_platoonPath.Count <= Platoon.ChunkSteps)
        {
            platoon.MoveFlags = PlatoonMoveFlags.FinalChunk;
            platoon.GoalCell = previous; // the goal itself, or the closest cell to it that can be reached
        }

        platoon.Deadline = Tick + ChunkTicks(pacerUnit, steps);
    }

    private bool CanShareChunk(Platoon platoon, MovementClass movement)
    {
        if (platoon.GoalLayer != SurfaceLayer)
            return false;
        var start = platoon.ChunkEnd;
        var region = _pathfinder.Region(start.X, start.Y, movement, out _);
        if (region == 0)
            return false; // the leader's place is not somewhere the class can stand
        if (!HasUnderground)
            return true;
        // With tunnels a goal in another region may still be reachable underground, and units below ground cannot share the surface path.
        for (var i = 0; i < _platoonUnits.Count; i++)
        {
            if (_platoonUnits[i] is { Layer: not SurfaceLayer })
                return false;
        }

        return _pathfinder.Region(platoon.GoalCell.X, platoon.GoalCell.Y, movement, out _) == region;
    }

    private static int ChunkTicks(Unit pacer, int steps)
    {
        var speed = pacer.Speed;
        if (speed <= Fix.Zero)
            return 600;
        return System.Math.Min((Fix.FromInt(System.Math.Max(steps, 1) * 3 * TicksPerSecond) / speed).FloorToInt() + 60, PlatoonMaxWait);
    }

    /// <summary>The weakest class: ships stay on water; ground units and hovercraft together walk like ground units.</summary>
    private MovementClass PlatoonMovement(Platoon platoon)
    {
        if (platoon.Kind == PlatoonKind.Naval)
            return MovementClass.Naval;
        foreach (var member in platoon.MembersInternal)
        {
            if (Find(member.UnitId) is { } unit && unit.Stats.Movement == MovementClass.Ground)
                return MovementClass.Ground;
        }

        return MovementClass.Hover;
    }

    private void SearchPlatoonPath((int X, int Y) from, (int X, int Y) to, MovementClass movement)
    {
        _platoonPath.Clear();
        if (Profiler == null)
        {
            _pathfinder.FindPath(from, to, movement, _platoonPath, PlatoonPathWeight);
            return;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var expanded = PathExpansions();
        _pathfinder.FindPath(from, to, movement, _platoonPath, PlatoonPathWeight);
        Profiler.PathTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
        Profiler.PathSearches++;
        Profiler.PathExpanded += PathExpansions() - expanded;
    }

    /// <summary>A member takes the platoon's chunk: the shared steps from its own cell, or its own way to where the chunk ends if it is not where the chunk expects it.</summary>
    private void TakeChunk(Platoon platoon, int index, Unit unit)
    {
        var member = platoon.MembersInternal[index];
        var flags = (member.Flags & ~(PlatoonMemberFlags.Arrived | PlatoonMemberFlags.Blocked | PlatoonMemberFlags.OnPlatoonPath)) | PlatoonMemberFlags.PathValid;
        unit.Order = UnitOrder.Move;
        unit.AttackMoving = platoon.Order == PlatoonOrder.AttackMove;
        if (unit.AttackMoving)
        {
            unit.AttackMoveGoal = PlatoonSlot(platoon.GoalCell, member);
            unit.AttackMoveLayer = platoon.GoalLayer;
        }

        if ((platoon.MoveFlags & PlatoonMoveFlags.Individual) != 0)
            PlanPath(unit, PlatoonSlot(platoon.GoalCell, member), platoon.GoalLayer, weighted: true);
        else if (TranslateChunk(platoon, unit, member))
            flags |= PlatoonMemberFlags.OnPlatoonPath;
        else
            PlanPath(unit, PlatoonSlot(platoon.ChunkEnd, member), platoon.GoalLayer, weighted: true);
        platoon.MembersInternal[index] = member with { Flags = flags };
    }

    /// <summary>Walks the chunk's steps from the unit's own cell into its path; false (path cleared) when it is out of step with the chunk or a step does not suit it.</summary>
    private bool TranslateChunk(Platoon platoon, Unit unit, in PlatoonMember member)
    {
        unit.Path.Clear();
        unit.PathIndex = 0;
        var cell = WayStart(unit); // as for any way (PlanPathCore)
        if (unit.Layer != SurfaceLayer || platoon.GoalLayer != SurfaceLayer ||
            System.Math.Abs(cell.X - (platoon.ChunkStart.X + member.Dx)) > PlatoonSyncCells ||
            System.Math.Abs(cell.Y - (platoon.ChunkStart.Y + member.Dy)) > PlatoonSyncCells ||
            !Nav.IsPassable(cell.X, cell.Y, unit.Stats.Movement))
            return false;
        for (var i = 0; i < platoon.ChunkCount; i++)
        {
            var (dx, dy) = Platoon.StepDelta(platoon.ChunkCodes[i]);
            if (!CanStep(Nav, cell, dx, dy, unit.Stats.Movement))
            {
                unit.Path.Clear();
                return false;
            }

            cell = (cell.X + dx, cell.Y + dy);
            unit.Path.Add(cell);
        }

        // A unit still turning for its start keeps it when the chunk leads on through the cell it reserved (SimWorld.Cells,
        // KeepOrBreakOffTurn); the chunk is walked without pricing cells, so the reservation can stay meanwhile. A pushed member keeps
        // its start whatever the chunk, which is walked from the cell it is pushed to (WayStart).
        if (TurningForStart(unit) && (unit.Path.Count == 0 || unit.Path[0] != unit.StepTo))
            TryBreakOffTurn(unit);
        return true;
    }

    /// <summary>The pathfinder's rule for one step: the target cell is open, and a diagonal step needs both cells beside it open (no corner cutting).</summary>
    private static bool CanStep(NavGrid nav, (int X, int Y) from, int dx, int dy, MovementClass movement) =>
        nav.IsPassable(from.X + dx, from.Y + dy, movement) &&
        (dx == 0 || dy == 0 || DiagonalStepOpen(nav, from, dx, dy, movement));

    /// <summary>The leader walked the last chunk: now everyone who is not at their place goes there.</summary>
    private void FinishPlatoonMove(Platoon platoon)
    {
        platoon.ChunkCount = 0;
        FormPlatoon(platoon, onlyUnplaced: false);
    }

    /// <summary>
    /// Sends the members that are not at their places (the goal cell plus their offset, cut to the map) there. Only with
    /// KeepFormation, for ground and ships, and when the units are not acting on their own. A place nobody can stand on or reach is
    /// given up on, as the original does; there is no search for a free cell nearby.
    /// </summary>
    private bool FormPlatoon(Platoon platoon, bool onlyUnplaced, int slack = 0)
    {
        var members = platoon.MembersInternal;
        var keep = platoon.Has(PlatoonFlags.KeepFormation) && !platoon.Has(PlatoonFlags.FreeUnits) && platoon.Kind != PlatoonKind.Air;
        var moved = false;
        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            if (Find(member.UnitId) is not { } unit || !UnderPlatoonControl(member, unit) || (onlyUnplaced && (member.Flags & PlatoonMemberFlags.Placed) != 0))
                continue;
            var flags = (member.Flags & ~(PlatoonMemberFlags.Arrived | PlatoonMemberFlags.Blocked | PlatoonMemberFlags.OnPlatoonPath)) |
                        PlatoonMemberFlags.Placed | PlatoonMemberFlags.PathValid;
            var slot = PlatoonSlot(platoon.GoalCell, member);
            var here = unit.Position.Cell;
            if (keep && System.Math.Max(System.Math.Abs(here.X - slot.X), System.Math.Abs(here.Y - slot.Y)) > slack && SlotUsable(unit, slot, platoon.GoalLayer))
            {
                unit.AttackMoving = false;
                unit.AttackOrderTargetId = 0;
                unit.Order = UnitOrder.Move;
                PlanPath(unit, slot, platoon.GoalLayer, weighted: true);
                moved = true;
            }

            members[i] = member with { Flags = flags };
        }

        platoon.Motion = moved ? PlatoonMotion.Forming : PlatoonMotion.Holding;
        platoon.Deadline = Tick + PlatoonFormTimeout;
        return moved;
    }

    private bool SlotUsable(Unit unit, (int X, int Y) slot, int layer)
    {
        if (unit.Layer != layer || unit.Stats.Movement == MovementClass.Air)
            return true; // the layered search (tunnels) or the flight decides
        var nav = NavFor(layer);
        if (!nav.InBounds(slot.X, slot.Y) || !nav.IsPassable(slot.X, slot.Y, unit.Stats.Movement))
            return false;
        if (HasUnderground)
            return true; // another region may still be reachable through the tunnels
        var pathfinder = PathfinderFor(layer);
        var from = unit.Position.Cell;
        return pathfinder.Region(slot.X, slot.Y, unit.Stats.Movement, out _) == pathfinder.Region(from.X, from.Y, unit.Stats.Movement, out _);
    }

    /// <summary>A member's place for a leader's place: the offset added and the result cut to the map.</summary>
    private (int X, int Y) PlatoonSlot((int X, int Y) anchor, in PlatoonMember member) =>
        (System.Math.Clamp(anchor.X + member.Dx, 0, Nav.Width - 1), System.Math.Clamp(anchor.Y + member.Dy, 0, Nav.Height - 1));

    /// <summary>The leader's place now: the cell of the first member that is alive, less its offset.</summary>
    private (int X, int Y) LeaderPlace(Platoon platoon)
    {
        foreach (var member in platoon.MembersInternal)
        {
            if (Find(member.UnitId) is { IsAlive: true } unit)
            {
                var cell = unit.Position.Cell;
                return (cell.X - member.Dx, cell.Y - member.Dy);
            }
        }

        return platoon.GoalCell;
    }

    /// <summary>
    /// A member that is about to step on the cell a member ahead of it (lower in the list) is still walking off waits one
    /// tick instead of shoving it. Nobody waits for a member that has arrived, and the order of the list rules out waiting in a circle.
    /// </summary>
    private void HoldBlockedMembers(Platoon platoon)
    {
        var members = platoon.MembersInternal;
        for (var j = 1; j < members.Count; j++)
        {
            if (_platoonUnits[j] is not { } unit || unit.Path.Count == 0 || unit.PathIndex >= unit.Path.Count || unit.LiftTicks != 0)
                continue;
            var ahead = unit.Path[unit.PathIndex];
            for (var i = 0; i < j; i++)
            {
                if (_platoonUnits[i] is not { } other || other.Path.Count == 0 || other.Layer != unit.Layer || other.Position.Cell != ahead)
                    continue;
                unit.PlatoonHoldTick = Tick;
                members[j] = members[j] with { Flags = members[j].Flags | PlatoonMemberFlags.Blocked };
                break;
            }
        }
    }
}
