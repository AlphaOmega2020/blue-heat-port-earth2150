using Earth2150.AI;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Simulation.Net;
using Godot;

namespace Earth2150.Net;

/// <summary>
/// Main menu "Mehrspieler": host or join a game, then the lobby (see <see cref="NetSession"/>).
/// <list type="bullet">
/// <item>Connect view: player name; host on a port (default 2150, loopback only unless "Im LAN spielen" is ticked);
/// join an address "IP:Port".</item>
/// <item>Lobby: the skirmish slot table (start position, name, controller, faction, colour, team). Every human takes a
/// start position ("Platz nehmen" on a free one) and sets their own faction, colour and team; the host also sets the
/// map, credits, fog of war and the computer and open slots, and starts the game for everyone. A chat runs alongside.</item>
/// </list>
/// Debug: <c>--menu-demo=lobby</c> hosts on <c>--net-port</c> (default 21507) at once, <c>--menu-demo=lobby-join</c> joins
/// 127.0.0.1 on that port (hidden screenshot runs).
/// </summary>
public partial class LobbyPage : Control
{
    public Action? OnBack { get; set; }
    public Action<GameLaunch>? OnStart { get; set; }

    private static readonly ParFaction[] Factions = [ParFaction.ED, ParFaction.UCS, ParFaction.LC];
    private static string _name = UiText.L("Spieler");
    private static string _address = "127.0.0.1:2150";
    private static int _port = NetSession.DefaultPort;
    private static bool _lan;

    private readonly Color _accent = MenuStyle.Neutral;
    private PageFrame _frame = null!;
    private Control _content = null!;
    private Label _status = null!;
    private Button? _start;
    private VBoxContainer? _chatLog;
    private NetSession? _session;
    private bool _dirty = true;
    private int _autostart = OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--net-autostart=", StringComparison.Ordinal)) is { } a &&
                             int.TryParse(a["--net-autostart=".Length..], out var n) ? n : 0;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        Theme = MenuStyle.CreateTheme(_accent);
        _frame = PageFrame.Build(this, MenuText.T("translateSettingsTabNetwork", "Netzwerk"), MenuText.T("translateMainMenuMultiplayer", "Multiplayer"), _accent);
        _content = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        _frame.Body.AddChild(_content);
        _frame.Footer.AddChild(MenuWidgets.Button(MenuText.T("translateGameMenuBack", "Zurück"), Back, minWidth: 160));
        _frame.Footer.AddChild(MenuWidgets.Expander());
        _status = MenuWidgets.Text("", 14, MenuStyle.Warn, align: HorizontalAlignment.Right);
        _frame.Footer.AddChild(_status);
        _start = MenuWidgets.Button(MenuText.T("translateMultiplayerStartGame", "Spiel starten"), StartGame, MenuStyle.FactionAccent(ParFaction.UCS).Lerp(_accent, 0.5f),
            primary: true, minWidth: 260);
        _frame.Footer.AddChild(_start);

