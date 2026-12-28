using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The interface tabs of the original's panel (Earth2150.exe: translateTabUnits… "Selektiert", translateTabBuild… "Bauen",
/// translateTabBuildings… "Gebäude", translateTabSelection… "Einheiten", translateTabPlatoons… "Züge").
/// </summary>
public enum HudPanel
{
    /// <summary>The selection (the port's selection panel).</summary>
    Selected,
    /// <summary>The builders (and LC bases) with what they build: pick one and its build menu opens in the tray.</summary>
    Build,
    /// <summary>The "Gebäude-Register": every own building by the build menu's groups; a click selects it where it stands.</summary>
    Buildings,
    /// <summary>The unit list: own units by type and the original's civil categories.</summary>
    Units,
    /// <summary>The platoons (HudRoster.Platoons.cs): one tile per platoon, in the order of the select-platoon keys.</summary>
    Platoons,
}

/// <summary>The panel tabs as a slim vertical strip in the bottom left corner, the selection panel or a list beside it (one glyph per tab, the name in the tooltip).</summary>
public partial class HudPanelTabs : PanelContainer
{
    public GameHud Hud { get; set; } = null!;
    private readonly Dictionary<HudPanel, PanelTabButton> _buttons = new();

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        AddThemeStyleboxOverride("panel", HudStyle.Box(HudStyle.PanelBg, HudStyle.Accent with { A = 0.45f }, 1, 5, 3));
        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", HudStyle.Px(3));
        AddChild(box);
        foreach (var panel in Enum.GetValues<HudPanel>())
        {
            var tab = panel;
            var button = new PanelTabButton { Glyph = (ci, r, c) => DrawGlyph(ci, tab, r, c), TooltipText = " " };
            button.TooltipFactory = () => Tooltip(tab);
            button.Pressed += () => Hud.ShowPanel(tab, toggle: true);
            _buttons[panel] = button;
            box.AddChild(button);
        }
    }

    /// <summary>A tab's tooltip: its name, what it lists and its key. The "+N" tile of the platoon icons shows the platoons tab's.</summary>
    public static Control Tooltip(HudPanel tab) => HudTooltip.Build(HudRoster.Title(tab), HudRoster.Description(tab), [],
        InputBindings.Label(HudRoster.KeyOf(tab)) is { Length: > 0 } key ? UiText.F("Taste: {0}", key) + NextTabHint() : null);

    private static string NextTabHint() =>
        InputBindings.Label(KeyActions.PanelNext) is { Length: > 0 } next ? " · " + UiText.F("{0}: nächster Reiter", next) : "";

    public void Refresh(HudPanel active)
    {
        foreach (var (panel, button) in _buttons)
            button.Active = panel == active;
    }

    public PanelTabButton? ButtonOf(HudPanel panel) => _buttons.GetValueOrDefault(panel);

    /// <summary>The tab glyphs: selection brackets, the hammer, a building, a column of vehicles.</summary>
    private static void DrawGlyph(CanvasItem ci, HudPanel panel, Rect2 r, Color c)
    {
        Vector2 P(float x, float y) => r.Position + new Vector2(x * r.Size.X, y * r.Size.Y);
        var w = Mathf.Max(r.Size.X * 0.09f, 1.5f);
        switch (panel)
        {
            case HudPanel.Selected:
                // A unit inside selection corner brackets.
                foreach (var (x, y, dx, dy) in new[] { (0f, 0f, 1f, 1f), (1f, 0f, -1f, 1f), (0f, 1f, 1f, -1f), (1f, 1f, -1f, -1f) })
                    ci.DrawPolyline([P(x, y + dy * 0.3f), P(x, y), P(x + dx * 0.3f, y)], c, w, true);
                ci.DrawCircle(P(0.5f, 0.5f), r.Size.X * 0.17f, c);
                break;
            case HudPanel.Build:
                HudIcons.Draw(ci, "build", r, c);
                break;
            case HudPanel.Buildings:
                // A factory hall with a chimney.
                ci.DrawColoredPolygon([P(0.02f, 0.98f), P(0.02f, 0.5f), P(0.32f, 0.32f), P(0.32f, 0.5f), P(0.62f, 0.32f), P(0.62f, 0.5f), P(0.98f, 0.5f), P(0.98f, 0.98f)], c);
                ci.DrawRect(new Rect2(P(0.74f, 0.08f), new Vector2(r.Size.X * 0.14f, r.Size.Y * 0.44f)), c);
                ci.DrawRect(new Rect2(P(0.4f, 0.7f), new Vector2(r.Size.X * 0.2f, r.Size.Y * 0.28f)), new Color(0, 0, 0, 0.6f));
                break;
            case HudPanel.Platoons:
                HudIcons.Draw(ci, "platoon", r, c);
                break;
            case HudPanel.Units:
                // Three vehicles in a column.
                foreach (var y in new[] { 0.06f, 0.4f, 0.74f })
                {
                    ci.DrawRect(new Rect2(P(0.08f, y + 0.08f), new Vector2(r.Size.X * 0.84f, r.Size.Y * 0.16f)), c);
                    ci.DrawRect(new Rect2(P(0.3f, y), new Vector2(r.Size.X * 0.3f, r.Size.Y * 0.1f)), c);
                    ci.DrawLine(P(0.6f, y + 0.04f), P(0.92f, y + 0.02f), c, w * 0.8f);
                }

                break;
        }
    }
}

