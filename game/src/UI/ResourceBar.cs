using Earth2150.Simulation;
using Godot;

namespace Earth2150.UI;

/// <summary>Top bar with the local player's credits (animated count-up) and power balance, and the <see cref="HudClock"/>.</summary>
public partial class ResourceBar : PanelContainer
{
    private Label _credits = null!;
    private Label _power = null!;
    private float _shownCredits;

    public SimWorld? World { get; set; }
    public int Player { get; set; }

    public override void _Ready()
    {
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.06f, 0.07f, 0.82f),
            BorderColor = new Color(0.45f, 0.6f, 0.65f, 0.6f),
            BorderWidthBottom = 1,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 18,
            ContentMarginRight = 18,
            ContentMarginTop = 6,
            ContentMarginBottom = 6,
        };
        AddThemeStyleboxOverride("panel", style);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 28);
        AddChild(row);
        _credits = MakeLabel(new Color(1f, 0.85f, 0.4f));
        _power = MakeLabel(new Color(0.55f, 0.85f, 1f));
        row.AddChild(_credits);
        row.AddChild(_power);
        // In-game clock, game time and campaign countdown (option "Uhrzeit anzeigen").
        row.AddChild(new HudClock { Name = "Clock", Bar = this });
    }

    public override void _Process(double delta)
    {
        if (World == null)
            return;

        var state = World.Player(Player);
        // Count towards the real value so income is visible without flicker.
        _shownCredits = Mathf.Lerp(_shownCredits, state.Money, 1f - Mathf.Exp(-8f * (float)delta));
        if (Mathf.Abs(_shownCredits - state.Money) < 0.5f)
            _shownCredits = state.Money;
        _credits.Text = $"⛁ {HudStyle.Number(Mathf.RoundToInt(_shownCredits))} CR";

        var ok = state.PowerProduced >= state.PowerNeeded;
        _power.Text = $"⚡ {state.PowerProduced} / {state.PowerNeeded}";
        _power.Modulate = ok ? Colors.White : new Color(1f, 0.45f, 0.4f);
    }

    private static Label MakeLabel(Color color)
    {
        var label = new Label();
        label.AddThemeFontSizeOverride("font_size", 18);
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeConstantOverride("outline_size", 3);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        return label;
    }
}
