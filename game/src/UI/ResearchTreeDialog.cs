using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Economy;
using Godot;

namespace Earth2150.UI;

/// <summary>What a topic is to the player now (the research tree's colours).</summary>
public enum ResearchTopicState
{
    /// <summary>Researched.</summary>
    Done,
    /// <summary>The topic being researched (the original's "Status: Forschung").</summary>
    Researching,
    /// <summary>Queued, waiting its turn ("Status: warte").</summary>
    Queued,
    /// <summary>Queued and on hold ("Status: Pause").</summary>
    Paused,
    /// <summary>Can be queued on its own: its prerequisites are researched or queued.</summary>
    Available,
    /// <summary>Can be queued with the prerequisites it still lacks (a click queues the chain).</summary>
    Chain,
    /// <summary>Not researchable here: a mission forbids it or something in its chain.</summary>
    Blocked,
}

/// <summary>
/// The research window: the faction's whole research tree (the original's "ResearchTree" dialog, opened with its F2
/// "Forschungsfenster öffnen" and from a research centre), one tab per research group (Chassis, Waffen, Munition,
/// Spezialausrüstung). Topics sit left to right along their prerequisites (<see cref="ResearchTreeLayout"/>) with their
/// state, price and time; the panel beside shows the topic under the mouse with its chain (the original's
/// "Gesamtkosten" / "Gesamtzeit" of everything a click queues) and the queue. As in the original: a left click queues a
/// topic with every missing prerequisite, on a queued topic it pauses or resumes it, a right click cancels it (and what
/// builds on it); queue numbers count the topics not paused. Commands go through <see cref="GameHud"/> into the
/// simulation; what waits for the next tick (during a pause, see the option "Pause im Forschungsfenster") shows at once
/// through <see cref="SimWorld.PreviewResearch"/>.
/// </summary>
public partial class ResearchTreeDialog : PanelContainer
{
    public GameHud Hud { get; set; } = null!;

    /// <summary>The tab shown.</summary>
    public ResearchGroup Group { get; private set; } = ResearchGroup.Chassis;

    /// <summary>A topic's width: what fills the tree's width (the tab's columns), between 186 and 270 px at 1080p.</summary>
    internal float NodeWidth { get; private set; } = HudStyle.Pxf(186);
    internal float NodeHeight => HudStyle.Pxf(50);
    internal float ColumnGap => HudStyle.Pxf(34);
    internal float RowGap => HudStyle.Pxf(10);
    internal float Margin => HudStyle.Pxf(14);

    private readonly Dictionary<int, ResearchTreeNode> _nodes = new();
    private readonly List<(int From, int To)> _edges = [];
    private readonly HashSet<int> _crossTab = [];
    private List<ResearchTopic> _topics = [];
    private (SimWorld? World, Formats.Par.ParFaction Faction) _topicsOf;
    private Dictionary<int, ResearchTopic> _byId = new();
    private readonly Dictionary<ResearchGroup, Button> _tabButtons = new();
    private HBoxContainer _tabBar = null!;
    private Label _subtitle = null!;
    private Label _centres = null!;
    private Control _headerRest = null!;
    private ScrollContainer _scroll = null!;
    private ResearchTreeCanvas _canvas = null!;
    private VBoxContainer _details = null!;
    private ScrollContainer _detailsScroll = null!, _queueScroll = null!;
    private bool _overDetails;
    private VBoxContainer _queue = null!;
    private Label _queueTitle = null!;
    private readonly List<Action> _detailUpdaters = [];
    private readonly List<Action> _queueUpdaters = [];
    private string _treeKey = "", _detailsKey = "", _queueKey = "", _stateKey = "";
    private int _hover = -1, _focus = -1;
    /// <summary>The topic pointed at or clicked last: shown while the pointer is on its details, which may have to be scrolled.</summary>
    private int _pointed = -1;
    private HashSet<int> _highlight = [];
    private int _scrollTo = -1;

    // Per frame (Refresh): the research as the HUD shows it, queue numbers, chains.
    internal ResearchState State { get; private set; } = new();
    internal int Centres { get; private set; }
    private readonly Dictionary<int, int> _numbers = new();

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        AddThemeStyleboxOverride("panel", HudStyle.Panel(14));

        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", HudStyle.Px(10));
        AddChild(box);
        box.AddChild(BuildHeader());

        var body = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", HudStyle.Px(14));
        box.AddChild(body);

        var treeFrame = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        treeFrame.AddThemeStyleboxOverride("panel", HudStyle.Box(new Color(0.015f, 0.02f, 0.025f, 0.55f), HudStyle.Line with { A = 0.35f }, 1, 4, 0));
        body.AddChild(treeFrame);
        _scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            MouseFilter = MouseFilterEnum.Pass,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        StyleScrollBar(_scroll.GetHScrollBar());
        treeFrame.AddChild(_scroll);
        _canvas = new ResearchTreeCanvas { Dialog = this, MouseFilter = MouseFilterEnum.Pass };
        _scroll.AddChild(_canvas);

