using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Aircraft in height bands (issue #36; rules read from Earth2150.exe 0x4B22F0, 0x4B5210, 0x4B3C20, 0x4AE810, see
/// docs/roadmap/simulation.md). Over every surface cell there are 15 bands, 0 to 14. An aircraft holds the band it flies in
/// and the ones next to it, so at most five fit above one cell (bands 1, 4, 7, 10, 13). It flies cell by cell towards its goal like
/// ground units step: for each step it takes the band it needs above the next cell, the same or one up or down, preferring the way
/// back to the cruising band 4; when all are taken it pushes an aircraft hovering there one band up, or waits. Landing and take-off
/// are in SimWorld.Landing (issue #6). Like the cells of ground units, the grid of bands is derived from the aircraft's own
/// state every tick (neither saved nor hashed). Tall buildings take the bands from the ground up to their box tops
/// (<see cref="ClearanceAt"/>), so aircraft over them fly higher; that grid too is derived from the buildings every tick.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Height bands over a cell (the original's word at 0x7E80A0 has them in bits 0 to 14).</summary>
    public const int AirBandCount = 15;
    /// <summary>The band aircraft cruise in (the planner's target band, 0x4AE810).</summary>
    public const int CruiseBand = 4;
    /// <summary>Ticks an aircraft whose next cell has no free band waits before it climbs or sinks on the spot to get past.</summary>
    private const int EvadeAfterTicks = 3;

    private ushort[]? _airBands;
    private readonly List<int> _airBandsUsed = [];
    // The aircraft flying in bands (id order), gathered with the grid, so pushes and band checks look at them instead of every unit.
    private readonly List<Unit> _aircraft = [];
    private byte[]? _clearances;
    private readonly List<int> _clearancesUsed = [];

    /// <summary>The bands an aircraft in <paramref name="band"/> holds: that one and its neighbours (clipped at the ends).</summary>
    private static ushort BandMask(int band) =>
        (ushort)((band > 0 ? 1 << (band - 1) : 0) | 1 << band | (band < AirBandCount - 1 ? 1 << (band + 1) : 0));

    // LC building transporters fly far above the bands (SimWorld.LcDelivery); landed aircraft hold a ground cell instead (SimWorld.Landing).
    private static bool FliesInBands(Unit unit) =>
        unit.IsAlive && !unit.IsStructure && unit.Stats.Movement == MovementClass.Air && unit.Layer == SurfaceLayer && unit.DeliveryRole == DeliveryRole.None &&
        !unit.IsGrounded;

    /// <summary>The bands taken above a cell (bit per band; bit 15: an LC building in the air over it), or 0.</summary>
    public int AirBandsAt(int x, int y) =>
        _airBands != null && Nav.InBounds(x, y) && _airBands.Length == Nav.Width * Nav.Height ? _airBands[y * Nav.Width + x] : 0;

    /// <summary>
    /// The height bands from the ground up that a building takes above a cell, 0 to 15 (the original's nibble per cell at 0x7E00A0,
    /// written with the building's cells by 0x419E80 → 0x54BCF0 from its mesh's box tops): aircraft count them as held
    /// (the planner, 0x4AE810, adds (1 &lt;&lt; clearance) − 1 to the cell's bands).
    /// </summary>
    public int ClearanceAt(int x, int y) =>
        _clearances != null && Nav.InBounds(x, y) && _clearances.Length == Nav.Width * Nav.Height ? _clearances[y * Nav.Width + x] : 0;

    /// <summary>The bands below a cell's clearance, as band bits.</summary>
    private ushort ClearanceBits((int X, int Y) cell) => (ushort)((1 << ClearanceAt(cell.X, cell.Y)) - 1);

    /// <summary>The bands no aircraft can take above a cell: those aircraft hold and those below the cell's clearance.</summary>
    private int BandsTakenAt(int x, int y) => AirBandsAt(x, y) | ClearanceBits((x, y));

    /// <summary>
    /// Writes the clearance of every building's cells (box tops from its <see cref="FootprintShape.Clearances"/>), in id order, the
    /// later building's value winning on a shared cell as the original's last stamp does. Buildings under construction count with
    /// the building they become; an LC building in the air does not count until it has touched down.
    /// </summary>
    private void StampClearances()
    {
        if (_clearances == null || _clearances.Length != Nav.Width * Nav.Height)
        {
            _clearances = new byte[Nav.Width * Nav.Height];
            _clearancesUsed.Clear();
        }

        foreach (var index in _clearancesUsed)
            _clearances[index] = 0;
        _clearancesUsed.Clear();
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || !unit.IsStructure || unit.InDelivery || unit.Layer != SurfaceLayer || unit.Stats.Structure?.Footprint is not { } shape)
                continue;
            var bucket = FootprintShape.Bucket(unit.Heading);
            if (shape.Clearances(bucket) is not { } clearances)
                continue;
            var offsets = shape.Offsets(bucket);
            var anchor = unit.Position.Cell;
            for (var i = 0; i < offsets.Count; i++)
            {
                int x = anchor.X + offsets[i].X, y = anchor.Y + offsets[i].Y;
                if (!Nav.InBounds(x, y))
                    continue;
                var index = y * Nav.Width + x;
                if (_clearances[index] == clearances[i])
                    continue;
                if (_clearances[index] == 0)
                    _clearancesUsed.Add(index);
                _clearances[index] = clearances[i];
            }
        }
    }

    private ushort[] BandGrid()
    {
        if (_airBands == null || _airBands.Length != Nav.Width * Nav.Height)
        {
            _airBands = new ushort[Nav.Width * Nav.Height];
            _airBandsUsed.Clear();
        }

        return _airBands;
    }

    private void MarkBands(int band, int x, int y) => MarkBandBits(BandMask(band), x, y);

    private void MarkBandBits(ushort bits, int x, int y)
    {
        if (!Nav.InBounds(x, y))
            return;
        var grid = BandGrid();
        var index = y * Nav.Width + x;
        if (grid[index] == 0)
            _airBandsUsed.Add(index);
        grid[index] |= bits;
    }

    /// <summary>Fills the grid from the aircraft (in id order); one found in bands another holds takes the nearest free band.</summary>
    private void RebuildAirBands()
    {
        StampClearances();
        var grid = BandGrid();
        foreach (var index in _airBandsUsed)
            grid[index] = 0;
        _airBandsUsed.Clear();
        _aircraft.Clear();
        foreach (var unit in _units)
        {
            if (!FliesInBands(unit))
                continue;
            _aircraft.Add(unit);
            var from = unit.StepActive ? unit.StepFrom : unit.Position.Cell;
            var to = unit.StepActive ? unit.StepTo : from;
            if (!unit.StepActive)
                unit.AirBandFrom = unit.AirBand;
            // In bands another aircraft holds, or below a building's top: the nearest free band (upwards first).
            if ((BandsTakenAt(from.X, from.Y) & BandMask(unit.AirBandFrom)) != 0 && NearestFreeBand(unit.AirBandFrom, from, from) is { } leaving)
            {
                unit.AirBandFrom = leaving;
                if (!unit.StepActive)
                    unit.AirBand = leaving;
            }

            if (unit.StepActive && (BandsTakenAt(to.X, to.Y) & BandMask(unit.AirBand)) != 0 && NearestFreeBand(unit.AirBand, to, to) is { } entering)
                unit.AirBand = entering;
            MarkBands(unit.AirBandFrom, from.X, from.Y);
            MarkBands(unit.AirBand, to.X, to.Y);
        }

        MarkDeliveryBands(); // bit 15 over LC buildings in the air (SimWorld.LcDelivery)
    }

    private bool BandsFree(int band, (int X, int Y) a, (int X, int Y) b) =>
        (BandsTakenAt(a.X, a.Y) & BandMask(band)) == 0 && (BandsTakenAt(b.X, b.Y) & BandMask(band)) == 0;

    /// <summary>The free band closest to <paramref name="from"/> (upwards first) above both cells, or null.</summary>
    private int? NearestFreeBand(int from, (int X, int Y) a, (int X, int Y) b)
    {
        for (var d = 1; d < AirBandCount; d++)
        {
            if (from + d < AirBandCount && BandsFree(from + d, a, b))
                return from + d;
            if (from - d >= 0 && BandsFree(from - d, a, b))
                return from - d;
        }

        return null;
    }

    /// <summary>
    /// The band an aircraft takes above the next cell: its own or one up or down, the one towards the cruising band first;
    /// -1 when all of them are taken.
    /// </summary>
    private int ChooseBand(Unit unit, int x, int y)
    {
        var taken = BandsTakenAt(x, y);
        var band = unit.AirBand;
        var toward = band < CruiseBand ? band + 1 : band > CruiseBand ? band - 1 : band;
        if (Free(toward))
            return toward;
        if (Free(band))
            return band;
        if (Free(band + 1))
            return band + 1;
        return Free(band - 1) ? band - 1 : -1;

        bool Free(int candidate) => candidate >= 0 && candidate < AirBandCount && (taken & BandMask(candidate)) == 0;
    }

    /// <summary>
    /// All the bands the aircraft could take above a cell are held: an aircraft hovering there is pushed one band up (the original pushes
    /// the blocker up, recursively, to the top band). True when one moved.
    /// </summary>
    private bool PushUp(Unit unit, (int X, int Y) cell)
    {
        var wanted = (ushort)(BandMask(unit.AirBand) | BandMask(System.Math.Min(unit.AirBand + 1, AirBandCount - 1)) | BandMask(System.Math.Max(unit.AirBand - 1, 0)));
        foreach (var other in _aircraft)
        {
            if (other == unit || !Hovers(other, cell) || (BandMask(other.AirBand) & wanted) == 0 || !RaiseBand(other, cell))
                continue;
            RecomputeBandsAt(cell);
            return true;
        }

        return false;
    }

    private static bool Hovers(Unit unit, (int X, int Y) cell) =>
        FliesInBands(unit) && !unit.StepActive && unit.Path.Count == 0 && unit.Position.Cell == cell;

    /// <summary>
    /// Raises a hovering aircraft one band, first raising the hovering ones above it in the way; false (nothing more raised) when the
    /// band is held by one on its way or the top is reached. A raised aircraft never takes a band another holds.
    /// </summary>
    private bool RaiseBand(Unit aircraft, (int X, int Y) cell)
    {
        var up = aircraft.AirBand + 1;
        if (up >= AirBandCount)
            return false;
        foreach (var other in _aircraft)
        {
            if (other != aircraft && other.AirBand > aircraft.AirBand && Hovers(other, cell) && (BandMask(other.AirBand) & BandMask(up)) != 0 &&
                !RaiseBand(other, cell))
                return false;
        }

        if ((OthersBandsAt(aircraft, cell) & BandMask(up)) != 0)
            return false;
        aircraft.AirBand = up;
        return true;
    }

    private void RecomputeBandsAt((int X, int Y) cell)
    {
        var grid = BandGrid();
        var index = cell.Y * Nav.Width + cell.X;
        var taken = OthersBandsAt(null, cell);
        if (grid[index] == 0 && taken != 0)
            _airBandsUsed.Add(index); // cleared with the others at the next rebuild
        grid[index] = taken;
    }

    /// <summary>The bands other aircraft than <paramref name="self"/> hold above a cell.</summary>
    private ushort OthersBandsAt(Unit? self, (int X, int Y) cell)
    {
        ushort taken = 0;
        foreach (var other in _aircraft)
        {
            if (other == self || !FliesInBands(other))
                continue;
            if (other.StepActive)
            {
                if (other.StepFrom == cell)
                    taken |= BandMask(other.AirBandFrom);
                if (other.StepTo == cell)
                    taken |= BandMask(other.AirBand);
            }
            else if (other.Position.Cell == cell)
            {
                taken |= BandMask(other.AirBand);
            }
        }

        return taken;
    }

    /// <summary>An idle aircraft that was pushed up or down sinks or climbs back to the cruising band, a band every second.</summary>
    private void SettleAirBand(Unit unit)
    {
        if (!FliesInBands(unit) || unit.AirPhase != AirPhase.Flying || unit.StepActive || unit.AirBand == CruiseBand || (Tick + unit.Id) % TicksPerSecond != 0)
            return;
        var toward = unit.AirBand < CruiseBand ? unit.AirBand + 1 : unit.AirBand - 1;
        var cell = unit.Position.Cell;
        if (((OthersBandsAt(unit, cell) | ClearanceBits(cell)) & BandMask(toward)) != 0)
            return;
        unit.AirBand = toward;
        RecomputeBandsAt(cell);
    }

    /// <summary>
    /// Adds the cells of the straight line from <paramref name="from"/> (left out) to <paramref name="to"/>, each next to the one before
    /// (the original's route for aircraft is such a line, Earth2150.exe 0x5655C0).
    /// </summary>
    private static void AddStraightLine(List<(int X, int Y)> path, (int X, int Y) from, (int X, int Y) to)
    {
        int dx = System.Math.Abs(to.X - from.X), dy = System.Math.Abs(to.Y - from.Y);
        int sx = from.X < to.X ? 1 : -1, sy = from.Y < to.Y ? 1 : -1;
        int x = from.X, y = from.Y, error = dx - dy;
        while ((x, y) != to)
        {
            var doubled = 2 * error;
            if (doubled > -dy)
            {
                error -= dy;
                x += sx;
            }

            if (doubled < dx)
            {
                error += dx;
                y += sy;
            }

            path.Add((x, y));
        }
    }

    /// <summary>
    /// An aircraft at rest on a cell flies along its path one step at a time, in the band <see cref="ChooseBand"/> gives for the next
    /// cell. It turns while it flies. A cell without a free band makes it wait; after <see cref="MaxWaitTicks"/> it gives its order up.
    /// </summary>
    private void StepAir(Unit unit)
    {
        if (unit.Speed <= Fix.Zero || !FliesInBands(unit))
            return;
        for (var guard = 0; guard < MaxStepsPerTick && unit.Path.Count > 0 && !unit.StepActive && unit.LiftTicks == 0; guard++)
        {
            var here = unit.Position.Cell;
            var next = unit.Path[unit.PathIndex];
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
            {
                ReplanToPathEnd(unit); // set down elsewhere: the line starts from here
                return;
            }

            var band = ChooseBand(unit, next.X, next.Y);
            if (band < 0 && PushUp(unit, next))
                band = ChooseBand(unit, next.X, next.Y);
            if (band < 0 && unit.WaitTicks >= EvadeAfterTicks)
            {
                // Nobody to push (both are on their way): climb or sink on the spot to a band free above both cells, then go on.
                var others = (ushort)(OthersBandsAt(unit, here) | OthersBandsAt(unit, next) | ClearanceBits(here) | ClearanceBits(next));
                for (var d = 1; d < AirBandCount && band < 0; d++)
                    band = Open(unit.AirBand + d) ? unit.AirBand + d : Open(unit.AirBand - d) ? unit.AirBand - d : -1;
                if (band >= 0)
                {
                    unit.AirBand = band;
                    RecomputeBandsAt(here); // the grid shows its new band above the cell it is over, for the aircraft after it this tick
                }

                bool Open(int candidate) => candidate >= 0 && candidate < AirBandCount && (others & BandMask(candidate)) == 0;
            }

            if (band < 0)
            {
                WaitForCell(unit);
                return;
            }

            unit.WaitTicks = 0;
            unit.AirBandFrom = unit.AirBand;
            unit.AirBand = band;
            MarkBands(band, next.X, next.Y);
            unit.StepActive = true;
            unit.StepKind = StepKind.Plain; // aircraft fly from centre to centre
            unit.StepFrom = here;
            unit.StepTo = next;
            unit.StepDuration = System.Math.Min(StepTime(StraightStepTime(unit, here), next.X != here.X && next.Y != here.Y ? DiagonalFactor : StraightFactor), MaxStepDuration);
            unit.StepRemaining = StagedRemaining(unit);
        }
    }
}
