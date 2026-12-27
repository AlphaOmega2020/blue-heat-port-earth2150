using Earth2150.UI;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>
/// Where the windows over the field stand (issue #205): above the lists at every window and interface size up to 125 %, over
/// them at 150 % (in wide windows), always whole on the screen and never smaller than their contents.
/// </summary>
public class HudWindowLayoutTests
{
    /// <summary>The HUD's own measures (GameHud.Layout, pixels) for one window size and interface size.</summary>
    private sealed record Screen(float Width, float Height, float InterfaceSize)
    {
        public const float Margin = HudWindowLayout.Margin, MinimapWidth = 280;

        public float Scale => HudWindowLayout.Scale(Width, Height, InterfaceSize);
        public float Gap => 10 * Scale;
        public float Top => TopBarLayout.Edge(Scale);
        public float Lists => Height - Margin - 236 * Scale - Gap;
        public float Minimap => Width - MinimapWidth - Gap;
        public float Card(float units) => Width - MinimapWidth - Gap - units * Scale - Gap;
        public HudWindowSize Designer => new(1300 * Scale, 660 * Scale, HudWindowLayout.MinWidthUnits * Scale, HudWindowLayout.MinHeightUnits * Scale);
    }

    private static readonly (int, int)[] WideSizes = [(1280, 720), (1280, 1024), (1440, 1080), (1920, 1080), (2560, 1440), (3440, 1440), (3840, 2160)];

    /// <summary>Narrow for their height: the scale by height alone would be wider than the screen, so the HUD takes a smaller one.</summary>
    private static readonly (int, int)[] NarrowSizes = [(1280, 1440), (1440, 2560)];

    private static IEnumerable<Screen> Screens(params float[] interfaceSizes) =>
        from size in WideSizes.Concat(NarrowSizes)
        from s in interfaceSizes
        select new Screen(size.Item1, size.Item2, s);

    private static IEnumerable<Screen> WideScreens(params float[] interfaceSizes) =>
        from size in WideSizes
        from s in interfaceSizes
        select new Screen(size.Item1, size.Item2, s);

    [Fact]
    public void Up_to_125_percent_the_window_ends_above_the_lists()
    {
        foreach (var screen in Screens(0.75f, 0.9f, 1f, 1.1f, 1.25f))
        {
            var (y, height) = HudWindowLayout.Down(screen.Top, screen.Lists, screen.Height - Screen.Margin, screen.Designer);
            Assert.True(y >= screen.Top, $"{screen}: begins at {y}, above {screen.Top}");
            Assert.True(y + height <= screen.Lists, $"{screen}: ends at {y + height}, below the lists' top {screen.Lists}");
            Assert.True(height >= screen.Designer.MinHeight, $"{screen}: {height} high, needs {screen.Designer.MinHeight}");
            Assert.Equal(MathF.Floor(y), y); // whole pixels: the texts stay sharp
        }
    }

    /// <summary>The one exception: there the room above the lists is too low for the contents, whatever the (wide) screen.</summary>
    [Fact]
    public void At_150_percent_the_window_lies_over_the_lists_and_whole_on_the_screen()
    {
        foreach (var screen in WideScreens(1.5f))
        {
            Assert.True(screen.Lists - screen.Top < screen.Designer.MinHeight, $"{screen}: there is room above the lists");
            var (y, height) = HudWindowLayout.Down(screen.Top, screen.Lists, screen.Height - Screen.Margin, screen.Designer);
            Assert.Equal(MathF.Ceiling(screen.Top), y);
            Assert.Equal(screen.Designer.MinHeight, height);
            Assert.True(y + height <= screen.Height - Screen.Margin, $"{screen}: ends at {y + height}");
        }
    }