        body.AddChild(new VSeparator { Modulate = new Color(1, 1, 1, 0.25f) });
        body.AddChild(BuildSidePanel());
        box.AddChild(BuildFooter());
    }

    /// <summary>Esc closes the window before anything else (as the unit designer).</summary>
    public override void _Input(InputEvent @event)
    {
        if (!Visible || RunFlags.IgnoreInput || @event is not InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.Escape })
            return;
        Hud.CloseResearchTree();
        GetViewport().SetInputAsHandled();
    }

    private static void StyleScrollBar(ScrollBar bar)
    {
        var grabber = HudStyle.Box(HudStyle.Accent with { A = 0.55f }, Colors.Transparent, 0, 3, 0);
        var track = HudStyle.Box(new Color(1, 1, 1, 0.04f), Colors.Transparent, 0, 3, 0);
        track.ContentMarginTop = track.ContentMarginBottom = HudStyle.Pxf(3);
        bar.AddThemeStyleboxOverride("scroll", track);
        bar.AddThemeStyleboxOverride("grabber", grabber);
        bar.AddThemeStyleboxOverride("grabber_highlight", HudStyle.Box(HudStyle.Accent with { A = 0.8f }, Colors.Transparent, 0, 3, 0));
        bar.AddThemeStyleboxOverride("grabber_pressed", HudStyle.Box(HudStyle.Accent, Colors.Transparent, 0, 3, 0));
    }

    private Control BuildHeader()
    {
        var header = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        header.AddThemeConstantOverride("separation", HudStyle.Px(10));
        header.AddChild(HudStyle.Label(Menu.MenuText.T("translateCommandResearch", "Forschung"), 20, HudStyle.Text, HudStyle.Bold));
        _subtitle = HudStyle.Label("", 13, HudStyle.TextDim);
        _subtitle.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _subtitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _subtitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        header.AddChild(_subtitle);
        _centres = HudStyle.Label("", 13, HudStyle.TextDim, HudStyle.Medium);
        _centres.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _centres.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _centres.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        header.AddChild(_centres);
        _headerRest = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        header.AddChild(_headerRest);
        _tabBar = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _tabBar.AddThemeConstantOverride("separation", HudStyle.Px(3));
        header.AddChild(_tabBar);
        foreach (var group in Enum.GetValues<ResearchGroup>())
        {
            var tab = group;
            var button = new Button
            {
                Text = HudCatalog.GroupTitle(group),
                FocusMode = FocusModeEnum.None,
                ToggleMode = true,
                CustomMinimumSize = new Vector2(HudStyle.Px(70), HudStyle.Px(28)),
            };
            button.AddThemeFontSizeOverride("font_size", HudStyle.Px(13));
            button.Pressed += () =>
            {
                ShowGroup(tab);
                Hud.PlayClick();
            };
            _tabButtons[group] = button;
            _tabBar.AddChild(button);
        }

        var close = new Button
        {
            Text = "✕",
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = HudStyle.Px(30, 28),
            TooltipText = InputBindings.Label(KeyActions.ResearchTree) is { Length: > 0 } key ? UiText.F("Schließen ({0} / Esc)", key) : UiText.L("Schließen (Esc)"),
        };
        close.Pressed += () => Hud.CloseResearchTree();
        header.AddChild(close);
        return header;
    }

    private Control BuildSidePanel()
    {
        var side = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(HudStyle.Px(300), 0) };
        side.AddThemeConstantOverride("separation", HudStyle.Px(8));
        _detailsScroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            CustomMinimumSize = new Vector2(0, HudStyle.Px(90)),
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass,
        };
        _detailsScroll.GetVScrollBar().MouseFilter = MouseFilterEnum.Pass; // the pointer on the bar is on the details too
        _detailsScroll.MouseEntered += () => _overDetails = true;
        _detailsScroll.MouseExited += () => _overDetails = false;
        side.AddChild(_detailsScroll);
        _details = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _details.AddThemeConstantOverride("separation", HudStyle.Px(5));
        _detailsScroll.AddChild(_details);
        side.AddChild(new HSeparator { Modulate = new Color(1, 1, 1, 0.25f) });
        _queueTitle = HudStyle.Label("", 14, HudStyle.Text, HudStyle.Bold);
        side.AddChild(_queueTitle);
        var queueScroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            CustomMinimumSize = new Vector2(0, HudStyle.Px(QueueMinHeight)),
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass,
        };
        _queueScroll = queueScroll;
        side.AddChild(queueScroll);
        _queue = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _queue.AddThemeConstantOverride("separation", HudStyle.Px(2));
        queueScroll.AddChild(_queue);
        return side;
    }

    /// <summary>The queue's height in HUD units that the topic's details leave it.</summary>
    private const float QueueMinHeight = 74;

    /// <summary>
    /// The topic's details get the height they need and the queue the rest; the header's two texts their widths, and less
    /// where the tabs leave no room. By stretch ratios: the window's smallest size stays what it is.
    /// </summary>
    private void ShareRoom()
    {
        var height = _detailsScroll.Size.Y + _queueScroll.Size.Y;
        if (height > 0)
        {
            var details = Mathf.Clamp(_details.GetCombinedMinimumSize().Y, 1, Mathf.Max(height - HudStyle.Pxf(QueueMinHeight), 1));
            SetRatio(_detailsScroll, details);
            SetRatio(_queueScroll, Mathf.Max(height - details, 1));
        }

        var width = _subtitle.Size.X + _centres.Size.X + _headerRest.Size.X;
        SetRatio(_subtitle, _subtitleWidth);
        SetRatio(_centres, _centresWidth);
        SetRatio(_headerRest, Mathf.Max(width - _subtitleWidth - _centresWidth, 1));
    }

    private float _subtitleWidth = 1, _centresWidth = 1;
    private string? _subtitleText, _centresText;

    private static void SetRatio(Control control, float ratio)
    {
        if (control.SizeFlagsStretchRatio != ratio)
            control.SizeFlagsStretchRatio = ratio;
    }

    /// <summary>Sets a header text; the width it needs, with a little to spare for the rounding of the shares. <paramref name="set"/> is the text set last: the label's own is not read every frame.</summary>
    private static void SetHeaderText(Label label, string text, ref string? set, ref float width)
    {
        if (set == text)
            return;
        set = text;
        label.Text = text;
        width = label.GetThemeFont("font").GetStringSize(text, fontSize: label.GetThemeFontSize("font_size")).X + 4;
    }

    private Control BuildFooter()
    {
        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", HudStyle.Px(3));
        var footer = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore };
        footer.AddThemeConstantOverride("h_separation", HudStyle.Px(14));
        footer.AddThemeConstantOverride("v_separation", HudStyle.Px(3));
        box.AddChild(footer);
        foreach (var state in new[] { ResearchTopicState.Done, ResearchTopicState.Researching, ResearchTopicState.Queued, ResearchTopicState.Paused,
                     ResearchTopicState.Available, ResearchTopicState.Chain, ResearchTopicState.Blocked })
        {
            var item = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            item.AddThemeConstantOverride("separation", HudStyle.Px(5));
            var swatch = new Panel { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = HudStyle.Px(14, 14), SizeFlagsVertical = SizeFlags.ShrinkCenter };
            swatch.AddThemeStyleboxOverride("panel", HudStyle.Box(ResearchTreeNode.Fill(state), ResearchTreeNode.Border(state), state is ResearchTopicState.Researching ? 2 : 1, 3, 0));
            item.AddChild(swatch);
            item.AddChild(HudStyle.Label(StateName(state), 12, HudStyle.TextDim));
            footer.AddChild(item);
        }

        var hint = HudStyle.Label(UiText.L("Linksklick: mit fehlenden Voraussetzungen einreihen, eingereiht: Pause / weiter · Rechtsklick: abbrechen"), 12, HudStyle.TextFaint);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        hint.CustomMinimumSize = new Vector2(HudStyle.Px(120), 0);
        box.AddChild(hint);
        return box;
    }

    /// <summary>Legend name of a state (UI language).</summary>
    public static string StateName(ResearchTopicState state) => state switch
    {
        ResearchTopicState.Done => UiText.L("Erforscht"),
        ResearchTopicState.Researching => UiText.L("In Forschung"),
        ResearchTopicState.Queued => UiText.L("Eingereiht"),
        ResearchTopicState.Paused => UiText.L("Angehalten"),
        ResearchTopicState.Available => UiText.L("Verfügbar"),
        ResearchTopicState.Chain => UiText.L("Mit Voraussetzungen"),
        _ => UiText.L("Gesperrt"),
    };

    // ------------------------------------------------------------------ opening, tabs

    /// <summary>Shows the window on a tab (default: the one of the topic researched now, else the last one shown).</summary>
    public void Open(ResearchGroup? group = null)
    {
        Visible = true;
        Refresh();
        var current = State.Current;
        if (group == null && current >= 0 && _byId.TryGetValue(current, out var topic))
            group = topic.Group;
        ShowGroup(group ?? Group);
        if (current >= 0 && _byId.ContainsKey(current))
        {
            _focus = _pointed = current;
            _scrollTo = current;
        }
    }

    public void ShowGroup(ResearchGroup group)
    {
        if (Group != group)
        {
            Group = group;
            _hover = _pointed = -1;
            _treeKey = "";
            _scroll.ScrollHorizontal = 0;
            _scroll.ScrollVertical = 0;
        }

        foreach (var (g, button) in _tabButtons)
            button.SetPressedNoSignal(g == Group);
        Refresh();
    }

    /// <summary>Shows a topic: its tab, scrolled into view, in the side panel.</summary>
    public void Reveal(int id)
    {
        if (!_byId.TryGetValue(id, out var topic))
            return;
        ShowGroup(topic.Group);
        _focus = _pointed = id;
        _scrollTo = id;
        Refresh();
    }

    // ------------------------------------------------------------------ state

    /// <summary>The state of a topic in <paramref name="state"/> (the HUD's view of the player's research).</summary>
    public static ResearchTopicState StateOf(SimWorld world, ResearchState state, int id, out IReadOnlyList<int>? chain)
    {
        chain = null;
        if (state.Has(id))
            return ResearchTopicState.Done;
        if (state.IsQueued(id))
            return state.IsPaused(id) ? ResearchTopicState.Paused : id == state.Current ? ResearchTopicState.Researching : ResearchTopicState.Queued;
        chain = world.ResearchChain(state, id);
        return chain == null ? ResearchTopicState.Blocked : chain.Count <= 1 ? ResearchTopicState.Available : ResearchTopicState.Chain;
    }

    internal ResearchTopicState StateOf(int id, out IReadOnlyList<int>? chain) => StateOf(Hud.World, State, id, out chain);

    /// <summary>Queue number of a topic (the topics not paused, counted from 1, as the original), or 0.</summary>
    internal int NumberOf(int id) => _numbers.GetValueOrDefault(id);

    internal bool IsHighlighted(int id) => _highlight.Contains(id);

    internal int Hovered => _hover;

    /// <summary>The topic in the side panel (-1 none), and the part of the panel that scrolls it (QA).</summary>
    public int DetailsTopic { get; private set; } = -1;
    public ScrollContainer DetailsScroll => _detailsScroll;

    /// <summary>Called by the HUD every frame while the window is open.</summary>
    public void Refresh()
    {
        if (Hud?.World == null || _canvas == null)
            return;
        var world = Hud.World;
        State = Hud.ResearchView;
        Centres = world.ResearchCentresEverywhere(Hud.Player); // a campaign's home base and mission area research together
        _numbers.Clear();
        var number = 1;
        foreach (var id in State.Queue)
        {
            if (!State.IsPaused(id))
                _numbers[id] = number++;
        }

        // The faction's topics depend on the world and the faction only (looked up again when either changes).
        if (_topicsOf.World != world || _topicsOf.Faction != Hud.Faction)
        {
            _topicsOf = (world, Hud.Faction);
            _topics = HudCatalog.ResearchTopics(world, Hud.Faction).ToList();
            _byId = _topics.ToDictionary(t => t.Id);
            _treeKey = "";
        }

        var treeKey = $"{Hud.Faction}:{Group}:{_topics.Count}:{HudStyle.Scale}";
        if (treeKey != _treeKey)
        {
            _treeKey = treeKey;
            RebuildTree();
        }

        var done = _topics.Count(t => State.Has(t.Id));
        SetHeaderText(_subtitle, UiText.F("Forschungsbaum · {0} von {1} Themen erforscht", done, _topics.Count), ref _subtitleText, ref _subtitleWidth);
        SetHeaderText(_centres, Centres == 0
            ? UiText.L("Kein Forschungszentrum: Die Forschung wartet, bis eines steht")
            : UiText.P("{0} Forschungszentrum", "{0} Forschungszentren", Centres) +
              (Centres >= 2 ? " · " + UiText.F("{0} % der Zeit", SimWorld.ResearchTimePercent(Centres)) : ""), ref _centresText, ref _centresWidth);
        _centres.AddThemeColorOverride("font_color", Centres == 0 ? HudStyle.Warn : HudStyle.TextDim);
        foreach (var (group, button) in _tabButtons)
        {
            var inGroup = _topics.Where(t => t.Group == group).ToList();
            button.Disabled = inGroup.Count == 0;
            button.TooltipText = UiText.F("{0} von {1} erforscht", inGroup.Count(t => State.Has(t.Id)), inGroup.Count);
        }

        // The chain under the mouse (or of the topic shown) lights up.
        var focus = _hover >= 0 ? _hover : _overDetails && _pointed >= 0 ? _pointed : _focus;
        _highlight = [];
        if (focus >= 0 && StateOf(focus, out var chain) is not ResearchTopicState.Done && chain != null)
            _highlight = chain.ToHashSet();

        var stateKey = string.Join(",", State.Queue) + "|" + string.Join(",", State.Paused) + "|" + State.Current + "|" + State.Completed.Count + "|" +
                       focus + "|" + Centres + "|" + string.Join(",", _highlight);
        if (stateKey != _stateKey)
        {
            _stateKey = stateKey;
            foreach (var node in _nodes.Values)
                node.UpdateState();
            _canvas.QueueRedraw();
        }

        foreach (var node in _nodes.Values)
            node.UpdateProgress();

        RefreshDetails(focus);
        RefreshQueue();
        ShareRoom();

        if (!Mathf.IsEqualApprox(_scroll.Size.X, _placedFor))
            PlaceNodes(); // the window was laid out or resized

        if (_scrollTo >= 0 && _nodes.TryGetValue(_scrollTo, out var target) && _scroll.Size.X > 0)
        {
            _scrollTo = -1;
            // Only as far as needed to bring it into view (the tab's roots stay in sight where they can).
            var pad = Margin;
            if (target.Position.X + NodeWidth + pad > _scroll.ScrollHorizontal + _scroll.Size.X)
                _scroll.ScrollHorizontal = (int)(target.Position.X + NodeWidth + pad - _scroll.Size.X);
            if (target.Position.X - pad < _scroll.ScrollHorizontal)
                _scroll.ScrollHorizontal = Mathf.Max(0, (int)(target.Position.X - pad));
            if (target.Position.Y + NodeHeight + pad > _scroll.ScrollVertical + _scroll.Size.Y)
                _scroll.ScrollVertical = (int)(target.Position.Y + NodeHeight + pad - _scroll.Size.Y);
            if (target.Position.Y - pad < _scroll.ScrollVertical)
                _scroll.ScrollVertical = Mathf.Max(0, (int)(target.Position.Y - pad));
        }
    }

    private void RebuildTree()
    {
        foreach (var node in _nodes.Values)
        {
            _canvas.RemoveChild(node);
            node.QueueFree();
        }

        _nodes.Clear();
        _edges.Clear();
        _crossTab.Clear();
        var inTab = _topics.Where(t => t.Group == Group).OrderBy(t => t.Id).ToList();
        var places = ResearchTreeLayout.Arrange(inTab.Select(t => new ResearchTreeLayout.Topic(t.Id, t.Def.Requires)).ToList());
        var ids = inTab.Select(t => t.Id).ToHashSet();
        foreach (var topic in inTab)
        {
            var node = new ResearchTreeNode { Dialog = this, Topic = topic };
            node.Hovered += hovered =>
            {
                _hover = hovered ? topic.Id : _hover == topic.Id ? -1 : _hover;
                if (hovered)
                    _pointed = topic.Id;
            };
            node.Clicked += () =>
            {
                _focus = topic.Id;
                Hud.ResearchClick(topic.Id);
            };
            node.Cancelled += () =>
            {
                _focus = topic.Id;
                Hud.CancelResearchTopic(topic.Id);
            };
            _nodes[topic.Id] = node;
            _canvas.AddChild(node);
            foreach (var required in topic.Def.Requires)
            {
                if (ids.Contains(required) && required != topic.Id)
                    _edges.Add((required, topic.Id));
                else if (required != topic.Id)
                    _crossTab.Add(topic.Id);
            }
        }

        _places = places;
        PlaceNodes();
        _stateKey = "";
    }

    private Dictionary<int, ResearchTreeLayout.Place> _places = new();

    /// <summary>The topics' width from the tree's width (so a tab of few columns uses the room), then their places.</summary>
    private void PlaceNodes()
    {
        var columns = Math.Max(ResearchTreeLayout.ColumnCount(_places), 1);
        var rows = ResearchTreeLayout.RowCount(_places);
        var room = _scroll.Size.X - Margin * 2 - (columns - 1) * ColumnGap - HudStyle.Pxf(10);
        NodeWidth = Mathf.Floor(Mathf.Clamp(room / columns, HudStyle.Pxf(186), HudStyle.Pxf(270)));
        foreach (var (id, node) in _nodes)
        {
            var place = _places[id];
            node.Position = new Vector2(Margin + place.Column * (NodeWidth + ColumnGap), Margin + place.Row * (NodeHeight + RowGap));
            node.CustomMinimumSize = new Vector2(NodeWidth, NodeHeight);
            node.Size = new Vector2(NodeWidth, NodeHeight);
        }

        _canvas.CustomMinimumSize = new Vector2(Margin * 2 + columns * NodeWidth + (columns - 1) * ColumnGap,
            Margin * 2 + rows * NodeHeight + Math.Max(rows - 1, 0) * RowGap);
        _placedFor = _scroll.Size.X;
        _canvas.QueueRedraw();
    }

    private float _placedFor;

    internal IReadOnlyDictionary<int, ResearchTreeNode> Nodes => _nodes;
    internal IReadOnlyList<(int From, int To)> Edges => _edges;
    internal bool HasCrossTabPrerequisite(int id) => _crossTab.Contains(id);

    // ------------------------------------------------------------------ side panel: the topic

    private void RefreshDetails(int focus)
    {
        if (focus < 0 || !_byId.ContainsKey(focus))
            focus = State.Current >= 0 && _byId.ContainsKey(State.Current) ? State.Current : -1;
        if (DetailsTopic != focus)
        {
            DetailsTopic = focus;
            _detailsScroll.ScrollVertical = 0;
        }

        IReadOnlyList<int>? chainNow = null;
        var stateNow = focus >= 0 ? StateOf(focus, out chainNow) : ResearchTopicState.Blocked;
        // What the status line shows of a topic waiting for credits (see StatusText): that it waits and the rest it owes.
        var owed = focus >= 0 && focus == State.Current && State.WaitingForCredits && State.EntryOf(focus) is { } entry ? entry.Price - entry.Paid : -1;
        var key = $"{focus}:{stateNow}:{NumberOf(focus)}:{Centres}:{owed}:{(chainNow == null ? "" : string.Join(",", chainNow))}:{UiText.Language}";
        if (key != _detailsKey)
        {
            _detailsKey = key;
            BuildDetails(focus);
        }

        foreach (var update in _detailUpdaters)
            update();
    }

    private void BuildDetails(int id)
    {
        _detailUpdaters.Clear();
        foreach (var child in _details.GetChildren())
        {
            _details.RemoveChild(child);
            child.QueueFree();
        }

        if (id < 0 || !_byId.TryGetValue(id, out var topic))
        {
            var empty = HudStyle.Label(UiText.L("Maus über ein Thema bewegen"), 13, HudStyle.TextFaint);
            empty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _details.AddChild(empty);
            return;
        }

        var world = Hud.World;
        var state = StateOf(id, out var chain);

        var head = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        head.AddThemeConstantOverride("separation", HudStyle.Px(10));
        var frame = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = HudStyle.Px(72, 72) };
        frame.AddThemeStyleboxOverride("panel", HudStyle.Inset(0));
        if (topic.Mesh != null)
        {
            frame.AddChild(new TextureRect
            {
                Texture = Hud.Portraits.Get(topic.Mesh, Hud.Player),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = MouseFilterEnum.Ignore,
            });
        }

        head.AddChild(frame);
        var titles = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        titles.AddThemeConstantOverride("separation", HudStyle.Px(2));
        var name = HudStyle.Label(topic.Name, 17, HudStyle.Text, HudStyle.Bold);
        name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        name.CustomMinimumSize = new Vector2(HudStyle.Px(200), 0);
        titles.AddChild(name);
        titles.AddChild(HudStyle.Label(HudCatalog.GroupTitle(topic.Group), 12, HudStyle.TextDim));
        var status = HudStyle.Label(StatusText(id, state, chain), 13, ResearchTreeNode.Accent(state), HudStyle.Medium);
        status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        status.CustomMinimumSize = new Vector2(HudStyle.Px(200), 0);
        titles.AddChild(status);
        head.AddChild(titles);
        _details.AddChild(head);

        var ticks = world.ResearchTicksWith(topic.Def, Centres);
        _details.AddChild(HudStyle.Label(Printf(Menu.MenuText.T("translateResearchesCost", "Kosten: %d", raw: true), world.ResearchCost(topic.Def), formatThousands: true) + " CR",
            13, HudStyle.Credits, HudStyle.Medium));
        _details.AddChild(HudStyle.Label(Printf(Menu.MenuText.T("translateResearchesTimeMinSec", "Zeit: %d:%02d", raw: true), Seconds(ticks) / 60, Seconds(ticks) % 60),
            13, HudStyle.Text, HudStyle.Medium));

        if (State.IsStarted(id))
        {
            var bar = new HudBar { CustomMinimumSize = new Vector2(0, HudStyle.Px(14)), FillColor = HudStyle.Accent, MouseFilter = MouseFilterEnum.Ignore };
            _details.AddChild(bar);
            _detailUpdaters.Add(() =>
            {
                var fraction = (float)State.DoneOf(id);
                bar.Value = Mathf.Clamp(fraction, 0, 1);
                bar.Caption = UiText.F("{0} %", Mathf.RoundToInt(fraction * 100));
            });
        }

        // Prerequisites with their state.
        var requires = topic.Def.Requires.Where(r => r != id).ToList();
        if (requires.Count > 0)
        {
            _details.AddChild(HudStyle.Label(UiText.L("Voraussetzungen"), 13, HudStyle.TextDim, HudStyle.Bold));
            foreach (var r in requires)
            {
                var done = State.Has(r);
                var queued = State.IsQueued(r);
                var label = HudStyle.Label((done ? "✓ " : queued ? "… " : "✗ ") + TopicName(r), 13, done ? HudStyle.Good : queued ? HudStyle.Accent : HudStyle.Bad);
                label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                label.CustomMinimumSize = new Vector2(HudStyle.Px(200), 0);
                _details.AddChild(label);
            }
        }

        // The chain a click queues, with the original's totals.
        if (chain is { Count: > 1 })
        {
            _details.AddChild(HudStyle.Label(UiText.P("Ein Klick reiht {0} Thema ein:", "Ein Klick reiht {0} Themen ein:", chain.Count), 13, HudStyle.TextDim, HudStyle.Bold));
            for (var i = 0; i < chain.Count && i < 8; i++)
            {
                var item = HudStyle.Label($"{i + 1}. {TopicName(chain[i])}", 13, chain[i] == id ? HudStyle.Text : HudStyle.TextDim);
                item.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                item.CustomMinimumSize = new Vector2(HudStyle.Px(200), 0);
                _details.AddChild(item);
            }

            if (chain.Count > 8)
                _details.AddChild(HudStyle.Label("…", 13, HudStyle.TextDim));
            var (cost, total) = world.ResearchChainTotals(Hud.Player, chain);
            _details.AddChild(HudStyle.Label(Printf(Menu.MenuText.T("translateResearchTreeCostFormat", "Gesamtkosten: %d", raw: true), cost, formatThousands: true) + " CR",
                14, HudStyle.Credits, HudStyle.Bold));
            _details.AddChild(HudStyle.Label(TotalTimeText(total), 14, HudStyle.Text, HudStyle.Bold));
        }

        var hint = state switch
        {
            ResearchTopicState.Available => Menu.MenuText.T("translateResearchTipResearch", "Linksklick: FORSCHEN", raw: true),
            ResearchTopicState.Chain => UiText.L("Linksklick: mit den fehlenden Voraussetzungen erforschen"),
            ResearchTopicState.Researching or ResearchTopicState.Queued => Menu.MenuText.T("translateResearchTipPauseCancel", "Linksklick: PAUSE\nRechtsklick: ABBRUCH", raw: true),
            ResearchTopicState.Paused => Menu.MenuText.T("translateResearchTipResumeCancel", "Linksklick: FORTFAHREN\nRechtsklick: ABBRUCH", raw: true),
            _ => "",
        };
        if (hint.Length > 0)
        {
            var hintLabel = HudStyle.Label(hint.Replace("\r", ""), 12, HudStyle.TextFaint);
            hintLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            hintLabel.CustomMinimumSize = new Vector2(HudStyle.Px(200), 0);
            _details.AddChild(hintLabel);
        }
    }

    private string StatusText(int id, ResearchTopicState state, IReadOnlyList<int>? chain)
    {
        var world = Hud.World;
        switch (state)
        {
            case ResearchTopicState.Done:
                return UiText.L("Erforscht");
            case ResearchTopicState.Researching:
            {
                var text = Menu.MenuText.T("translateResearchStatusResearching", "Status: Forschung");
                if (State.WaitingForCredits && State.Current == id && State.EntryOf(id) is { } entry)
                    text += " · " + UiText.F("Warte auf Credits ({0} CR)", HudStyle.Number(entry.Price - entry.Paid));
                else if (Centres == 0)
                    text += " · " + UiText.L("kein Forschungszentrum");
                return text;
            }
            case ResearchTopicState.Queued:
                return Menu.MenuText.T("translateResearchStatusWaiting", "Status: warte") + " · " + UiText.F("Platz {0}", NumberOf(id));
            case ResearchTopicState.Paused:
                return Menu.MenuText.T("translateResearchStatusPaused", "Status: Pause");
            case ResearchTopicState.Available:
                return UiText.L("Verfügbar");
            case ResearchTopicState.Chain:
                return UiText.F("Fehlende Voraussetzungen: {0}", (chain?.Count ?? 1) - 1);
            default:
                return UiText.L("In diesem Spiel nicht erforschbar");
        }
    }

    private string TopicName(int id) =>
        _byId.TryGetValue(id, out var topic) ? topic.Name :
        Hud.World.ResearchCatalog.TryGetValue(id, out var def) ? HudCatalog.ResearchName(def.Name) : $"#{id}";

    private static int Seconds(int ticks) => Mathf.CeilToInt(ticks / (float)SimWorld.TicksPerSecond);

    /// <summary>The original's "Gesamtzeit" formats: minutes and seconds, whole minutes, or seconds only.</summary>
    public static string TotalTimeText(int ticks)
    {
        var seconds = Seconds(ticks);
        if (seconds < 60)
            return Printf(Menu.MenuText.T("translateResearchTreeTimeFormatSec", "Gesamtzeit: %ds", raw: true), seconds);
        if (seconds % 60 == 0)
            return Printf(Menu.MenuText.T("translateResearchTreeTimeFormatMin", "Gesamtzeit: %dmin", raw: true), seconds / 60);
        return Printf(Menu.MenuText.T("translateResearchTreeTimeFormatMinSec", "Gesamtzeit: %dmin %02d", raw: true), seconds / 60, seconds % 60);
    }

    /// <summary>The integer printf subset of the language file (%d, %02d, %%); <paramref name="formatThousands"/> groups the first value.</summary>
    public static string Printf(string format, int first, int second = 0, bool formatThousands = false)
    {
        var values = new[] { first, second };
        var sb = new System.Text.StringBuilder();
        var next = 0;
        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] != '%' || i + 1 >= format.Length)
            {
                sb.Append(format[i]);
                continue;
            }

            if (format[i + 1] == '%')
            {
                sb.Append('%');
                i++;
                continue;
            }

            var j = i + 1;
            var zero = format[j] == '0';
            var width = 0;
            while (j < format.Length && char.IsDigit(format[j]))
                width = width * 10 + (format[j++] - '0');
            if (j < format.Length && format[j] == 'd')
            {
                var value = next < values.Length ? values[next] : 0;
                var text = next == 0 && formatThousands ? UiText.Number(value) : value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                next++;
                sb.Append(zero ? text.PadLeft(width, '0') : text.PadLeft(width));
                i = j;
            }
            else
            {
                sb.Append(format[i]);
            }
        }

        return sb.ToString().Trim();
    }

    // ------------------------------------------------------------------ side panel: the queue

    private void RefreshQueue()
    {
        var key = string.Join(",", State.Queue.Select(id => $"{id}{(State.IsPaused(id) ? "p" : "")}{(id == State.Current ? "c" : "")}")) + ":" + UiText.Language;
        if (key != _queueKey)
        {
            _queueKey = key;
            BuildQueue();
        }

        foreach (var update in _queueUpdaters)
            update();
    }

    private void BuildQueue()
    {
        _queueUpdaters.Clear();
        foreach (var child in _queue.GetChildren())
        {
            _queue.RemoveChild(child);
            child.QueueFree();
        }

        _queueTitle.Text = UiText.F("Warteschlange ({0})", State.Queue.Count);
        if (State.Queue.Count == 0)
        {
            _queue.AddChild(HudStyle.Label(UiText.L("Nichts eingereiht"), 13, HudStyle.TextFaint));
            return;
        }

        var world = Hud.World;
        foreach (var id in State.Queue)
        {
            var topicId = id;
            var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            row.AddThemeConstantOverride("separation", HudStyle.Px(4));
            var paused = State.IsPaused(id);
            var current = id == State.Current;
            var button = new Button
            {
                Text = $"{(paused ? "‖" : NumberOf(id).ToString())}  {TopicName(id)}",
                Alignment = HorizontalAlignment.Left,
                FocusMode = FocusModeEnum.None,
                Flat = true,
                ClipText = true,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(HudStyle.Px(120), HudStyle.Px(24)),
                TooltipText = UiText.L("Klick: im Baum zeigen · Rechtsklick: abbrechen"),
            };
            button.AddThemeFontSizeOverride("font_size", HudStyle.Px(13));
            button.AddThemeColorOverride("font_color", paused ? ResearchTreeNode.PausedColor : current ? HudStyle.Accent.Lightened(0.35f) : HudStyle.Text);
            button.Pressed += () =>
            {
                Reveal(topicId);
                Hud.PlayClick();
            };
            button.GuiInput += e =>
            {
                if (e is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true })
                {
                    Hud.CancelResearchTopic(topicId);
                    button.AcceptEvent();
                }
            };
            row.AddChild(button);

            var status = HudStyle.Label("", 12, paused ? ResearchTreeNode.PausedColor : HudStyle.TextDim, HudStyle.Medium);
            status.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            row.AddChild(status);
            _queueUpdaters.Add(() =>
            {
                if (paused)
                    status.Text = UiText.L("Angehalten");
                else if (State.IsStarted(topicId))
                    status.Text = UiText.F("{0} %", Mathf.RoundToInt((float)State.DoneOf(topicId) * 100));
                else
                    status.Text = "";
            });

            var cancel = new Button
            {
                Text = "✕",
                FocusMode = FocusModeEnum.None,
                CustomMinimumSize = HudStyle.Px(24, 22),
                TooltipText = UiText.L("Abbrechen (mit allem, was darauf aufbaut)"),
            };
            cancel.AddThemeFontSizeOverride("font_size", HudStyle.Px(11));
            cancel.Pressed += () => Hud.CancelResearchTopic(topicId);
            row.AddChild(cancel);
            _queue.AddChild(row);
        }
    }
}

