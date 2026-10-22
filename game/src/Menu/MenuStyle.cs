using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// Look of the front-end menus: dark translucent panels with hairline borders, a condensed DIN-style face
/// (Bahnschrift, falls back to Segoe UI), and faction accents (ED rust red, UCS green steel, LC blue white).
/// Sizes are authored for 1080p and go through <see cref="Px"/> (viewport height / 1080 times the UI scale setting),
/// so fonts are rasterised at their final size instead of scaling a canvas.
/// </summary>
public static class MenuStyle
{
    public static float Scale { get; private set; } = 1f;

    public static readonly Color Neutral = new(0.62f, 0.8f, 0.92f);
    public static readonly Color PanelBg = new(0.025f, 0.032f, 0.04f, 0.8f);
    public static readonly Color PanelBgSolid = new(0.03f, 0.038f, 0.046f, 0.95f);
    public static readonly Color RowBg = new(0.07f, 0.085f, 0.1f, 0.6f);
    public static readonly Color RowHover = new(0.1f, 0.12f, 0.14f, 0.85f);
    public static readonly Color Line = new(0.42f, 0.5f, 0.56f, 0.32f);
    public static readonly Color Text = new(0.93f, 0.95f, 0.96f);
    public static readonly Color TextDim = new(0.64f, 0.69f, 0.73f);
    public static readonly Color TextFaint = new(0.44f, 0.49f, 0.53f);
    public static readonly Color Warn = new(1f, 0.72f, 0.35f);
    public static readonly Color Bad = new(1f, 0.42f, 0.36f);
    public static readonly Color Good = new(0.5f, 0.92f, 0.58f);

    /// <summary>ED rust red, UCS green steel, LC blue white (same hues as the in-game HUD).</summary>
    public static Color FactionAccent(ParFaction faction) => faction switch
    {
        ParFaction.UCS => new Color(0.46f, 0.86f, 0.56f),
        ParFaction.LC => new Color(0.5f, 0.74f, 1f),
        ParFaction.ED => new Color(0.93f, 0.43f, 0.27f),
        _ => Neutral,
    };

    public static string FactionShort(ParFaction faction) => faction switch
    {
        ParFaction.UCS => MenuText.T("translateRaceUCS", "UCS"),
        ParFaction.LC => MenuText.T("translateRaceLC", "LC"),
        ParFaction.ED => MenuText.T("translateRaceED", "ED"),
        _ => MenuText.T("translateRaceNeutral", "Neutral"),
    };

    public static string FactionLong(ParFaction faction) => faction switch
    {
        ParFaction.UCS => MenuText.T("translateMainMenuUCSFull", "United Civilized States"),
        ParFaction.LC => MenuText.T("translateMainMenuLCFull", "Lunar Corporation"),
        ParFaction.ED => MenuText.T("translateMainMenuEDFull", "Eurasian Dynasty"),
        _ => "",
    };

    /// <summary>The campaign's name ("Projekt EXODUS", "Project MARS", "Projekt KATHARSIS").</summary>
    public static string CampaignName(ParFaction faction) => faction switch
    {
        ParFaction.UCS => MenuText.T("translateCampaignUCS", "Project MARS"),
        ParFaction.LC => MenuText.T("translateCampaignLC", "Projekt KATHARSIS"),
        ParFaction.ED => MenuText.T("translateCampaignED", "Projekt EXODUS"),
        _ => "",
    };

    /// <summary>Original faction emblem (Interface\logoED/UCS/LC.tex), or null without game data.</summary>
    public static Texture2D? FactionLogo(ParFaction faction, bool small = false)
    {
        if (GameAssets.Files == null || faction == ParFaction.Neutral)
            return null;
        return GameAssets.GetTexture($"Interface\\logo{faction}{(small ? "64" : "")}.tex");
    }

    public static void UpdateScale(Vector2 viewportSize) =>
        Scale = Mathf.Clamp(viewportSize.Y / 1080f, 0.6f, 2.5f) * Mathf.Clamp(GameSettings.UiScale, 0.5f, 2f);

    public static int Px(float value) => Mathf.Max(1, Mathf.RoundToInt(value * Scale));
    public static float Pxf(float value) => value * Scale;
    public static Vector2 Px(float x, float y) => new(Px(x), Px(y));

    private static Font? _light, _regular, _medium, _bold;
    private static readonly Dictionary<(int, int), Font> Spaced = new();

    public static Font Light => _light ??= MakeFont(300);
    public static Font Regular => _regular ??= MakeFont(400);
    public static Font Medium => _medium ??= MakeFont(500);
    public static Font Bold => _bold ??= MakeFont(650);

