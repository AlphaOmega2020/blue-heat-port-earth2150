using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Economy;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The top bar: the local player's credits (animated count-up) and power balance, pause and game speed
/// (<see cref="HudGameTime"/>) and the <see cref="HudClock"/>; under it a line that shows only while there is something to say
/// about pause and speed (<see cref="GameClock.Lines"/>). Both follow the HUD's scale: <see cref="GameHud"/> beside it calls
/// <see cref="Rebuild"/> whenever it builds its own panels. They end above <see cref="HudStyle.TopEdge"/>, where the windows
/// begin, and keep left of the compass (<see cref="TopBarLayout"/>); the message button, the level's name and the F1 help at
/// the left give way (<see cref="HudCornerLayout"/>).
/// The line is as wide as its text needs; only in a window too narrow for that is its head shortened (the orders hint and
/// the key never are). The mission's and the home base's HUD have one bar each; the one not shown is hidden and disabled
/// (Campaigns.CampaignWorlds).
/// </summary>
public partial class ResourceBar : Control
{
    /// <summary>The bar's node name in its HUD layer.</summary>
    public static readonly NodePath NodeName = "ResourceBar";

    /// <summary>The highest the F1 help stands (its size does not follow the scale yet, #225).</summary>
    private const float HelpY = 40;

    /// <summary>The space between the F1 help and the goals below it.</summary>
    private const float HelpGap = 4;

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
    private string _lineFull = "", _lineShort = "";
    private float _lineFullWidth, _lineShortWidth;
    private bool _shortShown;
    private float _nameWidth, _helpHeight;
    private TopBarForm? _form;
    private int _samplesFor = -1;
    private float[] _sampleFull = [], _sampleShort = [];

    public SimWorld? World { get; set; }
    public int Player { get; set; }

    /// <summary>The HUD layer with the compass, the message button, the level's name and the F1 help; the home base's bar uses the mission's.</summary>
    public Node? Instruments { get; init; }

    /// <summary>The bar's rectangle on the screen.</summary>
    public Rect2 BarRect { get; private set; }

    /// <summary>The line's rectangle on the screen; empty while it does not show.</summary>
    public Rect2 LineRect { get; private set; }

    /// <summary>
    /// Where the widest line the clock can say would stand, shown or not: what is placed by the line's reach uses this, so
    /// that it does not move when the line comes and goes (<see cref="Covers"/>).
    /// </summary>
    public Rect2 WidestLineRect { get; private set; }

    /// <summary>Whether the bar, or the widest line under it, covers <paramref name="area"/> (pixels on the screen).</summary>
    public bool Covers(Rect2 area) => BarRect.Intersects(area) || WidestLineRect.HasArea() && WidestLineRect.Intersects(area);

    /// <summary>The line as shown, "" while it does not show (QA).</summary>
    public string ShownLine => _line is { Visible: true } ? _lineText.Text : "";

    public HudGameTime GameTime => _gameTime;
    public TopBarForm Form => _form ?? TopBarForm.Normal;

    /// <summary>The top of what stands at the left below the bar: the edge, or the end of the message button and the level's name when they had to move there.</summary>
    public float LeftTop { get; private set; }

    /// <summary>The top of the F1 help.</summary>
    public float HelpTop => Mathf.Max(HelpY, LeftTop);

    /// <summary>Where the F1 help ends; while it is hidden, the edge below the bar and its line.</summary>
    public float HelpBottom => HelpShown ? HelpTop + _helpHeight : Mathf.Ceil(HudStyle.TopEdge);

    /// <summary>Where the mission's goals begin: below the first row at the left, and below the F1 help while that shows.</summary>
    public float GoalsTop => HelpShown ? HelpBottom + HelpGap : LeftTop;

    /// <summary>Whether the F1 help is shown.</summary>
    public bool HelpShown => Instruments?.GetNodeOrNull<Label>(HelpPath) is { Visible: true };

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

        (_creditsText, _powerText, _form, _lineFull, _nameWidth, _samplesFor, _shortShown) = (null, null, null, "", 0, -1, false);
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
        _lineText.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis; // the head is shortened first (LayoutBar); a window too narrow even for that cuts the end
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
        _clock.Refresh(); // before the widths below are taken
        var clock = GameClock.Current;
        var (full, shortened) = clock?.Lines ?? ("", "");
        if (!ReferenceEquals(full, _lineFull))
            ShowLine(full, shortened);
        if (clock != null && SamplesKey(clock) != _samplesFor)
            MeasureLongest(clock);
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

    /// <summary>A new line: both forms and their widths; <see cref="LayoutBar"/> picks the one that fits.</summary>
    private void ShowLine(string full, string shortened)
    {
        (_lineFull, _lineShort, _shortShown) = (full, shortened, false);
        _line.Visible = full.Length > 0;
        _lineText.Text = full;
        _lineFullWidth = LineWidth(full);
        _lineShortWidth = ReferenceEquals(full, shortened) ? _lineFullWidth : LineWidth(shortened);
    }

    private static int SamplesKey(GameClock clock) => clock.TextsVersion * 2 + (clock.Applies ? 1 : 0);

