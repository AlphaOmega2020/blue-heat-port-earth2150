using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Net;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Net;

/// <summary>
/// Deterministic lockstep for a running multiplayer game (see <see cref="LockstepScheduler"/> and docs/ROADMAP.md, M9).
/// Attached by Main.StartLevel when a <see cref="NetSession"/> has started a game.
/// <list type="bullet">
/// <item>Commands of the local player (HUD, selection, hotkeys) are caught at the world's command gate and go into the
/// next turn batch instead of the world; <see cref="_Process"/> sends the batches (one per turn, empty ones too) with
/// an input delay adapted to the round trip (1-8 turns of 100 ms).</item>
/// <item>The simulation view may only step ticks of complete turns (<see cref="SimulationView.StopAtTick"/>); at the first
/// tick of a turn all players' commands are issued in canonical order (player, then sequence). Computer players and
/// scripts run on every peer from the same tick hooks, so their commands are never sent.</item>
/// <item>Every second each peer sends its <see cref="SimWorld.StateHash"/>; a mismatch is reported with tick and players
/// (log line <c>NET DESYNC</c> and a red banner).</item>
/// <item>A stall longer than a moment shows "Warte auf ..." with the missing players.</item>
/// <item>A player who leaves: the host announces from which turn their batches end (after the last one it received), and
/// their units stay passive from then on (no computer player takes over: replays stay exact).</item>
/// <item>Enter opens the chat; Tab picks who reads it, as the original's chat targets ("An alle", "An Verbündete", "An
/// Neutrale", "An %s"; Earth2150.exe 0x656B57): a line for some players reaches only their peers. The pause menu does not
/// pause the game in multiplayer (the others play on).</item>
/// </list>
/// Save games and replays record every human player's commands at the tick they run (GameSession treats commands
/// issued by <see cref="Feeding"/> as live input), so a multiplayer replay plays back alone.
/// </summary>
public partial class NetGame : Node
{
    /// <summary>State-hash exchange interval (ticks): every second of game time.</summary>
    public const int HashInterval = SimWorld.TicksPerSecond;
    private const double StallNoticeSeconds = 0.35;

    /// <summary>The running multiplayer game, or null.</summary>
    public static NetGame? Current { get; private set; }

    /// <summary>A multiplayer game is running (the pause menu then keeps the game going).</summary>
    public static bool Active => Current != null;

    /// <summary>True while a turn's commands are issued into the world (they are recorded as live input).</summary>
    public static bool Feeding { get; private set; }

    private NetSession _net = null!;
    private SimulationView _view = null!;
    private SimWorld _world = null!;
    private Func<Command, bool>? _innerGate;
    private bool _gateInstalled;
    private int _local;
    private double _delayClock;
    private double _stalled;
    private bool _finalHashSent;
    private readonly HashSet<int> _humans = [];
    private readonly Dictionary<int, string> _names = new();

    public LockstepScheduler Lockstep { get; private set; } = null!;
    public HashLedger Hashes { get; private set; } = null!;
    public SimWorld World => _world;
    public SimulationView View => _view;
    public NetSession Session => _net;
    public int LocalPlayer => _local;

    /// <summary>Input delay in turns (adapted every second).</summary>
    public int Delay { get; private set; }

    /// <summary>The first desync, or null.</summary>
    public HashMismatch? Desync { get; private set; }

    /// <summary>Optional end tick (tests): the view does not step past it, and the hash of that tick is exchanged.</summary>
    public int? StopAt { get; set; }

    /// <summary>Real seconds spent waiting for other players, and how often a wait began.</summary>
    public double StalledSeconds { get; private set; }
    public int Stalls { get; private set; }
    public int BatchesSent { get; private set; }
    public int BatchesReceived { get; private set; }
    public int CommandsSent { get; private set; }

    /// <summary>Game speed of this game (1; tests run faster). The view runs up to 1.5× this while catching up.</summary>
    public double BaseSpeed { get; set; } = 1;

    /// <summary>Real seconds spent catching up (this peer was more than a few turns behind the others).</summary>
    public double CatchUpSeconds { get; private set; }

