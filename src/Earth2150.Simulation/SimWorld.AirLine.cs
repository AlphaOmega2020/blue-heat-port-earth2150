using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Which height bands an aircraft takes along its way (issue #103; rules read from Earth2150.exe 0x4AE810, 0x4B25C0, 0x4B23E0, see
/// docs/roadmap/simulation.md "Flight segments"). Levels are absolute: the smoothed ground in steps of 64 plus the band number. From the
/// level it has, the aircraft flies a straight line to the level of the cruising band over the end of its way (at most
/// <see cref="MaxLineCells"/> cells on), taking the free band nearest that line over every cell; from cell to cell its band may change by one
/// against the rise of the ground between them, that rise counted in whole steps of 64 towards zero. So over a hill its band number falls
/// while its height hardly changes, and it climbs before a cliff or a tall building instead of at it. Where that is not enough the band
/// changes on the spot over a cell before it. The line is laid anew on every cell, as in the original; only the next cell is reserved [port]
/// (the original reserves up to six).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The most cells of the way ahead the line of bands looks at (the original lays its route in stretches of up to 19 cells).</summary>
    private const int MaxLineCells = 19;
    /// <summary>All 15 bands.</summary>
    private const int AllBands = (1 << AirBandCount) - 1;
    /// <summary>
    /// How often one line may move a change on the spot to an earlier cell. The port's own bound: the original has none; past it the line
    /// ends before the cell it cannot reach.
    /// </summary>
    private const int MaxLineRetries = 64;

    // The line being laid, cell by cell from the aircraft's own (0): the cell, its smoothed ground, the bands taken there, the bands that
    // can be had over it, whether its band changes on the spot, and the band chosen. Scratch of PlanBands, no state.
    private readonly (int X, int Y)[] _lineCells = new (int X, int Y)[MaxLineCells + 1];
    private readonly int[] _lineGround = new int[MaxLineCells + 1];
    private readonly int[] _lineTaken = new int[MaxLineCells + 1];
    private readonly int[] _lineBands = new int[MaxLineCells + 1];
    private readonly bool[] _lineOnSpot = new bool[MaxLineCells + 1];

    /// <summary>The bands an aircraft can be in where <paramref name="taken"/> are held: free, and so are the ones next to them.</summary>
    private static int OpenBands(int taken)
    {
        taken &= AllBands;
        return ~(taken | taken << 1 | taken >> 1) & AllBands;
    }

    /// <summary>
    /// The open bands over a cell that are at most one level from one of <paramref name="from"/> over the cell next to it (0x4B25C0);
    /// <paramref name="rise"/> is how much higher the ground here is, in whole steps of 64 towards zero.
    /// </summary>
    private static int ReachableBands(int from, int taken, int rise)
    {
        if (System.Math.Abs(rise) > AirBandCount + 1)
            return 0;
        var levels = (long)from << 32;
        levels |= levels << 1 | levels >> 1;
        levels = rise >= 0 ? levels >> rise : levels << -rise;
        return (int)(levels >> 32) & OpenBands(taken);
    }

    /// <summary>The bands that can be reached on the spot from <paramref name="bands"/>, one open band after the other (0x4B23E0).</summary>
    private static int BandsOnTheSpot(int bands, int taken)
    {
        var open = OpenBands(taken);
        for (var b = 1; b < AirBandCount; b++)
        {
            if ((open & 1 << b) != 0 && (bands & 1 << (b - 1)) != 0)
                bands |= 1 << b;
        }

        for (var b = AirBandCount - 2; b >= 0; b--)
        {
            if ((open & 1 << b) != 0 && (bands & 1 << (b + 1)) != 0)
                bands |= 1 << b;
        }

        return bands;
    }

    /// <summary>The band of <paramref name="bands"/> nearest to <paramref name="wanted"/>, upwards first (none: -1).</summary>
    private static int NearestBand(int bands, int wanted)
    {
        for (var d = 0; d < AirBandCount; d++)
        {
            if (wanted + d < AirBandCount && (bands & 1 << (wanted + d)) != 0)
                return wanted + d;
            if (wanted - d >= 0 && (bands & 1 << (wanted - d)) != 0)
                return wanted - d;
        }

        return -1;
    }

    /// <summary>How much higher the ground of a cell of the line is than that of another, in whole steps of 64 towards zero.</summary>
    private int LineRise(int cell, int than) => (_lineGround[cell] - _lineGround[than]) / BandHeightUnits;

    /// <summary>
    /// Lays the line of bands along the aircraft's way from the cell it is over. <paramref name="leave"/> is the band it has to leave this
    /// cell in (another one than it has: it changes its band on the spot first), <paramref name="enter"/> the band over the next cell.
    /// False when it cannot get into the next cell, not even after a change on the spot.
    /// </summary>
    private bool PlanBands(Unit unit, out int leave, out int enter)
    {
        var here = unit.Position.Cell;
        leave = enter = unit.AirBand;
        var cells = LineCells(unit, here);
        while (cells > 0)
        {
            var missed = LayLine(1 << unit.AirBand, cells);
            if (missed != 0)
                missed = LayLineOnTheSpot(1 << unit.AirBand, cells);
            if (missed == 0)
                break;
            cells = missed - 1; // that cell cannot be reached now: the line ends before it
        }

        if (cells <= 0)
            return false;

        // Back from the end: over every cell the band nearest the straight line among those the next cell can be reached from.
        var end = NearestBand(_lineBands[cells], CruiseBand);
        int first = _lineGround[0] / BandHeightUnits + unit.AirBand, last = _lineGround[cells] / BandHeightUnits + end;
        enter = end;
        for (var i = cells - 1; i > 0; i--)
        {
            var back = ReachableBands(1 << enter, _lineTaken[i], LineRise(i, i + 1));
            if (_lineOnSpot[i])
            {
                enter = EnterForChange(ReachableBands(_lineBands[i - 1], _lineTaken[i], LineRise(i, i - 1)), back, _lineBands[i]);
                continue;
            }

            var level = first + (last - first) * i / cells - _lineGround[i] / BandHeightUnits;
            enter = NearestBand(back & _lineBands[i], System.Math.Clamp(level, 0, AirBandCount - 1));
        }

        if (_lineOnSpot[0])
            leave = NearestBand(ReachableBands(1 << enter, _lineTaken[0], LineRise(0, 1)) & _lineBands[0], unit.AirBand);
        return true;
    }

    /// <summary>Fills in the cells of the line: the aircraft's own and those of its way ahead, as long as each is next to the one before. Returns how many lie ahead.</summary>
    private int LineCells(Unit unit, (int X, int Y) here)
    {
        _lineCells[0] = here;
        _lineGround[0] = AirGroundAt(here.X, here.Y);
        _lineTaken[0] = OthersBandsAt(unit, here) | ClearanceBits(here);
        var cells = 0;
        for (var i = unit.PathIndex; i < unit.Path.Count && cells < MaxLineCells; i++)
        {
            var cell = unit.Path[i];
            if (cell == _lineCells[cells] || !NextToOrOn(cell, _lineCells[cells]))
                break;
            cells++;
            _lineCells[cells] = cell;
            _lineGround[cells] = AirGroundAt(cell.X, cell.Y);
            // The grid of bands shows the aircraft's own over the cell it has just left too, until its next rebuild.
            _lineTaken[cells] = cell == unit.StepFrom || cell == here ? OthersBandsAt(unit, cell) | ClearanceBits(cell) : BandsTakenAt(cell.X, cell.Y);
        }

        return cells;
    }

    /// <summary>The bands that can be had over each cell without a change on the spot; returns the first cell none is left for, or 0.</summary>
    private int LayLine(int own, int cells)
    {
        _lineBands[0] = own;
        _lineOnSpot[0] = false;
        return LayOn(1, cells);
    }

    private int LayOn(int from, int cells)
    {
        for (var i = from; i <= cells; i++)
        {
            _lineOnSpot[i] = false;
            _lineBands[i] = ReachableBands(_lineBands[i - 1], _lineTaken[i], LineRise(i, i - 1));
            if (_lineBands[i] == 0)
                return i;
        }

        return 0;
    }

    /// <summary>
    /// The same with changes on the spot: over the aircraft's own cell first, and where a cell still cannot be reached, over the nearest
    /// cell before it where that opens another band (the loop of 0x4AE810 round 0x4B23E0). Returns the cell it fails at, or 0.
    /// </summary>
    private int LayLineOnTheSpot(int own, int cells)
    {
        _lineBands[0] = BandsOnTheSpot(own, _lineTaken[0]);
        _lineOnSpot[0] = _lineBands[0] != own;
        var missed = LayOn(1, cells);
        for (var tries = 0; missed != 0 && tries < MaxLineRetries; tries++)
        {
            var i = missed - 1;
            for (; i >= 0; i--)
            {
                if (_lineOnSpot[i])
                {
                    _lineOnSpot[i] = false; // its change did not help: an earlier one is tried
                    continue;
                }

                var more = BandsOnTheSpot(_lineBands[i], _lineTaken[i]);
                if (more == _lineBands[i])
                    continue;
                _lineBands[i] = more;
                _lineOnSpot[i] = true;
                break;
            }

            if (i < 0)
                return missed;
            missed = LayOn(i + 1, cells);
        }

        return missed;
    }

    /// <summary>
    /// The band to enter a cell in over which the band changes on the spot: the one with the shortest change to a band the next cell can be
    /// reached from, through open bands only (0x4B26F0). A change of no band does not count; of equal ones an upward change wins, among
    /// upward ones the lowest band to enter in, among downward ones the highest.
    /// </summary>
    private static int EnterForChange(int entering, int leaving, int open)
    {
        entering &= open;
        leaving &= open;
        for (var d = 1; d < AirBandCount; d++)
        {
            for (var b = 0; b < AirBandCount; b++)
            {
                if ((entering & 1 << b) != 0 && Joined(b, b + d))
                    return b;
            }

            for (var b = AirBandCount - 1; b >= 0; b--)
            {
                if ((entering & 1 << b) != 0 && Joined(b, b - d))
                    return b;
            }
        }

        // No change joins them: a band that already leads on, else the lowest one [port].
        var both = entering & leaving;
        return NearestBand(both != 0 ? both : entering, 0);

        bool Joined(int from, int to)
        {
            if (to < 0 || to >= AirBandCount || (leaving & 1 << to) == 0 || (entering & 1 << to) != 0)
                return false;
            var between = BandBits(System.Math.Min(from, to), System.Math.Max(from, to));
            return (open & between) == between;
        }
    }

    /// <summary>The bands from <paramref name="low"/> to <paramref name="high"/>, as bits.</summary>
    private static int BandBits(int low, int high) => (1 << (high + 1)) - (1 << low);
}
