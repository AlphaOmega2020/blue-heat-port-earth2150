using Earth2150.Controls;
using Earth2150.Core;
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
/// path brings the grid up to date (the QA pauses the world, lets a few frames pass and asserts the overlay's vision
/// version is the vision's current one; it forces nothing). The quads drawn are one for each non-empty mask of
/// <see cref="EdgeGridMasks"/> around the camera; with the fog on a step is drawn only where every cell it involves (both cells, and the
/// two beside a diagonal) is in sight now, so a cell not in sight has no quads; and wherever every cell of a step is in sight (always
/// without fog) its arrow is exactly the simulation's own rule (<see cref="SimWorld.CanStepTo"/>, compared here directly) except under
/// a laser beam the player does not see. The built mesh is read back and each quad must sit on its cell in the surface of its mask's
/// frame, at the heights of the ground as the terrain's mesh draws it (read back from the terrain's chunk; a bridge deck's centre height
/// on a deck cell), split along the diagonal the terrain's mesh splits its cell by (read from the chunk's index order), with the north quad's or the turned quad's texture coordinates, and every frame has as many quads as the masks
/// ask for; showing it changes no state, gives no order and allocates nothing while nothing changes; a change elsewhere on the map
/// builds no mesh. Underground it shows the tunnels' grid (with the fog lifted for the picture, as nothing underground is in sight at
/// first). Screenshots: edgegrid_surface, edgegrid_underground.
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
            if (grid != null)
            {
                Check("underground grid drawn for the underground layer", grid.Layer == SimWorld.UndergroundLayer, $"layer {grid.Layer}");
                // Fogged whatever the launch said: nothing underground is in sight.
                var fog = FogOfWar.Enabled;
                FogOfWar.Enabled = true;
                Check("the fog is on for the fogged underground pass", _hud.EdgeGridFogPlayer >= 0, $"fog player {_hud.EdgeGridFogPlayer}");
                await CheckEdgeGridAfterHud(grid, SimWorld.UndergroundLayer, requireQuads: false);

                // Nothing underground is in sight yet: the fog lifted shows the tunnels' arrows, for the picture and the count.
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
    /// Lets the HUD's own per-frame path (UpdateEdgeGrid, then <see cref="EdgeGridOverlay.Show"/>, which reads every change of the vision)
    /// bring the grid up to date, then checks it: the world is paused (so the vision stands still; the clock is left alone where none is
    /// available), a few frames pass, and the overlay's <see cref="EdgeGridOverlay.VisionVersion"/> must be the vision's current one,
    /// without the QA forcing a rebuild or calling Show itself. Then the quads are compared with the same vision.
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
        await Frames(2); // the HUD's Show runs and rebuilds from the last vision
        var player = _hud.EdgeGridFogPlayer;
        var current = player >= 0 ? _world.VisionFor(layer).Version : 0;
        Check($"the HUD's own path brings the grid up to date with the vision (layer {layer}, {(player >= 0 ? "fogged" : "no fog")})",
            grid.Layer == layer && grid.VisionVersion == current, $"overlay on vision {grid.VisionVersion}, vision {current}, layer {grid.Layer}{(paused == null ? " (the world was not paused)" : "")}");
        CheckEdgeGridQuads(grid, layer, requireQuads);
        if (paused != null)
        {
            paused.TogglePause();
            await Frames(2);
        }
    }

    /// <summary>
    /// The quads drawn are one for each of the window's masks that is not empty, worked out here by <see cref="EdgeGridMasks"/> from the
    /// player's vision and the overlay's hidden beams (the rule that marks them is tested in EdgeGridTests). With the fog on, a step
    /// whose start, target or (diagonal) side cell is not in sight is never drawn, so a cell not in sight has no quads; and wherever every
    /// cell a step involves is in sight (always without fog) and none lies under a beam the player does not see, each arrow is exactly
    /// <see cref="SimWorld.CanStepTo"/>, compared here directly.
    /// </summary>
    private void CheckEdgeGridQuads(EdgeGridOverlay grid, int layer, bool requireQuads)
    {
        var nav = _world.NavFor(layer);
        var player = _hud.EdgeGridFogPlayer;
        var vision = player >= 0 ? _world.VisionFor(layer) : null;
        var visible = vision != null ? vision.VisibleMasks : default;
        ReadOnlySpan<byte> beams = vision != null ? grid.HiddenBeams : default;
        var (x0, y0, x1, y1) = grid.Window;
        int expected = 0, steps = 0, differing = 0, leaks = 0, unseenWithQuads = 0, width = x1 - x0;
        var northMasks = new int[width * (y1 - y0)];
        var southMasks = new int[northMasks.Length];
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                int north = EdgeGridMasks.North(nav, x, y, visible, player, beams), south = EdgeGridMasks.South(nav, x, y, visible, player, beams);
                northMasks[(y - y0) * width + (x - x0)] = north;
                southMasks[(y - y0) * width + (x - x0)] = south;
                expected += (north != 0 ? 1 : 0) + (south != 0 ? 1 : 0);
                unseenWithQuads += !InSight(vision, player, x, y) && (north != 0 || south != 0) ? 1 : 0;
                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if ((dx == 0 && dy == 0) || !nav.InBounds(x + dx, y + dy))
                            continue;
                        var northward = dy < 0 || (dy == 0 && dx < 0);
                        // The bit of the step in its quad's frame (EdgeGridMasks): north, west, north-west, north-east; south, east, south-east, south-west.
                        var bit = dx == 0 ? 1 : dy == 0 ? 2 : (northward ? dx < 0 : dx > 0) ? 4 : 8;
                        var arrow = ((northward ? north : south) & bit) != 0;
                        var diagonal = dx != 0 && dy != 0;
                        // Every cell the step involves: the start, the target and, for a diagonal, the two beside it.
                        var involved = InSight(vision, player, x, y) && InSight(vision, player, x + dx, y + dy) &&
                                       (!diagonal || (InSight(vision, player, x + dx, y) && InSight(vision, player, x, y + dy)));
                        if (!involved)
                        {
                            leaks += arrow ? 1 : 0;
                            continue;
                        }

                        // A cell under a beam the player does not see counts without it, not as the simulation has it.
                        if (!beams.IsEmpty && (BeamHidden(beams, nav, x, y) || BeamHidden(beams, nav, x + dx, y + dy) ||
                                               (diagonal && (BeamHidden(beams, nav, x + dx, y) || BeamHidden(beams, nav, x, y + dy)))))
                            continue;
                        var step = nav.IsPassable(x, y, MovementClass.Ground) && SimWorld.CanStepTo(nav, MovementClass.Ground, (x, y), x + dx, y + dy);
                        steps += step ? 1 : 0;
                        differing += arrow != step ? 1 : 0;
                    }
                }
            }
        }

        var vertices = 0;
        if (grid.GetNode<MeshInstance3D>("Arrows").Mesh is ArrayMesh mesh)
        {
            for (var s = 0; s < mesh.GetSurfaceCount(); s++)
                vertices += mesh.SurfaceGetArrayLen(s);
        }

        // The mesh's arrays are padded with degenerate triangles past the quads (so the managed arrays are not reallocated as the count changes).
        Check($"grid draws the simulation's steps (layer {layer}, {(player >= 0 ? "fogged" : "no fog")})",
            grid.QuadCount == expected && grid.DrawnVertices == 6 * expected && vertices >= 6 * expected && differing == 0 && (!requireQuads || expected > 0),
            $"quads {grid.QuadCount}, vertices {vertices} ({grid.DrawnVertices} drawn), expected {expected}; {differing} arrows in sight differ from the {steps} steps in {grid.Window}");
        Check($"with the fog on a step is drawn only where every cell it involves is in sight (layer {layer})", leaks == 0 && unseenWithQuads == 0,
            $"{leaks} arrows drawn with a cell of the step out of sight, {unseenWithQuads} cells out of sight with quads, in {grid.Window}");
        CheckEdgeGridMesh(grid, layer, northMasks, southMasks);
    }

    /// <summary>
    /// The built mesh read back (surface by surface, QA only): every quad that is not padding sits on a cell of the window, in the surface
    /// of the frame that cell's mask for the quad's kind asks for, with the corners and texture coordinates of the original's quads
    /// (north: the texture as it lies, (Lo, Lo) at the north-west corner; turned by 180°: (Hi, Hi) there), no cell and kind twice, the
    /// corners at the heights of the terrain's mesh as drawn (<see cref="QuadHeightsMatch"/>), the two triangles split along the diagonal
    /// the terrain's mesh splits the cell by (<see cref="DrawnSplitNorthwestSoutheast"/>; a planar quad: either), clockwise from above; and each frame has as many quads as the masks of the window have
    /// that frame.
    /// </summary>
    private void CheckEdgeGridMesh(EdgeGridOverlay grid, int layer, int[] northMasks, int[] southMasks)
    {
        var (x0, y0, x1, y1) = grid.Window;
        var nav = _world.NavFor(layer);
        int width = x1 - x0, quads = 0, wrong = 0, north = 0, turnedQuads = 0, splitWrong = 0;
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
        if (grid.GetNode<MeshInstance3D>("Arrows").Mesh is ArrayMesh mesh)
        {
            const float lo = EdgeGridOverlay.Lo, hi = EdgeGridOverlay.Hi;
            for (var s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                var frame = grid.SurfaceFrame(s);
                // The surface carries the overlay's material of its frame, and that material the frame's texture of Arrows.tex.
                var material = mesh.SurfaceGetMaterial(s);
                var textured = frame is >= 1 and < 16 && ReferenceEquals(material, grid.FrameMaterial(frame)) &&
                               material is StandardMaterial3D { AlbedoTexture: { } albedo } && albedo == GameAssets.GetTexture(EdgeGridOverlay.TexturePath, frame);
                if (!textured)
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
                    if (ok && x >= x0 && x < x1 && y >= y0 && y < y1)
                    {
                        var i = (y - y0) * width + (x - x0);
                        var slot = turned ? northMasks.Length + i : i;
                        ok = !seen[slot] && (turned ? southMasks[i] : northMasks[i]) == frame && QuadHeightsMatch(nav, terrain, chunks, layer, x, y, heights);
                        seen[slot] = true;
                        // The split the terrain's mesh has for the cell, read from its index order (a planar quad, flat or sloping along one
                        // plane, a deck or the underground floor, looks the same either way: there the flatter-diagonal test may tip by rounding).
                        var planar = Near(heights[0] + heights[2], heights[1] + heights[3]);
                        if (ok && !planar && layer != SimWorld.UndergroundLayer && !nav.IsDeck(x, y) && splitNwSe != DrawnSplitNorthwestSoutheast(terrain, chunks, x, y))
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

        Check($"grid mesh read back: every quad on its cell with its frame, texture turn, heights and the terrain's split, every surface with its frame's texture (layer {layer})",
            wrong == 0 && drawn.AsSpan().SequenceEqual(wanted),
            $"{quads} quads ({north} north, {turnedQuads} turned, {wrong} wrong, {splitWrong} split the other way than the terrain); per frame drawn [{string.Join(" ", drawn)}], masks [{string.Join(" ", wanted)}]");
    }

    private static bool Near(float a, float b) => MathF.Abs(a - b) < 2e-3f;

    /// <summary>The corners (0 north-west, 1 north-east, 2 south-east, 3 south-west) of the quad's six vertices, in the order of the two splits (<see cref="EdgeGridOverlay"/>).</summary>
    private static readonly int[] NwSeOrder = [0, 1, 2, 0, 2, 3], NeSwOrder = [0, 1, 3, 1, 2, 3];

    /// <summary>The texture coordinates of the four corners of a quad: the texture as it lies, and turned by 180°.</summary>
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
    /// floor underground; a bridge deck cell (it is in sight, so its deck is shown) flat at the height the terrain gives the cell's
    /// centre; else the vertices of the terrain's mesh as drawn (<see cref="DrawnChunkOf"/>, the outskirts' seam at the map's edge
    /// included) within <see cref="DrawnTolerance"/>; the overlay's lift above all. Without the terrain's mesh on the surface it fails.
    /// </summary>
    private static bool QuadHeightsMatch(NavGrid nav, TerrainRenderer? terrain, Dictionary<(int, int), DrawnChunk?> chunks, int layer, int x, int y, float[] heights)
    {
        const float lift = EdgeGridOverlay.Lift;
        if (layer == SimWorld.UndergroundLayer)
            return heights.All(h => Near(h, TunnelRenderer.Floor + lift));
        if (terrain == null)
            return false;
        if (nav.IsDeck(x, y))
        {
            var deck = terrain.SampleHeight(x + 0.5f, y + 0.5f) + lift;
            return heights.All(h => Near(h, deck));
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
    private static bool BeamHidden(ReadOnlySpan<byte> beams, NavGrid nav, int x, int y) => beams[y * nav.Width + x] != 0;

    private static bool InSight(Simulation.Vision.VisionGrid? vision, int player, int x, int y) => vision == null || vision.IsVisible(player, x, y);

    /// <summary>A rebuild changes no state, showing an unchanged grid allocates nothing, and a change elsewhere builds no mesh (the overlay's own checks, which call Show directly).</summary>
    private void CheckEdgeGridChangesNothing(EdgeGridOverlay grid)
    {
        var focus = _camera.Focus;
        var fog = _hud.EdgeGridFogPlayer;
        var hash = _world.StateHash();
        var version = _world.Nav.Version;
        grid.Show(true, SimWorld.SurfaceLayer, focus + new Vector3(100, 0, 100), fog); // another window: a rebuild
        grid.Show(true, SimWorld.SurfaceLayer, focus, fog);
        Check("a rebuild changes no state", _world.StateHash() == hash && _world.Nav.Version == version);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
            grid.Show(true, SimWorld.SurfaceLayer, focus, fog);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check("an unchanged grid allocates nothing per frame", allocated == 0, $"{allocated} bytes in 100 frames");

        // A grid version bump far from the window (setting a cell's open corners to none, as it is): the masks come out the same.
        // The cell is one of the map's corners outside the window (an unoccupied one, so setting its corners to none changes nothing).
        var nav = _world.Nav;
        var (wx0, wy0, wx1, wy1) = grid.Window;
        (int X, int Y)? far = null;
        foreach (var (cx, cy) in new (int X, int Y)[] { (nav.Width - 1, 0), (0, nav.Height - 1), (nav.Width - 1, nav.Height - 1), (0, 0) })
        {
            if ((cx < wx0 || cx >= wx1 || cy < wy0 || cy >= wy1) && !nav.IsOccupied(cx, cy))
            {
                far = (cx, cy);
                break;
            }
        }

        if (far is { } cell)
        {
            var builds = grid.Builds;
            nav.SetOpenCorners(cell.X, cell.Y, 0);
            grid.Show(true, SimWorld.SurfaceLayer, focus, fog);
            Check("a change elsewhere on the map builds no mesh", grid.Builds == builds, $"{grid.Builds - builds} builds, cell {cell}");
        }
        else
        {
            Check("a change elsewhere on the map builds no mesh (skipped: no free corner outside the window)", true, $"window {grid.Window} on {nav.Width} × {nav.Height}");
        }
    }
}