    /// <summary>The players being waited for right now (empty while running).</summary>
    public IReadOnlyList<int> WaitingFor { get; private set; } = [];

    /// <summary>Called once per frame after the lockstep bookkeeping (the self-test's scripted player).</summary>
    public Action<NetGame>? FrameHook { get; set; }

    /// <summary>Creates the lockstep for a level Main just set up, if a network game was started; null otherwise.</summary>
    public static NetGame? Attach(Node host, SimWorld world, int localPlayer)
    {
        if (NetSession.Current is not { InGame: true, Started: { } start } net || host.GetNodeOrNull<SimulationView>("Simulation") is not { } view)
            return null;
        var game = new NetGame { Name = "NetGame", _net = net, _view = view, _world = world, _local = localPlayer };
        foreach (var player in start.Owners.Keys)
            game._humans.Add(player);
        game._humans.Add(localPlayer);
        game.Lockstep = new LockstepScheduler(game._humans, localPlayer, start.TurnTicks);
        game.Hashes = new HashLedger(game._humans);
        game.Delay = Math.Clamp(start.Delay, 1, 8);
        foreach (var player in game._humans)
            game._names[player] = net.PlayerName(player);
        if (start.Seed != NetSession.DefaultSeed)
            GD.PushWarning($"NET: the host's seed {start.Seed} differs from the level seed {NetSession.DefaultSeed}");
        host.AddChild(game);
        return game;
    }

    public override void _Ready()
    {
        Current = this;
        ProcessMode = ProcessModeEnum.Always;
        ProcessPriority = -100; // after NetSession (polling), before the simulation view
        // Wrap the gate GameSession's recorder installed (it records what passes; see Gate).
        _innerGate = _world.CommandGate;
        _world.CommandGate = Gate;
        _gateInstalled = true;
        _view.PreTick += OnPreTick;
        _net.Chat += OnChat;
        BuildUi();
        // The first batches (turns 0..delay) go out at once: no peer can step tick 0 before everyone's turn 0 is known.
        SendBatches();
        UpdateLimit();
        GD.Print($"NET game: player {_local} of {string.Join(", ", _humans.Select(p => $"P{p} {_names[p]}"))}, turn {Lockstep.TurnTicks} ticks, delay {Delay}");
    }

    public override void _ExitTree()
    {
        _view.PreTick -= OnPreTick;
        _net.Chat -= OnChat;
        if (_gateInstalled && _world.CommandGate == Gate)
            _world.CommandGate = _innerGate;
        if (Current == this)
            (Current, TextsBottom) = (null, 0);
        Feeding = false;
        // Leaving the game ends the session (the others see this player leave).
        if (_net.IsOpen)
            _net.Close();
    }

    // ------------------------------------------------------------------------------------------------ commands

    private bool Gate(Command command)
    {
        if (Feeding)
            return _innerGate?.Invoke(command) ?? true;
        if (command.Player == _local)
        {
            // The local player's orders run later on every peer (also any issued from a tick hook).
            if (!Lockstep.HasLeft(_local) && _net.IsOpen)
                Lockstep.Submit(command);
            return false;
        }

        if (_humans.Contains(command.Player))
        {
            // Another human's order may only come through their batches.
            GD.PushWarning($"NET: dropped a local {command.GetType().Name} for human player {command.Player}");
            return false;
        }

        return _innerGate?.Invoke(command) ?? true; // computer players, scripts
    }

    private void OnPreTick(SimWorld world)
    {
        if (Lockstep.IsTurnStart(world.Tick))
        {
            var turn = Lockstep.TurnOf(world.Tick);
            if (!Lockstep.IsComplete(turn))
            {
                // Must not happen: the view steps only up to the step limit.
                GD.PushError($"NET: tick {world.Tick} stepped with turn {turn} incomplete (waiting for {string.Join(", ", Lockstep.Missing(turn))})");
                return;
            }

            Feeding = true;
            try
            {
                foreach (var command in Lockstep.TakeTurn(turn))
                    world.Issue(command);
            }
            finally
            {
                Feeding = false;
            }
        }

        if (world.Tick % HashInterval == 0 && world.Tick > 0)
            ReportHash(world.Tick);
        if (world.Tick % (60 * SimWorld.TicksPerSecond) == 0 && world.Tick > 0)
            GD.Print($"NET sync at tick {world.Tick}: {Hashes.Matched} hash checks matched (last tick {Hashes.LastCompared}){(Desync != null ? ", DESYNC" : "")}, " +
                     $"{Lockstep.Executed} human commands, delay {Delay}, stalls {Stalls} ({StalledSeconds:0.0} s)");
        UpdateLimit();
    }

