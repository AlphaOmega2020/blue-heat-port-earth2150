using Earth2150.Formats.Par;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Shared look of the command HUD: dark translucent panels, thin faction-accent borders, a condensed UI font, and a
/// resolution scale (1.0 at 1080p, 1.33 at 1440p; smaller in a window too narrow for it, <see cref="HudWindowLayout.Scale"/>). All HUD sizes go through <see cref="Px"/> so text stays crisp
/// (fonts are rasterised at the scaled size instead of scaling a 1080p canvas).
/// </summary>
public static class HudStyle
{
    public static float Scale { get; private set; } = 1f;

    /// <summary>Faction accent of the local player (borders, highlights, progress).</summary>
    public static Color Accent { get; private set; } = new(0.45f, 0.75f, 0.95f);

    public static readonly Color PanelBg = new(0.028f, 0.036f, 0.044f, 0.86f);
    public static readonly Color InsetBg = new(0.075f, 0.09f, 0.105f, 0.92f);
    public static readonly Color Line = new(0.32f, 0.38f, 0.42f, 0.55f);
    public static readonly Color Text = new(0.93f, 0.95f, 0.96f);
    public static readonly Color TextDim = new(0.6f, 0.66f, 0.7f);
    public static readonly Color TextFaint = new(0.42f, 0.47f, 0.5f);
    public static readonly Color Credits = new(1f, 0.83f, 0.4f);
    public static readonly Color Power = new(0.55f, 0.85f, 1f);
    public static readonly Color Good = new(0.42f, 0.95f, 0.5f);
    public static readonly Color Warn = new(1f, 0.72f, 0.3f);
    public static readonly Color Bad = new(1f, 0.36f, 0.3f);

    public static void SetScale(Vector2 viewportSize) => Scale = HudWindowLayout.Scale(viewportSize.X, viewportSize.Y, Menu.GameSettings.UiScale);

    public static void SetFaction(ParFaction faction) => Accent = FactionAccent(faction);

    /// <summary>ED rust red, UCS green steel, LC blue white.</summary>
    public static Color FactionAccent(ParFaction faction) => faction switch
    {
        ParFaction.UCS => new Color(0.46f, 0.86f, 0.56f),
        ParFaction.LC => new Color(0.5f, 0.74f, 1f),
        _ => new Color(0.93f, 0.43f, 0.27f),
    };

    public static int Px(float value) => Mathf.Max(1, Mathf.RoundToInt(value * Scale));
    public static float Pxf(float value) => value * Scale;
    public static Vector2 Px(float x, float y) => new(Px(x), Px(y));

    /// <summary>The edge below the top bar and its line, in pixels: windows and texts under the bar begin here or lower.</summary>
    public static float TopEdge => TopBarLayout.Edge(Scale);

    private static Font? _regular, _medium, _bold;

    /// <summary>Bahnschrift (Windows' DIN-style face) with Segoe UI / system fallbacks.</summary>
    public static Font Regular => _regular ??= MakeFont(400);
    public static Font Medium => _medium ??= MakeFont(500);
    public static Font Bold => _bold ??= MakeFont(650);

    private static Font MakeFont(int weight) => new SystemFont
    {
        FontNames = ["Bahnschrift", "Segoe UI", "DejaVu Sans", "Arial"],
        FontWeight = weight,
        Antialiasing = TextServer.FontAntialiasing.Gray,
        Hinting = TextServer.Hinting.Light,
        SubpixelPositioning = TextServer.SubpixelPositioning.Auto,
        AllowSystemFallback = true,
    };