/// <summary>
/// A tab of <see cref="HudPanelTabs"/>, and the button of the message history (<see cref="HudMessageLog"/>): a vector glyph,
/// the accent bar when active, a number in the corner while there is something to count.
/// </summary>
public partial class PanelTabButton : Button
{
    private bool _active;
    private int _count;
    private string _countText = "";

    /// <summary>Draws the glyph into a square in a colour.</summary>
    public required Action<CanvasItem, Rect2, Color> Glyph { get; init; }

    /// <summary>The tooltip's contents; without it <see cref="Control.TooltipText"/> shows.</summary>
    public Func<Control>? TooltipFactory { get; set; }

    /// <summary>The number in the corner; none is drawn for 0.</summary>
    public int Count
    {
        get => _count;
        set
        {
            if (_count == value)
                return;
            _count = value;
            _countText = value > 0 ? value.ToString() : "";
            QueueRedraw();
        }
    }

    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value)
                return;
            _active = value;
            QueueRedraw();
        }
    }

    public override void _Ready()
    {
        Flat = true;
        FocusMode = FocusModeEnum.None;
        CustomMinimumSize = HudStyle.Px(HudCornerLayout.TabWidthUnits, HudCornerLayout.TabHeightUnits);
        MouseEntered += QueueRedraw;
        MouseExited += QueueRedraw;
    }

    public override GodotObject? _MakeCustomTooltip(string forText) => TooltipFactory?.Invoke();

    public override void _Draw()
    {
        var size = Size;
        var hover = IsHovered();
        var fill = _active ? HudStyle.Accent.Darkened(0.55f) with { A = 0.95f } : hover ? new Color(0.11f, 0.135f, 0.155f, 0.97f) : new Color(0.07f, 0.085f, 0.1f, 0.9f);
        var border = _active ? HudStyle.Accent : hover ? HudStyle.Accent with { A = 0.8f } : new Color(0.3f, 0.36f, 0.4f, 0.6f);
        DrawStyleBox(HudStyle.Box(fill, border, 1, 4, 0), new Rect2(Vector2.Zero, size));
        if (_active)
            DrawRect(new Rect2(0, HudStyle.Pxf(4), HudStyle.Pxf(3), size.Y - HudStyle.Pxf(8)), HudStyle.Accent.Lightened(0.3f));
        var side = Mathf.Min(size.X, size.Y) * 0.56f;
        var r = new Rect2((size - new Vector2(side, side)) / 2, new Vector2(side, side));
        Glyph(this, r, _active || hover ? Colors.White : HudStyle.Text);
        if (_countText.Length == 0)
            return;
        // As the number on a tile (HudTile.Badge), in the colour of news.
        var fontSize = HudStyle.Px(12);
        var text = HudStyle.Bold.GetStringSize(_countText, HorizontalAlignment.Left, -1, fontSize);
        var box = new Rect2(size.X - text.X - HudStyle.Pxf(6) - 1, 1, text.X + HudStyle.Pxf(6), text.Y);
        DrawRect(box, new Color(0.02f, 0.025f, 0.03f, 0.92f));
        DrawString(HudStyle.Bold, new Vector2(box.Position.X + HudStyle.Pxf(3), box.Position.Y + HudStyle.Bold.GetAscent(fontSize)), _countText,
            HorizontalAlignment.Left, -1, fontSize, HudStyle.Credits);
    }
}