    private void ReportHash(int tick)
    {
        var hash = _world.StateHash();
        _net.SendGame(new HashMessage(_local, tick, hash));
        OnHash(_local, tick, hash);
    }

    private void OnHash(int player, int tick, ulong hash)
    {
        if (Hashes.Record(player, tick, hash) is { } mismatch)
            ReportDesync(mismatch);
    }

    private void ReportDesync(HashMismatch mismatch)
    {
        if (Desync == null)
        {
            Desync = mismatch;
            var players = string.Join(", ", mismatch.Hashes.OrderBy(h => h.Key).Select(h => $"{_names.GetValueOrDefault(h.Key, $"P{h.Key}")} (P{h.Key}) {Simulation.Replay.CommandLog.Hex(h.Value)}"));
            GD.PushError($"NET DESYNC at tick {mismatch.Tick}: {players}; deviating: {string.Join(", ", mismatch.Deviating.Select(p => $"P{p}"))}");
            _banner.Text = UiText.F("Nicht mehr synchron seit {0} (Tick {1}). Abweichung bei: {2}.", Persistence.SaveGame.FormatTime(mismatch.Tick),
                mismatch.Tick, string.Join(", ", mismatch.Deviating.Select(p => _names.GetValueOrDefault(p, $"P{p}"))));
            _banner.Visible = true;
        }
    }

    // ------------------------------------------------------------------------------------------------ frame

    public override void _Process(double delta)
    {
        foreach (var (message, _) in _net.TakeGameMessages())
        {
            switch (message)
            {
                case BatchMessage batch:
                    if (Lockstep.Receive(batch.Batch))
                        BatchesReceived++;
                    break;
                case HashMessage hash:
                    OnHash(hash.Player, hash.Tick, hash.Hash);
                    break;
                case LeftMessage left:
                    PlayerLeft(left.Player, left.FromTurn);
                    break;
            }
        }

        if (_net.IsHost)
        {
            foreach (var peer in _net.TakeLeftPeers())
            {
                foreach (var player in _net.Started!.Owners.Where(o => o.Value == peer).Select(o => o.Key))
                {
                    if (Lockstep.HasLeft(player))
                        continue;
                    var from = Lockstep.ReceivedThrough(player) + 1;
                    _net.SendGame(new LeftMessage(player, from));
                    PlayerLeft(player, from);
                }
            }
        }

        AdaptDelay(delta);
        SendBatches();
        UpdateLimit();
        CatchUp(delta);
        if (StopAt is { } stop && _world.Tick >= stop && !_finalHashSent)
        {
            _finalHashSent = true;
            ReportHash(_world.Tick);
        }

        UpdateStall(delta);
        FrameHook?.Invoke(this);
        UpdateUi(delta);
    }

    private void SendBatches()
    {
        if (!_net.IsOpen)
            return;
        foreach (var batch in Lockstep.Flush(Lockstep.TurnOf(_world.Tick), Delay))
        {
            _net.SendGame(new BatchMessage(batch));
            BatchesSent++;
            CommandsSent += batch.Commands.Count;
        }
    }

    /// <summary>
    /// A peer that fell behind (slower machine, a hitch, a late level load) would otherwise stay behind for good and make
    /// everyone else wait at every turn: while the others' batches are more than 3 turns ahead of what their delay
    /// explains, this view runs at 1.5× until it has caught up.
    /// </summary>
    private void CatchUp(double delta)
    {
        var turn = Lockstep.TurnOf(_world.Tick);
        var lead = int.MaxValue;
        foreach (var player in Lockstep.Players)
        {
            if (player != _local && Lockstep.Plays(player, turn))
                lead = Math.Min(lead, Lockstep.ReceivedThrough(player) - turn);
        }

        var behind = lead != int.MaxValue && lead > Delay + 3 && (StopAt is not { } stop || _world.Tick < stop);
        _view.TimeScale = behind ? BaseSpeed * 1.5 : BaseSpeed;
        if (behind)
            CatchUpSeconds += delta;
    }