    /// <summary>
    /// The longest lines in both forms, measured again when the language or a key binding changes (the font and the scale
    /// change only with <see cref="Rebuild"/>, which forgets them). None where speed and pause never apply.
    /// </summary>
    private void MeasureLongest(GameClock clock)
    {
        _samplesFor = SamplesKey(clock);
        var lines = clock.Applies ? clock.LongestLines : Array.Empty<(string Full, string Short)>();
        (_sampleFull, _sampleShort) = (new float[lines.Count], new float[lines.Count]);
        for (var i = 0; i < lines.Count; i++)
            (_sampleFull[i], _sampleShort[i]) = (LineWidth(lines[i].Full), LineWidth(lines[i].Short));
    }

    /// <summary>The line's width for a text: the text, the box's margins and its border.</summary>
    private static float LineWidth(string text) =>
        text.Length == 0 ? 0 : Mathf.Ceil(HudStyle.Medium.GetStringSize(text, fontSize: HudStyle.Px(14)).X) + 2 * HudStyle.Pxf(12) + 2;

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

        // The room of a line is all of it between the window's edge and the compass: the button and the name give way to it
        // where they reach down to it (PlaceCorner). Where a line is wider than the room
        // its head is shortened; the same for each of the longest lines, so that the widest one is the same whichever is up.
        var room = Mathf.Max(right - gap, 0);
        var centre = BarRect.GetCenter().X;
        var widest = TopBarLayout.WidestShown(_sampleFull, _sampleShort, room);
        var (widestX, widestWidth) = TopBarLayout.PlaceLine(centre, widest, gap, right);
        WidestLineRect = new Rect2(widestX, barHeight, widestWidth, lineHeight);
        PlaceCorner(gap);
        if (!_line.Visible)
        {
            LineRect = default;
            return;
        }

        var shortened = TopBarLayout.Shortens(_lineFullWidth, room);
        if (shortened != _shortShown)
        {
            _shortShown = shortened;
            _lineText.Text = shortened ? _lineShort : _lineFull;
        }

        var (lineX, lineWidth) = TopBarLayout.PlaceLine(centre, TopBarLayout.Shown(_lineFullWidth, _lineShortWidth, room), gap, right);
        LineRect = new Rect2(lineX, barHeight, lineWidth, lineHeight);
        Put(_line, LineRect);
    }

    /// <summary>
    /// The message button and the level's name keep their places until the bar, or the widest line under it, reaches them;
    /// then they go below, each on its own, and the help follows. The widest line counts, not the one shown, so that nothing
    /// moves when the line comes and goes.
    /// </summary>
    private void PlaceCorner(float gap)
    {
        var button = Instruments?.GetNodeOrNull<Control>(HudMessageLog.ButtonName);
        var name = Instruments?.GetNodeOrNull<Label>(NamePath);
        var buttonSize = button?.Size ?? Vector2.Zero;
        var nameSize = name?.GetCombinedMinimumSize() ?? Vector2.Zero;
        // The widest text so far: the frame rate in it must not move the name back and forth.
        _nameWidth = Mathf.Max(_nameWidth, nameSize.X);
        var row = HudCornerLayout.Row(Box(BarRect), Box(WidestLineRect), Mathf.Ceil(HudStyle.TopEdge), gap, buttonSize.X, buttonSize.Y,
            HudCornerLayout.NameLeft(HudStyle.Scale), _nameWidth, nameSize.Y);
        PutAt(button, HudWindowLayout.Margin, row.ButtonY);
        PutAt(name, HudCornerLayout.NameLeft(HudStyle.Scale), row.NameY);
        LeftTop = row.Below;
        if (Instruments?.GetNodeOrNull<WrappedLabel>(HelpPath) is not { } help)
            return;
        _helpHeight = help.Fit(GameHud.LeftColumnWidth(GetParent(), GetViewportRect().Size));
        PutAt(help, HudWindowLayout.Margin, HelpTop);
    }

    private static HudBox Box(Rect2 rect) => new(rect.Position.X, rect.Position.Y, rect.Size.X, rect.Size.Y);

    private static void PutAt(Control? control, float x, float y)
    {
        if (control != null && control.Position != new Vector2(x, y))
            control.Position = new Vector2(x, y);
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

    /// <summary>
    /// A label of the bar with room for <paramref name="widest"/> (<see cref="Reserve"/>), so that a changing number does not
    /// move what follows it.
    /// </summary>
    public static Label MakeLabel(Color color, string widest)
    {
        var label = HudStyle.Label("", 18, color, outline: true);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.VerticalAlignment = VerticalAlignment.Center;
        Reserve(label, widest);
        return label;
    }

    /// <summary>Gives a label of the bar room for <paramref name="widest"/> whatever its digits (they are not all equally wide).</summary>
    public static void Reserve(Label label, string widest)
    {
        var width = 0f;
        for (var digit = '0'; widest.Length > 0 && digit <= '9'; digit++)
            width = Mathf.Max(width, HudStyle.Regular.GetStringSize(WithDigits(widest, digit), fontSize: HudStyle.Px(18)).X);
        label.CustomMinimumSize = new Vector2(Mathf.Ceil(width), 0);
    }

    /// <summary><paramref name="text"/> with every digit replaced by <paramref name="digit"/>.</summary>
    public static string WithDigits(string text, char digit) => string.Create(text.Length, (text, digit), static (span, from) =>
    {
        for (var i = 0; i < span.Length; i++)
            span[i] = char.IsAsciiDigit(from.text[i]) ? from.digit : from.text[i];
    });
}
