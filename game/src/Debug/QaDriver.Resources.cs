using Earth2150.Menu;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "resources" (start with <c>--level=_Skirmish8 --player=N --ai=off</c>): the original's ore glints on the
/// explored field at home and none on unexplored fields, the minimap's ore marks, the option switching both off and on
/// again (live), the mine placement's catchment with its ore label (ED mine, LC mining refinery; UCS has no mine),
/// fewer glints after mining at home, and the last seen amount on a field out of sight (a scout explores it and
/// leaves, then it is mined). Shots: resources_close, resources_far, resources_option_off, resources_mine_placement,
/// resources_mined.
/// </summary>
public partial class QaDriver
{
    private async Task ResourcesScenario()
    {
        if (!await RequireGame())
            return;
        if (LayerView.IsUnderground)
        {
            Key(Controls.InputBindings.PrimaryKey(Controls.KeyActions.ToggleLayer));
            await Until(() => !LayerView.IsUnderground, 60);
        }

        var ore = _view.Ore;
        Check("ore deposits presenter", ore != null && OreDeposits.Enabled);
        if (ore == null)
            return;
        await Frames(10);
        Check("glints on the terrain", ore.OnTerrain && ore.Strength >= 1f, $"strength {ore.Strength:0.00}, on terrain {ore.OnTerrain}");

        int width = _world.Resources.Width, height = _world.Resources.Height;
        var oreCells = new List<(int X, int Y)>();
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (_world.Resources[x, y] > 0)
                    oreCells.Add((x, y));
            }
        }

        // The field at home: the explored cell with the most ore around it, nearest to the base.
        var home = Home().Cell;
        int Around((int X, int Y) c) => MineCatchment.Ore((x, y) => _world.Resources[x, y], c.X, c.Y, width, height);
        var known = oreCells.Where(c => _world.IsCellVisible(_player, c.X, c.Y)).ToList();
        Check("an ore field in sight at the start", known.Count > 0, $"{oreCells.Count} ore cells, {known.Count} in sight");
        if (known.Count == 0)
            return;
        var field = known.OrderBy(c => Math.Abs(c.X - home.X) + Math.Abs(c.Y - home.Y) - Around(c) / 100).First();
        Check("explored field shows its ore", known.All(c => ore.ShownOre(c.X, c.Y) == Math.Min(_world.Resources[c.X, c.Y], 255)),
            $"field at {field}, {Around(field)} ore around it, shown {ore.ShownOre(field.X, field.Y)}");
        var unexplored = oreCells.Where(c => !_world.IsExplored(_player, c.X, c.Y)).ToList();
        Check("no glints in unexplored fog", unexplored.Count > 0 && unexplored.All(c => ore.ShownOre(c.X, c.Y) == 0), $"{unexplored.Count} unexplored ore cells");
        var marked = oreCells.Count(c => OreGlint.OnMinimap(ore.ShownOre(c.X, c.Y)));
        Check("minimap marks the rich explored cells", ore.MinimapOverlay != null && ore.MinimapCells() == marked && marked > 0, $"{ore.MinimapCells()} marked, {marked} expected");

        LookCell(field.X, field.Y, 14);
        await Frames(30);
        await Shot("close");
        LookCell(field.X, field.Y, 110);
        await Frames(30);
        await Shot("far");

        // The option: off hides the glints and the minimap marks (live), on brings them back.
        GameSettings.OreDeposits = false;
        await Frames(30);
        Check("option off hides the glints", ore.Strength == 0f && !ore.OnTerrain && ore.MinimapOverlay == null, $"strength {ore.Strength:0.00}");
        LookCell(field.X, field.Y, 14);
        await Frames(10);
        await Shot("option_off");
        GameSettings.OreDeposits = true;
        await Frames(30);
        Check("option on shows them again", ore.Strength >= 1f && ore.OnTerrain && ore.MinimapOverlay != null);

        // Mine placement: the catchment and its ore.
        var mine = HudCatalog.Buildings(_hud.Faction).FirstOrDefault(d => MineCatchment.Applies(d.Stats.Structure));
        if (mine == null)
        {
            GD.Print($"QA NOTE {_scenario}: {_hud.Faction} has no mine (UCS harvesters dig the ore themselves)");
        }
        else if (Constructor() is { } builder)
        {
            _world.SetMoney(_player, 500000);
            foreach (var r in mine.Stats.RequiredResearch)
                _world.GrantResearch(_player, r);
            _selection.Select([builder.Id]);
            await Frames(2);
            _hud.BeginPlacement(mine);
            await Frames(2);
            // At the field's richest spot.
            var site = known.OrderByDescending(Around).First();
            _hud.Ghost.MoveTo(site.X, site.Y);
            await Frames(2);
            var expected = MineCatchment.Ore((x, y) => ore.ShownOre(x, y), site.X, site.Y, width, height);
            var credits = MineCatchment.Credits(mine.Stats.Structure!.Role, expected);
            var ghost = _hud.Ghost;
            Check("placement shows the mine's catchment", _hud.Mode == HudMode.Place && ghost.ShowsCatchment && ghost.CatchmentCells == 49 && ghost.CatchmentOre == expected && expected > 0,
                $"{mine.Type} at {site}: {ghost.CatchmentCells} cells, ore {ghost.CatchmentOre} of {expected}");
            Check("the ghost's label names the ore's worth", ghost.CatchmentText.Contains(HudStyle.Number(credits)), $"\"{ghost.CatchmentText}\", {credits} CR");
            LookCell(site.X, site.Y, 18);
            await Frames(30);
            await Shot("mine_placement");
            // Away from any ore: the label says so.
            var bare = FreeCellNear(home, 3);
            for (var r = 4; r < 40 && MineCatchment.Ore((x, y) => _world.Resources[x, y], bare.X, bare.Y, width, height) > 0; r += 3)
                bare = FreeCellNear(home, r);
            ghost.MoveTo(bare.X, bare.Y);
            await Frames(2);
            Check("no ore in reach", ghost.CatchmentOre == 0 && ghost.CatchmentText == Core.UiText.L("Keine Rohstoffe in Reichweite"), $"{bare}: \"{ghost.CatchmentText}\"");
            await CancelMode();
        }
        else
        {
            Check("a constructor for the mine", false);
        }

        // Mined in sight: fewer and smaller glints.
        var before = ore.ShownTotals();
        _world.Resources.Take(field.X, field.Y, 2, 2500);
        await Frames(10);
        var after = ore.ShownTotals();
        Check("fewer glints after mining", after.Cells < before.Cells && after.Ore < before.Ore, $"cells {before.Cells} → {after.Cells}, ore {before.Ore} → {after.Ore}");
        LookCell(field.X, field.Y, 14);
        await Frames(20);
        await Shot("mined");

        // A field explored by a scout, then left: mining there stays unseen (the last seen amount is shown).
        var far = unexplored.OrderBy(c => Math.Abs(c.X - home.X) + Math.Abs(c.Y - home.Y)).FirstOrDefault(c => _world.Resources[c.X, c.Y] >= 100);
        if (far != default && CombatBlueprints(_hud.Faction).FirstOrDefault() is { } type)
        {
            var (sx, sy) = FreeCellNear(far, 2);
            var scout = _world.SpawnUnit(type, _player, FixVec2.CellCenter(sx, sy), 0, RulesAdapter.ForBlueprint(type));
            await FastForward(() => _world.IsCellVisible(_player, far.X, far.Y) && ore.ShownOre(far.X, far.Y) > 0, 5);
            var seen = ore.ShownOre(far.X, far.Y);
            Check("scouted field shows its ore", seen == Math.Min(_world.Resources[far.X, far.Y], 255), $"{far}: shown {seen}, live {_world.Resources[far.X, far.Y]}");
            _world.ScriptRemoveUnit(scout.Id);
            await FastForward(() => !_world.IsCellVisible(_player, far.X, far.Y), 5);
            _world.Resources.Take(far.X, far.Y, 0, 60);
            await Frames(10);
            Check("out of sight the last seen ore stays", !_world.IsCellVisible(_player, far.X, far.Y) && _world.IsExplored(_player, far.X, far.Y) &&
                ore.ShownOre(far.X, far.Y) == seen && _world.Resources[far.X, far.Y] < seen, $"shown {ore.ShownOre(far.X, far.Y)}, live {_world.Resources[far.X, far.Y]}");
        }
        else
        {
            Check("a far field to scout", false, $"{unexplored.Count} unexplored cells");
        }
    }
}
