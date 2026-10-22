using Earth2150.Formats.Par;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// Common layout of a menu page: translucent panel with an accent strip, a header (kicker + title, optional right
/// side), a body that takes the remaining height, and a footer row for Back/Start buttons.
/// </summary>
public sealed class PageFrame
{
    public required PanelContainer Panel { get; init; }
    public required HBoxContainer HeaderRight { get; init; }
    public required VBoxContainer Body { get; init; }
    public required HBoxContainer Footer { get; init; }
    public required Label Title { get; init; }
    public required Label Kicker { get; init; }

    public static PageFrame Build(Control page, string kicker, string title, Color accent)
    {
        var panel = new PanelContainer { Name = "Frame" };
        panel.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        panel.AddThemeStyleboxOverride("panel", MenuStyle.Panel(accent, 28));
        page.AddChild(panel);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", MenuStyle.Px(16));
        panel.AddChild(column);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", MenuStyle.Px(24));
        var heading = MenuWidgets.Heading(kicker, title, accent, 38);
        header.AddChild(heading);
        header.AddChild(MenuWidgets.Expander());
        var right = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End, SizeFlagsVertical = Control.SizeFlags.ShrinkEnd };
        right.AddThemeConstantOverride("separation", MenuStyle.Px(12));
        header.AddChild(right);
        column.AddChild(header);
        column.AddChild(new ColorRect { Color = MenuStyle.Line, CustomMinimumSize = new Vector2(0, 1) });

        var body = new VBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", MenuStyle.Px(14));
        column.AddChild(body);

        column.AddChild(new ColorRect { Color = MenuStyle.Line, CustomMinimumSize = new Vector2(0, 1) });
        var footer = new HBoxContainer { CustomMinimumSize = new Vector2(0, MenuStyle.Px(48)) };
        footer.AddThemeConstantOverride("separation", MenuStyle.Px(14));
        column.AddChild(footer);

        return new PageFrame
        {
            Panel = panel, HeaderRight = right, Body = body, Footer = footer,
            Kicker = (Label)heading.GetChild(0), Title = (Label)heading.GetChild(heading.GetChildCount() - 1),
        };
    }

    /// <summary>Re-tints the frame (faction change) without rebuilding it.</summary>
    public void SetAccent(Color accent)
    {
        Panel.AddThemeStyleboxOverride("panel", MenuStyle.Panel(accent, 28));
        Kicker.AddThemeColorOverride("font_color", accent with { A = 0.95f });
    }
}

/// <summary>Selectable list row (maps, missions): transparent, hover tint, accent bar and tint when selected.</summary>
public partial class ListRow : Button
{
    public Color Accent { get; set; } = MenuStyle.Neutral;
    public HBoxContainer Content { get; } = new() { MouseFilter = MouseFilterEnum.Ignore };

    public ListRow()
    {
        ToggleMode = true;
        FocusMode = FocusModeEnum.All;
        ClipText = true;
        Content.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(Content);
        Toggled += _ => ApplyStyle();
    }

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(0, MenuStyle.Px(52));
        Content.OffsetLeft = MenuStyle.Px(16);
        Content.OffsetRight = -MenuStyle.Px(12);
        Content.AddThemeConstantOverride("separation", MenuStyle.Px(12));
        ApplyStyle();
    }

    public void ApplyStyle()
    {
        var normal = MenuStyle.Box(new Color(0, 0, 0, 0), new Color(0, 0, 0, 0), 0, 2, 0);
        var hover = MenuStyle.Box(MenuStyle.RowHover, new Color(0, 0, 0, 0), 0, 2, 0);
        var selected = MenuStyle.Box(Accent.Darkened(0.6f) with { A = 0.55f }, Accent, 0, 2, 0, leftAccent: 3, accentColor: Accent);
        AddThemeStyleboxOverride("normal", ButtonPressed ? selected : normal);
        AddThemeStyleboxOverride("hover", ButtonPressed ? selected : hover);
        AddThemeStyleboxOverride("pressed", selected);
        AddThemeStyleboxOverride("hover_pressed", selected);
        AddThemeStyleboxOverride("focus", MenuStyle.Box(new Color(0, 0, 0, 0), Accent with { A = 0.5f }, 1, 2, 0));
    }

    public void SetAccent(Color accent)
    {
        Accent = accent;
        ApplyStyle();
    }
}