        _live++;
        Adopt(NetSession.Current);
        var args = OS.GetCmdlineUserArgs();
        var demo = args.FirstOrDefault(a => a.StartsWith("--menu-demo=", StringComparison.Ordinal))?["--menu-demo=".Length..];
        var port = args.FirstOrDefault(a => a.StartsWith("--net-port=", StringComparison.Ordinal)) is { } p && int.TryParse(p["--net-port=".Length..], out var parsed) ? parsed : 21507;
        if (demo == "lobby" && _session == null)
        {
            _port = port;
            _name = "Host";
            Host();
        }
        else if (demo == "lobby-join" && _session == null)
        {
            _address = $"127.0.0.1:{port}";
            _name = "Gast";
            Callable.From(Join).CallDeferred();
        }
    }

    public override void _ExitTree()
    {
        Adopt(null, keep: true);
        _live--;
        // Leaving the page (Back, Esc) leaves the lobby; starting the game keeps the session, and so does rebuilding
        // the menu for another UI scale (a new page is open by the time this runs).
        if (_leaving && NetSession.Current is { InGame: false } session)
        {
            Callable.From(() =>
            {
                if (_live == 0 && NetSession.Current == session && !session.InGame)
                    session.Close();
            }).CallDeferred();
        }
    }

    private bool _leaving = true;
    private static int _live;

    private void Adopt(NetSession? session, bool keep = false)
    {
        if (_session != null)
        {
            _session.Changed -= OnChanged;
            _session.Chat -= OnChat;
        }

        _session = session;
        if (_session != null)
        {
            _session.Changed += OnChanged;
            _session.Chat += OnChat;
            _session.Launcher = launch =>
            {
                _leaving = false;
                (OnStart ?? (l => GameLaunch.Start(GetTree(), l)))(launch);
            };
        }

        if (!keep)
            _dirty = true;
    }

    private void OnChanged() => _dirty = true;

    public override void _Process(double delta)
    {
        if (_session != null && !_session.IsOpen)
        {
            var problem = _session.Problem;
            Adopt(null);
            _status.Text = problem != null ? NetText.Show(problem) : "";
        }

        if (_dirty)
        {
            _dirty = false;
            Rebuild();
        }

        // --net-autostart=N (hidden test runs): the host starts once N humans are in the lobby.
        if (_session is { IsHost: true, InGame: false } host && _autostart > 0 && host.Owners.Count >= _autostart && host.CanStart() == null)
        {
            _autostart = 0;
            host.StartGame();
        }
    }

    private void Back()
    {
        if (_session != null)
        {
            _session.Close();
            Adopt(null);
            _status.Text = "";
            return;
        }

        OnBack?.Invoke();
    }

    private void Rebuild()
    {
        foreach (var child in _content.GetChildren())
            child.QueueFree();
        _chatLog = null;
        if (_session is { Joined: true, Settings: not null } session)
            BuildLobby(session);
        else if (_session != null)
            BuildConnecting(_session);
        else
            BuildConnect();
    }

    // ------------------------------------------------------------------ connect

    private void BuildConnect()
    {
        _frame.Title.Text = MenuText.T("translateMainMenuMultiplayer", "Multiplayer").ToUpperInvariant();
        _start!.Visible = false;
        var center = new CenterContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _content.AddChild(center);
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(MenuStyle.Px(720), 0) };
        column.AddThemeConstantOverride("separation", MenuStyle.Px(12));
        center.AddChild(column);

        var name = new LineEdit { Text = _name, MaxLength = NetSession.MaxNameLength, CustomMinimumSize = new Vector2(MenuStyle.Px(320), MenuStyle.Px(38)) };
        name.TextChanged += t => _name = t;
        column.AddChild(MenuWidgets.Row(MenuText.T("translateEarthNetUserName", "Spielername"), name, labelWidth: 220));
        column.AddChild(MenuWidgets.Spacer(10));

        column.AddChild(MenuWidgets.Section(UiText.L("Spiel eröffnen"), _accent));
        var port = new SpinBox { MinValue = 1024, MaxValue = 65535, Value = _port, Step = 1, CustomMinimumSize = new Vector2(MenuStyle.Px(160), MenuStyle.Px(38)) };
        port.ValueChanged += v => _port = (int)v;
        column.AddChild(MenuWidgets.Row(UiText.L("Port"), port, labelWidth: 220));
        var lan = new CheckBox { Text = UiText.L("Im LAN spielen"), ButtonPressed = _lan };
        lan.Toggled += on => _lan = on;
        column.AddChild(MenuWidgets.Row(UiText.L("Erreichbarkeit"), lan, labelWidth: 220));
        var hint = MenuWidgets.Text(UiText.L("Ohne LAN nur auf diesem PC (127.0.0.1). Im LAN fragt Windows beim ersten Mal nach einer Firewall-Freigabe."), 13, MenuStyle.TextFaint);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(hint);
        var hostButton = MenuWidgets.Button(UiText.L("Spiel eröffnen"), Host, _accent, primary: true, minWidth: 260);
        hostButton.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        column.AddChild(hostButton);
        column.AddChild(MenuWidgets.Spacer(10));

        column.AddChild(MenuWidgets.Section(UiText.L("Spiel beitreten"), _accent));
        var address = new LineEdit { Text = _address, PlaceholderText = "IP:Port", CustomMinimumSize = new Vector2(MenuStyle.Px(320), MenuStyle.Px(38)) };
        address.TextChanged += t => _address = t;
        address.TextSubmitted += _ => Join();
        column.AddChild(MenuWidgets.Row(UiText.L("Adresse des Hosts"), address, labelWidth: 220));
        var joinButton = MenuWidgets.Button(UiText.L("Beitreten"), Join, _accent, primary: true, minWidth: 260);
        joinButton.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        column.AddChild(joinButton);
    }

    private void BuildConnecting(NetSession session)
    {
        _start!.Visible = false;
        var center = new CenterContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _content.AddChild(center);
        center.AddChild(MenuWidgets.Text(UiText.F("Verbinde mit {0} …", session.Endpoint), 22, MenuStyle.TextDim));
    }

    private void Host()
    {
        var session = NetSession.Host(GetTree(), _port, _lan, NameOrDefault(), out var error);
        if (session == null)
        {
            _status.Text = error ?? "";
            return;
        }

        var map = LevelCatalog.Find(SkirmishPage.Last?.LevelId ?? "_Skirmish8") ?? LevelCatalog.Skirmish.FirstOrDefault();
        if (map == null)
        {
            session.Close(UiText.L("Keine Skirmish-Karten gefunden."));
            _status.Text = UiText.L("Keine Skirmish-Karten gefunden.");
            return;
        }

        ChatHistory.Clear();
        Adopt(session);
        session.SetSettings(DefaultSettings(map));
        _status.Text = "";
    }

    private void Join()
    {
        var text = _address.Trim();
        var port = NetSession.DefaultPort;
        var host = text;
        var colon = text.LastIndexOf(':');
        if (colon > 0 && int.TryParse(text[(colon + 1)..], out var parsed))
        {
            host = text[..colon];
            port = parsed;
        }

        if (host.Length == 0)
        {
            _status.Text = UiText.L("Bitte die Adresse des Hosts angeben.");
            return;
        }

        var session = NetSession.Join(GetTree(), host, port, NameOrDefault(), out var error);
        if (session == null)
        {
            _status.Text = error ?? "";
            return;
        }

        ChatHistory.Clear();
        Adopt(session);
        _status.Text = "";
    }

    private static string NameOrDefault() => string.IsNullOrWhiteSpace(_name) ? UiText.L("Spieler") : _name.Trim();

    /// <summary>A fresh setup on a map: the host on the first start position, computer players (Mittel) elsewhere.</summary>
    private static SkirmishSettings DefaultSettings(MapInfo map, SkirmishSettings? previous = null)
    {
        var slots = map.StartPositions.Select((p, i) => new SkirmishSlot(p.Index, i == 0 ? SlotController.Human : SlotController.Computer,
            p.Race is >= 1 and <= 3 ? (ParFaction)p.Race : ParFaction.ED, p.Index % MenuIcons.PlayerColors, 0, AiDifficulty.Normal)).ToList();
        var settings = new SkirmishSettings(map.Id, slots[0].Player, slots, previous?.StartingMoney ?? SkirmishSettings.DefaultMoney, previous?.Fog ?? true)
        {
            UnitLimit = GameSettings.OriginalUnitLimit, // the host's option; the start message carries it to every peer
            // The host's length of day, fixed for the match (a client option must not change shared rules mid-match): Main applies and locks it.
            DayLengthTicks = GameSettings.WantedDayLengthTicks,
            // The game type stays when the map changes (default: Kill'em all, Scripts\Gametypes\HarvestAndKill).
            GameType = previous?.GameType ?? SkirmishPage.Last?.GameType, GameOptions = previous?.GameType != null ? previous.GameOptions : SkirmishPage.Last?.GameOptions,
        };
        // A game type's unit-limit choice decides the original's unit limit; the start message carries it to every peer.
        return GameTypeSetup.ApplyUnitLimit(GameTypeSetup.Ensure(settings, multiplayer: true));
    }

    // ------------------------------------------------------------------ lobby

    private void BuildLobby(NetSession session)
    {
        var settings = session.Settings!;
        var map = LevelCatalog.Find(settings.LevelId);
        _frame.Title.Text = session.IsHost ? "LOBBY · HOST" : "LOBBY";
        var split = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        split.AddThemeConstantOverride("separation", MenuStyle.Px(24));
        _content.AddChild(split);

        // Map and options.
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(MenuStyle.Px(400), 0) };
        left.AddThemeConstantOverride("separation", MenuStyle.Px(10));
        split.AddChild(left);
        left.AddChild(MenuWidgets.Section(MenuText.T("translateInterfaceBarMap", "Karte"), _accent));
        if (session.IsHost)
        {
            var maps = LevelCatalog.Skirmish;
            var index = Math.Max(0, maps.ToList().FindIndex(m => string.Equals(m.Id, settings.LevelId, StringComparison.OrdinalIgnoreCase)));
            var picker = MenuWidgets.Options(maps.Select(m => $"{m.Name}  ({m.StartPositions.Count})"), index,
                i => session.SetSettings(DefaultSettings(maps[i], session.Settings)));
            picker.CustomMinimumSize = new Vector2(MenuStyle.Px(400), MenuStyle.Px(38));
            left.AddChild(picker);
        }
        else
        {
            left.AddChild(MenuWidgets.Text(map?.Name ?? settings.LevelId, 24, MenuStyle.Text, MenuStyle.Tracked(400, 1f)));
        }

        var preview = new MapPreview { CustomMinimumSize = MenuStyle.Px(400, 400), Accent = _accent };
        left.AddChild(preview);
        preview.SetMap(map);
        if (map != null)
        {
            preview.Markers = map.StartPositions.Select(p =>
            {
                var i = settings.Slots.ToList().FindIndex(s => s.Player == p.Index);
                var slot = i >= 0 ? settings.Slots[i] : null;
                return new PreviewMarker(p.StartX, p.StartY, MenuIcons.PlayerColor(slot?.Color ?? p.Index), (i + 1).ToString(),
                    Highlight: slot?.IsHuman == true, Dimmed: slot == null || !slot.IsActive);
            }).ToList();
        }

        // With a game type the options go under the players (BuildGameOptions); without (no game types in the archives)
        // the port's own start credits stay here.
        var hasGameType = GameTypeSetup.Find(settings.GameType) != null;
        if (!hasGameType)
            left.AddChild(MenuWidgets.Section(MenuText.T("translateMultiplayerGameOptions", "Spiel-Optionen"), _accent));
        if (!hasGameType && session.IsHost)
        {
            var moneyIndex = Math.Max(0, Array.IndexOf(SkirmishSettings.MoneyOptions, settings.StartingMoney));
            left.AddChild(MenuWidgets.Row(MenuText.T("translateGameMenuStartingMoney", "Startcredits"),
                MenuWidgets.Options(SkirmishSettings.MoneyOptions.Select(m => UiText.F("{0} CR", MenuText.Number(m))), moneyIndex,
                    i => session.SetSettings(session.Settings! with { StartingMoney = SkirmishSettings.MoneyOptions[i] })), labelWidth: 170));
            left.AddChild(MenuWidgets.Row(UiText.L("Nebel des Krieges"), MenuWidgets.Options([UiText.L("An"), UiText.L("Aus")], settings.Fog ? 0 : 1,
                i => session.SetSettings(session.Settings! with { Fog = i == 0 })), labelWidth: 170));
        }
        else if (!hasGameType)
        {
            left.AddChild(MenuWidgets.Text(settings.Fog
                ? UiText.F("Startcredits: {0} CR   ·   Nebel des Krieges: an", MenuText.Number(settings.StartingMoney))
                : UiText.F("Startcredits: {0} CR   ·   Nebel des Krieges: aus", MenuText.Number(settings.StartingMoney)), 15, MenuStyle.TextDim));
        }

        // Slots, players and chat.
        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        right.AddThemeConstantOverride("separation", MenuStyle.Px(8));
        split.AddChild(right);
        var humans = session.Owners.Count;
        right.AddChild(MenuWidgets.Section(UiText.F("Spieler  ·  {0}, {1}  ·  {2}", UiText.P("{0} Mensch", "{0} Menschen", humans),
            UiText.P("{0} Computer", "{0} Computer", settings.ComputerSlots.Count()), session.Endpoint), _accent));
        right.AddChild(ColumnHeader());
        var rows = new VBoxContainer();
        rows.AddThemeConstantOverride("separation", MenuStyle.Px(6));
        right.AddChild(rows);
        var computerNames = new Dictionary<(ParFaction, AiDifficulty), int>();
        for (var i = 0; i < settings.Slots.Count; i++)
            rows.AddChild(SlotRow(session, settings, i, computerNames));
        var hint = MenuWidgets.Text(UiText.L("Spieler mit gleicher Teamnummer sind verbündet. Jeder menschliche Spieler wählt Startposition, Rasse, Farbe und Team; der Host stellt Karte, Computergegner und Optionen ein."),
            13, MenuStyle.TextFaint);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        right.AddChild(hint);
        if (hasGameType)
            BuildGameOptions(session, settings, right);

        right.AddChild(MenuWidgets.Section(UiText.L("Chat"), _accent));
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        scroll.AddThemeStyleboxOverride("panel", MenuStyle.Inset(6));
        _chatLog = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(_chatLog);
        right.AddChild(scroll);
        foreach (var line in ChatHistory)
            _chatLog.AddChild(ChatLabel(line));
        var input = new LineEdit { PlaceholderText = UiText.L("Nachricht (Enter)"), MaxLength = 200, CustomMinimumSize = new Vector2(0, MenuStyle.Px(36)) };
        input.TextSubmitted += text =>
        {
            session.Say(text);
            input.Text = "";
        };
        right.AddChild(input);

        _start!.Visible = true;
        var problem = session.CanStart();
        _start.Disabled = problem != null;
        _status.Text = session.IsHost ? problem ?? "" : UiText.L("Warte auf den Host …");
    }

    /// <summary>
    /// The game type and its options (generated from the script, Menu.GameTypeSetup) in two columns: the host sets them,
    /// guests see them.
    /// </summary>
    private void BuildGameOptions(NetSession session, SkirmishSettings settings, VBoxContainer column)
    {
        column.AddChild(MenuWidgets.Section(MenuText.T("translateMultiplayerGameOptions", "Spiel-Optionen"), _accent));
        var rows = new VBoxContainer();
        GameTypeSetup.Build(rows, multiplayer: true, settings, session.IsHost,
            (type, values) => session.SetSettings(GameTypeSetup.ApplyUnitLimit(session.Settings! with { GameType = type, GameOptions = values })));
        if (session.IsHost)
            rows.AddChild(MenuWidgets.Row(UiText.L("Nebel des Krieges"), MenuWidgets.Options([UiText.L("An"), UiText.L("Aus")], settings.Fog ? 0 : 1,
                i => session.SetSettings(session.Settings! with { Fog = i == 0 })), labelWidth: 170));
        else
            rows.AddChild(MenuWidgets.Text(settings.Fog ? UiText.L("Nebel des Krieges: an") : UiText.L("Nebel des Krieges: aus"), 15, MenuStyle.TextDim));
        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", MenuStyle.Px(28));
        grid.AddThemeConstantOverride("v_separation", 0);
        foreach (var row in rows.GetChildren().Cast<Control>().ToList())
        {
            rows.RemoveChild(row);
            row.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            grid.AddChild(row);
        }

        rows.QueueFree();
        column.AddChild(grid);
    }

    private Control ColumnHeader()
    {
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", MenuStyle.Px(10));
        Label Column(string text, float width, bool expand = false)
        {
            var label = MenuWidgets.Text(text.ToUpperInvariant(), 11, MenuStyle.TextFaint, MenuStyle.Tracked(600, 2f));
            label.CustomMinimumSize = new Vector2(MenuStyle.Px(width), 0);
            if (expand)
                label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            return label;
        }

        header.AddChild(Column("#", 34));
        header.AddChild(Column(UiText.L("Name"), 150, expand: true));
        header.AddChild(Column(UiText.L("Steuerung"), 230));
        header.AddChild(Column(MenuText.T("translateAllianceRace", "Rasse"), 120));
        header.AddChild(Column(UiText.L("Farbe"), 84));
        header.AddChild(Column(UiText.L("Team"), 76));
        return header;
    }

    private Control SlotRow(NetSession session, SkirmishSettings settings, int index, Dictionary<(ParFaction, AiDifficulty), int> computerNames)
    {
        var slot = settings.Slots[index];
        var owner = session.Owners.TryGetValue(slot.Player, out var peer) ? peer : 0;
        var mine = owner != 0 && owner == session.PeerId;
        var editable = mine || session.IsHost;
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", MenuStyle.Box(mine ? MenuStyle.RowBg.Lightened(0.08f) : MenuStyle.RowBg, mine ? _accent with { A = 0.6f } : new Color(0, 0, 0, 0), mine ? 1 : 0, 3, 6));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", MenuStyle.Px(10));
        panel.AddChild(row);
        row.AddChild(new SlotMarker
        {
            Number = index + 1, CustomMinimumSize = MenuStyle.Px(34, 34), SizeFlagsVertical = SizeFlags.ShrinkCenter,
            Color = MenuIcons.PlayerColor(slot.Color), Dimmed = !slot.IsActive, Highlight = owner != 0,
        });

        string name;
        if (owner != 0)
        {
            var who = session.Names.GetValueOrDefault(owner, UiText.L("Spieler"));
            name = mine ? UiText.F("{0} (Sie)", who) : owner == 1 ? UiText.F("{0} (Host)", who) : who;
        }
        else if (!slot.IsActive)
            name = UiText.L("Offen");
        else
        {
            var key = (slot.Faction, slot.Difficulty);
            var n = computerNames.GetValueOrDefault(key) + 1;
            computerNames[key] = n;
            name = SkirmishPage.ComputerName(slot.Faction, slot.Difficulty, n);
        }

        var label = MenuWidgets.Text(name, 15, slot.IsActive ? MenuStyle.Text : MenuStyle.TextFaint, MenuStyle.Medium);
        label.CustomMinimumSize = new Vector2(MenuStyle.Px(150), 0);
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        label.ClipText = true;
        row.AddChild(label);

        // Controller: a human's slot shows "Mensch"; free slots: the host picks computer/open, anyone can take them.
        var controllerBox = new HBoxContainer { CustomMinimumSize = new Vector2(MenuStyle.Px(230), 0) };
        controllerBox.AddThemeConstantOverride("separation", MenuStyle.Px(6));
        if (owner != 0)
        {
            controllerBox.AddChild(MenuWidgets.Text(UiText.L("Mensch"), 15, MenuStyle.TextDim));
        }
        else
        {
            if (session.IsHost)
            {
                string[] controllers =
                [
                    UiText.F("Computer – {0}", MenuText.T("translateAIPlayerEasy", "Leicht")), UiText.F("Computer – {0}", MenuText.T("translateAIPlayerMedium", "Mittel")),
                    UiText.F("Computer – {0}", MenuText.T("translateAIPlayerHard", "Schwer")),
                    UiText.F("Computer – {0}", MenuText.T("translateAIPlayerExpert", "Expert")), UiText.L("Offen"),
                ];
                var selected = !slot.IsActive ? 4 : slot.Difficulty switch { AiDifficulty.Easy => 0, AiDifficulty.Hard => 2, AiDifficulty.Expert => 3, _ => 1 };
                var options = MenuWidgets.Options(controllers, selected, i => SetSlot(session, slot.Player, s => i == 4
                    ? s with { Controller = SlotController.Open, Team = 0 }
                    : s with { Controller = SlotController.Computer, Difficulty = i switch { 0 => AiDifficulty.Easy, 2 => AiDifficulty.Hard, 3 => AiDifficulty.Expert, _ => AiDifficulty.Normal } }));
                options.CustomMinimumSize = new Vector2(MenuStyle.Px(170), MenuStyle.Px(38));
                controllerBox.AddChild(options);
            }
            else
            {
                controllerBox.AddChild(MenuWidgets.Text(slot.IsActive ? UiText.L("Computer") : UiText.L("Offen"), 15, MenuStyle.TextDim));
            }

            var take = MenuWidgets.Button(UiText.L("Platz"), () => session.RequestSlot(slot.Player), minWidth: 54);
            take.TooltipText = UiText.L("Diese Startposition übernehmen");
            controllerBox.AddChild(take);
        }

        row.AddChild(controllerBox);

        var faction = new OptionButton { FocusMode = FocusModeEnum.All, CustomMinimumSize = new Vector2(MenuStyle.Px(120), MenuStyle.Px(38)), Disabled = !editable || !slot.IsActive };
        foreach (var f in Factions)
        {
            if (MenuIcons.Faction(f, MenuStyle.Px(22)) is { } icon)
                faction.AddIconItem(icon, MenuStyle.FactionShort(f));
            else
                faction.AddItem(MenuStyle.FactionShort(f));
        }

        faction.Selected = Math.Max(0, Array.IndexOf(Factions, slot.Faction));
        faction.ItemSelected += i => Change(session, slot, mine, s => s with { Faction = Factions[i] }, faction: Factions[i]);
        row.AddChild(faction);

        var color = new OptionButton { FocusMode = FocusModeEnum.All, CustomMinimumSize = new Vector2(MenuStyle.Px(84), MenuStyle.Px(38)), Disabled = !editable || !slot.IsActive };
        for (var c = 0; c < MenuIcons.PlayerColors; c++)
            color.AddIconItem(MenuIcons.Swatch(c, MenuStyle.Px(20)), "");
        color.Selected = slot.Color % MenuIcons.PlayerColors;
        color.ItemSelected += i => Change(session, slot, mine, s => s with { Color = (int)i }, color: (int)i);
        row.AddChild(color);

        var team = MenuWidgets.Options(new[] { "–" }.Concat(Enumerable.Range(1, SkirmishSettings.MaxTeams).Select(t => t.ToString())), slot.Team,
            i => Change(session, slot, mine, s => s with { Team = i }, team: i));
        team.CustomMinimumSize = new Vector2(MenuStyle.Px(76), MenuStyle.Px(38));
        team.Disabled = !editable || !slot.IsActive;
        row.AddChild(team);
        return panel;
    }

    /// <summary>Own slot: asks the host (or applies it, as host); other slots: only the host changes them.</summary>
    private static void Change(NetSession session, SkirmishSlot slot, bool mine, Func<SkirmishSlot, SkirmishSlot> change,
        ParFaction? faction = null, int color = -1, int team = -1)
    {
        MenuSounds.Click();
        if (mine)
            session.RequestSlot(slot.Player, faction, color, team);
        else if (session.IsHost)
            SetSlot(session, slot.Player, change);
    }

    private static void SetSlot(NetSession session, int player, Func<SkirmishSlot, SkirmishSlot> change)
    {
        if (session.Settings is not { } settings)
            return;
        session.SetSettings(settings with { Slots = settings.Slots.Select(s => s.Player == player ? change(s) : s).ToList() });
    }

    private void StartGame()
    {
        if (_session is not { IsHost: true } session || session.CanStart() != null)
            return;
        session.StartGame();
    }

    // ------------------------------------------------------------------ chat

    private static readonly List<ChatMessage> ChatHistory = [];

    private void OnChat(ChatMessage chat)
    {
        ChatHistory.Add(chat);
        if (ChatHistory.Count > 50)
            ChatHistory.RemoveAt(0);
        if (_chatLog != null && IsInstanceValid(_chatLog))
        {
            _chatLog.AddChild(ChatLabel(chat));
            (_chatLog.GetParent() as ScrollContainer)?.CallDeferred(ScrollContainer.MethodName.EnsureControlVisible, _chatLog.GetChild<Control>(_chatLog.GetChildCount() - 1));
        }
    }

    private static Label ChatLabel(ChatMessage chat)
    {
        var label = chat.Player < 0 && chat.Name.Length == 0
            ? MenuWidgets.Text(NetText.Show(chat.Text), 14, MenuStyle.TextFaint)
            : MenuWidgets.Text($"{chat.Name}: {chat.Text}", 14, MenuStyle.Text);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        return label;
    }
}
