using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// The flight segments of aircraft (issue #103; rules read from Earth2150.exe 0x4AD420 and its tables at 0x745D18, 0x745D58, 0x745DA6 and
/// 0x745DB0, see docs/roadmap/simulation.md "Flight segments"). An aircraft flies a chain of segments like a ground unit's
/// (<see cref="StepKind"/>): it starts from the centre of its cell, crosses cells from entry point to entry point, straight or along a
/// curve, and stops at a centre; it turns on the spot by 45° and climbs or sinks on the spot. Every segment has a height to reach and
/// lasts the longer the more that is above or below; its ticks are fixed when it is staged. It is staged on the tick the one before ends
/// and counts from the next, and no fraction of a tick carries over. The state is that of the ground units' steps, saved and hashed with it.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>
    /// The longest segment of an aircraft in ticks, more than the rules can make: a movement delay of 255 ticks three times over, the
    /// sharpest start (20/8) and a change of height over the terrain's whole range. Segments are bounded by it when they are staged and
    /// when a snapshot restores them.
    /// </summary>
    private const int MaxAirSegmentTicks = 1 << 20;
    /// <summary>How far off the height of its band an aircraft may be before it corrects it on the spot (0x4AD420).</summary>
    private const int AirHeightSlack = 32;

    /// <summary>
    /// The ticks of a start, a crossing or a stop: the time of a straight step times <paramref name="factor"/> / 8, once more for every
    /// half cell of height beyond the first quarter (0x4AD420: 1 up to 64, 2 up to 192, 3 up to 320 …). At least a tick [port].
    /// </summary>
    private static int AirSegmentTicks(int straight, int factor, int rise) =>
        (int)System.Math.Clamp((long)straight * factor * ((System.Math.Abs(rise) + 63) / 128 + 1) / StraightFactor / StepUnit, 1, MaxAirSegmentTicks);

    /// <summary>The ticks of a climb or descent on the spot: 3/4 of a straight step for a band of 64 (0x4AD420). At least a tick [port].</summary>
    private static int AirVerticalTicks(int straight, int rise) =>
        (int)System.Math.Clamp((long)straight * 3 * ((8L * System.Math.Abs(rise) + 504) / 64 + 1) / 64 / StepUnit, 1, MaxAirSegmentTicks);

    /// <summary>
    /// The factor of a start by the direction it faces and the one it goes (0x745D58, 0x745DB2): 8 straight ahead, diagonally too, 17 along
    /// a curve of 45° from a straight direction and of 90° from any, 20 along one of 45° from a diagonal direction.
    /// </summary>
    private static int AirStartFactor(int facing, int turn) => turn == 0 ? StraightFactor : turn == 1 && (facing & 1) != 0 ? 20 : 17;

    /// <summary>The one of the eight directions nearest to a heading.</summary>
    private static int NearestOctant(int heading) => ((heading + Octant / 2) / Octant) & 7;

    /// <summary>
    /// An aircraft follows its way (the caller checked that it has one): from rest it stages its next segment
    /// (<see cref="StageFromRest"/>), under way on the entry point of a cell it goes on across it or stops at its centre.
    /// </summary>
    private void StepAir(Unit unit)
    {
        if (unit.Speed <= Fix.Zero || !FliesInBands(unit))
            return;
        for (var guard = 0; guard < MaxStepsPerTick && unit.Path.Count > 0 && !unit.StepActive && unit.LiftTicks == 0; guard++)
        {
            var here = unit.Position.Cell;
            var next = unit.Path[unit.PathIndex];
            if (unit.Rolling)
            {
                unit.Rolling = false;
                if (!FlyOn(unit, here, next))
                    BeginAirStop(unit);
                return;
            }

            if (next == here)
            {
                unit.PathIndex++;
                if (!ArrivedAtWaypoint(unit))
                {
                    WaitForCell(unit);
                    return;
                }

                continue;
            }

            if (!NextToOrOn(here, next))
                ReplanToPathEnd(unit); // set down elsewhere: the line starts from here
            else
                StageFromRest(unit, here, next);
            return;
        }
    }

    /// <summary>
    /// The next segment of an aircraft at rest on its way to <paramref name="next"/> (0x4AD420): 135° or more off its heading it turns on
    /// the spot, 45° a segment, and a turn once begun goes on until it faces its way; more than 32 off the height it has to leave the cell
    /// at it climbs or sinks on the spot; then it starts, along a curve when it is 45° or 90° off. While it turns it holds no bands over
    /// the next cell [port] (the original has them reserved). Aircraft in the way are pushed up or waited for; after
    /// <see cref="EvadeAfterTicks"/> it changes its band on the spot to get past.
    /// </summary>
    private void StageFromRest(Unit unit, (int X, int Y) here, (int X, int Y) next)
    {
        var octant = OctantOf(here, next);
        if (unit.TurnedOnSpot && BeginAirTurn(unit, octant))
            return;
        if ((ClearanceBits(here) & BandMask(unit.AirBand)) != 0 && HoldHeight(unit))
            return; // a building rose into its bands: out of it first
        var open = PlanBands(unit, out var leave, out var enter);
        if (!open || (leave != unit.AirBand && (AirBandsAt(next.X, next.Y) & AllBands) != 0))
        {
            if (PushUp(unit, next))
                return; // it climbs out of the way: neither the count towards evading nor the one towards giving up runs
            if (!open || unit.WaitTicks < EvadeAfterTicks)
            {
                WaitForCell(unit);
                return;
            }
        }

        // A heading between two of the eight directions (a hull turned to fire) counts as the nearer one [port]; the rest of the turn
        // is spread over the start.
        var facing = NearestOctant(unit.Heading);
        var turn = TurnOctants(facing, octant);
        if (turn > 2 && BeginAirTurn(unit, octant))
            return;
        var height = _lineGround[0] + BandHeightUnits * leave;
        if (leave != unit.AirBand || System.Math.Abs(height - unit.AirHeight) > AirHeightSlack)
        {
            BeginAirVertical(unit, leave, height);
            return;
        }

        unit.StepEntryOctant = facing;
        BeginAirStep(unit, StepKind.Start, here, next, enter, AirStartFactor(facing, turn), (height + _lineGround[1] + BandHeightUnits * enter) / 2);
    }

    /// <summary>
    /// An aircraft under way on the entry point of its cell flies on across it to <paramref name="next"/>, two thirds of the way to the height
    /// wanted there. False when it has to stop at the centre first: its way ends or turns back, a building rose into its bands, it cannot
    /// get into the next cell from the band it is in, or it would be 32 or more off the height of its band over the centre (0x4AD420).
    /// </summary>
    private bool FlyOn(Unit unit, (int X, int Y) here, (int X, int Y) next)
    {
        if (next == here || !NextToOrOn(here, next))
            return false;
        var octant = OctantOf(here, next);
        if (TurnOctants(unit.StepEntryOctant, octant) == 4 || (ClearanceBits(here) & BandMask(unit.AirBand)) != 0)
            return false;
        if (!PlanBands(unit, out var leave, out var enter) || leave != unit.AirBand ||
            System.Math.Abs(HeightAtCentre(unit) - (_lineGround[0] + BandHeightUnits * leave)) >= AirHeightSlack)
            return false;
        var wanted = _lineGround[1] + BandHeightUnits * enter;
        BeginAirStep(unit, StepKind.Cross, here, next, enter, CrossFactor(unit.StepEntryOctant, octant), unit.AirHeight + 2 * (wanted - unit.AirHeight) / 3);
        return true;
    }

    /// <summary>The height an aircraft on an entry point would have over the centre: on by half of its last segment's change (0x4AD420).</summary>
    private static int HeightAtCentre(Unit unit) => unit.AirHeight + (unit.AirHeightTo - unit.AirHeightFrom) / 2;

    // ---------------------------------------------------------------- staging

    private static void BeginAirSegment(Unit unit, StepKind kind, (int X, int Y) from, (int X, int Y) to, int ticks, int height)
    {
        unit.StepActive = true;
        unit.StepKind = kind;
        unit.StepFrom = from;
        unit.StepTo = to;
        unit.StepDuration = unit.StepRemaining = ticks * StepUnit;
        unit.StepForced = false;
        unit.WaitTicks = 0;
        unit.AirBandFrom = unit.AirBand;
        unit.AirHeightFrom = unit.AirHeight;
        unit.AirHeightTo = height;
    }

    /// <summary>Stages a start or a crossing and takes the bands round <paramref name="band"/> over the next cell.</summary>
    private void BeginAirStep(Unit unit, StepKind kind, (int X, int Y) from, (int X, int Y) to, int band, int factor, int height)
    {
        BeginAirSegment(unit, kind, from, to, AirSegmentTicks(StraightStepTime(unit, from), factor, height - unit.AirHeight), height);
        unit.AirBand = band;
        MarkBands(band, to.X, to.Y);
    }

    /// <summary>An aircraft under way stops: from the entry point of its cell to the centre, its height going on by half of its last change.</summary>
    private void BeginAirStop(Unit unit)
    {
        unit.Rolling = false;
        var cell = unit.Position.Cell;
        var height = HeightAtCentre(unit);
        BeginAirSegment(unit, StepKind.Stop, cell, cell, AirSegmentTicks(StraightStepTime(unit, cell), StraightFactor, height - unit.AirHeight), height);
    }

    /// <summary>
    /// Stages a climb or descent on the spot to <paramref name="band"/> at <paramref name="height"/>. The aircraft holds all bands from the old
    /// one to the new one until it ends (0x4B22F0); the caller checked that they are free.
    /// </summary>
    private void BeginAirVertical(Unit unit, int band, int height)
    {
        var cell = unit.Position.Cell;
        BeginAirSegment(unit, StepKind.Vertical, cell, cell, AirVerticalTicks(StraightStepTime(unit, cell), height - unit.AirHeight), height);
        unit.StepEntryOctant = NearestOctant(unit.Heading); // hashed with the segment, saved only while it lasts: set anew, not what a flight left
        unit.AirBand = band;
        MarkBandBits(HeldBands(unit, cell), cell.X, cell.Y);
    }

    /// <summary>Stages the next 45° of a turn on the spot towards <paramref name="octant"/> (3/8 of a straight step); false when the aircraft faces it.</summary>
    private bool BeginAirTurn(Unit unit, int octant)
    {
        var cell = unit.Position.Cell;
        if (!BeginTurnSegment(unit, StraightStepTime(unit, cell), octant * Octant))
            return false;
        // A stop on the centre that lasts as long as the turn, as a ground unit's that gave its start up (GiveUpStart).
        BeginAirSegment(unit, StepKind.Stop, cell, cell, 1, unit.AirHeight);
        unit.StepEntryOctant = NearestOctant(unit.Heading);
        return true;
    }

    /// <summary>
    /// An aircraft at rest keeps the height of its band: more than 32 off (the ground moved, or it stopped on a slope) it climbs or sinks on
    /// the spot, and out of the bands a building has risen into to the lowest one above it. Aircraft hovering in the way of that are
    /// pushed up. True when a segment is staged.
    /// </summary>
    private bool HoldHeight(Unit unit)
    {
        var cell = unit.Position.Cell;
        var band = unit.AirBand;
        if ((ClearanceBits(cell) & BandMask(band)) != 0)
        {
            var above = ClearanceAt(cell.X, cell.Y) + 1;
            if (above >= AirBandCount)
                return false;
            var way = BandBits(band, System.Math.Min(above + 1, AirBandCount - 1));
            if ((OthersBandsAt(unit, cell) & way) != 0)
            {
                foreach (var other in _aircraft)
                {
                    if (other.AirBand > band && Hovers(other, cell) && (BandMask(other.AirBand) & way) != 0 && RaiseBand(other, cell))
                        break;
                }

                return false;
            }

            band = above;
        }

        var height = BandHeightAt(cell, band);
        if (band == unit.AirBand && System.Math.Abs(height - unit.AirHeight) <= AirHeightSlack)
            return false;
        if (unit.Speed <= Fix.Zero)
        {
            // It cannot fly (no unit in the rules): there is no time to take its segment from.
            unit.AirBand = unit.AirBandFrom = band;
            SetAirHeight(unit);
            MarkBands(band, cell.X, cell.Y);
            return false;
        }

        BeginAirVertical(unit, band, height);
        return true;
    }

    /// <summary>Whether an aircraft holds its height by itself (<see cref="HoldHeight"/>): in the landing and pad phases SimWorld.Landing sets it.</summary>
    private static bool HoldsHeight(Unit unit) => unit.AirPhase is AirPhase.Flying or AirPhase.Low;

    // ---------------------------------------------------------------- one tick

    /// <summary>
    /// One tick of an aircraft's segment. Returns whether it is still under way. A start or a crossing ends on the entry point of the next
    /// cell with the aircraft under way (<see cref="Unit.Rolling"/>), any other segment at rest on the centre.
    /// </summary>
    private bool AdvanceAir(Unit unit)
    {
        if (unit.TurnTicks > 0)
        {
            if (TurnOnSpot(unit))
                return true;
            unit.StepActive = false;
            unit.TurnedOnSpot = true; // it turns on until it faces its way (StageFromRest)
            return false;
        }

        var kind = unit.StepKind;
        var before = unit.StepRemaining;
        unit.StepRemaining = System.Math.Max(before - StepUnit, 0);
        MoveAirHeight(unit);
        PlaceOnAirStep(unit, before);
        if (unit.StepRemaining > 0)
            return true;
        unit.StepActive = false;
        unit.AirBandFrom = unit.AirBand;
        if (kind is StepKind.Start or StepKind.Cross)
        {
            unit.Rolling = true;
            unit.StepEntryOctant = OctantOf(unit.StepFrom, unit.StepTo);
            PassWaypoint(unit, unit.StepTo);
        }
        else if (kind == StepKind.Stop && unit.PathIndex < unit.Path.Count && unit.Path[unit.PathIndex] == unit.StepTo)
        {
            unit.PathIndex++;
            ArrivedAtWaypoint(unit);
        }

        return false;
    }

    /// <summary>The height moves evenly over the segment and ends on its target exactly.</summary>
    private static void MoveAirHeight(Unit unit)
    {
        var left = (long)System.Math.Max(unit.StepRemaining, 0);
        unit.AirHeight = unit.AirHeightTo - (int)((unit.AirHeightTo - unit.AirHeightFrom) * left / unit.StepDuration);
    }

    /// <summary>
    /// Puts an aircraft on its segment: position and heading. The heading follows the curve; what it was off the direction the segment
    /// begins in is spread over the segment [port]. <paramref name="before"/> is what was left of the segment before this tick.
    /// </summary>
    private static void PlaceOnAirStep(Unit unit, int before)
    {
        var (from, to) = (unit.StepFrom, unit.StepTo);
        if (unit.StepKind == StepKind.Vertical)
            return; // over the centre, its heading as it is
        var entry = unit.StepEntryOctant;
        var octant = from == to ? entry : OctantOf(from, to);
        var fromCentre = unit.StepKind == StepKind.Start;
        var start = fromCentre ? FixVec2.CellCenter(from.X, from.Y) : EntryPoint(from, entry);
        var end = from == to ? FixVec2.CellCenter(to.X, to.Y) : EntryPoint(to, octant);
        var turn = TurnOctants(entry, octant);
        var (position, heading) = PointAt(unit.StepRemaining);
        var off = BinaryAngle.Delta(PointAt(before).Heading, unit.Heading);
        unit.Heading = (heading + (int)((long)off * unit.StepRemaining / before)) & 0xFFFF;
        unit.Position = position;

        (FixVec2 Position, int Heading) PointAt(int left)
        {
            var t = Fix.FromRatio(unit.StepDuration - left, unit.StepDuration);
            if (turn == 0 || left == 0)
                return (left == 0 ? end : InsideStepCells(start + (end - start) * t, from, to, t), octant * Octant);
            if (left == unit.StepDuration)
                return (start, entry * Octant);
            var (point, tangent) = ArcAt(start, end, entry, octant, turn, t, fromCentre);
            return (InsideStepCells(point, from, to, t), BinaryAngle.Atan2(tangent.Y, tangent.X));
        }
    }
}