/// <summary>Small cached icons for option lists: faction emblems and player colour swatches.</summary>
public static class MenuIcons
{
    private static readonly Dictionary<(ParFaction, int), Texture2D?> Factions = new();
    private static readonly Dictionary<(int, int), ImageTexture> Swatches = new();

    public static Texture2D? Faction(ParFaction faction, int size)
    {
        if (Factions.TryGetValue((faction, size), out var cached) && (cached == null || GodotObject.IsInstanceValid(cached)))
            return cached;
        Texture2D? icon = null;
        if (MenuStyle.FactionLogo(faction, small: true) is { } logo && logo.GetImage() is { } image)
        {
            image = (Image)image.Duplicate();
            if (image.IsCompressed())
                image.Decompress();
            image.Resize(size, size, Image.Interpolation.Lanczos);
            icon = ImageTexture.CreateFromImage(image);
        }

        Factions[(faction, size)] = icon;
        return icon;
    }

    /// <summary>Rounded colour square for player colour <paramref name="index"/> (SIDECOLOR frame).</summary>
    public static ImageTexture Swatch(int index, int size)
    {
        if (Swatches.TryGetValue((index, size), out var cached))
            return cached;
        var color = PlayerColor(index);
        var image = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        var r = size * 0.22f;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                // Signed distance to a rounded square.
                var q = new Vector2(Mathf.Abs(x + 0.5f - size / 2f), Mathf.Abs(y + 0.5f - size / 2f)) - new Vector2(size / 2f - r, size / 2f - r);
                var d = new Vector2(Mathf.Max(q.X, 0), Mathf.Max(q.Y, 0)).Length() + Mathf.Min(Mathf.Max(q.X, q.Y), 0) - r;
                image.SetPixel(x, y, color with { A = Mathf.Clamp(0.5f - d, 0f, 1f) });
            }
        }

        var texture = ImageTexture.CreateFromImage(image);
        Swatches[(index, size)] = texture;
        return texture;
    }

    private static Color[]? _playerColors;

    /// <summary>
    /// Player colour <paramref name="index"/> from the original SIDECOLOR texture (frame average). Unlike the minimap
    /// colour it keeps white, grey and black apart (frames 8-10), so every swatch is distinguishable.
    /// </summary>
    public static Color PlayerColor(int index)
    {
        if (_playerColors == null && Core.GameAssets.Files != null)
        {
            try
            {
                var tex = Formats.Tex.TexFile.Parse(Core.GameAssets.Files.Read(@"Textures\SIDECOLOR.tex"));
                _playerColors = tex.Frames.Select(frame =>
                {
                    long r = 0, g = 0, b = 0;
                    var pixels = frame.Mips[0];
                    for (var i = 0; i < pixels.Length; i += 4)
                    {
                        r += pixels[i];
                        g += pixels[i + 1];
                        b += pixels[i + 2];
                    }

                    var n = pixels.Length / 4 * 255f;
                    var c = new Color(r / n, g / n, b / n);
                    return c.S > 0.2f
                        ? Color.FromHsv(c.H, Mathf.Min(c.S * 1.15f, 1f), Mathf.Clamp(c.V * 1.5f, 0.72f, 1f))
                        : Color.FromHsv(c.H, c.S, Mathf.Clamp(c.V * 1.25f, 0.16f, 0.96f));
                }).ToArray();
            }
            catch (Exception e)
            {
                GD.PushWarning($"Menu: SIDECOLOR: {e.Message}");
            }
        }

        if (_playerColors is { Length: > 0 } colors)
            return colors[index % colors.Length];
        return Color.FromHsv(index * 0.137f % 1f, 0.75f, 0.9f);
    }

    public const int PlayerColors = 16;
}
