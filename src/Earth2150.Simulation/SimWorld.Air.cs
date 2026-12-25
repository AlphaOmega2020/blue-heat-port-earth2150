using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Aircraft in height bands (issue #36; rules read from Earth2150.exe 0x4B22F0, 0x4B5210, 0x4B3C20, 0x4AE810, see
/// docs/roadmap/simulation.md). Over every surface cell there are 15 bands, 0 to 14. An aircraft holds the band it flies in
/// and the ones next to it, so at most five fit above one cell (bands 1, 4, 7, 10, 13). It flies cell by cell towards its goal like
/// ground units step (SimWorld.AirSegments): for each step it takes the band its line gives above the next cell (SimWorld.AirLine); when
/// it can have none there it pushes an aircraft hovering there one band up, or waits. An aircraft that changes its band on the spot
/// holds all bands from the old one to the new one until it is there. Landing and take-off are in SimWorld.Landing (issue #6). Like the
/// cells of ground units, the grid of bands is derived from the aircraft's own
/// state every tick (neither saved nor hashed). Tall buildings take the bands from the ground up to their box tops
/// (<see cref="ClearanceAt"/>), so aircraft over them fly higher; that grid too is derived from the buildings every tick.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Height bands over a cell (the original's word at 0x7E80A0 has them in bits 0 to 14).</summary>
    public const int AirBandCount = 15;
    /// <summary>The band aircraft cruise in (the planner's target band, 0x4AE810).</summary>
    public const int CruiseBand = 4;
    /// <summary>Ticks an aircraft whose next cell others keep it out of waits before it climbs or sinks on the spot to get past.</summary>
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

    /// <summary>The bands an aircraft holds above one of the cells it holds: those it flies in there and the ones next to them.</summary>
    private static ushort HeldBands(Unit unit, (int X, int Y) cell)
    {
        var (low, high) = unit.AirBandsAbove(cell);
        return (ushort)BandBits(System.Math.Max(low - 1, 0), System.Math.Min(high + 1, AirBandCount - 1));
    }

    /// <summary>
    /// Fills the grid from the aircraft (in id order), those on a segment first: they keep the bands they took for it until it ends. One at
    /// rest found in bands another holds (set down there) is put into the nearest free band, and so is one in a landing or pad phase
    /// below a building's top; one that flies climbs out of a building that rises (<see cref="HoldHeight"/>).
    /// </summary>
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
            if (!unit.StepActive)
                continue;
            MarkBandBits(HeldBands(unit, unit.StepFrom), unit.StepFrom.X, unit.StepFrom.Y);
            if (unit.StepTo != unit.StepFrom)
                MarkBandBits(HeldBands(unit, unit.StepTo), unit.StepTo.X, unit.StepTo.Y);
        }

        foreach (var unit in _aircraft)
        {
            if (unit.StepActive)
                continue;
            var cell = unit.Position.Cell;
            var taken = HoldsHeight(unit) ? AirBandsAt(cell.X, cell.Y) : BandsTakenAt(cell.X, cell.Y);
            // The nearest free band, upwards first. [port] An aircraft at rest in bands another holds (placed, set down or moved there
            // by a script) goes to it and takes its height at once, in the next rebuild of the grid, as a segment needs the free band first.
            if ((taken & BandMask(unit.AirBand)) != 0 && NearestFreeBand(unit.AirBand, cell) is { } free)
            {
                unit.AirBand = free;
                SetAirHeight(unit);
            }

            unit.AirBandFrom = unit.AirBand;
            MarkBands(unit.AirBand, cell.X, cell.Y);
        }

        MarkDeliveryBands(); // bit 15 over LC buildings in the air (SimWorld.LcDelivery)
    }

    /// <summary>The free band closest to <paramref name="from"/> (upwards first) above a cell, or null.</summary>
    private int? NearestFreeBand(int from, (int X, int Y) cell)
    {
        var band = NearestBand(OpenBands(BandsTakenAt(cell.X, cell.Y)), from);
        return band >= 0 ? band : null;
    }

    /// <summary>
    /// All the bands the aircraft could take above a cell are held: an aircraft hovering there is pushed one band up (the original pushes
    /// the blocker up, recursively, to the top band). True while one is climbing out of the way: its bands are free only when it has
    /// got there, so the caller looks at them again.
    /// </summary>
    private bool PushUp(Unit unit, (int X, int Y) cell)
    {
        var wanted = (ushort)(BandMask(unit.AirBand) | BandMask(System.Math.Min(unit.AirBand + 1, AirBandCount - 1)) | BandMask(System.Math.Max(unit.AirBand - 1, 0)));
        foreach (var other in _aircraft)
        {
            if (other == unit)
                continue;
            if ((ClimbsAt(other, cell) && (HeldBands(other, cell) & wanted) != 0) ||
                (Hovers(other, cell) && (BandMask(other.AirBand) & wanted) != 0 && RaiseBand(other, cell)))
                return true;
        }

        return false;
    }

    /// <summary>Whether an aircraft is climbing to a higher band on the spot over a cell.</summary>
    private static bool ClimbsAt(Unit unit, (int X, int Y) cell) =>
        unit.StepActive && unit.StepKind == StepKind.Vertical && unit.StepTo == cell && unit.AirBand > unit.AirBandFrom && FliesInBands(unit) && !unit.IsDisabled;

    private static bool Hovers(Unit unit, (int X, int Y) cell) =>
        FliesInBands(unit) && !unit.StepActive && unit.Path.Count == 0 && unit.Position.Cell == cell;

    /// <summary>
    /// Sends a hovering aircraft one band up, first the hovering ones above it in the way: it follows when they are out of it. False (nothing
    /// more raised) when the band is held by one on its way, the top is reached or the aircraft cannot move. A raised aircraft never
    /// takes a band another holds.
    /// </summary>
    private bool RaiseBand(Unit aircraft, (int X, int Y) cell)
    {
        var up = aircraft.AirBand + 1;
        if (up >= AirBandCount || aircraft.IsDisabled || aircraft.Speed <= Fix.Zero)
            return false;
        var climbing = false;
        foreach (var other in _aircraft)
        {
            if (other == aircraft)
                continue;
            if (ClimbsAt(other, cell) && (HeldBands(other, cell) & BandMask(up)) != 0)
            {
                climbing = true;
            }
            else if (other.AirBand > aircraft.AirBand && Hovers(other, cell) && (BandMask(other.AirBand) & BandMask(up)) != 0)
            {
                if (!RaiseBand(other, cell))
                    return false;
                climbing = true;
            }
        }

        if (climbing)
            return true;
        if ((OthersBandsAt(aircraft, cell) & BandMask(up)) != 0)
            return false;
        BeginAirVertical(aircraft, up, BandHeightAt(cell, up));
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
            if (other.StepActive ? other.StepFrom == cell || other.StepTo == cell : other.Position.Cell == cell)
                taken |= HeldBands(other, cell);
        }

        return taken;
    }

    /// <summary>
    /// An idle aircraft that was pushed up or down sinks or climbs back to the cruising band, a band at a time on the spot; it begins one
    /// every second at most, and not while another needs the room it holds (<see cref="RoomNeededOver"/>).
    /// </summary>
    private void SettleAirBand(Unit unit)
    {
        if (!FliesInBands(unit) || unit.AirPhase != AirPhase.Flying || unit.StepActive || unit.Rolling || unit.Speed <= Fix.Zero || unit.AirBand == CruiseBand ||
            (Tick + unit.Id) % TicksPerSecond != 0)
            return;
        var toward = unit.AirBand < CruiseBand ? unit.AirBand + 1 : unit.AirBand - 1;
        var cell = unit.Position.Cell;
        if (BandOpenAt(unit, cell, toward) && !RoomNeededOver(unit, cell))
            BeginAirVertical(unit, toward, BandHeightAt(cell, toward));
    }

    /// <summary>
    /// Whether an idle aircraft off the cruising band must stay where it is: another needs the room above its cell, and by moving back
    /// towards band 4, from above or below, it would take the room again, a band at a time, as fast as it is cleared. That is one below it in the bands a building's clearance reaches
    /// into (<see cref="HoldHeight"/>), one taking off from the ground below it (<see cref="LiftOff"/>, <see cref="Climb"/>), or one at rest
    /// that has the cell next on its way and waits to get past (<see cref="StageFromRest"/>; it gives up after <see cref="MaxWaitTicks"/>).
    /// The first two count while they are disabled too: they go on when they are repaired. Pushes still move the one that stays.
    /// [port]: no such rule is read from the original.
    /// </summary>
    private bool RoomNeededOver(Unit unit, (int X, int Y) cell)
    {
        // A landed aircraft is in no list of the bands, but it holds the ground cell: one spinning up there is about to take off.
        if (Find(UnitAt(unit.Layer, cell.X, cell.Y)) is { IsAircraft: true, AirPhase: AirPhase.SpinningUp })
            return true;
        var clearance = ClearanceBits(cell);
        foreach (var other in _aircraft)
        {
            if (other == unit || !FliesInBands(other))
                continue;
            if (other.AirBand < unit.AirBand && (other.StepActive ? other.StepFrom == cell || other.StepTo == cell : other.Position.Cell == cell) &&
                ((HeldBands(other, cell) & clearance) != 0 || other.AirPhase == AirPhase.Climbing))
                return true;
            if (!other.StepActive && !other.IsDisabled && other.AirPhase == AirPhase.Flying && other.PathIndex < other.Path.Count && other.Path[other.PathIndex] == cell)
                return true;
        }

        return false;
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
}
