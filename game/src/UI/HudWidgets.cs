using Godot;

namespace Earth2150.UI;

/// <summary>Horizontal bar (health, progress) with an optional centred caption. Redraws only when a property changes.</summary>
public partial class HudBar : Control
{
    private float _value = 1;
    private string _caption = "";
    private Color? _fillColor;

    public float Value
    {
        get => _value;
        set
        {
            if (_value == value)
                return;
            _value = value;
            QueueRedraw();
        }
    }

    public string Caption
    {
        get => _caption;
        set
        {
            if (_caption == value)
                return;
            _caption = value;
            QueueRedraw();
        }
    }

    /// <summary>Fixed fill colour; null = health gradient (green → yellow → red).</summary>
    public Color? FillColor
    {
        get => _fillColor;
        set
        {
            if (_fillColor == value)
                return;
            _fillColor = value;
            QueueRedraw();
        }
    }

    public override void _Ready() => MouseFilter = MouseFilterEnum.Ignore;

    public override void _Draw()
    {
        var rect = new Rect2(Vector2.Zero, Size);
        DrawRect(rect, new Color(0, 0, 0, 0.55f));
        var v = Mathf.Clamp(Value, 0, 1);
        var color = FillColor ?? HealthColor(v);
        var fill = new Rect2(rect.Position + Vector2.One, new Vector2((rect.Size.X - 2) * v, rect.Size.Y - 2));
        DrawRect(fill, color.Darkened(0.15f));
        DrawRect(new Rect2(fill.Position, new Vector2(fill.Size.X, fill.Size.Y * 0.45f)), color.Lightened(0.12f) with { A = 0.55f });
        // Segment ticks every 10 % read as "armour plates" and make small changes visible.
        for (var i = 1; i < 10; i++)
        {
            var x = rect.Size.X * i / 10f;
            DrawLine(new Vector2(x, 1), new Vector2(x, rect.Size.Y - 1), new Color(0, 0, 0, 0.35f), 1);
        }

        DrawRect(rect, new Color(1, 1, 1, 0.12f), false, 1);
        if (Caption.Length == 0)
            return;
        var font = HudStyle.Medium;
        var size = Mathf.Max(HudStyle.Px(11), Mathf.RoundToInt(Size.Y * 0.72f));
        var width = font.GetStringSize(Caption, HorizontalAlignment.Left, -1, size).X;
        var pos = new Vector2((Size.X - width) / 2, (Size.Y + font.GetAscent(size) - font.GetDescent(size)) / 2);
        DrawStringOutline(font, pos, Caption, HorizontalAlignment.Left, -1, size, HudStyle.Px(3), new Color(0, 0, 0, 0.9f));
        DrawString(font, pos, Caption, HorizontalAlignment.Left, -1, size, Colors.White);
    }

    public static Color HealthColor(float ratio) =>
        ratio > 0.5f ? new Color(0.95f, 0.85f, 0.25f).Lerp(new Color(0.35f, 0.9f, 0.4f), (ratio - 0.5f) * 2) : new Color(0.95f, 0.25f, 0.2f).Lerp(new Color(0.95f, 0.85f, 0.25f), ratio * 2);
}

/// <summary>Small rounded "chip" with a label, used for weapons and stats.</summary>
public partial class HudChip : PanelContainer
{
    public static HudChip Create(string text, Color? color = null, string? tooltip = null)
    {
        var chip = new HudChip { MouseFilter = tooltip == null ? MouseFilterEnum.Ignore : MouseFilterEnum.Stop, TooltipText = tooltip ?? "" };
        var style = HudStyle.Box(new Color(1, 1, 1, 0.05f), new Color(1, 1, 1, 0.1f), 1, 3, 0);
        style.ContentMarginLeft = style.ContentMarginRight = HudStyle.Pxf(7);
        style.ContentMarginTop = HudStyle.Pxf(1);
        style.ContentMarginBottom = HudStyle.Pxf(2);
        chip.AddThemeStyleboxOverride("panel", style);
        chip.AddChild(HudStyle.Label(text, 12.5f, color ?? HudStyle.TextDim, HudStyle.Medium));
        return chip;
    }
}

/// <summary>Builds the rich tooltip content used by tiles (title, subtitle, key/value lines, hint).</summary>
public static class HudTooltip
{
    public static Control Build(string title, string? subtitle, IEnumerable<(string Key, string Value, Color? Color)> lines, string? hint = null, string? warning = null)
    {
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(HudStyle.Px(240), 0) };
        box.AddThemeConstantOverride("separation", HudStyle.Px(3));
        box.AddChild(HudStyle.Label(title, 16, HudStyle.Text, HudStyle.Bold));
        if (!string.IsNullOrEmpty(subtitle))
        {
            var sub = HudStyle.Label(subtitle, 13, HudStyle.TextDim);
            sub.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            sub.CustomMinimumSize = new Vector2(HudStyle.Px(240), 0);
            box.AddChild(sub);
        }

        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", HudStyle.Px(14));
        grid.AddThemeConstantOverride("v_separation", HudStyle.Px(1));
        foreach (var (key, value, color) in lines)
        {
            grid.AddChild(HudStyle.Label(key, 13, HudStyle.TextDim));
            grid.AddChild(HudStyle.Label(value, 13, color ?? HudStyle.Text, HudStyle.Medium));
        }

        if (grid.GetChildCount() > 0)
        {
            box.AddChild(new HSeparator { Modulate = new Color(1, 1, 1, 0.3f) });
            box.AddChild(grid);
        }

        if (!string.IsNullOrEmpty(warning))
        {
            var warn = HudStyle.Label(warning, 13, HudStyle.Bad, HudStyle.Medium);
            warn.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            warn.CustomMinimumSize = new Vector2(HudStyle.Px(240), 0);
            box.AddChild(warn);
        }

        if (!string.IsNullOrEmpty(hint))
            box.AddChild(HudStyle.Label(hint, 12, HudStyle.TextFaint));
        return box;
    }
}
