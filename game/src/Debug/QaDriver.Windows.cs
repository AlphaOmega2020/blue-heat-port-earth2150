using Earth2150.Campaigns;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.UI.Designer;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "windows" (issue #205; start with <c>--resolution WxH</c> before "--" and <c>--level=_Skirmish8 --player=0
/// --ai=off --no-save --settings-file=FILE</c> after it, FILE with <c>[interface]</c> <c>ui_scale=S</c>; one run per window
/// size and interface size): the construction center, the building upgrade window and the research window with each list
/// open, the selection panel and nothing selected. Each window, when it opens, lies where the real command card, minimap, F1
/// help and lists put it (the right edge and the height), lies whole on the screen and above the lists (where there is no
/// room above them it lies over them), stays where it is when the tab changes, and each of its buttons, scrolled to where
/// needed, is the control under the cursor. Real clicks: a factory in the list, the construction center's key and "add to the
/// list" save that design; "Update" orders a building's change; a topic is queued. One window at a time, also after the HUD
/// is built again. "windows-minimum" (one run) measures the smallest size of the windows' contents at every interface size, in every
/// language, with the designs of each side that lack the most research and the upgrade window with a weapon chosen and
/// under a change. "windows-campaign" (started like "topbar-campaign") opens the construction center and the research
/// window in a mission with the "end mission" button and in the home base beside it, and the production tray of a factory
/// with a full tab beside the command card in the mission (also <c>--no-save</c>). Screenshots: windows_*.
/// </summary>
public partial class QaDriver
{
    private const int WindowRowPoints = 14, WindowColumnPoints = 10;

    /// <summary>The windows' sizes (docs/roadmap/interface.md), in HUD units: written here, not read from GameHud, so that a change of them shows in the run.</summary>
    private const float WindowDesignerWidthUnits = 1300, WindowDesignerHeightUnits = 660, WindowResearchWidthUnits = 1720, WindowResearchMinHeightUnits = 360;

    private async Task WindowsScenario()
    {
        if (!await RequireGame())
            return;
        if (!RunFlags.NoSave)
        {
            Check("started with --no-save (the scenario deletes and saves designs)", false);
            return;
        }

        var size = GetViewport().GetVisibleRect().Size;
        GD.Print($"QA NOTE windows: {size.X:0}x{size.Y:0} at {GameSettings.UiScale * 100:0} %");
        _world.SetMoney(_player, 250000);
        var home = Constructor()?.Position.Cell ?? Home().Cell;
        var factory = SpawnFinishedOf(StructureRole.Factory, home);
        var tower = TowerWithUpgrade(home, _player);
        var squad = SpawnSquad(2, 1);
        Check("a factory, a tower with an upgrade and a squad", factory != null && tower != null && squad.Count == 3, $"{factory?.TypeId}, {tower?.TypeId}, {squad.Count}");
        if (factory == null || tower == null || squad.Count == 0)
            return;
        foreach (var id in HudCatalog.DesignsFor(_world, factory).SelectMany(d => d.Stats.RequiredResearch).Distinct())
            _world.GrantResearch(_player, id);
        foreach (var design in DesignStore.All.ToList())
            DesignStore.Delete(design); // in memory only (--no-save): each design below is a new one

        await WindowSavesDesign(factory);
        await WindowPlaces("the construction center", squad, () => _hud.OpenDesigner(), () => Find<UnitDesigner>(_hud), () => _hud.CloseDesigner());
        _selection.Select([tower.Id]);
        await Frames(3); // the HUD reads the selection once a frame
        await WindowPlaces("the upgrade window", squad, () => _hud.OpenBuildingDialog(), () => _hud.BuildingDialog, () => _hud.CloseBuildingDialog());
        await WindowPlaces("the research window", squad, () => _hud.OpenResearchTree(), () => _hud.ResearchTree, () => _hud.CloseResearchTree());
        await WindowKeepsScroll();
        await WindowOrdersUpgrade(tower);
        await WindowQueuesTopic();
        await OneWindowAtATime(tower);
    }

    /// <summary>The way of issue #205: the buildings list, a click on the factory there, the key, a click on "add to the list".</summary>
    private async Task WindowSavesDesign(Unit factory)
    {
        PressAction(KeyActions.PanelBuildings);
        await Frames(6);
        _hud.Roster?.ShowCategory(HudCatalog.GroupOfStructure(factory.TypeId));
        await Frames(4);
        await ClickControl(_hud.Roster?.TileOf(factory.Id));
        await Frames(4);
        Check("a factory is selected from the buildings list, which stays open", _selection.SelectedIds.SequenceEqual([factory.Id]) && _hud.Roster is { Visible: true }, Ids());
        PressAction(KeyActions.Designer);
        await Frames(6);
        var designer = Find<UnitDesigner>(_hud);
        var save = designer?.SaveButton;
        Check("the key opens the construction center with a design that can be saved", designer is { Visible: true } && save is { Disabled: false } && _hud.Roster is { Visible: true });
        await Shot("list");
        if (designer == null || save == null)
            return;
        var before = DesignStore.All.Count;
        _orders.Clear();
        await ClickControl(save);
        await Frames(2);
        var saved = DesignStore.All.LastOrDefault();
        Check("a click on \"add to the list\" saves that design", before == 0 && DesignStore.All.Count == 1 && saved?.Blueprint == designer.DesignShown && DesignRulesAllow(saved.Blueprint),
            $"{before} → {DesignStore.All.Count}, {saved?.Blueprint}, shown {designer.DesignShown}");
        Check("the click reaches nothing behind the window", _orders.Count == 0 && _selection.SelectedIds.SequenceEqual([factory.Id]) && designer.Visible, $"{OrderNames()}, {Ids()}");
        _hud.CloseDesigner();
        await Frames(4);
        Check("the list is still open after the window", _hud.Roster is { Visible: true } && _hud.ActivePanel == HudPanel.Buildings);
    }

    private static bool DesignRulesAllow(string blueprint) => DesignStore.Rules.IsLegal(blueprint);

    /// <summary>One window with each list, the selection panel and nothing at the bottom.</summary>
    private async Task WindowPlaces(string name, List<int> squad, Action open, Func<Control?> get, Action close)
    {
        var below = new (string Name, Action Show)[]
        {
            ("nothing selected", () => { _hud.ShowPanel(HudPanel.Selected); _selection.Select([]); }),
            ("a squad selected", () => { _hud.ShowPanel(HudPanel.Selected); _selection.Select(squad); }),
            ("the builders", () => _hud.ShowPanel(HudPanel.Build)),
            ("the buildings", () => _hud.ShowPanel(HudPanel.Buildings)),
            ("the units", () => _hud.ShowPanel(HudPanel.Units)),
            ("the platoons", () => _hud.ShowPanel(HudPanel.Platoons)),
        };
        open();
        await Frames(6);
        var window = get();
        Check($"{name} opens", window is { Visible: true });
        if (window == null)
            return;
        if (_hud.Roster is not { } roster)
        {
            Check($"{name}: the HUD has its list", false);
            return;
        }

        var screen = GetViewport().GetVisibleRect();
        var first = window.GetGlobalRect();
        CheckWindowPlace(name, window, screen.Size);
        foreach (var (state, show) in below)
        {
            show();
            await Frames(5);
            var rect = window.GetGlobalRect();
            Check($"{name} lies whole on the screen, below the top bar and stays where it is, {state}", window.IsVisibleInTree() && screen.Encloses(rect) && rect.Position.Y >= HudStyle.TopEdge && rect.IsEqualApprox(first),
                $"{rect}, before {first}, screen {screen.Size}");
            var bottom = new Control?[] { roster, _hud.PanelTabs, Find<HudSelectionPanel>(_hud) }.OfType<Control>().Where(c => c.IsVisibleInTree()).ToList();
            var lists = state.StartsWith("the ", StringComparison.Ordinal);
            if (GameSettings.UiScale < 1.5f)
            {
                Check($"{name} ends above whatever stands at the bottom, {state}", bottom.Count > 0 && bottom.Contains(roster) == lists && bottom.All(c => c.GetGlobalRect().Position.Y >= rect.End.Y),
                    $"window ends {rect.End.Y}, {string.Join(", ", bottom.Select(c => $"{c.Name} {c.GetGlobalRect().Position.Y}"))}");
            }
            else
            {
                Check($"behind {name} the list stays open, {state}", bottom.Count > 0 && bottom.Contains(roster) == lists);
            }

            await CheckNothingOver($"{name}, {state}", window);
        }

        await CheckButtonsReached(name, window);
        await Shot($"{window.Name}");
        close();
        await Frames(4);
        Check($"{name} closes, the last list is still open", !window.Visible && _hud.Roster is { Visible: true } && _hud.ActivePanel == HudPanel.Platoons);
    }

    /// <summary>
    /// Right after a window opens, its place against the real parts it refers to (the command card, the minimap, the top bar's
    /// F1 help, the lists), not against <see cref="HudWindowLayout"/>. Across: centred between the margin and the card's edge where
    /// its full width fits left of the card, else the minimap's edge where its smallest width fits there, else the screen's edge.
    /// Down: centred between the top (the research window: below the F1 help) and the lists' top, or at the top and as tall as its
    /// smallest height where there is no room. Only at opening: the edge is kept while the card grows with the selection.
    /// </summary>
    private void CheckWindowPlace(string name, Control window, Vector2 screen)
    {
        var card = Find<HudCommandCard>(_hud);
        var minimap = _hud.GetParent()?.GetNodeOrNull<Control>("Minimap");
        var bar = ShownTopBar;
        var roster = _hud.Roster;
        if (card == null || minimap is not { Visible: true } || bar == null || roster == null)
        {
            Check($"{name}: the parts its place refers to are found", false, $"card {card != null}, minimap {minimap?.Visible}, top bar {bar != null}, lists {roster != null}");
            return;
        }

        var (margin, gap) = (HudWindowLayout.Margin, HudStyle.Pxf(10));
        var needed = window.GetCombinedMinimumSize(); // the upgrade window is always whole
        var (full, smallest) = window switch
        {
            UnitDesigner => (new Vector2(HudStyle.Pxf(WindowDesignerWidthUnits), HudStyle.Pxf(WindowDesignerHeightUnits)),
                new Vector2(HudStyle.Pxf(HudWindowLayout.MinWidthUnits), HudStyle.Pxf(HudWindowLayout.MinHeightUnits))),
            ResearchTreeDialog => (new Vector2(HudStyle.Pxf(WindowResearchWidthUnits), screen.Y),
                new Vector2(HudStyle.Pxf(HudWindowLayout.MinWidthUnits), HudStyle.Pxf(WindowResearchMinHeightUnits))),
            _ => (needed, needed),
        };
        var rect = window.GetGlobalRect();

        var (cardEdge, minimapEdge, screenEdge) = (card.GetGlobalRect().Position.X - gap, minimap.GetGlobalRect().Position.X - gap, screen.X - margin);
        var (which, edge) = full.X <= cardEdge - margin ? ("card", cardEdge) : smallest.X <= minimapEdge - margin ? ("minimap", minimapEdge) : ("screen", screenEdge);
        var width = MathF.Min(full.X, MathF.Max(edge - margin, 0));
        var across = $"{rect.Position.X}..{rect.End.X} ({rect.Size.X} of {width}), margin {margin}, {which} case, edge {edge} (card {cardEdge}, minimap {minimapEdge}, screen {screenEdge}), wants {full.X}, at least {smallest.X}";
        // The window is centred between the margin and the edge within a pixel (its place is floored): a too small edge moves it left.
        Check($"{name} lies between the margin and the {which} edge, centred and as wide as fits, when it opens",
            rect.Position.X >= margin - 0.5f && rect.End.X <= edge + 0.5f && MathF.Abs(rect.GetCenter().X - (margin + edge) / 2) <= 1.01f && MathF.Abs(rect.Size.X - width) <= 1, across);
        // The standard runs hit the cases they are meant to: the rule of each case is compared in at least one run.
        var wanted = ((screen.X, screen.Y), GameSettings.UiScale, window) switch
        {
            ((1920f, 1080f), 1f, UnitDesigner) => "card",
            ((1440f, 1080f), 1.5f, UnitDesigner or ResearchTreeDialog) => "screen",
            _ => null,
        };
        if (wanted != null)
            Check($"{name} is in the {wanted} case in this run", which == wanted, across);

        var research = window is ResearchTreeDialog;
        // The research window begins below the F1 help (and the compass: at least 100), the others below the top bar's line.
        var top = MathF.Ceiling(MathF.Max(HudStyle.TopEdge, research ? MathF.Max(100, bar.HelpBottom + 15) : 0));
        var lists = MathF.Floor(roster.GetGlobalRect().Position.Y - gap);
        var fits = lists - top >= smallest.Y;
        var height = fits ? MathF.Min(full.Y, lists - top) : MathF.Max(MathF.Min(smallest.Y, screen.Y - margin - top), 0);
        var down = $"{rect.Position.Y}..{rect.End.Y} ({rect.Size.Y} of {height}), top {top}{(research ? $" (F1 help ends {bar.HelpBottom})" : "")}, lists {lists}, {(fits ? "fits" : "no room")} for {smallest.Y}";
        Check($"{name} lies {(fits ? "centred" : "at the top, as tall as its smallest,")} between {(research ? "the F1 help" : "the top bar")} and the lists, when it opens",
            rect.Position.Y >= top - 0.5f && MathF.Abs(rect.Size.Y - height) <= 1 &&
            (fits ? rect.End.Y <= lists + 0.5f && MathF.Abs(rect.GetCenter().Y - (top + lists) / 2) <= 1.01f : MathF.Abs(rect.Position.Y - top) <= 0.5f), down);
    }

    /// <summary>A grid of points over the window: the control under the cursor is the window's own at each of them.</summary>
    private async Task CheckNothingOver(string name, Control window)
    {
        await Frames(1);
        var rect = window.GetGlobalRect();
        var others = new List<string>();
        for (var row = 0; row <= WindowRowPoints; row++)
        {
            for (var column = 0; column <= WindowColumnPoints; column++)
            {
                var point = rect.Position + new Vector2(3, 3) + (rect.Size - new Vector2(6, 6)) * new Vector2(column / (float)WindowColumnPoints, row / (float)WindowRowPoints);
                if (UnderCursor(point) is var hit && (hit == null || hit != window && !window.IsAncestorOf(hit)))
                    others.Add($"{point.Round()} {hit?.Name.ToString() ?? "nothing"}");
            }
        }

        Check($"nothing lies over {name}", others.Count == 0, $"{others.Count}: {string.Join(", ", others.Take(4))}");
    }

    private Control? UnderCursor(Vector2 point)
    {
        Motion(point);
        return GetViewport().GuiGetHoveredControl();
    }

    /// <summary>Every button of the window (and the name's field): scrolled into view as a player would, it is the control under the cursor.</summary>
    private async Task CheckButtonsReached(string name, Control window)
    {
        // Topics are many and lie on their own canvas: the research window's own click is checked by WindowQueuesTopic.
        var controls = Collect<Control>(window).Where(c => c is BaseButton and not ResearchTreeNode or LineEdit && c.IsVisibleInTree()).ToList();
        var missed = new List<string>();
        foreach (var control in controls)
        {
            for (var parent = control.GetParent(); parent != null && parent != window; parent = parent.GetParent())
            {
                if (parent is ScrollContainer scroll)
                    scroll.EnsureControlVisible(control);
            }

            await Frames(1);
            var at = control.GetGlobalRect().GetCenter();
            if (UnderCursor(at) is var hit && hit != control)
                missed.Add($"{control.GetType().Name} \"{(control as Button)?.Text}\" {at.Round()}: {hit?.Name.ToString() ?? "nothing"}");
        }

        Check($"every button of {name} is the control under the cursor", controls.Count >= 2 && missed.Count == 0, $"{controls.Count} buttons, missed {missed.Count}: {string.Join("; ", missed.Take(4))}");
    }

    /// <summary>A click on the last chassis, scrolled to, builds the tiles again; the list stays where it was scrolled.</summary>
    private async Task WindowKeepsScroll()
    {
        _hud.OpenDesigner();
        await Frames(5);
        var designer = Find<UnitDesigner>(_hud);
        var tile = designer == null ? null : Collect<HudTile>(designer).LastOrDefault(t => t.IsVisibleInTree());
        ScrollContainer? scroll = null;
        for (var parent = tile?.GetParent(); parent != null && scroll == null; parent = parent.GetParent())
            scroll = parent as ScrollContainer;
        if (designer == null || tile == null || scroll == null)
        {
            Check("the construction center's chassis are in a list", false);
            return;
        }

        scroll.EnsureControlVisible(tile);
        await Frames(2);
        var (before, shown) = (scroll.ScrollVertical, designer.DesignShown);
        await ClickControl(tile);
        await Frames(2);
        Check("a click on the last chassis picks it and leaves the list where it was", designer.DesignShown != shown && !IsInstanceValid(tile) && scroll.ScrollVertical == before,
            $"{shown} → {designer.DesignShown}, scrolled {before} → {scroll.ScrollVertical}");
        _hud.CloseDesigner();
        await Frames(3);
    }

    /// <summary>Shift+F7, the first hard point emptied (chosen in the window's code, not by a click), a click on "Update": the building's change is ordered.</summary>
    private async Task WindowOrdersUpgrade(Unit tower)
    {
        _selection.Select([tower.Id]);
        await Frames(3);
        Key(InputBindings.PrimaryKey(KeyActions.ChangeWeapon), shift: true);
        await Frames(5);
        PressAction(KeyActions.PanelBuildings); // the list opens below the window
        await Frames(5);
        if (_hud.BuildingDialog is not { } dialog)
        {
            Check("Shift+F7 opens the upgrade window", false);
            return;
        }

        dialog.ChooseWeapon(0, "");
        await Frames(3);
        var update = dialog.ApplyButton;
        Check("with a choice made \"Update\" can be clicked, the list open", !update.Disabled && _hud.Roster is { Visible: true });
        _orders.Clear();
        await ClickControl(update);
        Check("a click on \"Update\" orders the building's change", _orders.OfType<ChangeWeaponCommand>().Any(c => c.StructureId == tower.Id) && !_hud.BuildingDialogOpen, OrderNames());
    }

    private async Task WindowQueuesTopic()
    {
        _hud.ShowPanel(HudPanel.Buildings);
        PressAction(KeyActions.ResearchTree);
        await Frames(6);
        if (_hud.ResearchTree is not { Visible: true } tree)
        {
            Check("the research key opens its window", false);
            return;
        }

        // The longest chain: its details are the tallest there are.
        var topic = HudCatalog.ResearchTopics(_world, _hud.Faction).Select(t => (t.Id, Chain: _world.ResearchChain(_player, t.Id)?.Count ?? 0)).MaxBy(t => t.Chain).Id;
        tree.Reveal(topic);
        await Frames(4);
        var node = tree.Nodes.GetValueOrDefault(topic);
        Check("a topic is under the cursor", node != null && UnderCursor(node.GetGlobalRect().GetCenter()) == node, $"{topic}");
        await Frames(3);

        // Another topic in view takes the focus. The pointer then rests on the first topic and goes straight to the details:
        // they keep the topic last pointed at, not the focus. They scroll where they do not fit, and stay while the pointer is on them.
        ScrollContainer? area = null;
        for (var parent = node?.GetParent(); parent != null && area == null; parent = parent.GetParent())
            area = parent as ScrollContainer;
        bool InView(Control c) => area != null && area.GetGlobalRect().Encloses(c.GetGlobalRect());
        var other = tree.Nodes.Where(n => n.Key != topic && n.Value.IsVisibleInTree() && InView(n.Value)).Select(n => n.Key).DefaultIfEmpty(-1).First();
        var scroll = tree.DetailsScroll;
        var (focused, details, there) = (-1, -1, -1);
        if (node != null && InView(node) && other >= 0)
        {
            tree.Reveal(other);
            Motion(scroll.GetGlobalRect().GetCenter()); // the pointer leaves the first topic
            await Frames(3);
            focused = tree.DetailsTopic;
            Motion(node.GetGlobalRect().GetCenter());
            await Frames(3);
            details = tree.DetailsTopic;
            Motion(scroll.GetGlobalRect().GetCenter());
            await Frames(3);
            there = tree.DetailsTopic;
        }

        var bar = scroll.GetVScrollBar();
        var overflow = bar.MaxValue - bar.Page;
        if (overflow > 1)
        {
            for (var i = 0; i < 60; i++)
            {
                MouseButtonEvent(scroll.GetGlobalRect().GetCenter(), MouseButton.WheelDown, true);
                MouseButtonEvent(scroll.GetGlobalRect().GetCenter(), MouseButton.WheelDown, false);
                await Frames(1);
            }
        }

        Check("the details of the topic pointed at stay under the pointer, not the focus, and scroll to their end",
            other >= 0 && node != null && InView(node) && InView(tree.Nodes[other]) && focused == other && details == topic && there == topic && tree.DetailsTopic == topic &&
            (overflow <= 1 || scroll.ScrollVertical >= overflow - 1),
            $"topic {topic}, other {other}, focus {focused}, details {details} → {there} → {tree.DetailsTopic}, scrolled {scroll.ScrollVertical} of {overflow}");
        await Shot("research_details");
        if (node != null)
        {
            await ClickControl(node);
            Check("a click on the topic queues it", _hud.ResearchView.IsQueued(topic));
            await WindowCancelsQueuedTopic(tree, topic);
        }

        PressAction(KeyActions.ResearchTree);
        await Frames(4);
    }

    /// <summary>The ✕ in the queue beside the topic's name (the queue has one row for each topic, in its order) is the control under the cursor, and a click on it takes the topic out.</summary>
    private async Task WindowCancelsQueuedTopic(ResearchTreeDialog tree, int topic)
    {
        await Frames(3); // the queue is built again for the new order
        var tip = UiText.L("Abbrechen (mit allem, was darauf aufbaut)"); // the window's own close button is a ✕ too
        var cancels = Collect<Button>(tree).Where(b => b.Text == "✕" && b.TooltipText == tip && b.IsVisibleInTree()).ToList();
        var queue = _hud.ResearchView.Queue.ToList();
        var cancel = queue.IndexOf(topic) is var index and >= 0 && index < cancels.Count ? cancels[index] : null;
        var at = default(Vector2);
        if (cancel != null)
        {
            for (var parent = cancel.GetParent(); parent != null && parent != tree; parent = parent.GetParent())
            {
                if (parent is ScrollContainer scroll)
                    scroll.EnsureControlVisible(cancel);
            }

            await Frames(1);
            at = cancel.GetGlobalRect().GetCenter();
        }

        Check("the ✕ of the queued topic is the control under the cursor", cancel != null && cancels.Count == queue.Count && UnderCursor(at) == cancel,
            $"{cancels.Count} ✕ for {queue.Count} queued, topic at {queue.IndexOf(topic)}, {at.Round()}");
        if (cancel == null)
            return;
        await ClickControl(cancel);
        var gone = await Until(() => !_hud.ResearchView.IsQueued(topic), 60);
        Check("a click on the ✕ takes the topic out of the queue", gone);
    }

    private async Task OneWindowAtATime(Unit tower)
    {
        string Open() => string.Join("+", new[] { (_hud.DesignerOpen, "designer"), (_hud.BuildingDialogOpen, "upgrade"), (_hud.ResearchTreeOpen, "research") }.Where(w => w.Item1).Select(w => w.Item2));
        var seen = new List<string>();
        async Task Then(Action open)
        {
            open();
            await Frames(3);
            seen.Add(Open());
        }

        void Upgrade() => _hud.OpenBuildingDialog();
        _selection.Select([tower.Id]);
        await Frames(3);
        await Then(Upgrade);
        await Then(() => _hud.OpenDesigner());
        await Then(Upgrade);
        await Then(() => _hud.OpenResearchTree());
        await Then(() => _hud.OpenDesigner());
        await Then(() => _hud.OpenResearchTree());
        await Then(Upgrade);
        Check("each window closes the others", seen.SequenceEqual(["upgrade", "designer", "upgrade", "research", "designer", "research", "upgrade"]), string.Join(", ", seen));
        InputBindings.NotifyChanged(); // the HUD is built again
        await Frames(5);
        Check("a window closed by another does not come back with a new build of the HUD", !_hud.ResearchTreeOpen && !_hud.DesignerOpen, Open());
        _hud.CloseBuildingDialog();
        await Frames(3);
    }

    // ------------------------------------------------------------------ smallest sizes

    private async Task WindowsMinimumScenario()
    {
        if (!await RequireGame())
            return;
        var (scale, language) = (GameSettings.UiScale, UiText.Language);
        var home = Constructor()?.Position.Cell ?? Home().Cell;
        var tower = TowerWithUpgrade(home, _player); // changed below, for the notice the upgrade window shows meanwhile
        // One building of each type the upgrade window works on, of all sides: each on the first of the free cells where its whole footprint fits.
        var buildings = new List<Unit>();
        var unplaced = new List<string>();
        foreach (var design in new[] { ParFaction.ED, ParFaction.UCS, ParFaction.LC }.SelectMany(HudCatalog.Buildings).Where(b => b.Stats.ShieldOptions.Count > 0 || b.Stats.Weapons.Count > 0))
        {
            if (FreeCells(home, 80, 6).Select(cell => SpawnFinishedAt(design.Blueprint, cell)).FirstOrDefault(unit => unit != null) is { } placed)
                buildings.Add(placed);
            else
                unplaced.Add(design.Blueprint);
        }

        Check("every type of building the upgrade window works on finds a place", unplaced.Count == 0, $"{buildings.Count} placed, no place for {unplaced.Count}: {string.Join(", ", unplaced)}");
        await Frames(4);
        foreach (var building in buildings.ToList())
        {
            _selection.Select([building.Id]);
            await Frames(2);
            if (!_hud.BuildingUpgradable(_hud.Current).Any())
                buildings.Remove(building);
        }

        var designs = new[] { ParFaction.ED, ParFaction.UCS, ParFaction.LC }.SelectMany(LongestDesigns).ToList();
        Check("designs that lack several researches and buildings with upgrades, of each side", designs.Count >= 24 && buildings.Count >= 9, $"{designs.Count} designs, {buildings.Count} buildings");
        var paused = false;
        try
        {
            // A change under way (held by the pause) is the state with the notice.
            if (tower != null && BlueprintParts.Parse(tower.TypeId).At(0).FirstOrDefault() is { } weapon && RulesAdapter.PartOf(weapon) is { Line.Count: > 1 } info)
            {
                _world.SetMoney(_player, 250000);
                _world.Issue(new ChangeWeaponCommand(_player, tower.Id, 0, info.Line[^1])); // the best of the line, researched by TowerWithUpgrade
                await FastForward(() => tower.IsRefitting, 2, 1);
                if (tower.IsRefitting && GameClock.Current is { Available: true, Paused: false } clock)
                {
                    clock.TogglePause();
                    paused = true;
                }
            }

            Check("a building under a change, for the notice of the upgrade window", tower is { IsRefitting: true } && paused);
            foreach (var s in new[] { 0.75f, 0.9f, 1f, 1.1f, 1.25f, 1.5f })
            {
                foreach (var (code, _) in UiText.Languages)
                {
                    UiText.Select(code);
                    await SetUiScale(s);
                    await MeasureWindows($"{code} at {s * 100:0} %", designs, tower is { IsRefitting: true } ? buildings.Append(tower).ToList() : buildings);
                }
            }
        }
        finally
        {
            if (paused && GameClock.Current is { Paused: true } clock)
                clock.TogglePause();
            UiText.Select(language);
            await SetUiScale(scale);
        }
    }

    /// <summary>The part for a building's first hard point that takes longest to build, other than the one fitted: with it chosen the upgrade window shows "Bauzeit".</summary>
    private string? SlowestWeapon(Unit building)
    {
        var points = _world.HardPointsOf(building);
        if (points.Count == 0)
            return null;
        var fitted = BlueprintParts.Parse(building.RefitBlueprint ?? building.TypeId).At(0).FirstOrDefault();
        return GameAssets.Rules.Entities.Where(e => (e.Faction == HudCatalog.FactionOf(building.TypeId) || e.Faction == ParFaction.Neutral) && e.PlugType is { } plug &&
                                                    SimWorld.Fits(plug, points[0]) && (e.Cost ?? 0) > 0 && e.Kind != ParEntityKind.UpgradeCopula && e.Name != fitted)
            .MaxBy(e => RulesAdapter.PartOf(e.Name)?.BuildTicks ?? 0)?.Name;
    }

    /// <summary>A side's designs with the longest lists of missing research, for each kind of chassis: they make the warning tallest.</summary>
    private IEnumerable<string> LongestDesigns(ParFaction faction)
    {
        var rules = DesignStore.Rules;
        var designs = new List<(string Blueprint, int Length)>();
        foreach (var chassis in rules.Chassis(faction))
        {
            var mounts = new List<DesignMount>();
            for (var slot = 0; slot < DesignRules.SlotsOf(chassis).Count; slot++)
            {
                if (rules.PartsFor(chassis, slot).MaxBy(p => MissingLength(p.RequiredResearch)) is not { } part)
                    break;
                mounts.Add(new DesignMount(part.Name, rules.SubPartsFor(part).MaxBy(p => MissingLength(p.RequiredResearch))?.Name));
            }

            var blueprint = new DesignBlueprint(chassis.Name, mounts).ToString();
            if (rules.IsLegal(blueprint))
                designs.Add((blueprint, MissingLength(RulesAdapter.ForBlueprint(blueprint).RequiredResearch)));
        }

        return designs.OrderByDescending(d => d.Length).Take(12).Select(d => d.Blueprint);
    }

    private int MissingLength(IEnumerable<int> research) => HudCatalog.MissingResearch(_world, _player, research).Sum(n => n.Length + 2);

    private async Task MeasureWindows(string when, List<string> designs, List<Unit> buildings)
    {
        var worst = new Dictionary<string, Vector2>();
        void Measure(string window, Control control)
        {
            var needed = control.GetCombinedMinimumSize() / HudStyle.Scale;
            worst[window] = worst.TryGetValue(window, out var before) ? before.Max(needed) : needed;
        }

        _hud.OpenDesigner();
        await Frames(2);
        if (Find<UnitDesigner>(_hud) is { } designer)
        {
            foreach (var design in designs)
            {
                designer.Load(design);
                await Frames(2); // a wrapped label has its height with the frame after
                Measure("construction center", designer);
            }
        }

        foreach (var building in buildings)
        {
            _selection.Select([building.Id]);
            await Frames(1);
            _hud.OpenBuildingDialog();
            await Frames(2);
            if (_hud.BuildingDialog is not { } dialog)
                continue;
            Measure("upgrade window", dialog);
            if (SlowestWeapon(building) is { } part)
            {
                dialog.ChooseWeapon(0, part); // the "Bauzeit" row, and under a change the notice
                await Frames(2);
                Measure("upgrade window", dialog);
            }
        }

        _hud.OpenResearchTree();
        foreach (var group in Enum.GetValues<ResearchGroup>())
        {
            _hud.ResearchTree?.ShowGroup(group);
            await Frames(2);
            if (_hud.ResearchTree is { } tree)
                Measure("research window", tree);
        }

        _hud.CloseResearchTree();
        // Half a unit for the rounding of the many pixel sizes inside.
        Check($"the contents fit into the smallest window, {when}", worst.Count == 3 && worst.Values.All(v => v.X <= HudWindowLayout.MinWidthUnits + 0.5f && v.Y <= HudWindowLayout.MinHeightUnits + 0.5f) &&
                                                                 worst["research window"].Y <= WindowResearchMinHeightUnits + 0.5f,
            string.Join(", ", worst.Select(w => $"{w.Key} {w.Value.X:0} × {w.Value.Y:0}")));
    }

    // ------------------------------------------------------------------ mission and home base

    private async Task WindowsCampaign()
    {
        var scale = GameSettings.UiScale;
        try
        {
            await WindowsCampaignChecks();
        }
        finally
        {
            await SetUiScale(scale);
        }
    }

    private async Task WindowsCampaignChecks()
    {
        var home = await UntilSkippingVideos(() => TopBarWorlds is { HasMission: false } && GameClock.Current is { Available: true }, 6000) && await WaitForGame(600);
        Check("the home base between missions", home);
        var giveUp = Time.GetTicksMsec() + 120_000;
        var started = false;
        while (home && !started && Time.GetTicksMsec() < giveUp)
            started = await UntilSkippingVideos(() => TopBarWorlds is { HasMission: true } && GameClock.Current is { Available: true }, 60);
        started = started && await WaitForGame(600);
        Check("the mission runs next to the home base", started);
        if (!started || TopBarWorlds is not { } worlds || Find<MissionPanel>(_hud.GetParent()) is not { } mission)
            return;
        await SetUiScale(1.5f); // the windows then reach over the parts at the right edge
        mission.SetEndMissionButton(true);
        // To the base, back and there again: the order of the two HUDs must not depend on the switches.
        foreach (var turn in new[] { "in the mission", "in the base beside it", "back in the mission", "in the base again" })
        {
            var atBase = turn.Contains("base", StringComparison.Ordinal);
            if (worlds.BaseShown != atBase)
            {
                worlds.Switch();
                await Until(() => worlds.BaseShown == atBase && !worlds.Switching, 300);
            }

            await Frames(6);
            if (worlds.BaseShown != atBase || worlds.ShownHud is not { } hud)
            {
                Check($"the world is shown, {turn}", false);
                return;
            }

            await WindowInWorld(turn, hud, mission, atBase);
        }
    }

    /// <summary>
    /// A factory of the player selected in the mission with a tab of 19 tiles or more (designs added in memory only, hence
    /// <c>--no-save</c>) while the "end mission" button shows: the production tray's real rectangle ends above the command card and
    /// begins below the button, and the card's top row, which is what the tray would cover first, is the control under the cursor
    /// at each tile. Only at 1280x720 and 150 % is a full tray (3.5 rows) taller than its room: only there the cap is tested.
    /// </summary>
    private async Task TrayBesideCard(string turn, GameHud hud, Button? end)
    {
        if (!RunFlags.NoSave)
        {
            Check("started with --no-save (the scenario adds designs)", false);
            return;
        }

        var (tray, card) = (Find<HudTray>(hud), Find<HudCommandCard>(hud));
        var factory = MissionFactory(hud);
        if (tray == null || card == null || factory == null)
        {
            Check($"a factory, its tray and the command card are found, {turn}", false, $"tray {tray != null}, card {card != null}, factory {factory?.TypeId}");
            return;
        }

        var saved = SaveDesignsUntil(hud, factory, 18); // a tab of 18 designs and the designer's tile
        hud.Selection.Select([factory.Id]);
        await Frames(5);
        var tiles = 0;
        for (var tab = 0; tab < 6 && tray.IsVisibleInTree(); tab++)
        {
            tiles = Collect<HudTile>(tray).Count;
            if (tiles >= 19)
                break;
            tray.NextTab(1);
            await Frames(3);
        }

        var (trayRect, cardRect) = (tray.GetGlobalRect(), card.GetGlobalRect());
        var cardTiles = Collect<HudTile>(card).Where(t => t.IsVisibleInTree()).ToList();
        var row = cardTiles.Count == 0 ? 0 : cardTiles.Min(t => t.GetGlobalRect().Position.Y);
        var topRow = cardTiles.Where(t => t.GetGlobalRect().Position.Y <= row + 1).ToList();
        var covered = new List<string>();
        foreach (var tile in topRow)
        {
            var at = tile.GetGlobalRect().GetCenter();
            if (UnderCursor(at) is var hit && hit != tile)
                covered.Add($"{at.Round()} {hit?.Name.ToString() ?? "nothing"}");
        }

        var shown = tray.IsVisibleInTree() && end is { } button && button.IsVisibleInTree() && tiles >= 19 && topRow.Count >= 3;
        Check($"a factory's tab of 19 tiles or more shows in the tray beside the \"end mission\" button, {turn}", shown, $"{factory.TypeId}, {saved.Count} designs added, {string.Join(", ", HudCatalog.DesignsFor(hud.World, factory).DistinctBy(d => d.Blueprint).GroupBy(d => d.Group).Select(g => $"{g.Key} {g.Count()}"))}, {tiles} tiles, tray {tray.IsVisibleInTree()}, button {end?.IsVisibleInTree()}, card's top row {topRow.Count}");
        if (shown && end != null)
        {
            var endRect = end.GetGlobalRect();
            Check($"the tray ends above the command card and begins below the button, {turn}", trayRect.End.Y <= cardRect.Position.Y + 0.5f && trayRect.Position.Y >= endRect.End.Y - 0.5f,
                $"tray {trayRect.Position.Y}..{trayRect.End.Y}, card from {cardRect.Position.Y}, button to {endRect.End.Y}");
            Check($"the card's top row is under the cursor at each tile, {turn}", covered.Count == 0, $"{covered.Count} of {topRow.Count} covered: {string.Join(", ", covered.Take(4))}");
        }

        hud.Selection.Select([]);
        foreach (var design in saved)
            DesignStore.Delete(design);
        await Frames(3);
    }

    /// <summary>The player's factory in the hud's world (ground and air weapons, not a shipyard), one put down finished beside the player's first unit where there is none.</summary>
    private Unit? MissionFactory(GameHud hud)
    {
        var world = hud.World;
        var designs = HudCatalog.Buildings(hud.Faction).Where(b => b.Stats.Structure?.Role == StructureRole.Factory && HudCatalog.BuildingType(b.Blueprint) != "WaterBase").ToList();
        var design = designs.FirstOrDefault(b => HudCatalog.BuildingType(b.Blueprint) == "Factory") ?? designs.FirstOrDefault();
        // Of the same type: the side's other factories offer only a few designs (UCS's civil one).
        if (design != null && world.Units.FirstOrDefault(u => u.IsAlive && u.Owner == hud.Player && HudCatalog.IsFactory(u) && HudCatalog.BuildingType(u.TypeId) == HudCatalog.BuildingType(design.Blueprint)) is { } own)
            return own;
        if (design == null || world.Units.FirstOrDefault(u => u.IsAlive && u.Owner == hud.Player)?.Position.Cell is not { } anchor)
            return null;
        foreach (var id in design.Stats.RequiredResearch)
            world.GrantResearch(hud.Player, id);
        for (var radius = 4; radius < 40; radius++)
        {
            foreach (var cell in Ring(anchor, radius))
            {
                var footprint = LevelLoader.FootprintCells(design.Blueprint, cell.X, cell.Y, 128);
                if (footprint.All(f => world.Nav.IsPassable(f.X, f.Y) && !world.Units.Any(u => u.IsAlive && (u.Position.Cell == f || u.Footprint.Contains(f)))))
                    return world.SpawnStructure(design.Blueprint, hud.Player, cell, LevelLoader.SimHeading(128), design.Stats, footprint);
            }
        }

        return null;
    }

    /// <summary>Own designs of the factory's side, in memory only, until one of the factory's tabs offers <paramref name="wanted"/> designs; the ones saved.</summary>
    private static List<CustomDesign> SaveDesignsUntil(GameHud hud, Unit factory, int wanted)
    {
        var (saved, faction, rules) = (new List<CustomDesign>(), HudCatalog.FactionOf(factory.TypeId), DesignStore.Rules);
        bool Enough() => HudCatalog.DesignsFor(hud.World, factory).DistinctBy(d => d.Blueprint).GroupBy(d => d.Group).Any(g => g.Count() >= wanted);
        for (var round = 0; round < 12 && !Enough(); round++)
        {
            foreach (var chassis in rules.Chassis(faction))
            {
                if (Enough())
                    break;
                var mounts = new List<DesignMount>();
                for (var slot = 0; slot < DesignRules.SlotsOf(chassis).Count; slot++)
                {
                    var parts = rules.PartsFor(chassis, slot);
                    if (parts.Count == 0)
                        break;
                    var part = parts[(round + slot) % parts.Count];
                    var subs = rules.SubPartsFor(part);
                    mounts.Add(new DesignMount(part.Name, subs.Count > 0 ? subs[round % subs.Count].Name : null));
                }

                var blueprint = new DesignBlueprint(chassis.Name, mounts).ToString();
                if (DesignStore.Find(blueprint) == null && rules.IsLegal(blueprint))
                    saved.Add(DesignStore.Save(faction, "QA " + UnitDesigner.SuggestName(faction, blueprint), blueprint));
            }
        }

        return saved;
    }

    /// <summary>The question whether to end the mission, asked by a click on the button, stays above a window opened then.</summary>
    private async Task QuestionAboveWindow(string turn, GameHud hud, MissionPanel mission, Button? end)
    {
        if (mission.EndMissionQuestion?.Invoke() is not { Length: > 0 })
        {
            Check($"the \"end mission\" button asks first, {turn}", false); // without a question the click would end the mission
            return;
        }

        await ClickControl(end);
        hud.OpenDesigner();
        await Frames(5);
        var (no, window) = (Find<Button>(mission, b => b.Name == "No"), Find<UnitDesigner>(hud));
        var at = no?.GetGlobalRect().GetCenter() ?? default;
        Check($"the question whether to end the mission is above the window, {turn}", no != null && window is { Visible: true } && window.GetGlobalRect().HasPoint(at) && UnderCursor(at) == no, $"{at}, {window?.GetGlobalRect()}");
        await ClickControl(no);
        hud.CloseDesigner();
        await Frames(3);
    }

    private async Task WindowInWorld(string turn, GameHud hud, MissionPanel mission, bool atBase)
    {
        var scene = GetTree().CurrentScene;
        var end = Find<Button>(mission.Field);
        var tray = Find<HudTray>(hud);
        Find<MissionPanel>(hud.GetParent())?.SkipBriefings(); // a briefing is above the windows, as it should be
        await Frames(3);
        if (!atBase)
        {
            Check($"the \"end mission\" button shows and the tray begins below it, {turn}", end is { } b && b.IsVisibleInTree() && mission.EndButtonBottom > 0 && tray != null && tray.TopLimit >= mission.EndButtonBottom,
                $"button ends {mission.EndButtonBottom}, tray from {tray?.TopLimit}");
        }

        if (atBase)
            Check($"the mission's goals and its button are hidden with the mission, {turn}", !mission.Field.IsVisibleInTree());
        else
        {
            await TrayBesideCard(turn, hud, end);
            await QuestionAboveWindow(turn, hud, mission, end);
        }

        // The research window begins below the F1 help, so not over the compass and the button.
        var parts = new[] { "Compass", "Globe", "WorldSwitch" }.Select(n => scene.GetNodeOrNull<Control>("Hud/" + n)).Append(atBase ? null : end).ToArray();
        foreach (var (name, open, get, close, below) in new (string, Action, Func<Control?>, Action, Control?[])[]
                 {
                     ("the construction center", () => hud.OpenDesigner(), () => Find<UnitDesigner>(hud), () => hud.CloseDesigner(), parts[..(atBase ? 3 : 4)]),
                     ("the research window", () => hud.OpenResearchTree(), () => hud.ResearchTree, () => hud.CloseResearchTree(), parts[1..3]),
                 })
        {
            open();
            await Frames(6);
            var window = get();
            Check($"{name} is whole on the screen, {turn}", window != null && window.IsVisibleInTree() && GetViewport().GetVisibleRect().Encloses(window.GetGlobalRect()), $"{window?.GetGlobalRect()}");
            if (window == null)
                continue;
            await CheckNothingOver($"{name}, {turn}", window);
            await Shot($"{window.Name}_{turn.Replace(' ', '_')}");
            var (screen, minimap) = (GetViewport().GetVisibleRect().Size, hud.GetParent().GetNodeOrNull<Control>("Minimap"));
            var fits = minimap != null && HudStyle.Pxf(HudWindowLayout.MinWidthUnits) <= minimap.GetGlobalRect().Position.X - HudStyle.Pxf(10) - HudWindowLayout.Margin;
            if (fits && screen != new Vector2(1440, 1080))
            {
                // A wide screen, 1280 x 720 for one: the window has its room left of these parts.
                Check($"{name} ends left of the minimap where it fits there, {turn}", window.GetGlobalRect().End.X <= minimap!.GetGlobalRect().Position.X, // fits, so not null
                    $"window {window.GetGlobalRect()}, minimap {minimap.GetGlobalRect()}");
                close();
                await Frames(3);
                continue;
            }

            // Without these parts below the window its place in the order would not be shown.
            Check($"{name} lies over parts of the mission and the campaign, {turn}", below.All(c => c != null && c.IsVisibleInTree() && c.GetGlobalRect().Intersects(window.GetGlobalRect())),
                $"{string.Join(", ", below.Select(c => $"{c?.Name} {c?.GetGlobalRect()}"))}; window {window.GetGlobalRect()}");
            close();
            await Frames(3);
        }
    }
}
