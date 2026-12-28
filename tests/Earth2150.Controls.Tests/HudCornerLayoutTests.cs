using Earth2150.UI;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>
/// The left side of the HUD (issue #226) at the nine sizes the issue names: which part of the first row gives way to the top
/// bar, the width of the texts left of the command card, and how many message lines fit above the lists.
/// </summary>
public class HudCornerLayoutTests
{
    /// <summary>The HUD's measures for one window size and interface size; the minimap as Main.LayoutMinimap places it.</summary>
    private sealed record Screen(float Width, float Height, float InterfaceSize)
    {
        public float Scale => HudWindowLayout.Scale(Width, Height, InterfaceSize);
        public float Edge => MathF.Ceiling(TopBarLayout.Edge(Scale));
        public float Gap => HudCornerLayout.GapUnits * Scale;
        public float ButtonWidth => MathF.Round(HudCornerLayout.TabWidthUnits * Scale);
        public float ButtonHeight => MathF.Round(HudCornerLayout.TabHeightUnits * Scale);

        public float Minimap
        {
            get
            {
                var size = MathF.Round(280 * MathF.Max(Height / 1080, 0.75f));
                return Width - size - MathF.Round(16 * size / 280);
            }
        }

        public HudCornerRow Row(HudBox bar, HudBox line, float nameWidth) =>
            HudCornerLayout.Row(bar, line, Edge, 8 * Scale, ButtonWidth, ButtonHeight, HudCornerLayout.NameLeft(Scale), nameWidth, NameHeight);
    }

    private const float NameHeight = 23, MissionName = 104, CampaignName = 167;

    private static readonly Screen[] Screens =
        (from size in new[] { (1280, 720), (1440, 1080), (1920, 1080) } from s in new[] { 0.75f, 1f, 1.5f } select new Screen(size.Item1, size.Item2, s)).ToArray();

    /// <summary>The bar and the widest line under it, beginning at these places.</summary>
    private static (HudBox Bar, HudBox Line) Bar(Screen screen, float x, float lineX)
    {
        var (bar, line) = TopBarLayout.Heights(screen.Scale);
        return (new HudBox(x, 0, 700 * screen.Scale, bar), new HudBox(lineX, bar, 700 * screen.Scale, line));
    }

    [Fact]
    public void Button_and_name_keep_the_first_row_while_the_bar_is_away()
    {
        foreach (var screen in Screens)
        {
            var (bar, line) = Bar(screen, 400, 400);
            var row = screen.Row(bar, line, MissionName);
            Assert.Equal(new HudCornerRow(HudCornerLayout.ButtonTop(screen.Edge, screen.ButtonHeight), HudCornerLayout.NameTop, screen.Edge), row);
            Assert.True(row.ButtonY >= 0 && row.ButtonY + screen.ButtonHeight <= screen.Edge, $"{screen}: button {row.ButtonY}..{row.ButtonY + screen.ButtonHeight}, edge {screen.Edge}");
        }
    }

    /// <summary>4:3 at 150 %: the campaign's bar begins at x 62, over the button (16 to 73).</summary>
    [Fact]
    public void A_bar_over_the_button_sends_both_below()
    {
        var screen = new Screen(1440, 1080, 1.5f);
        var (bar, line) = Bar(screen, 62, 300);
        var row = screen.Row(bar, line, CampaignName);
        Assert.Equal((90f, 90f), (row.ButtonY, row.NameY));
        Assert.True(row.Below >= 90 + screen.ButtonHeight, $"{row.Below}");
    }

    /// <summary>1280 × 720 at 150 %: the campaign's bar begins at x 198, over the name only.</summary>
    [Fact]
    public void A_bar_over_the_name_alone_leaves_the_button_in_its_corner()
    {
        var screen = new Screen(1280, 720, 1.5f);
        var (bar, line) = Bar(screen, 198, 228);
        var row = screen.Row(bar, line, CampaignName);
        Assert.Equal(HudCornerLayout.ButtonTop(screen.Edge, screen.ButtonHeight), row.ButtonY);
        Assert.Equal((screen.Edge, screen.Edge + NameHeight), (row.NameY, row.Below));
        // The mission's own shorter name ends before the same bar.
        Assert.Equal(HudCornerLayout.NameTop, screen.Row(bar, line, MissionName).NameY);
    }

