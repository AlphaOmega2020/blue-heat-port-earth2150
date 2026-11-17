using Earth2150.Audio;
using Earth2150.Core;
using Godot;

namespace Earth2150.Menu;

/// <summary>Small builders for the menu pages (labels, headings, rows, buttons) and UI sounds.</summary>
public static class MenuWidgets
{
    public static Label Text(string text, float size = 16, Color? color = null, Font? font = null, HorizontalAlignment align = HorizontalAlignment.Left)
    {
        var label = new Label { Text = text, HorizontalAlignment = align, VerticalAlignment = VerticalAlignment.Center };
        label.AddThemeFontSizeOverride("font_size", MenuStyle.Px(size));
        label.AddThemeColorOverride("font_color", color ?? MenuStyle.Text);
        if (font != null)
            label.AddThemeFontOverride("font", font);
        return label;
    }

    /// <summary>Small tracked capitals above a large title (page headers).</summary>
    public static VBoxContainer Heading(string kicker, string title, Color accent, float titleSize = 40)
    {
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", MenuStyle.Px(2));
        if (kicker.Length > 0)
            box.AddChild(Text(kicker.ToUpperInvariant(), 13, accent with { A = 0.95f }, MenuStyle.Tracked(500, 3.5f)));
        box.AddChild(Text(title.ToUpperInvariant(), titleSize, MenuStyle.Text, MenuStyle.Tracked(300, titleSize * 0.08f)));
        return box;
    }

    /// <summary>Section caption with a hairline underneath.</summary>
    public static Control Section(string title, Color accent)
    {
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", MenuStyle.Px(6));
        box.AddChild(Text(title.ToUpperInvariant(), 13, accent, MenuStyle.Tracked(600, 2.5f)));
        var line = new ColorRect { Color = MenuStyle.Line, CustomMinimumSize = new Vector2(0, 1) };
        box.AddChild(line);
        return box;
    }

    public static Button Button(string text, Action onPressed, Color? accent = null, bool primary = false, float minWidth = 0)
    {
        var button = new Button { Text = text, FocusMode = Control.FocusModeEnum.All, CustomMinimumSize = new Vector2(MenuStyle.Px(minWidth), MenuStyle.Px(primary ? 48 : 40)) };
        if (primary && accent is { } a)
        {
            var fill = MenuStyle.Box(a.Darkened(a.Luminance > 0.6f ? 0.55f : 0.35f) with { A = 0.95f }, a, 1, 3, 10);
            fill.ContentMarginLeft = fill.ContentMarginRight = MenuStyle.Pxf(26);
            var hover = (StyleBoxFlat)fill.Duplicate();
            hover.BgColor = a.Darkened(a.Luminance > 0.6f ? 0.38f : 0.18f);
            hover.BorderColor = a.Lightened(0.3f);
            var pressed = (StyleBoxFlat)fill.Duplicate();
            pressed.BgColor = a.Darkened(0.5f);
            var disabled = MenuStyle.Box(new Color(0.08f, 0.09f, 0.1f, 0.8f), new Color(0.3f, 0.32f, 0.34f, 0.5f), 1, 3, 10);
            disabled.ContentMarginLeft = disabled.ContentMarginRight = MenuStyle.Pxf(26);
            button.AddThemeStyleboxOverride("normal", fill);
            button.AddThemeStyleboxOverride("hover", hover);
            button.AddThemeStyleboxOverride("focus", MenuStyle.Box(new Color(0, 0, 0, 0), Colors.White with { A = 0.6f }, 1, 3, 0));
            button.AddThemeStyleboxOverride("pressed", pressed);
            button.AddThemeStyleboxOverride("disabled", disabled);
            button.AddThemeFontOverride("font", MenuStyle.Tracked(600, 2f));
            button.AddThemeFontSizeOverride("font_size", MenuStyle.Px(16));
            button.Text = text.ToUpperInvariant();
        }

        button.Pressed += () =>
        {
            MenuSounds.Click();
            onPressed();
        };
        return button;
    }

    /// <summary>Label on the left, control on the right (options rows).</summary>
    public static HBoxContainer Row(string label, Control control, string? hint = null, float labelWidth = 300)
    {
        var row = new HBoxContainer { CustomMinimumSize = new Vector2(0, MenuStyle.Px(44)) };
        row.AddThemeConstantOverride("separation", MenuStyle.Px(16));
        var text = Text(label, 16, MenuStyle.Text);
        text.CustomMinimumSize = new Vector2(MenuStyle.Px(labelWidth), 0);
        if (hint != null)
        {
            text.TooltipText = hint;
            text.MouseFilter = Control.MouseFilterEnum.Pass;
        }

        row.AddChild(text);
        control.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        control.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        row.AddChild(control);
        return row;
    }

