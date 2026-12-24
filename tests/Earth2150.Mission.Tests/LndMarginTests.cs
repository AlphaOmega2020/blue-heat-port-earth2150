using System.Text;
using Earth2150.Formats.Lnd;
using Xunit;

namespace Earth2150.Mission.Tests;

/// <summary>The border width of a level terrain as the LND reader hands it on (issue #108): a broken file cannot overflow the simulation's arithmetic.</summary>
public class LndMarginTests
{
    /// <summary>A version 3 LND file of 4 × 4 vertices, flat and dry, with the given border width.</summary>
    private static byte[] Lnd(int margin)
    {
        const int width = 4, height = 4, vertices = width * height;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(new byte[] { 0x4C, 0x44, 0x00, 3 }); // 'L', 'D', version 3
        writer.Write(width);
        writer.Write(height);
        writer.Write(margin);
        foreach (var text in new[] { "T", "TEREN1" })
        {
            writer.Write(text.Length);
            writer.Write(Encoding.Latin1.GetBytes(text));
        }

        writer.Write(new byte[vertices * 2]); // heights
        writer.Write(new byte[vertices]); // tunnels
        writer.Write(new byte[vertices]); // terrain
        writer.Write(new byte[vertices]); // resources
        writer.Write(0u); // default water
        writer.Write(new byte[vertices * 2]); // water levels
        writer.Flush();
        return stream.ToArray();
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(4, 4)]
    [InlineData(5, 4)] // wider than the map: the map's own width closes all of it as well
    [InlineData(int.MaxValue, 4)]
    [InlineData(-1, -1)]
    [InlineData(int.MinValue, -1)] // no border
    public void A_border_wider_than_the_map_is_cut_to_the_map_and_a_negative_one_means_none(int margin, int expected)
    {
        var file = LndFile.Parse(Lnd(margin), resourceType: null);
        Assert.Equal(4, file.Width); // the fixture reads back as written
        Assert.Equal(expected, file.Margin); // so that the simulation's Margin * 2 (SimWorld.Border) cannot overflow
    }
}