    [Fact]
    public void The_window_is_never_narrower_than_its_contents_and_never_off_the_screen()
    {
        var edges = new HashSet<string>();
        foreach (var screen in Screens(0.75f, 0.9f, 1f, 1.1f, 1.25f, 1.5f))
        {
            foreach (var card in new[] { 240f, 344f }) // a factory's and a squad's command card
            {
                var size = screen.Designer;
                var (cardEdge, screenEdge) = (screen.Card(card), screen.Width - Screen.Margin);
                var right = HudWindowLayout.RightEdge(Screen.Margin, cardEdge, screen.Minimap, screenEdge, size);
                var (x, width) = HudWindowLayout.Across(Screen.Margin, right, size);
                edges.Add(right == cardEdge ? "card" : right == screen.Minimap ? "minimap" : "screen");
                Assert.True(x >= Screen.Margin && x + width <= screenEdge, $"{screen}: {x}..{x + width}");
                Assert.True(width >= size.MinWidth - 0.01f, $"{screen}: {width} wide, needs {size.MinWidth}");
                if (right != screenEdge)
                    Assert.True(x + width <= screen.Minimap, $"{screen}: over the minimap without need");
            }
        }

        Assert.Equal(["card", "minimap", "screen"], edges.Order()); // each step is used somewhere
    }

    /// <summary>By the height alone wherever 938 units fit across the window, so the HUD is as it was there.</summary>
    [Fact]
    public void The_scale_follows_the_height_where_the_window_is_wide_enough()
    {
        foreach (var size in new[] { (1280, 720), (1440, 1080), (1920, 1080), (2560, 1440), (3440, 1440), (3840, 2160), (1920, 1440) })
            foreach (var ui in new[] { 0.75f, 1f, 1.25f, 1.5f })
                Assert.Equal(Math.Clamp(size.Item2 / 1080f, 0.7f, 2.5f) * ui, HudWindowLayout.Scale(size.Item1, size.Item2, ui));
    }

    /// <summary>Narrow for the height: the scale is what puts 938 units between the margins, smaller than by the height.</summary>
    [Theory]
    [InlineData(1280, 1440, 1.25f)]
    [InlineData(1280, 1440, 1.5f)]
    [InlineData(1280, 1024, 1.5f)]
    [InlineData(1440, 2560, 1.5f)]
    public void The_scale_is_cut_where_the_contents_would_not_fit_across(float width, float height, float interfaceSize)
    {
        var byHeight = Math.Clamp(height / 1080f, 0.7f, 2.5f) * interfaceSize;
        var scale = HudWindowLayout.Scale(width, height, interfaceSize);
        Assert.True(scale < byHeight, $"{width} x {height} at {interfaceSize}: {scale} is not below {byHeight}");
        Assert.Equal((width - 2 * HudWindowLayout.Margin) / HudWindowLayout.MinWidthUnits, scale, 4);
    }

    /// <summary>Where nothing fits anyway (the headless window), the cut stops at the scale the smallest height gives.</summary>
    [Theory]
    [InlineData(0.75f)]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public void The_scale_of_a_tiny_window_is_the_smallest_by_height(float interfaceSize) =>
        Assert.Equal(0.7f * interfaceSize, HudWindowLayout.Scale(64, 64, interfaceSize));

    [Theory]
    [InlineData(600, 400, 700)] // the full size fits left of the card
    [InlineData(700, 400, 700)] // just so
    [InlineData(701, 400, 900)] // not any more: up to the minimap
    [InlineData(1300, 900, 900)]
    [InlineData(1300, 901, 1200)] // not even the smallest size: up to the screen's edge
    [InlineData(5000, 5000, 1200)]
    public void The_right_edge_goes_out_only_as_far_as_needed(float wanted, float least, float expected) =>
        Assert.Equal(expected + 10, HudWindowLayout.RightEdge(10, 710, 910, 1210, new HudWindowSize(wanted, 0, least, 0)));

    [Fact]
    public void A_window_smaller_than_the_room_stands_in_its_middle()
    {
        var size = new HudWindowSize(300, 200, 100, 100);
        Assert.Equal((360f, 300f), HudWindowLayout.Across(10, 1010, size));
        Assert.Equal((250f, 200f), HudWindowLayout.Down(100, 600, 900, size));
    }
}
