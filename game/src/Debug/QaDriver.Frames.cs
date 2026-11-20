using System.Globalization;
using Earth2150.Controls;
using Earth2150.Menu;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

public partial class QaDriver
{
    /// <summary>
    /// Building frames on the ground (issue #60): buildings put on the steepest free site near the base (one turned a
    /// quarter), on the shore and at the map's edge, selected and shot from close to the whole map; the frame on the water
    /// in both water styles, a unit standing on its line, the hover colours, the underground and back, a building taken
    /// over while selected (its view is replaced), and the anti-aliasing modes (the overlay meets the ground at the same
    /// depth).
    /// </summary>
    private async Task FramesScenario()
    {
        if (!await RequireGame())
            return;
        var heights = _world.Heights;
        var home = _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsStructure && u.IsAlive) ?? _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive);
        // The player's smallest building of four cells or more, else one of the build menu (a start with only units).
        var type = _world.Units.Where(u => u.Owner == _player && u is { IsStructure: true, IsAlive: true } && u.Stats.Works == WorksKind.None && u.Footprint.Count >= 4)
            .OrderBy(u => u.Footprint.Count).FirstOrDefault()?.TypeId;
        var blueprint = type != null
            ? RulesAdapter.BuildingBlueprint(type.Split('#')[0].Trim(), [])
            : HudCatalog.Buildings(_hud.Faction).Where(d => d.Stats.Works == WorksKind.None && d.Stats.Structure?.Shipyard != true)
                .Select(d => d.Blueprint).FirstOrDefault(b => LevelLoader.FootprintCells(b, 0, 0, 128).Count >= 4);
        type ??= blueprint;
        var frames = _view.Frames;
        if (blueprint == null || heights == null || frames == null)
        {
            Check("a building type of the player, the heights and the frames", false, $"blueprint {blueprint}, heights {heights != null}, frames {frames != null}, faction {_hud.Faction}");
            return;
        }
        var spawned = new List<Unit>();

        // The ground's span over the vertices of the footprint and one cell round it.
        int Span(IReadOnlyList<(int X, int Y)> footprint)
        {
            int low = int.MaxValue, high = int.MinValue;
            foreach (var (fx, fy) in footprint)
            {
                for (var dy = -1; dy <= 2; dy++)
                {
                    for (var dx = -1; dx <= 2; dx++)
                    {
                        if (!heights.InBounds(fx + dx, fy + dy))
                            continue;
                        low = Math.Min(low, heights[fx + dx, fy + dy]);
                        high = Math.Max(high, heights[fx + dx, fy + dy]);
                    }
                }
            }

            return high - low;
        }

        // Wet vertices of the footprint and the cells round it (one or two deep).
        int Wet(IReadOnlyList<(int X, int Y)> footprint, int round = 2)
        {
            var wet = 0;
            foreach (var (fx, fy) in footprint)
            {
                for (var dy = -round; dy <= round + 1; dy++)
                {
                    for (var dx = -round; dx <= round + 1; dx++)
                        wet += heights.InBounds(fx + dx, fy + dy) && heights.IsWet(fx + dx, fy + dy) ? 1 : 0;
                }
            }

            return wet;
        }

        Unit? Place(string name, int heading, IEnumerable<(int X, int Y)> cells, Func<IReadOnlyList<(int X, int Y)>, int> score)
        {
            (int X, int Y)? best = null;
            var bestScore = int.MinValue;
            foreach (var cell in cells)
            {
                var footprint = LevelLoader.FootprintCells(blueprint, cell.X, cell.Y, heading);
                // Dry land only: a bridge's deck over the water is passable, but no building stands on it.
                if (!footprint.All(f => _world.Nav.IsPassable(f.X, f.Y) && !_world.Nav.IsWater(f.X, f.Y) && !_world.Units.Any(u => u.IsAlive && (u.Position.Cell == f || u.Footprint.Contains(f)))) ||
                    spawned.Any(s => s.Footprint.Any(f => Math.Abs(f.X - cell.X) < 8 && Math.Abs(f.Y - cell.Y) < 8)))
                    continue;
                var value = score(footprint);
                if (value > bestScore)
                {
                    bestScore = value;
                    best = cell;
                }
            }

            if (best is not { } site)
            {
                GD.Print($"QA NOTE frames: no site for the {name} building");
                return null;
            }

            var unit = _world.SpawnStructure(blueprint, _player, site, LevelLoader.SimHeading(heading), RulesAdapter.ForBlueprint(blueprint),
                LevelLoader.FootprintCells(blueprint, site.X, site.Y, heading));
            spawned.Add(unit);
            GD.Print($"QA NOTE frames: {name}: {type} heading {heading} at {site}, height span {Span(unit.Footprint)}, wet vertices {Wet(unit.Footprint)}");
            return unit;
        }

        // Near the player's base, or the middle of the map when the player has nothing yet.
        var near = FreeCells(home?.Position.Cell ?? (_world.Nav.Width / 2, _world.Nav.Height / 2), 600, 4);
        var slope = Place("slope", 128, near, Span);
        var turned = Place("turned", 192, near, Span);
        var everywhere = new List<(int X, int Y)>();
        for (var y = 0; y < _world.Nav.Height; y++)
        {
            for (var x = 0; x < _world.Nav.Width; x++)
                everywhere.Add((x, y));
        }

        // A shipyard on the shore, its dock over the water (as the naval scenario finds the site).
        Unit? shore = null;
        var yard = HudCatalog.Buildings(_hud.Faction).FirstOrDefault(d => d.Stats.Structure?.Shipyard == true);
        if (yard != null && Constructor() is { } builder && ShoreSite(yard, builder) is { } coast)
        {
            var cells = LevelLoader.FootprintCells(yard.Blueprint, coast.X, coast.Y, coast.Heading);
            shore = _world.SpawnStructure(yard.Blueprint, _player, (coast.X, coast.Y), LevelLoader.SimHeading(coast.Heading), yard.Stats, cells);
            spawned.Add(shore);
            GD.Print($"QA NOTE frames: shore: {yard.Type} heading {coast.Heading} at ({coast.X}, {coast.Y}), {cells.Count(c => _world.Nav.IsWater(c.X, c.Y))} of {cells.Count} cells over water");
        }

        // Without a shipyard site (lava): a building as close to the liquid as it may stand.
        shore ??= Place("shore", 128, everywhere, f => Wet(f, 1) * 1000 - Span(f));
        var edge = Place("edge", 128, everywhere,
            f => -f.Min(c => Math.Min(Math.Min(c.X, c.Y), Math.Min(_world.Nav.Width - 1 - c.X, _world.Nav.Height - 1 - c.Y))) * 100 - Wet(f));
        Check("buildings on a slope", slope != null && turned != null);
        await Frames(10);

        async Task Views(Unit building, string name, (float Distance, float Yaw)[] views)
        {
            foreach (var (distance, yaw) in views)
            {
                _camera.RestoreView((_view.ToWorld(building.Position, building.Layer, 0f), distance, yaw, 0f));
                await Frames(20);
                await Shot(string.Create(CultureInfo.InvariantCulture, $"{name}_d{distance:0}_y{yaw * 10:0}"));
            }
        }

        foreach (var (building, name) in new[] { (slope, "slope"), (turned, "turned") })
        {
            if (building == null)
                continue;
            _selection.Select([building.Id]);
            await Frames(4);
            Check($"{name}: one frame on the ground", frames.Count == 1 && frames.Covered > 0, $"{frames.Count} frames, {frames.Covered} meshes");
            await Views(building, name, [(12f, 0f), (12f, 2.4f), (24f, 0.8f), (60f, 0f), (150f, 0f), (320f, 0f)]);
        }

        // The ground changed next to a selected building (as a trench or flattening order rebuilds the terrain): the frame
        // follows the new ground at once. A trench a cell deep along the west side and the ground raised along the east.
        if (slope != null && GetTree().CurrentScene?.GetNodeOrNull<TerrainRenderer>("Terrain") is { } terrain)
        {
            _selection.Select([slope.Id]);
            int fx0 = slope.Footprint.Min(c => c.X), fx1 = slope.Footprint.Max(c => c.X) + 1;
            int fy0 = slope.Footprint.Min(c => c.Y) - 2, fy1 = slope.Footprint.Max(c => c.Y) + 3;
            terrain.SetHeights(fx0 - 2, fy0, fx0, fy1, (x, y) => terrain.VertexHeight(x, y) - 1f);
            terrain.SetHeights(fx1, fy0, fx1 + 2, fy1, (x, y) => terrain.VertexHeight(x, y) + 0.6f);
            terrain.RebuildStaleChunks();
            await Frames(4);
            Check("ground changed: still one frame", frames.Count == 1 && frames.Covered > 0, $"{frames.Count} frames, {frames.Covered} meshes");
            await Views(slope, "dug", [(12f, 0f), (12f, 2.4f)]);
        }

        // On the water: the line on the surface (and not again on the bed below it), in both water styles.
        if (shore != null)
        {
            _selection.Select([shore.Id]);
            var modern = GameSettings.NewWater;
            foreach (var style in new[] { false, true })
            {
                GameSettings.NewWater = style;
                WaterStyle.Refresh();
                await Frames(6);
                // The water's own mesh is covered too (again after its material was replaced by the switch).
                Check($"shore, {(style ? "modern" : "classic")} water: one frame", frames.Count == 1 && frames.CoveredLiquid > 0,
                    $"{frames.Count} frames, {frames.Covered} meshes, {frames.CoveredLiquid} of the liquid");
                await Views(shore, style ? "shore_modern" : "shore_classic", [(10f, 0f), (10f, 3.1f), (26f, 1.6f)]);
            }

            GameSettings.NewWater = modern;
            WaterStyle.Refresh();
        }

        if (edge != null)
        {
            _selection.Select([edge.Id]);
            await Frames(4);
            Check("edge: one frame", frames.Count == 1 && frames.Covered > 0, $"{frames.Count} frames, {frames.Covered} meshes");
            await Views(edge, "edge", [(12f, 0f), (12f, 3.1f), (30f, 0.8f)]);
        }

        if (slope == null)
            return;

        // A unit standing on the frame's line covers it (the frame never paints over it).
        var types = CombatBlueprints(_hud.Faction);
        if (types.Count > 0)
        {
            var (fx, fy) = slope.Footprint.OrderBy(c => c.X).ThenBy(c => c.Y).First();
            var tank = _world.SpawnUnit(types[0], _player, FixVec2.CellCenter(fx - 1, fy), 0, RulesAdapter.ForBlueprint(types[0]));
            _selection.Select([slope.Id]);
            await Frames(10);
            await Views(slope, "unit_on_line", [(8f, 1.6f), (8f, 0.6f)]);
            // The unit's own ring (SelectionRing, the same line and glow) next to the frame.
            _selection.Select([slope.Id, tank.Id]);
            await Frames(4);
            await Views(slope, "unit_ring", [(8f, 1.6f)]);
        }

        // Hover: faint when only hovered, the selected colour wins.
        var view = _view.ViewOf(slope.Id);
        if (view != null)
        {
            _selection.Select([]);
            await Frames(2);
            view.SetHovered(true);
            await Frames(2);
            Check("hovered: a faint frame", frames.ColorOf(view) is { A: < 0.5f } && frames.Count == 1, $"{frames.ColorOf(view)}");
            await Views(slope, "hovered", [(12f, 2.4f)]);
            _selection.Select([slope.Id]);
            await Frames(2);
            Check("selected over hovered: the full frame", frames.ColorOf(view) is { A: > 0.99f }, $"{frames.ColorOf(view)}");
            view.SetHovered(false);
            await Frames(2);
        }

        // The underground hides the surface's frames and they are back on return, without a new click.
        if (LayerView.Active != null)
        {
            Key(InputBindings.PrimaryKey(KeyActions.ToggleLayer));
            var down = await Until(() => LayerView.IsUnderground, 60);
            await Frames(4);
            Check("underground: no surface frame", down && frames.Count == 0, $"{frames.Count}");
            Key(InputBindings.PrimaryKey(KeyActions.ToggleLayer));
            var up = await Until(() => !LayerView.IsUnderground, 60);
            await Frames(4);
            Check("back on the surface: the frame again", up && frames.Count == 1, $"{frames.Count}");
        }

        // Taken over while selected: the view is replaced and its frame comes back where the building stands.
        _selection.Select([slope.Id]);
        await Frames(2);
        var enemy = _world.Players.Select(p => p.Id).FirstOrDefault(p => p != _player);
        _world.Capture(slope, enemy);
        await Frames(6);
        var replaced = _view.ViewOf(slope.Id);
        Check("taken over: the replaced view keeps its frame", replaced != null && replaced != view && frames.ColorOf(replaced) != null && frames.Count == 1,
            $"view replaced {replaced != view}, frames {frames.Count}");
        await Views(slope, "taken_over", [(12f, 2.4f)]);

        // The anti-aliasing modes, three frames apart each: a flicker would show as a difference between them.
        _world.Capture(slope, _player);
        await Frames(6);
        _selection.Select([slope.Id]);
        var before = GameSettings.AntiAliasing;
        foreach (var mode in new[] { AntiAliasingMode.Taa, AntiAliasingMode.Off, AntiAliasingMode.Msaa8xSmaa })
        {
            GameSettings.AntiAliasing = mode;
            GameSettings.ApplyRendering();
            _camera.RestoreView((_view.ToWorld(slope.Position, slope.Layer, 0f), 9f, 2.4f, 0f));
            await Frames(30);
            for (var k = 0; k < 3; k++)
            {
                await Shot($"aa_{mode}_{k}");
                await Frames(3);
            }
        }

        GameSettings.AntiAliasing = before;
        GameSettings.ApplyRendering();
        _selection.Select([]);
        await Frames(3);
        Check("nothing selected: the overlay is off every mesh", frames.Count == 0 && frames.Covered == 0);
        await FramesCost(slope, blueprint);
    }

    /// <summary>
    /// GPU time per frame with no building, one and about forty selected (a base built up round the first), close up
    /// with the ground filling the screen and at whole-map zoom; prints QA PERF lines (medians of alternating rounds).
    /// </summary>
    private async Task FramesCost(Unit first, string blueprint)
    {
        var buildings = new List<Unit> { first };
        foreach (var cell in FreeCells(first.Position.Cell, 2000, 3))
        {
            if (buildings.Count >= 40)
                break;
            var footprint = LevelLoader.FootprintCells(blueprint, cell.X, cell.Y, 128);
            if (footprint.All(f => _world.Nav.IsPassable(f.X, f.Y) && !_world.Nav.IsWater(f.X, f.Y) && !_world.Units.Any(u => u.IsAlive && (u.Position.Cell == f || u.Footprint.Contains(f)))))
                buildings.Add(_world.SpawnStructure(blueprint, _player, cell, LevelLoader.SimHeading(128), RulesAdapter.ForBlueprint(blueprint), footprint));
        }

        var rid = GetViewport().GetViewportRid();
        RenderingServer.ViewportSetMeasureRenderTime(rid, true);
        var focus = _view.ToWorld(first.Position, first.Layer, 0f);
        var sets = new (string Name, int[] Ids)[] { ("none", []), ("one", [first.Id]), ($"{buildings.Count}", buildings.Select(b => b.Id).ToArray()) };
        foreach (var distance in new[] { 14f, 320f })
        {
            var samples = sets.Select(_ => new List<double>()).ToArray();
            for (var round = 0; round < 4; round++)
            {
                for (var k = 0; k < sets.Length; k++)
                {
                    _selection.Select(sets[k].Ids);
                    _camera.RestoreView((focus, distance, 0.6f, 0f));
                    await Frames(30);
                    for (var n = 0; n < 60; n++)
                    {
                        await Frames(1);
                        samples[k].Add(RenderingServer.ViewportGetMeasuredRenderTimeGpu(rid));
                    }
                }
            }

            for (var k = 0; k < sets.Length; k++)
            {
                samples[k].Sort();
                GD.Print(string.Create(CultureInfo.InvariantCulture,
                    $"QA PERF frames: distance {distance:0}, {sets[k].Name} selected: GPU {samples[k][samples[k].Count / 2]:0.000} ms median, {samples[k][samples[k].Count * 9 / 10]:0.000} ms p90"));
            }
        }

        RenderingServer.ViewportSetMeasureRenderTime(rid, false);
        await Shot("cost_base");
        _selection.Select([]);
    }
}