    /// <summary>The line lies lower than the bar and can begin further left: it alone reaches the button's lower half.</summary>
    [Fact]
    public void The_line_alone_sends_the_button_below()
    {
        var screen = new Screen(1440, 1080, 1.5f);
        var (bar, line) = Bar(screen, 209, 40);
        Assert.False(bar.Meets(new HudBox(16, 16, screen.ButtonWidth, screen.ButtonHeight)));
        Assert.Equal(screen.Edge, screen.Row(bar, line, MissionName).ButtonY);
        Assert.NotEqual(screen.Edge, screen.Row(bar, default, MissionName).ButtonY); // no line in a network game
    }

    [Fact]
    public void The_name_is_right_of_the_button_wherever_both_stand()
    {
        foreach (var screen in Screens)
            Assert.True(HudCornerLayout.NameLeft(screen.Scale) >= HudWindowLayout.Margin + screen.ButtonWidth + 4, $"{screen}");
    }

    [Fact]
    public void The_texts_end_left_of_the_widest_command_card()
    {
        foreach (var screen in Screens)
        {
            // 443.7 units: combat units with recorded orders in French, measured in the game.
            var card = screen.Minimap - screen.Gap - 443.7f * screen.Scale;
            var right = HudWindowLayout.Margin + HudCornerLayout.ColumnWidth(screen.Minimap, screen.Scale);
            Assert.True(right <= card - screen.Gap, $"{screen}: texts end at {right}, the card begins at {card}");
            Assert.True(right >= card - screen.Gap - 12 * screen.Scale, $"{screen}: texts end at {right}, room up to {card - screen.Gap}"); // and take the room there is
        }
    }

    /// <summary>1440 × 1080 at 100 % in French, recorded orders: the card (442 px) begins at 692, the panel (64 + 640) would end at 704.</summary>
    [Fact]
    public void The_panel_ends_before_a_command_card_that_reaches_it()
    {
        var width = HudCornerLayout.PanelWidth(64, 692, 10, 1, 500);
        Assert.Equal(618, width); // a gap of 10 kept
        Assert.True(64 + width + 10 <= 692);
        // The gap does not fit without taking content: the panel ends at the card's edge.
        Assert.Equal(628, HudCornerLayout.PanelWidth(64, 692, 10, 1, 625));
    }

    [Fact]
    public void The_panel_keeps_its_width_where_no_card_reaches_it()
    {
        Assert.Equal(640, HudCornerLayout.PanelWidth(64, 800, 10, 1, 500));
        Assert.Equal(640, HudCornerLayout.PanelWidth(64, 704, 10, 1, 500)); // the card's edge right at the panel's: no gap is asked for here
        Assert.Equal(960, HudCornerLayout.PanelWidth(64, 2000, 15, 1.5f, 500));
    }

    /// <summary>The issue's exceptions at 150 %: narrowing would not clear the card, so the panel is not made narrower for nothing.</summary>
    [Fact]
    public void The_panel_keeps_its_width_where_narrowing_would_not_be_enough()
    {
        var screen = new Screen(1440, 1080, 1.5f);
        var left = 88f; // measured in the game at this size: the margin, the tab strip with its frame, and a gap of 4 units
        var card = screen.Minimap - screen.Gap - 443.7f * screen.Scale;
        var least = 500 * screen.Scale; // what the content takes: more than the room left of the card (card - gap - left)
        Assert.True(card - left < least, $"left {left}, card {card}");
        Assert.Equal(640 * screen.Scale, HudCornerLayout.PanelWidth(left, card, screen.Gap, screen.Scale, least));
        // The content's own minimum takes over the same way at 100 %.
        Assert.Equal(640, HudCornerLayout.PanelWidth(64, 692, 10, 1, 630));
    }

