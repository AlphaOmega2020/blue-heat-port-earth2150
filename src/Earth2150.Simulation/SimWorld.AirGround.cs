using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// The ground aircraft fly over (issue #103; rules read from Earth2150.exe 0x561180, 0x547D50, see docs/roadmap/simulation.md
/// "Flight segments"). Heights are in the terrain's raw 8.8 units (256 = one cell). An aircraft in height band b flies 64 × b above the
/// smoothed ground of its cell, a mean over the 5 × 5 cells around it, so it does not follow every bump. The smoothed ground is worked
/// out from the terrain, the water and the bridge decks when it is needed: neither saved nor hashed, and the same in a loaded world [port]
/// (the original keeps it in a grid, written after each bake of the terrain).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The height between two bands (0x4AE810).</summary>
    private const int BandHeightUnits = 64;
    /// <summary>The smoothed ground lies this far above the mean of the cells around (0x561180).</summary>
    private const int AirGroundLift = 384;
    /// <summary>The mean counts as no lower than the cell's own height less this (0x561180).</summary>
    private const int AirGroundDrop = 96;
    /// <summary>The water of a bank cell counts this much lower than it is (0x748ED0).</summary>
    private const int BankWaterDrop = 32;
    /// <summary>Cells on each side of a cell in the window of the mean.</summary>
    private const int AirGroundReach = 2;

    /// <summary>
    /// A cell's own height at its centre (0x547D50): the deck on a bridge, the water on a submerged cell, the higher of ground and water on
    /// a bank, the ground anywhere else. 0 on a map without heights.
    /// </summary>
    private int OwnHeight(int x, int y)
    {
        if (Heights is not { } h)
            return 0;
        if (Nav.IsDeck(x, y))
            return Nav.DeckHeightAt(x, y);
        int g0 = h[x, y], g1 = h[x + 1, y], g2 = h[x, y + 1], g3 = h[x + 1, y + 1];
        int w0 = h.WaterAt(x, y), w1 = h.WaterAt(x + 1, y), w2 = h.WaterAt(x, y + 1), w3 = h.WaterAt(x + 1, y + 1);
        var ground = (g0 + g1 + g2 + g3) / 4;
        var wet = (w0 > g0 ? 1 : 0) + (w1 > g1 ? 1 : 0) + (w2 > g2 ? 1 : 0) + (w3 > g3 ? 1 : 0);
        if (wet == 0)
            return ground;
        var water = (w0 + w1 + w2 + w3) / 4;
        return wet == 4 ? water : System.Math.Max(ground, water - BankWaterDrop);
    }

    /// <summary>
    /// The smoothed ground under aircraft over a cell (0x561180): the mean of the own heights of the 5 × 5 cells around it, at least the
    /// cell's own height less 96, plus 384, rounded down to an even number. A window cell in or before the first row or column
    /// (west and north edge) or past the last one (east and south) counts with the cell's own height; the last cells themselves count with
    /// theirs.
    /// </summary>
    public int AirGroundAt(int x, int y)
    {
        if (Heights is not { } h)
            return AirGroundLift;
        var own = OwnHeight(x, y);
        var sum = 0;
        // Over offsets: a loop to x + 2 itself never ends for a cell at int.MaxValue − 2 (a hand-edited save).
        for (var dy = -AirGroundReach; dy <= AirGroundReach; dy++)
        {
            for (var dx = -AirGroundReach; dx <= AirGroundReach; dx++)
            {
                int wx = x + dx, wy = y + dy;
                sum += wx > 0 && wy > 0 && wx < h.VerticesX - 1 && wy < h.VerticesY - 1 ? OwnHeight(wx, wy) : own;
            }
        }

        const int Cells = (2 * AirGroundReach + 1) * (2 * AirGroundReach + 1);
        return (System.Math.Max(sum / Cells, own - AirGroundDrop) + AirGroundLift) & ~1;
    }

    /// <summary>The height an aircraft in a band flies at over a cell.</summary>
    private int BandHeightAt((int X, int Y) cell, int band) => AirGroundAt(cell.X, cell.Y) + BandHeightUnits * band;

    /// <summary>Puts an aircraft at the height of its band over its cell (set down there, or a landing phase took it to that band), or on the ground when it is landed.</summary>
    private void SetAirHeight(Unit unit)
    {
        var cell = unit.Position.Cell;
        unit.AirHeight = unit.IsGrounded ? OwnHeight(cell.X, cell.Y) : BandHeightAt(cell, unit.AirBand);
        unit.AirHeightFrom = unit.AirHeightTo = unit.AirHeight;
    }
}
