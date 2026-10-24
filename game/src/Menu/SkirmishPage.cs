using Earth2150.AI;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// Skirmish setup: map list (name, size, start positions), preview with numbered start markers, the game type with its
/// options (generated from the script's Combo commands, <see cref="GameTypeSetup"/>; starting credits instead when the
/// archives have no game types), and one row per start position (controller Mensch / Computer Leicht-Mittel-Schwer-Expert / Offen, faction, colour,
/// team). Produces a <see cref="SkirmishSettings"/>; the last setup is remembered while the program runs.
/// </summary>
public partial class SkirmishPage : Control
{
    public Action? OnBack { get; set; }
    public Action<GameLaunch>? OnStart { get; set; }
    /// <summary>Map id to select on open (e.g. "_Skirmish16").</summary>
    public string? Preselect { get; set; }

    /// <summary>The last setup shown (restored when the page opens again).</summary>
    public static SkirmishSettings? Last { get; private set; }

    private sealed class SlotState
    {
        public int Player;
        public SlotController Controller;
        public AiDifficulty Difficulty = AiDifficulty.Normal;
        public ParFaction Faction;
        public int Color;
        public int Team;
    }

    private static readonly ParFaction[] Factions = [ParFaction.ED, ParFaction.UCS, ParFaction.LC];

    private readonly Color _accent = MenuStyle.Neutral;
    private MapInfo? _map;
    private List<SlotState> _slots = [];
    private int _money = SkirmishSettings.DefaultMoney;
    private bool _fog = true;
    private string? _gameType;
    private int[]? _gameOptions;
    private GridContainer _gameRows = null!;
    private Control? _fogRow;

    private VBoxContainer _mapList = null!;
    private MapPreview _preview = null!;
    private Label _mapTitle = null!;
    private Label _mapMeta = null!;
    private VBoxContainer _slotRows = null!;
    private Label _validation = null!;
    private Button _start = null!;
    private Label _slotHeader = null!;
    private readonly Dictionary<string, ListRow> _rows = new(StringComparer.OrdinalIgnoreCase);

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        Theme = MenuStyle.CreateTheme(_accent);
        var frame = PageFrame.Build(this, UiText.L("Einzelspieler"), MenuText.T("translateMainMenuSkirmish", "Skirmish"), _accent);

        var split = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        split.AddThemeConstantOverride("separation", MenuStyle.Px(24));
        frame.Body.AddChild(split);

        // Map list.
        var listColumn = new VBoxContainer { CustomMinimumSize = new Vector2(MenuStyle.Px(380), 0) };
        listColumn.AddThemeConstantOverride("separation", MenuStyle.Px(8));
        listColumn.AddChild(MenuWidgets.Section(UiText.L("Karten"), _accent));
        var listScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        listScroll.AddThemeStyleboxOverride("panel", MenuStyle.Inset(6));
        _mapList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _mapList.AddThemeConstantOverride("separation", MenuStyle.Px(2));
        listScroll.AddChild(_mapList);
        listColumn.AddChild(listScroll);
        split.AddChild(listColumn);

        // Preview.
        var middle = new VBoxContainer { CustomMinimumSize = new Vector2(MenuStyle.Px(420), 0) };
        middle.AddThemeConstantOverride("separation", MenuStyle.Px(10));
        middle.AddChild(MenuWidgets.Section(MenuText.T("translateInterfaceBarMap", "Karte"), _accent));
        _preview = new MapPreview { CustomMinimumSize = MenuStyle.Px(420, 420), Accent = _accent };
        middle.AddChild(_preview);
        _mapTitle = MenuWidgets.Text("", 28, MenuStyle.Text, MenuStyle.Tracked(400, 1.5f));
        _mapTitle.ClipText = true;
        _mapTitle.CustomMinimumSize = new Vector2(MenuStyle.Px(420), 0);
        middle.AddChild(_mapTitle);
        _mapMeta = MenuWidgets.Text("", 14, MenuStyle.TextDim);
        middle.AddChild(_mapMeta);
        split.AddChild(middle);

