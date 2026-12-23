using Earth2150.Formats.Par;
using EarthTool.PAR.Enums;
using Xunit;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The edges of a UCS scaffold in the two passes of its effect (ScaffoldEdges, issue #196). An edge is written as its cell's column
/// and row and the side it faces: "10E" is the east side of the cell one to the east of the building's own.
/// </summary>
public class ScaffoldEdgesTests
{
    private const CopulaAnimationFlags North = CopulaAnimationFlags.CloseNorth, East = CopulaAnimationFlags.CloseEast,
        South = CopulaAnimationFlags.CloseSouth, West = CopulaAnimationFlags.CloseWest;

    private static (int X, int Y)[] Block(int width, int height) =>
        Enumerable.Range(0, width * height).Select(i => (i % width, i / width)).ToArray();

    private static string Text(IEnumerable<ScaffoldEdge> edges) =>
        string.Join(" ", edges.Select(e => $"{e.X}{e.Y}{"NESW"[e.Side]}").Order(StringComparer.Ordinal));

    [Theory]
    // One cell: the named side alone is left for the second pass; the side turns with the building.
    [InlineData(1, 1, North, 0, "00E 00S 00W", "00N")]
    [InlineData(1, 1, North, 1, "00N 00S 00W", "00E")]
    [InlineData(1, 1, North, 2, "00E 00N 00W", "00S")]
    [InlineData(1, 1, North, 3, "00E 00N 00S", "00W")]
    [InlineData(1, 1, East, 0, "00N 00S 00W", "00E")]
    [InlineData(1, 1, East, 3, "00E 00S 00W", "00N")]
    [InlineData(1, 1, South, 0, "00E 00N 00W", "00S")]
    [InlineData(1, 1, West, 0, "00E 00N 00S", "00W")]
    [InlineData(1, 1, CopulaAnimationFlags.None, 0, "00E 00N 00S", "00W")] // no side named: read as west
    [InlineData(1, 1, North | East, 0, "00E 00S 00W", "00N")] // several, but not all: north, east, south, west in this order
    [InlineData(1, 1, East | South, 0, "00N 00S 00W", "00E")]
    // 2 x 2, closing east (COPULA_UCS1, 4, 5, 7) at each quarter turn.
    [InlineData(2, 2, East, 0, "00N 00W 01S 01W", "10E 10N 11E 11S")]
    [InlineData(2, 2, East, 1, "00N 00W 10E 10N", "01S 01W 11E 11S")]
    [InlineData(2, 2, East, 2, "10E 10N 11E 11S", "00N 00W 01S 01W")]
    [InlineData(2, 2, East, 3, "01S 01W 11E 11S", "00N 00W 10E 10N")]
    // Three rows along the closing: the middle one belongs to the first pass.
    [InlineData(2, 3, North, 0, "01W 02S 02W 11E 12E 12S", "00N 00W 10E 10N")]
    [InlineData(2, 3, North, 2, "00N 00W 01W 10E 10N 11E", "02S 02W 12E 12S")]
    [InlineData(3, 2, North, 1, "00N 00W 01S 01W 10N 11S", "20E 20N 21E 21S")]
    [InlineData(3, 2, North, 3, "10N 11S 20E 20N 21E 21S", "00N 00W 01S 01W")]
    // All four sides: everything at once, at any turn.
    [InlineData(1, 1, North | East | South | West, 1, "00E 00N 00S 00W", "")]
    [InlineData(2, 3, North | East | South | West, 0, "00N 00W 01W 02S 02W 10E 10N 11E 12E 12S", "")]
    public void The_first_pass_takes_the_half_away_from_the_named_side_and_the_second_the_rest(int width, int height, CopulaAnimationFlags flags,
        int quarter, string first, string second)
    {
        var edges = ScaffoldEdges.Of(Block(width, height), flags | CopulaAnimationFlags.Animated, quarter);
        Assert.Equal(first, Text(edges.First));
        Assert.Equal(second, Text(edges.Second));
    }

    [Fact]
    public void The_edges_of_a_notch_count_and_cells_are_offsets_from_the_buildings_own()
    {
        // "##." over "###", the building's own cell the second of the lower row.
        var edges = ScaffoldEdges.Of([(-1, -1), (0, -1), (-1, 0), (0, 0), (1, 0)], North, 0);
        Assert.Equal("-10S -10W 00S 10E 10S", Text(edges.First));
        Assert.Equal("-1-1N -1-1W 0-1E 0-1N 10N", Text(edges.Second));
        Assert.Empty(ScaffoldEdges.Of([], North, 0).First);
    }

    [Fact]
    public void An_edge_gives_its_middle_and_the_vertex_at_its_north_or_west_end()
    {
        Assert.Equal(((2.5f, 3f), (2, 3)), Place(0));
        Assert.Equal(((3f, 3.5f), (3, 3)), Place(1));
        Assert.Equal(((2.5f, 4f), (2, 4)), Place(2));
        Assert.Equal(((2f, 3.5f), (2, 3)), Place(3));

        static ((float X, float Y) Middle, (int X, int Y) Vertex) Place(int side)
        {
            var edge = new ScaffoldEdge(2, 3, side);
            return (edge.Middle, edge.Vertex);
        }
    }
}