    /// <summary>The view steps no further than the first incomplete turn (and the test end).</summary>
    private void UpdateLimit()
    {
        var limit = Lockstep.StepLimit(_world.Tick);
        _view.StopAtTick = StopAt is { } stop ? Math.Min(limit, stop) : limit;
    }

    /// <summary>
    /// Input delay from the round trip: the batch of a turn must reach everyone before they get there. One turn is
    /// 100 ms of game time (shorter in real time at higher game speed). Changes by one turn per second at most.
    /// </summary>
    private void AdaptDelay(double delta)
    {
        _delayClock += delta;
        if (_delayClock < 1.0)
            return;
        _delayClock = 0;
        var turnMs = Lockstep.TurnTicks * 1000.0 / SimWorld.TicksPerSecond / Math.Max(BaseSpeed, 1);
        var wanted = Math.Clamp((int)Math.Ceiling((_net.RoundTripMs() + 30) / turnMs), 1, 8);
        Delay += Math.Sign(wanted - Delay);
    }

    private void UpdateStall(double delta)
    {
        var turn = Lockstep.TurnOf(_world.Tick);
        var stalled = _view.StopAtTick is { } limit && _world.Tick >= limit && (StopAt is not { } stop || _world.Tick < stop) && _view.TimeScale > 0;
        if (stalled)
        {
            if (_stalled == 0)
                Stalls++;
            _stalled += delta;
            StalledSeconds += delta;
            WaitingFor = Lockstep.Missing(turn);
        }
        else
        {
            _stalled = 0;
            WaitingFor = [];
        }
    }

    private void PlayerLeft(int player, int fromTurn)
    {
        if (Lockstep.HasLeft(player))
            return;
        Lockstep.MarkLeft(player, fromTurn);
        if (Hashes.Remove(player) is { } mismatch)
            ReportDesync(mismatch);
        var name = _names.GetValueOrDefault(player, UiText.F("Spieler {0}", player + 1));
        GD.Print($"NET player {player} ({name}) left; their commands end before turn {fromTurn} (tick {fromTurn * Lockstep.TurnTicks})");
        AddChatLine(UiText.F("{0} hat das Spiel verlassen. Die Einheiten bleiben stehen.", name), HudStyle.Warn);
    }

    // ------------------------------------------------------------------------------------------------ UI

    private CanvasLayer _layer = null!;
    /// <summary>The names of the status, the waiting text and the banner (QA).</summary>
    public const string StatusName = "NetStatus", WaitingName = "NetWaiting", BannerName = "NetBanner";

    private Label _info = null!;
    private Label _waiting = null!;
    private Label _banner = null!;
    private VBoxContainer _chatLog = null!;
    private LineEdit _chatInput = null!;
    private Label _chatTo = null!;
    private int _chatTarget;
    private double _infoClock;
    private const float InfoY = 12, WaitingY = 64, BannerBelow = 36;
    private float _infoWidth;
    private string? _infoLanguage;
    private ResourceBar? _bar;
    private readonly List<(Label Label, double Age)> _chatLines = [];