        // Game options under the players, two per row: the game type, its options from the script's combos, fog of war.
        var options = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        options.AddThemeConstantOverride("h_separation", MenuStyle.Px(28));
        options.AddThemeConstantOverride("v_separation", 0);
        var moneyIndex = Array.IndexOf(SkirmishSettings.MoneyOptions, Last?.StartingMoney ?? SkirmishSettings.DefaultMoney);
        _money = SkirmishSettings.MoneyOptions[Math.Max(moneyIndex, 0)];
        // The game type of the last setup, else Kill'em all (GameTypeSetup.Ensure).
        var setup = GameTypeSetup.Ensure(new SkirmishSettings("", 0, [], _money) { GameType = Last?.GameType, GameOptions = Last?.GameOptions }, multiplayer: false);
        (_gameType, _gameOptions) = (setup.GameType, setup.GameOptions?.ToArray());
        _gameRows = options;
        if (_gameType == null)
        {
            // No game types in the archives: the port's own start credits.
            var money = MenuWidgets.Options(SkirmishSettings.MoneyOptions.Select(m => UiText.F("{0} CR", MenuText.Number(m))), Math.Max(moneyIndex, 0),
                i =>
                {
                    _money = SkirmishSettings.MoneyOptions[i];
                    Refresh();
                });
            options.AddChild(OptionCell(MenuWidgets.Row(MenuText.T("translateGameMenuStartingMoney", "Startcredits"), money, labelWidth: 170)));
        }

        _fog = Last?.Fog ?? true;
        var fog = MenuWidgets.Options([UiText.L("An"), UiText.L("Aus")], _fog ? 0 : 1, i => _fog = i == 0);
        _fogRow = OptionCell(MenuWidgets.Row(UiText.L("Nebel des Krieges"), fog, labelWidth: 170));
        options.AddChild(_fogRow);
        BuildGameRows();

        // Player slots.
        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        right.AddThemeConstantOverride("separation", MenuStyle.Px(8));
        var slotSection = MenuWidgets.Section(MenuText.T("translateMultiplayerPlayers", "Spieler"), _accent);
        _slotHeader = (Label)slotSection.GetChild(0);
        right.AddChild(slotSection);
        right.AddChild(ColumnHeader());
        var slotScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _slotRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _slotRows.AddThemeConstantOverride("separation", MenuStyle.Px(6));
        slotScroll.AddChild(_slotRows);
        right.AddChild(slotScroll);
        var hint = MenuWidgets.Text(UiText.L("Spieler mit gleicher Teamnummer sind verbündet. Eine bereits vergebene Farbe wird mit dem anderen Spieler getauscht."), 13, MenuStyle.TextFaint);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        right.AddChild(hint);
        right.AddChild(MenuWidgets.Spacer(4));
        right.AddChild(MenuWidgets.Section(MenuText.T("translateMultiplayerGameOptions", "Spiel-Optionen"), _accent));
        right.AddChild(options);
        split.AddChild(right);

        // Footer.
        frame.Footer.AddChild(MenuWidgets.Button(MenuText.T("translateGameMenuBack", "Zurück"), () => OnBack?.Invoke(), minWidth: 160));
        frame.Footer.AddChild(MenuWidgets.Expander());
        _validation = MenuWidgets.Text("", 14, MenuStyle.Warn, align: HorizontalAlignment.Right);
        frame.Footer.AddChild(_validation);
        _start = MenuWidgets.Button(MenuText.T("translateMultiplayerStartGame", "Spiel starten"), Start, MenuStyle.FactionAccent(ParFaction.UCS).Lerp(_accent, 0.5f), primary: true, minWidth: 260);
        frame.Footer.AddChild(_start);

