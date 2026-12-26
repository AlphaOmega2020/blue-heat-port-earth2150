using Earth2150.UI;
using Earth2150.World;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>
/// The top bar's engine-free part (issue #104): what the line under it says for each cause of a pause and with a speed
/// message, the heights that keep both above the windows, and the bar's place left of the compass when space is short.
/// </summary>
public class TopBarLayoutTests
{
    private const PauseReason Player = PauseReason.Player, Designer = PauseReason.Designer, Research = PauseReason.Research;

    [Theory]
    // Nobody holds the game: nothing to say, or the speed message.
    [InlineData(PauseReason.None, false, TopBarHead.None, false, false, false, false)]
    [InlineData(PauseReason.None, true, TopBarHead.Message, false, false, false, false)]
    // The player alone: "PAUSE", and the key that ends it.
    [InlineData(Player, false, TopBarHead.Pause, false, false, true, true)]
    // An option, both, or one with the player's pause: their names, and no key, since that key would not go on.
    [InlineData(Designer, false, TopBarHead.Options, true, false, true, false)]
    [InlineData(Research, false, TopBarHead.Options, false, true, true, false)]
    [InlineData(Designer | Research, false, TopBarHead.Options, true, true, true, false)]
    [InlineData(Player | Designer, false, TopBarHead.Options, true, false, true, false)]
    [InlineData(Player | Research, false, TopBarHead.Options, false, true, true, false)]
    [InlineData(Player | Designer | Research, false, TopBarHead.Options, true, true, true, false)]
    // A speed message during a pause takes the reasons' place; the hint about orders stays.
    [InlineData(Player, true, TopBarHead.Message, false, false, true, true)]
    [InlineData(Designer | Research, true, TopBarHead.Message, false, false, true, false)]
    [InlineData(Player | Designer, true, TopBarHead.Message, false, false, true, false)]
    public void Line_for_every_cause(PauseReason reasons, bool message, TopBarHead head, bool designer, bool research, bool orders, bool key) =>
        Assert.Equal(new TopBarLine(head, designer, research, orders, key), TopBarLayout.LineOf(reasons, message));

    [Fact]
    public void Line_follows_each_reason_while_the_game_stays_paused()
    {
        var speed = new GameSpeed();
        speed.TogglePlayerPause();
        speed.SetPause(Designer, true);
        speed.SetPause(Research, true);
        var all = TopBarLayout.LineOf(speed.Reasons, message: false);
        Assert.True(all is { Designer: true, Research: true, ContinueKey: false });

        // SetPause reports no change here, the game is still paused; the line has to change all the same.
        Assert.False(speed.SetPause(Designer, false));
        Assert.Equal(new TopBarLine(TopBarHead.Options, false, true, true, false), TopBarLayout.LineOf(speed.Reasons, message: false));
        Assert.False(speed.SetPause(Research, false));
        Assert.Equal(new TopBarLine(TopBarHead.Pause, false, false, true, true), TopBarLayout.LineOf(speed.Reasons, message: false));
    }

    [Fact]
    public void Bar_and_line_end_above_the_edge_at_every_scale()
    {
        var rounded = 0;
        // Every scale the HUD can have (0.7..2.5 by the window's height, times 0.75..1.5), in steps of 0.001.
        for (var i = 525; i <= 3750; i++)
        {
            var scale = i / 1000f;
            var (bar, line) = TopBarLayout.Heights(scale);
            Assert.True(bar + line <= TopBarLayout.Edge(scale), $"{scale}: {bar} + {line} > {TopBarLayout.Edge(scale)}");
            Assert.True(bar <= TopBarLayout.BarUnits * scale && bar > TopBarLayout.BarUnits * scale - 1, $"{scale}: bar {bar}");
            Assert.True(line >= 24 * scale - 1, $"{scale}: line {line}"); // still room for its text
            // Each height rounded on its own would pass the edge at some of these scales, so the rounding matters.
            if (MathF.Round(36 * scale) + MathF.Round(24 * scale) > TopBarLayout.Edge(scale))
                rounded++;
        }

        Assert.True(rounded > 0);
    }

    /// <summary>The campaign's bar in pixels at a scale of 1 (about as measured: 842 wide with normal gaps, 765 with small ones, 690 without the game time).</summary>
    private static TopBarWidths Campaign(float scale) => new(842 * scale, 765 * scale, 690 * scale);

