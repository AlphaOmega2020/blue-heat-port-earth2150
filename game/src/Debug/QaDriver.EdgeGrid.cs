using Earth2150.Controls;
using Earth2150.Formats.Lnd;
using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "edgegrid": the original's edge grid (UI.EdgeGridOverlay). Alt+G held shows it, as in the original; releasing
/// Alt hides it although G is still down; G alone does not show it; the minimap's „Wege“ switch keeps it on. The HUD's own per-frame
/// path brings the grid up to date (the QA pauses the world, lets a few frames pass and asserts the player's copy is on the vision's
/// current version; it forces nothing). With the fog on the player's copy (<see cref="EdgeGridMemory"/>) holds, for every cell in sight,
/// what the cell shows now and, out of sight, only explored cells. The quads drawn over the whole layer are one for each non-empty mask
/// of <see cref="EdgeGridMasks"/> (from the copy with the fog on, from the live grid without), and wherever every cell of a step is in
/// sight (always without fog) the arrow is exactly the simulation's own rule (<see cref="SimWorld.CanStepTo"/>, compared here
/// directly) except under a laser beam the player does not see. The built chunk meshes are read back and each quad must sit on its
/// cell in the surface of its mask's frame, at the heights of the ground as the terrain's mesh draws it (read back from the terrain's
/// chunk; a bridge deck's centre height on a deck cell), split along the diagonal the terrain's mesh splits its cell by (read from the
/// chunk's index order), with the north quad's or the turned quad's texture coordinates, and every frame has as many quads as the masks
/// ask for; showing it changes no state, gives no order and allocates nothing while nothing changes; a change out of the player's sight
/// builds no mesh. A unit of the player walks away and back, and the ground it saw at the far end keeps its arrows as last seen.
/// Underground it shows the tunnels' grid (with the fog lifted for the picture, as nothing underground is seen at first). Screenshots:
/// edgegrid_surface, edgegrid_remembered, edgegrid_underground.
/// </summary>
public partial class QaDriver
{
    private async Task EdgeGridScenario()
    {
        if (!await RequireGame())
            return;
        await Frames(10);
        Check("edge grid hidden at the start", !_hud.EdgeGridShown && _hud.EdgeGrid is { Visible: false });
        Check("„Wege“ switch on the minimap", _hud.EdgeGridButton is { } b && b.IsVisibleInTree(), _hud.EdgeGridButton switch { null => "none", { Visible: false } => "hidden", _ => "" });
        if (BuildAnchor() is { } anchor)
            Look(anchor, 26);
        await Frames(10);

        // Alt+G held, as the original's 0x483C70 tests it: key and modifier down.
        var orders = _orders.Count;
        HoldKey(Godot.Key.Alt, true);
        HoldKey(Godot.Key.G, true, alt: true);
        await Frames(5);
        var grid = _hud.EdgeGrid;
        Check("Alt+G held shows the grid", _hud.EdgeGridShown && grid is { Visible: true });
        if (grid != null)
        {
            await CheckEdgeGridAfterHud(grid, SimWorld.SurfaceLayer, requireQuads: true);
            CheckEdgeGridChangesNothing(grid);
        }

        await Shot("surface");
        Check("holding gives no order", _orders.Count == orders, OrderNames());

        // Alt released first: hidden at once, as in the original (both keys are tested every frame).
        HoldKey(Godot.Key.Alt, false);
        await Frames(3);
        Check("Alt released hides the grid", !_hud.EdgeGridShown && grid is { Visible: false });
        HoldKey(Godot.Key.G, false);
        await Frames(3);
        HoldKey(Godot.Key.G, true); // G alone, from a released state
        await Frames(3);
        Check("G alone does not show it", !_hud.EdgeGridShown);
        HoldKey(Godot.Key.G, false);
        await Frames(3);
        if (_hud.DesignerOpen) // G is also the designer's key where a factory is selected
            Key(Godot.Key.Escape);

        // The minimap's switch keeps it on.
        await ClickControl(_hud.EdgeGridButton);
        await Frames(30);
        Check("„Wege“ keeps the grid on", _hud.EdgeGridShown && _hud.EdgeGridButton is { ButtonPressed: true });
        if (grid != null)
            await CheckEdgeGridRemembers(grid);

        // Underground: the tunnels' grid.
        if (LayerView.Active is { } layers)
        {
            Key(InputBindings.PrimaryKey(KeyActions.ToggleLayer));
            Check("U switches to the underground", await Until(() => LayerView.IsUnderground, 60));
            layers.SetUnderground(true, instant: true); // ends the dip to black, for the screenshot
            var tunnel = FindTunnelCell();
            Check("a tunnel cell with a tunnel cell east of it to show the underground grid on", tunnel != null,
                tunnel is { } found ? $"cell ({found.X}, {found.Y})" : "none in this level's underground (the scenario runs on _Skirmish8)");
            if (tunnel is { } t)
                LookCell(t.X, t.Y, 26);
            await Frames(40);
            CheckSurfaceUnitsStayShownOnTheirLayer();
            if (grid != null)
            {
                Check("underground grid drawn for the underground layer", grid.Layer == SimWorld.UndergroundLayer, $"layer {grid.Layer}");
                // Fogged whatever the launch said.
                var fog = FogOfWar.Enabled;
                FogOfWar.Enabled = true;
                Check("the fog is on for the fogged underground pass", _hud.EdgeGridFogPlayer >= 0, $"fog player {_hud.EdgeGridFogPlayer}");
                await CheckEdgeGridAfterHud(grid, SimWorld.UndergroundLayer, requireQuads: false);

                // Nothing underground may have been seen yet: the fog lifted shows the tunnels' arrows, for the picture and the count.
                FogOfWar.Enabled = false;
                await CheckEdgeGridAfterHud(grid, SimWorld.UndergroundLayer, requireQuads: true); // the tunnel cell above: quads must be drawn
                await Shot("underground");
                FogOfWar.Enabled = fog;
            }

            layers.SetUnderground(false, instant: true);
            await Frames(10);
        }
        else
        {
            Check("the layer view exists to show the underground grid", false, "no LayerView.Active");
        }

        await ClickControl(_hud.EdgeGridButton);
        await Frames(5);
        Check("„Wege“ off hides the grid", !_hud.EdgeGridShown && _hud.EdgeGridButton is { ButtonPressed: false });
    }

