using Earth2150.Audio;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI.Designer;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>The local player's current selection, split by what the units can do.</summary>
public sealed class HudSelection
{
    public List<Unit> Units { get; } = [];
    public List<Unit> Mobile { get; } = [];
    public List<Unit> Armed { get; } = [];
    public List<Unit> Harvesters { get; } = [];
    /// <summary>Builders (ED/UCS) and LC bases that deliver buildings.</summary>
    public List<Unit> Constructors { get; } = [];
    public List<Unit> Factories { get; } = [];
    public List<Unit> ResearchCenters { get; } = [];
    /// <summary>Repair units (RepTure), supply transporters and units with ammunition weapons (GameHud.Support.cs).</summary>
    public List<Unit> Repairers { get; } = [];
    public List<Unit> Suppliers { get; } = [];
    public List<Unit> AmmoUnits { get; } = [];
    /// <summary>Finished supply centres: their transporters' rally point and "Reaktion" (GameHud.Support.cs).</summary>
    public List<Unit> SupplyCentres { get; } = [];
    /// <summary>The platoons the selection holds (whole ones, see Controls.PlatoonSelection) and the loose units that could join one (GameHud.Platoons.cs).</summary>
    public List<Platoon> Platoons { get; } = [];
    public List<Unit> Joinable { get; } = [];
    /// <summary>Minelayers (GameHud.Mines.cs).</summary>
    public List<Unit> Minelayers { get; } = [];
    public Unit? Primary => Units.Count > 0 ? Units[0] : null;
}

public enum HudMode
{
    None,
    Place,
    Attack,
    Rally,
    /// <summary>Wall or bridge line placement (see GameHud.Works.cs).</summary>
    Line,
    /// <summary>Repair target: click a damaged own unit or building (see GameHud.Support.cs).</summary>
    Repair,
    /// <summary>Add to a platoon: click own units (GameHud.Platoons.cs).</summary>
    PlatoonAdd,
    /// <summary>Remove from a platoon: click a member (GameHud.Platoons.cs).</summary>
    PlatoonRemove,
    /// <summary>Take-over target: click a disabled enemy unit or building (see GameHud.Refit.cs).</summary>
    Capture,
    /// <summary>Upgrade target: click an own unit or building (UPG1 repair units, GameHud.Refit.cs).</summary>
    Upgrade,
    /// <summary>Repaint target: click an own or allied unit (GameHud.Refit.cs).</summary>
    Repaint,
    /// <summary>Patrol: click the second point (GameHud.Orders.cs).</summary>
    Patrol,
    /// <summary>Escort: click an own unit (GameHud.Orders.cs).</summary>
    Escort,
    /// <summary>Minelayers: click cells, drag a field or a line (GameHud.Mines.cs).</summary>
    Mines,
    /// <summary>Super weapon target: click a point anywhere (GameHud.SuperWeapons.cs).</summary>
    SuperFire,
    /// <summary>Weather control order: click where the weather goes (GameHud.SuperWeapons.cs).</summary>
    Weather,
    /// <summary>Teleporter destination: click the teleporter the selected ones send to (GameHud.Teleport.cs).</summary>
    Teleport,
    /// <summary>Mining place: click a mine (transporters) or ore (digging harvesters) (GameHud.Routes.cs).</summary>
    RouteSource,
    /// <summary>Processing place: click a refinery or transport base (GameHud.Routes.cs).</summary>
    RouteDestination,
}

/// <summary>
/// In-game command HUD: selection panel (bottom left, right of the panel tabs), command card (left of the minimap), production / build /
/// research tray (above the command card and minimap), building placement, attack and rally targeting, rally flags,
/// floating credits and toasts. Created by Main.SetupGameplay with everything it needs; owns its own child controls.
/// <para>
/// Hotkeys are rebindable physical keys (Controls.KeyActions; defaults in brackets, US positions): stop [Z], attack [X],
/// harvest [C], build menu [B], rally point [V], Esc cancel; tray items [T Y I O P J K L N M], next tab [Tab]. Placement:
/// rotate [R] or Shift+wheel, left click places (Shift keeps placing), right click / Esc cancels. The designer key [G]
/// opens the unit designer (Konstruktionszentrum) while a factory is selected; it or Esc closes it. Labels show the
/// current binding on the user's layout; the HUD rebuilds when bindings change.
/// </para>
/// Debug: "--hud-demo=select|multi|production|production-wait|build|place|place-blocked|research|rally|feedback|designer|
/// designer-unit|combat" sets up a state for hidden screenshot runs; "--hud-player=N" switches the local player for it.
/// "combat" follows a unit under shield, laser or ion fire (GameHud.Combat.cs).
/// "--hud-demo=designer-check" (headless) runs <see cref="UnitDesigner.SelfTest"/> and quits.
/// </summary>
public partial class GameHud : Control
{
    public SimWorld World { get; set; } = null!;
    public SimulationView View { get; set; } = null!;
    public SelectionController Selection { get; set; } = null!;
    public Camera.RtsCamera Camera { get; set; } = null!;
    public int Player { get; set; }
    public TerrainGrid Terrain { get; set; } = null!;
    /// <summary>Ground point under a screen position (terrain ray cast), or null.</summary>
    public Func<Vector2, Vector3?> PickGround { get; set; } = _ => null;

    /// <summary>Current physical keys of the tray tiles (rebindable, see Controls.KeyActions.Tray).</summary>
    public static Key[] TrayKeys => Enumerable.Range(0, KeyActions.TrayCount).Select(i => InputBindings.PrimaryKey(KeyActions.Tray(i))).ToArray();
    // Current physical keys (rebindable; the QA driver presses these).
    public static Key StopKey => InputBindings.PrimaryKey(KeyActions.Stop);
    public static Key AttackKey => InputBindings.PrimaryKey(KeyActions.Attack);
    public static Key HarvestKey => InputBindings.PrimaryKey(KeyActions.Harvest);
    public static Key BuildKey => InputBindings.PrimaryKey(KeyActions.Build);
    public static Key RallyKey => InputBindings.PrimaryKey(KeyActions.Rally);
    public static Key DesignerKey => InputBindings.PrimaryKey(KeyActions.Designer);

    private Control _root = null!;
    private HudSelectionPanel _selectionPanel = null!;
    private HudCommandCard _commandCard = null!;
    private HudTray _tray = null!;
    private HudToasts _toasts = null!;
    private PanelContainer _hint = null!;
    private WrappedLabel _hintLabel = null!;
    /// <summary>The hint's text on one line, and what its frame adds, in pixels.</summary>
    private float _hintTextWidth;
    private Vector2 _hintFrame;
    private Node3D _worldRoot = null!;
    private PlacementGhost _ghost = null!;
    private ShipyardSpots _shipyardSpots = null!;
    private PlannedBuildings _plannedBuildings = null!; // made in _Ready, before the per-frame refresh (UpdateMode) and the QA driver's PlannedBuildings read, which come after it
    private RallyMarkers _rally = null!;
    private UnitDesigner _designer = null!;
    private readonly DesignerState _designerState = new();
    private Vector2 _laidOutFor;
    private ResourceBar? _topBar;

    /// <summary>Where the F1 help ends, in pixels; the edge below the top bar while it is hidden.</summary>
    private float HelpBottom => _topBar?.HelpBottom ?? HudStyle.TopEdge;

    /// <summary>
    /// Has the mission's panel place its goals now and gives where they end, 0 while no goal shows (its panel stands in the same
    /// HUD layer, the mission's and the home base's each have one). The panel comes after this HUD in the frame, so what is
    /// placed below the goals here asks for them this way and not for their last place.
    /// </summary>
    private float PlaceGoals() => GetParent()?.GetNodeOrNull<MissionPanel>(MissionPanel.NodeName)?.PlaceGoals() ?? 0;

    /// <summary>Where the mission's "end mission" button ends, 0 while it does not show.</summary>
    private float EndButtonBottom => GetParent()?.GetNodeOrNull<MissionPanel>(MissionPanel.NodeName)?.EndButtonBottom ?? 0;

    /// <summary>
    /// Where the toasts begin: below the help, and below the network game's texts when those had to stand below the bar
    /// (<see cref="Net.NetGame.TextsBottom"/>).
    /// </summary>
    private float ToastsTop => Mathf.Max(HelpBottom, Net.NetGame.TextsBottom) + 10;

