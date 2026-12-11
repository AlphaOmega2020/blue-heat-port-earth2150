using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Menu;
using Earth2150.Persistence;
using Earth2150.UI;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Game speed and the pause of a single-player game, as in the original (keys in Controls.KeyActions):
/// <list type="bullet">
/// <item>Faster / slower / normal: the original's 20 ticks per second ± 5 within 5..50 (25 %..250 %, see
/// <see cref="GameSpeed"/>), with the original's message ("Spielgeschwindigkeit erhöht", option
/// <see cref="GameSettings.ShowSpeedMessages"/>, the original's <c>interface.ShowSetSpeedTextInSingle</c>). A game starts at
/// the option "Spielgeschwindigkeit" (<see cref="GameSettings.GameSpeed"/>).</item>
/// <item>Pause (the original's NumLock): the simulation stops while the camera, selection and HUD keep working, so orders,
/// production and research can be given; they are queued in the world (<see cref="Simulation.SimWorld.Issue"/>) and
/// recorded at the paused tick, and run with the next tick on resume, exactly as a replay feeds them (see
/// Simulation.Replay.CommandLog). A "PAUSE" banner shows meanwhile. The options "Pause im Konstruktionsfenster" and
/// "Pause im Forschungsfenster" pause while the unit designer or a research centre's topics are open.</item>
/// </list>
/// Only the view's <see cref="SimulationView.TimeScale"/> changes (ticks per real second): a game runs the same ticks at
/// any speed and through any pause. Not active in network games (the original paused and changed speed for everyone
/// there, with a pause limit; the port's lockstep has no message for it yet), nor while a replay plays (its own bar) or a
/// save is fast-forwarded. Created by Main.StartLevel after the game session.
/// </summary>
public partial class GameClock : Node
{
    /// <summary>The running game's clock, or null.</summary>
    public static GameClock? Current { get; private set; }

    /// <summary>Ticks the game runs per real second now (the original's game rate, 5..50), or the default rate when speed does
    /// not apply: a network game, a save being loaded, and a replay whatever its own playback speed.</summary>
    public static int TicksPerRealSecond => Current is { Available: true } clock ? clock.Speed.Rate : GameSpeed.DefaultRate;

    public GameSpeed Speed { get; } = new();

    private SimulationView _view = null!;
    private Campaigns.CampaignWorlds? _worlds;
    private CanvasLayer _layer = null!;
    private Label _banner = null!;
    private Label _detail = null!;
    private double _applied = 1;
    private bool _started;
    private string _shownText = "";
    private string _shownDetail = "";
    private double _blink;

    /// <summary>Creates the clock for a level Main just set up (after the game session); null without a simulation.</summary>
    public static GameClock? Attach(Node host)
    {
        if (host.GetNodeOrNull<SimulationView>("Simulation") is not { } view)
            return null;
        var clock = new GameClock { Name = "GameClock", _view = view, _worlds = host.GetNodeOrNull<Campaigns.CampaignWorlds>("CampaignWorlds") };
        host.AddChild(clock);
        return clock;
    }

    /// <summary>Speed and pause apply: a live single-player game (not a network game, a replay or a save being loaded).</summary>
    public bool Available => !Net.NetGame.Active && GameSession.Current is not ({ IsReplay: true } or { IsLoading: true }) && !_view.Hold;

    public bool Paused => Speed.Paused;

    public override void _Ready()
    {
        Current = this;
        Speed.Rate = GameSettings.GameSpeed;
        BuildUi();
    }

    public override void _ExitTree()
    {
        if (Current == this)
            Current = null;
    }

