using Earth2150.Controls;
using Earth2150.Menu;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "panels" (start with <c>--level=_Skirmish8 --player=N --ai=off</c>): the research window and the
/// interface tabs. The research key opens the window with nothing selected; a left click on a topic queues its whole
/// chain, prerequisites first, and the first of it is researched; a right click on the chain's second topic cancels it
/// with the topic built on it; a left click pauses the topic researched and another resumes it; the option "Pause im
/// Forschungsfenster" holds the game while the window is open; the key and Esc close it (Esc without the pause menu).
/// The tabs: Alt+X lists the buildings, a click selects the factory without moving the camera, the tray's first key
/// produces there, a right click takes the camera to it; Alt+V lists the units, a click selects a whole group, a right
/// click goes to one of them; Alt+B lists the builders, a click opens the build menu; Num 7 goes on to the next tab; a
/// selection in the world shows "Selektiert" again. Screenshots: panels_tree, panels_chain, panels_buildings,
/// panels_units, panels_build.
/// </summary>
public partial class QaDriver
{
    private async Task PanelsScenario()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 250000);
        var home = Constructor()?.Position.Cell ?? Home().Cell;
        var centre = _world.Units.FirstOrDefault(u => u.Owner == _player && HudCatalog.IsResearchCenter(u)) ?? SpawnFinishedOf(StructureRole.ResearchCenter, home);
        // LC has no building of the "Factory" type: its main base (MinningResourceTransportBase) produces.
        var factory = _world.Units.FirstOrDefault(u => u.Owner == _player && HudCatalog.IsFactory(u) && HudCatalog.BuildingType(u.TypeId) == "Factory")
                      ?? SpawnFinishedOf(StructureRole.Factory, home)
                      ?? _world.Units.FirstOrDefault(u => u.Owner == _player && HudCatalog.IsFactory(u) && HudCatalog.BuildingType(u.TypeId) != "WaterBase");
        Check("a research centre and a factory", centre != null && factory != null, $"centre {centre?.TypeId}, factory {factory?.TypeId}");
        SpawnSquad(3, 2);
        await Frames(6);

        await ResearchWindowChecks();
        await PanelTabChecks(factory);
    }

    /// <summary>A finished building of the faction with this role next to <paramref name="near"/>.</summary>
    private Unit? SpawnFinishedOf(StructureRole role, (int X, int Y) near)
    {
        var design = HudCatalog.Buildings(_hud.Faction).FirstOrDefault(b => b.Stats.Structure?.Role == role &&
                                                                            (role != StructureRole.Factory || HudCatalog.BuildingType(b.Blueprint) == "Factory"));
        if (design == null)
            return null;
        foreach (var id in design.Stats.RequiredResearch)
            _world.GrantResearch(_player, id);
        var site = FreeCells((near.X + 6, near.Y + 4), 200, 3).FirstOrDefault(c =>
            LevelLoader.FootprintCells(design.Blueprint, c.X, c.Y, 128).SelectMany(f => new (int X, int Y)[] { f, (f.X + 1, f.Y + 1), (f.X - 1, f.Y - 1) })
                .All(f => _world.Nav.IsPassable(f.X, f.Y)) &&!_world.Units.Any(u => u.Position.Cell.X - c.X is > -6 and < 6 && u.Position.Cell.Y - c.Y is > -6 and < 6));
        return _world.SpawnStructure(design.Blueprint, _player, site, LevelLoader.SimHeading(128), design.Stats,
            LevelLoader.FootprintCells(design.Blueprint, site.X, site.Y, 128));
    }

    /// <summary>Presses the first chord bound to an action (with its Ctrl / Alt / Shift).</summary>
    private void PressAction(string action, bool shift = false)
    {
        var chord = InputBindings.Map.Primary(action);
        var mods = chord.Mods | (shift ? KeyMods.Shift : 0);
        foreach (var pressed in new[] { true, false })
        {
            Push(new InputEventKey
            {
                Keycode = chord.Key, PhysicalKeycode = chord.Key, Pressed = pressed, CtrlPressed = mods.HasFlag(KeyMods.Ctrl),
                AltPressed = mods.HasFlag(KeyMods.Alt), ShiftPressed = mods.HasFlag(KeyMods.Shift),
            });
        }
    }

    private async Task ResearchWindowChecks()
    {
        _selection.Select([]);
        await Frames(3);
        PressAction(KeyActions.ResearchTree);
        await Frames(6);
        var tree = _hud.ResearchTree;
        Check("the research key opens the research window (nothing selected)", _hud.ResearchTreeOpen && tree != null, InputBindings.Label(KeyActions.ResearchTree));
        if (tree == null)
            return;
        Check("the window shows the faction's topics", tree.Nodes.Count > 0, $"{tree.Nodes.Count} on the tab {tree.Group}");
        await Shot("tree");

        // The longest chain still to go: one click queues all of it, prerequisites first.
        var research = _world.Player(_player).Research;
        var (topic, chain) = HudCatalog.ResearchTopics(_world, _hud.Faction).Select(t => (Topic: t, Chain: _world.ResearchChain(_player, t.Id)))
            .Where(x => x.Chain != null).MaxBy(x => x.Chain!.Count);
        Check("a topic with a chain of three or more", topic != null && chain!.Count >= 3, topic == null ? "" : $"{topic.Name}: {chain!.Count}");
        if (topic == null || chain == null)
            return;
        var (cost, ticks) = _world.ResearchChainTotals(_player, chain);
        Check("the chain's totals add up its topics", cost == chain.Sum(id => _world.ResearchCost(_world.ResearchCatalog[id])) && ticks > 0,
            $"{cost} CR, {ResearchTreeDialog.TotalTimeText(ticks)}");
        tree.Reveal(topic.Id);
        await Frames(4);
        if (!tree.Nodes.TryGetValue(topic.Id, out var node))
        {
            Check("the chain's topic is drawn", false, topic.Name);
            return;
        }

        await ClickControl(node);
        Check("the chain shows as queued at once", _hud.ResearchView.Queue.SequenceEqual(chain), string.Join(",", _hud.ResearchView.Queue));
        await Until(() => research.Queue.Count >= chain.Count, 120);
        Check("a left click queues the whole chain, prerequisites first", research.Queue.SequenceEqual(chain),
            $"queue {string.Join(",", research.Queue)}, chain {string.Join(",", chain)}");
        await Until(() => research.Started, 60);
        Check("the chain's first topic is researched (and paid for in parts)", research.Current == chain[0] && research.Started && research.EntryOf(chain[0])?.Paid > 0,
            $"current {research.Current}, paid {research.EntryOf(research.Current)?.Paid}");
        await Frames(4);
        await Shot("chain");

        // A right click on the second topic of the chain: it and everything after it that needs it go.
        tree.Reveal(chain[1]);
        await Frames(4);
        if (tree.Nodes.TryGetValue(chain[1], out var second))
        {
            await Click(second.GetGlobalRect().GetCenter(), MouseButton.Right);
            await Until(() => !research.Queue.Contains(chain[1]), 120);
            Check("a right click cancels the topic and what builds on it", research.Queue.SequenceEqual(chain.Take(1)),
                $"queue {string.Join(",", research.Queue)}");
        }

        // A left click on the topic researched pauses it; another resumes it, with its progress kept.
        tree.Reveal(chain[0]);
        await Frames(4);
        if (tree.Nodes.TryGetValue(chain[0], out var first))
        {
            await ClickControl(first);
            await Until(() => research.IsPaused(chain[0]), 120);
            var kept = research.DoneOf(chain[0]);
            Check("a left click pauses the topic researched", research.IsPaused(chain[0]) && research.Current != chain[0], $"done {kept:0.000}");
            await ClickControl(first);
            await Until(() => !research.IsPaused(chain[0]), 120);
            Check("another resumes it where it stopped", research.Current == chain[0] && research.DoneOf(chain[0]) >= kept);
        }

        // "Pause im Forschungsfenster": the game holds while the window is open, also a click shows at once then.
        var clock = GameClock.Current;
        var before = GameSettings.PauseInResearch;
        GameSettings.PauseInResearch = true;
        await Frames(4);
        Check("with the option the game pauses in the research window", clock?.Speed.Reasons.HasFlag(PauseReason.Research) == true && clock.Paused);
        var pausedTick = _world.Tick;
        if (tree.Nodes.Values.FirstOrDefault(n => ResearchTreeDialog.StateOf(_world, _hud.ResearchView, n.Topic.Id, out _) == ResearchTopicState.Available) is { } free)
        {
            await ClickControl(free);
            Check("paused, a click shows in the window at once", _hud.ResearchView.IsQueued(free.Topic.Id) && _world.Tick == pausedTick && !research.IsQueued(free.Topic.Id));
        }

        PressAction(KeyActions.ResearchTree);
        await Frames(4);
        Check("the research key closes the window", !_hud.ResearchTreeOpen);
        await Frames(4);
        Check("closed, the game goes on", clock?.Paused == false);
        GameSettings.PauseInResearch = before;

        // Esc closes it before the pause menu.
        PressAction(KeyActions.ResearchTree);
        await Frames(4);
        Key(Godot.Key.Escape);
        await Frames(4);
        Check("Esc closes the window (no pause menu)", !_hud.ResearchTreeOpen && !GetTree().Paused);
    }

    private async Task PanelTabChecks(Unit? factory)
    {
        // Buildings: a click selects the factory where it stands, the tray's first key produces there.
        _camera.LookAtPoint(_view.ToWorld(Home()) + new Vector3(30, 0, 30), 40);
        await Frames(6);
        PressAction(KeyActions.PanelBuildings);
        await Frames(6);
        var roster = _hud.Roster;
        Check("Alt+X shows the buildings list", _hud.ActivePanel == HudPanel.Buildings && roster is { Visible: true }, $"{_hud.ActivePanel}");
        if (roster == null || factory == null)
            return;
        roster.ShowCategory(HudCatalog.GroupOfStructure(factory.TypeId));
        await Frames(4);
        var tile = roster.TileOf(factory.Id);
        Check("the factory is in the list", tile != null, $"group {HudCatalog.GroupOfStructure(factory.TypeId)}");
        if (tile != null)
        {
            // Every design of the factory researched, so the tray's first tile can be produced.
            foreach (var id in HudCatalog.DesignsFor(_world, factory).SelectMany(d => d.Stats.RequiredResearch).Distinct())
                _world.GrantResearch(_player, id);
            var focus = _camera.SaveView().Focus;
            await ClickControl(tile);
            await Frames(4);
            Check("a click selects the factory", _selection.SelectedIds.SequenceEqual([factory.Id]), Ids());
            Check("the camera stays where it was", _camera.SaveView().Focus.DistanceTo(focus) < 0.01f, $"{focus} → {_camera.SaveView().Focus}");
            Check("the list stays open", _hud.ActivePanel == HudPanel.Buildings);
            await Shot("buildings");
            var queued = factory.ProductionQueue.Count;
            Key(GameHud.TrayKeys[0]);
            await Until(() => factory.ProductionQueue.Count > queued, 60);
            Check("the factory produces from the list (tray key)", factory.ProductionQueue.Count > queued, $"queue {factory.ProductionQueue.Count}");
            await Click(tile.GetGlobalRect().GetCenter(), MouseButton.Right);
            var target = _view.ToWorld(factory.Position);
            await Until(() => new Vector2(_camera.SaveView().Focus.X - target.X, _camera.SaveView().Focus.Z - target.Z).Length() < 2f, 120);
            Check("a right click takes the camera to it", new Vector2(_camera.SaveView().Focus.X - target.X, _camera.SaveView().Focus.Z - target.Z).Length() < 2f,
                $"{_camera.SaveView().Focus} / {target}");
        }

        // Units: a click selects a whole group; a right click goes to one of them.
        PressAction(KeyActions.PanelUnits);
        await Frames(6);
        Check("Alt+V shows the unit list", _hud.ActivePanel == HudPanel.Units && roster.Visible);
        var group = roster.Tiles.FirstOrDefault();
        var ids = _world.Units.Where(u => u.Owner == _player && u.IsAlive && !u.IsStructure && roster.TileOf(u.Id) == group).Select(u => u.Id).Order().ToList();
        if (group != null && ids.Count > 0)
        {
            await ClickControl(group);
            await Frames(4);
            Check("a click selects the group", _selection.SelectedIds.Order().SequenceEqual(ids), $"{ids.Count} units; selected {Ids()}");
            await Shot("units");
            await Click(group.GetGlobalRect().GetCenter(), MouseButton.Right);
            bool Near()
            {
                var focus = _camera.SaveView().Focus;
                return ids.Select(_world.Find).Any(u => u != null && new Vector2(focus.X - _view.ToWorld(u.Position).X, focus.Z - _view.ToWorld(u.Position).Z).Length() < 3f);
            }

            await Until(Near, 120);
            Check("a right click goes to one of them", Near(), $"{_camera.SaveView().Focus}");
        }
        else
        {
            Check("the unit list has groups", false);
        }

        // Builders: a click selects one and opens its build menu.
        PressAction(KeyActions.PanelBuild);
        await Frames(6);
        Check("Alt+B shows the builders", _hud.ActivePanel == HudPanel.Build && roster.Visible);
        var builder = _world.Units.FirstOrDefault(u => u.Owner == _player && HudCatalog.CanConstruct(u) && roster.TileOf(u.Id) != null);
        if (builder != null)
        {
            await ClickControl(roster.TileOf(builder.Id));
            await Frames(6);
            Check("a click selects the builder and opens its build menu", _selection.SelectedIds.SequenceEqual([builder.Id]) && _hud.BuildMenuRequested, Ids());
            await Shot("build");
        }

        // Num 7: the next tab; a selection in the world: "Selektiert" again.
        PressAction(KeyActions.PanelNext);
        await Frames(4);
        Check("Num 7 goes on to the next tab", _hud.ActivePanel == HudPanel.Buildings, $"{_hud.ActivePanel}");
        _selection.Select(_world.Units.Where(u => u.Owner == _player && !u.IsStructure && u.IsAlive).Take(2).Select(u => u.Id));
        await Frames(4);
        Check("a selection in the world shows „Selektiert“", _hud.ActivePanel == HudPanel.Selected && roster is { Visible: false });
        PressAction(KeyActions.PanelUnits);
        await Frames(3);
        PressAction(KeyActions.PanelSelected);
        await Frames(3);
        Check("Alt+Z shows „Selektiert“", _hud.ActivePanel == HudPanel.Selected);
    }
}
