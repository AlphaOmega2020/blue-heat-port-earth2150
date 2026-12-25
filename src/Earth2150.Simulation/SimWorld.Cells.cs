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
    /// The longest segment the rules can make in 1/64 tick: a movement delay of 255 ticks (a byte, 0x4B50C0), tripled by rain and
    /// darkness together, at the 17/8 of the sharpest curve. A step of a snapshot is bounded by it (<see cref="TryRestoreStep"/>), and
    /// so is every step staged live (a unit with a speed only and no movement delay may have a longer one): a valid snapshot is never
    /// altered by its restore.
    /// </summary>
    private const int MaxStepDuration = 255 * 3 * 17 / 8 * StepUnit;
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
                    SetAirHeight(unit);
                }

                continue; // one already climbing through band 0 climbs on without the cell
            }

            unit.StepActive = false;
            unit.TurnTicks = 0;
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
            if (unit.StepActive && unit.StepTo != first)
                clash |= !seen.Add((unit.Layer, unit.StepTo.X, unit.StepTo.Y)); // a stop holds one cell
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

    /// <summary>Puts a unit at the centre of a cell, ending a step it was making (and the turn it was in).</summary>
    private void PlaceUnit(Unit unit, (int X, int Y) cell)
    {
        unit.Position = FixVec2.CellCenter(cell.X, cell.Y);
        unit.StepActive = false;
        unit.TurnTicks = 0;
        unit.Rolling = false;
        if (unit.IsAircraft)
            SetAirHeight(unit);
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
    /// A ground unit at rest on a cell centre follows its path: it reserves the next cell, turns towards it on the spot and starts
    /// (Earth2150.exe 0x4AAB10 reserves before 0x4A96C0 turns). A taken cell makes it wait. A unit under way on a cell's entry point goes on across the cell or stops (<see cref="RollOn"/>).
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
            if (unit.Rolling)
            {
                unit.Rolling = false;
                if (!RollOn(unit, nav, layer, here, (tx, ty)))
                    BeginStop(unit);
                return;
            }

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

            // A step the pathfinders would not take: the way is planned again from here.
            if (StepRefused(unit, nav, here, (tx, ty)))
            {
                ReplanToPathEnd(unit);
                return;
            }

            if (holder != 0 && holder != unit.Id)
            {
                BlockedBy(unit, holder, (tx, ty));
                return;
            }

            // The unit reserves the next cell, turns on the spot to face it (a chain of 45° segments, each in 3/8 of a straight step;
            // the eight directions are an octant apart) and starts only then (Earth2150.exe 0x4AAB10 reserves before 0x4A96C0 turns;
            // tracked and wheeled vehicles do not drive sideways). The first segment is staged this tick and counts from the next; the
            // rest of the turn and the start go on in AdvanceStep. Under way it turns inside the cells, along arcs (RollOn).
            var straight = StraightStepTime(unit, here);
            unit.WaitTicks = 0;
            ClaimCell(unit, layer, tx, ty);
            BeginStep(unit, StepKind.Start, here, (tx, ty), StepTime(straight, tx != here.X && ty != here.Y ? DiagonalFactor : StraightFactor));
            BeginTurnSegment(unit, straight, OctantOf(here, (tx, ty)) * Octant);
        }
    }

    /// <summary>
    /// Whether a step the pathfinders would not take (one the terrain or a bridge closes, a diagonal past a corner closed after the way was
    /// planned, or a way laid out from another cell) is refused. Two units may take it, as nothing else lets them out: one on a cell
    /// where it cannot stand, and one in a pocket (<see cref="OpenAreaCells"/>) on a straight step into another region. Underground, where the
    /// grid holds no terrain steps, any step between two regions is let go.
    /// </summary>
    private bool StepRefused(Unit unit, NavGrid nav, (int X, int Y) here, (int X, int Y) next)
    {
        var movement = unit.Stats.Movement;
        if (!nav.IsPassable(here.X, here.Y, movement) || CanStepTo(nav, movement, here, next.X, next.Y))
            return false;
        var regions = PathfinderFor(unit.Layer);
        // A pocket is left straight only, as its search does (Pathfinder.PocketWay).
        return regions.Region(here.X, here.Y, movement, out var size) == regions.Region(next.X, next.Y, movement, out _) ||
               (nav.HasSteps && (size >= OpenAreaCells || (next.X != here.X && next.Y != here.Y)));
    }

    /// <summary>
    /// A unit under way on the entry point of its cell (<see cref="Unit.Rolling"/>) goes on across it to <paramref name="next"/> when
    /// that is a free neighbour it may step to and no reversal: straight on, or along an arc into the new direction, without
    /// stopping. False otherwise: it then stops at the centre (<see cref="BeginStop"/>) and the step code takes over from there
    /// (waits, pushes, turns on the spot, ways planned again). The original takes the arc for the pair of directions from a table
    /// at the cell edge (Earth2150.exe 0x4A96C0, kinds at 0x745D18), which has one for every turn of 45°, 90° and 135° and none for a
    /// reversal; a next cell it cannot reserve stops it too (0x4AAB10 fails).
    /// </summary>
    private bool RollOn(Unit unit, NavGrid nav, int layer, (int X, int Y) here, (int X, int Y) next)
    {
        if (next == here || !NextToOrOn(here, next) || !CanStepTo(nav, unit.Stats.Movement, here, next.X, next.Y))
            return false;
        var holder = UnitAt(unit.Layer, next.X, next.Y);
        if (holder != 0 && holder != unit.Id)
            return false;
        var octant = OctantOf(here, next);
        var turn = TurnOctants(unit.StepEntryOctant, octant);
        if (turn == 4)
            return false;
        unit.WaitTicks = 0;
        ClaimCell(unit, layer, next.X, next.Y);
        BeginStep(unit, StepKind.Cross, here, next, StepTime(StraightStepTime(unit, here), CrossFactor(unit.StepEntryOctant, octant)));
        return true;
    }

    /// <summary>
    /// The factor of a crossing by the directions it comes in and goes on (0x745DB2), for ground units and aircraft alike: a cell straight
    /// on takes a step (11/8 diagonally); an arc of 45° and one of 90° between two diagonals 10/8, 90° from a straight direction 15/8 and
    /// 135° 17/8.
    /// </summary>
    private static int CrossFactor(int entry, int octant) => TurnOctants(entry, octant) switch
    {
        0 => (octant & 1) != 0 ? DiagonalFactor : StraightFactor,
        1 => 10,
        2 => (entry & 1) != 0 ? 10 : 15,
        _ => 17,
    };

    /// <summary>
    /// A unit under way stops: from the entry point of its cell to the centre, in the time of a straight step (also after a diagonal
    /// one: the original's stop curves all take the straight factor, 0x745D58, 0x745DB2). It holds that cell alone.
    /// </summary>
    private void BeginStop(Unit unit)
    {
        unit.Rolling = false;
        var cell = unit.Position.Cell;
        BeginStep(unit, StepKind.Stop, cell, cell, StepTime(StraightStepTime(unit, cell), StraightFactor));
    }

    /// <summary>
    /// Stages a ground segment (its cells claimed by the caller). It is staged on this tick and counts down from the next, as the
    /// original's segments do (0x4A90D0: the commit that ends one stages the next in the same call). It lasts whole ticks, rounded
    /// down and fixed now (<see cref="GroundSegment"/>), and nothing carries over from the segment before: the original counts
    /// ticks, not fractions of them (0x4AA3CB). A start's time is fixed again when its unit begins to drive, after the turn.
    /// </summary>
    private void BeginStep(Unit unit, StepKind kind, (int X, int Y) from, (int X, int Y) to, int duration)
    {
        unit.StepActive = true;
        unit.StepKind = kind;
        unit.StepFrom = from;
        unit.StepTo = to;
        unit.StepDuration = GroundSegment(duration);
        unit.StepRemaining = unit.StepDuration;
        unit.StepForced = false;
        if (kind == StepKind.Start)
            unit.StepEntryOctant = OctantOf(from, to); // saved and hashed with the step: not what an earlier move left there
    }

    /// <summary>
    /// A ground segment's length in 1/64 tick: the time rounded down to whole ticks (Earth2150.exe 0x4AA3CB fixes its ticks when it
    /// starts). The minimum of one tick is the port's: the original leaves a segment of 0 ticks unstarted. The most is
    /// <see cref="MaxStepDuration"/>.
    /// </summary>
    private static int GroundSegment(int time) => System.Math.Min(System.Math.Max(time / StepUnit, 1) * StepUnit, MaxStepDuration);

    /// <summary>
    /// Begins the next segment of a turn on the spot, if the unit is not facing <paramref name="desired"/> yet: 45° in 3/8 of a
    /// straight step (<paramref name="straight"/>, 1/64 tick) rounded down to whole ticks, from the cost now (0x4AA3CB): 4 ticks for
    /// a straight step of 12. The original always turns by full 45° segments; what is left of the turn when the heading is not on an
    /// octant (a segment of that size, taking a full segment's time) and the minimum of one tick are the port's choices [port]. The
    /// heading moves evenly over the segment and ends on the heading it was begun for (<see cref="TurnOnSpot"/>).
    /// </summary>
    private static bool BeginTurnSegment(Unit unit, int straight, int desired)
    {
        if (unit.Heading == desired)
            return false;
        unit.TurnHeading = BinaryAngle.TurnTowards(unit.Heading, desired, Octant);
        unit.TurnTicks = System.Math.Clamp(straight * 3 / 8 / StepUnit, 1, MaxStepDuration / StepUnit); // at most what a snapshot restores (RestoreTurn)
        return true;
    }

    /// <summary>One tick of the turn segment under way: the heading moves an even share of what is left. True while the segment goes on.</summary>
    private static bool TurnOnSpot(Unit unit)
    {
        var left = unit.TurnTicks;
        var delta = System.Math.Abs(BinaryAngle.Delta(unit.Heading, unit.TurnHeading));
        unit.Heading = BinaryAngle.TurnTowards(unit.Heading, unit.TurnHeading, System.Math.Max((delta + left - 1) / left, 1)); // the last tick takes all that is left
        unit.TurnTicks--;
        return unit.TurnTicks > 0;
    }

    // The eight directions by eighths of a turn from east towards south (binary angle octant × 8192), and back from an offset.
    private static readonly int[] OctantX = [1, 1, 0, -1, -1, -1, 0, 1];
    private static readonly int[] OctantY = [0, 1, 1, 1, 0, -1, -1, -1];
    private static readonly int[] OctantByOffset = [5, 6, 7, 4, 0, 0, 3, 2, 1];

    /// <summary>The direction (0 to 7) from a cell towards another (east for the same cell).</summary>
    private static int OctantOf((int X, int Y) from, (int X, int Y) to) =>
        OctantByOffset[(System.Math.Sign(to.Y - from.Y) + 1) * 3 + System.Math.Sign(to.X - from.X) + 1];

    /// <summary>Eighths of a turn between two directions, 0 to 4.</summary>
    private static int TurnOctants(int a, int b) => System.Math.Abs(((b - a + 4) & 7) - 4);

    /// <summary>
    /// Where along one axis a unit going <paramref name="direction"/> (the sign) enters a cell, from its centre: the low edge exactly
    /// going east or south (the original's place 0x00), the high edge less 1/256 going west or north (place 0xFF; 0x745CF4), the
    /// centre on the axis it does not move along. A place is 1/256 of a cell, 256 in the original's low byte.
    /// </summary>
    private static Fix EntryOffset(int direction) =>
        direction > 0 ? Fix.FromRaw(-Fix.OneRaw / 2) : direction < 0 ? Fix.FromRaw(Fix.OneRaw / 2 - Fix.OneRaw / 256) : Fix.Zero;
    /// <summary>cos 45°, for the diagonal directions of an arc.</summary>
    private static readonly Fix Diagonal = Fix.FromRaw(46341);

    /// <summary>Where a unit going in direction <paramref name="octant"/> enters a cell: the middle of the edge it crossed, or the corner after a diagonal step.</summary>
    private static FixVec2 EntryPoint((int X, int Y) cell, int octant) =>
        FixVec2.CellCenter(cell.X, cell.Y) + new FixVec2(EntryOffset(OctantX[octant]), EntryOffset(OctantY[octant]));

    /// <summary>
    /// A point put into the cells of the segment: the one it lies in when that is the cell the unit leaves or the one it enters,
    /// otherwise the nearest point of the cell it is closer to along the segment (<paramref name="t"/> before or after the half). The
    /// straight lines and the curves touch a third cell next to the corner of a diagonal step (the entry point lies on a corner), which
    /// the grid does not hold for the unit.
    /// </summary>
    private static FixVec2 InsideStepCells(FixVec2 point, (int X, int Y) from, (int X, int Y) to, Fix t)
    {
        var cell = point.Cell;
        if (cell == from || cell == to)
            return point;
        var (x, y) = t < Fix.Half ? from : to;
        var last = Fix.FromRaw(Fix.OneRaw - 1); // the highest point of a cell
        return new FixVec2(Fix.Clamp(point.X, Fix.FromInt(x), Fix.FromInt(x) + last), Fix.Clamp(point.Y, Fix.FromInt(y), Fix.FromInt(y) + last));
    }

    /// <summary>The unit vector of a direction.</summary>
    private static FixVec2 Direction(int octant) =>
        (octant & 1) == 0 ? new FixVec2(Fix.FromInt(OctantX[octant]), Fix.FromInt(OctantY[octant])) : new FixVec2(Diagonal * OctantX[octant], Diagonal * OctantY[octant]);

    /// <summary>
    /// Puts a unit on its step, <paramref name="t"/> of the way along (0 to 1): position and heading. A unit under way faces where it
    /// goes; on an arc the heading follows the arc, as the original's curves carry the heading with every point (0x4A9330).
    /// </summary>
    private void PlaceOnStep(Unit unit, Fix t)
    {
        var (from, to) = (unit.StepFrom, unit.StepTo);
        FixVec2 start, end;
        switch (unit.StepKind)
        {
            case StepKind.Start:
            {
                var octant = OctantOf(from, to);
                start = FixVec2.CellCenter(from.X, from.Y);
                end = EntryPoint(to, octant);
                unit.Heading = octant * Octant;
                break;
            }
            case StepKind.Stop:
                start = EntryPoint(to, unit.StepEntryOctant);
                end = FixVec2.CellCenter(to.X, to.Y);
                unit.Heading = unit.StepEntryOctant * Octant;
                break;
            case StepKind.Cross:
            {
                var octant = OctantOf(from, to);
                start = EntryPoint(from, unit.StepEntryOctant);
                end = EntryPoint(to, octant);
                var turn = TurnOctants(unit.StepEntryOctant, octant);
                if (turn != 0 && t < Fix.One)
                {
                    PlaceOnArc(unit, start, end, unit.StepEntryOctant, octant, turn, t);
                    unit.Position = InsideStepCells(unit.Position, from, to, t);
                    return;
                }

                unit.Heading = octant * Octant;
                break;
            }
            default:
                start = FixVec2.CellCenter(from.X, from.Y);
                end = FixVec2.CellCenter(to.X, to.Y);
                break;
        }

        unit.Position = unit.StepKind == StepKind.Plain ? start + (end - start) * t : InsideStepCells(start + (end - start) * t, from, to, t);
    }

    /// <summary>
    /// The arc across a cell from its entry point (going in direction <paramref name="entry"/>) to the next cell's (going in
    /// <paramref name="exit"/>): a cubic Bézier curve whose tangents at its ends are the two directions, the unit facing along it. The
    /// port's own shapes, close to the original's curves (0x745E04): a quarter circle round the corner for 90° from a straight
    /// direction, a run on before the bend for 45°, a tight hook back to the corner for 135°.
    /// </summary>
    private static void PlaceOnArc(Unit unit, FixVec2 start, FixVec2 end, int entry, int exit, int turn, Fix t)
    {
        var (point, tangent) = ArcAt(start, end, entry, exit, turn, t, fromCentre: false);
        unit.Position = point;
        unit.Heading = BinaryAngle.Atan2(tangent.Y, tangent.X);
    }

    /// <summary>
    /// The point and the tangent of the arc of <see cref="PlaceOnArc"/>. An aircraft's start along a curve (<paramref name="fromCentre"/>) runs
    /// from the centre of its cell, half as far, so its control points reach half as far too.
    /// </summary>
    private static (FixVec2 Point, FixVec2 Tangent) ArcAt(FixVec2 start, FixVec2 end, int entry, int exit, int turn, Fix t, bool fromCentre)
    {
        // How far the control points reach along the directions in and out (cells); a 45° arc from a diagonal one is the one from a
        // straight one run backwards.
        var diagonalIn = (entry & 1) != 0;
        var (reachIn, reachOut) = turn switch
        {
            1 => diagonalIn ? (Fix.FromRatio(3, 10), Fix.FromRatio(5, 10)) : (Fix.FromRatio(5, 10), Fix.FromRatio(3, 10)),
            2 => diagonalIn ? (Fix.FromRatio(3, 10), Fix.FromRatio(3, 10)) : (Fix.FromRatio(276, 1000), Fix.FromRatio(276, 1000)),
            _ => (Fix.FromRatio(1, 4), Fix.FromRatio(1, 4)),
        };
        if (fromCentre)
            (reachIn, reachOut) = (reachIn * Fix.Half, reachOut * Fix.Half);
        var control0 = Direction(entry) * reachIn; // relative to the start
        var control1 = end - start - Direction(exit) * reachOut;
        var chord = end - start;
        var s = Fix.One - t;
        var point = start + control0 * (s * s * t * 3) + control1 * (s * t * t * 3) + chord * (t * t * t);
        return (point, control0 * (s * s) + (control1 - control0) * (s * t * 2) + (chord - control1) * (t * t));
    }

    /// <summary>
    /// One tick of a step: the unit moves along it and turns, and on arrival frees the cell it left. Returns whether it is
    /// still under way. A start or a crossing ends on the entry point of the next cell with the unit still under way
    /// (<see cref="Unit.Rolling"/>); a stop or a plain step ends on the centre, at rest. A start first turns on the spot, segment by segment
    /// (a start given up meanwhile finishes its segment as a stop on the unit's cell), and fixes its own time when the turn is over. The
    /// segments of aircraft are in SimWorld.AirSegments; only a plain step of an older snapshot ends here.
    /// </summary>
    private bool AdvanceStep(Unit unit)
    {
        if (unit.IsAircraft && unit.StepKind != StepKind.Plain)
            return AdvanceAir(unit);
        var (fx, fy) = unit.StepFrom;
        var (tx, ty) = unit.StepTo;
        var kind = unit.StepKind;
        if (kind == StepKind.Plain)
        {
            // The unit turns to face where it goes by the end of the step.
            var heading = OctantOf(unit.StepFrom, unit.StepTo) * Octant;
            var turn = System.Math.Abs(BinaryAngle.Delta(unit.Heading, heading));
            unit.Heading = BinaryAngle.TurnTowards(unit.Heading, heading, System.Math.Max((turn * StepUnit + unit.StepRemaining - 1) / System.Math.Max(unit.StepRemaining, 1), 1));
        }
        else if (unit.TurnTicks > 0 || (kind == StepKind.Start && TurningForStart(unit)))
        {
            // Before it starts the unit turns on the spot to face the cell it goes to (a pushed one too: none drives sideways),
            // holding that cell meanwhile, as the original reserves the cell before it turns (0x4AAB10). The turn is a chain of 45°
            // segments, each fixed in ticks when it begins; the original looks at the step again after each (0x4A96C0 runs the choice
            // of the next direction again, 0x4AAB10): a corner or the cell itself closed meanwhile ends the start (BreakOffStart), and
            // the unit, at rest, plans its way again.
            // A start the unit has not begun to drive is kept only while its way leads on through the reserved cell (a pushed unit's
            // needs none); any other order or way gives it up, and the segment under way is finished all the same (TryBreakOffTurn).
            KeepOrGiveUpStart(unit);
            if (!unit.StepActive)
                return false;
            var ended = false;
            if (unit.TurnTicks > 0)
            {
                if (TurnOnSpot(unit))
                    return true;
                ended = true;
                if (unit.StepKind != StepKind.Start)
                {
                    unit.StepActive = false; // the segment of a start given up is over: the unit is at rest on its cell
                    return false;
                }

                // A segment ended: the step is looked at again.
                if (StartClosed(unit))
                {
                    BreakOffStart(unit);
                    return false;
                }
            }

            // The next segment of the turn is staged on the tick the one before ends and counts from the next; so is the drive, whose
            // time is fixed by the cost then, not by the one when the cell was reserved.
            var straight = StraightStepTime(unit, unit.StepFrom);
            if (BeginTurnSegment(unit, straight, OctantOf(unit.StepFrom, unit.StepTo) * Octant))
                return true;
            if (ended)
            {
                unit.StepDuration = GroundSegment(StepTime(straight, unit.StepFrom.X != tx && unit.StepFrom.Y != ty ? DiagonalFactor : StraightFactor));
                unit.StepRemaining = unit.StepDuration;
                return true;
            }

            // The first tick of the drive (a start that needed no turn, or the tick after the last segment): the step is looked at once
            // more, a corner or the cell closed since the cell was reserved ends it, a push's too.
            if (StartClosed(unit))
            {
                BreakOffStart(unit);
                return false;
            }
        }

        unit.StepRemaining -= StepUnit;
        if (unit.IsAircraft)
            MoveAirHeight(unit);
        if (unit.StepRemaining > 0)
        {
            PlaceOnStep(unit, Fix.FromRatio(unit.StepDuration - unit.StepRemaining, unit.StepDuration));
            return true;
        }

        PlaceOnStep(unit, Fix.One);
        if (unit.StepFrom != unit.StepTo)
            ReleaseCell(unit, unit.Layer & 1, fx, fy);
        unit.StepActive = false;
        unit.StepRemaining = 0;
        if (unit.IsAircraft && kind == StepKind.Plain)
            unit.StepFrom = unit.StepTo; // at rest it has left no cell behind: SimWorld.AirLine reads StepFrom, which a snapshot at rest does not carry
        if (kind is StepKind.Start or StepKind.Cross)
        {
            // Under way on the entry point: it goes on across the cell or stops at its centre this tick (StepGround, UpdateMovement).
            unit.Rolling = true;
            unit.StepEntryOctant = OctantOf(unit.StepFrom, unit.StepTo);
            PassWaypoint(unit, (tx, ty));
            return false;
        }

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

    /// <summary>
    /// A unit under way on the entry point of <paramref name="cell"/> passes the waypoint its way goes on from; the last one, and a lift's (the
    /// same cell twice), is reached at the centre, after the stop, so the unit counts as moving until it rests.
    /// </summary>
    private void PassWaypoint(Unit unit, (int X, int Y) cell)
    {
        if (unit.PathIndex >= unit.Path.Count)
            return;
        if (unit.Path[unit.PathIndex] == cell)
        {
            if (unit.PathIndex + 1 < unit.Path.Count && unit.Path[unit.PathIndex + 1] != cell)
                unit.PathIndex++;
        }
        else if (!NextToOrOn(cell, unit.Path[unit.PathIndex]))
        {
            ReplanToPathEnd(unit); // pushed off its way: the way on starts from here
        }
    }

    /// <summary>
    /// Whether a unit, an aircraft too, is on a segment that sets its heading (a start, a crossing, a stop or a turn on the spot): it faces the way it goes,
    /// and nothing else turns its hull meanwhile (a gun's bearing, a builder's work, a pushed unit's own turn would hold it on its cell
    /// for ever). An aircraft climbing on the spot may turn.
    /// </summary>
    private static bool OnSegment(Unit unit) => unit.StepActive && unit.StepKind is not (StepKind.Plain or StepKind.Vertical);

    /// <summary>
    /// Whether a unit is on a start it has not begun to drive: still turning on the spot for it, or turned and about to go, on the
    /// centre of its cell (the first tick of the start moves it off). Never an aircraft: it turns before it stages its start, which it
    /// flies to the end (SimWorld.AirSegments).
    /// </summary>
    private static bool TurningForStart(Unit unit) =>
        unit.StepActive && unit.StepKind == StepKind.Start && !unit.IsAircraft && unit.Position == FixVec2.CellCenter(unit.StepFrom.X, unit.StepFrom.Y);

    /// <summary>
    /// The cell a new way is planned from: the end of a step under way, which is finished first, or the unit's own cell while it is
    /// still turning for a start (<see cref="KeepOrBreakOffTurn"/>), except a pushed unit's, which goes where it is pushed whatever
    /// its way (<see cref="Unit.StepForced"/>).
    /// </summary>
    private static (int X, int Y) WayStart(Unit unit) =>
        unit.StepActive && (!TurningForStart(unit) || unit.StepForced) ? unit.StepTo : unit.Position.Cell;

    /// <summary>
    /// Before a way is planned for a unit still turning for its start: the cell it reserved is let go for the search (the route search
    /// prices the cells units hold, its own too), and whether it was is returned for <see cref="KeepOrBreakOffTurn"/>. A pushed unit
    /// keeps its start and its cell: its way is planned from that cell (<see cref="WayStart"/>).
    /// </summary>
    private bool SuspendTurn(Unit unit)
    {
        if (!TurningForStart(unit) || unit.StepForced)
            return false;
        ReleaseCell(unit, unit.Layer & 1, unit.StepTo.X, unit.StepTo.Y);
        return true;
    }

    /// <summary>
    /// After a way was planned from the cell of a unit still turning for its start (<see cref="SuspendTurn"/>): a way on through the
    /// cell it reserved takes that cell again and keeps the start, and the turn goes on; any other way (or none) ends it, the unit on
    /// its cell with its heading as far as the turn got (the 45° segment under way is finished, <see cref="GiveUpStart"/>). The original looks at its way again after every 45° of a turn
    /// (0x4A96C0 runs the choice of the next direction again), so a new way takes over before the unit moves, and the unit neither
    /// finishes the old start and a stop one cell the wrong way nor, followed by a way that keeps changing (an escort's), gives up a
    /// turn that still leads the right way. Nothing claims cells between the two calls.
    /// </summary>
    private void KeepOrBreakOffTurn(Unit unit, bool suspended)
    {
        if (!suspended)
            return;
        if (unit.PathIndex < unit.Path.Count && unit.Path[unit.PathIndex] == unit.StepTo)
            ClaimCell(unit, unit.Layer & 1, unit.StepTo.X, unit.StepTo.Y);
        else
            GiveUpStart(unit);
    }

    /// <summary>
    /// Ends a start that is not driving, its cell already freed: the unit is at rest on its own cell, its heading as far as the turn
    /// got. A 45° segment once begun is finished [H: 0x4AA3CB fixes a segment's ticks; it does not show what an order does to a
    /// running segment]: the unit then holds its cell on a stop that lasts as long, which keeps every other rule from treating it as
    /// at rest, staging a step or turning its hull.
    /// </summary>
    private static void GiveUpStart(Unit unit)
    {
        if (unit.TurnTicks == 0)
        {
            unit.StepActive = false;
            return;
        }

        unit.StepKind = StepKind.Stop;
        unit.StepTo = unit.StepFrom;
        unit.StepDuration = StepUnit;
        unit.StepRemaining = StepUnit;
        unit.StepForced = false;
    }

    /// <summary>
    /// Ends a start whose unit has not begun to drive (turning on the spot for it, or turned and about to go): the cell it reserved
    /// is freed at once (<see cref="GiveUpStart"/> for the rest). A pushed unit's start (<see cref="Unit.StepForced"/>) is left alone:
    /// it is another unit's demand for the cell, not an order of its own. No order and no new way gives it up (a new way is planned
    /// from the cell it is pushed to, <see cref="WayStart"/>, <see cref="SuspendTurn"/>); only a corner or its cell closed ends it
    /// (<see cref="BreakOffStart"/>). False when the unit is on no such start.
    /// </summary>
    private bool TryBreakOffTurn(Unit unit) => !unit.StepForced && EndStart(unit);

    /// <summary>
    /// The rule of a start the unit has not begun to drive: kept only while its way leads on through the reserved cell (a pushed unit's
    /// needs none), otherwise given up (<see cref="TryBreakOffTurn"/>). It runs before the step advances, also for a unit that is
    /// disabled and so does not advance it: a frozen unit holds no cell it has no way through, its segment under way just waits.
    /// </summary>
    private void KeepOrGiveUpStart(Unit unit)
    {
        if (unit.StepKind == StepKind.Start && !unit.StepForced && !(unit.PathIndex < unit.Path.Count && unit.Path[unit.PathIndex] == unit.StepTo))
            TryBreakOffTurn(unit);
    }

    /// <summary>Whether the cell of a start is closed, or a corner of its diagonal (<see cref="StepRefused"/>): looked at where a segment ends and where the drive begins.</summary>
    private bool StartClosed(Unit unit) =>
        StepRefused(unit, NavFor(unit.Layer), unit.StepFrom, unit.StepTo) || !NavFor(unit.Layer).IsPassable(unit.StepTo.X, unit.StepTo.Y, unit.Stats.Movement);

    /// <summary>The start of <see cref="TryBreakOffTurn"/> whoever began it: its cell freed, the rest given up (<see cref="GiveUpStart"/>).</summary>
    private bool EndStart(Unit unit)
    {
        if (!TurningForStart(unit))
            return false;
        ReleaseCell(unit, unit.Layer & 1, unit.StepTo.X, unit.StepTo.Y);
        GiveUpStart(unit);
        return true;
    }

    /// <summary>
    /// A start broken off by a corner or its cell closed during the turn: the unit rests on its cell, and a way that was planned from
    /// the cell it was to reach (PlanPathCore plans from the end of a step) is planned again from where it stands, not left for
    /// StepGround to set the unit down two cells away. The live path for a push, whose way is planned from the cell it is pushed to;
    /// a safety net for any other start, whose way every planner plans from the unit's own cell (<see cref="WayStart"/>).
    /// </summary>
    private void BreakOffStart(Unit unit)
    {
        if (EndStart(unit) && unit.PathIndex < unit.Path.Count && !NextToOrOn(unit.StepFrom, unit.Path[unit.PathIndex]))
            ReplanToPathEnd(unit);
    }

    // The cells of a way come from a save unchecked: the differences are taken in long, so far cells neither throw nor wrap into neighbours.
    private static bool NextToOrOn((int X, int Y) a, (int X, int Y) b) => System.Math.Abs((long)a.X - b.X) <= 1 && System.Math.Abs((long)a.Y - b.Y) <= 1;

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
        unit.BuildArm != BuildArmPhase.Down || // a builder with its crane out (SimWorld.BuildArm)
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

    /// <summary>
    /// Whether a unit of the class may step from a cell to a neighbour, by the pathfinders' rule (<see cref="NavGrid.CanStep"/>).
    /// Public for the interface's edge grid, which shows exactly the steps the units take (a read, no state).
    /// </summary>
    public static bool CanStepTo(NavGrid nav, MovementClass movement, (int X, int Y) from, int x, int y) => nav.CanStep(from.X, from.Y, x - from.X, y - from.Y, movement);

    private static bool OnWayOf(Unit unit, int x, int y)
    {
        for (var i = unit.PathIndex; i < unit.Path.Count && i < unit.PathIndex + 3; i++)
        {
            if (unit.Path[i] == (x, y))
                return true;
        }

        return false;
    }

    /// <summary>
    /// A pushed unit steps to the cell, whatever its order; it keeps the order (a way it had is planned again where it arrives). It
    /// turns towards the cell first, starts, and stops there or goes on along its way (AdvanceStep, StepGround). Its start is the one
    /// kind that needs no way through its cell to be kept (<see cref="Unit.StepForced"/>); its turn begins on its own next tick.
    /// </summary>
    private void BeginForcedStep(Unit unit, (int X, int Y) cell)
    {
        var from = unit.Position.Cell;
        ClaimCell(unit, unit.Layer & 1, cell.X, cell.Y);
        BeginStep(unit, StepKind.Start, from, cell, StepTime(StraightStepTime(unit, from), cell.X != from.X && cell.Y != from.Y ? DiagonalFactor : StraightFactor));
        unit.StepForced = true;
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
