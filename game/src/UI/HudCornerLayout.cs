namespace Earth2150.UI;

/// <summary>A rectangle in pixels, without Godot. An empty one meets nothing.</summary>
public readonly record struct HudBox(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;

    /// <summary>Whether the two share more than an edge.</summary>
    public bool Meets(HudBox other) =>
        Width > 0 && Height > 0 && other.Width > 0 && other.Height > 0 && X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;
}

/// <summary>The first row at the left: the tops of the message button and of the level's name, and where what stands below them begins.</summary>
public readonly record struct HudCornerRow(float ButtonY, float NameY, float Below);

/// <summary>
/// Icons in rows (<see cref="HudCornerLayout.IconGrid"/>): the columns and rows, how many icons show and how many are left out
/// (<paramref name="Hidden"/>, which the last place of the grid names in a "+N" tile), and the size of the whole in pixels.
/// </summary>
public readonly record struct HudIconGrid(int Columns, int Rows, int Shown, int Hidden, float Width, float Height);

/// <summary>
/// Engine-free layout of the HUD's left side (tests/Earth2150.Controls.Tests links this file). From the top: the message
/// history's button (<see cref="HudMessageLog"/>) with the level's name beside it, the F1 help while it shows, the mission's
/// goals, the platoon icons. From the bottom: the panel tabs in the corner with the selection panel or a list beside them,
/// the hint of an order mode, the mission's message lines. The texts, the level's name and the platoon icons share one width
/// (<see cref="ColumnWidth"/>), left of the command card, whatever they hold: texts wrap, the level's name is cut
/// (<see cref="FitName"/>), the platoon icons wrap into rows; the panel and the lists have a width of their own
/// (<see cref="PanelWidth"/>). The icons also keep to a height (<see cref="IconGrid"/>, <see cref="PlatoonsRoom"/>): what
/// does not fit is named in a "+N" tile (also when an order mode begins and its hint takes room), so they never reach the lists
/// or the hint, and of the room of the six message lines one row takes some at most. All values are pixels unless their name says units (pixels at 1080p and 100 %).
/// </summary>
public static class HudCornerLayout
{
    /// <summary>A panel tab's size, and the message button's.</summary>
    public const float TabWidthUnits = 38, TabHeightUnits = 40;

    /// <summary>The gap between the HUD's parts.</summary>
    public const float GapUnits = 10;

    /// <summary>The height of the lists behind the tabs; what stands above them keeps clear of it, open or not.</summary>
    public const float ListUnits = 236;

    /// <summary>
    /// The command card's width at its widest: combat units with recorded orders in French, 444 measured, and room for a
    /// third digit. The column's width is taken from this and not from the card of the moment, which grows with the
    /// selection: the texts would wrap anew with every click.
    /// </summary>
    public const float CardUnits = 450;

    /// <summary>The top of the level's name while the bar leaves it there.</summary>
    public const float NameTop = 12;

    /// <summary>The least width of the column, whatever the window (one too narrow for the HUD anyway).</summary>
    private const float MinColumn = 200;

    /// <summary>The space between the first row and what follows when the button had to go down (the name's own box ends with its line).</summary>
    private const float RowGap = 4;

    /// <summary>Where the message button stands while the top bar leaves it the corner: at the margin, or higher where it would pass the bar's edge.</summary>
    public static float ButtonTop(float edge, float height) => MathF.Max(MathF.Floor(MathF.Min(HudWindowLayout.Margin, edge - height)), 0);

    /// <summary>Where the level's name begins: right of the button's column, wherever the button stands.</summary>
    public static float NameLeft(float scale) => MathF.Ceiling(HudWindowLayout.Margin + (TabWidthUnits + GapUnits) * scale);

    /// <summary>
    /// The first row. The button and the name each keep their place until the <paramref name="bar"/> or its widest
    /// <paramref name="line"/> reaches them (<paramref name="gap"/> kept free at their right), then they go below
    /// <paramref name="edge"/>, each on its own.
    /// </summary>
    public static HudCornerRow Row(HudBox bar, HudBox line, float edge, float gap, float buttonWidth, float buttonHeight, float nameLeft, float nameWidth, float nameHeight)
    {
        var button = new HudBox(HudWindowLayout.Margin, ButtonTop(edge, buttonHeight), buttonWidth + gap, buttonHeight);
        var name = new HudBox(nameLeft, NameTop, nameWidth + gap, nameHeight);
        var buttonBelow = bar.Meets(button) || line.Meets(button);
        var nameBelow = bar.Meets(name) || line.Meets(name);
        var below = edge;
        if (buttonBelow)
        {
            button = button with { Y = edge };
            below = MathF.Max(below, button.Bottom + RowGap);
        }

        if (nameBelow)
        {
            name = name with { Y = MathF.Max(NameTop, edge) };
            below = MathF.Max(below, name.Bottom);
        }

        return new HudCornerRow(button.Y, name.Y, below);
    }

    /// <summary>The width of the help, the goals and the message lines: from the margin to the command card at its widest.</summary>
    public static float ColumnWidth(float minimapLeft, float scale) =>
        MathF.Max(MathF.Floor(minimapLeft - (CardUnits + 2 * GapUnits) * scale) - HudWindowLayout.Margin, MinColumn);