    /// <summary>Where the toasts end with four of them on show: a window over the field begins below.</summary>
    public float ToastsBottom => _toasts is { } toasts && IsInstanceValid(toasts) ? toasts.Position.Y + HudToasts.FullHeight : 0;

    private string _selectionKey = "";
    private readonly List<int> _rallyIds = [];

    public PortraitCache Portraits { get; private set; } = null!;
    public HudSelection Current { get; private set; } = new();
    public HudMode Mode { get; private set; }
    public ParFaction Faction { get; private set; } = ParFaction.ED;
    /// <summary>False while the side is only the ED default: neither the setup nor the player's units gave it (the music then stays generic).</summary>
    public bool FactionKnown { get; private set; }
    /// <summary>
    /// The side a player chose in the skirmish setup, when there is one (null otherwise). It wins over the units: a game
    /// type that clears the map ("Nur ein Baufahrzeug") gives the player its first unit (CreateDefaultUnit) only after the
    /// HUD is built, and LC's first unit is its probe, which builds nothing.
    /// </summary>
    public Func<int, ParFaction?>? ChosenFaction { get; init; }
    /// <summary>Build menu opened with B for a mixed selection (builder-only selections show it automatically).</summary>
    public bool BuildMenuRequested { get; set; }
    /// <summary>
    /// LC builds from a panel of the side's own, whatever is selected (Earth2150.exe 0x4EE0F0, built when the side is bound to
    /// its world, 0x47D650): its buildings are ordered into the delivery queue (Simulation.SimWorld.LcDelivery).
    /// </summary>
    public bool LcBuildPanel => Faction == ParFaction.LC;
    public PlacementGhost Ghost => _ghost;
    /// <summary>The spots in view where the shipyard being placed fits (QA).</summary>
    public ShipyardSpots ShipyardSpots => _shipyardSpots;
    /// <summary>The buildings in the player's builders' order lists, planned on the ground (QA).</summary>
    public PlannedBuildings PlannedBuildings => _plannedBuildings;

    // ------------------------------------------------------------------ setup

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;

        var demoPlayer = Arg("hud-player");
        if (int.TryParse(demoPlayer, out var forced))
        {
            Player = forced;
            Selection.Player = forced;
            if (GetParent()?.GetNodeOrNull<ResourceBar>("ResourceBar") is { } bar)
                bar.Player = forced;
        }

        Faction = DetectFaction();
        HudStyle.SetFaction(Faction);
        SetupCursor();

        Portraits = new PortraitCache { Name = "Portraits" };
        AddChild(Portraits);

        _worldRoot = new Node3D { Name = "HudWorld" };
        View.AddChild(_worldRoot);
        _ghost = new PlacementGhost
        {
            Name = "PlacementGhost", World = World, Terrain = Terrain, Height = View.HeightSampler,
            KnownOre = (x, y) => View.Ore?.ShownOre(x, y) ?? 0, Marks = () => View.Marks, KnownSites = () => KnownSites,
        };
        _worldRoot.AddChild(_ghost);
        _shipyardSpots = new ShipyardSpots(World, () => View.Marks, () => KnownSites);
        _plannedBuildings = new PlannedBuildings(World, () => View.Marks, () => KnownSites);
        _rally = new RallyMarkers { Name = "RallyMarkers", World = World, HeightOn = View.HeightOn, Color = HudStyle.Accent.Lightened(0.2f) };
        _worldRoot.AddChild(_rally);
        SetupWorks();

        Selection.ModalInput = OnModalInput;
        Selection.DragCancel = StepBackDrag;
        Selection.SelectionChanged += OnSelectionChanged;
        View.TickEvents += OnTickEvents;
        View.Stepped += OnViewStepped; // GameHud.KnownSites.cs
        InputBindings.Changed += OnBindingsChanged;
        UiText.Changed += OnBindingsChanged; // "Sprache der Oberfläche" changed in the pause menu: rebuild the panels
        Menu.GameSettings.MouseSchemeChanged += OnBindingsChanged; // "Maussteuerung": the hints name the click that orders

