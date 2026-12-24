using Earth2150.Formats.Mis;
using Earth2150.Simulation.Navigation;
using Xunit;

namespace Earth2150.Mission.Tests;

/// <summary>The bridge pieces a level lays (<see cref="LevelBridges.Lay"/>, which the game's level loader and the headless one both call).</summary>
public class LevelBridgesTests
{
    /// <summary>The MIS record's end numbers, written out: 0 north, 1 south, 2 west, 3 east. An end piece's one open step is outwards, in this direction.</summary>
    [Theory]
    [InlineData(0, 0, -1)]
    [InlineData(1, 0, 1)]
    [InlineData(2, -1, 0)]
    [InlineData(3, 1, 0)]
    public void An_end_piece_of_a_level_opens_one_step_in_the_direction_its_number_names(int part, int dx, int dy)
    {
        var nav = TerrainBake.CreateGrid(new TerrainHeights(9, 9, new int[81]));
        LevelBridges.Lay(nav, new MisBridge("BRIDGE", 4, 4, 0, 1000, part));
        Assert.True(nav.IsDeck(4, 4));
        Assert.True(nav.StepOpen(4, 4, dx, dy), "out of the end");
        foreach (var (sx, sy) in new[] { (0, -1), (0, 1), (-1, 0), (1, 0) }.Where(d => d != (dx, dy)))
            Assert.False(nav.StepOpen(4, 4, sx, sy), $"({sx}, {sy}) is not the way out");
    }

    [Fact]
    public void A_span_of_a_level_has_no_way_out_and_a_piece_off_the_map_is_left_alone()
    {
        var nav = TerrainBake.CreateGrid(new TerrainHeights(9, 9, new int[81]));
        LevelBridges.Lay(nav, new MisBridge("BRIDGE", 4, 4, 0, 1000, -1));
        Assert.True(nav.IsDeck(4, 4));
        Assert.All(new[] { (0, -1), (0, 1), (-1, 0), (1, 0) }, d => Assert.False(nav.StepOpen(4, 4, d.Item1, d.Item2)));
        LevelBridges.Lay(nav, new MisBridge("BRIDGE", 40, 4, 0, 1000, 3));
        Assert.False(nav.IsDeck(40, 4));
    }
}