/// <summary>
/// The lists behind the tabs, in the selection panel's place (<see cref="HudPanel"/>). As the original's tips describe
/// the "Gebäude-Register" (Editor_Manual\tips.htm): a left click selects a building without moving the camera, so a
/// factory produces from the list while the camera stays over a battle, and a right click jumps to it. The unit list
/// works the same way for a whole group (a right click again goes on to the group's next unit); the build list selects a
/// builder and opens its build menu. A double click switches to "Selektiert" (the original's
/// <c>interface.SwitchToSelectionTabOnDblClick</c>, on by default); Shift+click adds to the selection or takes away.
/// </summary>
public partial class HudRoster : PanelContainer
{
    public GameHud Hud { get; set; } = null!;

    private HudPanel _panel = HudPanel.Buildings;
    private BuildingGroup _category = BuildingGroup.Production;
    private bool _categoryChosen;
    private readonly List<Action> _updaters = [];
    private string _signature = "";
    private Label _title = null!;
    private Label _count = null!;
    private HBoxContainer _tabs = null!;
    private ScrollContainer _scroll = null!;
    private HFlowContainer _grid = null!;
    private Label _hint = null!;
    private readonly Dictionary<string, int> _cycle = new();
    private readonly Dictionary<int, HudTile> _tiles = new();

    /// <summary>The tile listing a unit or building (QA), or null.</summary>
    public HudTile? TileOf(int unitId) => _tiles.TryGetValue(unitId, out var tile) && IsInstanceValid(tile) ? tile : null;

    /// <summary>The tiles in the list's order (QA).</summary>
    public IEnumerable<HudTile> Tiles => _grid.GetChildren().OfType<HudTile>();

    /// <summary>The building group shown in "Gebäude" (QA).</summary>
    public void ShowCategory(BuildingGroup group)
    {
        _category = group;
        _categoryChosen = true;
        _signature = "";
    }
    private (string Key, double Time) _lastClick;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        AddThemeStyleboxOverride("panel", HudStyle.Panel(12));
        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", HudStyle.Px(6));
        AddChild(box);

        var header = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        header.AddThemeConstantOverride("separation", HudStyle.Px(8));
        _title = HudStyle.Label("", 17, HudStyle.Text, HudStyle.Bold);
        header.AddChild(_title);
        _count = HudStyle.Label("", 13, HudStyle.TextDim);
        _count.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        header.AddChild(_count);
        header.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        _tabs = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _tabs.AddThemeConstantOverride("separation", HudStyle.Px(3));
        header.AddChild(_tabs);
        box.AddChild(header);

        _scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            MouseFilter = MouseFilterEnum.Pass,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        box.AddChild(_scroll);
        _grid = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _grid.AddThemeConstantOverride("h_separation", HudStyle.Px(4));
        _grid.AddThemeConstantOverride("v_separation", HudStyle.Px(4));
        _scroll.AddChild(_grid);

