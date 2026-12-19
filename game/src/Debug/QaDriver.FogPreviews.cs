using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// The last part of the QA scenario "fog": the placement previews judge by what the player has seen (Simulation.SiteKnowledge). On
/// explored ground out of sight an enemy building goes up: the ghost and the wall's preview still call the place free while the
/// simulation's own rule refuses it; the building comes into sight and they refuse it, also out of sight again and after it was torn
/// down there, as the screen keeps the building. With the fog off the ghost judges by the map as it is, and looking without it teaches
/// nothing: back on, the place is still refused as the screen still shows the building; seen again, it is free. A site never explored is
/// refused with its own reason.
/// </summary>
public partial class QaDriver
{
    /// <summary>
    /// Shows the player the land around a site a scenario picked by the simulation's own rule, as a scout would: the previews refuse
    /// land never explored.
    /// </summary>
    private async Task Explore((int X, int Y) cell, int radius)
    {
        _world.ScriptShowArea(1 << _player, cell.X, cell.Y, radius);
        await FastForward(() => _world.IsCellVisible(_player, cell.X, cell.Y), 2);
        await Frames(2);
    }

    private async Task PreviewsOutOfSight(Unit enemyBuilding, string scoutType)
    {
        // A building of one or a few cells, no shipyard, whose ghost needs no builder here: the ghost is driven by hand.
        var design = HudCatalog.Buildings(_hud.Faction).Where(b => b.Stats.Structure is { Shipyard: false, Role: not StructureRole.TunnelEntrance })
            .OrderBy(b => LevelLoader.FootprintCells(b.Blueprint, 0, 0, 128).Count).First();
        // The side's wall for the line preview: the builders' own, LC's laser fence.
        var wall = _world.Units.Select(u => u.Owner == _player ? u.Stats.Builder?.Wall : null).FirstOrDefault(w => w != null) ?? "LCLASERWALL";
        var (sx, sy) = FreeCellNear(enemyBuilding.Position.Cell, 4);
        var scout = _world.SpawnUnit(scoutType, _player, FixVec2.CellCenter(sx, sy), 0, RulesAdapter.ForBlueprint(scoutType));
        await FastForward(() => _world.IsCellVisible(_player, sx, sy), 5);
        _world.ScriptRemoveUnit(scout.Id);
        await FastForward(() => !_world.IsCellVisible(_player, sx, sy), 5);
        await Frames(3);

        var ghost = _hud.Ghost;
        ghost.Begin(design, _player);
        try
        {
            (int X, int Y)? found = null;
            for (var r = 1; r <= 24 && found == null; r++)
            {
                for (var dy = -r; dy <= r && found == null; dy++)
                {
                    for (var dx = -r; dx <= r && found == null; dx++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r || _world.IsCellVisible(_player, sx + dx, sy + dy))
                            continue;
                        ghost.MoveTo(sx + dx, sy + dy, force: true);
                        if (ghost.Valid && LiveProblem() == null && ghost.Footprint.All(c => !_world.IsCellVisible(_player, c.X, c.Y)))
                            found = (sx + dx, sy + dy);
                    }
                }
            }

            Check("a free site on explored ground out of sight", found != null, $"{design.Blueprint}, {wall}, around {(sx, sy)}");
            if (found is not { } site)
                return;

            // Put up out of sight.
            var house = _world.SpawnStructure(design.Blueprint, enemyBuilding.Owner, site, LevelLoader.SimHeading(ghost.MisHeading), design.Stats, ghost.Footprint.ToList());
            await FastForward(() => false, 0.5);
            ghost.MoveTo(site.X, site.Y, force: true);
            Check("a building put up out of sight does not turn the ghost red", ghost.Valid && LiveProblem() != null && !_world.IsVisibleTo(_player, house) && Free(),
                $"ghost {ghost.SiteProblem ?? "ok"}, the order's rule {LiveProblem() ?? "ok"}, the wall's cell free {Free()}");

            // Seen, left, torn down.
            _world.ScriptShowArea(1 << _player, site.X, site.Y, 2);
            await FastForward(() => _world.IsVisibleTo(_player, house), 5);
            await Frames(3);
            ghost.MoveTo(site.X, site.Y, force: true);
            Check("seen, it blocks the site", !ghost.Valid && !Free(), ghost.SiteProblem ?? "ok");
            _world.ScriptHideArea(1 << _player, site.X, site.Y);
            await FastForward(() => !_world.IsVisibleTo(_player, house), 5);
            _world.ScriptRemoveUnit(house.Id);
            await FastForward(() => false, 0.5);
            ghost.MoveTo(site.X, site.Y, force: true);
            Check("torn down out of sight, it still blocks the site as last seen", !ghost.Valid && !Free() && LiveProblem() == null && _view.ViewOf(house.Id) is { Ghost: true, Visible: true },
                $"ghost {ghost.SiteProblem ?? "ok"}, the order's rule {LiveProblem() ?? "ok"}, remembered on the screen {_view.ViewOf(house.Id) != null}");

            // The fog off: the map as it is. Back on, nothing was learnt meanwhile (World.SimulationView.Remember): seen again, it is free.
            FogOfWar.Enabled = false;
            await Frames(3);
            ghost.MoveTo(site.X, site.Y, force: true);
            var live = ghost.Valid && _hud.KnownSites == null;
            FogOfWar.Enabled = true;
            await Frames(3);
            ghost.MoveTo(site.X, site.Y, force: true);
            var kept = !ghost.Valid && _view.ViewOf(house.Id) is { Ghost: true, Visible: true };
            _world.ScriptShowArea(1 << _player, site.X, site.Y, 2);
            await FastForward(() => _world.IsCellVisible(_player, site.X, site.Y), 5);
            await Frames(3);
            ghost.MoveTo(site.X, site.Y, force: true);
            Check("without the fog the ghost judges by the map as it is, and learns nothing from it", live && kept && ghost.Valid && _view.ViewOf(house.Id) == null,
                $"fog off {live}, on again kept as the screen {kept}, seen again {ghost.SiteProblem ?? "ok"}");
            _world.ScriptHideArea(1 << _player, site.X, site.Y);

            // Land never explored.
            (int X, int Y)? mist = null;
            for (var y = 4; y < _world.Nav.Height - 4 && mist == null; y++)
            {
                for (var x = 4; x < _world.Nav.Width - 4 && mist == null; x++)
                {
                    if (_world.IsExplored(_player, x, y))
                        continue;
                    ghost.MoveTo(x, y, force: true);
                    if (LiveProblem() == null)
                        mist = (x, y);
                }
            }

            Check("a site never explored is refused", mist != null && !ghost.Valid && ghost.SiteProblem == "unexplored",
                mist is { } m ? $"{m}: ghost {ghost.SiteProblem ?? "ok"}, the order's rule {LiveProblem() ?? "ok"}" : "no unexplored site");

            bool Free() => _world.PlanWall(_player, site, site, wall, _hud.KnownSites).Pieces is [{ Valid: true }];
        }
        finally
        {
            FogOfWar.Enabled = true; // the scenario runs with the fog on; an early return or a failed wait must not leave it off
            ghost.End();
        }

        string? LiveProblem() => _world.SiteProblem(design.Stats, ghost.Footprint, LevelLoader.SimHeading(ghost.MisHeading), ghost.Anchor);
    }
}
