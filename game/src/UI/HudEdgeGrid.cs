using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Vision;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The original's edge grid ("translateShortcutShowEdgeGrid"): while its key is held (or the minimap's „Wege“ switch is on) every
/// cell around the camera shows lines from its centre towards the neighbours a ground unit standing there can step to, drawn
/// with the install's Textures\Arrows.tex as the original draws them (two quads a cell, <see cref="EdgeGridMasks"/>), on the
/// layer in view. With the fog of war on it shows only what the player sees now (<see cref="EdgeGridMasks"/>). Presentation only:
/// reads the world.
/// <para>The masks of the window are worked out again when the layer, the cells around the camera, the layer's grid, the ground's
/// heights (<see cref="TerrainGrid.HeightsRevision"/>, on the surface), the player's vision (the simulation rebuilds it about five
/// times a second) or, with laser links on the map, what the screen shows of the units (<see cref="ShownVersion"/>) change; the
/// mesh is built again only when the window's arrows or the ground's heights came out different, into the same <see cref="ArrayMesh"/>. A change of the grid elsewhere on the map is followed by the masks (which come out the same) and builds
/// no mesh. The heights' revision is one counter for the whole map, so any height change on it rebuilds the surface's mesh (at most
/// as often as building sites level the ground).</para>
/// <para>A cell's quads are drawn only where the cell is in sight, so a bridge deck there is shown: the quads of a deck cell lie flat at
/// the deck's height (the terrain draws a deck over its own cell only). Each quad is split along the diagonal the terrain's mesh
/// splits its cell by, so the arrows' centre does not sink under the ground on a cell split the other way.</para>
/// </summary>
public partial class EdgeGridOverlay : Node3D
{
    public const string TexturePath = @"Textures\Arrows.tex";
    private const int FrameCount = 16;
    /// <summary>Cells shown on each side of the camera's focus; the window moves in steps of <see cref="Snap"/> cells.</summary>
    private const int Reach = 40, Snap = 8;
    private const int MaxSide = 2 * Reach + Snap;
    /// <summary>How far above the ground the quads float (QA).</summary>
    public const float Lift = 0.07f;
    /// <summary>How far inside its cell a corner's height is sampled (see <see cref="CornerHeight"/>; QA).</summary>
    public const float CornerInset = 0.001f;
    /// <summary>The original's texture coordinates: two texels in from the edges (1/32 and 31/32 of the 64-texel frame).</summary>
    public const float Lo = 1f / 32f, Hi = 31f / 32f;
    /// <summary>Vertices a frame's arrays grow by (2048 quads: about 150 KB of positions); at most 12 × 88² vertices a frame are ever needed.</summary>
    private const int ArrayChunk = 6 * 2048;

