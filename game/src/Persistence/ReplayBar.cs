using Earth2150.AI;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.UI;
using Godot;

namespace Earth2150.Persistence;

/// <summary>
/// Controls while watching a replay (top centre): pause/play, speed 1×/2×/4×/8×, game time against the recording's
/// length, and whose view to show (a player's fog of war, or everything). Keys: P pause, + and - speed.
/// </summary>
public partial class ReplayBar : CanvasLayer
{
    private static readonly double[] Speeds = [1, 2, 4, 8];

    public GameSession Session { get; set; } = null!;
    public SaveGame Save { get; set; } = null!;

    /// <summary>The bar's node name (a child of the game's scene, like the message history).</summary>
    public static readonly NodePath NodeName = "ReplayBar";

    private PanelContainer _panel = null!;
    private Button _play = null!;
    private readonly List<Button> _speedButtons = [];
    private Label _time = null!;
    private Label _note = null!;
    private OptionButton _vision = null!;
    private readonly List<int?> _visionPlayers = [];
    private double _speed = 1;

    public override void _Ready()
    {
        Layer = 6;
        var panel = _panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Stop };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = HudStyle.PanelBg, BorderColor = HudStyle.Line, BorderWidthBottom = 1, BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1,
            ContentMarginLeft = HudStyle.Px(12), ContentMarginRight = HudStyle.Px(12), ContentMarginTop = HudStyle.Px(6), ContentMarginBottom = HudStyle.Px(6),
            CornerRadiusBottomLeft = HudStyle.Px(4), CornerRadiusBottomRight = HudStyle.Px(4),
        });
        panel.AnchorLeft = 0.5f;
        panel.AnchorRight = 0.5f;
        panel.OffsetTop = HudStyle.Px(40);
        panel.GrowHorizontal = Control.GrowDirection.Both;
        AddChild(panel);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", HudStyle.Px(4));
        panel.AddChild(column);
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", HudStyle.Px(6));
        column.AddChild(row);

        row.AddChild(MakeLabel(UiText.F("WIEDERHOLUNG  ·  {0}", Save.LevelName), 15, HudStyle.Accent));
        _play = MakeButton(Menu.MenuText.T("translateShortcutPause", "Pause"), () => SetPaused(Session.Speed > 0));
        _play.TooltipText = PauseTooltip();
        _play.MouseEntered += () => _play.TooltipText = PauseTooltip(); // follows rebinding
        row.AddChild(_play);
        foreach (var speed in Speeds)
        {
            var button = MakeButton($"{speed:0}×", () => SetSpeed(speed));
            button.TooltipText = SpeedTooltip();
            button.MouseEntered += () => button.TooltipText = SpeedTooltip();
            button.ToggleMode = true;
            _speedButtons.Add(button);
            row.AddChild(button);
        }

        _time = MakeLabel("", 15, HudStyle.Text);
        _time.CustomMinimumSize = new Vector2(HudStyle.Px(120), 0);
        row.AddChild(_time);

        _vision = new OptionButton { FocusMode = Control.FocusModeEnum.None };
        _vision.AddThemeFontSizeOverride("font_size", HudStyle.Px(14));
        _vision.AddItem(UiText.L("Sicht: alles"));
        _visionPlayers.Add(null);
        foreach (var player in Session.World.Players.Select(p => p.Id).Where(id => Session.World.Units.Any(u => u.Owner == id)).Order())
        {
            var faction = SkirmishAI.FactionOf(Session.World, player);
            var who = faction != null ? $"{player} ({faction})" : $"{player}";
            _vision.AddItem(player == Save.Launch.LocalPlayer ? UiText.F("Sicht: Spieler {0} – Aufzeichner", who) : UiText.F("Sicht: Spieler {0}", who));
            _visionPlayers.Add(player);
        }

        _vision.ItemSelected += index => Session.ViewAs(_visionPlayers[(int)index]);
        row.AddChild(_vision);
        // Start with the recording player's view (debug: --replay-view=N|all).
        var view = OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--replay-view=", StringComparison.Ordinal))?["--replay-view=".Length..];
        var fogOff = Save.Launch.Skirmish?.Contains(";fog=0", StringComparison.Ordinal) == true; // the game was played without fog
        var first = view == "all" || (view == null && fogOff) ? 0 : _visionPlayers.IndexOf(int.TryParse(view, out var forced) ? forced : Save.Launch.LocalPlayer);
        if (first >= 0)
        {
            _vision.Selected = first;
            Session.ViewAs(_visionPlayers[first]);
        }

        _note = MakeLabel("", 14, HudStyle.TextDim);
        _note.Visible = false;
        _note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _note.CustomMinimumSize = new Vector2(HudStyle.Px(560), 0);
        column.AddChild(_note);
        SetSpeed(1);
    }

    /// <summary>Where the bar's panel is on the screen: what the message history, opening below it, keeps clear of.</summary>
    public Rect2 PanelRect => _panel.GetGlobalRect();

    /// <summary>The players the replay can be watched as (null: everything).</summary>
    internal IReadOnlyList<int?> Views => _visionPlayers;

    private static string PauseTooltip() => UiText.F("Pause / Weiter · Taste: {0}", InputBindings.Labels(KeyActions.ReplayPause));

    private static string SpeedTooltip() =>
        UiText.F("Langsamer / schneller · Tasten: {0} / {1}", InputBindings.Labels(KeyActions.ReplaySlower), InputBindings.Labels(KeyActions.ReplayFaster));

    private static Label MakeLabel(string text, int size, Color color)
    {
        var label = new Label { Text = text, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        label.AddThemeFontSizeOverride("font_size", HudStyle.Px(size));
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    private static Button MakeButton(string text, Action pressed)
    {
        var button = new Button { Text = text, FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = new Vector2(HudStyle.Px(44), 0) };
        button.AddThemeFontSizeOverride("font_size", HudStyle.Px(14));
        button.Pressed += pressed;
        return button;
    }

    private void SetSpeed(double speed)
    {
        _speed = speed;
        Session.Speed = speed;
        Refresh();
    }

    private void SetPaused(bool paused)
    {
        Session.Speed = paused ? 0 : _speed;
        Refresh();
    }

    private void Refresh()
    {
        for (var i = 0; i < _speedButtons.Count; i++)
        {
            var selected = Speeds[i] == _speed;
            _speedButtons[i].SetPressedNoSignal(selected);
            foreach (var state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color" })
                _speedButtons[i].AddThemeColorOverride(state, selected ? HudStyle.Accent : HudStyle.TextDim);
        }

        _play.Text = Session.Speed > 0 ? Menu.MenuText.T("translateShortcutPause", "Pause") : UiText.L("Weiter");
    }

    public override void _Process(double delta)
    {
        _time.Text = $"{SaveGame.FormatTime(Session.World.Tick)} / {SaveGame.FormatTime(Session.ReplayEndTick)}";
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.Capture || @event is not InputEventKey { Pressed: true, Echo: false } key)
            return;
        var index = Array.IndexOf(Speeds, _speed);
        if (InputBindings.Is(KeyActions.ReplayPause, key))
            SetPaused(Session.Speed > 0);
        else if (InputBindings.Is(KeyActions.ReplayFaster, key) && index < Speeds.Length - 1)
            SetSpeed(Speeds[index + 1]);
        else if (InputBindings.Is(KeyActions.ReplaySlower, key) && index > 0)
            SetSpeed(Speeds[index - 1]);
        else
            return;

        GetViewport().SetInputAsHandled();
    }

    /// <summary>The recording is over: playback stops.</summary>
    public void ShowEnd()
    {
        Refresh();
        // The result is stored as German source text (GameSession.WriteReplay): shown in the UI language.
        ShowNote(Save.Result != null ? UiText.F("Ende der Aufzeichnung ({0}). Esc: Menü", UiText.L(Save.Result)) : UiText.L("Ende der Aufzeichnung. Esc: Menü"),
            HudStyle.TextDim);
    }

    public void ShowProblem(string text) => ShowNote(text, HudStyle.Bad);

    private void ShowNote(string text, Color color)
    {
        if (!IsInsideTree())
            return;
        _note.Text = text;
        _note.AddThemeColorOverride("font_color", color);
        _note.Visible = true;
    }
}
