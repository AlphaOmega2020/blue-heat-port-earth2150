using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Aircraft landing on the ground and taking off again (issue #6; rules read from Earth2150.exe, see docs/roadmap/simulation.md
/// "Landing in detail"). "Landen" makes an aircraft sink band by band over its own cell (0x4B1B70: a step of one band takes 3/4
/// of its air cell cost, it waits 20 ticks while the band below is taken). Down at band 0 it lands when the cell lets it
/// (0x4AD420: a cell class below water, no building or wall; a unit there is pushed aside or waited for, every 20 ticks), and
/// otherwise stays low over the cell: nobody looks for another one. A landed aircraft holds its cell like a ground unit, is a
/// ground target and cannot be pushed. Any order with a way to go makes it take off: its rotor spins up, then it climbs band by
/// band over its cell to the cruising band before it flies on (cases 2 and 10 of 0x4A8A40).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks a landing aircraft waits for the band below or for its cell before it tries again (0x4B1B70).</summary>
    private const int LandingRetryTicks = 20;
    /// <summary>
    /// Ticks a landed aircraft's rotor needs to spin up before it climbs: (126 − rotor) / 6 + 1 with the rotor at rest (case 10 of
    /// 0x4A8A40). The port keeps no rotor speed, so every take-off waits as if the rotor had stopped, jets too [port].
    /// </summary>
    private const int RotorSpinUpTicks = (126 - 0) / 6 + 1;

    /// <summary>Whether the unit takes the "Landen" order: combat aircraft and supply transporters (units\Helicopter.eco, units\Supplier.eco).</summary>
    public static bool CanLand(Unit unit) =>
        unit.IsAlive && unit.IsAircraft && unit.DeliveryRole == DeliveryRole.None && !unit.IsStructure &&
        (HasCombatScript(unit) || unit.Stats.Supply != null);

    /// <summary>"Landen": the aircraft stops and sinks to the ground over the cell it is on (a step under way is finished first).</summary>
    private void OrderLanding(Unit unit)
    {
        unit.Order = UnitOrder.Idle;
        unit.AttackOrderTargetId = 0;
        unit.AttackMoving = false;
        unit.Path.Clear();
        unit.WaitTicks = 0;
        if (unit.IsGrounded)
        {
            unit.AirPhase = AirPhase.Grounded; // an aircraft spinning up stays down
            unit.AirTimer = 0;
            return;
        }

        unit.AirPhase = AirPhase.Descending;
        unit.AirTimer = 0;
    }

    /// <summary>
    /// The aircraft's landing, time on the ground and take-off. Returns true while that takes the tick (it does not fly along a
    /// path then); a flying aircraft returns false and steps as usual.
    /// </summary>
    private bool UpdateAirPhase(Unit unit)
    {
        switch (unit.AirPhase)
        {
            case AirPhase.Flying:
                return false;

            case AirPhase.Low:
                if (unit.Path.Count > 0)
                    unit.AirPhase = AirPhase.Flying; // a new way: it climbs back on its first steps (SimWorld.AirLine)
                return false;

            case AirPhase.Descending:
                if (unit.Path.Count > 0)
                {
                    unit.AirPhase = AirPhase.Flying; // ordered on before it was down: it flies from the band it reached
                    unit.AirTimer = 0;
                    return false;
                }

                Descend(unit);
                return true;

            case AirPhase.Grounded:
                if (unit.AirTimer > 0)
                    unit.AirTimer--;
                else if (unit.Path.Count > 0)
                {
                    unit.AirPhase = AirPhase.SpinningUp;
                    unit.AirTimer = RotorSpinUpTicks;
                }

                return true;

            case AirPhase.SpinningUp:
                if (unit.Path.Count == 0)
                {
                    unit.AirPhase = AirPhase.Grounded; // stopped before it lifted off
                    unit.AirTimer = 0;
                }
                else if (--unit.AirTimer <= 0)
                {
                    LiftOff(unit);
                }

                return true;

            case AirPhase.Climbing:
                Climb(unit);
                return true;

            case AirPhase.PadDescending or AirPhase.OnPad when unit.Path.Count > 0 || unit.Order is not (UnitOrder.Supply or UnitOrder.Harvest):
                // Ordered away from the pad (SimWorld.Rearm), or the order the pad phase belongs to is over (Stop, a trip that ends
                // without a next one, an attack taken over a switched-off pad): it flies on and settles at its cruising band [port].
                unit.AirPhase = AirPhase.Flying;
                unit.AirTimer = 0;
                return false;

            case AirPhase.PadDescending:
                SinkOverPad(unit);
                return true;

            case AirPhase.OnPad:
                if (unit.AirTimer > 0)
                    unit.AirTimer--; // SimWorld.Rearm serves it when the time is up
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// Over a supply centre's pad (SimWorld.Rearm): the "land" mode with the pad's height (0x4A8FC0) takes the aircraft down band by
    /// band to the lowest free band over the pad, without a ground cell; there it waits <see cref="PadServiceTicks"/>. [port] The
    /// original holds the height "building + LN" and turns to the pad's heading before the wait (PAR.md "Supply in the engine");
    /// the port holds the lowest free band and does not turn: no rule depends on either.
    /// </summary>
    private void SinkOverPad(Unit unit)
    {
        if (unit.AirTimer > 0)
        {
            unit.AirTimer--;
            return;
        }

        var cell = unit.Position.Cell;
        if (unit.AirBand > 0)
        {
            if (BandOpenAt(unit, cell, unit.AirBand - 1))
            {
                unit.AirBand--;
                SetAirHeight(unit);
                RecomputeBandsAt(cell);
                unit.AirTimer = BandStepTicks(unit);
                return;
            }

            if (ServedOverPadAt(unit, cell, unit.AirBand - 1))
            {
                // Another aircraft served over the same pad holds the band below: a second one waits for it and tries again every 20 ticks
                // (PAR.md "Supply in the engine": a second transporter cannot take the band; 0x4B1B70 as in the air). Any other aircraft
                // (an idle one parked over the pad) does not make it wait: nothing would ever move that one, it is served at its own band [port].
                unit.AirTimer = LandingRetryTicks;
                return;
            }
        }

        unit.AirPhase = AirPhase.OnPad; // at band 0, or over a building: the lowest band above its top is the pad's floor
        unit.AirTimer = PadServiceTicks;
    }

    /// <summary>
    /// An aircraft whose order was dropped (given away, captured, copied for a new owner), replaced by an attack, or sent on to another
    /// centre's pad flies on from the band it is in and climbs back to the cruising band by itself: the pad phases belong to the order
    /// (Supply or a harvest) and to that pad.
    /// </summary>
    private static void LeavePad(Unit unit)
    {
        if (unit.AirPhase is not (AirPhase.PadDescending or AirPhase.OnPad))
            return;
        unit.AirPhase = AirPhase.Flying;
        unit.AirTimer = 0;
    }

    /// <summary>
    /// Whether <paramref name="band"/> above a cell is free for the aircraft: no other aircraft holds it and it is not below a building's
    /// top (<see cref="ClearanceBits"/>). The same test <see cref="RebuildAirBands"/> lifts an aircraft by, so a descent never steps
    /// into a band the next tick lifts it out of.
    /// </summary>
    private bool BandOpenAt(Unit unit, (int X, int Y) cell, int band) => ((OthersBandsAt(unit, cell) | ClearanceBits(cell)) & BandMask(band)) == 0;

    /// <summary>
    /// Whether another aircraft that is itself in a pad phase over this cell (sinking or served) holds <paramref name="band"/>: that one
    /// leaves when its service is done, so waiting for it ends. An aircraft in any other state has no such end. One pushed up meanwhile
    /// (a climb on the spot, <see cref="StepKind.Vertical"/>) counts at the band it climbs to.
    /// </summary>
    private bool ServedOverPadAt(Unit unit, (int X, int Y) cell, int band)
    {
        var mask = BandMask(band);
        foreach (var other in _aircraft)
        {
            if (other != unit && FliesInBands(other) && other.AirPhase is AirPhase.PadDescending or AirPhase.OnPad && !other.IsDisabled && (!other.StepActive || other.StepKind == StepKind.Vertical) && other.Position.Cell == cell &&
                (BandMask(other.AirBand) & mask) != 0)
                return true;
        }

        return false;
    }

    /// <summary>Ticks of a step of one band up or down: 3/4 of the aircraft's air cell cost (0x4B1B70), at least a tick.</summary>
    private int BandStepTicks(Unit unit) => System.Math.Max((StraightStepTime(unit, unit.Position.Cell) * 3 / 4 + StepUnit - 1) / StepUnit, 1);

    /// <summary>The last step, from band 0 onto the ground: 3/8 of the air cell cost (byte_745DA6), at least a tick.</summary>
    private int TouchdownTicks(Unit unit) => System.Math.Max((StraightStepTime(unit, unit.Position.Cell) * 3 / 8 + StepUnit - 1) / StepUnit, 1);

    private void Descend(Unit unit)
    {
        if (unit.AirTimer > 0)
        {
            unit.AirTimer--;
            return;
        }

        var cell = unit.Position.Cell;
        if (unit.AirBand > 0)
        {
            if ((ClearanceBits(cell) & BandMask(unit.AirBand - 1)) != 0)
            {
                unit.AirPhase = AirPhase.Low; // over a building's top: it stays at the lowest band above it, there is no ground cell
                return;
            }

            if (!BandOpenAt(unit, cell, unit.AirBand - 1))
            {
                unit.AirTimer = LandingRetryTicks; // the band below is taken
                return;
            }

            unit.AirBand--;
            SetAirHeight(unit);
            RecomputeBandsAt(cell);
            unit.AirTimer = BandStepTicks(unit);
            return;
        }

        if (!LandingCellOpen(unit.Layer, cell.X, cell.Y))
        {
            unit.AirPhase = AirPhase.Low; // water, a building, a closed cell: it stays over it
            return;
        }

        var holderId = UnitAt(unit.Layer, cell.X, cell.Y);
        if (holderId != 0 && holderId != unit.Id)
        {
            // A unit on its way is waited for; a standing one, enemy or not, is pushed aside (0x4B38F0); one that cannot be pushed
            // is tried again later, without giving up.
            var pushed = Find(holderId) is { } holder && !holder.StepActive && holder.Path.Count == 0 && CanBePushed(holder) && PushAside(null, holder, 0);
            unit.AirTimer = pushed ? 0 : LandingRetryTicks;
            return;
        }

        if (!ClaimCell(unit, unit.Layer & 1, cell.X, cell.Y))
        {
            unit.AirTimer = LandingRetryTicks;
            return;
        }

        unit.AirPhase = AirPhase.Grounded;
        unit.AirTimer = TouchdownTicks(unit);
        SetAirHeight(unit);
        RecomputeBandsAt(cell); // it leaves the bands
    }

    /// <summary>
    /// Whether an aircraft may land on a surface cell: a class below water (soil, sand, road, bridge deck, bank, slope) that ground
    /// units may enter and no building or wall stands on (0x4AD420; occupancy 4 refuses it). The grid keeps a finished tunnel
    /// entrance and a teleporter's pad passable, so those cells are refused through <see cref="OpenBuildingCells"/> (it reuses a
    /// buffer, no allocation). Underground there is no landing.
    /// </summary>
    private bool LandingCellOpen(int layer, int x, int y) =>
        layer == SurfaceLayer && Nav.InBounds(x, y) && Nav.ClassAt(x, y) < NavGrid.ClassWater && Nav.IsPassable(x, y) &&
        !Covers(OpenBuildingCells(SurfaceLayer, _openCells, null), (x, y));

    /// <summary>
    /// Whether an aircraft holds the ground cell below it like a ground unit: landed or spinning up, and while it climbs through band 0
    /// (the original drops the cell to 1 during the vertical segment and frees it with the next one, simulation.md "Landing in detail").
    /// </summary>
    private static bool HoldsGroundCell(Unit unit) => unit.IsGrounded || (unit.AirPhase == AirPhase.Climbing && unit.AirBand == 0);

    /// <summary>
    /// The rotor has spun up: the aircraft takes band 0 over its cell and climbs (case 2 of 0x4A8A40). An aircraft hovering low over it
    /// (it descended over the landed one, which is not in the bands) is pushed up as in <see cref="Climb"/>: waiting for it would
    /// deadlock, it waits for the cell. The ground cell stays held until the climb leaves band 0 [port].
    /// </summary>
    private void LiftOff(Unit unit)
    {
        var cell = unit.Position.Cell;
        unit.AirBand = 0; // the bands PushUp clears are those of a climb from the ground
        if ((OthersBandsAt(unit, cell) & BandMask(0)) != 0)
        {
            // It waits on the ground: for one it pushed up until that is out of the way, for one on its way it tries again later.
            unit.AirTimer = PushUp(unit, cell) ? 1 : LandingRetryTicks;
            return;
        }

        unit.AirPhase = AirPhase.Climbing;
        unit.AirBandFrom = 0;
        SetAirHeight(unit);
        unit.AirTimer = BandStepTicks(unit);
        MarkBands(0, cell.X, cell.Y);
        if (!_aircraft.Contains(unit))
        {
            // The grounded unit was not in the list; the others see its band 0 from this tick on, not from the next rebuild. Kept in id
            // order, as RebuildAirBands fills it (PushUp and RaiseBand walk it in that order).
            var at = 0;
            while (at < _aircraft.Count && _aircraft[at].Id < unit.Id)
                at++;
            _aircraft.Insert(at, unit);
        }
    }

    private void Climb(Unit unit)
    {
        if (unit.AirTimer > 0)
        {
            unit.AirTimer--;
            return;
        }

        if (unit.AirBand >= CruiseBand)
        {
            unit.AirPhase = AirPhase.Flying;
            return;
        }

        var cell = unit.Position.Cell;
        if ((OthersBandsAt(unit, cell) & BandMask(unit.AirBand + 1)) != 0)
        {
            // One it pushed up is waited for until it is out of the way: the band is looked at again every tick meanwhile.
            unit.AirTimer = PushUp(unit, cell) ? 0 : LandingRetryTicks;
            return;
        }

        if (unit.AirBand == 0)
            ReleaseCell(unit, unit.Layer & 1, cell.X, cell.Y); // the vertical segment is over: the ground cell is free
        unit.AirBand++;
        unit.AirBandFrom = unit.AirBand;
        SetAirHeight(unit);
        RecomputeBandsAt(cell);
        unit.AirTimer = BandStepTicks(unit);
    }
}
