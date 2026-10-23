using System.Text.RegularExpressions;
using Earth2150.Audio;
using Earth2150.Core;
using Earth2150.Formats.Audio;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Simulation;
using Earth2150.Simulation.Economy;
using Godot;

namespace Earth2150.UI;

/// <summary>What the statistics window shows (see <see cref="StatisticsScreen"/>).</summary>
public sealed class StatisticsInfo
{
    public required SimWorld World { get; init; }
    public required int LocalPlayer { get; init; }

    /// <summary>The local player's result for the title (null: the window's own title, e.g. over the campaign debriefing).</summary>
    public bool? Won { get; init; }

    public string LevelId { get; init; } = "";

    /// <summary>The kind of game for the line above the title (Skirmish, Multiplayer, the mission code).</summary>
    public string Kicker { get; init; } = "";

    /// <summary>Game time shown under the title (ticks; 0: the world's own tick).</summary>
    public long Ticks { get; init; }

    /// <summary>Opened over another screen (the campaign debriefing): its only action goes back there.</summary>
    public bool Overlay { get; init; }

    /// <summary>A network game: the game is never paused here (the others play on).</summary>
    public bool Network { get; init; }

    /// <summary>The local player's faction (accent colour and the statistics music), if known.</summary>
    public ParFaction? Faction { get; init; }
}

/// <summary>
/// The original's end-of-game statistics window (Earth2150.exe 0x51B3C0 builds it, 0x51F140 reads the values): five
/// tabs, "Zusammenfassung" (resources, buildings, units, research, total score), "Credits" (credits spent with the
/// buildings', units', research and ammunition costs, credits given and sent to base below it), "Einheiten" (units built,
/// destroyed and lost, units by experience level), "Einheiten zerstört" and "Gebäude zerstört" (one row per player whose
/// units or buildings were destroyed, by whom, and the total). One column per player listed (<see
/// cref="SimWorld.StatisticsPlayers"/>), the statistics as rows. Shown after the victory or defeat banner of skirmish and
/// multiplayer games (<see cref="GameOverOverlay"/>) and from the campaign debriefing. Styled like the port's menus and
/// scaled with the UI scale; plays the faction's statistics music (<c>*stat.mp2</c>). Pauses a single-player game while
/// open (not under --capture).
/// </summary>
public partial class StatisticsScreen : CanvasLayer
{
    /// <summary>Tabs in the original's order (the window's switch at 0x51B457).</summary>
    public enum Tab
    {
        Summary,
        Money,
        UnitsStat,
        Units,
        Buildings,
    }

    public StatisticsInfo Info { get; init; } = null!;

    /// <summary>The players listed, one column each.</summary>
    public IReadOnlyList<int> Players { get; private set; } = [];

    public Tab Current { get; private set; }

    /// <summary>Rows of the current tab, the players' header included (QA).</summary>
    public int RowCount => _table is { } table && IsInstanceValid(table) ? table.GetChildren().Count(c => !c.IsQueuedForDeletion()) : 0;

    /// <summary>Called when the window closes (back to the debriefing, or on into the game).</summary>
    public Action? Closed { get; set; }

    private readonly List<Button> _tabs = [];
    private Control? _root;
    private VBoxContainer _table = null!;
    private bool _wasPaused;
    private bool _paused;
    private bool _busy;
    private float _labelWidth;
    private float _columnWidth;

    private ParFaction? Faction => Info.Faction ?? (Enum.TryParse<ParFaction>(MusicPlayer.Instance?.Faction, true, out var f) ? f : null);
    private Color Accent => Faction is { } f and not ParFaction.Neutral ? MenuStyle.FactionAccent(f) : MenuStyle.Neutral;

    /// <summary>Opens the window under <paramref name="parent"/> (a scene, or the debriefing).</summary>
    public static StatisticsScreen Open(Node parent, StatisticsInfo info, Action? closed = null)
    {
        var screen = new StatisticsScreen { Name = "Statistics", Info = info, Closed = closed };
        parent.AddChild(screen);
        return screen;
    }

