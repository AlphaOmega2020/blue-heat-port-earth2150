using Earth2150.AI;
using Earth2150.Campaigns;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Menu;
using Earth2150.Simulation;
using Earth2150.Simulation.Scripting;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The alliance window ("Verbündete", the original's in-game menu entry; its F5 "Allianzen zeigen", here
/// <see cref="KeyActions.Alliances"/>, and F6 "Verbündeten Credits geben", <see cref="KeyActions.GiveMoneyToAlly"/>). One
/// row per other player still in the game: colour, name, race and the original's status (Feind, Neutral, Verbündeter,
/// Warte), how that player regards the local one when it differs, and the choices "Verbündeter" (an offer), "Neutral" and
/// "Feind". An offer from that player shows "Annehmen" / "Ablehnen" on its row and, while the window is closed, as a card
/// at the top ("Nachricht von …"). Allies get "CR senden" with an amount (the original's 500, 1000, 2000 and 5000 or any
/// other) and "Einheit senden" for the selected vehicles, unless the game type forbids it (Arena: no units,
/// MoneyMoneyMoney: no credits).
/// <para>Everything goes to the simulation as commands (Simulation SimWorld.Diplomacy), so the lockstep, saves and
/// replays carry it. Changes that concern the local player become toasts and entries of the message history, with the
/// original's texts (translateDialogPlayerBecomeAlly …).</para>
/// <para>In a campaign game (two worlds, or a mission script) the window only shows the statuses, as the original offers
/// alliances and gifts in single-world games only (Earth2150.exe 0x48F7F0, 0x48D9C2).</para>
/// </summary>
public partial class DiplomacyPanel : CanvasLayer
{
    /// <summary>Above the message history (4), below the replay bar (6).</summary>
    public const int LayerIndex = 5;

    /// <summary>The original's amounts ("CR senden", 0x7466C0).</summary>
    public static readonly int[] PresetAmounts = [500, 1000, 2000, 5000];

    public static DiplomacyPanel? Current { get; private set; }

    public required SimulationView View { get; init; }
    public SelectionController? Selection { get; init; }
    public GameHud? Hud { get; init; }
    public int Player { get; init; }

    public bool IsOpen => _panel is { Visible: true };

    /// <summary>Whether diplomacy can change here: a skirmish or network game, live (not a campaign, a mission script or a replay).</summary>
    public bool CanAct =>
        CampaignWorlds.Current == null && Persistence.GameSession.Current is not { IsReplay: true } &&
        GetTree()?.CurrentScene?.GetNodeOrNull<MissionBridge>("Mission") is not { IsGameType: false };

    /// <summary>The card of an incoming offer (QA).</summary>
    public Control? RequestCard => _card;

    private SimWorld World => View.World!;

    private Control? _root;
    private PanelContainer? _panel;
    private VBoxContainer _rows = null!;
    private Label _footer = null!;
    private PanelContainer? _card;
    private Label _cardText = null!;
    private int _cardFrom = -1;
    private string _signature = "";
    private double _refreshClock;
    private int? _focusAmountOf;
    private (Vector2 Viewport, float Scale, Color Accent, string Language, int Keys) _builtFor;
    private readonly Dictionary<int, int> _amounts = new();
    private readonly Dictionary<int, SpinBox> _amountBoxes = new();

    public override void _EnterTree()
    {
        Layer = LayerIndex;
        Current = this;
    }

    public override void _Ready() => View.TickEvents += OnTickEvents;

    public override void _ExitTree()
    {
        View.TickEvents -= OnTickEvents;
        if (Current == this)
            Current = null;
    }

    // ------------------------------------------------------------------ opening and closing

    public void Toggle()
    {
        if (IsOpen)
            Close();
        else
            Open();
    }

    public void Open()
    {
        if (_panel == null)
            return;
        _panel.Visible = true;
        _signature = "";
    }

    public void Close()
    {
        if (_panel != null)
            _panel.Visible = false;
        _focusAmountOf = null;
        _signature = ""; // a pending offer shows its card again
    }

    /// <summary>The original's F6: the window, at the amount for the first ally (a toast when there is none).</summary>
    public void OpenGiveMoney()
    {
        var ally = OtherPlayers().FirstOrDefault(p => World.RelationTowards(Player, p) == Relation.Ally, -1);
        if (ally < 0)
        {
            Hud?.Toast(UiText.L("Keine Verbündeten"), HudStyle.Warn);
            return;
        }

        Open();
        _focusAmountOf = ally;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput || @event is not InputEventKey { Pressed: true, Echo: false } key || View.World == null)
            return;
        if (InputBindings.Is(KeyActions.Alliances, key))
            Toggle();
        else if (InputBindings.Is(KeyActions.GiveMoneyToAlly, key))
            OpenGiveMoney();
        else
            return;
        GetViewport().SetInputAsHandled();
    }

    /// <summary>Esc closes the window before anything else (the pause menu comes with the next Esc).</summary>
    public override void _Input(InputEvent @event)
    {
        if (!IsOpen || RunFlags.IgnoreInput)
            return;
        if (@event is InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.Escape } || @event.IsActionPressed("ui_cancel"))
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    // ------------------------------------------------------------------ orders

    /// <summary>Offers <paramref name="other"/> an alliance ("Verbündeter").</summary>
    public void OfferAlliance(int other) => Issue(new RequestAllianceCommand(Player, other));

    /// <summary>"Neutral" or "Feind" towards <paramref name="other"/>.</summary>
    public void Declare(int other, Relation relation) => Issue(new DeclareRelationCommand(Player, other, relation));

    /// <summary>"Annehmen" / "Ablehnen" of <paramref name="requester"/>'s offer.</summary>
    public void Answer(int requester, bool accept) => Issue(new AnswerAllianceCommand(Player, requester, accept));

    /// <summary>"CR senden": <paramref name="amount"/> credits to an ally.</summary>
    public void GiveMoney(int ally, int amount)
    {
        if (amount > 0)
            Issue(new GiveMoneyCommand(Player, ally, amount));
    }

    /// <summary>"Einheit senden": the selected vehicles that can be given to an ally.</summary>
    public void GiveSelectedUnits(int ally)
    {
        var ids = GiftableSelection();
        if (ids.Count > 0)
            Issue(new GiveUnitsCommand(Player, ally, ids));
    }

    private void Issue(Command command)
    {
        if (!CanAct || View.World is not { } world)
            return;
        world.Issue(command);
        _signature = "";
    }

    private List<int> GiftableSelection() =>
        Selection?.SelectedIds.Select(World.Find).Where(u => u != null && u.Owner == Player && World.IsGiftable(u)).Select(u => u!.Id).Order().ToList() ?? [];

    // ------------------------------------------------------------------ simulation events

    private void OnTickEvents(IReadOnlyList<SimEvent> events)
    {
        foreach (var e in events)
        {
            switch (e)
            {
                case AllianceRequested request when request.To == Player:
                    Tell(Lan("translateDialogAllianceRequest", "%s bietet eine Allianz an", request.From), HudStyle.Accent, HistoryTone.Info);
                    break;
                case AllianceRejected rejected when rejected.From == Player:
                    Tell(Lan("translateDialogAllianceRejected", "%s hat die Allianz abgelehnt", rejected.To), HudStyle.Warn, HistoryTone.Warn);
                    break;
                case RelationChanged changed when changed.Player == Player || changed.Other == Player:
                {
                    // Both sides hear of it, as in the original (0x48F790: kinds 0-2 to either player).
                    var other = changed.Player == Player ? changed.Other : changed.Player;
                    var (id, fallback, color, tone) = changed.Relation switch
                    {
                        Relation.Ally => ("translateDialogPlayerBecomeAlly", "%s ist jetzt verbündet", HudStyle.Good, HistoryTone.Good),
                        Relation.Neutral => ("translateDialogPlayerBecomeNeutral", "%s ist jetzt neutral", HudStyle.Warn, HistoryTone.Warn),
                        _ => ("translateDialogPlayerBecomeEnemy", "%s ist jetzt Feind", HudStyle.Bad, HistoryTone.Bad),
                    };
                    Tell(Lan(id, fallback, other), color, tone);
                    break;
                }

                case MoneyGiven money when money.To == Player:
                    Tell(UiText.F("{0} hat Ihnen {1} Credits gesendet.", PlayerName(money.From), UiText.Number(money.Amount)), HudStyle.Credits, HistoryTone.Credits);
                    break;
                case MoneyGiven money when money.From == Player:
                    Tell(UiText.F("{0} Credits an {1} gesendet.", UiText.Number(money.Amount), PlayerName(money.To)), HudStyle.Credits, HistoryTone.Credits);
                    break;
                case UnitsGiven units when units.To == Player:
                    Tell(UiText.P("{0} hat Ihnen {1} Einheit gesendet.", "{0} hat Ihnen {1} Einheiten gesendet.", units.UnitIds.Count, PlayerName(units.From),
                        units.UnitIds.Count), HudStyle.Good, HistoryTone.Good);
                    break;
                case UnitsGiven units when units.From == Player:
                    Selection?.Deselect(units.UnitIds);
                    Tell(UiText.P("{1} Einheit an {0} gesendet.", "{1} Einheiten an {0} gesendet.", units.UnitIds.Count, PlayerName(units.To), units.UnitIds.Count),
                        HudStyle.Good, HistoryTone.Good);
                    break;
                default:
                    continue;
            }

            _signature = "";
        }
    }

    private void Tell(string text, Color color, HistoryTone tone)
    {
        Hud?.Toast(text, color);
        HudMessageLog.Record(HistoryKind.Note, text, View.World, tone: tone);
    }

    /// <summary>An original text with the player's name for its %s (the port's German when the install lacks it).</summary>
    private string Lan(string id, string fallback, int player) => MenuText.T(id, fallback, raw: true).Replace("%s", PlayerName(player)).Trim();

    // ------------------------------------------------------------------ frame

    public override void _Process(double delta)
    {
        if (View.World == null)
            return;
        var viewport = GetViewport().GetVisibleRect().Size;
        var now = (viewport, HudStyle.Scale, HudStyle.Accent, UiText.Language, InputBindings.Map.Version);
        if (_root == null || now != _builtFor)
        {
            _builtFor = now;
            Build();
        }

        _refreshClock += delta;
        if (_refreshClock >= 0.2)
        {
            _refreshClock = 0;
            var signature = Signature();
            // Not while an amount is being typed: a rebuilt row would drop it.
            var typing = _amountBoxes.Values.Any(b => IsInstanceValid(b) && b.GetLineEdit().HasFocus());
            if (signature != _signature && !typing)
            {
                _signature = signature;
                if (IsOpen)
                    RefreshRows();
                RefreshCard();
            }
        }

        if (_focusAmountOf is { } focus && IsOpen && _amountBoxes.TryGetValue(focus, out var box) && IsInstanceValid(box))
        {
            box.GetLineEdit().GrabFocus();
            box.GetLineEdit().SelectAll();
            _focusAmountOf = null;
        }

        Layout(viewport);
    }

    /// <summary>What the rows show: relations both ways, offers, the players still in, whether there is money, the selection.</summary>
    private string Signature()
    {
        var world = World;
        var parts = new List<string> { CanAct ? "a" : "r", MoneyOf(Player) > 0 ? "m" : "0", GiftableSelection().Count.ToString() };
        foreach (var other in OtherPlayers())
            parts.Add($"{other}:{(int)world.StatusTowards(Player, other)}{(int)world.RelationTowards(other, Player)}{(world.HasAllianceRequest(other, Player) ? 1 : 0)}");
        return string.Join(';', parts);
    }

    /// <summary>A player's credits, read without creating its account (the presentation must not touch the simulation).</summary>
    private int MoneyOf(int player) => World.Players.FirstOrDefault(p => p.Id == player)?.Money ?? 0;

    /// <summary>The other players still in the game (something of theirs alive), by slot.</summary>
    private List<int> OtherPlayers()
    {
        var seen = new SortedSet<int>();
        foreach (var unit in World.Units)
        {
            if (unit.IsAlive && unit.Owner != Player && Simulation.Vision.VisionGrid.IsPlayer(unit.Owner))
                seen.Add(unit.Owner);
        }

        return seen.ToList();
    }

    // ------------------------------------------------------------------ widgets

    private void Build()
    {
        var open = IsOpen;
        _root?.QueueFree();
        _amountBoxes.Clear();
        _root = new Control { Name = "Root", MouseFilter = Control.MouseFilterEnum.Ignore, Theme = HudStyle.CreateTheme() };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        _panel = new PanelContainer { Name = "AlliancePanel", Visible = open, MouseFilter = Control.MouseFilterEnum.Stop, MouseForcePassScrollEvents = false };
        _panel.AddThemeStyleboxOverride("panel", HudStyle.Box(HudStyle.PanelBg with { A = 0.97f }, HudStyle.Accent with { A = 0.5f }, 1, 5, 10, topAccent: 2));
        _root.AddChild(_panel);
        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", HudStyle.Px(8));
        _panel.AddChild(column);

        var header = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        header.AddThemeConstantOverride("separation", HudStyle.Px(8));
        column.AddChild(header);
        var title = HudStyle.Label(MenuText.T("translateMenuGameAlliance", "Verbündete"), 17, HudStyle.Text, HudStyle.Medium);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        title.VerticalAlignment = VerticalAlignment.Center;
        header.AddChild(title);
        var close = new Button { Text = "✕", FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = HudStyle.Px(28, 26) };
        close.AddThemeFontSizeOverride("font_size", HudStyle.Px(13));
        var key = InputBindings.Label(KeyActions.Alliances);
        close.TooltipText = $"{MenuText.T("translateDialogButtonClose", "Schließen")} (Esc{(key.Length > 0 ? $" / {key}" : "")})";
        close.Pressed += Close;
        header.AddChild(close);

        var heads = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        heads.AddThemeConstantOverride("separation", HudStyle.Px(10));
        column.AddChild(heads);
        heads.AddChild(new Control { CustomMinimumSize = HudStyle.Px(12, 1), MouseFilter = Control.MouseFilterEnum.Ignore });
        heads.AddChild(Head(MenuText.T("translateAlliancePlayers", "Spieler"), 0, expand: true));
        heads.AddChild(Head(MenuText.T("translateAllianceRace", "Rasse"), 56));
        heads.AddChild(Head(MenuText.T("translateAllianceStatus", "Status"), 112));
        heads.AddChild(Head("", 3 * 104 + 2 * 4));

        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            FocusMode = Control.FocusModeEnum.None, MouseFilter = Control.MouseFilterEnum.Pass,
        };
        column.AddChild(scroll);
        _rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore };
        _rows.AddThemeConstantOverride("separation", HudStyle.Px(4));
        scroll.AddChild(_rows);

        _footer = HudStyle.Label("", 12.5f, HudStyle.TextFaint);
        _footer.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(_footer);

        BuildCard();
        _signature = "";
    }

    private static Label Head(string text, float width, bool expand = false)
    {
        var label = HudStyle.Label(text, 12.5f, HudStyle.TextFaint, HudStyle.Medium);
        label.CustomMinimumSize = new Vector2(HudStyle.Pxf(width), 0);
        if (expand)
            label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        return label;
    }

    /// <summary>The card of an incoming offer, at the top below the credits ("Nachricht von …: Möchten Sie sich mit mir verbünden?").</summary>
    private void BuildCard()
    {
        _card = new PanelContainer { Name = "AllianceRequestCard", Visible = false, MouseFilter = Control.MouseFilterEnum.Stop };
        _card.AddThemeStyleboxOverride("panel", HudStyle.Box(HudStyle.PanelBg with { A = 0.97f }, HudStyle.Accent with { A = 0.8f }, 1, 5, 10, topAccent: 2));
        _root!.AddChild(_card);
        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", HudStyle.Px(8));
        _card.AddChild(column);
        _cardText = HudStyle.Label("", 14.5f, HudStyle.Text);
        _cardText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _cardText.CustomMinimumSize = new Vector2(HudStyle.Pxf(380), 0);
        column.AddChild(_cardText);
        var buttons = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End };
        buttons.AddThemeConstantOverride("separation", HudStyle.Px(6));
        column.AddChild(buttons);
        var accept = Button(MenuText.T("translateAllianceAgree", "Annehmen"), 0, () => Answer(_cardFrom, accept: true));
        accept.Name = "Accept";
        buttons.AddChild(accept);
        var reject = Button(MenuText.T("translateAllianceReject", "Ablehnen"), 0, () => Answer(_cardFrom, accept: false));
        reject.Name = "Reject";
        buttons.AddChild(reject);
        var key = InputBindings.Label(KeyActions.Alliances);
        buttons.AddChild(Button(UiText.L("Allianzen …"), 0, Open, key.Length > 0 ? $"{MenuText.T("translateShortcutAlliances", "Allianzen")} ({key})" : null));
    }

    private void RefreshCard()
    {
        if (_card == null)
            return;
        var from = World.AllianceRequests.Where(r => r.To == Player && OtherPlayers().Contains(r.From)).Select(r => r.From).DefaultIfEmpty(-1).First();
        _cardFrom = from;
        _card.Visible = from >= 0 && !IsOpen && CanAct;
        if (from < 0)
            return;
        _cardText.Text = $"{MenuText.T("translateAllianceMessageFromPlayer", "Nachricht von", raw: true).Trim().TrimEnd(':')} {PlayerName(from)}: " +
                         MenuText.T("translateAllianceMessage", "Möchten Sie sich mit mir verbünden?", stripColon: false);
        _cardText.AddThemeColorOverride("font_color", HudStyle.Text);
    }

    private void RefreshRows()
    {
        foreach (var child in _rows.GetChildren())
        {
            _rows.RemoveChild(child);
            child.QueueFree();
        }

        _amountBoxes.Clear();
        var others = OtherPlayers();
        if (others.Count == 0)
            _rows.AddChild(HudStyle.Label(UiText.L("Keine anderen Spieler im Spiel."), 14, HudStyle.TextDim));
        foreach (var other in others)
            _rows.AddChild(Row(other));

        var world = World;
        var notes = new List<string>();
        if (!CanAct)
            notes.Add(UiText.L("Allianzen und Geschenke gibt es nur im Skirmish und im Multiplayer."));
        else
        {
            if (!world.AllowsGivingMoney(Player))
                notes.Add(UiText.L("Dieser Spieltyp erlaubt keine Credits an Verbündete."));
            if (!world.AllowsGivingUnits(Player))
                notes.Add(UiText.L("Dieser Spieltyp erlaubt keine Einheiten an Verbündete."));
            notes.Add(UiText.L("Verbündete teilen ihre Sicht und kämpfen nicht gegeneinander; Neutrale greifen nicht an, teilen aber keine Sicht. Eine Allianz braucht die Zustimmung des anderen."));
        }

        _footer.Text = string.Join("\n", notes);
    }

    private Control Row(int other)
    {
        var world = World;
        var status = world.StatusTowards(Player, other);
        var theirs = world.RelationTowards(other, Player);
        var mine = world.RelationTowards(Player, other);
        var offered = world.HasAllianceRequest(other, Player);
        var computer = world.IsComputerPlayer(other);
        var act = CanAct;

        var row = new PanelContainer { Name = $"Player{other}", MouseFilter = Control.MouseFilterEnum.Pass };
        row.AddThemeStyleboxOverride("panel", HudStyle.Box(new Color(1, 1, 1, offered ? 0.07f : 0.035f), offered ? HudStyle.Accent with { A = 0.6f } : Colors.Transparent,
            offered ? 1 : 0, 3, 6));
        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", HudStyle.Px(6));
        row.AddChild(column);

        var line = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        line.AddThemeConstantOverride("separation", HudStyle.Px(10));
        column.AddChild(line);
        var swatch = new ColorRect { Color = ColorOf(other), CustomMinimumSize = HudStyle.Px(12, 12), MouseFilter = Control.MouseFilterEnum.Ignore,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        line.AddChild(swatch);
        var name = HudStyle.Label(PlayerName(other) + (computer ? $"  ({UiText.L("Computer")})" : ""), 14.5f, HudStyle.Text, HudStyle.Medium);
        name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        name.ClipText = true;
        name.VerticalAlignment = VerticalAlignment.Center;
        line.AddChild(name);
        var race = HudStyle.Label(SkirmishAI.FactionOf(world, other) is { } faction ? MenuStyle.FactionShort(faction) : "", 13.5f, HudStyle.TextDim);
        race.CustomMinimumSize = new Vector2(HudStyle.Pxf(56), 0);
        race.VerticalAlignment = VerticalAlignment.Center;
        line.AddChild(race);

        var statusBox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(HudStyle.Pxf(112), 0) };
        statusBox.AddThemeConstantOverride("separation", 0);
        line.AddChild(statusBox);
        statusBox.AddChild(HudStyle.Label(StatusText(status), 14, StatusColor(status), HudStyle.Medium));
        // Relations are one-sided: how the other one regards the player, when it is not the same.
        if (theirs != mine)
            statusBox.AddChild(HudStyle.Label(UiText.F("Ihnen gegenüber: {0}", StatusText(Status(theirs))), 11.5f, StatusColor(Status(theirs)) * new Color(1, 1, 1, 0.85f)));

        var choices = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        choices.AddThemeConstantOverride("separation", HudStyle.Px(4));
        line.AddChild(choices);
        var allyTip = status == DiplomaticStatus.Waiting ? UiText.L("Das Angebot wartet auf die Antwort.")
            : mine == Relation.Ally ? UiText.L("Bereits verbündet.")
            : computer ? UiText.L("Eine Allianz anbieten. Computerspieler antworten sofort; wie im Original lehnen sie Angebote von Menschen ab, solange ihr Skript es nicht anders bestimmt.")
            : UiText.L("Eine Allianz anbieten: der andere Spieler nimmt sie an oder lehnt sie ab.");
        choices.AddChild(Choice(MenuText.T("translateDialogAllianceAlly", "Verbündeter"), status is DiplomaticStatus.Ally or DiplomaticStatus.Waiting,
            act && status is not (DiplomaticStatus.Ally or DiplomaticStatus.Waiting), () => OfferAlliance(other), allyTip, $"Ally{other}"));
        choices.AddChild(Choice(MenuText.T("translateDialogAllianceNeutral", "Neutraler"), mine == Relation.Neutral, act && mine != Relation.Neutral,
            () => Declare(other, Relation.Neutral),
            mine == Relation.Ally ? UiText.L("Beendet die Allianz: beide sind dann neutral.") : UiText.L("Nicht mehr angreifen. Neutrale teilen keine Sicht."), $"Neutral{other}"));
        choices.AddChild(Choice(MenuText.T("translateDialogAllianceEnemy", "Feind"), mine == Relation.Enemy, act && mine != Relation.Enemy,
            () => Declare(other, Relation.Enemy),
            mine == Relation.Ally ? UiText.L("Beendet die Allianz: beide sind dann Feinde.") : UiText.L("Diesen Spieler wieder angreifen."), $"Enemy{other}"));

        if (offered)
        {
            var offer = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            offer.AddThemeConstantOverride("separation", HudStyle.Px(6));
            column.AddChild(offer);
            var text = HudStyle.Label(Lan("translateDialogAllianceRequest", "%s bietet eine Allianz an", other), 13.5f, HudStyle.Accent.Lightened(0.25f));
            text.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            text.VerticalAlignment = VerticalAlignment.Center;
            offer.AddChild(text);
            var accept = Button(MenuText.T("translateAllianceAgree", "Annehmen"), 104, () => Answer(other, accept: true));
            accept.Name = $"Accept{other}";
            accept.Disabled = !act;
            offer.AddChild(accept);
            var reject = Button(MenuText.T("translateAllianceReject", "Ablehnen"), 104, () => Answer(other, accept: false));
            reject.Name = $"Reject{other}";
            reject.Disabled = !act;
            offer.AddChild(reject);
        }

        if (mine == Relation.Ally)
            column.AddChild(GiftLine(other, act));
        return row;
    }

    /// <summary>"CR senden" with an amount and "Einheit senden" for an ally.</summary>
    private Control GiftLine(int ally, bool act)
    {
        var world = World;
        var line = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        line.AddThemeConstantOverride("separation", HudStyle.Px(4));
        line.AddChild(new Control { CustomMinimumSize = HudStyle.Px(12, 1), MouseFilter = Control.MouseFilterEnum.Ignore });

        var money = MoneyOf(Player);
        var moneyAllowed = world.AllowsGivingMoney(Player);
        var amount = _amounts.GetValueOrDefault(ally, 1000);
        var box = new SpinBox
        {
            Name = $"Amount{ally}", MinValue = 0, MaxValue = 1_000_000, Step = 100, Value = amount, Rounded = true, Format = "%d CR",
            CustomMinimumSize = new Vector2(HudStyle.Pxf(120), 0), Editable = act && moneyAllowed,
            TooltipText = MenuText.T("translateDialogGiveMoneyToAlly", "Credits an Verbündete"),
        };
        box.GetLineEdit().AddThemeFontSizeOverride("font_size", HudStyle.Px(13));
        box.ValueChanged += v => _amounts[ally] = (int)v;
        _amountBoxes[ally] = box;
        line.AddChild(box);
        foreach (var preset in PresetAmounts)
        {
            var button = Button(UiText.Number(preset), 0, () =>
            {
                _amounts[ally] = preset;
                box.Value = preset;
            });
            button.Disabled = !act || !moneyAllowed;
            line.AddChild(button);
        }

        var send = Button(MenuText.T("translateCommandGiveMoney", "CR senden"), 0, () => GiveMoney(ally, (int)box.Value),
            !moneyAllowed ? UiText.L("Dieser Spieltyp erlaubt keine Credits an Verbündete.")
            : MenuText.T("translateCommandGiveMoneyDescription", "Credits an den Verbündeten senden.") + "\n" + UiText.F("Höchstens so viel, wie Sie haben ({0} CR).", UiText.Number(money)));
        send.Name = $"GiveMoney{ally}";
        send.Disabled = !act || !moneyAllowed || money <= 0;
        line.AddChild(send);

        line.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });
        var unitsAllowed = world.AllowsGivingUnits(Player);
        var count = GiftableSelection().Count;
        var give = Button(count > 0 ? $"{MenuText.T("translateCommandGiveUnits", "Einheit senden")} ({count})" : MenuText.T("translateCommandGiveUnits", "Einheit senden"), 0,
            () => GiveSelectedUnits(ally),
            !unitsAllowed ? UiText.L("Dieser Spieltyp erlaubt keine Einheiten an Verbündete.")
            : MenuText.T("translateCommandGiveUnitsDescription", "Ausgewählte Einheiten dem Verbündeten übergeben.") + "\n" +
              UiText.L("Die ausgewählten eigenen Fahrzeuge; Gebäude lassen sich nicht übergeben."));
        give.Name = $"GiveUnits{ally}";
        give.Disabled = !act || !unitsAllowed || count == 0;
        line.AddChild(give);
        return line;
    }

    private static Button Button(string text, float width, Action pressed, string? tooltip = null)
    {
        var button = new Button
        {
            Text = text, FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = new Vector2(HudStyle.Pxf(width), HudStyle.Pxf(28)),
            TooltipText = tooltip ?? "", MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };
        button.AddThemeFontSizeOverride("font_size", HudStyle.Px(13));
        button.Pressed += pressed;
        return button;
    }

    /// <summary>One of "Verbündeter" / "Neutral" / "Feind": the current one lit, the others a click away.</summary>
    private static Button Choice(string text, bool current, bool enabled, Action pressed, string tooltip, string name)
    {
        var button = Button(text, 104, pressed, tooltip);
        button.Name = name;
        button.Disabled = !enabled;
        if (current)
        {
            button.AddThemeStyleboxOverride("disabled", HudStyle.Box(HudStyle.Accent with { A = 0.28f }, HudStyle.Accent, 1, 4, 4));
            button.AddThemeColorOverride("font_disabled_color", HudStyle.Text);
        }

        return button;
    }

    /// <summary>Centred near the top, as wide as its rows (at most the screen).</summary>
    private void Layout(Vector2 viewport)
    {
        // Below the HUD's toasts (GameHud: they begin under the F1 help), four of them at most, so the window's own messages stay readable.
        var top = Mathf.Max(Mathf.Max(HudStyle.Pxf(236), 220), Hud?.ToastsBottom ?? 0);
        if (_card is { Visible: true } card)
        {
            var size = card.GetCombinedMinimumSize();
            card.Size = size;
            card.Position = new Vector2((viewport.X - size.X) / 2, top);
        }

        if (_panel is not { Visible: true } panel)
            return;
        var width = Mathf.Min(HudStyle.Pxf(820), viewport.X - 32);
        var content = panel.GetCombinedMinimumSize().Y + _rows.GetCombinedMinimumSize().Y + HudStyle.Pxf(6);
        var height = Mathf.Clamp(content, HudStyle.Pxf(160), Mathf.Max(viewport.Y - top - HudStyle.Pxf(150), HudStyle.Pxf(160)));
        panel.Size = new Vector2(width, height);
        panel.Position = new Vector2((viewport.X - width) / 2, top);
    }

    // ------------------------------------------------------------------ texts

    private static DiplomaticStatus Status(Relation relation) => relation switch
    {
        Relation.Ally => DiplomaticStatus.Ally,
        Relation.Neutral => DiplomaticStatus.Neutral,
        _ => DiplomaticStatus.Enemy,
    };

    /// <summary>The original's status words (translateAllianceStatus*).</summary>
    public static string StatusText(DiplomaticStatus status) => status switch
    {
        DiplomaticStatus.Ally => MenuText.T("translateAllianceStatusAlly", "Verbündeter"),
        DiplomaticStatus.Neutral => MenuText.T("translateAllianceStatusNeutral", "Neutraler"),
        DiplomaticStatus.Waiting => MenuText.T("translateAllianceStatusWaiting", "Warte"),
        _ => MenuText.T("translateAllianceStatusEnemy", "Feind"),
    };

    private static Color StatusColor(DiplomaticStatus status) => status switch
    {
        DiplomaticStatus.Ally => HudStyle.Good,
        DiplomaticStatus.Neutral => HudStyle.Warn,
        DiplomaticStatus.Waiting => HudStyle.Accent.Lightened(0.2f),
        _ => HudStyle.Bad,
    };

    /// <summary>A player's name: a script's SetName, the network player, the skirmish setup's name, else "Spieler N".</summary>
    public string PlayerName(int player)
    {
        if (View.World?.ScriptingIfPresent?.Players.FirstOrDefault(p => p.Player == player)?.Name is { Length: > 0 } scripted)
            return scripted.StartsWith("translate", StringComparison.Ordinal) ? MenuText.T(scripted, scripted) : scripted;
        if (Net.NetSession.Current is { InGame: true } net && net.HumanPlayers.Contains(player))
            return net.PlayerName(player);
        if (GameLaunch.Current?.Skirmish?.Slot(player) is { Name.Length: > 0 } slot)
            return slot.Name!;
        return UiText.F("Spieler {0}", player + 1);
    }

    private static Color ColorOf(int player)
    {
        try
        {
            return GameAssets.Files != null ? GameAssets.PlayerColor(player) : HudStyle.TextDim;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or InvalidDataException)
        {
            return HudStyle.TextDim;
        }
    }
}
