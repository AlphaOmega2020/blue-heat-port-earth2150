namespace Earth2150.UI;

/// <summary>A window's size in pixels: the one it wants, and the smallest its contents can take.</summary>
public readonly record struct HudWindowSize(float Width, float Height, float MinWidth, float MinHeight);

/// <summary>
/// Engine-free placement of the windows over the field: the construction center, the building upgrade window and the
/// research window (<see cref="GameHud"/>, tests/Earth2150.Controls.Tests links this file) and the HUD's scale, which keeps
/// their smallest width across the window. All edges are in pixels and already leave the gap to what stands there.
/// </summary>
public static class HudWindowLayout
{
    /// <summary>
    /// What a window's contents must fit into, in HUD units (pixels at 1080p): the width a window 1440 pixels wide leaves
    /// between its margins at 150 % interface size, and the height left above the lists at 1280 × 720 and 125 %.
    /// </summary>
    public const float MinWidthUnits = 938, MinHeightUnits = 495;

    /// <summary>The space the HUD keeps free at the screen's edges, in pixels (the windows' and the lists' side margin).</summary>
    public const float Margin = 16;

    /// <summary>
    /// The HUD's scale (<see cref="HudStyle.SetScale"/>): the window's height over 1080 (0.7 to 2.5) times the interface size,
    /// but at most what lets <see cref="MinWidthUnits"/> fit between the margins, so that in a window narrow for its height
    /// (1280 × 1440) the windows' contents do not run off the right edge: there the HUD is smaller than chosen. The cap never
    /// goes below the scale the smallest height gives (0.7 × interface size), so a tiny window (the headless 64 × 64) keeps
    /// the scale it had, where nothing fits anyway.
    /// </summary>
    public static float Scale(float width, float height, float interfaceSize) =>
        MathF.Min(Math.Clamp(height / 1080f, 0.7f, 2.5f) * interfaceSize,
            MathF.Max((width - 2 * Margin) / MinWidthUnits, 0.7f * interfaceSize));

    /// <summary>
    /// How far a window reaches to the right: up to the command card where the width it wants fits, else to the minimap, and
    /// where even its smallest width does not fit there, to the screen's edge.
    /// </summary>
    public static float RightEdge(float left, float card, float minimap, float screen, HudWindowSize size) =>
        size.Width <= card - left ? card : size.MinWidth <= minimap - left ? minimap : screen;

    /// <summary>The window's place across: centred between the edges, no wider than their distance.</summary>
    public static (float X, float Width) Across(float left, float right, HudWindowSize size)
    {
        var width = MathF.Min(size.Width, MathF.Max(right - left, 0));
        return (MathF.Floor(left + (right - left - width) / 2), width);
    }

    /// <summary>
    /// The window's place in height: centred between <paramref name="top"/> and the lists' top (<paramref name="lists"/>),
    /// whether a list is open or not, so that it does not move with the tab or the selection. Where its smallest height does
    /// not fit there, it goes down over the lists by what is missing, at most to the screen's edge (<paramref name="screen"/>).
    /// </summary>
    public static (float Y, float Height) Down(float top, float lists, float screen, HudWindowSize size)
    {
        (top, lists) = (MathF.Ceiling(top), MathF.Floor(lists)); // whole pixels, without crossing either edge
        var room = lists - top;
        if (room < size.MinHeight)
            return (top, MathF.Max(MathF.Min(size.MinHeight, screen - top), 0));
        var height = MathF.Min(size.Height, room);
        return (MathF.Floor(top + (room - height) / 2), height);
    }
}