        _hint = HudStyle.Label("", 12, HudStyle.TextFaint);
        _hint.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _hint.CustomMinimumSize = new Vector2(HudStyle.Px(100), 0);
        box.AddChild(_hint);
    }

    // ------------------------------------------------------------------ names

    public static string Title(HudPanel panel) => panel switch
    {
        HudPanel.Build => Menu.MenuText.T("translateTabBuildLong", "Bauen"),
        HudPanel.Buildings => Menu.MenuText.T("translateTabBuildingsLong", "Gebäude"),
        HudPanel.Units => Menu.MenuText.T("translateTabSelectionLong", "Einheiten"),
        HudPanel.Platoons => Menu.MenuText.T("translateTabPlatoonsLong", "Züge"),
        _ => Menu.MenuText.T("translateTabUnitsLong", "Selektiert"),
    };

    public static string Description(HudPanel panel) => panel switch
    {
        HudPanel.Build => UiText.L("Baufahrzeuge und was sie bauen: eines wählen, das Baumenü öffnet sich – die Kamera bleibt, wo sie ist."),
        HudPanel.Buildings => UiText.L("Alle eigenen Gebäude. Linksklick wählt eines, ohne die Kamera zu bewegen (so produziert eine Fabrik von hier aus); Rechtsklick springt hin."),
        HudPanel.Units => UiText.L("Alle eigenen Einheiten nach Typ und Aufgabe. Linksklick wählt die Gruppe, Rechtsklick springt zur nächsten Einheit der Gruppe."),
        HudPanel.Platoons => UiText.L("Alle eigenen Züge in der Reihenfolge der Zugtasten. Linksklick wählt einen Zug, Rechtsklick springt zu seinem Anführer."),
        _ => UiText.L("Die ausgewählten Einheiten und Gebäude."),
    };

    public static string KeyOf(HudPanel panel) => panel switch
    {
        HudPanel.Build => KeyActions.PanelBuild,
        HudPanel.Buildings => KeyActions.PanelBuildings,
        HudPanel.Units => KeyActions.PanelUnits,
        HudPanel.Platoons => KeyActions.PanelPlatoons,
        _ => KeyActions.PanelSelected,
    };

    // ------------------------------------------------------------------ entries

    /// <summary>One tile: a building, a builder, or a group of units (type or civil category).</summary>
    private sealed record Entry(string Key, string Name, string Portrait, IReadOnlyList<Unit> Units, string? Subtitle = null);

    /// <summary>The original's civil unit categories (translateSelectionListItem…), in its order; null for combat units.</summary>
    public static (int Order, string Name)? CategoryOf(Unit unit)
    {
        var s = unit.Stats;
        if (s.CanBuild)
            return (0, Menu.MenuText.T("translateSelectionListItemBuildRobots", "Baufahrzeuge"));
        if (s.Harvest is { Mode: HarvestMode.Dig })
            return (1, Menu.MenuText.T("translateSelectionListItemMinningRobots", "Erntefahrzeuge"));
        if (s.Harvest is { Mode: HarvestMode.Carry })
            return (2, Menu.MenuText.T("translateSelectionListItemContainerRobots", "Transportfahrzeuge"));
        if (s.Repair != null)
            return (3, Menu.MenuText.T("translateSelectionListItemRepairerRobots", "Reparatureinheiten"));
        if (s.Supply != null)
            return (4, Menu.MenuText.T("translateSelectionListItemSupplyTransporters", "Versorgungstransporter"));
        if (s.Sapper != null)
            return (5, Menu.MenuText.T("translateSelectionListItemSapperRobots", "Minenleger"));
        var parts = HudCatalog.PartsOf(unit.TypeId).ToList();
        if (s.Weapons.Count == 0 && parts.Any(p => p.Contains("RADAR", StringComparison.OrdinalIgnoreCase)))
            return (6, Menu.MenuText.T("translateSelectionListItemRadars", "Radarsysteme"));
        if (parts.Any(p => p.Contains("SCREAMER", StringComparison.OrdinalIgnoreCase)))
            return (7, Menu.MenuText.T("translateSelectionListItemScreamers", "Screamer"));
        if (parts.Any(p => p.Contains("SHADOW", StringComparison.OrdinalIgnoreCase)))
            return (8, Menu.MenuText.T("translateSelectionListItemShadowers", "Shadower"));
        return null;
    }

    /// <summary>Own buildings worth listing (no walls, bridges, trenches or add-ons such as solar cells).</summary>
    public static bool IsListedBuilding(Unit u) => u is { IsAlive: true, IsStructure: true } && u.Stats.Works == WorksKind.None && u.Stats.Structure?.IsAddOn != true;

    private List<Entry> Entries(HudPanel panel)
    {
        var own = Hud.World.Units.Where(u => u.Owner == Hud.Player && u.IsAlive).ToList();
        switch (panel)
        {
            case HudPanel.Buildings:
                return own.Where(IsListedBuilding).Where(u => HudCatalog.GroupOfStructure(u.TypeId) == _category)
                    .OrderBy(u => u.UnderConstruction).ThenBy(u => HudCatalog.DisplayName(u.TypeId), StringComparer.CurrentCulture).ThenBy(u => u.Id)
                    .Select(u => new Entry($"b{u.Id}", HudCatalog.DisplayName(u.TypeId), u.TypeId, [u])).ToList();
            case HudPanel.Platoons:
                return PlatoonEntries();
            case HudPanel.Build:
            {
                var builders = own.Where(HudCatalog.CanConstruct).OrderBy(u => u.IsStructure).ThenBy(u => u.Order != UnitOrder.Idle).ThenBy(u => u.Id)
                    .Select(u => new Entry($"c{u.Id}", HudCatalog.DisplayName(u.TypeId), u.TypeId, [u])).ToList();
                // Construction sites in progress after the builders (LC buildings on their way down: being delivered).
                var sites = own.Where(u => u.IsStructure && u.UnderConstruction && u.Stats.Works == WorksKind.None).OrderBy(u => u.Id)
                    .Select(u => new Entry($"s{u.Id}", HudCatalog.DisplayName(u.TypeId), u.TypeId, [u], u.InDelivery ? UiText.L("Wird geliefert") : UiText.L("Im Bau")));
                return builders.Concat(sites).ToList();
            }
            default:
            {
                var mobile = own.Where(u => !u.IsStructure && u.DeliveryRole == Simulation.DeliveryRole.None).ToList(); // not LC's building transporters
                var combat = mobile.Where(u => CategoryOf(u) == null).GroupBy(u => u.TypeId).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => new Entry($"t{g.Key}", HudCatalog.DisplayName(g.Key), g.Key, g.OrderBy(u => u.Id).ToList()));
                var civil = mobile.Select(u => (Unit: u, Category: CategoryOf(u))).Where(x => x.Category != null).GroupBy(x => x.Category!.Value)
                    .OrderBy(g => g.Key.Order)
                    .Select(g => new Entry($"k{g.Key.Order}", g.Key.Name, g.GroupBy(x => x.Unit.TypeId).OrderByDescending(t => t.Count()).First().Key,
                        g.Select(x => x.Unit).OrderBy(u => u.Id).ToList()));
                return combat.Concat(civil).ToList();
            }
        }
    }

    // ------------------------------------------------------------------ refresh

    public void Refresh(HudPanel panel)
    {
        if (panel != _panel)
        {
            _panel = panel;
            _signature = "";
            _scroll.ScrollVertical = 0;
        }

        // Who is in the list: looked at five times a second (or at once after a change of tab or group); the tiles' state
        // every frame.
        var now = Time.GetTicksMsec();
        if (_signature.Length == 0 || now >= _nextScan)
        {
            _nextScan = now + 200;
            Scan(panel);
        }

        foreach (var update in _updaters)
            update();
    }

    private ulong _nextScan;

    private void Scan(HudPanel panel)
    {
        if (panel == HudPanel.Buildings && !_categoryChosen)
        {
            // The first group with buildings (production first, as the tip's factories).
            var buildings = Hud.World.Units.Where(u => u.Owner == Hud.Player && IsListedBuilding(u)).ToList();
            var first = Enum.GetValues<BuildingGroup>().Cast<BuildingGroup?>().FirstOrDefault(g => buildings.Any(u => HudCatalog.GroupOfStructure(u.TypeId) == g));
            if (first is { } group && group != _category)
            {
                _category = group;
                _signature = "";
            }
        }

        var entries = Entries(panel);
        var signature = $"{panel}:{_category}:{UiText.Language}:" + string.Join(";", entries.Select(e => e.Key + "=" + string.Join(",", e.Units.Select(u => u.Id)) + e.Subtitle));
        if (panel == HudPanel.Buildings)
            signature += ":" + string.Join(",", BuildingCounts());
        if (signature != _signature)
        {
            _signature = signature;
            Rebuild(panel, entries);
        }
    }

    private IEnumerable<int> BuildingCounts()
    {
        var buildings = Hud.World.Units.Where(u => u.Owner == Hud.Player && IsListedBuilding(u)).ToList();
        return Enum.GetValues<BuildingGroup>().Select(g => buildings.Count(u => HudCatalog.GroupOfStructure(u.TypeId) == g));
    }

    private void Rebuild(HudPanel panel, List<Entry> entries)
    {
        _updaters.Clear();
        _tiles.Clear();
        foreach (var child in _grid.GetChildren())
        {
            _grid.RemoveChild(child);
            child.QueueFree();
        }

        foreach (var child in _tabs.GetChildren())
        {
            _tabs.RemoveChild(child);
            child.QueueFree();
        }

        _title.Text = Title(panel);
        var units = entries.Sum(e => e.Units.Count);
        _count.Text = panel switch
        {
            HudPanel.Buildings => UiText.P("{0} Gebäude", "{0} Gebäude", Hud.World.Units.Count(u => u.Owner == Hud.Player && IsListedBuilding(u))),
            HudPanel.Build => UiText.P("{0} Baufahrzeug", "{0} Baufahrzeuge", entries.Count(e => e.Key[0] == 'c')),
            HudPanel.Platoons => UiText.P("{0} Zug", "{0} Züge", entries.Count),
            _ => UiText.P("{0} Einheit", "{0} Einheiten", units),
        };
        _hint.Text = panel switch
        {
            HudPanel.Build => UiText.L("Linksklick: wählen und Baumenü öffnen · Doppelklick: zu „Selektiert“ · Rechtsklick: hinspringen"),
            HudPanel.Buildings => UiText.L("Linksklick: wählen (Kamera bleibt) · Doppelklick: zu „Selektiert“ · Shift: hinzufügen · Rechtsklick: hinspringen"),
            HudPanel.Platoons => UiText.L("Linksklick: Zug wählen · Doppelklick: zu „Selektiert“ · Shift: hinzufügen · Rechtsklick: zum Anführer springen"),
            _ => UiText.L("Linksklick: Gruppe wählen · Doppelklick: zu „Selektiert“ · Shift: hinzufügen · Rechtsklick: zur nächsten springen"),
        };

        if (panel == HudPanel.Buildings)
        {
            var counts = BuildingCounts().ToList();
            foreach (var group in Enum.GetValues<BuildingGroup>())
            {
                var g = group;
                var button = new Button
                {
                    Text = $"{HudCatalog.GroupTitle(group)} {counts[(int)group]}",
                    FocusMode = FocusModeEnum.None,
                    ToggleMode = true,
                    ButtonPressed = group == _category,
                    Disabled = counts[(int)group] == 0,
                    CustomMinimumSize = new Vector2(0, HudStyle.Px(24)),
                };
                button.AddThemeFontSizeOverride("font_size", HudStyle.Px(12));
                button.Pressed += () =>
                {
                    _category = g;
                    _categoryChosen = true;
                    _signature = "";
                    Hud.PlayClick();
                };
                _tabs.AddChild(button);
            }
        }

        if (entries.Count == 0)
        {
            _grid.AddChild(HudStyle.Label(panel switch
            {
                HudPanel.Build => UiText.L("Keine Baufahrzeuge"),
                HudPanel.Buildings => UiText.L("Keine Gebäude"),
                HudPanel.Platoons => UiText.L("Noch kein Zug gebildet"),
                _ => UiText.L("Keine Einheiten"),
            }, 13, HudStyle.TextFaint));
            return;
        }

        foreach (var entry in entries)
        {
            var tile = BuildTile(panel, entry);
            _grid.AddChild(tile);
            foreach (var unit in entry.Units)
                _tiles[unit.Id] = tile;
        }
    }

    private HudTile BuildTile(HudPanel panel, Entry entry)
    {
        var units = entry.Units;
        var tile = new HudTile
        {
            Portrait = Hud.Portraits.Get(entry.Portrait, Hud.Player),
            CustomMinimumSize = HudStyle.Px(76, 84),
            Caption = entry.Name,
            Fallback = entry.Name,
            TooltipFactory = () => Tooltip(panel, entry),
        };
        tile.Activated += shift => OnClick(panel, entry, shift);
        tile.Cancelled += () => Jump(entry);

        // Lowest health as a hairline along the bottom edge, under the name (as the multi-selection grid's bar).
        var bar = new HudBar { CustomMinimumSize = new Vector2(0, HudStyle.Px(2)), MouseFilter = MouseFilterEnum.Ignore };
        bar.SetAnchorsPreset(LayoutPreset.BottomWide);
        bar.OffsetTop = -HudStyle.Px(3);
        bar.OffsetBottom = -HudStyle.Px(1);
        bar.OffsetLeft = HudStyle.Px(3);
        bar.OffsetRight = -HudStyle.Px(3);
        tile.AddChild(bar);
        _updaters.Add(() =>
        {
            var alive = units.Where(u => u.IsAlive).ToList();
            bar.Value = alive.Count == 0 ? 0 : alive.Min(u => u.MaxHp > 0 ? (float)u.Hp / u.MaxHp : 1);
            var selected = alive.Count > 0 && alive.All(u => Hud.Selection.SelectedIds.Contains(u.Id));
            tile.Highlight = selected;
            if (panel is HudPanel.Units or HudPanel.Platoons)
            {
                tile.Badge = alive.Count > 1 ? alive.Count.ToString() : "";
                return;
            }

            var u0 = alive.FirstOrDefault();
            if (u0 == null)
                return;
            if (u0.UnderConstruction)
            {
                tile.Progress = u0.BuildProgress.ToFloat() / Math.Max(u0.Stats.BuildTicks, 1);
                tile.Badge = "";
            }
            else if (HudCatalog.IsFactory(u0))
            {
                tile.Badge = u0.ProductionQueue.Count > 0 ? u0.ProductionQueue.Count.ToString() : "";
                tile.Progress = u0.ProductionQueue.Count > 0 && u0.ProductionPaid
                    ? u0.ProductionProgress.ToFloat() / Math.Max(World.RulesAdapter.ForBlueprint(u0.ProductionQueue[0]).BuildTicks, 1)
                    : -1;
            }
            else if (HudCatalog.IsResearchCenter(u0) && Hud.ResearchView is { Current: >= 0 } research && Hud.World.ResearchCatalog.TryGetValue(research.Current, out var def))
            {
                tile.Badge = research.Queue.Count.ToString();
                tile.Progress = research.Started ? (float)research.DoneOf(def.Id) : -1;
            }
            else if (panel == HudPanel.Build && !u0.IsStructure)
            {
                tile.Badge = u0.Order == UnitOrder.Idle ? "" : "•";
                tile.Progress = -1;
            }
            else
            {
                tile.Badge = "";
                tile.Progress = -1;
            }
        });
        return tile;
    }

    private Control Tooltip(HudPanel panel, Entry entry)
    {
        var alive = entry.Units.Where(u => u.IsAlive).ToList();
        var lines = new List<(string, string, Color?)>();
        if (alive.Count > 1)
        {
            foreach (var type in alive.GroupBy(u => u.TypeId).OrderByDescending(g => g.Count()).Take(6))
                lines.Add((HudCatalog.DisplayName(type.Key), $"{type.Count()}×", null));
        }
        else if (alive.FirstOrDefault() is { } unit)
        {
            lines.Add(("HP", $"{HudStyle.Number(unit.Hp)} / {HudStyle.Number(unit.MaxHp)}", null));
            if (unit.UnderConstruction)
                lines.Add((UiText.L("Im Bau"), UiText.F("{0} %", Mathf.RoundToInt(unit.BuildProgress.ToFloat() / Math.Max(unit.Stats.BuildTicks, 1) * 100)), HudStyle.Warn));
            if (unit.ProductionQueue.Count > 0)
                lines.Add((Menu.MenuText.T("translateTabBuildingsProductionLong", "Produktion"), HudCatalog.DisplayName(unit.ProductionQueue[0]), null));
        }

        if (panel == HudPanel.Platoons)
            return PlatoonTooltip(entry);
        var subtitle = alive.Count == 1 ? (alive[0].IsStructure ? entry.Subtitle : HudCatalog.EquipmentLine(alive[0].TypeId)) : UiText.P("{0} Einheit", "{0} Einheiten", alive.Count);
        var hint = panel switch
        {
            HudPanel.Units => UiText.L("Linksklick: wählen · Rechtsklick: zur nächsten springen"),
            HudPanel.Build => UiText.L("Linksklick: wählen und Baumenü öffnen · Rechtsklick: hinspringen"),
            _ => UiText.L("Linksklick: wählen · Rechtsklick: hinspringen"),
        };
        return HudTooltip.Build(entry.Name, subtitle, lines, hint);
    }

    // ------------------------------------------------------------------ clicks

    private void OnClick(HudPanel panel, Entry entry, bool shift)
    {
        var ids = entry.Units.Where(u => u.IsAlive).Select(u => u.Id).ToList();
        if (ids.Count == 0)
            return;
        var now = Time.GetTicksMsec() / 1000.0;
        var doubleClick = _lastClick.Key == entry.Key && now - _lastClick.Time < 0.4;
        _lastClick = (entry.Key, now);
        if (shift && ids.All(Hud.Selection.SelectedIds.Contains))
            Hud.DeselectFromRoster(ids);
        else
            Hud.SelectFromRoster(ids, additive: shift);
        if (panel == HudPanel.Build)
            Hud.BuildMenuRequested = Hud.Current.Constructors.Count > 0 || entry.Units.Any(HudCatalog.CanConstruct) || Hud.LcBuildPanel;
        if (doubleClick)
            Hud.ShowPanel(HudPanel.Selected);
        Hud.PlayClick();
    }

    /// <summary>The camera to the entry (a group: its next unit, round and round).</summary>
    private void Jump(Entry entry)
    {
        var alive = entry.Units.Where(u => u.IsAlive).ToList();
        if (alive.Count == 0)
            return;
        var index = entry.Key[0] == 'p' ? 0 : _cycle.GetValueOrDefault(entry.Key) % alive.Count; // a platoon: its leader
        _cycle[entry.Key] = index + 1;
        Hud.JumpTo(alive[index]);
    }
}