/// <summary>The lines of the research tree behind its topics (prerequisite → topic).</summary>
public partial class ResearchTreeCanvas : Control
{
    public ResearchTreeDialog Dialog { get; set; } = null!;

    public override void _Draw()
    {
        var nodes = Dialog.Nodes;
        var width = Mathf.Max(HudStyle.Pxf(1.6f), 1);
        foreach (var (from, to) in Dialog.Edges)
        {
            if (!nodes.TryGetValue(from, out var a) || !nodes.TryGetValue(to, out var b))
                continue;
            var lit = Dialog.IsHighlighted(to) && (Dialog.IsHighlighted(from) || Dialog.State.Has(from) || Dialog.State.IsQueued(from));
            var color = lit ? HudStyle.Accent : Dialog.State.Has(from) ? HudStyle.Good with { A = 0.45f } : HudStyle.Line with { A = 0.8f };
            Vector2 start, end;
            Vector2[] points;
            if (b.Position.X > a.Position.X + a.Size.X / 2)
            {
                // Left to right: out of the prerequisite's right side, into the topic's left side.
                start = a.Position + new Vector2(a.Size.X, a.Size.Y / 2);
                end = b.Position + new Vector2(0, b.Size.Y / 2);
                var middle = start.X + Dialog.ColumnGap / 2;
                points = [start, new Vector2(middle, start.Y), new Vector2(middle, end.Y), end];
            }
            else
            {
                // A second prerequisite in the same column (one LC topic has two): up or down between the two.
                var up = b.Position.Y < a.Position.Y;
                start = a.Position + new Vector2(a.Size.X * 0.7f, up ? 0 : a.Size.Y);
                end = b.Position + new Vector2(b.Size.X * 0.7f, up ? b.Size.Y : 0);
                points = [start, end];
            }

            DrawPolyline(points, color, lit ? width * 1.6f : width, true);
            DrawCircle(end, width * 1.6f, color);
        }

        // A prerequisite on another tab: a short dashed stub into the topic.
        foreach (var (id, node) in nodes)
        {
            if (!Dialog.HasCrossTabPrerequisite(id))
                continue;
            var end = node.Position + new Vector2(0, node.Size.Y / 2);
            var lit = Dialog.IsHighlighted(id);
            DrawDashedLine(end - new Vector2(Dialog.ColumnGap * 0.6f, 0), end, lit ? HudStyle.Accent : HudStyle.TextFaint, width, HudStyle.Pxf(4), true);
        }
    }
}

