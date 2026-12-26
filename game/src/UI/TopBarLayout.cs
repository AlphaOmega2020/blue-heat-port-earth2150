using Earth2150.World;

namespace Earth2150.UI;

/// <summary>What the line under the top bar begins with (<see cref="TopBarLine"/>).</summary>
public enum TopBarHead
{
    None,
    /// <summary>The message about a speed change.</summary>
    Message,
    /// <summary>"PAUSE": the player's pause alone.</summary>
    Pause,
    /// <summary>The names of the options that hold the game (<see cref="TopBarLine.Designer"/>, <see cref="TopBarLine.Research"/>).</summary>
    Options,
}

/// <summary>The parts of the line under the top bar: its head, the hint that orders run on resume, and with it the key to continue.</summary>
public readonly record struct TopBarLine(TopBarHead Head, bool Designer, bool Research, bool Orders, bool ContinueKey);

/// <summary>How much the top bar shows when space is short.</summary>
public enum TopBarForm
{
    Normal,
    /// <summary>Smaller gaps.</summary>
    Tight,
    /// <summary>Smaller gaps and no game time (the clock's tooltip has it then).</summary>
    Compact,
}

/// <summary>The bar's width in each form, in pixels.</summary>
public readonly record struct TopBarWidths(float Normal, float Tight, float Compact)
{
    public float Of(TopBarForm form) => form switch
    {
        TopBarForm.Normal => Normal,
        TopBarForm.Tight => Tight,
        _ => Compact,
    };
}

/// <summary>
/// Engine-free layout of the top bar (<see cref="ResourceBar"/>): the edge everything below it keeps to, the heights of the
/// bar and its line, the bar's place left of the compass, and what the line says (tests/Earth2150.Controls.Tests links
/// this file).
/// </summary>
public static class TopBarLayout
{
    /// <summary>Height of the bar in HUD units (pixels at 1080p).</summary>
    public const float BarUnits = 36;

    /// <summary>The bar and its line end here at the latest; the windows begin here.</summary>
    public const float EdgeUnits = 60;

    /// <summary>The edge below the bar and its line in pixels: the top of the windows and of everything else under the bar.</summary>
    public static float Edge(float scale) => EdgeUnits * scale;

    /// <summary>Whole pixels of the bar's and the line's height; together never below <see cref="Edge"/>, whatever the rounding.</summary>
    public static (int Bar, int Line) Heights(float scale)
    {
        var bar = (int)MathF.Floor(BarUnits * scale);
        return (bar, (int)MathF.Floor(Edge(scale)) - bar);
    }

    /// <summary>
    /// Where the bar begins and in which form, in a window <paramref name="window"/> wide whose compass leaves it the space
    /// up to <paramref name="right"/>: centred while it fits, then with smaller gaps, then moved left until it ends at the
    /// compass, then without the game time. A bar too wide even so begins at the window's left edge.
    /// </summary>
    public static (float X, TopBarForm Form) Place(float window, float right, TopBarWidths widths)
    {
        if (Centred(widths.Normal) is { } normal)
            return (normal, TopBarForm.Normal);
        if (Centred(widths.Tight) is { } tight)
            return (tight, TopBarForm.Tight);
        if (widths.Tight <= right)
            return (MathF.Floor(right - widths.Tight), TopBarForm.Tight);
        return (Centred(widths.Compact) ?? MathF.Max(MathF.Floor(right - widths.Compact), 0), TopBarForm.Compact);

        float? Centred(float width) => width <= window && (window + width) / 2 <= right ? MathF.Floor((window - width) / 2) : null;
    }

    /// <summary>
    /// Whether a line of <paramref name="full"/> pixels shows with its head shortened in <paramref name="room"/> (the orders
    /// hint and the key never go).
    /// </summary>
    public static bool Shortens(float full, float room) => full > room;

    /// <summary>The width a line shows at in <paramref name="room"/>: <paramref name="full"/>, or <paramref name="shortened"/> when it <see cref="Shortens"/>.</summary>
    public static float Shown(float full, float shortened, float room) => Shortens(full, room) ? shortened : full;

    /// <summary>
    /// The widest any of the lines shows in <paramref name="room"/> (<see cref="Shown"/>): independent of which line is up, so
    /// that what is placed by it does not move when the line comes and goes.
    /// </summary>
    public static float WidestShown(ReadOnlySpan<float> full, ReadOnlySpan<float> shortened, float room)
    {
        var widest = 0f;
        for (var i = 0; i < full.Length; i++)
            widest = MathF.Max(widest, Shown(full[i], shortened[i], room));
        return widest;
    }

    /// <summary>The line's place: centred under the bar, within <paramref name="left"/>..<paramref name="right"/>, and no wider than that.</summary>
    public static (float X, float Width) PlaceLine(float centre, float width, float left, float right)
    {
        width = MathF.Min(width, MathF.Max(right - left, 0));
        return (MathF.Floor(Math.Clamp(centre - width / 2, left, MathF.Max(right - width, left))), width);
    }

    /// <summary>
    /// What the line says. While the game is paused it always has the hint about orders; the key to continue only when the
    /// player's pause alone holds the game, because that key does not end an option's pause. A speed message takes the
    /// place of the reasons for as long as it shows.
    /// </summary>
    public static TopBarLine LineOf(PauseReason reasons, bool message)
    {
        var paused = reasons != PauseReason.None;
        var designer = reasons.HasFlag(PauseReason.Designer);
        var research = reasons.HasFlag(PauseReason.Research);
        var head = message ? TopBarHead.Message : designer || research ? TopBarHead.Options : paused ? TopBarHead.Pause : TopBarHead.None;
        return new TopBarLine(head, !message && designer, !message && research, paused, reasons == PauseReason.Player);
    }
}