    [Theory]
    // 16:9 and 4:3 at 100 %: centred with normal gaps.
    [InlineData(1920, 1762, 1f, 539, TopBarForm.Normal)]
    [InlineData(1440, 1282, 1f, 299, TopBarForm.Normal)]
    // 16:9 at 150 %: still centred.
    [InlineData(1920, 1689, 1.5f, 328, TopBarForm.Normal)]
    // Between: too wide with normal gaps, centred with small ones.
    [InlineData(1440, 1300, 1.5f, 146, TopBarForm.Tight)]
    // 4:3 at 150 %: small gaps, moved left until it ends at the compass.
    [InlineData(1440, 1210, 1.5f, 62, TopBarForm.Tight)]
    // 5:4 at 150 %: not even so, the game time goes; the bar ends at the compass.
    [InlineData(1280, 1061, 1.42f, 81, TopBarForm.Compact)]
    // Without the game time and centred again.
    [InlineData(1280, 1180, 1.55f, 105, TopBarForm.Compact)]
    // Narrower than any window the options offer: from the left edge.
    [InlineData(800, 600, 1f, 0, TopBarForm.Compact)]
    public void Bar_keeps_left_of_the_compass(float window, float right, float scale, float x, TopBarForm form)
    {
        var widths = Campaign(scale);
        var placed = TopBarLayout.Place(window, right, widths);
        Assert.Equal((x, form), placed);
        if (x > 0)
            Assert.True(x + widths.Of(form) <= right, $"ends at {x + widths.Of(form)}, the compass begins at {right}");
    }

    [Fact]
    public void Head_is_shortened_only_where_the_line_does_not_fit()
    {
        // The longest line of a language needs about 1156 px at 150 % interface size in a 1440 px wide window.
        Assert.False(TopBarLayout.Shortens(1156, 1209));
        Assert.False(TopBarLayout.Shortens(1156, 1156));
        Assert.True(TopBarLayout.Shortens(1156, 1049));
        Assert.Equal(1156f, TopBarLayout.Shown(1156, 800, 1209));
        Assert.Equal(800f, TopBarLayout.Shown(1156, 800, 1049));
    }

    [Fact]
    public void Widest_line_is_the_same_whichever_line_is_up()
    {
        // Pause with its key, both options, a speed message with the key: full and shortened widths.
        float[] full = [610, 1156, 1070], shortened = [610, 790, 700];
        Assert.Equal(1156f, TopBarLayout.WidestShown(full, shortened, 1209));
        // Where the room is 1049 the two long ones go short: 790 is the widest, and it fits.
        Assert.Equal(790f, TopBarLayout.WidestShown(full, shortened, 1049));
        // Where it is smaller than any head can be, the line is cut to the room by the place (PlaceLine).
        Assert.Equal(790f, TopBarLayout.WidestShown(full, shortened, 650));
        Assert.Equal((12f, 650f), TopBarLayout.PlaceLine(500, 790, 12, 662));
        Assert.Equal(0f, TopBarLayout.WidestShown([], [], 1000));
    }

    [Fact]
    public void Line_with_the_whole_room_begins_left_of_where_the_name_ends()
    {
        // 1440 x 1080 at 150 %: the line goes left until it ends at the compass and passes under the level's name (which stands
        // above it and ends at 177), whole, where the name used to cut its room to 1020.
        var (x, width) = TopBarLayout.PlaceLine(720, 1156, 12, 1209);
        Assert.Equal((53f, 1156f), (x, width));
        Assert.True(x < 177 && width > 1209 - 177);
    }

    [Fact]
    public void Line_is_centred_under_the_bar_between_name_and_compass()
    {
        Assert.Equal((800f, 400f), TopBarLayout.PlaceLine(1000, 400, 200, 1700));
        // Pushed right by the level's name, left by the compass, and cut to the room there is.
        Assert.Equal((200f, 400f), TopBarLayout.PlaceLine(300, 400, 200, 1700));
        Assert.Equal((1300f, 400f), TopBarLayout.PlaceLine(1600, 400, 200, 1700));
        Assert.Equal((200f, 1500f), TopBarLayout.PlaceLine(1000, 2000, 200, 1700));
    }
}