    public override void _Ready()
    {
        Layer = 56; // over the debriefing (55)
        ProcessMode = ProcessModeEnum.Always;
        _wasPaused = GetTree().Paused;
        // A single-player game waits behind the window; hidden test runs keep the tree running for their captures.
        if (!Info.Overlay && !Info.Network && !RunFlags.Capture)
        {
            GetTree().Paused = true;
            _paused = true;
        }

        Info.World.CountSurvivorExperience(); // the units still standing count at their experience level (once)
        Players = Info.World.StatisticsPlayers();
        MusicPlayer.RequestMood(MusicMood.Statistics, Faction is { } faction and not ParFaction.Neutral ? faction.ToString() : null);
        Build();
        GD.Print($"Statistics: {Players.Count} players ({string.Join(", ", Players.Select(p => $"P{p} score {Info.World.StatisticsOf(p).Score}"))})");
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
        {
            GetViewport().SetInputAsHandled();
            Close();
        }
        else if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Tab } key)
        {
            GetViewport().SetInputAsHandled();
            ShowTab((Tab)(((int)Current + (key.ShiftPressed ? 4 : 1)) % 5));
        }
    }

    /// <summary>Switches to <paramref name="tab"/> (the tab buttons; QA).</summary>
    public void ShowTab(Tab tab)
    {
        Current = tab;
        for (var i = 0; i < _tabs.Count; i++)
            _tabs[i].SetPressedNoSignal(i == (int)tab);
        FillTable();
    }

    // ------------------------------------------------------------------------------------------- layout

    private void Build()
    {
        _root?.QueueFree();
        _tabs.Clear();
        MenuStyle.UpdateScale(GetViewport().GetVisibleRect().Size);
        var accent = Accent;
        _root = new Control { Name = "StatisticsRoot", Theme = MenuStyle.CreateTheme(accent) };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        var shade = new ColorRect { Color = new Color(0.01f, 0.015f, 0.02f, 0.78f), MouseFilter = Control.MouseFilterEnum.Stop };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(shade);

        // Columns as wide as the screen allows (names), the label column taking what is left of the panel.
        var viewport = GetViewport().GetVisibleRect().Size;
        var columns = Math.Max(Players.Count, 1);
        var room = Math.Min(viewport.X * 0.92f, MenuStyle.Pxf(1600)) - MenuStyle.Pxf(110);
        _columnWidth = Mathf.Clamp((room - MenuStyle.Pxf(290)) / columns, MenuStyle.Pxf(96), MenuStyle.Pxf(230));
        var tableWidth = Mathf.Max(MenuStyle.Pxf(860), MenuStyle.Pxf(290) + columns * _columnWidth);
        _labelWidth = tableWidth - columns * _columnWidth;

        var center = new CenterContainer();
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(center);
        var panel = new PanelContainer();
        var style = MenuStyle.Panel(accent, 32);
        style.BgColor = MenuStyle.PanelBgSolid; // nothing behind it shines through (the banner, the debriefing)
        panel.AddThemeStyleboxOverride("panel", style);
        center.AddChild(panel);
        // The table's width plus the frame's margins, so it never needs a horizontal scroll bar.
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(tableWidth + MenuStyle.Pxf(40), 0) };
        column.AddThemeConstantOverride("separation", MenuStyle.Px(8));
        panel.AddChild(column);

        // Header: what was played, the result (or the window's name) and the game time.
        var map = LevelCatalog.Find(Info.LevelId);
        var kicker = new List<string>();
        if (Info.Kicker.Length > 0)
            kicker.Add(Info.Kicker.ToUpperInvariant());
        if (map != null)
            kicker.Add((map.Code is { Length: > 0 } code ? $"{code}  {map.Name}" : map.Name).ToUpperInvariant());
        column.AddChild(MenuWidgets.Text(string.Join("  ·  ", kicker), 13, accent, MenuStyle.Tracked(600, 3f)));
        var (title, color) = Info.Won switch
        {
            true => (MenuText.T("translateVictoryMessage", "Sieg!"), MenuStyle.Good),
            false => (MenuText.T("translateDefeatMessage", "Niederlage!"), MenuStyle.Bad),
            _ => (MenuText.T("translateBNStatistic", "Statistik"), MenuStyle.Text),
        };
        column.AddChild(MenuWidgets.Text(title.ToUpperInvariant(), 46, color, MenuStyle.Tracked(400, 6f)));
        var ticks = Info.Ticks > 0 ? Info.Ticks : Info.World.Tick;
        column.AddChild(MenuWidgets.Text(UiText.F("Spielzeit {0}", FormatTime(ticks)), 18, MenuStyle.TextDim, MenuStyle.Light));
        column.AddChild(MenuWidgets.Spacer(10));

        // The original's five tabs.
        var tabs = new HBoxContainer();
        tabs.AddThemeConstantOverride("separation", MenuStyle.Px(6));
        column.AddChild(tabs);
        var group = new ButtonGroup();
        foreach (var tab in Enum.GetValues<Tab>())
        {
            var button = new Button
            {
                Text = TabName(tab), ToggleMode = true, ButtonGroup = group, ButtonPressed = tab == Current, FocusMode = Control.FocusModeEnum.All,
                CustomMinimumSize = new Vector2(MenuStyle.Px(150), MenuStyle.Px(36)), Name = $"Tab{tab}",
            };
            button.Pressed += () =>
            {
                MenuSounds.Toggle();
                ShowTab(tab);
            };
            tabs.AddChild(button);
            _tabs.Add(button);
        }

        var frame = new PanelContainer();
        frame.AddThemeStyleboxOverride("panel", MenuStyle.Inset(12));
        column.AddChild(frame);
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto, VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            CustomMinimumSize = new Vector2(0, Mathf.Min(MenuStyle.Pxf(470), viewport.Y * 0.55f)),
        };
        frame.AddChild(scroll);
        _table = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _table.AddThemeConstantOverride("separation", 0);
        scroll.AddChild(_table);

        column.AddChild(MenuWidgets.Spacer(14));
        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", MenuStyle.Px(12));
        column.AddChild(footer);
        AddButtons(footer, accent);

        FillTable();
    }

    private void AddButtons(HBoxContainer footer, Color accent)
    {
        var tree = GetTree();
        Button? focus;
        if (Info.Overlay)
        {
            footer.AddChild(MenuWidgets.Expander());
            focus = MenuWidgets.Button(UiText.L("Zurück"), Close, accent, primary: true, minWidth: 220);
            footer.AddChild(focus);
        }
        else
        {
            footer.AddChild(MenuWidgets.Button(UiText.L("Hauptmenü"), () => Leave(() =>
            {
                Campaigns.CampaignSession.ReturnToMainMenu();
                GameLaunch.ReturnToMenu(tree);
            }), minWidth: 190));
            footer.AddChild(MenuWidgets.Expander());
            focus = MenuWidgets.Button(UiText.L("Weiterspielen"), Close, minWidth: 190);
            footer.AddChild(focus);
            if (!Info.Network && GameLaunch.Current != null)
            {
                focus = MenuWidgets.Button(MenuText.T("translateMenuGameRestart", "Neustart"), () => Leave(() => GameLaunch.Restart(tree)), accent, primary: true,
                    minWidth: 260);
                footer.AddChild(focus);
            }
        }

        focus.CallDeferred(Control.MethodName.GrabFocus);
    }

    private void Leave(Action action)
    {
        if (_busy)
            return;
        _busy = true;
        MusicPlayer.ReleaseMood();
        if (_paused)
            GetTree().Paused = _wasPaused;
        action();
    }

    private void Close()
    {
        if (_busy)
            return;
        _busy = true;
        // The game's music rule takes over again (back into the game, or back to the debriefing).
        MusicPlayer.ReleaseMood();
        if (_paused)
            GetTree().Paused = _wasPaused;
        Closed?.Invoke();
        QueueFree();
    }

    // ------------------------------------------------------------------------------------------- the table

    private enum RowKind
    {
        Normal,
        /// <summary>A sum with rows under it (credits spent).</summary>
        Parent,
        /// <summary>Indented under a parent.</summary>
        Child,
        /// <summary>A heading without values (experience).</summary>
        Heading,
        /// <summary>A total under a list (destroyed in all).</summary>
        Total,
    }

    private sealed record Row(string Label, RowKind Kind, Func<PlayerStatistics, long>? Value, int? Player = null, string? Tooltip = null);

    /// <summary>The rows of a tab, as the original builds them (the value ids of 0x51F140 in brackets).</summary>
    private List<Row> RowsOf(Tab tab)
    {
        switch (tab)
        {
            case Tab.Summary:
                return
                [
                    new(Lan("translateStatisticsHarvestedMoney", "Rohstoffe"), RowKind.Normal, s => s.HarvestedMoney), // 0
                    new(Lan("translateStatisticsBuildings", "Gebäude"), RowKind.Normal, s => s.BuildingsBuilt), // 1
                    new(Lan("translateStatisticsUnits", "Einheiten"), RowKind.Normal, s => s.UnitsBuilt), // 2
                    new(Lan("translateStatisticsResearches", "Forschungen"), RowKind.Normal, s => s.Researches), // 3
                    new(Lan("translateStatisticsTotalScore", "Punkte gesamt"), RowKind.Total, s => s.Score, Tooltip: ScoreHint), // 4
                ];
            case Tab.Money:
                return
                [
                    new(Lan("translateStatisticsMoneySpent", "Credits ausgegeben"), RowKind.Parent, s => s.MoneySpent), // 6
                    new(Lan("translateStatisticsBuildingsCost", "Gebäudekosten"), RowKind.Child, s => s.BuildingsCost), // 7
                    new(Lan("translateStatisticsUnitsCost", "Kosten für Einheiten"), RowKind.Child, s => s.UnitsCost), // 8
                    new(Lan("translateStatisticsResearchesCost", "Forschungskosten"), RowKind.Child, s => s.ResearchCost), // 9
                    new(Lan("translateStatisticsAmmoCost", "Kosten für Munition"), RowKind.Child, s => s.AmmoCost), // 10
                    new(Lan("translateStatisticsMoneyGiven", "Credits gesendet"), RowKind.Child, s => s.MoneyGiven), // 11
                    new(Lan("translateStatisticsMoneySentToBase", "Credits zur Basis"), RowKind.Child, s => s.SentToBase), // 12
                ];
            case Tab.UnitsStat:
            {
                var rows = new List<Row>
                {
                    new(Lan("translateStatisticsUnitsBuild", "Gebaute Einheiten"), RowKind.Normal, s => s.UnitsBuilt), // 2
                    new(Lan("translateStatisticsUnitsDestroyed", "Zerstörte Einheiten"), RowKind.Normal, s => s.UnitsDestroyedTotal), // 56
                    new(Lan("translateStatisticsUnitsLost", "Verlorene Einheiten"), RowKind.Normal, s => s.UnitsLost), // 13
                };
                // Units by experience level (14..22): lost units at their level, survivors at the end (SimWorld.Experience).
                if (Players.Any(p => Info.World.StatisticsOf(p).HasExperience))
                {
                    rows.Add(new Row(Lan("translateStatisticsExperience", "Erfahrungsstufe"), RowKind.Heading, null));
                    for (var level = 0; level < PlayerStatistics.ExperienceLevels; level++)
                    {
                        var at = level;
                        rows.Add(new Row(UiText.Number(level), RowKind.Child, s => s.Experience[at]));
                    }
                }

                return rows;
            }
            default:
            {
                var units = tab == Tab.Units;
                var rows = Players.Select(p => new Row(PlayerName(p), RowKind.Normal,
                    units ? s => s.UnitsDestroyedOf(p) : s => s.BuildingsDestroyedOf(p), p)).ToList(); // 40+ / 23+
                rows.Add(new Row(Lan("translateStatisticsDestroyedTotal", "Insgesamt zerstört"), RowKind.Total,
                    units ? s => s.UnitsDestroyedTotal : s => s.BuildingsDestroyedTotal)); // 56 / 39
                return rows;
            }
        }
    }

    private void FillTable()
    {
        foreach (var child in _table.GetChildren())
            child.QueueFree();
        var accent = Accent;
        _table.AddChild(HeaderRow(accent));
        var stats = Players.Select(Info.World.StatisticsOf).ToList();
        var index = 0;
        foreach (var row in RowsOf(Current))
            _table.AddChild(TableRow(row, stats, index++, accent));
    }

    private Control HeaderRow(Color accent)
    {
        var line = new HBoxContainer { CustomMinimumSize = new Vector2(0, MenuStyle.Px(52)) };
        line.AddThemeConstantOverride("separation", 0);
        line.AddChild(new Control { CustomMinimumSize = new Vector2(_labelWidth, 0), MouseFilter = Control.MouseFilterEnum.Ignore });
        foreach (var player in Players)
        {
            var local = player == Info.LocalPlayer;
            var cell = new VBoxContainer { CustomMinimumSize = new Vector2(_columnWidth, 0), Alignment = BoxContainer.AlignmentMode.End };
            cell.AddThemeConstantOverride("separation", MenuStyle.Px(5));
            var name = MenuWidgets.Text(local ? UiText.F("{0} (Sie)", PlayerName(player)) : PlayerName(player), 15, local ? accent.Lightened(0.25f) : MenuStyle.Text,
                local ? MenuStyle.Bold : MenuStyle.Medium, HorizontalAlignment.Right);
            name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            name.ClipText = true;
            name.TooltipText = name.Text;
            name.MouseFilter = Control.MouseFilterEnum.Pass;
            name.CustomMinimumSize = new Vector2(_columnWidth - MenuStyle.Pxf(10), 0);
            cell.AddChild(name);
            var bar = new ColorRect { Color = ColorOf(player), CustomMinimumSize = new Vector2(_columnWidth - MenuStyle.Pxf(10), MenuStyle.Px(3)), SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd };
            cell.AddChild(bar);
            line.AddChild(cell);
        }

        return line;
    }

    private Control TableRow(Row row, List<PlayerStatistics> stats, int index, Color accent)
    {
        var height = row.Kind is RowKind.Child ? 34 : 40;
        var box = new PanelContainer { CustomMinimumSize = new Vector2(0, MenuStyle.Px(height)) };
        var background = row.Kind == RowKind.Total
            ? MenuStyle.Box(accent.Darkened(0.7f) with { A = 0.35f }, new Color(0, 0, 0, 0), 0, 0, 0)
            : MenuStyle.Box(index % 2 == 0 ? MenuStyle.RowBg with { A = 0.35f } : new Color(0, 0, 0, 0), new Color(0, 0, 0, 0), 0, 0, 0);
        if (row.Kind == RowKind.Total)
        {
            background.BorderWidthTop = Math.Max(1, MenuStyle.Px(1));
            background.BorderColor = accent with { A = 0.6f };
        }

        box.AddThemeStyleboxOverride("panel", background);
        var line = new HBoxContainer();
        line.AddThemeConstantOverride("separation", 0);
        box.AddChild(line);

        // The label, with the player's colour on the destroyed tabs' rows.
        var head = new HBoxContainer { CustomMinimumSize = new Vector2(_labelWidth, 0) };
        head.AddThemeConstantOverride("separation", MenuStyle.Px(10));
        head.AddChild(new Control { CustomMinimumSize = new Vector2(MenuStyle.Px(row.Kind == RowKind.Child ? 34 : 12), 0), MouseFilter = Control.MouseFilterEnum.Ignore });
        if (row.Player is { } owner)
            head.AddChild(new ColorRect { Color = ColorOf(owner), CustomMinimumSize = MenuStyle.Px(10, 10), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter });
        var (size, color, font) = row.Kind switch
        {
            RowKind.Parent or RowKind.Heading => (16f, MenuStyle.Text, MenuStyle.Bold),
            RowKind.Total => (16f, MenuStyle.Text, MenuStyle.Bold),
            RowKind.Child => (15f, MenuStyle.TextDim, MenuStyle.Regular),
            _ => (16f, MenuStyle.Text, MenuStyle.Medium),
        };
        var label = MenuWidgets.Text(row.Label, size, color, font);
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        label.ClipText = true;
        label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        if (row.Tooltip != null)
        {
            label.TooltipText = row.Tooltip;
            label.MouseFilter = Control.MouseFilterEnum.Pass;
        }

        head.AddChild(label);
        line.AddChild(head);
        if (row.Value is not { } value)
            return box;

        // The values; the highest of a row stands out (the original sizes its columns by it, 0x51E64F).
        var values = stats.Select(value).ToList();
        var best = values.Count > 1 ? values.Max() : long.MinValue;
        for (var i = 0; i < values.Count; i++)
        {
            var local = Players[i] == Info.LocalPlayer;
            var cell = new PanelContainer { CustomMinimumSize = new Vector2(_columnWidth, 0) };
            cell.AddThemeStyleboxOverride("panel", MenuStyle.Box(local ? accent.Darkened(0.55f) with { A = 0.22f } : new Color(0, 0, 0, 0), new Color(0, 0, 0, 0), 0, 0, 0));
            var top = values[i] == best && best > 0;
            var text = MenuWidgets.Text(MenuText.Number((int)Math.Clamp(values[i], int.MinValue, int.MaxValue)), row.Kind == RowKind.Child ? 15 : 16,
                top ? accent.Lightened(0.35f) : row.Kind == RowKind.Child ? MenuStyle.TextDim : MenuStyle.Text,
                top || row.Kind is RowKind.Total or RowKind.Parent ? MenuStyle.Bold : MenuStyle.Regular, HorizontalAlignment.Right);
            var margin = new MarginContainer();
            margin.AddThemeConstantOverride("margin_right", MenuStyle.Px(12));
            margin.AddChild(text);
            cell.AddChild(margin);
            line.AddChild(cell);
        }

        return box;
    }

    // ------------------------------------------------------------------------------------------- texts

    private static string TabName(Tab tab) => tab switch
    {
        Tab.Summary => Lan("translateStatisticsTabSummary", "Zusammenfassung"),
        Tab.Money => Lan("translateStatisticsTabMoney", "Finanzen"), // not "Credits": that text is the credits film too
        Tab.UnitsStat => Lan("translateStatisticsTabUnitsStat", "Einheiten"),
        Tab.Units => Lan("translateStatisticsTabUnits", "Einheiten zerstört"),
        _ => Lan("translateStatisticsTabBuildings", "Gebäude zerstört"),
    };

    private static string ScoreHint => UiText.L("Wie im Original: 2 Punkte je gebaute Einheit, 4 je Gebäude, 10 je Forschung, 2 je zerstörte Einheit und 5 je zerstörtes Gebäude eines anderen Spielers und 1 je übernommene Einheit; 3 Punkte Abzug je eigene Einheit oder eigenes Gebäude, das der Spieler selbst zerstört hat. Wer mehr zerstört als gebaut hat, bekommt für jedes Objekt darüber 4 Punkte mehr.");

    /// <summary>
    /// An original label (language.lan). The narrow columns of the original break two of them with a hyphen and a space
    /// („Gebäude- kosten“, „Forschungs- kosten“); the port's wider rows join them again.
    /// </summary>
    private static string Lan(string id, string fallback) => HyphenBreak().Replace(MenuText.T(id, fallback), "$1$2");

    [GeneratedRegex(@"(\p{L})- (\p{Ll})(?!nd\b|der\b)")]
    private static partial Regex HyphenBreak();

    /// <summary>A player's name: a script's SetName, the network player, the skirmish setup's name, else "Spieler N".</summary>
    private string PlayerName(int player)
    {
        // SetName gets a language.lan id from the computer players' scripts (translateAINameMediumUCS1).
        if (Info.World.ScriptingIfPresent?.Players.FirstOrDefault(p => p.Player == player)?.Name is { Length: > 0 } scripted)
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
            return GameAssets.Files != null ? GameAssets.PlayerColor(player) : MenuStyle.TextDim;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or InvalidDataException)
        {
            return MenuStyle.TextDim;
        }
    }

    private static string FormatTime(long ticks)
    {
        var seconds = ticks / SimWorld.TicksPerSecond;
        return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
    }
}
