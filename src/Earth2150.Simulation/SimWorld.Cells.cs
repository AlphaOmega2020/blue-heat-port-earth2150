using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Cell-by-cell movement and the one-unit-per-cell rule (issue #36). A ground, hover or naval unit stands on one cell, or
/// while it steps holds two: the cell it leaves and the neighbour it entered the step for, as in the original (a moving unit
/// reserves the next cell before it starts, frees the old one when it arrives; Earth2150.exe 0x4A96C0, 0x4AAB10). A cell
/// holds one unit per layer. The grid of who holds what (<see cref="UnitAt"/>) is derived from the units' own state, so it is
/// neither saved nor hashed: it is rebuilt every tick before the units move, and a unit found on a cell another holds
/// (spawned there, or put there by another system) is moved to the nearest free cell. Aircraft hold no cells while they fly:
/// they fly in height bands (SimWorld.Air); a landed one holds its cell (SimWorld.Landing).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Step times count in 1/64 of a tick, like the original's segment lengths (cost / 64).</summary>
    private const int StepUnit = 64;
    /// <summary>A diagonal step takes 11/8 of a straight one (the original's 8 and 11).</summary>
    private const int DiagonalFactor = 11, StraightFactor = 8;
    /// <summary>
    /// Ticks a unit waits for a taken cell before it gives its way up (while nobody in its way steps, see <see cref="BlockedBy"/>).
    /// The port's own rule: the original waits for a moving unit as long as it takes and has no such limit.
    /// </summary>
    private const int MaxWaitTicks = 100;
    /// <summary>Farthest a unit is moved to find a free cell (cells).</summary>
    private const int MaxRelocateRadius = 32;
    /// <summary>
    /// Waypoints a unit may pass in one tick without stepping (a lift's cell twice, a leg it is set down on). A step itself ends on
    /// a later tick at the earliest, so a unit makes one step a tick at most.
    /// </summary>
    private const int MaxStepsPerTick = 4;

    // Who holds each cell, per layer (0 = nobody); the cells set this tick, to clear them cheaply.
    private readonly int[]?[] _unitCells = new int[2][];
    // What holds each cell for the route search, per layer (Pathfinder.UnitKinds: 0 nobody, 1 a moving unit, 2 a standing one, 3 one that cannot be pushed).
    private readonly byte[]?[] _unitKinds = new byte[2][];
    private readonly List<int>[] _unitCellsUsed = [[], []];
    private readonly List<Unit> _displaced = [];
    // The way a unit had before it tried to plan round a unit in its way (DetourAround), to go back to.
    private readonly List<(int X, int Y)> _detourKept = [];
    // The current push search (Unit.PushMark: looked at in it).
    private int _pushSearch;

    /// <summary>
    /// Whether the unit holds cells: ground, hover and naval units, and aircraft that hold a ground cell (landed or spinning up, or
    /// climbing through band 0, <see cref="HoldsGroundCell"/>; SimWorld.Landing), alive.
    /// </summary>
    private static bool HoldsCells(Unit unit) => unit.IsAlive && !unit.IsStructure && (unit.Stats.Movement != MovementClass.Air || HoldsGroundCell(unit));

    /// <summary>The id of the unit holding a cell (standing on it or stepping to or from it), or 0.</summary>
    public int UnitAt(int layer, int x, int y)
    {
        var nav = NavFor(layer);
        var cells = _unitCells[layer & 1];
        return cells != null && nav.InBounds(x, y) && cells.Length == nav.Width * nav.Height ? cells[y * nav.Width + x] : 0;
    }

    private int[] CellsOfLayer(int layer)
    {
        var nav = NavFor(layer);
        var cells = _unitCells[layer & 1];
        if (cells == null || cells.Length != nav.Width * nav.Height)
        {
            cells = _unitCells[layer & 1] = new int[nav.Width * nav.Height];
            _unitKinds[layer & 1] = new byte[nav.Width * nav.Height];
            _unitCellsUsed[layer & 1].Clear();
        }

        return cells;
    }

    /// <summary>The kinds of the units holding the cells of a layer, for the route search (see <see cref="RouteKind"/>).</summary>
    private byte[] KindsOfLayer(int layer)
    {
        CellsOfLayer(layer);
        return _unitKinds[layer & 1]!; // allocated with the cells
    }

    /// <summary>
    /// How a unit holding a cell counts for the route search, as in the original's occupancy (Earth2150.exe 0x4B21D0, priced by the
    /// table at 0x746388): 1 on its way (stepping or with a path), 2 standing, 3 standing where it cannot be pushed.
    /// </summary>
    private byte RouteKind(Unit unit) =>
        unit.Speed <= Fix.Zero || unit.IsDisabled || unit.LiftTicks > 0 || IsLocked(unit) ? (byte)3 : unit.StepActive || unit.Path.Count > 0 ? (byte)1 : (byte)2;

    /// <summary>
    /// The original's prices for a cell a unit holds, added in its route search to the cell's cost (Earth2150.exe 0x566D40, table at
    /// 0x746388): 64 for a moving unit, 256 for a standing one, 4096 for one that cannot be pushed.
    /// </summary>
    private const int RoutePriceMoving = 64, RoutePriceStanding = 256, RoutePriceLocked = 4096;
    /// <summary>The cell cost the prices are weighed against where a unit has no soil delay (the rules' typical SoilSpeed, ticks per cell).</summary>
    private const int RouteDelayFallback = 12;

    /// <summary>
    /// Lets the route searches price the cells units hold, for <paramref name="unit"/>'s search, or stops it (null). The original's cell
    /// cost there is the chassis' movement delay for the cell's class, so a standing unit weighs as much as 256 / 12 cells of soil for a
    /// tracked chassis with SoilSpeed 12; here the prices are scaled to a straight step (10) on the unit's own soil delay.
    /// </summary>
    private void PriceUnitsFor(Unit? unit)
    {
        (int, int, int) prices = default;
        byte[]? surface = null, underground = null;
        if (unit != null)
        {
            var stats = unit.Stats;
            var delay = stats.MoveDelays is { Count: > 0 } delays && delays[0] > 0 ? delays[0] : stats.MoveDelay > 0 ? stats.MoveDelay : RouteDelayFallback;
            prices = (RoutePriceMoving * 10 / delay, RoutePriceStanding * 10 / delay, RoutePriceLocked * 10 / delay);
            surface = KindsOfLayer(SurfaceLayer);
            underground = HasUnderground ? KindsOfLayer(UndergroundLayer) : null;
        }

        _pathfinder.UnitKinds = surface;
        _pathfinder.UnitPrices = prices;
        if (!HasUnderground)
            return;
        var below = PathfinderFor(UndergroundLayer);
        below.UnitKinds = underground;
        below.UnitPrices = prices;
        var layered = Layered();
        layered.UnitKinds[0] = surface;
        layered.UnitKinds[1] = underground;
        layered.UnitPrices = prices;
    }

    /// <summary>Marks a cell as held by the unit; false when another unit holds it. Cells outside the grid are ignored.</summary>
    private bool ClaimCell(Unit unit, int layer, int x, int y)
    {
        var nav = NavFor(layer);
        if (!nav.InBounds(x, y))
            return true;
        var cells = CellsOfLayer(layer);
        var index = y * nav.Width + x;
        if (cells[index] == unit.Id)
        {
            KindsOfLayer(layer)[index] = RouteKind(unit);
            return true;
        }

        if (cells[index] != 0)
            return false;
        cells[index] = unit.Id;
        KindsOfLayer(layer)[index] = RouteKind(unit);
        _unitCellsUsed[layer & 1].Add(index);
        return true;
    }

    private void ReleaseCell(Unit unit, int layer, int x, int y)
    {
        var nav = NavFor(layer);
        if (!nav.InBounds(x, y))
            return;
        var cells = CellsOfLayer(layer);
        var index = y * nav.Width + x;
        if (cells[index] == unit.Id)
        {
            cells[index] = 0;
            KindsOfLayer(layer)[index] = 0;
        }
    }

    /// <summary>
    /// Fills the grid from the units' state (in id order, so the lower id keeps a cell two units claim) and moves the others
    /// to the nearest free cell.
    /// </summary>
    private void RebuildUnitCells()
    {
        for (var layer = 0; layer < 2; layer++)
        {
            var cells = CellsOfLayer(layer);
            var kinds = KindsOfLayer(layer);
            foreach (var index in _unitCellsUsed[layer])
            {
                cells[index] = 0;
                kinds[index] = 0;
            }

            _unitCellsUsed[layer].Clear();
        }

        _displaced.Clear();
        RebuildAirBands();
        foreach (var unit in _units)
        {
            if (!HoldsCells(unit))
                continue;
            var layer = unit.Layer & 1;
            var (x, y) = unit.StepActive ? unit.StepFrom : unit.Position.Cell;
            if (!ClaimCell(unit, layer, x, y))
            {
                _displaced.Add(unit);
                continue;
            }

            if (unit.StepActive && !ClaimCell(unit, layer, unit.StepTo.X, unit.StepTo.Y))
                PlaceUnit(unit, unit.StepFrom); // its next cell is taken (it cannot be, but a restored world could say so): it stays
            if (unit.LiftTicks > 0)
                ClaimCell(unit, 1 - layer, x, y); // on a lift the unit is on both layers' cell until it has crossed
        }

        foreach (var unit in _displaced)
        {
            if (unit.IsAircraft)
            {
                // A landed aircraft found on a cell another holds lifts off where it is instead of being set down elsewhere.
                if (unit.AirPhase != AirPhase.Climbing)
                {
                    unit.AirPhase = AirPhase.Climbing;
                    unit.AirBand = unit.AirBandFrom = 0;
                    unit.AirTimer = 0;
                }

                continue; // one already climbing through band 0 climbs on without the cell
            }

            unit.StepActive = false;
            if (NearestFreeCell(unit, unit.Position.Cell) is { } free)
            {
                PlaceUnit(unit, free);
                ClaimCell(unit, unit.Layer & 1, free.X, free.Y);
                // Its way went on from where it stood: it is planned again from here, not taken for a gap to set the unit down across
                // (StepGround), as for a unit pushed off its way (AdvanceStep).
                if (unit.LiftTicks == 0 && unit.PathIndex < unit.Path.Count && !NextToOrOn(free, unit.Path[unit.PathIndex]))
                    ReplanToPathEnd(unit);
            }
        }
    }

    /// <summary>
    /// The nearest cell around <paramref name="origin"/> the unit can stand on that nobody holds (nearest first, rows then
    /// columns on a tie), or null within <see cref="MaxRelocateRadius"/>. Where the unit can move from <paramref name="origin"/>,
    /// only a cell it could reach from there counts (not one behind a wall or across water).
    /// </summary>
    private (int X, int Y)? NearestFreeCell(Unit unit, (int X, int Y) origin)
    {
        var nav = NavFor(unit.Layer);
        var movement = unit.Stats.Movement;
        var pathfinder = PathfinderFor(unit.Layer);
        var region = pathfinder.Region(origin.X, origin.Y, movement, out _);
        for (var r = 1; r <= MaxRelocateRadius; r++)
        {
            (int X, int Y)? best = null;
            var bestDistance = int.MaxValue;
            for (var y = origin.Y - r; y <= origin.Y + r; y++)
            {
                for (var x = origin.X - r; x <= origin.X + r; x++)
                {
                    if (System.Math.Max(System.Math.Abs(x - origin.X), System.Math.Abs(y - origin.Y)) != r || !nav.InBounds(x, y) ||
                        !nav.IsPassable(x, y, movement) || UnitAt(unit.Layer, x, y) != 0 ||
                        (region != 0 && pathfinder.Region(x, y, movement, out _) != region))
                        continue;
                    var d = (x - origin.X) * (x - origin.X) + (y - origin.Y) * (y - origin.Y);
                    if (d < bestDistance)
                    {
                        best = (x, y);
                        bestDistance = d;
                    }
                }
            }

            if (best != null)
                return best;
        }

        return null;
    }

    /// <summary>
    /// DEBUG ONLY (--smoke-levels, tests): the ids of units that hold a cell a unit with a lower id holds as well, from the units' own
    /// state. Units that appear during a tick (production, scripts) share a cell until the next tick moves them apart; one that stays
    /// in the list tick after tick breaks the rule.
    /// </summary>
    public List<int> UnitsSharingCells()
    {
        var shared = new List<int>();
        var seen = new HashSet<(int Layer, int X, int Y)>();
        foreach (var unit in _units)
        {
            if (!HoldsCells(unit))
                continue;
            var first = unit.StepActive ? unit.StepFrom : unit.Position.Cell;
            var clash = !seen.Add((unit.Layer, first.X, first.Y));
            if (unit.StepActive)
                clash |= !seen.Add((unit.Layer, unit.StepTo.X, unit.StepTo.Y));
            if (clash)
                shared.Add(unit.Id);
        }

        return shared;
    }

    /// <summary>DEBUG ONLY (--ai-stats): why a unit with a path does not move: its waypoint, who holds it and whether that one can be pushed.</summary>
    public string DescribeBlock(Unit unit)
    {
        if (unit.Path.Count == 0 || unit.PathIndex >= unit.Path.Count)
            return "no waypoint";
        var next = unit.Path[unit.PathIndex];
        var here = unit.Position.Cell;
        var holderId = UnitAt(unit.Layer, next.X, next.Y);
        var text = $"idx {unit.PathIndex}/{unit.Path.Count} next {next} from {here} wait {unit.WaitTicks} step {unit.StepActive} remaining {unit.StepRemaining} disabled {unit.IsDisabled} ({unit.Electronics}) lift {unit.LiftTicks} hold {unit.PlatoonHoldTick == Tick} heading {unit.Heading} passable {NavFor(unit.Layer).IsPassable(next.X, next.Y, unit.Stats.Movement)}";
        if (holderId != 0 && Find(holderId) is { } holder)
            text += $"; holder #{holder.Id} {holder.TypeId.Split('#')[0].Trim()}/P{holder.Owner}/{holder.Order} step {holder.StepActive} path {holder.Path.Count} wait {holder.WaitTicks} pushable {CanBePushed(holder)} locked {IsLocked(holder)} platoon {holder.PlatoonId}";
        return text;
    }

    /// <summary>Puts a unit at the centre of a cell, ending a step it was making.</summary>
    private void PlaceUnit(Unit unit, (int X, int Y) cell)
    {
        unit.Position = FixVec2.CellCenter(cell.X, cell.Y);
        unit.StepActive = false;
    }

    // ---------------------------------------------------------------- steps

    /// <summary>One eighth of a turn, the angle between a cell's eight neighbours (binary angle).</summary>
    private const int Octant = BinaryAngle.FullTurn / 8;

    /// <summary>
    /// The time of a straight step from a cell in 1/64 tick (the original's cost, Earth2150.exe 0x4B50C0): the chassis' movement delay for
    /// the class of the cell it starts on (soil, road, sand, bank, water, deep water; where the rules give none, the fastest), less the
    /// experience bonus, doubled in rain and with the lights off at night or underground (three times with both). Units that come
    /// with a speed only (tests) take it from the speed.
    /// </summary>
    private int StraightStepTime(Unit unit, (int X, int Y) cell)
    {
        var stats = unit.Stats;
        var delay = stats.MoveDelay;
        if (stats.MoveDelays is { } delays && unit.Layer == SurfaceLayer && stats.Movement != MovementClass.Air)
        {
            var field = NavGrid.DelayFieldOf(Nav.ClassAt(cell.X, cell.Y));
            if (field >= 0 && field < delays.Count && delays[field] > 0)
                delay = delays[field];
        }

        if (delay <= 0)
            return System.Math.Max((Fix.FromInt(TicksPerSecond * StepUnit) / unit.Speed).RoundToInt(), StepUnit / 4);
        var ticks = System.Math.Max(delay - unit.Bonus.MoveDelay, 1);
        // Lights off (with night sight): twice as long by the movement's night (clock step below 70 or above 205) or
        // underground, aircraft too; rain then makes it three times (Earth2150.exe 0x4B50C0: (factor > 1) + 2). The port's
        // rain reaches ground units on the surface only, as before: aircraft take the night factor alone.
        var dark = LightsOff(unit) && (unit.Layer == UndergroundLayer || IsMoveNightStep(ClockStep));
        if (unit.Layer == SurfaceLayer && stats.Movement != MovementClass.Air && IsRainingAt(cell.X, cell.Y))
            ticks *= dark ? 3 : 2;
        else if (dark)
            ticks *= 2;
        return ticks * StepUnit;
    }

    /// <summary>The time of a step in 1/64 tick: <paramref name="straight"/> times <paramref name="factor"/> / 8 (straight 8, diagonal 11, curves 10 to 17).</summary>
    private static int StepTime(int straight, int factor) => System.Math.Max(straight * factor / StraightFactor, StepUnit / 4);

    /// <summary>
    /// A ground unit at rest on a cell centre follows its path: it turns towards the next cell, then reserves it and steps.
    /// A taken cell makes it wait.
    /// </summary>
    private void StepGround(Unit unit)
    {
        if (unit.Speed <= Fix.Zero)
            return;
        var nav = NavFor(unit.Layer);
        var layer = unit.Layer & 1;
        for (var guard = 0; guard < MaxStepsPerTick && unit.Path.Count > 0 && !unit.StepActive && unit.LiftTicks == 0; guard++)
        {
            var here = unit.Position.Cell;
            var (tx, ty) = unit.Path[unit.PathIndex];
            if ((tx, ty) == here)
            {
                unit.PathIndex++; // already there (a lift's second cell, a path planned from where the unit stands)
                if (!ArrivedAtWaypoint(unit))
                {
                    WaitForCell(unit); // the lift's other end is taken
                    return;
                }

                continue;
            }

            var holder = UnitAt(unit.Layer, tx, ty);
            if (System.Math.Abs(tx - here.X) > 1 || System.Math.Abs(ty - here.Y) > 1)
            {
                // No step reaches it (the way out of a footprint or a gap in the path): the unit is set down there, or on the nearest
                // free cell when another unit holds it.
                var target = (X: tx, Y: ty);
                if (holder != 0 && holder != unit.Id)
                {
                    if (NearestFreeCell(unit, target) is not { } near)
                    {
                        WaitForCell(unit);
                        return;
                    }

                    target = near;
                }

                ReleaseCell(unit, layer, here.X, here.Y); // it leaves its cell now, not at the next rebuild of the grid
                PlaceUnit(unit, target);
                ClaimCell(unit, layer, target.X, target.Y);
                unit.PathIndex++;
                if (target == (tx, ty) || unit.PathIndex >= unit.Path.Count)
                {
                    if (!ArrivedAtWaypoint(unit))
                    {
                        WaitForCell(unit); // the lift's other end is taken
                        return;
                    }
                }
                else if (!NextToOrOn(target, unit.Path[unit.PathIndex]))
                {
                    ReplanToPathEnd(unit);
                }

                continue;
            }

            // A step the pathfinders would not take (a diagonal past a corner closed after the way was planned, or a way laid out from
            // another cell) is not made where they know another way between the two cells: the way is planned again from here. A unit
            // getting out of a pocket that way, or from where it cannot stand, is let go (it has no other way out).
            if (nav.IsPassable(here.X, here.Y, unit.Stats.Movement) && !CanStepTo(nav, unit.Stats.Movement, here, tx, ty))
            {
                var regions = PathfinderFor(unit.Layer);
                if (regions.Region(here.X, here.Y, unit.Stats.Movement, out _) == regions.Region(tx, ty, unit.Stats.Movement, out _))
                {
                    ReplanToPathEnd(unit);
                    return;
                }
            }

            // The eight directions are an octant apart. A unit at rest turns on the spot to face the next cell, 45° in 3/8 of a straight
            // step; one that keeps going turns into it on the way (a curve: 45° and 90° from a diagonal take 10/8 of a straight step, 90°
            // from a straight heading 15/8, 135° 17/8) and only reversing stops it to turn (Earth2150.exe 0x4A96C0, 0x745DB2).
            var desired = (BinaryAngle.Atan2(Fix.FromInt(ty - here.Y), Fix.FromInt(tx - here.X)) + Octant / 2) / Octant * Octant & 0xFFFF;
            var straight = StraightStepTime(unit, here);
            var octants = (System.Math.Abs(BinaryAngle.Delta(unit.Heading, desired)) + Octant / 2) / Octant;
            var chained = unit.StepCarryTick == Tick && octants < 4;
            if (!chained && unit.Heading != desired)
            {
                unit.Heading = BinaryAngle.TurnTowards(unit.Heading, desired, System.Math.Max(Octant * StepUnit / System.Math.Max(straight * 3 / 8, 1), 1));
                if (unit.Heading != desired)
                    return; // still turning on the spot (tracked and wheeled vehicles do not step sideways)
            }

            if (holder != 0 && holder != unit.Id)
            {
                BlockedBy(unit, holder, (tx, ty));
                return;
            }

            var factor = tx != here.X && ty != here.Y ? DiagonalFactor : StraightFactor;
            if (chained && octants > 0)
                factor = octants == 1 ? 10 : octants == 2 ? ((unit.Heading / Octant & 1) == 0 ? 15 : 10) : 17;
            unit.WaitTicks = 0;
            ClaimCell(unit, layer, tx, ty);
            unit.StepActive = true;
            unit.StepFrom = here;
            unit.StepTo = (tx, ty);
            unit.StepDuration = StepTime(straight, factor);
            // What the last step overshot (it ended between two ticks) shortens this one.
            // The step is staged on this tick and counts down from the next, as the original's segments do (0x4A90D0: the commit that
            // ends one stages the next in the same call), so a segment lasts exactly its length in ticks.
            unit.StepRemaining = StagedRemaining(unit);
        }
    }

    /// <summary>
    /// What is left of a step staged this tick: its length, less what the last step overshot when it ended this tick. A step ends
    /// on a later tick at the earliest, so a step shorter than a tick (no unit in the rules has one) does not carry an ever larger
    /// overshoot into the next.
    /// </summary>
    private int StagedRemaining(Unit unit) =>
        System.Math.Max(unit.StepDuration + (unit.StepCarryTick == Tick ? unit.StepCarry : 0), 1);

    /// <summary>
    /// One tick of a step: the unit moves along it and turns, and on arrival frees the cell it left. Returns whether it is
    /// still under way; when it arrived, <see cref="Unit.StepCarry"/> holds the part of the tick it did not need.
    /// </summary>
    private bool AdvanceStep(Unit unit)
    {
        var (fx, fy) = unit.StepFrom;
        var (tx, ty) = unit.StepTo;
        // The unit turns to face where it goes by the end of the step (a curve at a cell edge, or the push that sent it sideways).
        var heading = (BinaryAngle.Atan2(Fix.FromInt(ty - fy), Fix.FromInt(tx - fx)) + Octant / 2) / Octant * Octant & 0xFFFF;
        var turn = System.Math.Abs(BinaryAngle.Delta(unit.Heading, heading));
        unit.Heading = BinaryAngle.TurnTowards(unit.Heading, heading, System.Math.Max((turn * StepUnit + unit.StepRemaining - 1) / System.Math.Max(unit.StepRemaining, 1), 1));
        unit.StepRemaining -= StepUnit;
        if (unit.StepRemaining > 0)
        {
            var from = FixVec2.CellCenter(fx, fy);
            unit.Position = from + (FixVec2.CellCenter(tx, ty) - from) * Fix.FromRatio(unit.StepDuration - unit.StepRemaining, unit.StepDuration);
            return true;
        }

        unit.Position = FixVec2.CellCenter(tx, ty);
        ReleaseCell(unit, unit.Layer & 1, fx, fy);
        unit.StepActive = false;
        unit.StepCarry = unit.StepRemaining;
        unit.StepCarryTick = Tick;
        unit.StepRemaining = 0;
        if (unit.PathIndex < unit.Path.Count && unit.Path[unit.PathIndex] == (tx, ty))
        {
            unit.PathIndex++;
            ArrivedAtWaypoint(unit); // a lift whose other end is taken is tried again, and the wait counted, by the step code this tick
        }
        else if (unit.Path.Count > 0 && unit.PathIndex < unit.Path.Count && unit.Stats.Movement != MovementClass.Air &&
                 !NextToOrOn(unit.Position.Cell, unit.Path[unit.PathIndex]))
        {
            ReplanToPathEnd(unit); // pushed off its way: the way on starts from here
        }

        return false;
    }

    private static bool NextToOrOn((int X, int Y) a, (int X, int Y) b) => System.Math.Abs(a.X - b.X) <= 1 && System.Math.Abs(a.Y - b.Y) <= 1;

    /// <summary>The neighbours of a cell in the order the original tries them: N, E, S, W, NW, NE, SE, SW.</summary>
    private static readonly (int X, int Y)[] Neighbours = [(0, -1), (1, 0), (0, 1), (-1, 0), (-1, -1), (1, -1), (1, 1), (-1, 1)];
    /// <summary>
    /// How many units deep a push may go (a unit pushed into another one pushes that one aside first). The port's own limit: the
    /// original's push has none (each unit is looked at once per push, as here).
    /// </summary>
    private const int MaxPushDepth = 4;
    /// <summary>Ticks a unit waits for a unit that cannot be pushed before it plans a way around it.</summary>
    private const int DetourAfterTicks = 20;
    /// <summary>Ticks a platoon member waits for another member standing in its way before it pushes (the original waits 20).</summary>
    private const int PlatoonWaitTicks = 20;

    /// <summary>
    /// The next cell is held by a unit. One that moves is waited for. One that stands is pushed aside, whoever it belongs to
    /// (the original checks no side, Earth2150.exe 0x4B38F0, 0x4B3C20): it steps to a free cell next to it, or, where it has
    /// none, the units around it are pushed first. Units that work or hold their position, and the platoon's own members,
    /// are not pushed; after a while the pushing unit plans a way around them, as around one disabled in the middle of a step.
    /// </summary>
    private void BlockedBy(Unit unit, int holderId, (int X, int Y) cell)
    {
        var holder = Find(holderId);
        if (holder is { StepActive: true, IsDisabled: false })
        {
            // The original waits for a moving unit as long as it takes (0x4B38F0): the count towards a way round and giving up restarts
            // while the unit in the way steps, so a queue that moves (at a gap, on a bridge) is waited out; one where nobody moves still
            // ends after MaxWaitTicks.
            unit.WaitTicks = 0;
        }
        else if (holder != null)
        {
            // A platoon's members wait for each other 20 ticks (0x4AAB10), then push like anyone (two members swapping places would wait for ever).
            var ownMember = holder.PlatoonId != 0 && holder.PlatoonId == unit.PlatoonId && unit.WaitTicks < PlatoonWaitTicks;
            // A unit disabled in the middle of a step stays between its two cells (UpdateMovement) and cannot be pushed: it is
            // planned round like one that works, and waited for no longer than one that stands.
            var pushed = !ownMember && CanBePushed(holder) && PushAside(unit, holder, 0);
            if (!ownMember && !pushed && unit.WaitTicks == DetourAfterTicks && unit.PlatoonId == 0)
                DetourAround(unit, cell);
        }

        WaitForCell(unit);
    }

    /// <summary>
    /// Whether a unit can be made to step aside: it stands (the caller checked), can move, and does not work, hold its position,
    /// ride a lift or lie disabled. The original keeps such units locked (cell value 3, 0x4B52D0).
    /// </summary>
    private bool CanBePushed(Unit unit) =>
        HoldsCells(unit) && !unit.StepActive && unit.LiftTicks == 0 && !unit.IsDisabled && unit.Speed > Fix.Zero && !IsLocked(unit);

    /// <summary>
    /// Working units stay where they are: builders, diggers, repairers and minelayers at their work (a unit on its way to it has a
    /// path and is pushed like any other: the original locks a unit when it arrives and works, 0x4B52D0), harvesters loading or
    /// unloading, and units told to hold their position.
    /// </summary>
    private static bool IsLocked(Unit unit) =>
        (unit.Order is UnitOrder.Build or UnitOrder.Dig or UnitOrder.Terraform or UnitOrder.Repair or UnitOrder.LayMines && unit.Path.Count == 0) ||
        (unit.Order == UnitOrder.Harvest && unit.Harvest is HarvestState.Loading or HarvestState.Unloading) ||
        (unit.Order == UnitOrder.Supply && unit.SupplyPhase is SupplyPhase.Loading or SupplyPhase.Unloading) ||
        unit.Behaviour.Movement == MovementMode.HoldPosition ||
        HoldsGroundCell(unit); // a landed aircraft, and one climbing through band 0, cannot drive aside (SimWorld.Landing)

    /// <summary>
    /// Makes a standing unit step to a free neighbour cell (not one on the pusher's way if another is free). Without one, the
    /// units in the neighbouring cells are pushed in turn (the holder then steps into the cell one of them leaves). True when
    /// something was set in motion.
    /// </summary>
    private bool PushAside(Unit? pusher, Unit holder, int depth)
    {
        if (Profiler != null)
            Profiler.PushTries++;
        // Each unit is looked at once per push (the original marks the units of a search with an epoch, 0x567820).
        if (depth == 0)
        {
            _pushSearch++;
            if (pusher != null)
                pusher.PushMark = _pushSearch;
        }

        holder.PushMark = _pushSearch;
        var nav = NavFor(holder.Layer);
        var movement = holder.Stats.Movement;
        var from = holder.Position.Cell;
        for (var pass = 0; pass < 2; pass++)
        {
            for (var d = 0; d < Neighbours.Length; d++)
            {
                var (x, y) = (from.X + Neighbours[d].X, from.Y + Neighbours[d].Y);
                if (!CanStepTo(nav, movement, from, x, y) || UnitAt(holder.Layer, x, y) != 0 || (pass == 0 && pusher != null && OnWayOf(pusher, x, y)))
                    continue;
                BeginForcedStep(holder, (x, y));
                return true;
            }
        }

        if (depth >= MaxPushDepth)
            return false;
        for (var d = 0; d < Neighbours.Length; d++)
        {
            var (x, y) = (from.X + Neighbours[d].X, from.Y + Neighbours[d].Y);
            var other = UnitAt(holder.Layer, x, y);
            if (other == 0 || other == pusher?.Id || !CanStepTo(nav, movement, from, x, y) || Find(other) is not { } next ||
                next.PushMark == _pushSearch || next.StepActive || !CanBePushed(next))
                continue;
            if (PushAside(pusher, next, depth + 1))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the unit holding a cell has left it (or there was none). A unit that stands there and can be pushed is asked to
    /// step aside; the caller tries again next tick. Used for the doors of factories and the exits of lifts and teleporters, where
    /// the original keeps the newcomer waiting until the cell is free (Earth2150.exe 0x425750, 0x437920).
    /// </summary>
    private bool CellIsFree(int layer, int x, int y, Unit? except = null)
    {
        var holderId = UnitAt(layer, x, y);
        if (holderId == 0 || holderId == except?.Id)
            return true;
        if (Find(holderId) is { StepActive: false } holder && CanBePushed(holder))
            PushAside(except, holder, 0);
        return false;
    }

    /// <summary>Whether a unit of the class may step from a cell to a neighbour: passable, and a diagonal step by the pathfinders' rule (<see cref="DiagonalStepOpen"/>).</summary>
    private static bool CanStepTo(NavGrid nav, MovementClass movement, (int X, int Y) from, int x, int y) =>
        nav.InBounds(x, y) && nav.IsPassable(x, y, movement) &&
        (x == from.X || y == from.Y || DiagonalStepOpen(nav, from, x - from.X, y - from.Y, movement));

    /// <summary>
    /// The pathfinders' rule for a diagonal step: both cells beside it are open, or the ones that are not are buildings whose corner
    /// facing the step the mesh keeps open (<see cref="NavGrid.OpenCornerDiagonal"/>).
    /// </summary>
    internal static bool DiagonalStepOpen(NavGrid nav, (int X, int Y) from, int dx, int dy, MovementClass movement)
    {
        bool horizontalBlocked = !nav.IsPassable(from.X + dx, from.Y, movement), verticalBlocked = !nav.IsPassable(from.X, from.Y + dy, movement);
        return (!horizontalBlocked && !verticalBlocked) || (nav.HasOpenCorners && nav.OpenCornerDiagonal(from.X, from.Y, dx, dy, horizontalBlocked, verticalBlocked));
    }

    private static bool OnWayOf(Unit unit, int x, int y)
    {
        for (var i = unit.PathIndex; i < unit.Path.Count && i < unit.PathIndex + 3; i++)
        {
            if (unit.Path[i] == (x, y))
                return true;
        }

        return false;
    }

    /// <summary>A pushed unit steps to the cell, whatever its order; it keeps the order (a way it had is planned again where it arrives).</summary>
    private void BeginForcedStep(Unit unit, (int X, int Y) cell)
    {
        var from = unit.Position.Cell;
        ClaimCell(unit, unit.Layer & 1, cell.X, cell.Y);
        unit.StepActive = true;
        unit.StepFrom = from;
        unit.StepTo = cell;
        unit.StepDuration = StepTime(StraightStepTime(unit, from), cell.X != from.X && cell.Y != from.Y ? DiagonalFactor : StraightFactor);
        unit.StepRemaining = unit.StepDuration;
        unit.WaitTicks = 0;
    }

    /// <summary>
    /// Plans the way to where the path ends again with the cell of a unit that cannot be moved closed. Only a way that still ends
    /// there is taken: where that cell is the only way through (a gap, a bridge), the search leads to the cell nearest the goal on
    /// this side instead (Pathfinder), so the unit keeps its way and waits. The cell is closed for the searches only
    /// (<see cref="Pathfinder.ClosedCell"/>), so the grid and the pathfinders' caches stay as they are.
    /// </summary>
    private void DetourAround(Unit unit, (int X, int Y) blocked)
    {
        if (unit.Path.Count == 0)
            return;
        var nav = NavFor(unit.Layer);
        var goal = unit.Path[^1];
        var layer = PathEndLayer(unit);
        _detourKept.Clear();
        _detourKept.AddRange(unit.Path);
        var (index, wait) = (unit.PathIndex, unit.WaitTicks);
        var cell = blocked.Y * nav.Width + blocked.X;
        var single = PathfinderFor(unit.Layer);
        var layered = HasUnderground ? Layered() : null;
        single.ClosedCell = cell;
        if (layered != null)
            layered.ClosedNode = (unit.Layer & 1) * nav.Width * nav.Height + cell;
        try
        {
            PlanPath(unit, goal, layer);
        }
        finally
        {
            single.ClosedCell = -1;
            if (layered != null)
                layered.ClosedNode = -1;
        }

        if (unit.Path.Count > 0 && unit.Path[^1] == goal && PathEndLayer(unit) == layer)
        {
            // The wait goes on until the unit steps: a way round that runs into another unit that cannot move (a ring of them) ends
            // in giving up after MaxWaitTicks, not in a new way round every DetourAfterTicks.
            unit.WaitTicks = wait;
            return;
        }

        unit.Path.Clear();
        unit.Path.AddRange(_detourKept);
        unit.PathIndex = index;
        unit.WaitTicks = wait;
    }

    /// <summary>
    /// After a waypoint: the end of the path ends the order; the same cell twice is a tunnel entrance's lift. False when the other
    /// end of the lift is taken: the unit waits on the entrance and tries again (the step code counts the wait, once a tick).
    /// </summary>
    private bool ArrivedAtWaypoint(Unit unit)
    {
        if (unit.PathIndex >= unit.Path.Count)
        {
            unit.Path.Clear();
            unit.AttackMoving = false;
            if (unit.Order == UnitOrder.Move)
                unit.Order = UnitOrder.Idle;
        }
        else if (unit.PathIndex > 0 && unit.Path[unit.PathIndex] == unit.Path[unit.PathIndex - 1] && !BeginLift(unit))
        {
            unit.PathIndex--;
            return false;
        }

        return true;
    }

    /// <summary>
    /// The next cell is taken. The unit waits. When all that is left of its way (four cells at most) is held by units that stand
    /// (or lie disabled in the middle of a step), a ground unit has arrived; aircraft wait for their bands only. After
    /// <see cref="MaxWaitTicks"/> it gives the way up. Called once a tick at most.
    /// The original stops short so on the player's orders that move only (0x4AAB10), never on work trips, which wait. Here every
    /// order stops short, a difference kept on purpose (issue #42): harvesters go to one cell next to their mine whoever stands
    /// there, and work from where they stop when it is within reach (two cells); builders work only from a cell beside the site
    /// along a side, wherever their move ends (SimWorld.WorkCells). Waiting there as the original does, harvesters queued at
    /// a mine for minutes (72 AI games: 472 stuck unit-seconds against 39, two games to the weaker side). Builders and
    /// harvesters that stopped short out of reach set out again a second later at the soonest (UpdateConstruction,
    /// UpdateHarvester).
    /// </summary>
    private void WaitForCell(Unit unit)
    {
        unit.WaitTicks++;
        var left = unit.Path.Count - unit.PathIndex;
        var giveUp = unit.WaitTicks >= MaxWaitTicks;
        if (!giveUp && left <= 4 && HoldsCells(unit))
        {
            giveUp = true;
            for (var i = unit.PathIndex; i < unit.Path.Count && giveUp; i++)
            {
                // A unit disabled in the middle of a step stays between its two cells (UpdateMovement): it counts as standing.
                var holder = UnitAt(unit.Layer, unit.Path[i].X, unit.Path[i].Y);
                giveUp = holder != 0 && holder != unit.Id && Find(holder) is { StepActive: false } or { IsDisabled: true };
            }
        }

        if (!giveUp)
            return;
        unit.Path.Clear();
        unit.WaitTicks = 0;
        // Only a move ends here. A unit closing in on an enemy it met on an attack-move gives up this way only: it keeps the
        // attack-move and goes on to its goal after the fight (EndAttack).
        if (unit.Order == UnitOrder.Move)
        {
            unit.Order = UnitOrder.Idle;
            unit.AttackMoving = false;
        }
    }
}