    private readonly List<Vector3>[] _vertices = new List<Vector3>[FrameCount];
    private readonly List<Vector2>[] _uvs = new List<Vector2>[FrameCount];
    private readonly Vector3[]?[] _vertexArrays = new Vector3[FrameCount][];
    private readonly Vector2[]?[] _uvArrays = new Vector2[FrameCount][];
    private readonly StandardMaterial3D?[] _materials = new StandardMaterial3D?[FrameCount];
    private readonly MeshInstance3D _mesh = new() { Name = "Arrows", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
    private readonly ArrayMesh _arrayMesh = new();
    private readonly Godot.Collections.Array _arrays = new();
    // The masks of the window drawn (row-major, one byte a cell) and the ones just worked out, swapped when they differ.
    private byte[] _north = new byte[MaxSide * MaxSide], _south = new byte[MaxSide * MaxSide];
    private byte[] _nextNorth = new byte[MaxSide * MaxSide], _nextSouth = new byte[MaxSide * MaxSide];
    // What the masks were last worked out from, and what the mesh was built from.
    private int _layer = -1, _version = -1, _x0 = -1, _y0 = -1, _heights = -1, _fogPlayer = -2, _visionVersion = -1, _shownVersion = -1;
    private bool _forced;
    private int _builtLayer = -1, _builtHeights = -1;
    // The TextureUpscale.Generation the materials' textures were taken at (a live texture switch gives them the new frames).
    private int _textureGeneration = -1;
    // One byte a cell: the laser beams over it the player does not see (EdgeGridMasks.MarkHiddenBeams), worked out with the masks while the fog is on.
    private byte[] _hiddenBeams = [];
    // The frame each surface of the mesh was built for, in surface order (QA reads the mesh back against it).
    private readonly int[] _surfaceFrames = new int[FrameCount];

    public required SimWorld World { get; init; }
    public required TerrainGrid Terrain { get; init; }
    /// <summary>Ground height of the surface in view, bridge decks included (the underground uses the tunnel floor).</summary>
    public required Func<float, float, float> Height { get; init; }

    /// <summary>
    /// Whether the presentation shows the unit now (SimulationView.IsShown: in sight, or a building remembered from before). A laser
    /// beam is hidden from the player when the tower that draws it, or the partner it aims at, is not shown
    /// (<see cref="EdgeGridMasks.MarkHiddenBeams"/>). Without it a tower counts as shown when it is in sight. Set once, so no delegate
    /// is made per rebuild.
    /// </summary>
    public Func<int, bool>? UnitShown { get; init; }

    /// <summary>
    /// Counts the changes of <see cref="UnitShown"/>'s answers (SimulationView.ShownVersion): radar detection and the layer in view
    /// change them off the vision's times, so the hidden beams are worked out again when it moves (with the fog on and laser links on
    /// the map: nothing else reads it). Set once.
    /// </summary>
    public Func<int>? ShownVersion { get; init; }

    /// <summary>
    /// Whether the terrain's mesh splits a surface cell north-west to south-east (TerrainRenderer.SplitsNorthwestSoutheast: the same
    /// decision as the mesh, from the same vertex heights, so a tie between the diagonals cannot tip the other way here). Without it
    /// the cell's stored diagonal, else the flatter one by the quad's corners. Set once.
    /// </summary>
    public Func<int, int, bool>? TerrainSplit { get; init; }

    /// <summary>Quads drawn (QA).</summary>
    public int QuadCount { get; private set; }

    /// <summary>The cells drawn, from (X0, Y0) to (X1, Y1) exclusive (QA).</summary>
    public (int X0, int Y0, int X1, int Y1) Window { get; private set; }

    /// <summary>The layer drawn (QA).</summary>
    public int Layer => _layer;

    /// <summary>Times the mesh was built (QA).</summary>
    public int Builds { get; private set; }

    /// <summary>The laser beams the last rebuild kept from the player's sight (<see cref="EdgeGridMasks.MarkHiddenBeams"/>), one byte a cell; empty until a rebuild with the fog on (QA).</summary>
    public byte[] HiddenBeams => _hiddenBeams;

    /// <summary>The version of the player's vision the masks drawn were last worked out from, 0 without fog; the HUD's own per-frame path brings it up to date (QA).</summary>
    public int VisionVersion => _visionVersion;

    /// <summary>Vertices of the quads drawn, without the degenerate padding that keeps the mesh's arrays from being reallocated (QA).</summary>
    public int DrawnVertices { get; private set; }

    /// <summary>The arrows' frame (1 to 15 of Arrows.tex) the mesh's surface <paramref name="surface"/> draws (QA).</summary>
    public int SurfaceFrame(int surface) => _surfaceFrames[surface];

    /// <summary>The material this overlay made for the frame, which the mesh's surface of that frame must carry; null before it was needed (QA).</summary>
    public StandardMaterial3D? FrameMaterial(int frame) => _materials[frame];

    public override void _Ready()
    {
        for (var i = 0; i < FrameCount; i++)
        {
            _vertices[i] = [];
            _uvs[i] = [];
        }

        _arrays.Resize((int)Mesh.ArrayType.Max);
        _mesh.Mesh = _arrayMesh;
        AddChild(_mesh);
        Visible = false;
    }

    public override void _EnterTree()
    {
        TextureUpscale.Applied += RefreshTextures;
        RefreshTextures(); // switched while this overlay was out of the tree (the campaign's other world)
    }

    public override void _ExitTree() => TextureUpscale.Applied -= RefreshTextures;

    /// <summary>
    /// After a texture switch (option "Texturen hochskalieren", live or at a map load): the overlay's materials take the new frames of
    /// Arrows.tex. They are not GameAssets' cached mesh materials (those carry the wetness and derived maps of models, which the
    /// arrows must not get), so the switch does not reach them by itself.
    /// </summary>
    private void RefreshTextures()
    {
        if (_textureGeneration == TextureUpscale.Generation)
            return;
        _textureGeneration = TextureUpscale.Generation;
        // The mesh is built again at the next Show, whatever the old source had: a frame it lacked has no material and was left out of the
        // mesh, so the new source's frame is looked up again (Material) only by a build.
        _builtLayer = -1;
        _forced = true;
        for (var frame = 1; frame < FrameCount; frame++)
        {
            if (_materials[frame] is not { } material)
                continue;
            if (GameAssets.GetTexture(TexturePath, frame) is { } texture)
            {
                material.AlbedoTexture = texture;
            }
            else
            {
                // No texture any more (GetTexture falls back to the install's frame, so only an unreadable Arrows.tex): nothing is drawn for it.
                _materials[frame] = null;
            }
        }
    }

    /// <summary>
    /// Shows the grid of <paramref name="layer"/> around <paramref name="focus"/> or hides it. <paramref name="fogPlayer"/> is the player
    /// whose vision limits it (fog of war on), or -1 for all of it. No allocation unless something changed.
    /// </summary>
    public void Show(bool shown, int layer, Vector3 focus, int fogPlayer = -1)
    {
        Visible = shown;
        if (!shown)
            return;
        var nav = World.NavFor(layer);
        var vision = fogPlayer >= 0 ? World.VisionFor(layer) : null;
        int x0 = Math.Max(0, ((int)focus.X - Reach) / Snap * Snap), y0 = Math.Max(0, ((int)focus.Z - Reach) / Snap * Snap);
        // Underground the quads lie on the tunnel floor: the surface's heights change nothing there.
        int heights = layer == SimWorld.UndergroundLayer ? 0 : Terrain.HeightsRevision, visionVersion = vision?.Version ?? 0;
        // The vision is read at its every change (the simulation rebuilds it about five times a second): a cell that left sight loses its
        // arrows at once, and when they go does not depend on anything else that changed on the map.
        // What the screen shows of the laser towers changes on its own times too (radar, a layer switch): the hidden beams follow it.
        var unitsShown = vision != null && World.LaserLinks.Count > 0 && ShownVersion != null ? ShownVersion() : 0;
        if (layer == _layer && nav.Version == _version && x0 == _x0 && y0 == _y0 && heights == _heights && fogPlayer == _fogPlayer &&
            visionVersion == _visionVersion && unitsShown == _shownVersion && !_forced)
            return;
        _shownVersion = unitsShown;
        _forced = false;
        _layer = layer;
        _version = nav.Version;
        _x0 = x0;
        _y0 = y0;
        _heights = heights;
        _fogPlayer = fogPlayer;
        _visionVersion = visionVersion;
        Rebuild(nav, vision);
    }

    private void Rebuild(NavGrid nav, VisionGrid? vision)
    {
        int x0 = _x0, y0 = _y0, x1 = Math.Min(nav.Width, x0 + MaxSide), y1 = Math.Min(nav.Height, y0 + MaxSide);
        int width = x1 - x0, count = width * (y1 - y0);
        var visible = vision != null ? vision.VisibleMasks : default;
        if (vision != null)
        {
            var cells = nav.Width * nav.Height;
            if (_hiddenBeams.Length != cells)
                _hiddenBeams = new byte[cells];
            EdgeGridMasks.MarkHiddenBeams(World, nav, _layer, _fogPlayer, _hiddenBeams, UnitShown);
        }

        ReadOnlySpan<byte> beams = vision != null ? _hiddenBeams : default;
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var i = (y - y0) * width + (x - x0);
                _nextNorth[i] = (byte)EdgeGridMasks.North(nav, x, y, visible, _fogPlayer, beams);
                _nextSouth[i] = (byte)EdgeGridMasks.South(nav, x, y, visible, _fogPlayer, beams);
            }
        }