    public static StyleBoxFlat Box(Color bg, Color border, float borderWidth = 1, float radius = 4, float margin = 8, float topAccent = 0)
    {
        var bw = borderWidth <= 0 ? 0 : Px(borderWidth);
        var box = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = bw,
            BorderWidthRight = bw,
            BorderWidthBottom = bw,
            BorderWidthTop = topAccent > 0 ? Px(topAccent) : bw,
            CornerRadiusTopLeft = Px(radius),
            CornerRadiusTopRight = Px(radius),
            CornerRadiusBottomLeft = Px(radius),
            CornerRadiusBottomRight = Px(radius),
            AntiAliasing = true,
        };
        box.SetContentMarginAll(Pxf(margin));
        return box;
    }

    /// <summary>Main HUD panel: translucent dark fill, hairline border, accent strip on top.</summary>
    public static StyleBoxFlat Panel(float margin = 10) =>
        Box(PanelBg, Accent with { A = 0.5f }, 1, 5, margin, topAccent: 2);

    public static StyleBoxFlat Inset(float margin = 6) => Box(InsetBg, Line, 1, 3, margin);

    /// <summary>Theme inherited by every HUD control (buttons, labels, tooltips, scroll bars).</summary>
    public static Theme CreateTheme()
    {
        var theme = new Theme { DefaultFont = Regular, DefaultFontSize = Px(15) };

        theme.SetColor("font_color", "Label", Text);
        theme.SetColor("font_outline_color", "Label", new Color(0, 0, 0, 0.85f));
        theme.SetConstant("outline_size", "Label", 0);

        var normal = Box(new Color(0.07f, 0.085f, 0.1f, 0.94f), new Color(0.3f, 0.36f, 0.4f, 0.7f), 1, 4, 4);
        var hover = Box(new Color(0.11f, 0.135f, 0.155f, 0.97f), Accent with { A = 0.95f }, 1, 4, 4);
        var pressed = Box(Accent.Darkened(0.55f) with { A = 0.97f }, Accent, 1, 4, 4);
        var disabled = Box(new Color(0.05f, 0.06f, 0.07f, 0.8f), new Color(0.22f, 0.25f, 0.27f, 0.6f), 1, 4, 4);
        theme.SetStylebox("normal", "Button", normal);
        theme.SetStylebox("hover", "Button", hover);
        theme.SetStylebox("pressed", "Button", pressed);
        theme.SetStylebox("hover_pressed", "Button", pressed);
        theme.SetStylebox("disabled", "Button", disabled);
        theme.SetStylebox("focus", "Button", new StyleBoxEmpty());
        theme.SetColor("font_color", "Button", Text);
        theme.SetColor("font_hover_color", "Button", Colors.White);
        theme.SetColor("font_pressed_color", "Button", Colors.White);
        theme.SetColor("font_disabled_color", "Button", TextFaint);
        theme.SetFont("font", "Button", Medium);
        theme.SetFontSize("font_size", "Button", Px(14));

        theme.SetStylebox("panel", "PanelContainer", Panel());
        theme.SetStylebox("panel", "TooltipPanel", Box(new Color(0.02f, 0.025f, 0.03f, 0.96f), Accent with { A = 0.7f }, 1, 4, 10));
        theme.SetFont("font", "TooltipLabel", Regular);
        theme.SetFontSize("font_size", "TooltipLabel", Px(14));
        theme.SetColor("font_color", "TooltipLabel", Text);

        // Thin scroll bar for the production/build tray.
        var grabber = Box(Accent with { A = 0.55f }, Colors.Transparent, 0, 3, 0);
        var scroll = Box(new Color(1, 1, 1, 0.04f), Colors.Transparent, 0, 3, 0);
        scroll.ContentMarginLeft = scroll.ContentMarginRight = Pxf(3);
        theme.SetStylebox("scroll", "VScrollBar", scroll);
        theme.SetStylebox("grabber", "VScrollBar", grabber);
        theme.SetStylebox("grabber_highlight", "VScrollBar", Box(Accent with { A = 0.8f }, Colors.Transparent, 0, 3, 0));
        theme.SetStylebox("grabber_pressed", "VScrollBar", Box(Accent, Colors.Transparent, 0, 3, 0));
        return theme;
    }

    public static Label Label(string text, float size = 15, Color? color = null, Font? font = null, bool outline = false)
    {
        var label = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", Px(size));
        if (font != null)
            label.AddThemeFontOverride("font", font);
        if (color != null)
            label.AddThemeColorOverride("font_color", color.Value);
        if (outline)
            label.AddThemeConstantOverride("outline_size", Px(3));
        return label;
    }

    /// <summary>Display label of a physical key on the user's keyboard layout (physical Y shows "Z" on QWERTZ).
    /// For actions use <see cref="Controls.InputBindings.Label(string)"/>, which follows rebinding.</summary>
    public static string KeyLabel(Key physical) => Controls.InputBindings.KeyLabel(physical);

    /// <summary>"1:05" style duration from simulation ticks.</summary>
    public static string Duration(float ticks)
    {
        var seconds = Mathf.Max(0, Mathf.CeilToInt(ticks / Simulation.SimWorld.TicksPerSecond));
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    /// <summary>
    /// A switch on the minimap (the tunnel view, the edge grid): dark box, accent border on hover, gold while on. The tooltip is
    /// read again whenever the mouse enters, so it follows rebinding.
    /// </summary>
    public static Button MinimapToggle(string name, string text, Func<string> tooltip)
    {
        var button = new Button
        {
            Name = name,
            ToggleMode = true,
            FocusMode = Control.FocusModeEnum.None,
            Text = text,
            TooltipText = tooltip(),
        };
        button.MouseEntered += () => button.TooltipText = tooltip();
        button.AddThemeFontSizeOverride("font_size", Px(13));
        button.AddThemeFontOverride("font", Medium);
        var normal = Box(new Color(0.06f, 0.07f, 0.08f, 0.88f), new Color(0.35f, 0.42f, 0.46f, 0.8f), 1, 3, 4);
        normal.ContentMarginLeft = normal.ContentMarginRight = Pxf(8);
        var hover = (StyleBoxFlat)normal.Duplicate();
        hover.BorderColor = Accent;
        var pressed = (StyleBoxFlat)normal.Duplicate();
        pressed.BgColor = new Color(0.16f, 0.13f, 0.06f, 0.95f);
        pressed.BorderColor = Credits;
        button.AddThemeStyleboxOverride("normal", normal);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("hover_pressed", pressed);
        button.AddThemeColorOverride("font_pressed_color", Credits);
        return button;
    }

    /// <summary>Whole number with the UI language's thousands separator (German 20.000, English 20,000).</summary>
    public static string Number(int value) => Core.UiText.Number(value);
}
