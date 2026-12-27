using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI.Designer;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Tray above the command card and minimap with what the selection can make: unit designs (factory), buildings
/// (builders / LC base) or research topics (research centre), in the original tabs. Tiles show portrait, price,
/// hotkey and queue count; locked items (missing research) are greyed with the missing topics in the tooltip.
/// Left click queues / places / researches, Shift+click queues five, right click cancels the last queued item.
/// </summary>
public partial class HudTray : PanelContainer
{
    private const int Columns = 6;

    private enum TrayKind
    {
        None,
        Production,
        Build,
        Research,
    }

    private sealed class Item
    {
        public required HudTile Tile;
        public required Action<bool> Run;
        public Action? Update;
    }

    private readonly List<Item> _items = [];
    private TrayKind _kind;

    /// <summary>The tray shows a research centre's topics (the port's research window; World.GameClock's option "Pause im Forschungsfenster").</summary>
    public bool ShowsResearch => _kind == TrayKind.Research && Visible;
    private string _key = "";
    private int _tab;
    private string[] _tabs = [];
    private Rect2 _area;
    private Label _title = null!;
    private Label _info = null!;
    private HBoxContainer _tabBar = null!;
    private ScrollContainer _scroll = null!;
    private GridContainer _grid = null!;
    /// <summary>
    /// First tile, not one of the hotkey items: "Konstruktion" in production (opens the unit designer), "Forschungsbaum"
    /// in research (opens the research window, UI.ResearchTreeDialog).
    /// </summary>
    private HudTile? _designerTile;

    public GameHud Hud { get; set; } = null!;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        AddThemeStyleboxOverride("panel", HudStyle.Panel(9));
        Visible = false;

        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", HudStyle.Px(7));
        AddChild(box);

        var header = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        header.AddThemeConstantOverride("separation", HudStyle.Px(8));
        _title = HudStyle.Label("", 16, HudStyle.Text, HudStyle.Bold);
        header.AddChild(_title);
        _info = HudStyle.Label("", 12, HudStyle.TextDim);
        _info.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        header.AddChild(_info);
        header.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        _tabBar = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _tabBar.AddThemeConstantOverride("separation", HudStyle.Px(3));
        header.AddChild(_tabBar);
        box.AddChild(header);