        // A change that left the window's arrows and heights as they were (a building elsewhere on the map) builds nothing.
        if (Window == (x0, y0, x1, y1) && _builtLayer == _layer && _builtHeights == _heights &&
            _north.AsSpan(0, count).SequenceEqual(_nextNorth.AsSpan(0, count)) && _south.AsSpan(0, count).SequenceEqual(_nextSouth.AsSpan(0, count)))
            return;
        (_north, _nextNorth) = (_nextNorth, _north);
        (_south, _nextSouth) = (_nextSouth, _south);
        _builtLayer = _layer;
        _builtHeights = _heights;
        Builds++;

        for (var i = 0; i < FrameCount; i++)
        {
            _vertices[i].Clear();
            _uvs[i].Clear();
        }

        var underground = _layer == SimWorld.UndergroundLayer;
        var quads = 0;
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var i = (y - y0) * width + (x - x0);
                int north = _north[i], south = _south[i];
                if (north == 0 && south == 0)
                    continue;
                float nw, ne, se, sw;
                if (underground)
                {
                    nw = ne = se = sw = TunnelRenderer.Floor + Lift;
                }
                else if (nav.IsDeck(x, y))
                {
                    // The cell is in sight (a quad is drawn only then), so its deck is shown. The terrain draws a bridge's deck over its own
                    // cell only (not at the vertices): the cell's centre has its height.
                    nw = ne = se = sw = Height(x + 0.5f, y + 0.5f) + Lift;
                }
                else
                {
                    nw = CornerHeight(x, y, 0, 0);
                    ne = CornerHeight(x, y, 1, 0);
                    se = CornerHeight(x, y, 1, 1);
                    sw = CornerHeight(x, y, 0, 1);
                }

