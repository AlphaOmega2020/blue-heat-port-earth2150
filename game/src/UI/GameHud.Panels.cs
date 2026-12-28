using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The research window (<see cref="ResearchTreeDialog"/>, the original's F2 "Forschungsfenster öffnen", here
/// <see cref="KeyActions.ResearchTree"/>) and the panel tabs with their lists (<see cref="HudPanelTabs"/>,
/// <see cref="HudRoster"/>: "Selektiert", "Bauen", "Gebäude", "Einheiten" on the original's Alt keys). GameHud.cs calls
/// in from Build (<see cref="BuildPanels"/>), _Process (<see cref="RefreshPanels"/>), Layout (<see cref="LayoutPanels"/>),
/// _UnhandledInput (<see cref="HandlePanelKey"/>) and OnSelectionChanged (<see cref="OnPanelSelectionChanged"/>).
/// <para>
/// Research commands go into the simulation as always (<see cref="ResearchCommand"/> with its chain,
/// <see cref="CancelResearchCommand"/> for a topic, <see cref="PauseResearchCommand"/>). Until the next tick applies them
/// (while the game is paused, e.g. by the option "Pause im Forschungsfenster", that is until it goes on) the HUD shows the
/// research as they will leave it (<see cref="ResearchView"/>, <see cref="SimWorld.PreviewResearch"/>).
/// </para>
/// Debug: "--hud-demo=research-tree" (a research centre, some topics done, a chain queued and one paused; the window open
/// on it), "--hud-demo=panels-buildings|panels-units|panels-build" (that tab).
/// </summary>
public partial class GameHud
{
    private ResearchTreeDialog _researchTree = null!;
    private HudPanelTabs _panelTabs = null!;
    private HudRoster _roster = null!;
    private HudPlatoonStrip _platoonStrip = null!;
    private bool _researchTreeWanted;
    private bool _rosterSelecting;
    private ResearchState? _researchPreview;

    /// <summary>The tab of the panel shown in the selection panel's place.</summary>
    public HudPanel ActivePanel { get; private set; } = HudPanel.Selected;

    /// <summary>The research window is open.</summary>
    public bool ResearchTreeOpen => _researchTree is { } tree && IsInstanceValid(tree) && tree.Visible;

    /// <summary>The research window (QA).</summary>
    public ResearchTreeDialog? ResearchTree => _researchTree is { } tree && IsInstanceValid(tree) ? tree : null;

    /// <summary>The panel tabs and the list (QA).</summary>
    public HudPanelTabs? PanelTabs => _panelTabs is { } tabs && IsInstanceValid(tabs) ? tabs : null;

    public HudRoster? Roster => _roster is { } roster && IsInstanceValid(roster) ? roster : null;

    /// <summary>The platoon icons at the left, below the goals (QA).</summary>
    public HudPlatoonStrip? PlatoonStrip => _platoonStrip is { } strip && IsInstanceValid(strip) ? strip : null;

    private void BuildPanels()
    {
        _panelTabs = new HudPanelTabs { Name = "PanelTabs", Hud = this };
        _root.AddChild(_panelTabs);
        _roster = new HudRoster { Name = "Roster", Hud = this, Visible = false };
        _root.AddChild(_roster);
        _platoonStrip = new HudPlatoonStrip { Name = "PlatoonStrip", Hud = this, Visible = false }; // the platoons, top left (GameHud.Platoons.cs)
        _root.AddChild(_platoonStrip);
    }

    private void RefreshPanels()
    {
        _platoonStrip.Refresh();
        _panelTabs.Refresh(ActivePanel);
        var list = ActivePanel != HudPanel.Selected;
        _roster.Visible = list;
        if (list)
        {
            _selectionPanel.Visible = false;
            _roster.Refresh(ActivePanel);
        }

        if (ResearchTreeOpen)
            _researchTree.Refresh();
    }

    /// <summary>Where the platoon icons end, 0 while there are none: the mission's message lines (<see cref="MissionPanel"/>) keep below.</summary>
    public float PlatoonsBottom => PlatoonStrip is { Visible: true, Size.Y: > 0 } strip ? strip.Position.Y + strip.Size.Y : 0;

    /// <summary>Where the mission's message lines end: above the lists, whether one is open or not, and above the hint of an order mode where that reaches higher.</summary>
    public float MessagesBottom { get; private set; }

    /// <summary>The minimap of a HUD layer, or its usual place while there is none.</summary>
    private static Rect2 MinimapRect(Node? layer, Vector2 viewport) =>
        layer?.GetNodeOrNull<Control>(MinimapPath) is { Visible: true } map ? map.GetGlobalRect() : new Rect2(viewport.X - 280, viewport.Y - 280, 264, 264);

    private static readonly NodePath MinimapPath = "Minimap";

    /// <summary>The width of the texts at the left of a HUD layer: help, goals, message lines (<see cref="HudCornerLayout.ColumnWidth"/>).</summary>
    public static float LeftColumnWidth(Node? layer, Vector2 viewport) => HudCornerLayout.ColumnWidth(MinimapRect(layer, viewport).Position.X, HudStyle.Scale);

    /// <summary>Width the tab strip takes left of the selection panel.</summary>
    private float PanelTabsWidth => _panelTabs is { } tabs && IsInstanceValid(tabs) ? tabs.GetCombinedMinimumSize().X + HudStyle.Pxf(4) : 0;

    /// <param name="width">The selection panel's and the lists' width.</param>
    private void LayoutPanels(float margin, float gap, float width)
    {
        var tabs = _panelTabs.GetCombinedMinimumSize();
        _panelTabs.Size = tabs;
        // The tabs and the lists end at the screen's margin, whatever the selection panel holds (it scrolls what does not fit).
        var panelBottom = GetViewportRect().Size.Y - margin;
        _panelTabs.Position = new Vector2(margin, panelBottom - tabs.Y);
        // The lists take the selection panel's place, a little taller (two rows of tiles with their names). Their width is the one
        // measured for them, not the hidden panel's size: the engine keeps that at least as wide as the panel's own content.
        var listsTop = HudCornerLayout.ListsTop(GetViewportRect().Size.Y, HudStyle.Scale);
        _roster.Size = new Vector2(width, panelBottom - listsTop);
        _roster.Position = new Vector2(_selectionPanel.Position.X, listsTop);
        MessagesBottom = listsTop - gap;
    }

    /// <summary>
    /// The platoons at the left, below the F1 help while it shows and below the mission's goals as they stand in this frame;
    /// wrapped into rows within the column and the room down to the hint of an order mode or the lists (and what the message
    /// lines keep), their height known now (the message lines take it). After <see cref="LayoutHint"/>, which gives
    /// <see cref="MessagesBottom"/>.
    /// </summary>
    private void LayoutPlatoons(float margin, float gap, float column)
    {
        var above = Mathf.Max(Mathf.Max(_topBar?.GoalsTop ?? 0, PlaceGoals()), HudStyle.TopEdge);
        var top = Mathf.Max(HudStyle.Pxf(92), above + HudStyle.Pxf(6));
        _platoonStrip.Position = new Vector2(margin, top);
        _platoonStrip.Place(column, HudCornerLayout.PlatoonsRoom(top, gap, HudPlatoonStrip.IconSide, MessagesBottom));
    }

    /// <summary>
    /// The hint of an order mode: above the selection panel or the open list, from its left edge, and wrapped before the
    /// command card (<paramref name="right"/>). The mission's message lines keep above it.
    /// </summary>
    private void LayoutHint(float right, float gap)
    {
        if (!_hint.Visible)
            return;
        var left = _selectionPanel.Position.X;
        var width = Mathf.Min(_hintTextWidth, right - left - _hintFrame.X);
        var size = new Vector2(width, _hintLabel.Fit(width)) + _hintFrame;
        var top = (_roster.Visible ? _roster : (Control)_selectionPanel).Position.Y - gap - size.Y;
        _hint.Size = size;
        _hint.Position = new Vector2(left, top);
        MessagesBottom = Mathf.Min(MessagesBottom, top - gap);
    }

    private bool HandlePanelKey(InputEventKey key)
    {
        if (InputBindings.Is(KeyActions.ResearchTree, key))
            ToggleResearchTree();
        else if (InputBindings.Is(KeyActions.PanelSelected, key))
            ShowPanel(HudPanel.Selected);
        else if (InputBindings.Is(KeyActions.PanelBuild, key))
            ShowPanel(HudPanel.Build);
        else if (InputBindings.Is(KeyActions.PanelBuildings, key))
            ShowPanel(HudPanel.Buildings);
        else if (InputBindings.Is(KeyActions.PanelUnits, key))
            ShowPanel(HudPanel.Units);
        else if (InputBindings.Is(KeyActions.PanelPlatoons, key))
            ShowPanel(HudPanel.Platoons);
        else if (InputBindings.Is(KeyActions.PanelNext, key))
        {
            var tabs = Enum.GetValues<HudPanel>().Length;
            ShowPanel((HudPanel)(((int)ActivePanel + (key.ShiftPressed ? tabs - 1 : 1)) % tabs));
        }
        else
            return false;
        return true;
    }

    // ------------------------------------------------------------------ panel tabs

    /// <summary>Shows a tab (<paramref name="toggle"/>: the active list's tab again goes back to "Selektiert").</summary>
    public void ShowPanel(HudPanel panel, bool toggle = false)
    {
        if (toggle && panel == ActivePanel)
            panel = HudPanel.Selected;
        // "Bau-Register" with builders selected (or for LC, always): the build menu in the tray.
        if (panel == HudPanel.Build && (Current.Constructors.Count > 0 || LcBuildPanel))
            BuildMenuRequested = true;
        if (panel == ActivePanel)
            return;
        ActivePanel = panel;
        PlayClick();
    }

    /// <summary>A selection made in the world (a click, a box, a group key) shows "Selektiert" again.</summary>
    private void OnPanelSelectionChanged()
    {
        if (!_rosterSelecting && ActivePanel != HudPanel.Selected && Selection.SelectedIds.Count > 0)
            ActivePanel = HudPanel.Selected;
    }

    /// <summary>Selects from a list: the camera stays, and so does the tab.</summary>
    public void SelectFromRoster(IReadOnlyCollection<int> ids, bool additive)
    {
        _rosterSelecting = true;
        try
        {
            Selection.Select(ids, additive);
        }
        finally
        {
            _rosterSelecting = false;
        }
    }

    public void DeselectFromRoster(IReadOnlyCollection<int> ids)
    {
        _rosterSelecting = true;
        try
        {
            Selection.Deselect(ids);
        }
        finally
        {
            _rosterSelecting = false;
        }
    }

    /// <summary>The camera to a unit or building (its layer shown).</summary>
    public void JumpTo(Unit unit)
    {
        if (unit.Layer != LayerView.ActiveLayer)
            LayerView.Active?.RequestLayer(unit.Layer);
        Camera.LookAtPoint(View.ToWorld(unit.Position), instant: false);
        PlayClick();
    }

    // ------------------------------------------------------------------ research

    /// <summary>
    /// The local player's research as the HUD shows it: the world's, with the research commands issued since the last
    /// tick already applied (<see cref="SimWorld.PreviewResearch"/>).
    /// </summary>
    public ResearchState ResearchView
    {
        get
        {
            var research = World.Player(Player).Research;
            var pending = PendingResearchOf(research);
            pending.Prune();
            if (pending.Commands.Count == 0)
                return research;
            // The preview is this HUD's: it is rebuilt when the pending list changed (also by the other world's HUD, in a
            // campaign) or this world stepped.
            var key = (pending, World, World.Tick, pending.Version);
            if (_researchPreview == null || _researchPreviewKey != key)
            {
                _researchPreview = World.PreviewResearch(Player, pending.InStepOrder());
                _researchPreviewKey = key;
            }

            return _researchPreview;
        }
    }

    private (PendingResearch? Pending, SimWorld? World, int Tick, int Version) _researchPreviewKey;

    /// <summary>
    /// The research commands issued and not yet applied, kept with the <see cref="ResearchState"/> they are for, not with a
    /// HUD: in a campaign the home base's HUD and the mission area's show one shared state, so a topic queued, paused or
    /// cancelled in one shows at once in the other too, also while the game is paused.
    /// </summary>
    private sealed class PendingResearch
    {
        private readonly List<SimWorld> _worlds = [];
        private readonly List<int> _ticks = [];

        /// <summary>The commands in the order they were issued (any world's).</summary>
        public List<Command> Commands { get; } = [];

        private readonly List<Command> _ordered = [];

        /// <summary>
        /// The commands in the order the simulation applies them: a campaign steps the mission area (world slot 0) before the
        /// home base (its world number), so the mission world's commands come first, each world's in issue order. The list is
        /// reused; call it only when the preview is rebuilt.
        /// </summary>
        public List<Command> InStepOrder()
        {
            _ordered.Clear();
            for (var slot = 0; slot < ResearchEntry.Worlds; slot++)
            {
                for (var i = 0; i < Commands.Count; i++)
                {
                    if (_worlds[i].ResearchSlot == slot)
                        _ordered.Add(Commands[i]);
                }
            }

            return _ordered;
        }

        /// <summary>Counts every change to <see cref="Commands"/>.</summary>
        public int Version { get; private set; }

        public void Add(Command command, SimWorld world)
        {
            Commands.Add(command);
            _worlds.Add(world);
            _ticks.Add(world.Tick);
            Version++;
        }

        /// <summary>Drops the commands whose world has stepped since they were issued: that step applied them.</summary>
        public void Prune()
        {
            for (var i = Commands.Count - 1; i >= 0; i--)
            {
                if (_worlds[i].Tick == _ticks[i])
                    continue;
                Commands.RemoveAt(i);
                _worlds.RemoveAt(i);
                _ticks.RemoveAt(i);
                Version++;
            }
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ResearchState, PendingResearch> PendingResearchByState = new();

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ResearchState, PendingResearch>.CreateValueCallback NewPendingResearch =
        static _ => new PendingResearch();

    private static PendingResearch PendingResearchOf(ResearchState research) => PendingResearchByState.GetValue(research, NewPendingResearch);

    private void IssueResearch(Command command)
    {
        World.Issue(command);
        PendingResearchOf(World.Player(Player).Research).Add(command, World);
    }

    public void OpenResearchTree(ResearchGroup? group = null)
    {
        CancelMode(silent: true);
        CloseWindowsBut(_researchTree); // one window at a time (GameHud.Windows.cs)
        _researchTreeWanted = true;
        _researchTree.Open(group);
        PlayClick();
    }

    public void CloseResearchTree(bool silent = false)
    {
        _researchTreeWanted = false;
        if (!ResearchTreeOpen)
            return;
        _researchTree.Visible = false;
        if (!silent)
            PlayClick();
    }

    public void ToggleResearchTree()
    {
        if (ResearchTreeOpen)
            CloseResearchTree();
        else
            OpenResearchTree();
    }

    /// <summary>
    /// A left click on a topic, as in the original's research window: a topic not queued is queued with every missing
    /// prerequisite; a queued one is paused, a paused one goes on.
    /// </summary>
    public void ResearchClick(int id)
    {
        var state = ResearchView;
        switch (ResearchTreeDialog.StateOf(World, state, id, out var chain))
        {
            case ResearchTopicState.Done:
                return;
            case ResearchTopicState.Researching or ResearchTopicState.Queued:
                IssueResearch(new PauseResearchCommand(Player, id, true));
                break;
            case ResearchTopicState.Paused:
                IssueResearch(new PauseResearchCommand(Player, id, false));
                break;
            case ResearchTopicState.Blocked:
                Toast(UiText.L("Forschung nicht verfügbar"), HudStyle.Warn);
                return;
            default:
                IssueResearch(new ResearchCommand(Player, id, Chain: true));
                if (chain is { Count: > 1 })
                    Toast(UiText.P("{1}: mit {0} Voraussetzung eingereiht", "{1}: mit {0} Voraussetzungen eingereiht", chain.Count - 1, chain.Count - 1, TopicName(id)), HudStyle.Power);
                break;
        }

        PlayClick();
    }

    /// <summary>A right click on a queued topic: it and every queued topic that needs it are cancelled (paid ones refunded).</summary>
    public void CancelResearchTopic(int id)
    {
        var state = ResearchView;
        if (!state.IsQueued(id))
            return;
        var removed = World.ResearchDependants(state, id);
        IssueResearch(new CancelResearchCommand(Player, id));
        if (removed.Count > 1)
            Toast(UiText.P("{1} abgebrochen, mit {0} Thema, das darauf aufbaut", "{1} abgebrochen, mit {0} Themen, die darauf aufbauen", removed.Count - 1, removed.Count - 1,
                TopicName(id)), HudStyle.Warn);
        PlayClick();
    }

    /// <summary>Cancels the last queued topic (the selection panel's queue).</summary>
    public void CancelLastResearch()
    {
        if (ResearchView.Queue is { Count: > 0 } queue)
            CancelResearchTopic(queue[^1]);
    }

    private string TopicName(int id) => World.ResearchCatalog.TryGetValue(id, out var def) ? HudCatalog.ResearchName(def.Name) : $"#{id}";

    // ------------------------------------------------------------------ debug demo states (hidden capture runs)

    private void StartPanelsDemo(string demo)
    {
        switch (demo)
        {
            case "panels-buildings":
                // The list with a factory picked from it: its production in the tray, the camera where it was.
                ShowPanel(HudPanel.Buildings);
                if (World.Units.FirstOrDefault(u => u.Owner == Player && HudCatalog.IsFactory(u)) is { } factory)
                    SelectFromRoster([factory.Id], additive: false);
                break;
            case "panels-units":
                // Two squads of the faction's first armed land designs next to the base (a skirmish starts without any).
                var armed = World.Units.Where(u => u.Owner == Player && HudCatalog.IsFactory(u))
                    .Select(u => (Yard: u, Designs: HudCatalog.DesignsFor(World, u).Where(d => d.Group == DesignGroup.Land && d.Stats.Weapons.Count > 0).Take(2).ToList()))
                    .FirstOrDefault(x => x.Designs.Count > 0);
                if (armed.Yard is { } yard)
                {
                    var designs = armed.Designs;
                    var (fx, fy) = yard.Position.Cell;
                    for (var i = 0; i < designs.Count * 3 - 1; i++)
                    {
                        var design = designs[i % designs.Count];
                        World.SpawnUnit(design.Blueprint, Player, Simulation.Math.FixVec2.CellCenter(fx + 6 + i % 3 * 2, fy + 6 + i / 3 * 2), 0, design.Stats);
                    }
                }

                ShowPanel(HudPanel.Units);
                if (World.Units.Where(u => u.Owner == Player && u.IsAlive && !u.IsStructure && HudRoster.CategoryOf(u) == null).GroupBy(u => u.TypeId)
                        .MaxBy(g => g.Count()) is { } group)
                    SelectFromRoster(group.Select(u => u.Id).ToList(), additive: false);
                break;
            case "panels-build":
                ShowPanel(HudPanel.Build);
                if (World.Units.FirstOrDefault(u => u.Owner == Player && HudCatalog.CanConstruct(u) && !u.IsStructure) is { } builder)
                {
                    SelectFromRoster([builder.Id], additive: false);
                    BuildMenuRequested = true;
                }
                else if (LcBuildPanel)
                {
                    BuildMenuRequested = true;
                }

                break;
            case "research-tree":
                Callable.From(ResearchTreeDemo).CallDeferred();
                break;
        }
    }

    /// <summary>A research centre (placed if the map has none), the first topic of every line done, a weapon chain queued with one topic paused, the window open on it.</summary>
    private void ResearchTreeDemo()
    {
        var own = World.Units.Where(u => u.Owner == Player).ToList();
        if (!own.Any(HudCatalog.IsResearchCenter) && (own.FirstOrDefault(u => u.Stats.CanBuild) ?? own.FirstOrDefault(u => u.IsStructure)) is { } anchor &&
            HudCatalog.Buildings(Faction).FirstOrDefault(b => b.Stats.Structure?.Role == StructureRole.ResearchCenter) is { } rc)
        {
            var (x, y) = FindFreeSite(rc, anchor.Position.Cell.X + 3, anchor.Position.Cell.Y + 3);
            World.SpawnStructure(rc.Blueprint, Player, (x, y), LevelLoader.SimHeading(128), rc.Stats, LevelLoader.FootprintCells(rc.Blueprint, x, y, 128));
        }

        World.SetMoney(Player, Math.Max(World.Player(Player).Money, 50000));
        var topics = HudCatalog.ResearchTopics(World, Faction);
        foreach (var root in topics.Where(t => t.Def.Requires.Count == 0 && t.Group != ResearchGroup.Special).Take(9))
            World.GrantResearch(Player, root.Id);
        // The longest weapon chain still to go, queued with its prerequisites; an independent topic queued and paused.
        var chained = topics.Where(t => t.Group == ResearchGroup.Weapon).Select(t => (Topic: t, Chain: World.ResearchChain(Player, t.Id)))
            .Where(x => x.Chain != null).MaxBy(x => x.Chain!.Count);
        if (chained.Topic != null)
            IssueResearch(new ResearchCommand(Player, chained.Topic.Id, Chain: true));
        var paused = topics.FirstOrDefault(t => t.Group == ResearchGroup.Weapon && World.CanResearch(Player, t.Id) && chained.Chain?.Contains(t.Id) != true);
        if (paused != null)
        {
            IssueResearch(new ResearchCommand(Player, paused.Id, Chain: true));
            IssueResearch(new PauseResearchCommand(Player, paused.Id, true));
        }

        OpenResearchTree(ResearchGroup.Weapon);
        if (chained.Topic != null)
            _researchTree.Reveal(chained.Topic.Id);
        GD.Print($"Research tree demo: {Faction}, chain {string.Join(" > ", chained.Chain?.Select(TopicName) ?? [])}, paused {(paused == null ? "-" : TopicName(paused.Id))}");
    }
}