        Build();
        if (Arg("hud-demo") is { Length: > 0 } demo)
            Callable.From(() => RunDemo(demo)).CallDeferred();
    }

    public override void _ExitTree()
    {
        RestoreSuspendedKeys();
        InputBindings.Changed -= OnBindingsChanged;
        UiText.Changed -= OnBindingsChanged;
        Menu.GameSettings.MouseSchemeChanged -= OnBindingsChanged;
        if (View != null)
        {
            View.TickEvents -= OnTickEvents;
            View.Stepped -= OnViewStepped;
        }

        if (Selection != null)
        {
            Selection.SelectionChanged -= OnSelectionChanged;
            Selection.ModalInput = null;
            Selection.DragCancel = null;
        }

        Input.SetDefaultCursorShape();
        TeardownCursor();
        TeardownWorks();
    }

    /// <summary>Rebinding or a new UI language (options in the pause menu): rebuild the panels so key labels and texts follow.</summary>
    private void OnBindingsChanged()
    {
        _laidOutFor = default;
        RelabelEdgeGrid();
        if (Mode != HudMode.None)
            UpdateHint();
    }

    /// <summary>(Re)creates all panels for the current resolution.</summary>
    private void Build()
    {
        var designerOpen = DesignerOpen;
        _root?.QueueFree();
        _laidOutFor = GetViewportRect().Size;
        HudStyle.SetScale(_laidOutFor);
        _topBar = GetParent()?.GetNodeOrNull<ResourceBar>(ResourceBar.NodeName);
        _topBar?.Rebuild(); // at the scale, side, language and keys the panels below are built for

        _root = new Control { Name = "Root", MouseFilter = MouseFilterEnum.Ignore, Theme = HudStyle.CreateTheme() };
        _root.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_root);

        _selectionPanel = new HudSelectionPanel { Name = "SelectionPanel", Hud = this };
        _commandCard = new HudCommandCard { Name = "CommandCard", Hud = this };
        _tray = new HudTray { Name = "Tray", Hud = this };
        _toasts = new HudToasts { Name = "Toasts" };
        _root.AddChild(_selectionPanel);
        _root.AddChild(_commandCard);
        _root.AddChild(_tray);
        BuildPanels(); // the panel tabs, the lists and the platoon icons (GameHud.Panels.cs)

        _hint = new PanelContainer { Name = "ModeHint", MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        _hint.AddThemeStyleboxOverride("panel", HudStyle.Box(new Color(0.02f, 0.025f, 0.03f, 0.85f), HudStyle.Accent with { A = 0.6f }, 1, 4, 6));
        _hintLabel = new WrappedLabel();
        _hintLabel.AddThemeFontSizeOverride("font_size", HudStyle.Px(14));
        _hintLabel.AddThemeFontOverride("font", HudStyle.Medium);
        _hintLabel.AddThemeColorOverride("font_color", HudStyle.Text);
        _hint.AddChild(_hintLabel);
        _root.AddChild(_hint);
        _hintFrame = _hint.GetThemeStylebox("panel").GetMinimumSize();
        BuildWindows(designerOpen); // above everything before (GameHud.Windows.cs)
        _root.AddChild(_toasts);
        _selectionKey = "";
        UpdateHint();
    }

    private void UpdateHint()
    {
        var text = Mode switch
        {
            HudMode.Place => UiText.F("{0} ({1} CR)   ·   Linksklick: platzieren (Shift: mehrere)   ·   " +
                             "{2}Shift+Mausrad: drehen   ·   Rechtsklick / Esc: abbrechen", _ghost.Design?.Name, HudStyle.Number(_ghost.Design?.Stats.Cost ?? 0), RotateHint()),
            // Armed buildings alone fire at a unit they see: no ground fire, no order list (IssueAttack).
            HudMode.Attack => Current.Armed.Count == 0
                ? UiText.L("Linksklick auf Feind: angreifen   ·   Rechtsklick / Esc: abbrechen")
                : UiText.L("Linksklick auf Feind: angreifen   ·   Strg+Linksklick: auf den Boden feuern   ·   Shift: anhängen   ·   Rechtsklick / Esc: abbrechen"),
            HudMode.Patrol or HudMode.Escort => OrderModeHint(), // GameHud.Orders.cs
            HudMode.Rally => UiText.L("Linksklick: Zielort setzen   ·   Rechtsklick / Esc: abbrechen"),
            HudMode.Repair => UiText.L("Linksklick auf eigene Einheit oder Gebäude: reparieren   ·   Rechtsklick / Esc: abbrechen"),
            HudMode.Capture => UiText.L("Linksklick auf gelähmte feindliche Einheit oder Gebäude: übernehmen   ·   Rechtsklick / Esc: abbrechen"),
            HudMode.Upgrade => UiText.L("Linksklick auf eigene Einheit oder Gebäude: verbessern   ·   Rechtsklick / Esc: abbrechen"),
            HudMode.Repaint => UiText.L("Linksklick auf eigene oder verbündete Einheit: umfärben   ·   Rechtsklick / Esc: abbrechen"),
            HudMode.Line => _lineHint,
            HudMode.PlatoonAdd => UiText.L("Linksklick auf eigene Einheit: zum Zug hinzufügen (Shift: mehrere)   ·   Rechtsklick / Esc: abbrechen"),
            HudMode.PlatoonRemove => UiText.L("Linksklick auf ein Mitglied: aus dem Zug entfernen (Shift: mehrere)   ·   Rechtsklick / Esc: abbrechen"),
            HudMode.Mines => _mineHint,
            HudMode.SuperFire or HudMode.Weather => SuperHint(), // GameHud.SuperWeapons.cs
            HudMode.Teleport => UiText.L("Linksklick auf einen eigenen oder verbündeten Teleporter: Ziel festlegen   ·   Rechtsklick / Esc: abbrechen"),
            HudMode.RouteSource => UiText.L("Linksklick auf eine Mine (Transporter) oder auf Erz (Erntefahrzeuge): Abbauort festlegen   ·   Rechtsklick / Esc: abbrechen"),
            HudMode.RouteDestination => UiText.L("Linksklick auf eine Raffinerie oder Transportbasis: Entladeort festlegen   ·   Rechtsklick / Esc: abbrechen"),
            _ => "",
        };
        _hintLabel.Say(text);
        _hintTextWidth = Mathf.Ceil(HudStyle.Medium.GetStringSize(text, fontSize: HudStyle.Px(14)).X) + 1;
        _hint.Visible = Mode != HudMode.None;
    }

    private static string RotateHint() => InputBindings.Label(KeyActions.PlaceRotate) is { Length: > 0 } key ? $"{key} / " : "";

    private ParFaction DetectFaction()
    {
        if (ChosenFaction?.Invoke(Player) is { } chosen and (ParFaction.ED or ParFaction.UCS or ParFaction.LC))
        {
            FactionKnown = true;
            return chosen;
        }

        var factions = World.Units.Where(u => u.Owner == Player).Select(u => HudCatalog.FactionOf(u.TypeId)).ToList();
        FactionKnown = factions.Count > 0;
        return factions.Count == 0 ? ParFaction.ED : factions.GroupBy(f => f).OrderByDescending(g => g.Count()).First().Key;
    }

    private static string? Arg(string name)
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            var trimmed = arg.TrimStart('-');
            if (trimmed.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                return trimmed[(name.Length + 1)..];
            if (trimmed.Equals(name, StringComparison.OrdinalIgnoreCase))
                return "";
        }

        return null;
    }

    // ------------------------------------------------------------------ frame update

    public override void _Process(double delta)
    {
        if (World == null)
            return;
        if (GetViewportRect().Size != _laidOutFor)
            Build();

        Current = ReadSelection();
        var key = string.Join(",", Current.Units.Select(u => u.Id));
        if (key != _selectionKey)
        {
            _selectionKey = key;
            if (Mode is HudMode.Attack or HudMode.Rally or HudMode.Repair or HudMode.PlatoonRemove or HudMode.Capture or HudMode.Upgrade or HudMode.Repaint or HudMode.SuperFire
                    or HudMode.Weather or HudMode.RouteSource or HudMode.RouteDestination ||
                (Mode == HudMode.PlatoonAdd && !PlatoonSelection.KeepsAddMode(Current.Platoons, _platoonAddTarget)) || // added units join the selection (GameHud.Platoons.cs)
                (Mode is HudMode.Place or HudMode.Line && !ConstructorsAvailable()) || (Mode == HudMode.Mines && Current.Minelayers.Count == 0))
                CancelMode();
        }

        _selectionPanel.Refresh(Current);
        _commandCard.Refresh(Current);
        _tray.Refresh(Current);
        RefreshPanels(); // panel tabs, their lists and what the research window shows (GameHud.Panels.cs)
        _rallyIds.Clear(); // a reused list: no allocation every frame
        foreach (var factory in Current.Factories)
            _rallyIds.Add(factory.Id);
        foreach (var centre in Current.SupplyCentres)
            _rallyIds.Add(centre.Id);
        for (var i = 0; i < Current.Units.Count; i++)
        {
            if (IsPassage(Current.Units[i]))
                _rallyIds.Add(Current.Units[i].Id);
        }

        _rally.Show(_rallyIds);
        _rally.ShowRoutes(Current.Harvesters); // GameHud.Routes.cs
        UpdateKnownSites(); // what the previews judge by (GameHud.KnownSites.cs), before them
        UpdateMode();
        UpdatePowerOverlay(); // the power networks' reach (GameHud.Power.cs)
        UpdateEdgeGrid(); // the original's edge grid: held key or the minimap's switch (GameHud.EdgeGrid.cs)
        Layout();
    }

    private HudSelection ReadSelection()
    {
        var s = new HudSelection();
        foreach (var id in Selection.SelectedIds.OrderBy(id => id))
        {
            if (World.Find(id) is not { IsAlive: true } unit || unit.Owner != Player)
                continue;
            s.Units.Add(unit);
            if (!unit.IsStructure && unit.Stats.TransportCapacity == 0) // the campaign's transporter has its own commands (the bar under the Earth)
                s.Mobile.Add(unit);
            if (!unit.IsStructure && unit.Weapons.Count > 0)
                s.Armed.Add(unit);
            if (unit.Stats.Harvest != null)
                s.Harvesters.Add(unit);
            if (HudCatalog.CanConstruct(unit))
                s.Constructors.Add(unit);
            if (HudCatalog.IsFactory(unit))
                s.Factories.Add(unit);
            if (HudCatalog.IsResearchCenter(unit))
                s.ResearchCenters.Add(unit);
            ClassifySupport(s, unit);
            if (unit.Stats.Sapper != null && !unit.IsStructure)
                s.Minelayers.Add(unit); // GameHud.Mines.cs
        }

        PlatoonSelection.Split(World, s.Units, s.Platoons, s.Joinable);

        // Primary: buildings that offer a panel first, then the most common type.
        s.Units.Sort((a, b) => Rank(a).CompareTo(Rank(b)) is var c && c != 0 ? c : a.Id.CompareTo(b.Id));
        return s;

        static int Rank(Unit u) => HudCatalog.IsFactory(u) ? 0 : HudCatalog.IsResearchCenter(u) ? 1 : HudCatalog.CanConstruct(u) ? 2 : 3;
    }

    private void OnSelectionChanged()
    {
        BuildMenuRequested = false;
        if (Mode == HudMode.Place && !ConstructorsAvailable())
            CancelMode();
        if (Mode == HudMode.Attack)
            UpdateHint(); // the hint names what the selected kind can do
        OnPanelSelectionChanged(); // back to "Selektiert" (GameHud.Panels.cs)
    }

    private void Layout()
    {
        var vp = GetViewportRect().Size;
        var margin = HudWindowLayout.Margin;
        var gap = HudStyle.Pxf(HudCornerLayout.GapUnits);
        var minimap = MinimapRect(GetParent(), vp);

        var card = _commandCard.GetCombinedMinimumSize();
        var cardRect = new Rect2(minimap.Position.X - gap - card.X, vp.Y - margin - card.Y, card);
        _commandCard.Position = cardRect.Position;
        _commandCard.Size = cardRect.Size;

        // As wide as the card leaves room, but not narrower than the content of what shows (the panel or the open list). Tiles and
        // chips that are too many for its height scroll inside (HudSelectionPanel), so it keeps its place at the margin.
        var panelLeft = margin + PanelTabsWidth;
        var shownMinimum = (_roster.Visible ? _roster : (Control)_selectionPanel).GetCombinedMinimumSize().X;
        var panelSize = new Vector2(HudCornerLayout.PanelWidth(panelLeft, cardRect.Position.X, gap, HudStyle.Scale, shownMinimum), HudStyle.Pxf(184));
        _selectionPanel.Position = new Vector2(panelLeft, vp.Y - margin - panelSize.Y); // the tab strip in the corner, on its left
        _selectionPanel.Size = panelSize;

        var trayRight = vp.X - margin;
        var trayBottom = Mathf.Min(minimap.Position.Y, cardRect.Position.Y) - gap;
        var trayWidth = trayRight - cardRect.Position.X;
        // Below the mission's "end mission" button while that shows: it stands in the same corner, behind the tray.
        var trayTop = Mathf.Max(HudStyle.Pxf(70), EndButtonBottom + gap);
        _tray.LayoutIn(new Rect2(cardRect.Position.X, trayTop, trayWidth, trayBottom - trayTop));

        // Below the F1 help while it shows, which the centred toasts would otherwise cover.
        _toasts.Position = new Vector2(vp.X / 2 - HudStyle.Pxf(260), ToastsTop);
        _toasts.Size = new Vector2(HudStyle.Pxf(520), 0);

        var column = LeftColumnWidth(GetParent(), vp);
        LayoutPanels(margin, gap, panelSize.X); // tab strip, lists (GameHud.Panels.cs)
        LayoutHint(margin + column, gap);
        LayoutPlatoons(margin, gap, column); // after the hint: the icons keep above it
        LayoutWindow(vp, margin, gap, minimap); // the open window, clear of all of these (GameHud.Windows.cs)
    }

    // ------------------------------------------------------------------ commands (called by panels and hotkeys)

    public void PlayClick() => AudioService.Instance?.PlayUi(Faction switch
    {
        ParFaction.UCS => "ButtonUCS",
        ParFaction.LC => "ButtonLC",
        _ => "ButtonED",
    });

    public void Stop()
    {
        if (Current.Mobile.Count == 0)
            return;
        Selection.IssueOrder(new StopCommand(Player, Current.Mobile.Select(u => u.Id).ToList()));
        PlayClick();
    }

    public void Harvest()
    {
        if (Current.Harvesters.Count == 0)
            return;
        Selection.IssueOrder(new HarvestCommand(Player, Current.Harvesters.Select(u => u.Id).ToList()));
        PlayClick();
    }

    public void ToggleBuildMenu()
    {
        if (Current.Constructors.Count == 0 && !LcBuildPanel)
            return;
        BuildMenuRequested = !BuildMenuRequested;
        PlayClick();
    }

    public void BeginAttack()
    {
        if (Current.Armed.Count == 0 && !HasArmedBuilding(Current))
            return;
        EnterMode(HudMode.Attack);
    }

    public void BeginRally()
    {
        if (!HasDestination(Current))
            return;
        EnterMode(HudMode.Rally);
    }

    /// <summary>Queues a design in the selected factory with the shortest queue that offers it (Shift: five).</summary>
    public void Produce(UnitDesign design, bool five)
    {
        if (!World.MeetsRequirements(Player, design.Stats.RequiredResearch))
        {
            Toast(UiText.F("Forschung erforderlich: {0}", string.Join(", ", HudCatalog.MissingResearch(World, Player, design.Stats.RequiredResearch))), HudStyle.Warn);
            return;
        }

        var factories = Current.Factories.Where(f => HudCatalog.DesignsFor(World, f).Any(d => d.Blueprint == design.Blueprint)).ToList();
        if (factories.Count == 0)
            return;
        for (var i = 0; i < (five ? 5 : 1); i++)
        {
            var factory = factories.OrderBy(f => f.ProductionQueue.Count + PendingQueue(f.Id)).First();
            if (factory.ProductionQueue.Count + PendingQueue(factory.Id) >= 20)
            {
                Toast(UiText.L("Warteschlange voll"), HudStyle.Warn);
                break;
            }

            World.Issue(new ProduceCommand(Player, factory.Id, design.Blueprint));
            _pendingQueued[factory.Id] = PendingQueue(factory.Id) + 1;
        }

        PlayClick();
    }

    /// <summary>
    /// Cancels the most recently queued item of this design (refunded if it was the paid item in production);
    /// without a design, the last item of the first busy factory.
    /// </summary>
    public void CancelProduction(UnitDesign? design)
    {
        foreach (var factory in Current.Factories)
        {
            var queue = factory.ProductionQueue;
            var index = design == null ? queue.Count - 1 : LastIndexOf(queue, design.Blueprint);
            if (index < 0)
                continue;
            World.Issue(new CancelProductionCommand(Player, factory.Id, index));
            PlayClick();
            return;
        }
    }

    private static int LastIndexOf(IReadOnlyList<string> queue, string blueprint)
    {
        for (var i = queue.Count - 1; i >= 0; i--)
        {
            if (queue[i] == blueprint)
                return i;
        }

        return -1;
    }

    // Commands are applied on the next tick; count what we issued this frame so Shift+click spreads across factories.
    private readonly Dictionary<int, int> _pendingQueued = new();
    private int PendingQueue(int factoryId) => _pendingQueued.GetValueOrDefault(factoryId);

    /// <summary>A research tile's left click: queue it with its missing prerequisites, or pause / resume it (GameHud.Panels.cs).</summary>
    public void Research(ResearchTopic topic) => ResearchClick(topic.Id);

    /// <summary>Starts placing a building (ED/UCS: the selected builders work on it; LC: it assembles itself).</summary>
    public void BeginPlacement(BuildingDesign design)
    {
        if (!OnSurfaceView())
            return;
        if (!World.MeetsRequirements(Player, design.Stats.RequiredResearch))
        {
            Toast(UiText.F("Forschung erforderlich: {0}", string.Join(", ", HudCatalog.MissingResearch(World, Player, design.Stats.RequiredResearch))), HudStyle.Warn);
            return;
        }

        if (Current.Constructors.Count == 0 && !LcBuildPanel)
            return;
        EnterMode(HudMode.Place);
        _ghost.Begin(design, Player);
        UpdateHint();
        UpdateGhostFromMouse();
        PlayClick();
    }

    private bool ConstructorsAvailable() => Current.Constructors.Count > 0 || LcBuildPanel || AddOnMasterSelected(); // add-ons: GameHud.Economy.cs

    // ------------------------------------------------------------------ unit designer

    public bool DesignerOpen => _designer is { Visible: true };

    /// <summary>A research centre's topics are shown in the tray, or the research window is open (GameHud.Panels.cs).</summary>
    public bool ResearchShown => (_tray is { } tray && IsInstanceValid(tray) && tray.ShowsResearch) || ResearchTreeOpen;

    /// <summary>Opens the Konstruktionszentrum for the selected factory's faction (shipyards start on the water tab).</summary>
    public void OpenDesigner()
    {
        var factory = Current.Factories.FirstOrDefault();
        var faction = factory != null ? HudCatalog.FactionOf(factory.TypeId) : Faction;
        var tab = factory != null && HudCatalog.BuildingType(factory.TypeId) == "WaterBase" ? DesignGroup.Water : DesignGroup.Land;
        CancelMode(silent: true);
        CloseWindowsBut(_designer); // one window at a time (GameHud.Windows.cs)
        _designer.Visible = true;
        _designer.Open(faction, tab);
        PlayClick();
    }

    public void CloseDesigner()
    {
        if (!DesignerOpen)
            return;
        _designer.Visible = false;
        PlayClick();
    }

    public void ToggleDesigner()
    {
        if (DesignerOpen)
            CloseDesigner();
        else
            OpenDesigner();
    }

    // ------------------------------------------------------------------ modes

    private void EnterMode(HudMode mode)
    {
        if (Mode != HudMode.None)
            CancelMode(silent: true);
        Mode = mode;
        Input.SetDefaultCursorShape(Input.CursorShape.Cross);
        if (mode == HudMode.Place)
            SuspendCameraKeys();
        UpdateHint();
        PlayClick();
    }

    public void CancelMode(bool silent = false)
    {
        if (Mode == HudMode.None)
            return;
        if (Mode == HudMode.Place)
            _ghost.End();
        if (Mode == HudMode.Line)
            EndLine();
        if (Mode == HudMode.Mines)
            EndMines(); // GameHud.Mines.cs
        Mode = HudMode.None;
        RestoreSuspendedKeys();
        Input.SetDefaultCursorShape();
        UpdateHint();
    }

    private void UpdateMode()
    {
        if (Mode == HudMode.Place && !RunFlags.Capture)
            UpdateGhostFromMouse();
        if (Mode == HudMode.Line)
            UpdateLine();
        if (Mode == HudMode.Mines)
            UpdateMinePreview(); // GameHud.Mines.cs
        UpdateShipyardSpots();
        _plannedBuildings.Update(Player, !LayerView.IsUnderground);
    }

    /// <summary>The spots where the shipyard being placed fits, while the option is on and the surface is shown.</summary>
    private void UpdateShipyardSpots()
    {
        if (Mode != HudMode.Place || _ghost.Design?.Stats is not { Structure.Shipyard: true } stats || _ghost.AddOnMaster != null ||
            !Menu.GameSettings.ShipyardSpots || LayerView.IsUnderground)
        {
            _shipyardSpots.Stop();
            return;
        }

        _shipyardSpots.Update(stats, Player, LevelLoader.SimHeading(_ghost.MisHeading), ViewCells());
    }

    /// <summary>The map cells in view: the screen's corners on the plane at the camera's focus height.</summary>
    private Rect2I ViewCells()
    {
        var screen = GetViewport().GetVisibleRect().Size;
        var camera = Camera.Camera;
        var height = Camera.GlobalPosition.Y;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (var corner = 0; corner < 4; corner++)
        {
            var point = new Vector2(corner is 1 or 2 ? screen.X : 0, corner >= 2 ? screen.Y : 0);
            var origin = camera.ProjectRayOrigin(point);
            var direction = camera.ProjectRayNormal(point);
            direction.Y = Mathf.Min(direction.Y, -0.01f); // corners above the horizon: as far as the horizon
            var ground = origin + direction * ((height - origin.Y) / direction.Y);
            minX = Mathf.Min(minX, ground.X);
            maxX = Mathf.Max(maxX, ground.X);
            minY = Mathf.Min(minY, ground.Z);
            maxY = Mathf.Max(maxY, ground.Z);
        }

        var from = new Vector2I(Mathf.FloorToInt(minX) - 2, Mathf.FloorToInt(minY) - 2);
        return new Rect2I(from, new Vector2I(Mathf.CeilToInt(maxX) + 2, Mathf.CeilToInt(maxY) + 2) - from);
    }

    private void UpdateGhostFromMouse()
    {
        if (RunFlags.Capture)
            return;
        if (PickGround(GetViewport().GetMousePosition()) is { } point)
            _ghost.MoveTo(Mathf.FloorToInt(point.X), Mathf.FloorToInt(point.Z));
    }

    /// <summary>Mouse/keys while a mode is active (called by SelectionController before its own handling).</summary>
    private bool OnModalInput(InputEvent @event)
    {
        if (Mode == HudMode.None || RunFlags.IgnoreInput)
            return false;
        if (Mode == HudMode.Line && OnLineInput(@event))
            return true;
        if (Mode == HudMode.Mines && OnMineInput(@event))
            return true; // GameHud.Mines.cs

        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } left:
                _ctrlClick = left.CtrlPressed; // attack mode: fire at the ground (GameHud.Orders.cs)
                Confirm(left.Position, left.ShiftPressed);
                return true;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right, Pressed: false }:
                return true;
            case InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }:
                CancelMode();
                return true;
            case InputEventMouseButton { Pressed: true, ShiftPressed: true } wheel when Mode == HudMode.Place &&
                wheel.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown or MouseButton.WheelLeft or MouseButton.WheelRight:
                _ghost.Rotate(wheel.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelLeft ? -1 : 1);
                return true;
            case InputEventKey { Pressed: true, Echo: false } key when key.PhysicalKeycode == Key.Escape:
                CancelMode();
                return true;
            case InputEventKey { Pressed: true } key when Mode == HudMode.Place && InputBindings.Is(KeyActions.PlaceRotate, key):
                if (!key.Echo)
                    _ghost.Rotate(key.ShiftPressed ? -1 : 1);
                return true;
        }

        return false;
    }

    /// <summary>
    /// The right button went down while the left one drags a wall, bridge or mine field line (original mouse scheme, see
    /// Controls.SelectionController.Mouse.cs): the start point is forgotten as a right press did, the mode stays. True when
    /// there was such a drag; a mode without one (building placement, targeting) is left alone.
    /// </summary>
    private bool StepBackDrag()
    {
        if (Mode == HudMode.Line && _lineDragging && _lineStart != null)
        {
            _lineStart = null;
            _lineDragging = false;
            RefreshLinePlan();
            return true;
        }

        if (Mode == HudMode.Mines && _mineDragging && _mineStart != null)
        {
            _mineStart = null;
            _mineDragging = false;
            UpdateMinePreview(force: true);
            return true;
        }

        return false;
    }

    private void Confirm(Vector2 screen, bool keep)
    {
        switch (Mode)
        {
            case HudMode.Place:
                if (PickGround(screen) is { } point)
                    _ghost.MoveTo(Mathf.FloorToInt(point.X), Mathf.FloorToInt(point.Z));
                if (PlaceBuilding(keep) && !keep)
                    CancelMode();
                break;

            case HudMode.Attack:
            {
                // Shift: at the end of the units' order lists (and the mode stays); while recording: recorded.
                var queue = Selection.QueueFor(keep);
                if (Selection.UnitAtScreen(screen, enemies: true) is { } enemy)
                {
                    // Armed buildings fire at the unit (the original's building command 8) if the simulation takes it; they keep no order list.
                    Selection.IssueAttack(enemy, Current.Armed.Select(u => u.Id).ToList(), queue, Current.Units);
                }
                else if (Current.Armed.Count == 0)
                {
                    // Buildings alone: attack-move and fire at the ground are the units' (the original's case 9 for buildings is not here).
                }
                else if (PickGround(screen) is { } ground && _ctrlClick)
                {
                    FireAtGround(ground, queue); // the original's AttackOnPoint (GameHud.Orders.cs)
                }
                else if (PickGround(screen) is { } spot)
                {
                    // Attack-move: engage enemies met on the way, then continue to the destination.
                    Selection.IssueOrder(new AttackMoveCommand(Player, Current.Armed.Select(u => u.Id).ToList(), Mathf.FloorToInt(spot.X), Mathf.FloorToInt(spot.Z),
                        LayerView.ActiveLayer, queue));
                    MoveMarker.Spawn(View, spot, SelectionController.QueueColor(queue) ?? new Color(1f, 0.45f, 0.3f));
                }

                if (!keep)
                    CancelMode();
                break;
            }

            case HudMode.Patrol or HudMode.Escort:
                ConfirmOrder(screen, keep); // GameHud.Orders.cs
                break;

            case HudMode.SuperFire or HudMode.Weather:
                ConfirmSuper(screen, keep); // GameHud.SuperWeapons.cs
                break;

            case HudMode.Teleport:
                ConfirmTeleport(screen); // GameHud.Teleport.cs
                break;

            case HudMode.RouteSource or HudMode.RouteDestination:
                ConfirmRoute(screen); // GameHud.Routes.cs
                break;

            case HudMode.Repair:
                ConfirmRepair(screen, keep);
                break;

            case HudMode.PlatoonAdd or HudMode.PlatoonRemove:
                ConfirmPlatoon(screen, keep);
                break;

            case HudMode.Capture:
                ConfirmCapture(screen, keep); // GameHud.Refit.cs
                break;

            case HudMode.Upgrade:
                ConfirmUpgrade(screen, keep);
                break;

            case HudMode.Repaint:
                ConfirmRepaint(screen, keep);
                break;

            case HudMode.Rally:
                if (PickGround(screen) is { } cell)
                {
                    SetRally(Mathf.FloorToInt(cell.X), Mathf.FloorToInt(cell.Z));
                    MoveMarker.Spawn(View, cell, HudStyle.Accent);
                }

                CancelMode();
                break;
        }
    }

    /// <summary>
    /// Factories' rally point for new units, supply centres' for their transporters (SimWorld.SupplyAssemblyOf), teleporters' and
    /// tunnel entrances' for the units that come out of them; on the layer shown (the original's 0xFB carries it).
    /// </summary>
    public void SetRally(int x, int y)
    {
        var layer = LayerView.ActiveLayer;
        foreach (var factory in Current.Factories)
            World.Issue(new SetRallyPointCommand(Player, factory.Id, x, y, layer));
        foreach (var centre in Current.SupplyCentres)
            World.Issue(new SetRallyPointCommand(Player, centre.Id, x, y, layer));
        foreach (var unit in Current.Units)
        {
            if (IsPassage(unit))
                World.Issue(new SetRallyPointCommand(Player, unit.Id, x, y, layer));
        }
    }

    /// <summary>Issues the BuildCommand for the ghost's site; false (with a toast) when it can't be placed.</summary>
    /// <summary>
    /// Places the ghost's building. <paramref name="queue"/> (Shift): the builders take it after their other orders
    /// (SimWorld.Behaviour; it is placed and paid when they get to it), so several buildings go up one after another.
    /// </summary>
    private bool PlaceBuilding(bool queue = false)
    {
        if (_ghost.Design is not { } design || !_ghost.HasPosition)
            return false;
        if (_ghost.AddOnMaster is { } master)
            return PlaceAddOn(master, design); // GameHud.Economy.cs
        if (!_ghost.Valid)
        {
            Toast(_ghost.SiteProblem == "unexplored" ? RejectionText("unexplored") : UiText.L("Bauplatz blockiert"), HudStyle.Bad);
            return false;
        }

        // An LC building is ordered unpaid: the queue pays it once the money is there (SimWorld.LcDelivery).
        if (design.Stats.Structure?.DeliveredBy == null && World.Player(Player).Money < design.Stats.Cost)
        {
            Toast(UiText.L("Nicht genug Credits"), HudStyle.Bad);
            return false;
        }

        var builders = Current.Constructors.Where(u => u.Stats.CanBuild).Select(u => u.Id).ToList();
        var order = builders.Count > 0 ? Selection.QueueFor(queue) : OrderQueue.Now; // a site without builders assembles itself at once
        Selection.IssueOrder(new BuildCommand(Player, builders, design.Blueprint, _ghost.Anchor.X, _ghost.Anchor.Y,
            LevelLoader.SimHeading(_ghost.MisHeading), order));
        MoveMarker.Spawn(View, new Vector3(_ghost.Anchor.X + 0.5f, View.HeightSampler(_ghost.Anchor.X + 0.5f, _ghost.Anchor.Y + 0.5f), _ghost.Anchor.Y + 0.5f),
            SelectionController.QueueColor(order) ?? HudStyle.Accent);
        PlayClick();
        return true;
    }

    /// <summary>Temporarily takes the building-rotation key away from the camera actions (default R = tilt) while placing.</summary>
    private void SuspendCameraKeys() =>
        InputBindings.Suspend(this, key => InputBindings.Map.Chords(KeyActions.PlaceRotate).Any(c => c.Key == key));

    private void RestoreSuspendedKeys() => InputBindings.Resume(this);

    // ------------------------------------------------------------------ hotkeys

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!RunFlags.IgnoreInput && World != null && @event is InputEventKey { Pressed: false } released && HandleOrderKeyRelease(released))
        {
            GetViewport().SetInputAsHandled(); // the end of a quick recording (GameHud.Orders.cs)
            return;
        }

        if (RunFlags.IgnoreInput || World == null || @event is not InputEventKey { Pressed: true, Echo: false } key)
            return;

        // Rebindable keys (Controls.KeyActions); Esc is fixed.
        var escape = key.PhysicalKeycode == Key.Escape && !key.CtrlPressed && !key.AltPressed;
        var handled = true;
        if (escape && BuildingDialogOpen)
            CloseBuildingDialog(); // GameHud.Power.cs
        else if (escape && Mode != HudMode.None)
            CancelMode();
        else if (escape && BuildMenuRequested)
            BuildMenuRequested = false;

        else if (HandlePanelKey(key))
        {
            // the research window and the panel tabs (GameHud.Panels.cs)
        }
        else if (HandlePowerKey(key))
        {
            // the power networks' reach (GameHud.Power.cs)
        }
        else if (Current.Mobile.Count > 0 && InputBindings.Is(KeyActions.Stop, key))
            Stop();
        else if ((Current.Armed.Count > 0 || HasArmedBuilding(Current)) && InputBindings.Is(KeyActions.Attack, key))
            BeginAttack();
        else if (Current.Harvesters.Count > 0 && InputBindings.Is(KeyActions.Harvest, key))
            Harvest();
        else if ((Current.Constructors.Count > 0 || LcBuildPanel) && InputBindings.Is(KeyActions.Build, key))
            ToggleBuildMenu();
        else if (HasDestination(Current) && InputBindings.Is(KeyActions.Rally, key))
            BeginRally();
        else if (HandleBuildingKey(key))
        {
            // add-on, super weapon shot, show destination (GameHud.BuildingCommands.cs)
        }
        else if (HandleOrderKey(key))
        {
            // hold position, patrol, escort, retreat, the state buttons and the order lists (GameHud.Orders.cs)
        }
        else if (HandleSupportKey(key))
        {
            // repair / supply commands (GameHud.Support.cs)
        }
        else if (HandlePlatoonKey(key))
        {
            // platoon commands (GameHud.Platoons.cs)
        }
        else if (HandleMineKey(key))
        {
            // minelayers (GameHud.Mines.cs)
        }
        else if (InputBindings.Is(KeyActions.Wall, key) && WallBlueprintFor(Current) != null)
            BeginWall();
        else if (InputBindings.Is(KeyActions.Bridge, key) && BridgeFor(Current) != null)
            BeginBridge();
        else if (InputBindings.Is(KeyActions.Terraform, key) && CanTerraform(Current))
            BeginTerraform();
        else if ((Current.Factories.Count > 0 || DesignerOpen) && InputBindings.Is(KeyActions.Designer, key))
            ToggleDesigner();
        else if (_tray.Visible && InputBindings.Is(KeyActions.TrayNextTab, key))
            _tray.NextTab(key.ShiftPressed ? -1 : 1);
        else
            handled = _tray.Visible && _tray.ActivateHotkey(key);

        if (handled)
            GetViewport().SetInputAsHandled();
    }

    // ------------------------------------------------------------------ simulation feedback

    private void OnTickEvents(IReadOnlyList<SimEvent> events)
    {
        _pendingQueued.Clear();
        foreach (var e in events)
        {
            switch (e)
            {
                case CreditsEarned { Total: > 0 } credits when credits.Owner == Player && World.Find(credits.StructureId) is { } refinery:
                    FloatingText.Spawn(_worldRoot, View.ToWorld(refinery.Position, 2.2f), $"+{credits.Total}", HudStyle.Credits);
                    break;
                case CommandRejected rejected when rejected.Player == Player:
                    Toast(RejectionText(rejected.Reason), HudStyle.Bad);
                    break;
                case ConstructionCancelled cancelled when cancelled.Owner == Player && cancelled.Refund > 0:
                    FloatingText.Spawn(_worldRoot, View.ToWorld(cancelled.At, 2.2f), $"+{cancelled.Refund}", HudStyle.Credits);
                    break;
                case UnitRepaired or UnitResupplied:
                    ShowSupportEvent(e); // GameHud.Support.cs
                    break;
                case UnitCaptured or UnitUpgraded or WeaponChangeStarted:
                    ShowRefitEvent(e); // GameHud.Refit.cs
                    break;
                case ConstructionCompleted done when World.Find(done.StructureId) is { } building && building.Owner == Player &&
                                                     building.Stats.Works is not (WorksKind.Wall or WorksKind.Bridge): // no toast per wall segment
                {
                    var text = UiText.F("Fertiggestellt: {0}", HudCatalog.DisplayName(building.TypeId));
                    Toast(text, HudStyle.Good);
                    if (building.Stats.Works == WorksKind.None) // buildings, not trenches or levelled ground
                        HudMessageLog.Record(HistoryKind.Note, text, World, View.ToWorld(building.Position), HistoryTone.Good);
                    break;
                }
                case ResearchCompleted research when research.Player == Player && World.ResearchCatalog.TryGetValue(research.ResearchId, out var def):
                {
                    var text = UiText.F("Forschung abgeschlossen: {0}", HudCatalog.ResearchName(def.Name));
                    Toast(text, HudStyle.Power);
                    HudMessageLog.Record(HistoryKind.Note, text, World, null, HistoryTone.Power);
                    break;
                }
            }
        }
    }

    /// <summary>The simulation's rejection reasons in the UI language (the original has no such strings).</summary>
    public static string RejectionText(string reason) => reason switch
    {
        "not enough credits" => UiText.L("Nicht genug Credits"),
        "site blocked" => UiText.L("Bauplatz blockiert"),
        "unexplored" => UiText.L("Gelände noch unerforscht"), // a preview's own (SiteKnowledge), never the simulation's
        "not a building" => UiText.L("Kein Gebäude"),
        "research required" => UiText.L("Forschung erforderlich"),
        "research not available" => UiText.L("Forschung nicht verfügbar"),
        "building not allowed" => UiText.L("Bau nicht erlaubt"),
        "bridge too short" => UiText.L("Brücke zu kurz"),
        "bridge needs water" => UiText.L("Brücke muss Wasser überspannen"),
        "not a wall" or "no bridge builder" or "no tunnel builder" or "no builder" => UiText.L("Keine Baueinheit dafür ausgewählt"),
        "no terrain" => UiText.L("Hier ist kein passendes Gelände"),
        "unit limit reached" => UiText.L("Einheitenlimit erreicht"),
        "no room for add-ons" => UiText.L("Kein Platz für weitere Anbauten"),
        "add-on must touch its building" => UiText.L("Der Anbau muss an das Gebäude oder einen seiner Anbauten grenzen"),
        "hard rock" => UiText.L("Harter Fels: Hier kann nicht gegraben werden"),
        "tunnel not connected" => UiText.L("Der Tunnel muss an einen bestehenden Tunnel anschließen"),
        "tunnel not reachable" => UiText.L("Tunnel nicht erreichbar"),
        "keep the factory exit clear" => UiText.L("Die Ausfahrt der Fabrik muss frei bleiben"),
        "keep a building's access clear" => UiText.L("Die Zufahrt eines Gebäudes muss frei bleiben"),
        "exit blocked" => UiText.L("Ausfahrt blockiert"),
        "landing pad blocked" => UiText.L("Landeplatz blockiert"),
        "loading point blocked" => UiText.L("Ladeplatz blockiert"),
        "would trap units" => UiText.L("Würde Einheiten einschließen"),
        "would block a factory exit" => UiText.L("Würde die Ausfahrt einer Fabrik versperren"),
        "shipyard needs water" or "shipyard needs a shore" => UiText.L("Die Werft muss am Ufer stehen"),
        "dock must face the water" => UiText.L("Das Dock muss zum Wasser zeigen"),
        "shipyard needs open water" => UiText.L("Die Werft braucht offenes Wasser"),
        "shipyards build ships" => UiText.L("Werften bauen nur Schiffe"),
        "ships need a shipyard" => UiText.L("Schiffe baut nur eine Werft"),
        "no landing zone" => UiText.L("Hier gibt es keine Landezone"),
        "no landing zone at the destination" => UiText.L("Am Ziel gibt es keine Landezone"),
        "no other world" => UiText.L("Keine zweite Welt in diesem Spiel"),
        "space port store empty" => UiText.L("Im Lager des Raumhafens sind keine Credits"),
        "transporter empty" => UiText.L("Der Transporter ist leer"),
        _ => SuperRejectionText(reason) ?? reason, // super weapons and weather (GameHud.SuperWeapons.cs)
    };

    public void Toast(string text, Color color) => _toasts.Show(text, color);

    // ------------------------------------------------------------------ debug demo states (hidden capture runs)

    private int _demoFrames;
    private string _demo = "";

    private void RunDemo(string demo)
    {
        _demo = demo;
        var own = World.Units.Where(u => u.Owner == Player).ToList();
        Unit? Pick(Func<Unit, bool> predicate) => own.FirstOrDefault(predicate);
        void Focus(Unit unit, float distance = 26) => Camera.LookAtPoint(View.ToWorld(unit.Position) + new Vector3(4, 0, 3), distance);

        switch (demo)
        {
            case "select":
                if ((Pick(u => u.Stats.Harvest != null) ?? Pick(u => !u.IsStructure)) is { } unit)
                {
                    Selection.Select([unit.Id]);
                    Focus(unit, 18);
                }

                break;
            case "multi":
                Selection.Select(own.Where(u => !u.IsStructure || u.Stats.Structure?.Role != StructureRole.None).Select(u => u.Id));
                if (own.Count > 0)
                    Focus(own[0], 34);
                break;
            case "production" or "production-wait" or "rally" or "tooltip":
                if ((Pick(u => HudCatalog.IsFactory(u) && HudCatalog.BuildingType(u.TypeId) == "Factory") ?? Pick(HudCatalog.IsFactory)) is { } factory)
                {
                    if (demo == "production-wait")
                        World.SetMoney(Player, 150);
                    foreach (var r in HudCatalog.DesignsFor(World, factory).Take(4).SelectMany(d => d.Stats.RequiredResearch).Distinct())
                        World.GrantResearch(Player, r);
                    var designs = HudCatalog.DesignsFor(World, factory).Where(d => World.MeetsRequirements(Player, d.Stats.RequiredResearch)).Take(3).ToList();
                    foreach (var d in designs.Concat(designs.Take(1)))
                        World.Issue(new ProduceCommand(Player, factory.Id, d.Blueprint));
                    var (fx, fy) = factory.Position.Cell;
                    World.Issue(new SetRallyPointCommand(Player, factory.Id, fx + 7, fy + 6));
                    Selection.Select([factory.Id]);
                    Focus(factory, demo == "rally" ? 24 : 30);

                }

                break;
            case "research":
                if (Pick(HudCatalog.IsResearchCenter) is { } centre)
                {
                    Selection.Select([centre.Id]);
                    Focus(centre);
                }
                else if ((Pick(u => u.Stats.CanBuild) ?? Pick(u => u.IsStructure)) is { } anchor &&
                         HudCatalog.Buildings(Faction).FirstOrDefault(b => b.Stats.Structure?.Role == StructureRole.ResearchCenter) is { } rc)
                {
                    // Demo only: the map has no research centre, so place a finished one next to the builder.
                    var (x, y) = FindFreeSite(rc, anchor.Position.Cell.X + 3, anchor.Position.Cell.Y + 3);
                    var site = World.SpawnStructure(rc.Blueprint, Player, (x, y), LevelLoader.SimHeading(128), rc.Stats,
                        LevelLoader.FootprintCells(rc.Blueprint, x, y, 128));
                    Callable.From(() =>
                    {
                        Selection.Select([site.Id]);
                        Focus(site);
                    }).CallDeferred();
                }

                var topics = HudCatalog.ResearchTopics(World, Faction).Where(t => World.CanResearch(Player, t.Id)).Take(3).ToList();
                foreach (var t in topics)
                    World.Issue(new ResearchCommand(Player, t.Id));
                break;
            case "build" or "place" or "place-blocked":
                if (Pick(u => u.Stats.CanBuild) is { } constructor)
                {
                    Selection.Select([constructor.Id]);
                    BuildMenuRequested = true;
                    Focus(constructor, 24);
                }
                else if (LcBuildPanel && Pick(u => u.IsStructure) is { } lcBuilding)
                {
                    BuildMenuRequested = true; // the side's panel, nothing to select
                    Focus(lcBuilding, 24);
                }

                break;
            case "designer-check":
                // Headless: every chassis/part/sub-part combination through the designer, then quit.
                Callable.From(() =>
                {
                    GD.Print(_designer.SelfTest());
                    GetTree().Quit();
                }).CallDeferred();
                break;
            case "designer" or "designer-unit":
                if ((Pick(u => HudCatalog.IsFactory(u) && HudCatalog.BuildingType(u.TypeId) == "Factory") ?? Pick(HudCatalog.IsFactory)) is { } yard)
                {
                    Selection.Select([yard.Id]);
                    Focus(yard, 30);
                    Callable.From(() => DesignerDemo(yard, produce: demo == "designer-unit")).CallDeferred();
                }

                break;
            case "feedback":
                if ((Pick(u => u.Stats.Structure?.Role is StructureRole.Refinery or StructureRole.MiningRefinery) ?? Pick(u => u.IsStructure)) is { } building)
                {
                    Focus(building, 22);
                    Selection.Select([building.Id]);
                }

                break;
            case "works-wall" or "works-bridge" or "works-fence" or "works-flatten" or "works-trench":
                RunWorksDemo(demo);
                break;
            case "combat":
                StartCombatDemo();
                break;
            case "research-tree" or "panels-buildings" or "panels-units" or "panels-build":
                StartPanelsDemo(demo); // GameHud.Panels.cs
                break;
            case "repair" or "supply":
                StartSupportDemo(demo);
                break;
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_demo.Length == 0)
            return;
        _demoFrames++;
        if (_demo.StartsWith("works-", StringComparison.Ordinal))
            WorksDemoFrame();
        var own = World.Units.Where(u => u.Owner == Player).ToList();
        switch (_demo)
        {
            case "place" or "place-blocked" when _demoFrames == 5:
            {
                var design = HudCatalog.Buildings(Faction).FirstOrDefault(b => b.Stats.Structure?.Role == StructureRole.PowerPlant) ?? HudCatalog.Buildings(Faction)[0];
                BeginPlacement(design);
                if ((Current.Constructors.FirstOrDefault() ?? (LcBuildPanel ? own.FirstOrDefault(u => u.IsStructure) : null)) is { } c)
                {
                    var (cx, cy) = c.Position.Cell;
                    if (_demo == "place-blocked" && own.FirstOrDefault(u => u.IsStructure && u.Footprint.Count > 0) is { } blocker)
                        _ghost.MoveTo(blocker.Position.Cell.X + 1, blocker.Position.Cell.Y);
                    else
                        _ghost.MoveTo(FindFreeSite(design, cx + 4, cy + 1).X, FindFreeSite(design, cx + 4, cy + 1).Y);
                    Camera.LookAtPoint(new Vector3(_ghost.Anchor.X + 0.5f, 0, _ghost.Anchor.Y + 0.5f), 14);
                }

                break;
            }
            case "rally" when _demoFrames == 5:
                BeginRally();
                break;
            case "tooltip" when _demoFrames == 20 && _tray.FirstTooltip() is { } content:
            {
                // Hover tooltips can't appear in capture runs (input is off): show one statically next to the tray.
                var panel = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
                panel.AddThemeStyleboxOverride("panel", _root.Theme.GetStylebox("panel", "TooltipPanel"));
                panel.AddChild(content);
                _root.AddChild(panel);
                panel.Size = panel.GetCombinedMinimumSize();
                panel.Position = new Vector2(_tray.Position.X - panel.Size.X - HudStyle.Pxf(8), _tray.Position.Y);
                break;
            }
            case "designer-unit" when _demoBlueprint != null && own.FirstOrDefault(u => u.TypeId == _demoBlueprint && !u.IsStructure) is { } produced:
                // The custom unit left the factory: back to normal speed, select it and follow it.
                Engine.TimeScale = 1;
                _demoBlueprint = null;
                _demoUnit = produced.Id;
                Selection.Select([produced.Id]);
                GD.Print($"Designer demo: produced {produced.TypeId} as unit {produced.Id} at tick {World.Tick}");
                break;
            case "designer-unit" when World.Find(_demoUnit) is { IsAlive: true } follow:
                Camera.LookAtPoint(View.ToWorld(follow.Position), 4.5f);
                break;
            case "combat":
                CombatDemoFrame(own);
                break;
            case "repair" or "supply":
                SupportDemoFrame();
                break;
            case "feedback" when _demoFrames is 10 or 30:
                if ((own.FirstOrDefault(u => u.Stats.Structure?.Role is StructureRole.Refinery or StructureRole.MiningRefinery) ?? own.FirstOrDefault(u => u.IsStructure)) is { } r)
                    FloatingText.Spawn(_worldRoot, View.ToWorld(r.Position, 2.2f), "+200", HudStyle.Credits);
                if (_demoFrames == 10)
                {
                    Toast(RejectionText("not enough credits"), HudStyle.Bad);
                    Toast(UiText.F("Fertiggestellt: {0}", HudCatalog.DisplayName(own.FirstOrDefault(u => u.IsStructure)?.TypeId ?? "?")), HudStyle.Good);
                }

                break;
        }
    }

    private string? _demoBlueprint;
    private int _demoUnit = -1;

    /// <summary>
    /// Debug states for the unit designer. "designer": grants the research for the faction's richest objdef sample with a
    /// sub-part (or "--designer-preset=BLUEPRINT"), saves one custom variant and opens the designer on it.
    /// "designer-unit": saves a new light design (never written with --no-save), queues it in the factory and runs the
    /// game at 6× until it rolls out.
    /// </summary>
    private void DesignerDemo(Unit factory, bool produce)
    {
        var faction = HudCatalog.FactionOf(factory.TypeId);
        var rules = DesignStore.Rules;
        foreach (var r in HudCatalog.DesignsFor(World, factory).Take(4).SelectMany(d => d.Stats.RequiredResearch).Distinct())
            World.GrantResearch(Player, r);
        void Grant(string blueprint)
        {
            // With the shield generators the chassis allows, so the designer shows the shield production fits and its price.
            var stats = RulesAdapter.ForBlueprint(blueprint);
            foreach (var r in stats.RequiredResearch.Concat(stats.ShieldOptions.SelectMany(s => s.RequiredResearch)))
                World.GrantResearch(Player, r);
        }

        bool Researched(Formats.Par.ParEntity e) => World.MeetsRequirements(Player, e.RequiredResearch);

        if (!produce)
        {
            var samples = HudCatalog.Designs(faction).Where(d => d.Group == DesignGroup.Land && rules.IsLegal(d.Blueprint)).ToList();
            var preset = (Arg("designer-preset") is { Length: > 0 } forced && rules.IsLegal(forced) ? forced : null)
                         ?? (samples.Where(d => d.Blueprint.Contains('@')).MaxBy(d => d.Stats.Cost) ?? samples.MaxBy(d => d.Stats.Cost))?.Blueprint;
            if (preset == null)
                return;
            Grant(preset);
            var design = DesignBlueprint.Parse(preset);
            var chassis = rules.Rules.Get(design.Chassis);
            var variant = rules.LineHeads(rules.PartsFor(chassis, 0)).Select(p => rules.Best(p, Researched))
                .FirstOrDefault(p => rules.Line(p).All(e => e.Name != design.Mounts[0].Part) && p.Category == Formats.Par.ParCategory.Weapon);
            if (variant != null)
            {
                var blueprint = $"{chassis.Name} # {string.Join(' ', DesignRules.SlotsOf(chassis).Select((_, i) => rules.PartsFor(chassis, i).Contains(variant) ? variant.Name : design.Mounts[0].ToString()))}";
                Grant(blueprint);
                if (rules.IsLegal(blueprint))
                    DesignStore.Save(faction, UnitDesigner.SuggestName(faction, blueprint), blueprint);
            }

            OpenDesigner();
            _designer.Load(preset);
            return;
        }

        // A light chassis with its last weapon line: a combination the objdef samples do not have.
        var light = rules.LineHeads(rules.Chassis(faction)).Where(c => RulesAdapter.ForBlueprint(c.Name).Movement != Simulation.Navigation.MovementClass.Air &&
                                                                         RulesAdapter.ForBlueprint(c.Name).Movement != Simulation.Navigation.MovementClass.Naval)
            .MinBy(c => c.Cost ?? 0);
        var weapon = light == null ? null : rules.LineHeads(rules.PartsFor(light, 0)).LastOrDefault(p => p.Category == Formats.Par.ParCategory.Weapon);
        if (light == null || weapon == null)
            return;
        var custom = $"{light.Name} # {weapon.Name}";
        Grant(custom);
        var saved = DesignStore.Save(faction, UnitDesigner.SuggestName(faction, custom), custom);
        World.SetMoney(Player, Math.Max(World.Player(Player).Money, 20000));
        World.Issue(new ProduceCommand(Player, factory.Id, custom));
        var (fx, fy) = factory.Position.Cell;
        World.Issue(new SetRallyPointCommand(Player, factory.Id, fx + 5, fy + 5));
        _demoBlueprint = custom;
        Engine.TimeScale = 6;
        GD.Print($"Designer demo: queued '{saved.Name}' ({custom}), {RulesAdapter.ForBlueprint(custom).BuildTicks} ticks, legal={rules.IsLegal(custom)}");
    }

    private (int X, int Y) FindFreeSite(BuildingDesign design, int x0, int y0)
    {
        for (var r = 0; r < 12; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                        continue;
                    var cells = LevelLoader.FootprintCells(design.Blueprint, x0 + dx, y0 + dy, _ghost.MisHeading);
                    if (World.SiteProblem(design.Stats, cells, LevelLoader.SimHeading(_ghost.MisHeading), known: KnownSites) == null)
                        return (x0 + dx, y0 + dy);
                }
            }
        }

        return (x0, y0);
    }
}