                // The underground floor and a deck are flat: any split. Else the terrain's own (see TerrainRenderer.BuildChunk).
                var splitNwSe = underground || SplitNorthwestSoutheast(x, y, nw, ne, se, sw);
                if (north != 0)
                {
                    AddQuad(north, x, y, nw, ne, se, sw, turned: false, splitNwSe);
                    quads++;
                }

                if (south != 0)
                {
                    AddQuad(south, x, y, nw, ne, se, sw, turned: true, splitNwSe);
                    quads++;
                }
            }
        }

        QuadCount = quads;
        DrawnVertices = 6 * quads;
        Window = (x0, y0, x1, y1);
        _arrayMesh.ClearSurfaces();
        for (var frame = 1; frame < FrameCount; frame++)
        {
            var vertices = _vertices[frame];
            if (vertices.Count == 0 || Material(frame) is not { } material) // no texture in the install: nothing to draw
                continue;
            // The managed arrays only grow (in steps of ArrayChunk vertices, so a change in the count reallocates none of them); Godot
            // copies them into a new surface on every build. The tail past the quads is padded with the first vertex: degenerate triangles.
            var positions = _vertexArrays[frame] is { } kept && kept.Length >= vertices.Count ? kept : (_vertexArrays[frame] = new Vector3[Capacity(vertices.Count)]);
            var coordinates = _uvArrays[frame] is { } keptUvs && keptUvs.Length >= vertices.Count ? keptUvs : (_uvArrays[frame] = new Vector2[Capacity(vertices.Count)]);
            vertices.CopyTo(positions);
            _uvs[frame].CopyTo(coordinates);
            if (positions.Length > vertices.Count)
            {
                positions.AsSpan(vertices.Count).Fill(positions[0]);
                coordinates.AsSpan(vertices.Count).Fill(coordinates[0]);
            }

            _arrays[(int)Mesh.ArrayType.Vertex] = positions;
            _arrays[(int)Mesh.ArrayType.TexUV] = coordinates;
            _arrayMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, _arrays);
            _arrayMesh.SurfaceSetMaterial(_arrayMesh.GetSurfaceCount() - 1, material);
            _surfaceFrames[_arrayMesh.GetSurfaceCount() - 1] = frame;
        }
    }

    /// <summary>Vertices a frame's arrays hold for <paramref name="count"/> of them: the next multiple of <see cref="ArrayChunk"/>.</summary>
    private static int Capacity(int count) => (count + ArrayChunk - 1) / ArrayChunk * ArrayChunk;

    /// <summary>
    /// Whether the terrain's mesh splits the cell along its north-west to south-east diagonal: <see cref="TerrainSplit"/>, the mesh's
    /// own decision; without it the cell's stored diagonal where the level has them (0 is this one), else the flatter diagonal by the
    /// quad's own corner heights (the drawn ground's just inside the corners; the lift cancels).
    /// </summary>
    private bool SplitNorthwestSoutheast(int x, int y, float nw, float ne, float se, float sw) =>
        TerrainSplit is { } split ? split(x, y)
        : Terrain.Diagonals is { } diagonals ? diagonals[y * Terrain.CellsX + x] == 0 : Mathf.Abs(nw - se) <= Mathf.Abs(ne - sw);

    /// <summary>
    /// One quad over the cell: the texture's top to the north, or turned by 180° (its top to the south). Two triangles, clockwise from
    /// above as the terrain's: (north-west, north-east, south-east) and (north-west, south-east, south-west) when the cell is split
    /// along north-west to south-east, else (north-west, north-east, south-west) and (north-east, south-east, south-west).
    /// </summary>
    private void AddQuad(int frame, int x, int y, float nw, float ne, float se, float sw, bool turned, bool splitNwSe)
    {
        var vertices = _vertices[frame];
        var uvs = _uvs[frame];
        Vector3 a = new(x, nw, y), b = new(x + 1, ne, y), c = new(x + 1, se, y + 1), d = new(x, sw, y + 1);
        Vector2 ua = turned ? new(Hi, Hi) : new(Lo, Lo), ub = turned ? new(Lo, Hi) : new(Hi, Lo);
        Vector2 uc = turned ? new(Lo, Lo) : new(Hi, Hi), ud = turned ? new(Hi, Lo) : new(Lo, Hi);
        AddVertex(vertices, uvs, a, ua);
        AddVertex(vertices, uvs, b, ub);
        if (splitNwSe)
        {
            AddVertex(vertices, uvs, c, uc);
            AddVertex(vertices, uvs, a, ua);
            AddVertex(vertices, uvs, c, uc);
            AddVertex(vertices, uvs, d, ud);
        }
        else
        {
            AddVertex(vertices, uvs, d, ud);
            AddVertex(vertices, uvs, b, ub);
            AddVertex(vertices, uvs, c, uc);
            AddVertex(vertices, uvs, d, ud);
        }
    }

    private static void AddVertex(List<Vector3> vertices, List<Vector2> uvs, Vector3 position, Vector2 uv)
    {
        vertices.Add(position);
        uvs.Add(uv);
    }

    /// <summary>
    /// The ground's height at a corner of the cell (<paramref name="dx"/>, <paramref name="dy"/> are 0 or 1: the west or east, north or
    /// south corner) as the terrain draws it: the sampler's height just inside the cell at that corner, alone. At a vertex itself the
    /// sampler takes the deck of the cell to the south-east (TerrainRenderer.SampleHeight reads the deck of the cell it falls in), which
    /// would raise this cell's corners next to a bridge; from just inside no neighbour's deck counts. The sampler follows the outskirts'
    /// seam at the map's edge (the last rows are drawn lower than the level's vertices where the shore is dry), so the vertex of the
    /// level's own grid is not read.
    /// </summary>
    private float CornerHeight(int x, int y, int dx, int dy) =>
        Height(x + (dx == 0 ? CornerInset : 1 - CornerInset), y + (dy == 0 ? CornerInset : 1 - CornerInset)) + Lift;

    /// <summary>The frame's material, or null when the install has no Arrows.tex (nothing is drawn then).</summary>
    private StandardMaterial3D? Material(int frame)
    {
        if (_materials[frame] is { } material)
            return material;
        if (GameAssets.GetTexture(TexturePath, frame) is not { } texture)
            return null;
        return _materials[frame] = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            DisableFog = true,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps,
            AlbedoTexture = texture,
            RenderPriority = 2,
        };
    }
}
