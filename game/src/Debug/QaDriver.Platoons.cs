using Earth2150.Controls;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "platoons" (start with <c>--level=_Skirmish8 --player=N --ai=off</c>; issue #10): six combat units are selected
/// and P forms a platoon of them; the command card shows its block; K lays it out in another shape, [ turns it; Alt+C shows the
/// platoons tab of the panel with the platoon's tile, a click on the tile selects the platoon; Alt+1 selects it from the
/// world; clicking one member selects the whole platoon; Shift+\ dissolves it. Screenshots: platoons_card, platoons_tab.
/// </summary>
public partial class QaDriver
{
    private async Task PlatoonsScenario()
    {
        if (!await RequireGame())
            return;
        var ids = SpawnSquad(6, 0);
        Check("six combat units", ids.Count == 6, $"{ids.Count}");
        if (ids.Count < 2)
            return;
        _camera.LookAtPoint(_view.ToWorld(_world.Find(ids[0])!.Position), 40);
        await Frames(8);

        _selection.Select(ids);
        await Frames(4);
        PressAction(KeyActions.PlatoonCreate);
        await Until(() => _world.Platoons.Any(p => p.Owner == _player), 60);
        var platoon = _world.Platoons.FirstOrDefault(p => p.Owner == _player);
        Check("P forms a platoon of the selected units", platoon != null && platoon.Members.Count == ids.Count, $"{platoon?.Members.Count} of {ids.Count}");
        if (platoon == null)
            return;
        await Frames(6);
        Check("the selection is that platoon", _hud.Current.Platoons.Count == 1 && _hud.Current.Platoons[0].Id == platoon.Id, $"{_hud.Current.Platoons.Count} platoons selected");
        await Shot("card");

        var before = PlatoonInfo.Formation(platoon);
        PressAction(KeyActions.PlatoonFormation);
        await Frames(10);
        Check("K lays the platoon out in another shape", PlatoonInfo.Formation(platoon) != before, $"{before} → {PlatoonInfo.Formation(platoon)}");
        var layout = string.Join(",", platoon.Members.Select(m => $"{m.Dx}:{m.Dy}"));
        PressAction(KeyActions.PlatoonRotateLeft);
        await Frames(10);
        Check("[ turns it", string.Join(",", platoon.Members.Select(m => $"{m.Dx}:{m.Dy}")) != layout || platoon.Members.Count < 3);

        // The tab: Alt+C lists the platoons, a click on the tile selects the platoon.
        _selection.Select([]);
        await Frames(4);
        PressAction(KeyActions.PanelPlatoons);
        await Frames(6);
        var roster = _hud.Roster;
        Check("Alt+C shows the platoons tab", _hud.ActivePanel == HudPanel.Platoons && roster is { Visible: true }, $"{_hud.ActivePanel}");
        var tile = roster?.Tiles.FirstOrDefault();
        Check("the platoon has a tile", tile != null && roster!.TileOf(platoon.LeaderId) == tile);
        await Shot("tab");
        if (tile != null)
        {
            await ClickControl(tile);
            await Frames(4);
            Check("a click selects the whole platoon", _selection.SelectedIds.Order().SequenceEqual(ids.Order()), $"selected {Ids()}");
        }

        // Alt+1 and a click on a single member.
        _hud.ShowPanel(HudPanel.Selected);
        _selection.Select([]);
        await Frames(4);
        PressAction(KeyActions.SelectPlatoon(1));
        await Frames(4);
        Check("Alt+1 selects the first platoon", _selection.SelectedIds.Order().SequenceEqual(ids.Order()), $"selected {Ids()}");
        _selection.Select([ids[2]]);
        await Frames(4);
        Check("selecting one member selects the whole platoon", _selection.SelectedIds.Order().SequenceEqual(ids.Order()), $"selected {Ids()}");

        // Shift+\ dissolves it; the units stay selected.
        PressAction(KeyActions.PlatoonDispose);
        await Until(() => !_world.Platoons.Any(p => p.Owner == _player), 60);
        Check("Shift+\\ dissolves the platoon", !_world.Platoons.Any(p => p.Owner == _player));
        Check("the units stay selected", ids.All(_selection.SelectedIds.Contains), $"selected {Ids()}");
    }
}