    private void BuildUi()
    {
        // Above both worlds' HUDs (layer 2) and the network layer (3), below the pause menu (60).
        _layer = new CanvasLayer { Name = "ClockLayer", Layer = 4 };
        AddChild(_layer);
        var root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _layer.AddChild(root);
        // Below the toasts under the top bar (up to four lines there), centred over the game view.
        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Begin };
        column.AnchorLeft = 0f;
        column.AnchorRight = 1f;
        column.AnchorTop = 0.25f;
        column.AnchorBottom = 0.25f;
        column.AddThemeConstantOverride("separation", HudStyle.Px(4));
        root.AddChild(column);
        _bannerPanel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter, Visible = false };
        var box = HudStyle.Box(new Color(0.02f, 0.025f, 0.03f, 0.8f), HudStyle.Accent with { A = 0.7f }, 1, 4, 0);
        box.ContentMarginLeft = box.ContentMarginRight = HudStyle.Pxf(28);
        box.ContentMarginTop = box.ContentMarginBottom = HudStyle.Pxf(4);
        _bannerPanel.AddThemeStyleboxOverride("panel", box);
        column.AddChild(_bannerPanel);
        _banner = HudStyle.Label("", 34, HudStyle.Text, HudStyle.Bold);
        _banner.HorizontalAlignment = HorizontalAlignment.Center;
        _banner.MouseFilter = Control.MouseFilterEnum.Ignore;
        _bannerPanel.AddChild(_banner);
        _detail = HudStyle.Label("", 15, HudStyle.TextDim, outline: true);
        _detail.HorizontalAlignment = HorizontalAlignment.Center;
        _detail.MouseFilter = Control.MouseFilterEnum.Ignore;
        _detail.Visible = false;
        column.AddChild(_detail);
    }

    private PanelContainer _bannerPanel = null!;

    public override void _Process(double delta)
    {
        if (!Available)
        {
            ShowBanner("", "");
            return;
        }

        if (!_started)
        {
            // A debug run (the replay self-test) may already drive the view faster: leave it alone then.
            _started = true;
            if (Math.Abs(_view.TimeScale - 1) > 1e-9)
                _applied = _view.TimeScale;
            else
                Apply();
        }

        // "Pause im Konstruktionsfenster" / "Pause im Forschungsfenster".
        var hud = ShownHud();
        var changed = Speed.SetPause(PauseReason.Designer, GameSettings.PauseInDesigner && hud is { DesignerOpen: true });
        changed |= Speed.SetPause(PauseReason.Research, GameSettings.PauseInResearch && hud is { ResearchShown: true });
        if (changed)
            Apply();
        UpdateBanner(delta);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput || @event is not InputEventKey { Pressed: true, Echo: false } key)
            return;
        var pause = InputBindings.Is(KeyActions.Pause, key);
        var faster = InputBindings.Is(KeyActions.SpeedUp, key);
        var slower = InputBindings.Is(KeyActions.SpeedDown, key);
        var normal = InputBindings.Is(KeyActions.SpeedDefault, key);
        if (!(pause || faster || slower || normal) || GameSession.Current is { IsReplay: true })
            return;
        GetViewport().SetInputAsHandled();
        if (!Available)
        {
            if (Net.NetGame.Active)
                Notify(UiText.L("Im Netzwerkspiel nicht möglich"), HudStyle.Warn);
            return;
        }

        if (pause)
            TogglePause();
        else if (faster)
            ChangeSpeed(Speed.Faster(), MenuText.T("translateMessageSpeedUp", "Spiel schneller"));
        else if (slower)
            ChangeSpeed(Speed.Slower(), MenuText.T("translateMessageSpeedDown", "Spiel langsamer"));
        else
            ChangeSpeed(Speed.Reset(), MenuText.T("translateMessageSpeedDefault", "Normale Spielgeschwindigkeit"));
    }

    /// <summary>The pause key: pauses or resumes (orders given meanwhile run with the next tick).</summary>
    public void TogglePause()
    {
        var on = Speed.TogglePlayerPause();
        Apply();
        GD.Print($"Game {(on ? "paused" : "resumed")} at tick {_view.World.Tick}");
    }

    /// <summary>Sets the rate (ticks per real second, 5..50) from the options, live.</summary>
    public void SetRate(int rate)
    {
        Speed.Rate = rate;
        if (Available)
            Apply();
    }

    private void ChangeSpeed(bool changed, string message)
    {
        if (changed)
            Apply();
        // The original's message line, at every press (also at the limit, where the speed stays).
        if (GameSettings.ShowSpeedMessages)
            Notify(UiText.F("{0} ({1} %)", message, Speed.Percent), HudStyle.Text);
        GD.Print($"Game speed {Speed.Percent} % ({Speed.Rate} ticks/s) at tick {_view.World.Tick}");
    }

    private void Apply()
    {
        _applied = Speed.TimeScale;
        _view.TimeScale = _applied;
    }

    private GameHud? ShownHud() =>
        _worlds != null && IsInstanceValid(_worlds) ? _worlds.ShownHud : GetParent()?.GetNodeOrNull<GameHud>("Hud/GameHud");

    private void Notify(string text, Color color)
    {
        if (GameSession.Current is { } session)
            session.Notify(text, color);
        else if (ShownHud() is { } hud && hud.IsInsideTree())
            hud.Toast(text, color);
    }

    private void UpdateBanner(double delta)
    {
        if (Speed.Paused)
        {
            var title = MenuText.T("translatePauseMode", "Pause").ToUpperInvariant();
            var key = InputBindings.Label(KeyActions.Pause);
            var detail = Speed.Reasons.HasFlag(PauseReason.Player)
                ? key.Length > 0 ? UiText.F("Befehle werden beim Fortsetzen ausgeführt · {0}: weiter", key) : UiText.L("Befehle werden beim Fortsetzen ausgeführt")
                : Speed.Reasons.HasFlag(PauseReason.Designer)
                    ? MenuText.T("translateOptionsPauseInConstructionDialog", "Pause im Konstruktionsfenster")
                    : MenuText.T("translateOptionsPauseInResearchDialog", "Pause im Forschungsfenster");
            ShowBanner(title, detail);
            // A slow pulse, so the banner reads as a state rather than a message.
            _blink += delta;
            _banner.Modulate = Colors.White with { A = 0.75f + 0.25f * Mathf.Cos((float)_blink * 3f) };
        }
        else
        {
            _blink = 0;
            _banner.Modulate = Colors.White;
            ShowBanner("", Speed.Rate != GameSpeed.DefaultRate ? UiText.F("{0}: {1} %", MenuText.T("translateOptionsGameSpeed", "Spielgeschwindigkeit"), Speed.Percent) : "");
        }
    }

    private void ShowBanner(string title, string detail)
    {
        if (title == _shownText && detail == _shownDetail)
            return;
        _shownText = title;
        _shownDetail = detail;
        _banner.Text = title;
        _bannerPanel.Visible = title.Length > 0;
        _detail.Text = detail;
        _detail.Visible = detail.Length > 0;
    }

    /// <summary>Debug: the scale the clock last set on the view.</summary>
    public double AppliedScale => _applied;

    /// <summary>The banner shown ("PAUSE", or "" when hidden; QA).</summary>
    public string ShownBanner => _bannerPanel.Visible ? _banner.Text : "";

    /// <summary>The line under the banner (pause hint or the speed when it is not 100 %; QA).</summary>
    public string ShownDetail => _detail.Visible ? _detail.Text : "";
}