    /// <summary>A face with extra letter spacing (in 1080p pixels), for headings in capitals.</summary>
    public static Font Tracked(int weight, float spacing)
    {
        var key = (weight, Px(spacing));
        if (Spaced.TryGetValue(key, out var cached))
            return cached;
        var font = new FontVariation
        {
            BaseFont = weight switch { <= 300 => Light, <= 400 => Regular, <= 500 => Medium, _ => Bold },
            SpacingGlyph = key.Item2,
        };
        Spaced[key] = font;
        return font;
    }

    /// <summary>Forget cached sizes after the scale changed (fonts themselves are size independent).</summary>
    public static void ResetCaches() => Spaced.Clear();

    private static Font MakeFont(int weight) => new SystemFont
    {
        FontNames = ["Bahnschrift", "Segoe UI", "DejaVu Sans", "Arial"],
        FontWeight = weight,
        Antialiasing = TextServer.FontAntialiasing.Gray,
        Hinting = TextServer.Hinting.Light,
        SubpixelPositioning = TextServer.SubpixelPositioning.Auto,
        AllowSystemFallback = true,
    };

    public static StyleBoxFlat Box(Color bg, Color border, float borderWidth = 1, float radius = 3, float margin = 8,
        float leftAccent = 0, float topAccent = 0, Color? accentColor = null)
    {
        var bw = borderWidth <= 0 ? 0 : Px(borderWidth);
        var box = new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = leftAccent > 0 ? Px(leftAccent) : bw,
            BorderWidthRight = bw,
            BorderWidthBottom = bw,
            BorderWidthTop = topAccent > 0 ? Px(topAccent) : bw,
            CornerRadiusTopLeft = Px(radius),
            CornerRadiusTopRight = Px(radius),
            CornerRadiusBottomLeft = Px(radius),
            CornerRadiusBottomRight = Px(radius),
            AntiAliasing = true,
        };
        if (radius <= 0)
            box.SetCornerRadiusAll(0);
        if (accentColor is { } accent && (leftAccent > 0 || topAccent > 0))
            box.BorderColor = accent;
        box.SetContentMarginAll(Pxf(margin));
        return box;
    }

    public static StyleBoxFlat Panel(Color accent, float margin = 18) =>
        Box(PanelBg, accent with { A = 0.35f }, 1, 4, margin, topAccent: 2, accentColor: accent with { A = 0.85f });

    public static StyleBoxFlat Inset(float margin = 10) => Box(new Color(0.02f, 0.025f, 0.03f, 0.55f), Line, 1, 3, margin);

    /// <summary>Theme for all menu controls; <paramref name="accent"/> tints hover/pressed states and focus.</summary>
    public static Theme CreateTheme(Color accent)
    {
        var theme = new Theme { DefaultFont = Regular, DefaultFontSize = Px(16) };

        theme.SetColor("font_color", "Label", Text);
        theme.SetColor("font_shadow_color", "Label", new Color(0, 0, 0, 0));

        // Buttons: flat dark tiles, accent outline on hover, accent fill when pressed or toggled.
        var normal = Box(new Color(0.07f, 0.085f, 0.1f, 0.82f), new Color(0.36f, 0.42f, 0.47f, 0.55f), 1, 3, 9);
        normal.ContentMarginLeft = normal.ContentMarginRight = Pxf(16);
        var hover = (StyleBoxFlat)normal.Duplicate();
        hover.BgColor = new Color(0.11f, 0.135f, 0.155f, 0.92f);
        hover.BorderColor = accent with { A = 0.95f };
        var pressed = (StyleBoxFlat)normal.Duplicate();
        pressed.BgColor = accent.Darkened(0.62f) with { A = 0.95f };
        pressed.BorderColor = accent;
        var disabled = (StyleBoxFlat)normal.Duplicate();
        disabled.BgColor = new Color(0.05f, 0.06f, 0.07f, 0.6f);
        disabled.BorderColor = new Color(0.25f, 0.28f, 0.3f, 0.45f);
        var focus = Box(new Color(0, 0, 0, 0), accent with { A = 0.6f }, 1, 3, 0);
        foreach (var type in new[] { "Button", "OptionButton", "MenuButton" })
        {
            theme.SetStylebox("normal", type, normal);
            theme.SetStylebox("hover", type, hover);
            theme.SetStylebox("pressed", type, pressed);
            theme.SetStylebox("hover_pressed", type, pressed);
            theme.SetStylebox("disabled", type, disabled);
            theme.SetStylebox("focus", type, focus);
            theme.SetColor("font_color", type, Text);
            theme.SetColor("font_hover_color", type, Colors.White);
            theme.SetColor("font_pressed_color", type, Colors.White);
            theme.SetColor("font_hover_pressed_color", type, Colors.White);
            theme.SetColor("font_focus_color", type, Text);
            theme.SetColor("font_disabled_color", type, TextFaint);
            theme.SetFont("font", type, Medium);
            theme.SetFontSize("font_size", type, Px(15));
            theme.SetConstant("h_separation", type, Px(8));
        }

        // Option buttons keep a tile look when "pressed" (the popup is open).
        theme.SetStylebox("pressed", "OptionButton", hover);
        theme.SetIcon("arrow", "OptionButton", Chevron(Px(10), TextDim));
        theme.SetConstant("arrow_margin", "OptionButton", Px(10));

        // Popup menus of option buttons.
        var popup = Box(PanelBgSolid, accent with { A = 0.6f }, 1, 3, 6);
        theme.SetStylebox("panel", "PopupMenu", popup);
        var popupHover = Box(accent.Darkened(0.55f) with { A = 0.9f }, accent with { A = 0f }, 0, 2, 4);
        theme.SetStylebox("hover", "PopupMenu", popupHover);
        theme.SetFont("font", "PopupMenu", Regular);
        theme.SetFontSize("font_size", "PopupMenu", Px(15));
        theme.SetColor("font_color", "PopupMenu", Text);
        theme.SetColor("font_hover_color", "PopupMenu", Colors.White);
        theme.SetColor("font_disabled_color", "PopupMenu", TextFaint);
        theme.SetConstant("v_separation", "PopupMenu", Px(8));
        theme.SetConstant("h_separation", "PopupMenu", Px(10));
        theme.SetConstant("item_start_padding", "PopupMenu", Px(10));
        theme.SetConstant("item_end_padding", "PopupMenu", Px(14));
        theme.SetIcon("radio_checked", "PopupMenu", Dot(Px(8), accent));
        theme.SetIcon("radio_unchecked", "PopupMenu", Dot(Px(8), new Color(0, 0, 0, 0)));

        // Sliders: thin track, accent fill, round grabber.
        var track = Box(new Color(0.16f, 0.19f, 0.21f, 0.9f), new Color(0, 0, 0, 0), 0, 2, 0);
        track.ContentMarginTop = track.ContentMarginBottom = Pxf(2);
        var fill = Box(accent with { A = 0.9f }, new Color(0, 0, 0, 0), 0, 2, 0);
        fill.ContentMarginTop = fill.ContentMarginBottom = Pxf(2);
        theme.SetStylebox("slider", "HSlider", track);
        theme.SetStylebox("grabber_area", "HSlider", fill);
        theme.SetStylebox("grabber_area_highlight", "HSlider", fill);
        theme.SetIcon("grabber", "HSlider", Dot(Px(16), Colors.White));
        theme.SetIcon("grabber_highlight", "HSlider", Dot(Px(16), accent.Lightened(0.35f)));
        theme.SetIcon("grabber_disabled", "HSlider", Dot(Px(16), TextFaint));

        // Progress bar.
        theme.SetStylebox("background", "ProgressBar", Box(new Color(0.1f, 0.12f, 0.14f, 0.9f), Line, 1, 3, 0));
        theme.SetStylebox("fill", "ProgressBar", Box(accent with { A = 0.85f }, new Color(0, 0, 0, 0), 0, 3, 0));
        theme.SetFont("font", "ProgressBar", Medium);
        theme.SetFontSize("font_size", "ProgressBar", Px(13));
        theme.SetColor("font_color", "ProgressBar", Colors.White);

        // Scroll bars: slim, no buttons.
        var scroll = Box(new Color(0, 0, 0, 0.2f), new Color(0, 0, 0, 0), 0, 3, 0);
        scroll.ContentMarginLeft = scroll.ContentMarginRight = Pxf(3);
        var grab = Box(new Color(0.5f, 0.56f, 0.6f, 0.45f), new Color(0, 0, 0, 0), 0, 3, 0);
        grab.ContentMarginLeft = grab.ContentMarginRight = Pxf(3);
        var grabHover = Box(accent with { A = 0.75f }, new Color(0, 0, 0, 0), 0, 3, 0);
        grabHover.ContentMarginLeft = grabHover.ContentMarginRight = Pxf(3);
        theme.SetStylebox("scroll", "VScrollBar", scroll);
        theme.SetStylebox("grabber", "VScrollBar", grab);
        theme.SetStylebox("grabber_highlight", "VScrollBar", grabHover);
        theme.SetStylebox("grabber_pressed", "VScrollBar", grabHover);

        theme.SetStylebox("panel", "PanelContainer", Panel(accent));
        theme.SetStylebox("panel", "TooltipPanel", Box(PanelBgSolid, accent with { A = 0.7f }, 1, 3, 10));
        theme.SetFont("font", "TooltipLabel", Regular);
        theme.SetFontSize("font_size", "TooltipLabel", Px(14));
        theme.SetColor("font_color", "TooltipLabel", Text);

        theme.SetFont("normal_font", "RichTextLabel", Regular);
        theme.SetFont("bold_font", "RichTextLabel", Bold);
        theme.SetFontSize("normal_font_size", "RichTextLabel", Px(15));
        theme.SetFontSize("bold_font_size", "RichTextLabel", Px(15));
        theme.SetColor("default_color", "RichTextLabel", TextDim);
        theme.SetConstant("line_separation", "RichTextLabel", Px(3));

        theme.SetStylebox("separator", "HSeparator", new StyleBoxLine { Color = Line, Thickness = 1 });
        theme.SetConstant("separation", "HSeparator", Px(12));
        return theme;
    }

    /// <summary>Anti-aliased filled circle as a texture (slider grabbers, radio marks).</summary>
    public static ImageTexture Dot(int size, Color color)
    {
        size = Mathf.Max(size, 2);
        var image = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        var r = size / 2f;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var d = new Vector2(x + 0.5f - r, y + 0.5f - r).Length();
                var a = Mathf.Clamp(r - d, 0f, 1f);
                image.SetPixel(x, y, color with { A = color.A * a });
            }
        }

        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>Small downward chevron (option button arrow).</summary>
    public static ImageTexture Chevron(int size, Color color)
    {
        size = Mathf.Max(size, 4);
        var h = Mathf.Max(size * 2 / 3, 3);
        var image = Image.CreateEmpty(size, h, false, Image.Format.Rgba8);
        var thickness = Mathf.Max(size / 7f, 1.1f);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < size; x++)
            {
                // Distance to the two strokes (0,0)-(size/2,h-1) and (size,0)-(size/2,h-1).
                var p = new Vector2(x + 0.5f, y + 0.5f);
                var d = Mathf.Min(SegmentDistance(p, new Vector2(1, 1), new Vector2(size / 2f, h - 1)),
                    SegmentDistance(p, new Vector2(size - 1, 1), new Vector2(size / 2f, h - 1)));
                var a = Mathf.Clamp(thickness - d + 0.5f, 0f, 1f);
                image.SetPixel(x, y, color with { A = color.A * a });
            }
        }

        return ImageTexture.CreateFromImage(image);
    }

    private static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var t = Mathf.Clamp((p - a).Dot(ab) / ab.LengthSquared(), 0f, 1f);
        return (a + ab * t - p).Length();
    }
}