        BuildMapList();
    }

    /// <summary>The game type rows (type and its options), rebuilt after every change: a choice may change others.</summary>
    private void BuildGameRows()
    {
        foreach (var child in _gameRows.GetChildren().Where(c => c.HasMeta(GameRowMeta)))
        {
            _gameRows.RemoveChild(child);
            child.QueueFree();
        }

        if (_gameType == null)
            return;
        var settings = new SkirmishSettings("", 0, [], _money) { GameType = _gameType, GameOptions = _gameOptions };
        var rows = new VBoxContainer();
        GameTypeSetup.Build(rows, multiplayer: false, settings, editable: true, (type, values) =>
        {
            _gameType = type;
            _gameOptions = values;
            Callable.From(BuildGameRows).CallDeferred(); // not while the picker that changed is handling its signal
            Refresh();
        });
        // Into the grid before the fog row (the game type first).
        var at = _fogRow?.GetIndex() ?? _gameRows.GetChildCount();
        foreach (var row in rows.GetChildren().Cast<Control>().ToList())
        {
            rows.RemoveChild(row);
            var cell = OptionCell(row);
            cell.SetMeta(GameRowMeta, true);
            _gameRows.AddChild(cell);
            _gameRows.MoveChild(cell, at++);
        }

        rows.QueueFree();
    }

    private const string GameRowMeta = "game_type_row";

    /// <summary>A grid cell of the options: the row fills its column.</summary>
    private static Control OptionCell(Control row)
    {
        row.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return row;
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

    // ------------------------------------------------------------------ maps

    private void BuildMapList()
    {
        var group = new ButtonGroup();
        MapInfo? initial = null;
        var preferred = Preselect ?? Last?.LevelId ?? "_Skirmish8";
        foreach (var map in LevelCatalog.Skirmish)
        {
            var row = new ListRow { ButtonGroup = group, Accent = _accent };
            row.CustomMinimumSize = new Vector2(0, MenuStyle.Px(56));
            var count = MenuWidgets.Text(map.StartPositions.Count.ToString(), 20, _accent, MenuStyle.Tracked(300, 0f), HorizontalAlignment.Center);
            count.CustomMinimumSize = new Vector2(MenuStyle.Px(30), 0);
            row.Content.AddChild(count);
            var text = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center };
            text.AddThemeConstantOverride("separation", 0);
            var name = MenuWidgets.Text(map.Name, 17, MenuStyle.Text, MenuStyle.Medium);
            name.ClipText = true;
            text.AddChild(name);
            text.AddChild(MenuWidgets.Text(UiText.P("{0} × {1}  ·  {2} Spieler", "{0} × {1}  ·  {2} Spieler", map.StartPositions.Count, map.Width, map.Height, map.StartPositions.Count), 12, MenuStyle.TextFaint));
            row.Content.AddChild(text);
            foreach (var child in row.Content.GetChildren().Concat(text.GetChildren()))
                ((Control)child).MouseFilter = MouseFilterEnum.Ignore;
            var captured = map;
            row.Pressed += () =>
            {
                MenuSounds.Click();
                SelectMap(captured);
            };
            _mapList.AddChild(row);
            _rows[map.Id] = row;
            if (string.Equals(map.Id, preferred, StringComparison.OrdinalIgnoreCase))
                initial = map;
        }

        initial ??= LevelCatalog.Skirmish.FirstOrDefault();
        if (initial != null)
        {
            _rows[initial.Id].SetPressedNoSignal(true);
            _rows[initial.Id].ApplyStyle();
            SelectMap(initial);
            // Bring the selection into view once the list has its size.
            var row = _rows[initial.Id];
            Callable.From(() => (row.GetParent()?.GetParent() as ScrollContainer)?.EnsureControlVisible(row)).CallDeferred();
        }
        else
        {
            _validation.Text = UiText.L("Keine Skirmish-Karten gefunden.");
            _start.Disabled = true;
        }
    }

    private void SelectMap(MapInfo map)
    {
        _map = map;
        _mapTitle.Text = map.Name;
        _mapMeta.Text = UiText.P("{0} × {1} Felder  ·  {2} Startposition", "{0} × {1} Felder  ·  {2} Startpositionen", map.StartPositions.Count, map.Width, map.Height, map.StartPositions.Count);
        _preview.SetMap(map);

        // Restore the last setup on the same map, otherwise: you on the first position, computers (Mittel) elsewhere.
        if (Last != null && string.Equals(Last.LevelId, map.Id, StringComparison.OrdinalIgnoreCase) &&
            Last.Slots.Select(s => s.Player).SequenceEqual(map.StartPositions.Select(p => p.Index)))
        {
            _slots = Last.Slots.Select(s => new SlotState
            {
                Player = s.Player, Controller = s.Controller, Difficulty = s.Difficulty, Faction = s.Faction, Color = s.Color, Team = s.Team,
            }).ToList();
        }
        else
        {
            _slots = map.StartPositions.Select((p, i) => new SlotState
            {
                Player = p.Index,
                Controller = i == 0 ? SlotController.Human : SlotController.Computer,
                Faction = p.Race is >= 1 and <= 3 ? (ParFaction)p.Race : ParFaction.ED,
                Color = p.Index % MenuIcons.PlayerColors,
            }).ToList();
        }

        BuildSlotRows();
    }

    // ------------------------------------------------------------------ slots

    private void BuildSlotRows()
    {
        foreach (var child in _slotRows.GetChildren())
            child.QueueFree();
        for (var i = 0; i < _slots.Count; i++)
            _slotRows.AddChild(SlotRow(i));
        Refresh();
    }

    private Control SlotRow(int index)
    {
        var slot = _slots[index];
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", MenuStyle.Box(MenuStyle.RowBg, new Color(0, 0, 0, 0), 0, 3, 6));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", MenuStyle.Px(10));
        panel.AddChild(row);

        var marker = new SlotMarker { Number = index + 1, CustomMinimumSize = MenuStyle.Px(34, 34), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        row.AddChild(marker);
        var name = MenuWidgets.Text("", 15, MenuStyle.Text, MenuStyle.Medium);
        name.CustomMinimumSize = new Vector2(MenuStyle.Px(150), 0);
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.ClipText = true;
        row.AddChild(name);

        var controllers = new[]
        {
            UiText.L("Mensch"),
            UiText.F("Computer – {0}", MenuText.T("translateAIPlayerEasy", "Leicht")),
            UiText.F("Computer – {0}", MenuText.T("translateAIPlayerMedium", "Mittel")),
            UiText.F("Computer – {0}", MenuText.T("translateAIPlayerHard", "Schwer")),
            UiText.F("Computer – {0}", MenuText.T("translateAIPlayerExpert", "Expert")),
            UiText.L("Offen"),
        };
        var controller = MenuWidgets.Options(controllers, ControllerIndex(slot), i => SetController(index, i));
        controller.CustomMinimumSize = new Vector2(MenuStyle.Px(230), MenuStyle.Px(38));
        row.AddChild(controller);

        var faction = new OptionButton { FocusMode = FocusModeEnum.All, CustomMinimumSize = new Vector2(MenuStyle.Px(120), MenuStyle.Px(38)) };
        foreach (var f in Factions)
        {
            if (MenuIcons.Faction(f, MenuStyle.Px(22)) is { } icon)
                faction.AddIconItem(icon, MenuStyle.FactionShort(f));
            else
                faction.AddItem(MenuStyle.FactionShort(f));
        }

        faction.Selected = Array.IndexOf(Factions, slot.Faction) is var fi and >= 0 ? fi : 0;
        faction.ItemSelected += i =>
        {
            MenuSounds.Click();
            _slots[index].Faction = Factions[i];
            Refresh();
        };
        row.AddChild(faction);

        var color = new OptionButton { FocusMode = FocusModeEnum.All, CustomMinimumSize = new Vector2(MenuStyle.Px(84), MenuStyle.Px(38)) };
        for (var c = 0; c < MenuIcons.PlayerColors; c++)
            color.AddIconItem(MenuIcons.Swatch(c, MenuStyle.Px(20)), "");
        color.Selected = slot.Color % MenuIcons.PlayerColors;
        color.ItemSelected += i =>
        {
            MenuSounds.Click();
            SetColor(index, (int)i);
        };
        row.AddChild(color);

        var team = MenuWidgets.Options(new[] { "–" }.Concat(Enumerable.Range(1, SkirmishSettings.MaxTeams).Select(t => t.ToString())), slot.Team, i =>
        {
            _slots[index].Team = i;
            Refresh();
        });
        team.CustomMinimumSize = new Vector2(MenuStyle.Px(76), MenuStyle.Px(38));
        row.AddChild(team);

        panel.SetMeta("index", index);
        return panel;
    }

    private static int ControllerIndex(SlotState slot) => slot.Controller switch
    {
        SlotController.Human => 0,
        SlotController.Open => 5,
        _ => slot.Difficulty switch { AiDifficulty.Easy => 1, AiDifficulty.Hard => 3, AiDifficulty.Expert => 4, _ => 2 },
    };

    private void SetController(int index, int choice)
    {
        var slot = _slots[index];
        if (choice == 0)
        {
            // Only one local human: the previous one becomes a computer player.
            foreach (var other in _slots.Where(s => s != slot && s.Controller == SlotController.Human))
            {
                other.Controller = SlotController.Computer;
                other.Difficulty = AiDifficulty.Normal;
            }

            slot.Controller = SlotController.Human;
        }
        else if (choice == 5)
        {
            slot.Controller = SlotController.Open;
        }
        else
        {
            slot.Controller = SlotController.Computer;
            slot.Difficulty = choice switch { 1 => AiDifficulty.Easy, 3 => AiDifficulty.Hard, 4 => AiDifficulty.Expert, _ => AiDifficulty.Normal };
        }

        Refresh();
    }

    /// <summary>Picking a colour another slot uses swaps the two.</summary>
    private void SetColor(int index, int color)
    {
        var previous = _slots[index].Color;
        foreach (var other in _slots.Where(s => s != _slots[index] && s.Color == color))
            other.Color = previous;
        _slots[index].Color = color;
        Refresh();
    }

    /// <summary>Syncs every row's widgets, names and the preview markers with <see cref="_slots"/>.</summary>
    private void Refresh()
    {
        var computerIndex = new Dictionary<(ParFaction, AiDifficulty), int>();
        foreach (var panel in _slotRows.GetChildren().OfType<PanelContainer>())
        {
            if (panel.IsQueuedForDeletion() || !panel.HasMeta("index"))
                continue;
            var index = panel.GetMeta("index").AsInt32();
            var slot = _slots[index];
            var row = (HBoxContainer)panel.GetChild(0);
            var marker = (SlotMarker)row.GetChild(0);
            marker.Color = MenuIcons.PlayerColor(slot.Color);
            marker.Dimmed = slot.Controller == SlotController.Open;
            marker.Highlight = slot.Controller == SlotController.Human;
            ((OptionButton)row.GetChild(2)).Selected = ControllerIndex(slot);
            ((OptionButton)row.GetChild(4)).Selected = slot.Color % MenuIcons.PlayerColors;
            ((OptionButton)row.GetChild(5)).Selected = slot.Team;
            var isActive = slot.Controller != SlotController.Open;
            ((OptionButton)row.GetChild(3)).Disabled = !isActive;
            ((OptionButton)row.GetChild(4)).Disabled = !isActive;
            ((OptionButton)row.GetChild(5)).Disabled = !isActive;
            var name = (Label)row.GetChild(1);
            name.Text = SlotName(slot, computerIndex);
            name.AddThemeColorOverride("font_color", isActive ? MenuStyle.Text : MenuStyle.TextFaint);
            panel.Modulate = isActive ? Colors.White : new Color(1, 1, 1, 0.7f);
        }

        if (_map != null)
        {
            _preview.Markers = _map.StartPositions.Select(p =>
            {
                var i = _slots.FindIndex(s => s.Player == p.Index);
                var slot = i >= 0 ? _slots[i] : null;
                return new PreviewMarker(p.StartX, p.StartY, MenuIcons.PlayerColor(slot?.Color ?? p.Index), (i + 1).ToString(),
                    Highlight: slot?.Controller == SlotController.Human, Dimmed: slot == null || slot.Controller == SlotController.Open);
            }).ToList();
        }

        var settings = Build();
        if (settings != null)
            Last = settings; // remembered while the program runs (also across UI rebuilds)
        var problem = settings == null ? UiText.L("Keine Karte gewählt.") : settings.Validate();
        _validation.Text = problem ?? "";
        _start.Disabled = problem != null;
        var active = _slots.Count(s => s.Controller != SlotController.Open);
        _slotHeader.Text = $"{MenuText.T("translateMultiplayerPlayers", "Spieler").ToUpperInvariant()}  ·  {active}/{_slots.Count}";
    }

    /// <summary>Original AI commander names (translateAIName{Easy|Medium|Hard}{ED|UCS|LC}{1-4}); "Spieler ED" etc. for you.</summary>
    private static string SlotName(SlotState slot, Dictionary<(ParFaction, AiDifficulty), int> used)
    {
        switch (slot.Controller)
        {
            case SlotController.Open:
                return UiText.L("Offen");
            case SlotController.Human:
                return MenuText.T($"translatePlayerName{slot.Faction}", "Spieler");
        }

        var key = (slot.Faction, slot.Difficulty);
        var n = used.GetValueOrDefault(key) + 1;
        used[key] = n;
        return ComputerName(slot.Faction, slot.Difficulty, n);
    }

    /// <summary>
    /// A computer player's name as the original's scripts set it: the commander names of Easy, Medium and Hard by
    /// faction (four per faction), "Expert" for the Expert script (numbered when there are several).
    /// </summary>
    public static string ComputerName(ParFaction faction, AiDifficulty difficulty, int n)
    {
        if (difficulty == AiDifficulty.Expert)
        {
            var expert = MenuText.T("translateAIPlayerExpert", "Expert");
            return n > 1 ? $"{expert} {n}" : expert;
        }

        var level = difficulty switch { AiDifficulty.Easy => "Easy", AiDifficulty.Hard => "Hard", _ => "Medium" };
        return MenuText.T($"translateAIName{level}{faction}{(n - 1) % 4 + 1}", UiText.F("Computer {0}", faction));
    }

    private SkirmishSettings? Build()
    {
        if (_map == null)
            return null;
        var names = new Dictionary<(ParFaction, AiDifficulty), int>();
        var slots = _slots.Select(s => new SkirmishSlot(s.Player, s.Controller, s.Faction, s.Color, s.Controller == SlotController.Open ? 0 : s.Team, s.Difficulty,
            SlotName(s, names))).ToList();
        var local = slots.FirstOrDefault(s => s.IsHuman)?.Player ?? slots.FirstOrDefault()?.Player ?? 0;
        // A game type's unit-limit choice decides the original's unit limit for this game (GameTypeSetup.ApplyUnitLimit).
        return GameTypeSetup.ApplyUnitLimit(new SkirmishSettings(_map.Id, local, slots, _money, _fog)
        {
            UnitLimit = GameSettings.OriginalUnitLimit, GameType = _gameType, GameOptions = _gameOptions,
        });
    }

    /// <summary>Presses Start (debug: --menu-autostart).</summary>
    public void StartNow() => Start();

    private void Start()
    {
        var settings = Build();
        if (settings == null || settings.Validate() != null)
            return;
        // A new game seed per start: other random numbers and other computer-player choices each game.
        settings = settings with { Seed = SkirmishSettings.NewSeed() };
        Last = settings;
        OnStart?.Invoke(new GameLaunch(settings.LevelId, settings, settings.LocalPlayer));
    }
}