        _scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            MouseFilter = MouseFilterEnum.Pass,
        };
        box.AddChild(_scroll);
        _grid = new GridContainer { Columns = Columns, MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _grid.AddThemeConstantOverride("h_separation", HudStyle.Px(5));
        _grid.AddThemeConstantOverride("v_separation", HudStyle.Px(5));
        _scroll.AddChild(_grid);
    }

    /// <summary>How far up the tray may grow (QA).</summary>
    public float TopLimit => _area.Position.Y;

    /// <summary>Available area (x, top limit, width, bottom); the tray is bottom-aligned inside it.</summary>
    public void LayoutIn(Rect2 area)
    {
        // The list's height depends on the area's height too (ApplyTileSizes), hidden or shown: a tray shown later has it right.
        var resize = !Mathf.IsEqualApprox(area.Size.X, _area.Size.X) || !Mathf.IsEqualApprox(area.Size.Y, _area.Size.Y);
        _area = area;
        if (resize)
            ApplyTileSizes();
        if (!Visible)
            return;
        var height = Mathf.Min(GetCombinedMinimumSize().Y, area.Size.Y);
        Position = new Vector2(area.Position.X, area.End.Y - height);
        Size = new Vector2(area.Size.X, height);
    }

    public void Refresh(HudSelection selection)
    {
        var (kind, key) = Decide(selection);
        if (kind == TrayKind.None)
        {
            Visible = false;
            _kind = kind;
            _key = "";
            return;
        }

        if (kind == TrayKind.Research)
            key += ":" + Hud.World.Player(Hud.Player).Research.Completed.Count;
        if (kind != _kind || key != _key)
        {
            var sameKind = kind == _kind && key.Split(':')[0] == _key.Split(':')[0];
            _kind = kind;
            _key = key;
            Rebuild(selection, keepTab: sameKind);
        }

        Visible = true;
        foreach (var item in _items)
            item.Update?.Invoke();
        if (_designerTile != null)
            _designerTile.Highlight = _kind == TrayKind.Research ? Hud.ResearchTreeOpen : Hud.DesignerOpen;
    }

    private (TrayKind, string) Decide(HudSelection s)
    {
        // B (build menu) wins, so a selection that also produces or researches can switch between them. LC's build panel is
        // the side's own (GameHud.LcBuildPanel): B opens it whatever is selected, and it shows while nothing is.
        var lc = Hud.LcBuildPanel && s.Constructors.Count == 0;
        var build = (TrayKind.Build, "B:" + (s.Constructors.Count > 0 ? HudCatalog.FactionOf(s.Constructors[0].TypeId).ToString() : lc ? "LC" : ""));
        if ((s.Constructors.Count > 0 || lc) && (Hud.BuildMenuRequested || Hud.Mode == HudMode.Place))
            return build;
        if (s.Factories.Count > 0)
            return (TrayKind.Production, "P:" + string.Join(",", s.Factories.Select(f => f.TypeId).Distinct().Order()) + ":" + DesignStore.Version);
        if (s.ResearchCenters.Count > 0)
            return (TrayKind.Research, "R");
        if ((s.Constructors.Count > 0 && s.Constructors.Count == s.Units.Count) || (lc && s.Units.Count == 0))
            return build;
        return (TrayKind.None, "");
    }

    public void NextTab(int direction)
    {
        if (_tabs.Length < 2)
            return;
        _tab = (_tab + direction + _tabs.Length) % _tabs.Length;
        Rebuild(Hud.Current, keepTab: true);
        Hud.PlayClick();
    }

    /// <summary>Tooltip of the first tile (debug: lets hidden screenshot runs show the tooltip styling).</summary>
    public Control? FirstTooltip() => _items.Count > 0 ? _items[0].Tile.TooltipFactory?.Invoke() : null;

    /// <summary>Runs the tile bound to this key (Controls.KeyActions.Tray; Shift: five).</summary>
    public bool ActivateHotkey(InputEventKey key)
    {
        var index = InputBindings.TrayIndexOf(key);
        if (index < 0 || index >= _items.Count)
            return false;
        _items[index].Run(key.ShiftPressed);
        return true;
    }

    // ------------------------------------------------------------------ building the grid

    private void Rebuild(HudSelection selection, bool keepTab)
    {
        foreach (var child in _grid.GetChildren())
        {
            _grid.RemoveChild(child);
            child.QueueFree();
        }

        _items.Clear();
        _designerTile = null;
        if (!keepTab)
            _tab = 0;

        switch (_kind)
        {
            case TrayKind.Production:
                BuildProduction(selection);
                break;
            case TrayKind.Build:
                BuildConstruction(selection);
                break;
            case TrayKind.Research:
                BuildResearch();
                break;

        }

        for (var i = 0; i < _items.Count; i++)
        {
            _items[i].Tile.Hotkey = i < KeyActions.TrayCount ? InputBindings.Label(KeyActions.Tray(i)) : "";
        }

        ApplyTileSizes();
        _scroll.ScrollVertical = 0;
    }

    private void ApplyTileSizes()
    {
        if (_area.Size.X <= 0)
            return;
        // Tile size from the available width; at most three and a half rows before scrolling, and no taller than what the area leaves
        // below the header, the tabs, the gaps and the margins (but one row): the tray grows up from the area's bottom and must not
        // reach down over the command card or the minimap, whose clicks it would take.
        // The one row does so where the card alone takes almost the whole height (a factory and combat units selected, 150 %): #224.
        var inner = _area.Size.X - HudStyle.Pxf(18);
        var gap = HudStyle.Pxf(5);
        var tileWidth = Mathf.Floor((inner - gap * (Columns - 1) - HudStyle.Pxf(8)) / Columns);
        var tileHeight = Mathf.Floor(tileWidth * (_kind == TrayKind.Production ? 1.24f : 1.08f));
        foreach (var item in _items)
            item.Tile.CustomMinimumSize = new Vector2(tileWidth, tileHeight);
        if (_designerTile != null)
            _designerTile.CustomMinimumSize = new Vector2(tileWidth, tileHeight);
        var rows = Mathf.CeilToInt((_items.Count + (_designerTile != null ? 1 : 0)) / (float)Columns);
        var visibleRows = Mathf.Min(rows, 3.5f);
        var rowHeight = tileHeight + gap;
        // What the tray is taller than its list, from the real minimum sizes (the list's own part in both cancels out).
        var around = GetCombinedMinimumSize().Y - _scroll.GetCombinedMinimumSize().Y;
        var room = Mathf.Max(_area.Size.Y - around, rowHeight);
        _scroll.CustomMinimumSize = new Vector2(0, Mathf.Min(Mathf.Max(visibleRows, 1) * rowHeight, room));
    }

    private void SetTabs(IEnumerable<string> tabs)
    {
        _tabs = tabs.ToArray();
        if (_tab >= _tabs.Length)
            _tab = 0;
        foreach (var child in _tabBar.GetChildren())
        {
            _tabBar.RemoveChild(child);
            child.QueueFree();
        }

        if (_tabs.Length < 2)
            return;
        for (var i = 0; i < _tabs.Length; i++)
        {
            var index = i;
            var button = new Button
            {
                Text = _tabs[i],
                FocusMode = FocusModeEnum.None,
                ToggleMode = true,
                ButtonPressed = i == _tab,
                CustomMinimumSize = new Vector2(HudStyle.Px(58), HudStyle.Px(24)),
                TooltipText = InputBindings.Label(KeyActions.TrayNextTab) is { Length: > 0 } tabKey ? UiText.F("{0}: nächster Reiter", tabKey) : "",
            };
            button.AddThemeFontSizeOverride("font_size", HudStyle.Px(13));
            if (i == _tab)
                button.AddThemeColorOverride("font_pressed_color", HudStyle.Accent.Lightened(0.4f));
            button.Pressed += () =>
            {
                _tab = index;
                Rebuild(Hud.Current, keepTab: true);
                Hud.PlayClick();
            };
            _tabBar.AddChild(button);
        }
    }

    private HudTile AddTile(Texture2D? portrait, string caption, int cost, Action<bool> run, Action? cancel, Func<Control> tooltip, Action<HudTile>? update)
    {
        var tile = new HudTile
        {
            Portrait = portrait,
            Glyph = portrait == null ? "research" : null,
            Caption = caption,
            Cost = cost,
            Fallback = caption,
            TooltipFactory = tooltip,
        };
        tile.Activated += shift => run(shift);
        if (cancel != null)
            tile.Cancelled += cancel;
        _grid.AddChild(tile);
        _items.Add(new Item { Tile = tile, Run = run, Update = update == null ? null : () => update(tile) });
        return tile;
    }

    // ------------------------------------------------------------------ production

    private void BuildProduction(HudSelection selection)
    {
        // Union over all selected factories (e.g. civil and weapon production together).
        var types = selection.Factories.GroupBy(f => f.TypeId).ToList();
        var designs = types.SelectMany(g => HudCatalog.DesignsFor(Hud.World, g.First()))
            .DistinctBy(d => d.Blueprint).OrderBy(d => d.Group).ThenBy(d => d.Custom ? 0 : 1).ThenBy(d => d.Stats.Cost).ToList();
        var groups = designs.Select(d => d.Group).Distinct().ToList();
        SetTabs(groups.Select(HudCatalog.GroupTitle));
        _title.Text = Menu.MenuText.T("translateTabBuildingsProductionLong", "Produktion");
        _info.Text = types.Count > 1 ? UiText.P("{0} Fabrik", "{0} Fabriken", selection.Factories.Count)
            : selection.Factories.Count > 1 ? $"{selection.Factories.Count} × {HudCatalog.DisplayName(types[0].Key)}" : HudCatalog.DisplayName(types[0].Key);

        // Konstruktionszentrum first, so it never scrolls away: design new units for this faction (G, not a tray hotkey).
        _designerTile = new DesignerTile
        {
            Caption = Menu.MenuText.T("translateCommandConstruction", "Konstruktion"),
            SubCaption = UiText.L("Neuer Entwurf"),
            Hotkey = InputBindings.Label(KeyActions.Designer),
            TooltipFactory = () => HudTooltip.Build(Menu.MenuText.T("translateCommandConstruction", "Konstruktion"),
                Menu.MenuText.T("translateCommandConstructionDescription", "Konstruktionsfenster öffnen"),
                [], UiText.L("Eigene Einheiten aus Chassis und Waffen entwerfen") +
                    (InputBindings.Label(KeyActions.Designer) is { Length: > 0 } designerKey ? UiText.F(" · Taste: {0}", designerKey) : "")),
        };
        _designerTile.Activated += _ => Hud.ToggleDesigner();
        _grid.AddChild(_designerTile);

        var group = groups.Count > 0 ? groups[Mathf.Min(_tab, groups.Count - 1)] : DesignGroup.Land;
        foreach (var design in designs.Where(d => d.Group == group))
        {
            var tile = AddTile(Hud.Portraits.Get(design.Blueprint, Hud.Player), design.Name, Hud.World.ProductionCost(Hud.Player, design.Stats),
                shift => Hud.Produce(design, shift),
                () => Hud.CancelProduction(design),
                () => DesignTooltip(design),
                tile =>
                {
                    var locked = !Hud.World.MeetsRequirements(Hud.Player, design.Stats.RequiredResearch);
                    // The price includes the best researched shield generator production fits (SimWorld.ProductionCost).
                    var price = Hud.World.ProductionCost(Hud.Player, design.Stats);
                    if (tile.Cost != price)
                        tile.Cost = price;
                    tile.Locked = locked;
                    tile.Expensive = !locked && Hud.World.Player(Hud.Player).Money < price;
                    var queued = Hud.Current.Factories.Sum(f => f.ProductionQueue.Count(b => b == design.Blueprint));
                    tile.Badge = queued > 0 ? queued.ToString() : "";
                    var current = Hud.Current.Factories.FirstOrDefault(f => f.ProductionQueue.Count > 0 && f.ProductionQueue[0] == design.Blueprint);
                    tile.Progress = current is { ProductionPaid: true } ? current.ProductionProgress.ToFloat() / Math.Max(design.Stats.BuildTicks, 1) : -1;
                });
            tile.SubCaption = design.Custom ? UiText.L("Eigener Entwurf") : HudCatalog.MainPartName(design.Blueprint);
        }
    }

    private Control DesignTooltip(UnitDesign design)
    {
        var s = design.Stats;
        var shield = Hud.World.BestShield(Hud.Player, s);
        var lines = new List<(string, string, Color?)>
        {
            (UiText.L("Kosten"), $"{HudStyle.Number(Hud.World.ProductionCost(Hud.Player, s))} CR", HudStyle.Credits),
            (UiText.L("Bauzeit"), HudStyle.Duration(s.BuildTicks), null),
            ("HP", HudStyle.Number(s.MaxHp), null),
        };
        if (shield != null)
            lines.Add((Menu.MenuText.T("translateOptionsSelectionPowerShield", "Energieschild"), $"{HudStyle.Number(shield.Max)} · {HudCatalog.Name(shield.Id)} (+{HudStyle.Number(shield.Cost)} CR)", HudSelectionPanel.ShieldColor));
        else if (s.ShieldOptions.Count > 0)
            lines.Add((Menu.MenuText.T("translateOptionsSelectionPowerShield", "Energieschild"), UiText.L("– (noch nicht erforscht)"), HudStyle.TextFaint));
        if (s.Armor > 0)
            lines.Add((UiText.L("Panzerung"), UiText.F("{0} %", s.Armor), null));
        if (s.Speed.ToFloat() > 0)
            lines.Add((UiText.L("Geschwindigkeit"), UiText.F("{0:0.#}", s.Speed.ToFloat()), null));
        foreach (var w in s.Weapons.GroupBy(w => w.Id))
            lines.Add((HudCatalog.Name(w.Key), UiText.F("{0} Schaden · RW {1:0}{2}", WeaponRating.Damage(Hud.World, Hud.Player, w.First()), w.First().Range.ToFloat(), (w.Count() > 1 ? $" · {w.Count()}×" : "")), null));
        if (s.Harvest != null)
            lines.Add((UiText.L("Container"), s.Harvest.Capacity.ToString(), null));
        var missing = HudCatalog.MissingResearch(Hud.World, Hud.Player, s.RequiredResearch).ToList();
        return HudTooltip.Build(design.Name, design.Custom ? UiText.F("Eigener Entwurf · {0}", design.Equipment) : design.Equipment, lines, UiText.L("Linksklick: produzieren · Shift: 5× · Rechtsklick: abbrechen"),
            missing.Count > 0 ? UiText.F("Benötigt Forschung: {0}", string.Join(", ", missing)) : null);
    }

    // ------------------------------------------------------------------ construction

    private void BuildConstruction(HudSelection selection)
    {
        var faction = selection.Constructors.Count > 0 ? HudCatalog.FactionOf(selection.Constructors[0].TypeId) : Hud.Faction;
        var buildings = HudCatalog.Buildings(faction).Where(b => HudCatalog.Reachable(Hud.World, b.Stats.RequiredResearch)).ToList();
        var groups = buildings.Select(b => b.Group).Distinct().ToList();
        SetTabs(groups.Select(HudCatalog.GroupTitle));
        _title.Text = Menu.MenuText.T("translateTabBuildLong", "Bauen");
        _info.Text = selection.Constructors.Count == 0 ? UiText.L("Lieferung per Transporter")
            : UiText.P("{0} Baufahrzeug", "{0} Baufahrzeuge", selection.Constructors.Count);

        var group = groups.Count > 0 ? groups[Mathf.Min(_tab, groups.Count - 1)] : BuildingGroup.Production;
        foreach (var building in buildings.Where(b => b.Group == group))
        {
            // A delivered building waits in the side's queue: the tile counts its orders, a right-click takes the newest back.
            var delivered = building.Stats.Structure?.DeliveredBy != null;
            AddTile(Hud.Portraits.Get(building.Blueprint, Hud.Player), building.Name, building.Stats.Cost,
                _ => Hud.BeginPlacement(building),
                delivered ? () => Hud.CancelDelivery(building) : null,
                () => BuildingTooltip(building),
                tile =>
                {
                    var locked = !Hud.World.MeetsRequirements(Hud.Player, building.Stats.RequiredResearch);
                    tile.Locked = locked;
                    tile.Expensive = !locked && Hud.World.Player(Hud.Player).Money < building.Stats.Cost;
                    tile.Highlight = Hud.Mode == HudMode.Place && Hud.Ghost.Design?.Type == building.Type;
                    if (delivered)
                    {
                        var waiting = Hud.WaitingDeliveries(building.Type);
                        tile.Badge = waiting > 0 ? waiting.ToString() : "";
                    }
                });
        }
    }

    private Control BuildingTooltip(BuildingDesign building)
    {
        var s = building.Stats;
        var lines = new List<(string, string, Color?)>
        {
            (UiText.L("Kosten"), $"{HudStyle.Number(s.Cost)} CR", HudStyle.Credits),
            (UiText.L("Bauzeit"), HudStyle.Duration(s.BuildTicks), null),
            ("HP", HudStyle.Number(s.MaxHp), null),
        };
        if (s.Structure is { } st)
        {
            if (st.PowerProduced > 0)
                lines.Add((Menu.MenuText.T("translateInterfaceBarEnergy", "Energie"), $"+{st.PowerProduced}", HudStyle.Power));
            if (st.PowerNeeded > 0)
                lines.Add((UiText.L("Verbrauch"), $"{st.PowerNeeded}", null));
        }

        foreach (var w in s.Weapons.GroupBy(w => w.Id))
            lines.Add((HudCatalog.Name(w.Key), UiText.F("{0} Schaden · RW {1:0}", WeaponRating.Damage(Hud.World, Hud.Player, w.First()), w.First().Range.ToFloat()), null));
        var delivered = s.Structure?.DeliveredBy != null;
        if (delivered)
            lines.Add((UiText.L("Bestellt"), Hud.WaitingDeliveries(building.Type).ToString(), null));
        var missing = HudCatalog.MissingResearch(Hud.World, Hud.Player, s.RequiredResearch).ToList();
        var role = s.Structure?.Role switch
        {
            StructureRole.Factory => UiText.L("Produziert Einheiten"),
            StructureRole.Mine => UiText.L("Fördert Erz-Container aus dem Boden"),
            StructureRole.Refinery => UiText.L("Verarbeitet Container zu Credits"),
            StructureRole.MiningRefinery => UiText.L("Fördert und verarbeitet Erz zu Credits"),
            StructureRole.PowerPlant => UiText.L("Erzeugt Energie"),
            StructureRole.ResearchCenter => UiText.L("Erforscht neue Technologien"),
            _ => s.Weapons.Count > 0 ? UiText.L("Verteidigungsanlage") : null,
        };
        return HudTooltip.Build(building.Name, role, lines, delivered ? UiText.L("Linksklick: platzieren · Rechtsklick: Bestellung zurücknehmen") : UiText.L("Linksklick: platzieren"),
            missing.Count > 0 ? UiText.F("Benötigt Forschung: {0}", string.Join(", ", missing)) : null);
    }

    // ------------------------------------------------------------------ research

    private void BuildResearch()
    {
        var world = Hud.World;
        var state = world.Player(Hud.Player).Research;
        var topics = HudCatalog.ResearchTopics(world, Hud.Faction);
        var open = topics.Where(t => !state.Has(t.Id)).ToList();
        var groups = open.Select(t => t.Group).Distinct().ToList();
        SetTabs(groups.Select(HudCatalog.GroupTitle));
        _title.Text = Menu.MenuText.T("translateCommandResearch", "Forschung");
        _info.Text = UiText.F("{0} / {1} erforscht", topics.Count - open.Count, topics.Count);

        // The research window (the whole tree with chains and the queue) first, so it never scrolls away.
        var treeKey = InputBindings.Label(KeyActions.ResearchTree);
        _designerTile = new HudTile
        {
            Glyph = "research",
            Caption = UiText.L("Forschungsbaum"),
            SubCaption = UiText.L("Alle Themen"),
            Hotkey = treeKey,
            TooltipFactory = () => HudTooltip.Build(UiText.L("Forschungsbaum"), UiText.L("Alle Themen der Rasse mit ihren Voraussetzungen, Ketten und der Warteschlange"),
                [], treeKey.Length > 0 ? UiText.F("Taste: {0}", treeKey) : null),
        };
        _designerTile.Activated += _ => Hud.ToggleResearchTree();
        _grid.AddChild(_designerTile);

        var group = groups.Count > 0 ? groups[Mathf.Min(_tab, groups.Count - 1)] : ResearchGroup.Chassis;
        // Available topics first, then those still waiting for prerequisites (a click queues them with those).
        foreach (var topic in open.Where(t => t.Group == group).OrderBy(t => world.CanResearch(Hud.Player, t.Id) ? 0 : 1).ThenBy(t => t.Def.Cost))
        {
            AddTile(topic.Mesh != null ? Hud.Portraits.Get(topic.Mesh, Hud.Player) : null, topic.Name, world.ResearchCost(topic.Def),
                _ => Hud.Research(topic),
                () => Hud.CancelResearchTopic(topic.Id),
                () => ResearchTooltip(topic),
                tile =>
                {
                    // The research as the HUD shows it (with commands still waiting for the next tick, GameHud.Panels.cs).
                    var view = Hud.ResearchView;
                    var topicState = ResearchTreeDialog.StateOf(world, view, topic.Id, out _);
                    tile.Locked = topicState is ResearchTopicState.Chain or ResearchTopicState.Blocked;
                    tile.Expensive = !tile.Locked && !view.IsQueued(topic.Id) && ResearchCredits(world) < FirstResearchPayment(world, topic.Def);
                    tile.Badge = topicState == ResearchTopicState.Paused ? "‖" : view.IsQueued(topic.Id) ? QueueNumber(view, topic.Id).ToString() : "";
                    tile.Highlight = topic.Id == view.Current;
                    tile.Progress = view.IsStarted(topic.Id) ? (float)view.DoneOf(topic.Id) : -1;
                });
        }
    }

    private int _researchCentres, _researchCredits;
    private ulong _researchMeansFrame = ulong.MaxValue;

    /// <summary>
    /// What research on a topic not queued would pay first, with the player's research centres in every world (the price is
    /// paid in parts, SimWorld.ResearchFirstPayment): what the tile's "too expensive" tint compares the credits with.
    /// </summary>
    private int FirstResearchPayment(SimWorld world, Earth2150.Simulation.Economy.ResearchDef def)
    {
        CountResearchMeans(world);
        return SimWorld.ResearchFirstPayment(world.ResearchCost(def), 0, world.ResearchTicksWith(def, _researchCentres), _researchCentres);
    }

    /// <summary>
    /// The credits research is paid from: in a campaign both worlds share each payment, so the tint compares it with the
    /// credits of both (a hint: a world without research centres pays no share, SimWorld.ResearchCreditsEverywhere).
    /// </summary>
    private int ResearchCredits(SimWorld world)
    {
        CountResearchMeans(world);
        return _researchCredits;
    }

    /// <summary>The player's research centres and credits in every world, counted once per frame.</summary>
    private void CountResearchMeans(SimWorld world)
    {
        var frame = Engine.GetProcessFrames();
        if (frame == _researchMeansFrame)
            return;
        _researchCentres = world.ResearchCentresEverywhere(Hud.Player);
        _researchCredits = world.ResearchCreditsEverywhere(Hud.Player);
        _researchMeansFrame = frame;
    }

    /// <summary>A queued topic's number among the topics not paused (the original's research numbers).</summary>
    private static int QueueNumber(Simulation.Economy.ResearchState state, int id)
    {
        var number = 0;
        foreach (var queued in state.Queue)
        {
            if (!state.IsPaused(queued))
                number++;
            if (queued == id)
                return number;
        }

        return 0;
    }

    private Control ResearchTooltip(ResearchTopic topic)
    {
        var state = Hud.ResearchView;
        var lines = new List<(string, string, Color?)>
        {
            (UiText.L("Kosten"), $"{HudStyle.Number(Hud.World.ResearchCost(topic.Def))} CR", HudStyle.Credits),
            (UiText.L("Zeit"), HudStyle.Duration(Hud.World.ResearchTicks(topic.Def)), null),
        };
        foreach (var r in topic.Def.Requires)
        {
            var name = Hud.World.ResearchCatalog.TryGetValue(r, out var def) ? HudCatalog.ResearchName(def.Name) : $"#{r}";
            var done = state.Has(r);
            lines.Add((done ? UiText.L("✓ Voraussetzung") : state.Queue.Contains(r) ? UiText.L("… Voraussetzung") : UiText.L("✗ Voraussetzung"), name, done ? HudStyle.Good : HudStyle.Bad));
        }

        // The chain a click queues, with the original research tree's totals.
        var topicState = ResearchTreeDialog.StateOf(Hud.World, state, topic.Id, out var chain);
        if (chain is { Count: > 1 })
        {
            var (cost, ticks) = Hud.World.ResearchChainTotals(Hud.Player, chain);
            lines.Add((UiText.P("Kette: {0} Thema", "Kette: {0} Themen", chain.Count), ResearchTreeDialog.Printf(
                Menu.MenuText.T("translateResearchTreeCostFormat", "Gesamtkosten: %d", raw: true), cost, formatThousands: true) + " CR", HudStyle.Credits));
            lines.Add(("", ResearchTreeDialog.TotalTimeText(ticks), null));
        }

        var hint = topicState switch
        {
            ResearchTopicState.Researching or ResearchTopicState.Queued => Menu.MenuText.T("translateResearchTipPauseCancel", "Linksklick: PAUSE\nRechtsklick: ABBRUCH", raw: true),
            ResearchTopicState.Paused => Menu.MenuText.T("translateResearchTipResumeCancel", "Linksklick: FORTFAHREN\nRechtsklick: ABBRUCH", raw: true),
            ResearchTopicState.Chain => UiText.L("Linksklick: mit den fehlenden Voraussetzungen erforschen"),
            _ => Menu.MenuText.T("translateResearchTipResearch", "Linksklick: FORSCHEN", raw: true),
        };
        return HudTooltip.Build(topic.Name, HudCatalog.GroupTitle(topic.Group), lines, hint.Replace("\r", ""));
    }
}