    /// <summary>
    /// The player's copy at work, with the fog on: one of the player's ground units walks away and back, so the ground it saw at the far
    /// end leaves sight, and arrows stay drawn there as last seen (checked against the masks and the mesh as everywhere else); then a
    /// change there builds nothing (<see cref="CheckEdgeGridChangeOutOfSight"/>).
    /// </summary>
    private async Task CheckEdgeGridRemembers(EdgeGridOverlay grid)
    {
        var player = _hud.EdgeGridFogPlayer;
        if (player < 0)
        {
            GD.Print("QA NOTE edgegrid: cells out of sight keep their arrows as last seen: not checked, the fog is off");
            CheckEdgeGridChangeOutOfSight(grid); // its own note
            return;
        }

        var nav = _world.Nav;
        var vision = _world.VisionFor(SimWorld.SurfaceLayer);
        var scout = _world.Units.FirstOrDefault(u => u.Owner == player && u.IsAlive && !u.IsStructure && u.Layer == SimWorld.SurfaceLayer &&
                                                     u.Stats.Movement == MovementClass.Ground && u.Stats.Speed > Simulation.Math.Fix.Zero);
        if (scout == null)
        {
            Check("a ground unit of the player to walk away with", false, "none");
            return;
        }

        // The open cell farthest from the start within 24 cells in one of eight directions.
        var (sx, sy) = scout.Position.Cell;
        (int X, int Y)? target = null;
        for (var reach = 24; reach >= 8 && target == null; reach -= 4)
        {
            foreach (var (dx, dy) in new (int, int)[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, -1), (1, -1), (-1, 1) })
            {
                int tx = sx + dx * reach, ty = sy + dy * reach;
                if (nav.InBounds(tx, ty) && nav.IsPassable(tx, ty, MovementClass.Ground))
                {
                    target = (tx, ty);
                    break;
                }
            }
        }

        if (target is not { } goal)
        {
            Check("an open cell for the scout to walk to", false, $"none around ({sx}, {sy})");
            return;
        }

        // Out to the far cell: the ground around it comes into sight (around the start the player's buildings keep everything in sight).
        _world.Issue(new MoveCommand(player, [scout.Id], goal.X, goal.Y));
        await Until(() => Math.Abs(scout.Position.Cell.X - goal.X) + Math.Abs(scout.Position.Cell.Y - goal.Y) <= 2 || !scout.IsAlive, 1800);

        // The masks (both quads) of the cells in sight there, taken from the copy: only cells whose eight neighbours are in sight too, so
        // every cell a mask reads is known and none can be seen for the first time (which would add arrows) later.
        var memory = grid.MemoryFor(SimWorld.SurfaceLayer);
        var recorded = new bool[nav.Width * nav.Height];
        var northBefore = new int[recorded.Length];
        var southBefore = new int[recorded.Length];
        var count = RecordEdgeGridMasks(memory, vision, player, recorded, northBefore, southBefore);

