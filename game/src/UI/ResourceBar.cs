using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Economy;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The top bar: the local player's credits (animated count-up) and power balance, pause and game speed
/// (<see cref="HudGameTime"/>) and the <see cref="HudClock"/>; under it a line that shows only while there is something to say
/// about pause and speed (<see cref="GameClock.Line"/>). Both follow the HUD's scale: <see cref="GameHud"/> beside it calls
/// <see cref="Rebuild"/> whenever it builds its own panels. They end above <see cref="HudStyle.TopEdge"/>, where the windows
/// begin, and keep left of the compass (<see cref="TopBarLayout"/>); the level's name and the F1 help below them give way.
/// The mission's and the home base's HUD have one bar each; the one not shown is hidden and disabled
/// (Campaigns.CampaignWorlds).
/// </summary>
public partial class ResourceBar : Control
{
    /// <summary>The bar's node name in its HUD layer.</summary>
    public static readonly NodePath NodeName = "ResourceBar";

    /// <summary>Where the level's name and the F1 help stand while the bar leaves them room (their size does not follow the scale yet, #225).</summary>
    public const float NameY = 12, HelpY = 40;

    /// <summary>Gaps between the bar's parts in HUD units, and in a tight bar.</summary>
    private const float Gap = 22, TightGap = 11;
    private const float SideMargin = 18;

    private static readonly NodePath CompassPath = "Compass", NamePath = "LevelName", HelpPath = "Help";
    private static readonly Color PowerShort = new(1f, 0.45f, 0.4f);

    private PanelContainer? _bar;
    private HBoxContainer _row = null!;
    private Label _credits = null!;
    private Label _power = null!;
    private HudGameTime _gameTime = null!;
    private HudClock _clock = null!;
    private PanelContainer _line = null!;
    private Label _lineText = null!;

    private float _shownCredits;
    private int? _creditsText;
    private (int Produced, int Needed)? _powerText;
    private string _lineShown = "";
    private float _lineWidth;
    private float _nameWidth;
    private TopBarForm? _form;

    public SimWorld? World { get; set; }
    public int Player { get; set; }

    /// <summary>The HUD layer with the compass, the level's name and the F1 help; the home base's bar uses the mission's.</summary>
    public Node? Instruments { get; init; }

    /// <summary>The bar's rectangle on the screen.</summary>
    public Rect2 BarRect { get; private set; }

    /// <summary>The line's rectangle on the screen; empty while it does not show.</summary>
    public Rect2 LineRect { get; private set; }

    /// <summary>The line as shown, "" while it does not show (QA).</summary>
    public string ShownLine => _line is { Visible: true } ? _lineText.Text : "";

    public HudGameTime GameTime => _gameTime;
    public TopBarForm Form => _form ?? TopBarForm.Normal;

    /// <summary>The top of what stands at the left below the bar: the edge, or the level's name when it had to move there.</summary>
    public float LeftTop { get; private set; }