/// <summary>
/// Original strings from language.lan (the install's language) with the port's own fallback when the id is missing or
/// game data is not mounted. The fallback is German source text shown in the UI language (Core.UiText.L), so a literal
/// fallback needs an entry in game/i18n/en.po like any wrapped text.
/// </summary>
public static class MenuText
{
    /// <summary>Translated label: accelerator marks and a trailing colon removed. <paramref name="raw"/> keeps the text as is (long texts).</summary>
    public static string T(string id, string fallback, bool stripColon = true, bool raw = false)
    {
        if (GameAssets.Files == null)
            return UiText.L(fallback);
        // UI language other than the install's: the port's translation of the original's term, so menus don't mix two
        // languages. Game data (level and unit names, briefings) keeps the install's text: their fallbacks are ids or
        // computed names the port's tables don't know.
        var install = GameAssets.LanguageCode;
        if (install.Length > 0 && install != UiText.Language && UiText.Knows(fallback))
            return UiText.L(fallback);
        string value;
        try
        {
            value = GameAssets.Translate(id);
        }
        catch (Exception)
        {
            return UiText.L(fallback);
        }

        if (string.IsNullOrWhiteSpace(value) || string.Equals(value, id, StringComparison.OrdinalIgnoreCase))
            return UiText.L(fallback);
        if (raw)
            return value;
        value = LanguageFile.StripAccelerator(value).Trim();
        if (stripColon)
            value = value.TrimEnd(':').TrimEnd();
        return value;
    }

    /// <summary>Whole number with the UI language's thousands separator (German 20.000, English 20,000).</summary>
    public static string Number(int value) => UiText.Number(value);
}