    /// <summary>Slider with a value read-out (formatted by <paramref name="format"/>).</summary>
    public static HBoxContainer Slider(double min, double max, double step, double value, Func<double, string> format, Action<double> changed) =>
        Slider(min, max, step, value, format, changed, out _, out _);

    /// <summary>Slider with a value read-out; hands out both for pages that set them from elsewhere.</summary>
    public static HBoxContainer Slider(double min, double max, double step, double value, Func<double, string> format, Action<double> changed,
        out HSlider sliderControl, out Label readoutLabel)
    {
        var box = new HBoxContainer();
        box.AddThemeConstantOverride("separation", MenuStyle.Px(14));
        var slider = new HSlider
        {
            MinValue = min, MaxValue = max, Step = step, Value = value,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            CustomMinimumSize = new Vector2(MenuStyle.Px(220), MenuStyle.Px(20)), FocusMode = Control.FocusModeEnum.All,
        };
        var readout = Text(format(value), 15, MenuStyle.TextDim, MenuStyle.Medium, HorizontalAlignment.Right);
        readout.CustomMinimumSize = new Vector2(MenuStyle.Px(64), 0);
        slider.ValueChanged += v =>
        {
            readout.Text = format(v);
            changed(v);
        };
        box.AddChild(slider);
        box.AddChild(readout);
        sliderControl = slider;
        readoutLabel = readout;
        return box;
    }

    public static OptionButton Options(IEnumerable<string> items, int selected, Action<int> changed)
    {
        var option = new OptionButton { FocusMode = Control.FocusModeEnum.All, FitToLongestItem = true };
        foreach (var item in items)
            option.AddItem(item);
        option.Selected = Mathf.Clamp(selected, 0, Math.Max(option.ItemCount - 1, 0));
        option.ItemSelected += index =>
        {
            MenuSounds.Click();
            changed((int)index);
        };
        return option;
    }

    public static Control Spacer(float height) => new Control { CustomMinimumSize = new Vector2(0, MenuStyle.Px(height)), MouseFilter = Control.MouseFilterEnum.Ignore };

    public static Control Expander() => new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore };

    public static string Percent(double v) => Core.UiText.F("{0} %", Mathf.RoundToInt((float)v * 100));
}

/// <summary>Original interface sounds (Wave22kH\interface) on the UI bus, if the audio service runs.</summary>
public static class MenuSounds
{
    public static string Faction { get; set; } = "MM";

    public static void Click() => Play($"Button{Faction}");
    public static void Toggle() => Play($"Check{Faction}");
    public static void PageIn() => Play($"MoveIn{Faction}");
    public static void PageOut() => Play($"MoveOut{Faction}");

    private static void Play(string name)
    {
        if (RunFlags.Capture)
            return;
        AudioService.Instance?.PlayUi(name);
    }
}

/// <summary>A pill-shaped on/off switch (modern stand-in for a check box).</summary>
public partial class ToggleSwitch : Button
{
    public Color Accent { get; set; } = MenuStyle.Neutral;
    private float _knob;

    public ToggleSwitch()
    {
        ToggleMode = true;
        FocusMode = FocusModeEnum.All;
        Flat = true;
        Toggled += on =>
        {
            MenuSounds.Toggle();
            var tween = CreateTween();
            tween.TweenMethod(Callable.From<float>(v => { _knob = v; QueueRedraw(); }), _knob, on ? 1f : 0f, 0.12f);
        };
    }

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(MenuStyle.Px(46), MenuStyle.Px(24));
        SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        _knob = ButtonPressed ? 1f : 0f;
        foreach (var style in new[] { "normal", "hover", "pressed", "hover_pressed", "focus", "disabled" })
            AddThemeStyleboxOverride(style, new StyleBoxEmpty());
    }

    /// <summary>Sets the state without animation or sound.</summary>
    public void SetOn(bool on)
    {
        SetPressedNoSignal(on);
        _knob = on ? 1f : 0f;
        QueueRedraw();
    }

    public override void _Draw()
    {
        var size = new Vector2(MenuStyle.Px(46), MenuStyle.Px(24));
        var origin = new Vector2(0, (Size.Y - size.Y) / 2);
        var radius = size.Y / 2;
        var off = new Color(0.2f, 0.23f, 0.26f, 0.95f);
        var track = off.Lerp(Accent.Darkened(0.2f), _knob);
        if (IsHovered() || HasFocus())
            track = track.Lightened(0.12f);
        DrawCircle(origin + new Vector2(radius, radius), radius, track, antialiased: true);
        DrawCircle(origin + new Vector2(size.X - radius, radius), radius, track, antialiased: true);
        DrawRect(new Rect2(origin + new Vector2(radius, 0), new Vector2(size.X - 2 * radius, size.Y)), track);
        var knobX = Mathf.Lerp(radius, size.X - radius, _knob);
        DrawCircle(origin + new Vector2(knobX, radius), radius - MenuStyle.Pxf(3.5f), Colors.White, antialiased: true);
    }
}