    private static Label HudLabel(int size, Color color)
    {
        var label = new Label { Modulate = Colors.White, MouseFilter = Control.MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeConstantOverride("outline_size", 5);
        label.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.9f));
        return label;
    }

    private void BuildUi()
    {
        _layer = new CanvasLayer { Name = "NetLayer", Layer = 3 };
        AddChild(_layer);
        var root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _layer.AddChild(root);

        _info = HudLabel(13, HudStyle.TextDim);
        _info.Name = StatusName;
        _info.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        _info.HorizontalAlignment = HorizontalAlignment.Right;
        _info.GrowHorizontal = Control.GrowDirection.Begin;
        // Left of the compass and globe in the top-right corner.
        _info.OffsetLeft = -680;
        _info.OffsetRight = -176;
        _info.OffsetTop = InfoY;
        root.AddChild(_info);

        _waiting = HudLabel(22, HudStyle.Warn);
        _waiting.Name = WaitingName;
        _waiting.SetAnchorsPreset(Control.LayoutPreset.CenterTop);
        _waiting.HorizontalAlignment = HorizontalAlignment.Center;
        _waiting.GrowHorizontal = Control.GrowDirection.Both;
        _waiting.OffsetTop = WaitingY;
        _waiting.Visible = false;
        root.AddChild(_waiting);

        _banner = HudLabel(18, HudStyle.Bad);
        _banner.Name = BannerName;
        _banner.SetAnchorsPreset(Control.LayoutPreset.CenterTop);
        _banner.HorizontalAlignment = HorizontalAlignment.Center;
        _banner.GrowHorizontal = Control.GrowDirection.Both;
        _banner.OffsetTop = WaitingY + BannerBelow;
        _banner.Visible = false;
        root.AddChild(_banner);

        var chat = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        chat.AnchorTop = 0.38f;
        chat.AnchorBottom = 0.38f;
        chat.OffsetLeft = 16;
        chat.OffsetRight = 560;
        chat.AddThemeConstantOverride("separation", 2);
        root.AddChild(chat);
        _chatLog = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _chatLog.AddThemeConstantOverride("separation", 0);
        chat.AddChild(_chatLog);
        _chatInput = new LineEdit
        {
            Visible = false, PlaceholderText = UiText.L("Nachricht (Tab: Empfänger, Enter: senden, Esc: abbrechen)"), MaxLength = 200,
            CustomMinimumSize = new Vector2(400, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        _chatInput.TextSubmitted += SubmitChat;
        _chatInput.GuiInput += e =>
        {
            if (e is InputEventKey { Pressed: true, Keycode: Key.Escape })
            {
                CloseChat();
                _chatInput.AcceptEvent();
            }
            else if (e is InputEventKey { Pressed: true, Keycode: Key.Tab } tab)
            {
                NextChatTarget(tab.ShiftPressed ? -1 : 1);
                _chatInput.AcceptEvent();
            }
        };
        var inputRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(520, 0) };
        inputRow.AddThemeConstantOverride("separation", 6);
        _chatTo = HudLabel(15, HudStyle.Text);
        _chatTo.Visible = false;
        _chatTo.VerticalAlignment = VerticalAlignment.Center;
        inputRow.AddChild(_chatTo);
        inputRow.AddChild(_chatInput);
        chat.AddChild(inputRow);
    }

    /// <summary>
    /// Where the network game's texts end that stand where the HUD's toasts would: the status while it is lowered, the waiting
    /// text and the banner while they show; 0 without any of them. The toasts begin below.
    /// </summary>
    public static float TextsBottom { get; private set; }

    /// <summary>
    /// The texts keep below the top bar (UI/ResourceBar) and the F1 help while that is shown (it wraps left of the
    /// command card). The status at the top right stays in its corner unless the bar or its widest line reaches it. The waiting
    /// text and the banner come below the help and, where the status was lowered, below that. The status' widest text so far
    /// counts, so that a ping with one digit more does not move it back and forth.
    /// </summary>
    private void KeepBelowBar()
    {
        _bar ??= GetParent()?.GetNodeOrNull<ResourceBar>("Hud/ResourceBar");
        var size = _info.GetCombinedMinimumSize();
        _infoWidth = Mathf.Max(_infoWidth, size.X);
        var infoLeft = _info.GetViewportRect().Size.X + _info.OffsetRight - _infoWidth;
        var lowered = _bar != null && _bar.Covers(new Rect2(infoLeft, InfoY, _infoWidth, size.Y));
        var help = _bar is { HelpShown: true } shown ? shown.HelpBottom : 0;
        var info = lowered ? Mathf.Max(Mathf.Max(InfoY, HudStyle.TopEdge), help) : InfoY;
        if (_info.OffsetTop != info)
            _info.OffsetTop = info;
        var waiting = Mathf.Max(Mathf.Max(WaitingY, HudStyle.TopEdge), Mathf.Max(help, lowered ? info + size.Y : 0));
        if (_waiting.OffsetTop != waiting)
            (_waiting.OffsetTop, _banner.OffsetTop) = (waiting, waiting + BannerBelow);
        // The toasts begin below what stands in their way. One line of each text counts: both can hold text from another
        // player, which must not push the toasts off the screen.
        TextsBottom = Mathf.Max(lowered ? info + size.Y : 0, Mathf.Max(_waiting.Visible ? waiting + _waiting.GetLineHeight() : 0, _banner.Visible ? waiting + BannerBelow + _banner.GetLineHeight() : 0));
    }

    private void UpdateUi(double delta)
    {
        if (WaitingFor.Count > 0 && _stalled >= StallNoticeSeconds)
        {
            _waiting.Text = UiText.F("Warte auf {0} … ({1:0} s)", string.Join(", ", WaitingFor.Select(p => _names.GetValueOrDefault(p, UiText.F("Spieler {0}", p + 1)))), _stalled);
            _waiting.Visible = true;
        }
        else if (!_net.IsOpen)
        {
            _waiting.Text = _net.Problem is { } problem ? NetText.Show(problem) : UiText.L("Verbindung beendet.");
            _waiting.Visible = true;
        }
        else
        {
            _waiting.Visible = false;
        }

        KeepBelowBar();
        _infoClock += delta;
        if (_infoClock >= 0.5)
        {
            _infoClock = 0;
            if (_infoLanguage != UiText.Language)
                (_infoLanguage, _infoWidth) = (UiText.Language, 0); // the text below is the first one in this language
            var playing = _humans.Count(p => !Lockstep.HasLeft(p));
            _info.Text = UiText.P("Multiplayer · {0} Spieler · {1} · Ping {2} ms · Verzögerung {3} ms", "Multiplayer · {0} Spieler · {1} · Ping {2} ms · Verzögerung {3} ms", playing, playing, (_net.IsHost ? UiText.L("Host") : UiText.L("Gast")), _net.RoundTripMs(), Delay * Lockstep.TurnTicks * 1000 / SimWorld.TicksPerSecond);
        }

        for (var i = _chatLines.Count - 1; i >= 0; i--)
        {
            var (label, age) = _chatLines[i];
            age += delta;
            _chatLines[i] = (label, age);
            var alpha = _chatInput.Visible ? 1f : (float)Math.Clamp(12.0 - age, 0.0, 1.0);
            label.Modulate = Colors.White with { A = alpha };
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput || _chatInput.Visible)
            return;
        if (@event is InputEventKey { Pressed: true, Echo: false } key && key.Keycode is Key.Enter or Key.KpEnter)
        {
            _chatInput.Visible = true;
            _chatInput.Text = "";
            _chatInput.GrabFocus();
            _chatTo.Visible = true;
            NextChatTarget(0);
            // The camera polls its keys (WASD/arrows): hold it while typing.
            if (GetParent()?.GetNodeOrNull<Node>("RtsCamera") is { } camera)
                camera.ProcessMode = ProcessModeEnum.Disabled;
            GetViewport().SetInputAsHandled();
        }
    }

    private void SubmitChat(string text)
    {
        if (text.Trim().Length > 0)
            Say(text, _chatTarget);
        CloseChat();
    }

    /// <summary>Sends a chat line to one of <see cref="ChatTargets"/> (nothing when nobody would read it).</summary>
    public void Say(string text, int target)
    {
        var targets = ChatTargets();
        var mask = targets[Math.Clamp(target, 0, targets.Count - 1)].Mask;
        if (mask != 0)
            _net.Say(text, _local, mask);
    }

    /// <summary>
    /// Who can read a line: everyone, the players this one regards as allies or as neutral, or one human player (the
    /// original's order, 0x656B57). The masks hold human players only (computer players read no chat).
    /// </summary>
    public List<(string Label, int Mask)> ChatTargets()
    {
        var targets = new List<(string Label, int Mask)> { (Menu.MenuText.T("translateChatToAll", "An alle:", stripColon: false), ChatMessage.Everyone) };
        int allies = 0, neutral = 0;
        var others = _humans.Where(p => p != _local && !Lockstep.HasLeft(p)).Order().ToList();
        foreach (var player in others)
        {
            var relation = _world.RelationTowards(_local, player);
            if (relation == Simulation.Scripting.Relation.Ally)
                allies |= 1 << player;
            else if (relation == Simulation.Scripting.Relation.Neutral)
                neutral |= 1 << player;
        }

        targets.Add((Menu.MenuText.T("translateChatToAllies", "An Verbündete:", stripColon: false), allies));
        targets.Add((Menu.MenuText.T("translateChatToNeutral", "An Neutrale:", stripColon: false), neutral));
        foreach (var player in others)
        {
            var name = _names.GetValueOrDefault(player, UiText.F("Spieler {0}", player + 1));
            targets.Add((Menu.MenuText.T("translateChatToUser", "An %s:", stripColon: false, raw: true).Replace("%s", name).Trim(), 1 << player));
        }

        return targets;
    }

    /// <summary>
    /// Tab: the next target somebody would read (Shift+Tab: the one before); 0 keeps the current one while it has readers
    /// (relations change during the game), else "An alle".
    /// </summary>
    public void NextChatTarget(int step)
    {
        var targets = ChatTargets();
        var index = Math.Clamp(_chatTarget, 0, targets.Count - 1);
        if (step == 0)
        {
            if (targets[index].Mask == 0)
                index = 0;
        }
        else
        {
            for (var i = 1; i <= targets.Count; i++)
            {
                var candidate = ((index + step * i) % targets.Count + targets.Count) % targets.Count;
                if (targets[candidate].Mask != 0)
                {
                    index = candidate;
                    break;
                }
            }
        }

        _chatTarget = index;
        _chatTo.Text = targets[index].Label;
    }

    /// <summary>The chat target chosen now (an index into <see cref="ChatTargets"/>).</summary>
    public int ChatTargetIndex => _chatTarget;

    private void CloseChat()
    {
        _chatInput.ReleaseFocus();
        _chatInput.Visible = false;
        _chatTo.Visible = false;
        if (GetParent()?.GetNodeOrNull<Node>("RtsCamera") is { } camera)
            camera.ProcessMode = ProcessModeEnum.Inherit;
    }

    private void OnChat(ChatMessage chat)
    {
        // The host hears every line it passes on; a line for other players is not shown here.
        if (chat.Player >= 0 && !chat.IsFor(_local))
            return;
        if (chat.Player < 0)
            AddChatLine(NetText.Show(chat.Text), HudStyle.TextDim);
        else
            AddChatLine($"{_names.GetValueOrDefault(chat.Player, chat.Name)}{Readers(chat)}: {chat.Text}", GameAssets.PlayerColor(chat.Player).Lerp(Colors.White, 0.35f));
        ChatLinesShown++;
        GD.Print($"NET chat P{chat.Player} {chat.Name}{(chat.To == ChatMessage.Everyone ? "" : $" to 0x{chat.To:X}")}: {chat.Text}");
    }

    /// <summary>Chat lines shown in this game (the self-test counts the ones for allies).</summary>
    public int ChatLinesShown { get; private set; }

    /// <summary>" → Anna, Ben" for a line not meant for everyone (the human players it is for, its sender left out).</summary>
    private string Readers(ChatMessage chat)
    {
        if (chat.To == ChatMessage.Everyone)
            return "";
        var names = _humans.Where(p => p != chat.Player && chat.IsFor(p)).Order()
            .Select(p => p == _local ? UiText.L("Sie") : _names.GetValueOrDefault(p, UiText.F("Spieler {0}", p + 1)));
        return $" → {string.Join(", ", names)}";
    }

    private void AddChatLine(string text, Color color)
    {
        var label = HudLabel(15, color);
        label.Text = text;
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.CustomMinimumSize = new Vector2(520, 0);
        _chatLog.AddChild(label);
        _chatLines.Add((label, 0));
        while (_chatLines.Count > 8)
        {
            _chatLines[0].Label.QueueFree();
            _chatLines.RemoveAt(0);
        }
    }
}