    /// <summary>The top of the F1 help.</summary>
    public float HelpTop => Mathf.Max(HelpY, LeftTop);

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    /// <summary>Builds the bar for the HUD's current scale, side, language and key bindings; what it shows is read again.</summary>
    public void Rebuild()
    {
        foreach (var old in GetChildren())
        {
            RemoveChild(old);
            old.QueueFree();
        }

        (_creditsText, _powerText, _form, _lineShown, _nameWidth) = (null, null, null, "", 0);
        Theme = HudStyle.CreateTheme();

        _bar = new PanelContainer { Name = "Bar" };
        _bar.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.06f, 0.07f, 0.82f),
            BorderColor = new Color(0.45f, 0.6f, 0.65f, 0.6f),
            BorderWidthBottom = HudStyle.Px(1),
            CornerRadiusBottomLeft = HudStyle.Px(6),
            CornerRadiusBottomRight = HudStyle.Px(6),
            ContentMarginLeft = HudStyle.Px(SideMargin),
            ContentMarginRight = HudStyle.Px(SideMargin),
            ContentMarginTop = 0,
            ContentMarginBottom = 0,
        });
        AddChild(_bar);
        _row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _bar.AddChild(_row);
        _credits = MakeLabel(new Color(1f, 0.85f, 0.4f), CreditsText(999_999));
        _power = MakeLabel(new Color(0.55f, 0.85f, 1f), PowerText(9999, 9999));
        _row.AddChild(_credits);
        _row.AddChild(_power);
        _gameTime = new HudGameTime { Name = "GameTime" };
        _row.AddChild(_gameTime);
        // In-game clock, game time and campaign countdown (option "Uhrzeit anzeigen").
        _clock = new HudClock { Name = "Clock", Bar = this };
        _row.AddChild(_clock);

        _line = new PanelContainer { Name = "Line", MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        var box = HudStyle.Box(new Color(0.02f, 0.025f, 0.03f, 0.85f), HudStyle.Accent with { A = 0.6f }, 1, 4, 0);
        box.ContentMarginLeft = box.ContentMarginRight = HudStyle.Pxf(12);
        _line.AddThemeStyleboxOverride("panel", box);
        _lineText = HudStyle.Label("", 14, HudStyle.Text, HudStyle.Medium);
        _lineText.HorizontalAlignment = HorizontalAlignment.Center;
        _lineText.VerticalAlignment = VerticalAlignment.Center;
        _lineText.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis; // only a window smaller than the options offer cuts it
        _line.AddChild(_lineText);
        AddChild(_line);
        Refresh(0);
    }

    public override void _Process(double delta)
    {
        if (_bar != null)
            Refresh((float)delta);
    }

    /// <summary>Per frame: compares what is shown with the world's and the clock's values; texts are built only for a new value.</summary>
    private void Refresh(float delta)
    {
        if (World != null)
            RefreshResources(World.Player(Player), delta);
        _gameTime.Refresh();
        var text = GameClock.Current?.Line ?? "";
        if (!ReferenceEquals(text, _lineShown))
            ShowLine(text);
        LayoutBar();
    }

    private void RefreshResources(PlayerState state, float delta)
    {
        // Count towards the real value so income is visible without flicker.
        _shownCredits = Mathf.Lerp(_shownCredits, state.Money, 1f - Mathf.Exp(-8f * delta));
        if (Mathf.Abs(_shownCredits - state.Money) < 0.5f)
            _shownCredits = state.Money;
        var credits = Mathf.RoundToInt(_shownCredits);
        if (credits != _creditsText)
        {
            _creditsText = credits;
            _credits.Text = CreditsText(credits);
        }

        var power = (state.PowerProduced, state.PowerNeeded);
        if (power == _powerText)
            return;
        _powerText = power;
        _power.Text = PowerText(state.PowerProduced, state.PowerNeeded);
        _power.Modulate = state.PowerProduced >= state.PowerNeeded ? Colors.White : PowerShort;
    }

    private static string CreditsText(int credits) => $"⛁ {HudStyle.Number(credits)} CR";

    private static string PowerText(int produced, int needed) => $"⚡ {produced} / {needed}";

    private void ShowLine(string text)
    {
        _lineShown = text;
        _line.Visible = text.Length > 0;
        _lineText.Text = text;
        _lineWidth = text.Length == 0 ? 0 : Mathf.Ceil(HudStyle.Medium.GetStringSize(text, fontSize: HudStyle.Px(14)).X) + 2 * HudStyle.Pxf(12) + 2;
    }

    /// <summary>The bar's place and form, the line under it, and the level's name and the help below or beside them.</summary>
    private void LayoutBar()
    {
        var window = GetViewportRect().Size.X;
        var gap = HudStyle.Pxf(8);
        // Looked up each time: Main adds the compass after the bar.
        var right = (Instruments?.GetNodeOrNull<Control>(CompassPath) is { } compass ? compass.GetGlobalRect().Position.X : window) - gap;
        var widths = Widths();
        var (x, form) = TopBarLayout.Place(window, right, widths);
        if (form != _form)
        {
            _form = form;
            var separation = HudStyle.Px(form == TopBarForm.Normal ? Gap : TightGap);
            _row.AddThemeConstantOverride("separation", separation);
            _clock.AddThemeConstantOverride("separation", separation);
            _clock.Compact = form == TopBarForm.Compact;
        }

        var (barHeight, lineHeight) = TopBarLayout.Heights(HudStyle.Scale);
        BarRect = new Rect2(x, 0, widths.Of(form), barHeight);
        Put(_bar!, BarRect); // called only once the bar is built (Rebuild)

        var nameEnd = PlaceName(gap);
        if (!_line.Visible)
        {
            LineRect = default;
            return;
        }

        var (lineX, lineWidth) = TopBarLayout.PlaceLine(BarRect.GetCenter().X, _lineWidth, nameEnd, right);
        LineRect = new Rect2(lineX, barHeight, lineWidth, lineHeight);
        Put(_line, LineRect);
    }

    /// <summary>
    /// The level's name keeps its corner until the bar reaches it, then it goes below the bar and its line, and the help with
    /// it. Returns where the line may begin: right of the name while that stands beside it.
    /// </summary>
    private float PlaceName(float gap)
    {
        var edge = Mathf.Ceil(HudStyle.TopEdge);
        if (Instruments?.GetNodeOrNull<Label>(NamePath) is not { } name)
        {
            LeftTop = edge;
            return gap;
        }

        // The widest text so far: the frame rate in it must not move the name back and forth.
        _nameWidth = Mathf.Max(_nameWidth, name.GetCombinedMinimumSize().X);
        var end = name.Position.X + _nameWidth + gap;
        var below = end > BarRect.Position.X;
        var y = below ? Mathf.Max(NameY, edge) : NameY;
        if (name.Position.Y != y)
            name.Position = name.Position with { Y = y };
        LeftTop = below ? y + name.GetCombinedMinimumSize().Y : edge;
        if (Instruments.GetNodeOrNull<Label>(HelpPath) is { } help && help.Position.Y != HelpTop)
            help.Position = help.Position with { Y = HelpTop };
        return below ? gap : end;
    }

    private TopBarWidths Widths()
    {
        var width = _credits.GetCombinedMinimumSize().X + _power.GetCombinedMinimumSize().X + 2 * HudStyle.Px(SideMargin);
        var parts = 2;
        if (_gameTime.Visible)
        {
            width += _gameTime.GetCombinedMinimumSize().X;
            parts++;
        }

        var clock = _clock.Measure();
        width += clock.Width;
        parts += clock.Parts;
        var timed = clock.Time > 0 ? 1 : 0;
        return new TopBarWidths(
            width + clock.Time + (parts + timed - 1) * HudStyle.Px(Gap),
            width + clock.Time + (parts + timed - 1) * HudStyle.Px(TightGap),
            width + (parts - 1) * HudStyle.Px(TightGap));
    }

    private static void Put(Control control, Rect2 rect)
    {
        if (control.Position != rect.Position)
            control.Position = rect.Position;
        if (control.Size != rect.Size)
            control.Size = rect.Size;
    }

    /// <summary>A label of the bar with room for <paramref name="widest"/>, so that a changing number does not move what follows it.</summary>
    public static Label MakeLabel(Color color, string widest)
    {
        var label = HudStyle.Label("", 18, color, outline: true);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.VerticalAlignment = VerticalAlignment.Center;
        if (widest.Length > 0)
            label.CustomMinimumSize = new Vector2(Mathf.Ceil(HudStyle.Regular.GetStringSize(widest, fontSize: HudStyle.Px(18)).X), 0);
        return label;
    }
}