    /// <summary>Where the level's name may reach: the column's right edge. The name stands right of the button; a longer one is cut (<see cref="FitName"/>).</summary>
    public static float NameRoom(float column, float scale) => MathF.Max(HudWindowLayout.Margin + column - NameLeft(scale), 0);

    /// <summary>
    /// The level's name and what follows it on its line (<paramref name="tail"/>) in <paramref name="room"/>: the name is cut
    /// and ends in "…" where the whole is wider. <paramref name="width"/> measures a text in pixels. A room too small even for
    /// "…" and the tail gives that.
    /// </summary>
    public static string FitName(string name, string tail, float room, Func<string, float> width)
    {
        if (width(name + tail) <= room)
            return name + tail;
        for (var length = name.Length - 1; length > 0; length--)
        {
            var cut = name[..length].TrimEnd() + "…" + tail;
            if (width(cut) <= room)
                return cut;
        }

        return "…" + tail;
    }

    /// <summary>The mission's message lines: how many, the height of a line of one row (font size 14) and the space between lines, in pixels as <see cref="MissionPanel"/> sets them.</summary>
    public const int MessageLines = 6;

    public const float MessageLineHeight = 20, MessageLineSeparation = 4;

    /// <summary>The height six message lines of one row each take.</summary>
    public const float MessageRoom = MessageLines * MessageLineHeight + (MessageLines - 1) * MessageLineSeparation;

    /// <summary>
    /// The height the platoon icons may take from their <paramref name="top"/> down: at most to the room of the six message
    /// lines above <paramref name="messagesBottom"/> (<see cref="MessageRoom"/> and a gap above them), but one row of icons at
    /// the least; and never below <paramref name="messagesBottom"/>. That is where the lines end: above the lists, or above the
    /// hint of an order mode where that reaches higher, so the lines keep their room whichever of the two limits them. Less than
    /// a row means no room.
    /// </summary>
    public static float PlatoonsRoom(float top, float gap, float icon, float messagesBottom) =>
        MathF.Min(MathF.Max(messagesBottom - MessageRoom - gap - top, icon), messagesBottom - top);

    /// <summary>
    /// Equal icons wrapped into rows: how many fit in <paramref name="width"/> (at least one), how many rows in
    /// <paramref name="room"/>, and the size they take, in the same frame (the engine's own flow containers know their height
    /// a frame later). If all <paramref name="count"/> fit, all show. If not, the last place of the grid is for a tile that
    /// names the rest, so the icons shown and <see cref="HudIconGrid.Hidden"/> add up to the count. No room for one row: nothing
    /// shows, not even that tile (size 0).
    /// </summary>
    public static HudIconGrid IconGrid(int count, float icon, float gap, float width, float room)
    {
        var rowsFit = (int)MathF.Floor((room + gap) / (icon + gap));
        if (count <= 0 || rowsFit <= 0)
            return new HudIconGrid(1, 0, 0, Math.Max(count, 0), 0, 0);
        var columns = Math.Max((int)MathF.Floor((width + gap) / (icon + gap)), 1);
        var rows = (count + columns - 1) / columns;
        var shown = count;
        if (rows > rowsFit)
        {
            rows = rowsFit;
            shown = rows * columns - 1;
        }
        else
        {
            columns = Math.Min(columns, count);
        }

        return new HudIconGrid(columns, rows, shown, count - shown, columns * icon + (columns - 1) * gap, rows * icon + (rows - 1) * gap);
    }

    /// <summary>The width of the selection panel and of the lists, and of both where no command card reaches them.</summary>
    public const float PanelUnits = 640;

    /// <summary>
    /// The width of the selection panel and of the lists. <see cref="PanelUnits"/> where the command card does not reach them; where
    /// it does (the card begins left of the panel's right edge), they end at its left edge, a gap kept if that leaves them
    /// <paramref name="least"/> wide, and the full width where even that is not enough (then they cover each other either way,
    /// and a narrower panel would only crowd its content).
    /// </summary>
    /// <param name="left">Where the panel begins.</param>
    /// <param name="cardLeft">Where the command card begins.</param>
    /// <param name="least">
    /// The least width the content of the panel or list shown takes, as the engine measures it (the control's minimum size,
    /// which no size set below it can undo): a panel is never made narrower than its content, and none is cut. What that is
    /// depends on the selection and the language (a factory's nine queued tiles, the lists' header with their tabs), so it is
    /// not a constant here.
    /// </param>
    public static float PanelWidth(float left, float cardLeft, float gap, float scale, float least)
    {
        var full = PanelUnits * scale;
        if (left + full <= cardLeft)
            return full;
        var room = cardLeft - gap - left;
        if (room < least)
            room = cardLeft - left;
        return room >= least ? room : full;
    }

    /// <summary>The top of the lists, open or not.</summary>
    public static float ListsTop(float windowHeight, float scale) => windowHeight - HudWindowLayout.Margin - ListUnits * scale;

    /// <summary>
    /// How many of the message lines, counted from the newest, show whole in <paramref name="room"/>;
    /// <paramref name="heights"/> has the oldest first.
    /// </summary>
    public static int LinesShown(ReadOnlySpan<float> heights, float separation, float room)
    {
        var used = 0f;
        for (var shown = 0; shown < heights.Length; shown++)
        {
            used += heights[heights.Length - 1 - shown] + (shown > 0 ? separation : 0);
            if (used > room)
                return shown;
        }

        return heights.Length;
    }
}