        // And back to the start: the ground around the far cell leaves sight.
        _world.Issue(new MoveCommand(player, [scout.Id], sx, sy));
        await Until(() => Math.Abs(scout.Position.Cell.X - sx) + Math.Abs(scout.Position.Cell.Y - sy) <= 2 || !scout.IsAlive, 1800);
        await CheckEdgeGridAfterHud(grid, SimWorld.SurfaceLayer, requireQuads: true);
        // Every recorded cell that left sight (with its neighbours) must show exactly the masks it had, whatever the world did meanwhile.
        var (outOfSight, changed) = CompareEdgeGridMasks(memory, vision, player, recorded, northBefore, southBefore);
        Check("cells out of sight keep their arrows as last seen", outOfSight > 0 && changed == 0,
            $"{changed} of {outOfSight} recorded cells out of sight now ({count} recorded in sight at ({goal.X}, {goal.Y})) show other arrows; the scout back from there to ({sx}, {sy}), now at {scout.Position.Cell}");
        CheckEdgeGridChangeOutOfSight(grid);
        LookCell(goal.X, goal.Y, 40);
        await Frames(10);
        await Shot("remembered");
    }

    /// <summary>
    /// Records the masks (both quads) the player's copy gives the cells whose own and eight neighbouring cells are all in sight now (so every
    /// cell a mask reads is known and none can be seen for the first time later, which would add arrows); returns how many.
    /// </summary>
    private static int RecordEdgeGridMasks(EdgeGridMemory memory, Simulation.Vision.VisionGrid vision, int player, bool[] recorded, int[] north, int[] south)
    {
        int width = memory.Width, height = memory.Height, count = 0;
        var cells = memory.Cells;
        for (var y = 1; y < height - 1; y++)
        {
            for (var x = 1; x < width - 1; x++)
            {
                var around = true;
                for (var dy = -1; dy <= 1 && around; dy++)
                {
                    for (var dx = -1; dx <= 1 && around; dx++)
                        around = vision.IsVisible(player, x + dx, y + dy);
                }

                if (!around)
                    continue;
                int i = y * width + x;
                recorded[i] = true;
                north[i] = EdgeGridMasks.North(cells, width, height, x, y);
                south[i] = EdgeGridMasks.South(cells, width, height, x, y);
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// How many of the recorded cells are out of sight now with their eight neighbours (every cell their masks read), and how many of those
    /// give other masks than when recorded.
    /// </summary>
    private static (int OutOfSight, int Changed) CompareEdgeGridMasks(EdgeGridMemory memory, Simulation.Vision.VisionGrid vision, int player, bool[] recorded, int[] north, int[] south)
    {
        int width = memory.Width, height = memory.Height, outOfSight = 0, changed = 0;
        var cells = memory.Cells;
        for (var i = 0; i < recorded.Length; i++)
        {
            int x = i % width, y = i / width;
            if (!recorded[i])
                continue;
            var hidden = true;
            for (var dy = -1; dy <= 1 && hidden; dy++)
            {
                for (var dx = -1; dx <= 1 && hidden; dx++)
                    hidden = !vision.IsVisible(player, x + dx, y + dy);
            }

            if (!hidden)
                continue;
            outOfSight++;
            if (EdgeGridMasks.North(cells, width, height, x, y) != north[i] || EdgeGridMasks.South(cells, width, height, x, y) != south[i])
                changed++;
        }

        return (outOfSight, changed);
    }

    /// <summary>
    /// With the tunnels in view every surface unit is hidden on screen (IsShown), but the grid's copy asks whether a unit would be shown
    /// on its layer (IsShownOnItsLayer): the player's own surface structures must stay shown there, so their laser beams (a surface
    /// fence's) are not taken for hidden. This checks only that the answer does not depend on the layer in view: own structures are
    /// always in sight, so the path of an enemy tower seen once and now remembered is not played here. Not checked without such a structure.
    /// </summary>
    private void CheckSurfaceUnitsStayShownOnTheirLayer()
    {
        var own = _world.Units.Where(u => u.IsAlive && u.IsStructure && u.Layer == SimWorld.SurfaceLayer && u.Owner == _player).ToList();
        if (own.Count == 0 || !LayerView.IsUnderground)
        {
            GD.Print($"QA NOTE edgegrid: surface units shown on their layer: not checked, {own.Count} own structures, tunnels in view {LayerView.IsUnderground}");
            return;
        }

        var wrong = own.Count(u => _view.IsShown(u.Id) || !_view.IsShownOnItsLayer(u.Id));
        Check("with the tunnels in view the player's surface structures are shown on their layer, not on screen", wrong == 0, $"{wrong} of {own.Count}");
    }

    private void HoldKey(Key key, bool pressed, bool alt = false) =>
        Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = pressed, AltPressed = alt || (key == Godot.Key.Alt && pressed) });

    /// <summary>The tunnel cell nearest the camera whose east neighbour is a tunnel cell too (so it shows an arrow), or null.</summary>
    private (int X, int Y)? FindTunnelCell()
    {
        var nav = _world.Underground;
        var focus = _camera.SaveView().Focus;
        (int X, int Y)? best = null;
        var bestDistance = float.MaxValue;
        for (var y = 0; y < nav.Height; y++)
        {
            for (var x = 0; x + 1 < nav.Width; x++)
            {
                if (!nav.IsPassable(x, y, MovementClass.Ground) || !nav.IsPassable(x + 1, y, MovementClass.Ground))
                    continue;
                var distance = (x - focus.X) * (x - focus.X) + (y - focus.Z) * (y - focus.Z);
                if (distance < bestDistance)
                    (best, bestDistance) = ((x, y), distance);
            }
        }

        return best;
    }

    /// <summary>
    /// Lets the HUD's own per-frame path (UpdateEdgeGrid: <see cref="EdgeGridOverlay.Remember"/>, then <see cref="EdgeGridOverlay.Show"/>)
    /// bring the grid up to date, then checks it: the world is paused (so the vision stands still; the clock is left alone where none is
    /// available), a few frames pass, and the player's copy must be on the vision's current version and the overlay on the layer and
    /// player asked for, without the QA forcing a rebuild or calling Show itself. Then the quads are compared with the same vision.
    /// </summary>
    private async Task CheckEdgeGridAfterHud(EdgeGridOverlay grid, int layer, bool requireQuads)
    {
        GameClock? paused = null;
        if (GameClock.Current is { Available: true, Paused: false } clock)
        {
            clock.TogglePause();
            paused = clock;
        }

        await Frames(3); // the pause takes hold
        await Frames(2); // the HUD's Remember and Show run and rebuild from the last vision
        var player = _hud.EdgeGridFogPlayer;
        var memory = grid.MemoryFor(layer);
        var current = _world.VisionFor(layer).Version;
        var upToDate = grid.Layer == layer && grid.FogPlayer == player && (player < 0 || (memory.Player == player && memory.VisionVersion == current));
        Check($"the HUD's own path brings the grid up to date with the vision (layer {layer}, {(player >= 0 ? "fogged" : "no fog")})", upToDate,
            $"copy of player {memory.Player} on vision {memory.VisionVersion}, vision {current}; overlay on layer {grid.Layer}, player {grid.FogPlayer}{(paused == null ? " (the world was not paused)" : "")}");
        CheckEdgeGridQuads(grid, layer, requireQuads);
        if (paused != null)
        {
            paused.TogglePause();
            await Frames(2);
        }
    }

    /// <summary>
    /// With the fog on, the player's copy holds what every cell in sight shows now (<see cref="EdgeGridMasks.Seen"/> with the copy's hidden
    /// beams) and nothing on ground never explored. The quads drawn over the whole layer are one for each mask that is not empty, worked
    /// out here by <see cref="EdgeGridMasks"/> from the copy (the live grid without fog); and wherever every cell a step involves is in
    /// sight (always without fog) and none lies under a beam the player does not see, each arrow is exactly <see cref="SimWorld.CanStepTo"/>,
    /// compared here directly.
    /// </summary>
    private void CheckEdgeGridQuads(EdgeGridOverlay grid, int layer, bool requireQuads)
    {
        var nav = _world.NavFor(layer);
        var player = _hud.EdgeGridFogPlayer;
        var vision = player >= 0 ? _world.VisionFor(layer) : null;
        var memory = player >= 0 ? grid.MemoryFor(layer) : null;
        var cells = memory != null ? memory.Cells.ToArray() : [];
        var beams = memory != null ? memory.HiddenBeams.ToArray() : [];
        int width = nav.Width, height = nav.Height, expected = 0, steps = 0, differing = 0, stale = 0, unexplored = 0, inSight = 0;
        var northMasks = new int[width * height];
        var southMasks = new int[northMasks.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                int i = y * width + x, north, south;
                if (memory != null)
                {
                    north = EdgeGridMasks.North(cells, width, height, x, y);
                    south = EdgeGridMasks.South(cells, width, height, x, y);
                    if (InSight(vision, player, x, y))
                    {
                        inSight++;
                        // The steps with a cell out of sight are the copy's own; the others are what the terrain and the bridges make of them.
                        var whole = EdgeGridMemory.SeenSteps(vision!.VisibleMasks, 1 << player, i, x, y, width) << EdgeGridMasks.ClosedShift; // vision is set with the memory
                        stale += ((cells[i] ^ EdgeGridMasks.Seen(nav, x, y, beams)) & (whole | ~EdgeGridMasks.ClosedSteps)) != 0 ? 1 : 0;
                    }
                    else if (cells[i] != 0 && !vision!.IsExplored(player, x, y)) // vision is set with the memory (player >= 0)
                    {
                        unexplored++;
                    }
                }
                else
                {
                    north = EdgeGridMasks.North(nav, x, y);
                    south = EdgeGridMasks.South(nav, x, y);
                }

                northMasks[i] = north;
                southMasks[i] = south;
                expected += (north != 0 ? 1 : 0) + (south != 0 ? 1 : 0);
                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if ((dx == 0 && dy == 0) || !nav.InBounds(x + dx, y + dy))
                            continue;
                        var diagonal = dx != 0 && dy != 0;
                        // Every cell the step involves in sight now: the start, the target and, for a diagonal, the two beside it.
                        if (!InSight(vision, player, x, y) || !InSight(vision, player, x + dx, y + dy) ||
                            (diagonal && (!InSight(vision, player, x + dx, y) || !InSight(vision, player, x, y + dy))))
                            continue;
                        // A cell under a beam the player does not see counts without it, not as the simulation has it.
                        if (beams.Length > 0 && (BeamHidden(beams, nav, x, y) || BeamHidden(beams, nav, x + dx, y + dy) ||
                                                 (diagonal && (BeamHidden(beams, nav, x + dx, y) || BeamHidden(beams, nav, x, y + dy)))))
                            continue;
                        var northward = dy < 0 || (dy == 0 && dx < 0);
                        // The bit of the step in its quad's frame (EdgeGridMasks): north, west, north-west, north-east; south, east, south-east, south-west.
                        var bit = dx == 0 ? 1 : dy == 0 ? 2 : (northward ? dx < 0 : dx > 0) ? 4 : 8;
                        var arrow = ((northward ? north : south) & bit) != 0;
                        var step = nav.IsPassable(x, y, MovementClass.Ground) && SimWorld.CanStepTo(nav, MovementClass.Ground, (x, y), x + dx, y + dy);
                        steps += step ? 1 : 0;
                        differing += arrow != step ? 1 : 0;
                    }
                }
            }
        }

        var vertices = 0;
        for (var c = 0; c < grid.ChunkCount; c++)
        {
            if (grid.ChunkMesh(c) is not { } mesh)
                continue;
            for (var s = 0; s < mesh.GetSurfaceCount(); s++)
                vertices += mesh.SurfaceGetArrayLen(s);
        }

        // The chunk meshes' arrays are padded with degenerate triangles past the quads (pooled arrays of a few sizes).
        Check($"grid draws the simulation's steps (layer {layer}, {(player >= 0 ? "fogged" : "no fog")})",
            grid.QuadCount == expected && grid.DrawnVertices == 6 * expected && vertices >= 6 * expected && differing == 0 && (!requireQuads || expected > 0),
            $"quads {grid.QuadCount}, vertices {vertices} ({grid.DrawnVertices} drawn), expected {expected}; {differing} arrows in sight differ from the {steps} steps");
        if (memory != null)
            Check($"the player's copy holds what the cells in sight show now and nothing on unexplored ground (layer {layer})", stale == 0 && unexplored == 0,
                $"{stale} of {inSight} cells in sight differ from what they show, {unexplored} cells known on unexplored ground");
        CheckEdgeGridMesh(grid, layer, cells, memory != null ? memory.DeckHeights.ToArray() : [], northMasks, southMasks);
    }

    /// <summary>
    /// The built chunk meshes read back (surface by surface, QA only): every quad that is not padding sits on a cell of its chunk, in the
    /// surface of the frame that cell's mask for the quad's kind asks for, with the corners and texture coordinates of the overlay's quads
    /// (north: as the frame lies, (Lo, Lo) at the north-west corner; turned by 180°: (Hi, Hi) there), no cell and kind twice, the
    /// corners at the heights of the terrain's mesh as drawn (<see cref="QuadHeightsMatch"/>), the two triangles split along the diagonal
    /// the terrain's mesh splits the cell by (<see cref="DrawnSplitNorthwestSoutheast"/>; a planar quad: either), clockwise from above; and
    /// each frame has as many quads as the masks have that frame.
    /// </summary>
    private void CheckEdgeGridMesh(EdgeGridOverlay grid, int layer, ushort[] cells, float[] decks, int[] northMasks, int[] southMasks)
    {
        var nav = _world.NavFor(layer);
        int width = nav.Width, quads = 0, wrong = 0, north = 0, turnedQuads = 0, splitWrong = 0;
        var seen = new bool[2 * northMasks.Length];
        var drawn = new int[16];
        var wanted = new int[16];
        var heights = new float[4];
        foreach (var mask in northMasks)
            wanted[mask]++;
        foreach (var mask in southMasks)
            wanted[mask]++;
        wanted[0] = 0; // an empty mask draws nothing
        var terrain = WorksVisuals.TerrainOf(grid);
        var chunks = new Dictionary<(int, int), DrawnChunk?>();
        if (layer != SimWorld.UndergroundLayer && terrain == null)
            Check("the terrain renderer is found to read the drawn ground back (heights and split)", false, "no TerrainRenderer in the scene");
        const float lo = EdgeGridOverlay.Lo, hi = EdgeGridOverlay.Hi;
        var chunksX = (width + EdgeGridOverlay.ChunkCells - 1) / EdgeGridOverlay.ChunkCells;
        for (var c = 0; c < grid.ChunkCount; c++)
        {
            if (grid.ChunkMesh(c) is not { } mesh)
                continue;
            int cx0 = c % chunksX * EdgeGridOverlay.ChunkCells, cy0 = c / chunksX * EdgeGridOverlay.ChunkCells;
            for (var s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                var frame = grid.SurfaceFrame(c, s);
                // The surface carries the overlay's material of its frame, and that material the frame's mask for the shader, which must
                // have compiled with that parameter (a material keeps any name it is given).
                var material = mesh.SurfaceGetMaterial(s);
                var masked = frame is >= 1 and < 16 && ReferenceEquals(material, grid.FrameMaterial(frame)) &&
                             material is ShaderMaterial { Shader: { } shader } lines && lines.GetShaderParameter(EdgeGridOverlay.FrameParameter).AsInt32() == frame &&
                             RenderingServer.ShaderGetParameterDefault(shader.GetRid(), EdgeGridOverlay.FrameParameter).VariantType == Variant.Type.Int;
                if (!masked)
                    wrong++;
                var arrays = mesh.SurfaceGetArrays(s);
                var positions = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var uvs = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
                for (var q = 0; q + 6 <= positions.Length && q + 6 <= uvs.Length; q += 6)
                {
                    if (positions[q] == positions[q + 1])
                        continue; // padding: degenerate triangles
                    quads++;
                    int x = (int)MathF.Floor(positions[q].X + 0.25f), y = (int)MathF.Floor(positions[q].Z + 0.25f);
                    var turned = Near(uvs[q], hi, hi);
                    var ok = frame is >= 1 and < 16 && (turned || Near(uvs[q], lo, lo));
                    // The six vertices are the cell's corners, two triangles in one of the two splits, each with its corner's texture coordinates.
                    var splitNwSe = true;
                    ok = ok && ReadQuad(positions, uvs, q, x, y, turned, heights, out splitNwSe);
                    if (ok && x >= cx0 && x < cx0 + EdgeGridOverlay.ChunkCells && y >= cy0 && y < cy0 + EdgeGridOverlay.ChunkCells && nav.InBounds(x, y))
                    {
                        var i = y * width + x;
                        var slot = turned ? northMasks.Length + i : i;
                        // The deck as the grid knows it: the player's copy with the fog on, the live grid without.
                        var deck = cells.Length > 0 ? (cells[i] & EdgeGridMasks.Deck) != 0 : nav.IsDeck(x, y);
                        // A deck as the player's copy remembers it (with the fog on), else as the terrain has it now.
                        var rememberedDeck = decks.Length > 0 ? decks[i] : float.NaN;
                        ok = !seen[slot] && (turned ? southMasks[i] : northMasks[i]) == frame &&
                             QuadHeightsMatch(terrain, chunks, layer, x, y, deck, cells.Length > 0, rememberedDeck, heights);
                        seen[slot] = true;
                        // The split the terrain's mesh has for the cell, read from its index order (a planar quad, flat or sloping along one
                        // plane, a deck or the underground floor, looks the same either way: there the flatter-diagonal test may tip by rounding).
                        var planar = Near(heights[0] + heights[2], heights[1] + heights[3]);
                        if (ok && !planar && layer != SimWorld.UndergroundLayer && !deck && splitNwSe != DrawnSplitNorthwestSoutheast(terrain, chunks, x, y))
                        {
                            splitWrong++;
                            ok = false;
                        }
                    }
                    else
                    {
                        ok = false;
                    }

                    if (!ok)
                        wrong++;
                    else if (turned)
                        turnedQuads++;
                    else
                        north++;
                    if (frame is >= 0 and < 16)
                        drawn[frame]++;
                }
            }
        }

        Check($"grid mesh read back: every quad on its cell with its frame, turn, heights and the terrain's split, every surface with its frame's mask (layer {layer})",
            wrong == 0 && drawn.AsSpan().SequenceEqual(wanted),
            $"{quads} quads ({north} north, {turnedQuads} turned, {wrong} wrong, {splitWrong} split the other way than the terrain); per frame drawn [{string.Join(" ", drawn)}], masks [{string.Join(" ", wanted)}]");
    }

    private static bool Near(float a, float b) => MathF.Abs(a - b) < 2e-3f;

    /// <summary>The corners (0 north-west, 1 north-east, 2 south-east, 3 south-west) of the quad's six vertices, in the order of the two splits (<see cref="EdgeGridOverlay"/>).</summary>
    private static readonly int[] NwSeOrder = [0, 1, 2, 0, 2, 3], NeSwOrder = [0, 1, 3, 1, 2, 3];

    /// <summary>The texture coordinates of the four corners of a quad: the frame as it lies, and turned by 180°.</summary>
    private static readonly Vector2[] NorthUvs = [new(EdgeGridOverlay.Lo, EdgeGridOverlay.Lo), new(EdgeGridOverlay.Hi, EdgeGridOverlay.Lo), new(EdgeGridOverlay.Hi, EdgeGridOverlay.Hi), new(EdgeGridOverlay.Lo, EdgeGridOverlay.Hi)],
        TurnedUvs = [new(EdgeGridOverlay.Hi, EdgeGridOverlay.Hi), new(EdgeGridOverlay.Lo, EdgeGridOverlay.Hi), new(EdgeGridOverlay.Lo, EdgeGridOverlay.Lo), new(EdgeGridOverlay.Hi, EdgeGridOverlay.Lo)];

    /// <summary>
    /// Reads the quad whose first vertex is <paramref name="q"/>: each of its six vertices must be a corner of cell (x, y) with that
    /// corner's texture coordinates, and the six must follow one of the two splits (<paramref name="splitNwSe"/>: north-west to
    /// south-east, else north-east to south-west); <paramref name="heights"/> receives the corners' heights (north-west, north-east,
    /// south-east, south-west), a corner's height the same wherever it appears.
    /// </summary>
    private static bool ReadQuad(Vector3[] positions, Vector2[] uvs, int q, int x, int y, bool turned, float[] heights, out bool splitNwSe)
    {
        splitNwSe = true;
        var corners = new int[6];
        Array.Fill(heights, float.NaN);
        var wanted = turned ? TurnedUvs : NorthUvs;
        for (var k = 0; k < 6; k++)
        {
            var position = positions[q + k];
            var corner = NearCell(position, x, y) ? 0 : NearCell(position, x + 1, y) ? 1 : NearCell(position, x + 1, y + 1) ? 2 : NearCell(position, x, y + 1) ? 3 : -1;
            if (corner < 0 || !Near(uvs[q + k], wanted[corner].X, wanted[corner].Y) || (!float.IsNaN(heights[corner]) && !Near(heights[corner], position.Y)))
                return false;
            corners[k] = corner;
            heights[corner] = position.Y;
        }

        if (corners.AsSpan().SequenceEqual(NwSeOrder))
            return true;
        splitNwSe = false;
        return corners.AsSpan().SequenceEqual(NeSwOrder);
    }

    /// <summary>
    /// How far a quad's corner may be from the drawn terrain's vertex above it (plus the lift): the overlay reads the ground just inside
    /// the cell (<see cref="EdgeGridOverlay.CornerInset"/>), which differs from the vertex by that inset times the slope.
    /// </summary>
    private const float DrawnTolerance = 0.01f;

    /// <summary>A terrain chunk's mesh as drawn, read back once (<see cref="TerrainRenderer.ChunkMeshOf"/>): its vertices (a row of <c>CellsX + 1</c>), its indices (six a cell) and the chunk's first cell.</summary>
    private sealed record DrawnChunk(Vector3[] Vertices, int[] Indices, int CellsX, int X0, int Y0);

    /// <summary>The chunk of the terrain's mesh that draws cell (x, y), read from the mesh as built (cached in <paramref name="chunks"/>); null when there is none.</summary>
    private static DrawnChunk? DrawnChunkOf(TerrainRenderer? terrain, Dictionary<(int, int), DrawnChunk?> chunks, int x, int y)
    {
        if (terrain == null || terrain.ChunkMeshOf(x, y, out var x0, out var y0, out var cellsX) is not { } mesh || mesh.GetSurfaceCount() == 0)
            return null;
        if (chunks.TryGetValue((x0, y0), out var kept))
            return kept;
        var arrays = mesh.SurfaceGetArrays(0);
        return chunks[(x0, y0)] = new DrawnChunk(arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array(), arrays[(int)Mesh.ArrayType.Index].AsInt32Array(), cellsX, x0, y0);
    }

    /// <summary>
    /// Whether the terrain's mesh, as drawn, splits the cell north-west to south-east (TerrainRenderer.BuildChunk: the triangles
    /// north-west, north-east, south-east and north-west, south-east, south-west, else north-west, north-east, south-west and north-east,
    /// south-east, south-west); read from the chunk's index order. Null when the mesh cannot be read.
    /// </summary>
    private static bool? DrawnSplitNorthwestSoutheast(TerrainRenderer? terrain, Dictionary<(int, int), DrawnChunk?> chunks, int x, int y)
    {
        if (DrawnChunkOf(terrain, chunks, x, y) is not { } chunk)
            return null;
        int row = chunk.CellsX + 1, a = (y - chunk.Y0) * row + (x - chunk.X0), first = ((y - chunk.Y0) * chunk.CellsX + (x - chunk.X0)) * 6;
        if (first + 6 > chunk.Indices.Length)
            return null;
        // The first triangle ends at the south-east vertex when the cell is split north-west to south-east, else at the south-west one.
        return chunk.Indices[first + 2] == a + row + 1 ? true : chunk.Indices[first + 2] == a + row ? false : null;
    }

    /// <summary>
    /// Whether a quad's corners (north-west, north-east, south-east, south-west heights) are where the terrain draws them: the tunnel
    /// floor underground; a bridge deck cell as the grid knows it (<paramref name="deck"/>) flat at the height the terrain gives the cell's
    /// centre, or with the player's copy (<paramref name="remembered"/>) the higher of the ground there and the deck the copy remembers
    /// (<paramref name="rememberedDeck"/>, NaN: none), whatever the terrain has laid since; else the vertices of the terrain's mesh as drawn
    /// (<see cref="DrawnChunkOf"/>, the outskirts' seam at the map's edge included) within <see cref="DrawnTolerance"/>; the overlay's lift
    /// above all. Without the terrain's mesh on the surface it fails.
    /// </summary>
    private static bool QuadHeightsMatch(TerrainRenderer? terrain, Dictionary<(int, int), DrawnChunk?> chunks, int layer, int x, int y, bool deck, bool remembered,
        float rememberedDeck, float[] heights)
    {
        const float lift = EdgeGridOverlay.Lift;
        if (layer == SimWorld.UndergroundLayer)
            return heights.All(h => Near(h, TunnelRenderer.Floor + lift));
        if (terrain == null)
            return false;
        if (deck)
        {
            var ground = remembered ? terrain.SampleGround(x + 0.5f, y + 0.5f) : terrain.SampleHeight(x + 0.5f, y + 0.5f);
            var centre = (remembered && !float.IsNaN(rememberedDeck) ? MathF.Max(ground, rememberedDeck) : ground) + lift;
            return heights.All(h => Near(h, centre));
        }

        if (DrawnChunkOf(terrain, chunks, x, y) is not { } chunk)
            return false;
        int row = chunk.CellsX + 1, a = (y - chunk.Y0) * row + (x - chunk.X0);
        if (a + row + 1 >= chunk.Vertices.Length)
            return false;
        // The inset sample differs from the vertex by the inset times the cell's slope along both axes: on a cliff more than the base tolerance.
        float h00 = chunk.Vertices[a].Y, h10 = chunk.Vertices[a + 1].Y, h11 = chunk.Vertices[a + row + 1].Y, h01 = chunk.Vertices[a + row].Y;
        var slope = MathF.Max(MathF.Max(h00, h10), MathF.Max(h11, h01)) - MathF.Min(MathF.Min(h00, h10), MathF.Min(h11, h01));
        var tolerance = DrawnTolerance + 2 * EdgeGridOverlay.CornerInset * slope;
        bool Corner(float height, int vertex) => MathF.Abs(height - (chunk.Vertices[vertex].Y + lift)) < tolerance;
        return Corner(heights[0], a) && Corner(heights[1], a + 1) && Corner(heights[2], a + row + 1) && Corner(heights[3], a + row);
    }

    private static bool Near(Vector2 uv, float u, float v) => MathF.Abs(uv.X - u) < 1e-3f && MathF.Abs(uv.Y - v) < 1e-3f;

    private static bool NearCell(Vector3 position, int x, int y) => MathF.Abs(position.X - x) < 1e-3f && MathF.Abs(position.Z - y) < 1e-3f;

    /// <summary>Whether a cell lies under a beam the player does not see (<see cref="EdgeGridMasks.MarkHiddenBeams"/>'s count is not zero).</summary>
    private static bool BeamHidden(byte[] beams, NavGrid nav, int x, int y) => beams[y * nav.Width + x] != 0;

    private static bool InSight(Simulation.Vision.VisionGrid? vision, int player, int x, int y) => vision == null || vision.IsVisible(player, x, y);

    /// <summary>
    /// A rebuild changes no state, and showing an unchanged grid and following the player's copy allocate nothing (the overlay's own
    /// checks, which call Remember and Show directly).
    /// </summary>
    private void CheckEdgeGridChangesNothing(EdgeGridOverlay grid)
    {
        var fog = _hud.EdgeGridFogPlayer;
        var memoryPlayer = _hud.EdgeGridMemoryPlayer; // the player the HUD follows every frame, with the fog on or off
        var hash = _world.StateHash();
        var version = _world.Nav.Version;
        grid.Show(true, SimWorld.UndergroundLayer, fog); // another layer and back: every chunk built again
        grid.Show(true, SimWorld.SurfaceLayer, fog);
        Check("a rebuild changes no state", _world.StateHash() == hash && _world.Nav.Version == version);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            grid.Remember(memoryPlayer);
            grid.Show(true, SimWorld.SurfaceLayer, fog);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check("an unchanged grid allocates nothing per frame", allocated == 0, $"{allocated} bytes in 100 frames");
    }

    /// <summary>
    /// A real change of the grid out of sight: a cell the player's copy knows as open ground, out of sight now, is occupied (the live cell
    /// stops being open, as a building put up there would make it). The copy keeps its byte and no mesh is built; the cell is freed again
    /// afterwards. Only with the fog on: without it nothing is out of sight and the grid draws the live cells. Run after the scout's walk,
    /// which leaves known ground out of sight: with the fog on, no such cell is a failure.
    /// </summary>
    private void CheckEdgeGridChangeOutOfSight(EdgeGridOverlay grid)
    {
        var fog = _hud.EdgeGridFogPlayer;
        var memoryPlayer = _hud.EdgeGridMemoryPlayer;
        if (fog < 0)
        {
            GD.Print("QA NOTE edgegrid: a change out of sight builds no mesh: not checked, the fog is off");
            return;
        }

        var nav = _world.Nav;
        var vision = _world.VisionFor(SimWorld.SurfaceLayer);
        var memory = grid.MemoryFor(SimWorld.SurfaceLayer);
        (int X, int Y)? far = null;
        var cells = memory.Cells;
        for (var y = 0; y < nav.Height && far == null; y++)
        {
            for (var x = 0; x < nav.Width && far == null; x++)
            {
                var known = cells[y * nav.Width + x];
                // Known and open in the copy, the live cell the same (nothing changed since), and unoccupied: occupying it changes Seen.
                if ((known & (EdgeGridMasks.Known | EdgeGridMasks.Open)) == (EdgeGridMasks.Known | EdgeGridMasks.Open) && !vision.IsVisible(fog, x, y) &&
                    nav.OccupancyCount(x, y) == 0 && EdgeGridMasks.Seen(nav, x, y) == known)
                    far = (x, y);
            }
        }

        if (far is not { } cell)
        {
            Check("a cell the player's copy knows as open ground out of sight, to change", false, $"none on {nav.Width} × {nav.Height}");
            return;
        }

        var index = cell.Y * nav.Width + cell.X;
        var remembered = memory.Cells[index];
        var builds = grid.Builds;
        nav.Occupy(cell.X, cell.Y, true);
        var liveChanged = EdgeGridMasks.Seen(nav, cell.X, cell.Y) != remembered; // sanity: the change is a real one
        grid.Remember(memoryPlayer);
        grid.Show(true, SimWorld.SurfaceLayer, fog);
        var kept = memory.Cells[index] == remembered;
        var built = grid.Builds - builds;
        nav.Occupy(cell.X, cell.Y, false);
        grid.Remember(memoryPlayer);
        grid.Show(true, SimWorld.SurfaceLayer, fog);
        Check("a change out of sight builds no mesh and leaves the player's copy of the cell as it was",
            liveChanged && kept && built == 0 && grid.Builds == builds && memory.Cells[index] == remembered && nav.OccupancyCount(cell.X, cell.Y) == 0,
            $"cell {cell}: live byte changed {liveChanged}, copy kept {kept}, {built} builds ({grid.Builds - builds} with the cell freed again)");
    }
}