    /// <summary>
    /// The whole left side, top to bottom, with three goals, one to 200 platoons' icons, the F1 help on and off and none to six
    /// message lines of one row, with and without the hint of an order mode. All lines fit but at 150 % with the help, at
    /// 1280 × 720 and, with the hint, at 1440 × 1080: there the newest stay. However many platoons there are, the lines fit
    /// wherever they fit with one row of icons.
    /// </summary>
    [Fact]
    public void Six_lines_fit_but_at_the_tightest_size_with_the_help()
    {
        Assert.Equal((20f, 4f, 140f), (HudCornerLayout.MessageLineHeight, HudCornerLayout.MessageLineSeparation, HudCornerLayout.MessageRoom));
        var short_ = 0;
        foreach (var screen in Screens)
        {
            var (icon, iconGap) = (MathF.Round(40 * screen.Scale), MathF.Round(4 * screen.Scale));
            var column = HudCornerLayout.ColumnWidth(screen.Minimap, screen.Scale);
            var listsTop = HudCornerLayout.ListsTop(screen.Height, screen.Scale);
            foreach (var x in new[] { 62f, 198f, 460f })
            {
                foreach (var help in new[] { false, true })
                {
                    // Without a hint the lines end above the lists, with the hint of an order mode above that: the room of the six
                    // lines is taken from the icons in both. Measured above an open list: 115 px (77 units) where the text wraps in
                    // the narrow column of 1440 × 1080 and 150 %, 48 units where it has two rows or fewer (1280 × 720 and 150 %).
                    var hintUnits = screen is { Width: 1440, InterfaceSize: 1.5f } ? 77 : 48;
                    foreach (var hint in new[] { 0f, hintUnits * screen.Scale })
                    {
                        var below = listsTop - screen.Gap - (hint > 0 ? hint + screen.Gap : 0);
                        var (bar, line) = Bar(screen, x, x);
                        var top = screen.Row(bar, line, CampaignName).Below;
                        // The longest help measured (French): 7 lines of 20 px, 3 px between them, in 557 px.
                        if (help)
                            top += MathF.Ceiling(7 * 557 / column) * 23 + 4;
                        var stripTop = top + 3 * 24 + 6 * screen.Scale;
                        var room = HudCornerLayout.PlatoonsRoom(stripTop, screen.Gap, icon, below);
                        var withOne = new int[7];
                        for (var platoons = 1; platoons <= 200; platoons++)
                        {
                            var above = stripTop + HudCornerLayout.IconGrid(platoons, icon, iconGap, column, room).Height + screen.Gap;
                            for (var count = 0; count <= 6; count++)
                            {
                                var heights = Enumerable.Repeat(HudCornerLayout.MessageLineHeight, count).ToArray();
                                var shown = HudCornerLayout.LinesShown(heights, HudCornerLayout.MessageLineSeparation, below - above);
                                var used = shown * 24 - (shown > 0 ? 4 : 0);
                                var what = $"{screen}, bar {x}, help {help}, hint {hint}, {platoons} platoons";
                                Assert.True(used == 0 || below - used >= above, $"{what}: {shown} lines need {used} of {below - above}");
                                if (platoons == 1)
                                    withOne[count] = shown;
                                Assert.True(shown >= withOne[count], $"{what}: room for {shown} of {count} lines, one platoon leaves {withOne[count]}");
                                // The issue's exceptions: 1280 × 720 and 150 % with the help; 1440 × 1080 and 150 % with the help and a hint.
                                if (help && screen.InterfaceSize == 1.5f && (screen.Height == 720 || screen is { Width: 1440 } && hint > 0))
                                    short_ += shown < count ? 1 : 0;
                                else
                                    Assert.True(count == shown, $"{what}: {shown} of {count} lines show");
                            }
                        }
                    }
                }
            }
        }

        Assert.True(short_ > 0);
    }