/// <summary>Numbered player-colour disc of a slot row (ring for the human player).</summary>
public partial class SlotMarker : Control
{
    private Color _color = Colors.White;
    private bool _dimmed;
    private bool _highlight;

    public int Number { get; set; }
    public Color Color { get => _color; set { _color = value; QueueRedraw(); } }
    public bool Dimmed { get => _dimmed; set { _dimmed = value; QueueRedraw(); } }
    public bool Highlight { get => _highlight; set { _highlight = value; QueueRedraw(); } }

    public override void _Draw()
    {
        var center = Size / 2;
        var radius = Mathf.Min(Size.X, Size.Y) / 2 - MenuStyle.Pxf(3);
        var alpha = _dimmed ? 0.35f : 1f;
        if (_highlight)
            DrawArc(center, radius + MenuStyle.Pxf(2), 0, Mathf.Tau, 40, Colors.White, MenuStyle.Pxf(1.5f), antialiased: true);
        DrawCircle(center, radius - MenuStyle.Pxf(1), _color with { A = alpha }, antialiased: true);
        var text = Number.ToString();
        var size = MenuStyle.Px(15);
        var font = MenuStyle.Bold;
        var width = font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X;
        var ink = _color.Luminance > 0.6f ? new Color(0.05f, 0.05f, 0.05f, alpha) : Colors.White with { A = alpha };
        DrawString(font, center + new Vector2(-width / 2, size * 0.36f), text, HorizontalAlignment.Left, -1, size, ink);
    }
}