/// <summary>
/// Large main-menu entry: tracked capitals with a dim caption, an accent bar that grows on hover/focus and a small
/// slide to the right. Drawn by hand so it can animate.
/// </summary>
public partial class MenuEntry : Button
{
    public string Title { get; set; } = "";
    public string Caption { get; set; } = "";
    public Color Accent { get; set; } = MenuStyle.Neutral;
    /// <summary>Title size in 1080p pixels (32 main menu, 24 pause menu).</summary>
    public int TitleSize { get; set; } = 32;

    private float _hover;
    private Tween? _tween;

    public override void _Ready()
    {
        FocusMode = FocusModeEnum.All;
        Flat = true;
        var k = TitleSize / 32f;
        CustomMinimumSize = new Vector2(MenuStyle.Px(460 * Mathf.Max(k, 0.85f)), MenuStyle.Px((Caption.Length > 0 ? 74 : 56) * Mathf.Max(k, 0.8f)));
        foreach (var style in new[] { "normal", "hover", "pressed", "hover_pressed", "focus", "disabled" })
            AddThemeStyleboxOverride(style, new StyleBoxEmpty());
        MouseEntered += () => { Animate(1f); GrabFocus(); };
        MouseExited += () => { if (!HasFocus()) Animate(0f); };
        FocusEntered += () => Animate(1f);
        FocusExited += () => Animate(0f);
    }

    private void Animate(float target)
    {
        _tween?.Kill();
        _tween = CreateTween();
        _tween.TweenMethod(Callable.From<float>(v => { _hover = v; QueueRedraw(); }), _hover, target, 0.16f)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
    }

    public override void _Draw()
    {
        var k = TitleSize / 32f;
        var titleFont = MenuStyle.Tracked(400, 5f * k);
        var captionFont = MenuStyle.Regular;
        var titleSize = MenuStyle.Px(TitleSize);
        var captionSize = MenuStyle.Px(14);
        var x = MenuStyle.Pxf(28 * k) + MenuStyle.Pxf(10) * _hover;
        var titleBaseline = Caption.Length > 0 ? MenuStyle.Pxf(38 * k) : (Size.Y + titleSize * 0.7f) / 2;

        // Accent bar (grows) and a faint highlight on hover/focus.
        var barMin = MenuStyle.Pxf(14 * k);
        var barHeight = Mathf.Lerp(barMin, MenuStyle.Pxf(34 * k), _hover);
        var barTop = titleBaseline - titleSize * 0.36f - barHeight / 2;
        DrawRect(new Rect2(0, barTop, MenuStyle.Pxf(3), barHeight), Accent with { A = 0.35f + 0.65f * _hover });
        if (_hover > 0.01f)
        {
            // Soft highlight fading out to the right.
            var x0 = MenuStyle.Pxf(3);
            var x1 = x0 + Size.X * 0.95f * _hover;
            var a = Accent with { A = 0.13f * _hover };
            var b = Accent with { A = 0f };
            DrawPolygon([new Vector2(x0, barTop), new Vector2(x1, barTop), new Vector2(x1, barTop + barHeight), new Vector2(x0, barTop + barHeight)], [a, b, b, a]);
        }

        var color = MenuStyle.TextDim.Lerp(Colors.White, 0.35f + 0.65f * _hover);
        if (Disabled)
            color = MenuStyle.TextFaint;
        DrawString(titleFont, new Vector2(x, titleBaseline), Title.ToUpperInvariant(), HorizontalAlignment.Left, -1, titleSize, color);
        if (Caption.Length > 0)
            DrawString(captionFont, new Vector2(x + MenuStyle.Pxf(2), titleBaseline + MenuStyle.Pxf(24)), Caption, HorizontalAlignment.Left, -1,
                captionSize, MenuStyle.TextFaint.Lerp(MenuStyle.TextDim, _hover));
    }
}