    /// <summary>
    /// However many platoons there are, their icons end left of the command card, in rows that are all full but the last, never
    /// higher than the room given, with no more than the last place left to the "+N" tile; with the hint of an order mode or
    /// without it, from the tops the goals and the help give.
    /// </summary>
    [Fact]
    public void Platoon_icons_wrap_within_the_column_and_the_room()
    {
        foreach (var screen in Screens)
        {
            var (icon, gap) = (MathF.Round(40 * screen.Scale), MathF.Round(4 * screen.Scale));
            var column = HudCornerLayout.ColumnWidth(screen.Minimap, screen.Scale);
            var card = screen.Minimap - screen.Gap - 443.7f * screen.Scale;
            var listsTop = HudCornerLayout.ListsTop(screen.Height, screen.Scale);
            foreach (var top in new[] { 92 * screen.Scale, 0.3f * screen.Height, 0.45f * screen.Height, 0.6f * screen.Height })
            {
                // No hint, and a hint of 50 units' height above the lists.
                foreach (var messagesBottom in new[] { listsTop - screen.Gap, listsTop - screen.Gap - 50 * screen.Scale - screen.Gap })
                {
                    var linesTop = messagesBottom - HudCornerLayout.MessageRoom - screen.Gap;
                    var room = HudCornerLayout.PlatoonsRoom(top, screen.Gap, icon, messagesBottom);
                    for (var count = 1; count <= 200; count++)
                    {
                        var grid = HudCornerLayout.IconGrid(count, icon, gap, column, room);
                        var what = $"{screen}, top {top}, bottom {messagesBottom}, {count} platoons: {grid}";
                        Assert.True(grid.Width <= column, what);
                        Assert.True(HudWindowLayout.Margin + grid.Width <= card, what);
                        Assert.Equal(count, grid.Shown + grid.Hidden);
                        Assert.Equal(grid.Rows > 0 ? grid.Rows * icon + (grid.Rows - 1) * gap : 0, grid.Height);
                        // Never lower than the hint or the lists let it, and the room of the message lines kept unless it is one row.
                        Assert.True(top + grid.Height <= messagesBottom + 0.01f || grid.Rows == 0, what);
                        Assert.True(grid.Rows <= 1 || top + grid.Height <= linesTop + 0.01f, what);
                        // One row at least wherever the hint and the lists leave room for it.
                        Assert.True(grid.Rows >= 1 || messagesBottom - top < icon, what);
                        if (grid.Rows == 0)
                        {
                            Assert.Equal((0, count, 0f), (grid.Shown, grid.Hidden, grid.Width));
                            continue;
                        }

                        if (grid.Hidden == 0)
                        {
                            Assert.True(grid.Columns * grid.Rows >= count && (grid.Rows - 1) * grid.Columns < count, what); // rows all full but the last
                        }
                        else
                        {
                            // The tile takes the last place; one more row would not have fit.
                            Assert.True(grid.Hidden >= 2 && grid.Shown == grid.Columns * grid.Rows - 1, what);
                            Assert.True((grid.Rows + 1) * icon + grid.Rows * gap > room - 0.01f, what);
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void Platoon_icons_take_one_row_where_they_fit_and_the_icon_count_otherwise()
    {
        Assert.Equal(new HudIconGrid(3, 1, 3, 0, 128, 40), HudCornerLayout.IconGrid(3, 40, 4, 500, 1000));
        Assert.Equal(new HudIconGrid(11, 2, 20, 0, 480, 84), HudCornerLayout.IconGrid(20, 40, 4, 500, 1000)); // 11 icons and 10 gaps are 480; a 12th would need 524
        Assert.Equal(new HudIconGrid(12, 2, 20, 0, 524, 84), HudCornerLayout.IconGrid(20, 40, 4, 524, 1000));
        Assert.Equal(new HudIconGrid(1, 3, 3, 0, 40, 128), HudCornerLayout.IconGrid(3, 40, 4, 10, 1000)); // not even one fits: still one, never none
        Assert.Equal(0, HudCornerLayout.IconGrid(0, 40, 4, 500, 1000).Height);
    }

    /// <summary>Two rows are 84 high: all twenty show in 84, in 83 the last place of the one row is the tile; one row is 40, and less is no room.</summary>
    [Fact]
    public void Platoon_icons_leave_the_last_place_to_the_tile_where_the_room_ends()
    {
        Assert.Equal(new HudIconGrid(11, 2, 20, 0, 480, 84), HudCornerLayout.IconGrid(20, 40, 4, 500, 84));
        Assert.Equal(new HudIconGrid(11, 1, 10, 10, 480, 40), HudCornerLayout.IconGrid(20, 40, 4, 500, 83));
        Assert.Equal(new HudIconGrid(11, 1, 10, 10, 480, 40), HudCornerLayout.IconGrid(20, 40, 4, 500, 40));
        Assert.Equal(new HudIconGrid(1, 0, 0, 20, 0, 0), HudCornerLayout.IconGrid(20, 40, 4, 500, 39));
        Assert.Equal(new HudIconGrid(11, 2, 21, 9, 480, 84), HudCornerLayout.IconGrid(30, 40, 4, 500, 90));
        Assert.Equal(new HudIconGrid(1, 1, 0, 5, 40, 40), HudCornerLayout.IconGrid(5, 40, 4, 10, 40)); // one place only: the tile alone
    }

    /// <summary>One row at the least where the lists and the hint leave it; never below them; the lines' room kept from the lists.</summary>
    [Fact]
    public void The_room_of_the_icons_keeps_the_message_lines_and_never_passes_the_hint()
    {
        // Lists at 300: six lines (140) end at 290 and begin at 150; their gap above leaves the icons down to 140.
        Assert.Equal(40, HudCornerLayout.PlatoonsRoom(100, 10, 40, 290));
        Assert.Equal(20, HudCornerLayout.PlatoonsRoom(100, 10, 40, 120)); // a hint at 130: the icons end at 120, whatever the lines
        Assert.Equal(60, HudCornerLayout.PlatoonsRoom(80, 10, 40, 290));
        Assert.Equal(40, HudCornerLayout.PlatoonsRoom(200, 10, 40, 290)); // the lines do not fit anyway: one row
        Assert.True(HudCornerLayout.PlatoonsRoom(260, 10, 40, 250) < 0); // the goals reach the hint: no room
        // A hint (here at 260, the lists still at 300) takes the room from the lines, so it takes it from the icons: they end 150 above where the lines end.
        Assert.Equal(90, HudCornerLayout.PlatoonsRoom(10, 10, 40, 250));
    }

    [Fact]
    public void A_long_level_name_is_cut_to_the_room_and_keeps_the_frame_rate()
    {
        float Width(string text) => text.Length * 10;
        Assert.Equal("Alpha   60 FPS", HudCornerLayout.FitName("Alpha", "   60 FPS", 140, Width)); // fits: 14 characters
        var cut = HudCornerLayout.FitName("A very long name of a level", "   60 FPS", 200, Width);
        Assert.True(Width(cut) <= 200 && cut.EndsWith("…   60 FPS", StringComparison.Ordinal) && cut.StartsWith("A very", StringComparison.Ordinal), cut);
        Assert.Equal("…   60 FPS", HudCornerLayout.FitName("A very long name", "   60 FPS", 5, Width)); // no room for more than that
        foreach (var screen in Screens)
            Assert.True(HudCornerLayout.NameRoom(HudCornerLayout.ColumnWidth(screen.Minimap, screen.Scale), screen.Scale) > 0, $"{screen}");
    }

    [Theory]
    // The newest is the last. It takes two rows here: counted from the oldest, one line more would seem to fit.
    [InlineData(200, 4)]
    [InlineData(115, 4)]
    [InlineData(114, 3)]
    [InlineData(91, 3)]
    [InlineData(90, 2)]
    [InlineData(43, 1)]
    [InlineData(42, 0)]
    [InlineData(-30, 0)]
    public void Only_whole_lines_show_and_the_newest_first(float room, int shown) =>
        Assert.Equal(shown, HudCornerLayout.LinesShown([20, 20, 20, 43], 4, room));
}
