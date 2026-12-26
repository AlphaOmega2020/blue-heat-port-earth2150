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
/// Simulation.Replay.CommandLog). The options "Pause im Konstruktionsfenster" and "Pause im Forschungsfenster" pause while
/// the unit designer or a research centre's topics are open.</item>
/// </list>
/// The top bar shows both and has buttons for them (<see cref="HudGameTime"/>); what the line under it says
/// (<see cref="Lines"/>) is kept here, because the mission's and the home base's bar show the same clock.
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
    private double _applied = 1;
    private bool _started;

    /// <summary>How long the message about a speed change shows (as the toasts, <see cref="HudToasts"/>).</summary>
    public const double MessageSeconds = 3.2;

    private enum SpeedMessage { None, Faster, Slower, Normal }

    private SpeedMessage _message;
    private double _messageLeft;
    private string _line = "", _lineShort = "";
    /// <summary>What <see cref="_line"/> was built from; null: build it again (the language or a key binding changed).</summary>
    private (PauseReason Reasons, SpeedMessage Message, int Percent)? _lineFor;
    private (string Full, string Short)[]? _longest;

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
    public bool Available => Applies && GameSession.Current is not { IsLoading: true } && !_view.Hold;

    /// <summary>Speed and pause belong to this game at all: not a network game, not a replay (they stay so for the whole game).</summary>
    public bool Applies => !Net.NetGame.Active && GameSession.Current is not { IsReplay: true };

    public bool Paused => Speed.Paused;

    public override void _Ready()
    {
        Current = this;
        Speed.Rate = GameSettings.GameSpeed;
        InputBindings.Changed += OnTextsChanged;
        UiText.Changed += OnTextsChanged;
    }

    public override void _ExitTree()
    {
        InputBindings.Changed -= OnTextsChanged;
        UiText.Changed -= OnTextsChanged;
        if (Current == this)
            Current = null;
    }

    private void OnTextsChanged()
    {
        _lineFor = null;
        _longest = null;
        TextsVersion++;
    }

    /// <summary>Counts the changes of language and key bindings, which rebuild every text of the line.</summary>
    public int TextsVersion { get; private set; }

    public override void _Process(double delta)
    {
        if (_messageLeft > 0 && (_messageLeft -= delta) <= 0)
            _message = SpeedMessage.None;
        if (!Available)
            return;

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
                Notify(UiText.L("Im Netzwerkspiel nicht möglich"));
            return;
        }

        if (pause)
            TogglePause();
        else if (faster)
            SpeedUp();
        else if (slower)
            SpeedDown();
        else
            SpeedNormal();
    }

    /// <summary>The pause key and button: the player's own pause on or off (orders given meanwhile run with the next tick).</summary>
    public void TogglePause()
    {
        var on = Speed.TogglePlayerPause();
        Apply();
        GD.Print($"Game {(on ? "paused" : "resumed")} at tick {_view.World.Tick}");
    }

    /// <summary>"Spiel schneller" (key and button): one step up; the message shows at the limit too, as in the original.</summary>
    public void SpeedUp() => ChangeSpeed(Speed.Faster(), SpeedMessage.Faster);

    /// <summary>"Spiel langsamer" (key and button): one step down.</summary>
    public void SpeedDown() => ChangeSpeed(Speed.Slower(), SpeedMessage.Slower);

    /// <summary>"Normale Spielgeschwindigkeit" (key and the percentage in the top bar): back to 100 %.</summary>
    public void SpeedNormal() => ChangeSpeed(Speed.Reset(), SpeedMessage.Normal);

    /// <summary>Sets the rate (ticks per real second, 5..50) from the options, live. A message still up spoke of the speed before and ends.</summary>
    public void SetRate(int rate)
    {
        Speed.Rate = rate;
        (_message, _messageLeft) = (SpeedMessage.None, 0);
        if (Available)
            Apply();
    }

    private void ChangeSpeed(bool changed, SpeedMessage message)
    {
        if (changed)
            Apply();
        // The original's message line, at every press (also at the limit, where the speed stays).
        if (GameSettings.ShowSpeedMessages)
            (_message, _messageLeft) = (message, MessageSeconds);
        GD.Print($"Game speed {Speed.Percent} % ({Speed.Rate} ticks/s) at tick {_view.World.Tick}");
    }

    private void Apply()
    {
        _applied = Speed.TimeScale;
        _view.TimeScale = _applied;
    }

    private static readonly NodePath HudPath = "Hud/GameHud";

    private GameHud? ShownHud() =>
        _worlds != null && IsInstanceValid(_worlds) ? _worlds.ShownHud : GetParent()?.GetNodeOrNull<GameHud>(HudPath);

    private void Notify(string text)
    {
        if (GameSession.Current is { } session)
            session.Notify(text, HudStyle.Warn);
        else if (ShownHud() is { } hud && hud.IsInsideTree())
            hud.Toast(text, HudStyle.Warn);
    }

    /// <summary>
    /// The line under the top bar: the message about a speed change, else why the game is paused, and with a pause that orders
    /// run on resume (<see cref="TopBarLayout.LineOf"/>). Empty when there is nothing to say or speed and pause do not apply.
    /// <c>Short</c> is the same with the head shortened (the options' names, the message), for a window too narrow for the
    /// full one; the hint about orders and the key to continue stay. Read every frame by the bar: the texts are built only
    /// when what they say changes.
    /// </summary>
    public (string Full, string Short) Lines
    {
        get
        {
            if (!Available)
                return ("", "");
            var now = (Speed.Reasons, _message, Speed.Percent);
            if (_lineFor != now)
            {
                _lineFor = now;
                (_line, _lineShort) = BuildLines(TopBarLayout.LineOf(Speed.Reasons, _message != SpeedMessage.None), _message, Speed.Percent);
            }

            return (_line, _lineShort);
        }
    }

    /// <summary>
    /// The longest line of each kind (each option, both of them, the pause with its key, each speed message with the key and,
    /// during an option's pause, without it), in both forms:
    /// what the bar keeps room for, so that what stands beside it does not move when the line comes and goes. Built again
    /// when <see cref="TextsVersion"/> changes.
    /// </summary>
    public IReadOnlyList<(string Full, string Short)> LongestLines => _longest ??=
    [
        BuildLines(TopBarLayout.LineOf(PauseReason.Player, false), SpeedMessage.None, 0),
        BuildLines(TopBarLayout.LineOf(PauseReason.Designer, false), SpeedMessage.None, 0),
        BuildLines(TopBarLayout.LineOf(PauseReason.Research, false), SpeedMessage.None, 0),
        BuildLines(TopBarLayout.LineOf(PauseReason.Designer | PauseReason.Research, false), SpeedMessage.None, 0),
        BuildLines(TopBarLayout.LineOf(PauseReason.Player, true), SpeedMessage.Faster, LongestPercent),
        BuildLines(TopBarLayout.LineOf(PauseReason.Player, true), SpeedMessage.Slower, LongestPercent),
        BuildLines(TopBarLayout.LineOf(PauseReason.Player, true), SpeedMessage.Normal, LongestPercent),
        BuildLines(TopBarLayout.LineOf(PauseReason.Designer, true), SpeedMessage.Faster, LongestPercent),
        BuildLines(TopBarLayout.LineOf(PauseReason.Designer, true), SpeedMessage.Slower, LongestPercent),
        BuildLines(TopBarLayout.LineOf(PauseReason.Designer, true), SpeedMessage.Normal, LongestPercent),
    ];

    private const int LongestPercent = GameSpeed.MaxRate * 100 / GameSpeed.DefaultRate;

    private static (string Full, string Short) BuildLines(TopBarLine line, SpeedMessage message, int percent)
    {
        var full = BuildLine(line, message, percent, shortHead: false);
        var shortened = BuildLine(line, message, percent, shortHead: true);
        return (full, shortened == full ? full : shortened);
    }

    private static string BuildLine(TopBarLine line, SpeedMessage message, int percent, bool shortHead)
    {
        const string separator = "   ·   ";
        var text = line.Head switch
        {
            TopBarHead.Message when shortHead => UiText.F("{0} %", percent),
            TopBarHead.Message => UiText.F("{0} ({1} %)", message switch
            {
                SpeedMessage.Faster => MenuText.T("translateMessageSpeedUp", "Spiel schneller"),
                SpeedMessage.Slower => MenuText.T("translateMessageSpeedDown", "Spiel langsamer"),
                _ => MenuText.T("translateMessageSpeedDefault", "Normale Spielgeschwindigkeit"),
            }, percent),
            TopBarHead.Pause => MenuText.T("translatePauseMode", "Pause").ToUpperInvariant(),
            TopBarHead.Options => (line.Designer ? shortHead ? MenuText.T("translateCommandConstruction", "Konstruktion") : MenuText.T("translateOptionsPauseInConstructionDialog", "Pause im Konstruktionsfenster") : "") +
                                  (line is { Designer: true, Research: true } ? separator : "") +
                                  (line.Research ? shortHead ? MenuText.T("translateCommandResearch", "Forschung") : MenuText.T("translateOptionsPauseInResearchDialog", "Pause im Forschungsfenster") : ""),
            _ => "",
        };
        if (!line.Orders)
            return text;
        return text + separator + (line.ContinueKey && InputBindings.Label(KeyActions.Pause) is { Length: > 0 } key
            ? UiText.F("Befehle werden beim Fortsetzen ausgeführt · {0}: weiter", key)
            : UiText.L("Befehle werden beim Fortsetzen ausgeführt"));
    }

    /// <summary>Debug: the scale the clock last set on the view.</summary>
    public double AppliedScale => _applied;
}
