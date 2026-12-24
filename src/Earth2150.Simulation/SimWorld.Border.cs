using Earth2150.Simulation.Navigation;

namespace Earth2150.Simulation;

/// <summary>
/// The border of the map (issue #108; docs/roadmap/simulation.md, "Passability"). A level's outer cells, <see cref="TerrainHeights.Margin"/>
/// wide, are closed to everything on the surface (<see cref="TerrainBake.InBorder"/>); nothing is built, dug or levelled there. Aircraft
/// keep out of the outer margin too: the original refuses them a cell there (Earth2150.exe 0x561180, 0x567990, 0x4B4C30), here their
/// goals are cut to the cells inside it. The way is a straight line and these cells a rectangle, so an aircraft inside stays inside, and one
/// that starts outside flies in.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Whether a surface cell lies in the map's closed border (never without terrain or on a map without one).</summary>
    public bool InBorder(int x, int y) => Heights is { } h && TerrainBake.InBorder(h, x, y);

    /// <summary>The width of the margin aircraft keep out of (0: none; never so wide that no cell is left: the airspace is its vertices less twice the margin wide, see <see cref="AirEnd"/>).</summary>
    private int AirMargin => Heights is { Margin: > 0 } h && h.Margin * 2 < System.Math.Min(h.VerticesX, h.VerticesY) ? h.Margin : 0;

    /// <summary>
    /// The first cell past the airspace along an axis of <paramref name="vertices"/> vertices: the original refuses a cell from <c>x &gt;= W - M</c>
    /// on, W counting vertices (0x561326-0x561343), so one cell more than the grid's width less the margin stays open in the east and south.
    /// </summary>
    private int AirEnd(int vertices, int cells) => System.Math.Min(cells, vertices - AirMargin);

    private int AirEndX => AirEnd(Heights?.VerticesX ?? Nav.Width + 1, Nav.Width);

    private int AirEndY => AirEnd(Heights?.VerticesY ?? Nav.Height + 1, Nav.Height);

    /// <summary>Whether an aircraft may be sent to the cell.</summary>
    private bool InAirspace(int x, int y)
    {
        var margin = AirMargin;
        return x >= margin && y >= margin && x < AirEndX && y < AirEndY;
    }

    /// <summary>A goal cut to the cells aircraft may be sent to.</summary>
    private (int X, int Y) CutToAirspace((int X, int Y) goal)
    {
        var margin = AirMargin;
        return (System.Math.Clamp(goal.X, margin, AirEndX - 1), System.Math.Clamp(goal.Y, margin, AirEndY - 1));
    }
}