/// <summary>One topic of the research tree: portrait, name, price and time, its state, queue number and progress.</summary>
public partial class ResearchTreeNode : Button
{
    public ResearchTreeDialog Dialog { get; set; } = null!;
    public ResearchTopic Topic { get; set; } = null!;

    public event Action<bool>? Hovered;
    public event Action? Clicked;
    public event Action? Cancelled;

    private ResearchTopicState _state;
    private int _number, _chainLength;
    private bool _lit;
    private float _progress = -1;

    public override void _Ready()
    {
        Flat = true;
        FocusMode = FocusModeEnum.None;
        // Pass: the mouse wheel scrolls the tree over the topics too.
        MouseFilter = MouseFilterEnum.Pass;
        ClipContents = true;
        TooltipText = "";
        Pressed += () => Clicked?.Invoke();
        MouseEntered += () =>
        {
            Hovered?.Invoke(true);
            QueueRedraw();
        };
        MouseExited += () =>
        {
            Hovered?.Invoke(false);
            QueueRedraw();
        };
        UpdateState();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true })
        {
            Cancelled?.Invoke();
            AcceptEvent();
        }
    }

    /// <summary>Reads the topic's state from the dialog (after the queue or the chain under the mouse changed).</summary>
    public void UpdateState()
    {
        if (Dialog == null || Topic == null)
            return;
        _state = Dialog.StateOf(Topic.Id, out var chain);
        _number = Dialog.NumberOf(Topic.Id);
        _chainLength = chain?.Count ?? 0;
        _lit = Dialog.IsHighlighted(Topic.Id) && Dialog.Hovered != Topic.Id;
        QueueRedraw();
    }

    /// <summary>Progress of a paid topic (every frame; redraws only when it changed visibly).</summary>
    public void UpdateProgress()
    {
        var state = Dialog.State;
        var progress = state.IsStarted(Topic.Id) ? (float)state.DoneOf(Topic.Id) : -1;
        if (Mathf.Abs(progress - _progress) < 0.002f)
            return;
        _progress = progress;
        QueueRedraw();
    }

    /// <summary>Paused topics: a pale yellow, apart from every faction's accent (ED's is orange).</summary>
    public static readonly Color PausedColor = new(1f, 0.9f, 0.45f);

    public static Color Fill(ResearchTopicState state) => state switch
    {
        ResearchTopicState.Done => new Color(0.075f, 0.095f, 0.085f, 0.93f),
        ResearchTopicState.Researching => HudStyle.Accent.Darkened(0.62f) with { A = 0.95f },
        ResearchTopicState.Queued or ResearchTopicState.Paused => new Color(0.1f, 0.12f, 0.14f, 0.95f),
        ResearchTopicState.Available => new Color(0.12f, 0.145f, 0.165f, 0.97f),
        ResearchTopicState.Chain => new Color(0.065f, 0.075f, 0.085f, 0.92f),
        _ => new Color(0.04f, 0.045f, 0.05f, 0.85f),
    };

    public static Color Border(ResearchTopicState state) => state switch
    {
        ResearchTopicState.Done => HudStyle.Good with { A = 0.32f },
        ResearchTopicState.Researching => HudStyle.Accent.Lightened(0.3f),
        ResearchTopicState.Queued => HudStyle.Accent with { A = 0.7f },
        ResearchTopicState.Paused => PausedColor with { A = 0.85f },
        ResearchTopicState.Available => new Color(0.55f, 0.63f, 0.68f, 0.8f),
        ResearchTopicState.Chain => HudStyle.Line with { A = 0.6f },
        _ => new Color(0.22f, 0.24f, 0.26f, 0.5f),
    };

    /// <summary>Text colour of a state's status line.</summary>
    public static Color Accent(ResearchTopicState state) => state switch
    {
        ResearchTopicState.Done => HudStyle.Good,
        ResearchTopicState.Researching or ResearchTopicState.Queued => HudStyle.Accent.Lightened(0.3f),
        ResearchTopicState.Paused => PausedColor,
        ResearchTopicState.Available => HudStyle.Text,
        ResearchTopicState.Chain => HudStyle.TextDim,
        _ => HudStyle.Bad,
    };

    public override void _Draw()
    {
        var size = Size;
        var hover = IsHovered();
        var rect = new Rect2(Vector2.Zero, size);
        var border = hover ? Colors.White with { A = 0.85f } : _lit ? HudStyle.Accent : Border(_state);
        var borderWidth = _state == ResearchTopicState.Researching || hover || _lit ? 2 : 1;
        var fill = Fill(_state);
        if (hover)
            fill = fill.Lightened(0.08f);
        DrawStyleBox(HudStyle.Box(fill, border, borderWidth, 4, 0), rect);

        var pad = HudStyle.Pxf(4);
        var side = size.Y - pad * 2;
        var icon = new Rect2(pad, pad, side, side);
        var dim = _state is ResearchTopicState.Chain or ResearchTopicState.Blocked;
        var tint = _state == ResearchTopicState.Blocked ? new Color(0.45f, 0.47f, 0.5f, 0.6f) : dim ? new Color(0.7f, 0.72f, 0.75f, 0.85f) : Colors.White;
        DrawRect(icon, new Color(0, 0, 0, 0.35f));
        var portrait = Topic.Mesh != null ? Dialog.Hud.Portraits.Get(Topic.Mesh, Dialog.Hud.Player) : null;
        if (portrait != null && portrait.GetWidth() > 1)
            DrawTextureRect(portrait, icon, false, tint);
        else
            HudIcons.Draw(this, "research", icon.Grow(-side * 0.18f), dim ? HudStyle.TextDim : HudStyle.Text);

        // Badge (top right): queue number, pause, tick, lock or the chain's length.
        var (badge, badgeColor) = _state switch
        {
            ResearchTopicState.Done => ("✓", HudStyle.Good),
            ResearchTopicState.Researching or ResearchTopicState.Queued when _number > 0 => (_number.ToString(), HudStyle.Accent.Lightened(0.35f)),
            ResearchTopicState.Paused => ("‖", PausedColor),
            ResearchTopicState.Chain => ($"+{_chainLength - 1}", HudStyle.TextDim),
            _ => ("", HudStyle.Text),
        };

        var textX = icon.End.X + pad * 1.5f;
        var right = size.X - pad * 1.5f;
        var badgeFont = HudStyle.Bold;
        var badgeSize = HudStyle.Px(12);
        if (badge.Length > 0)
        {
            var width = badgeFont.GetStringSize(badge, HorizontalAlignment.Left, -1, badgeSize).X + HudStyle.Pxf(8);
            var box = new Rect2(size.X - pad - width, pad, width, HudStyle.Pxf(16));
            DrawRect(box, new Color(0, 0, 0, 0.5f));
            DrawString(badgeFont, new Vector2(box.Position.X + HudStyle.Pxf(4), box.Position.Y + (box.Size.Y + badgeFont.GetAscent(badgeSize) - badgeFont.GetDescent(badgeSize)) / 2),
                badge, HorizontalAlignment.Left, -1, badgeSize, badgeColor);
            right = box.Position.X - pad;
        }
        else if (_state == ResearchTopicState.Blocked)
        {
            var s = HudStyle.Pxf(12);
            HudIcons.Draw(this, "lock", new Rect2(size.X - pad - s, pad + HudStyle.Pxf(2), s, s), HudStyle.TextDim);
            right = size.X - pad * 2 - s;
        }

        // Name and second line (price and time with the centres there are).
        var nameSize = HudStyle.Px(13);
        var nameColor = _state switch
        {
            ResearchTopicState.Blocked => HudStyle.TextFaint,
            ResearchTopicState.Chain or ResearchTopicState.Done => HudStyle.TextDim,
            _ => HudStyle.Text,
        };
        var font = HudStyle.Medium;
        DrawString(font, new Vector2(textX, pad + font.GetAscent(nameSize) + HudStyle.Pxf(1)), Fit(Topic.Name, font, nameSize, right - textX), HorizontalAlignment.Left, -1,
            nameSize, nameColor);

        var world = Dialog.Hud.World;
        var small = HudStyle.Px(11.5f);
        var regular = HudStyle.Regular;
        var baseline = size.Y - pad - regular.GetDescent(small) - (_progress >= 0 ? HudStyle.Pxf(4) : HudStyle.Pxf(1));
        var cost = $"{HudStyle.Number(world.ResearchCost(Topic.Def))} CR";
        var costColor = _state == ResearchTopicState.Done ? HudStyle.TextFaint : dim ? HudStyle.Credits with { A = 0.6f } : HudStyle.Credits;
        DrawString(regular, new Vector2(textX, baseline), cost, HorizontalAlignment.Left, -1, small, costColor);
        var costWidth = regular.GetStringSize(cost, HorizontalAlignment.Left, -1, small).X;
        var time = HudStyle.Duration(world.ResearchTicksWith(Topic.Def, Dialog.Centres));
        DrawString(regular, new Vector2(textX + costWidth + HudStyle.Pxf(8), baseline), time, HorizontalAlignment.Left, -1, small,
            _state == ResearchTopicState.Done ? HudStyle.TextFaint : HudStyle.TextDim);

        if (_progress >= 0 && _state != ResearchTopicState.Done)
        {
            var bar = new Rect2(textX, size.Y - pad - HudStyle.Pxf(3), size.X - textX - pad * 1.5f, HudStyle.Pxf(3));
            DrawRect(bar, new Color(0, 0, 0, 0.55f));
            DrawRect(new Rect2(bar.Position, new Vector2(bar.Size.X * _progress, bar.Size.Y)), _state == ResearchTopicState.Paused ? PausedColor : HudStyle.Accent);
        }
    }

    /// <summary>The text cut with "…" to fit <paramref name="width"/>.</summary>
    private static string Fit(string text, Font font, int size, float width)
    {
        if (font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X <= width)
            return text;
        while (text.Length > 2 && font.GetStringSize(text + "…", HorizontalAlignment.Left, -1, size).X > width)
            text = text[..^1];
        return text.TrimEnd() + "…";
    }
}
