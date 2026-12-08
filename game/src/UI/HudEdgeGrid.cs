using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The original's edge grid ("translateShortcutShowEdgeGrid"): while its key is held (or the minimap's „Wege“ switch is on) every
/// cell of the layer in view shows lines from its centre towards the neighbours a ground unit standing there can step to, drawn
/// with the install's Textures\Arrows.tex as the original draws them (two quads a cell, <see cref="EdgeGridMasks"/>). The original
/// draws the cells its camera shows; here the whole layer is drawn in chunks of <see cref="ChunkCells"/>² cells and the renderer leaves
/// out the chunks off screen. With the fog of war on it shows the player's copy of the grid (<see cref="EdgeGridMemory"/>): every cell
/// the player has seen since the map was loaded, as it was when last seen (the copy is not kept in saves); nothing on cells never seen.
/// Presentation only: reads the world.
/// <para>The masks are worked out again where the player's copy changed (without the fog: everywhere, when the layer's grid changes),
/// and for the whole layer when the layer or the player changes; a chunk's mesh is built again only when its arrows came out different
/// or the ground's heights changed in it (<see cref="TerrainGrid.BlockHeightsRevision"/>, on the surface). The copy is followed every
/// frame, shown or not (<see cref="Remember"/>), so the grid knows what the player saw while it was hidden. A switch of the layer (U), a
/// change of the player or of the textures builds every chunk of the layer again: tens of milliseconds, once.</para>
/// <para>The ground's heights are not part of the copy: the arrows lie on the terrain as drawn, whose mesh follows the live heights
/// everywhere, fog or not (HudWorks.RedrawGround hands every change of the ground to TerrainRenderer.SetHeights), so a change of the ground
/// shows nothing the terrain does not show already. A bridge deck is laid by the presentation for every finished piece whatever the fog,
/// so a deck's height is part of the copy: a deck cell is drawn flat at the deck's height as the player last saw it, and a deck built or
/// destroyed out of sight moves no arrow.</para>
/// <para>The quads of a bridge deck cell lie flat at the deck's height (the terrain draws a deck over its own cell only). Each quad is
/// split along the diagonal the terrain's mesh splits its cell by, so the arrows' centre does not sink under the ground on a cell
/// split the other way.</para>
/// </summary>
public partial class EdgeGridOverlay : Node3D
{
    public const string TexturePath = @"Textures\Arrows.tex";
    private const int FrameCount = 16;
    /// <summary>Cells on each side of a chunk: the terrain's blocks of heights, so a change of the ground rebuilds the chunks it touched.</summary>
    public const int ChunkCells = TerrainGrid.RevisionBlock;
    /// <summary>How far above the ground the quads float (QA).</summary>
    public const float Lift = 0.07f;
    /// <summary>How far inside its cell a corner's height is sampled (see <see cref="CornerHeight"/>; QA).</summary>
    public const float CornerInset = 0.001f;
    /// <summary>The original's texture coordinates: two texels in from the edges (1/32 and 31/32 of the 64-texel frame).</summary>
    public const float Lo = 1f / 32f, Hi = 31f / 32f;
    /// <summary>Vertices the pooled arrays grow by (64 quads): a surface is padded with at most this many degenerate vertices.</summary>
    private const int PadStep = 6 * 64;
    /// <summary>The most vertices a frame needs in one chunk: two quads on every cell.</summary>
    private const int MaxChunkVertices = 6 * 2 * ChunkCells * ChunkCells;

    // The quads of the chunk being built, by frame.
    private readonly List<Vector3>[] _vertices = new List<Vector3>[FrameCount];
    private readonly List<Vector2>[] _uvs = new List<Vector2>[FrameCount];
    // Arrays handed to Godot (it copies them into the surface), one of each size in steps of PadStep, made once and shared by all chunks.
    private readonly Vector3[]?[] _positionPool = new Vector3[MaxChunkVertices / PadStep + 1][];
    private readonly Vector2[]?[] _uvPool = new Vector2[MaxChunkVertices / PadStep + 1][];
    private readonly StandardMaterial3D?[] _materials = new StandardMaterial3D?[FrameCount];
    private readonly Godot.Collections.Array _arrays = new();
    private readonly EdgeGridMemory _surfaceMemory = new(SimWorld.SurfaceLayer), _undergroundMemory = new(SimWorld.UndergroundLayer);
    private Chunk?[] _chunks = [];
    private bool[] _dirty = [];
    private int _chunksX, _chunksY, _width, _height;
    // The masks drawn (row-major, one byte a cell, the layer's size).
    private byte[] _north = [], _south = [];
    // The deck each cell was drawn with from the player's copy (NaN: not a deck; -infinity: a deck whose height the copy lacks, drawn at
    // the ground), so a change of the copy's deck marks the chunk although the masks are the same.
    private float[] _decks = [];
    // TerrainGrid.HeightsRevision as a delegate for the copy, made once.
    private Func<int>? _decksVersion;
    // What the masks were last worked out from.
    private int _layer = -1, _fogPlayer = -2, _source = -1, _heights = -1;
    private bool _forced;
    // The TextureUpscale.Generation the materials' textures were taken at (a live texture switch gives them the new frames).
    private int _textureGeneration = -1;

    /// <summary>One chunk's mesh, made when it first has quads.</summary>
    private sealed class Chunk(MeshInstance3D instance, ArrayMesh mesh)
    {
        public readonly MeshInstance3D Instance = instance;
        public readonly ArrayMesh Mesh = mesh;
        // The frame each surface draws, in surface order (QA reads the mesh back against it).
        public readonly int[] SurfaceFrames = new int[FrameCount];
        public int Heights = -1, Quads;
    }

    public required SimWorld World { get; init; }
    public required TerrainGrid Terrain { get; init; }
    /// <summary>Ground height of the surface in view, bridge decks included (the underground uses the tunnel floor).</summary>
    public required Func<float, float, float> Height { get; init; }

    /// <summary>
    /// Ground height of the surface without the bridge decks (TerrainRenderer.SampleGround), which a remembered cell is drawn at: its deck
    /// is the copy's own (<see cref="DeckHeight"/>), so a deck laid out of sight moves nothing. Null: <see cref="Height"/> (no terrain
    /// renderer, so no decks either). Set once.
    /// </summary>
    public Func<float, float, float>? Ground { get; init; }

    /// <summary>
    /// The height of the deck the presentation has laid over a cell (TerrainRenderer.DeckAt, NaN where none), which the player's copy reads
    /// for the cells in sight (<see cref="EdgeGridMemory.DeckHeights"/>). Null: no deck heights known. Set once.
    /// </summary>
    public Func<int, int, float>? DeckHeight { get; init; }

    /// <summary>
    /// Whether the presentation would show the unit if its layer were in view (SimulationView.IsShownOnItsLayer: in sight, or a
    /// building remembered from before; not IsShown, which a layer switch changes for every unit of the other layer). A laser
    /// beam is hidden from the player when the tower that draws it, or the partner it aims at, is not shown
    /// (<see cref="EdgeGridMasks.MarkHiddenBeams"/>). Without it a tower counts as shown when it is in sight. Set once, so no delegate
    /// is made per refresh.
    /// </summary>
    public Func<int, bool>? UnitShown { get; init; }

    /// <summary>
    /// Counts the changes of <see cref="UnitShown"/>'s answers (SimulationView.ShownVersion): radar detection changes them off the
    /// vision's times, so the player's copy reads the cells in sight again when it moves (with laser links on the map: nothing else
    /// reads it). The layer in view does not change them. Set once.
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

    /// <summary>The layer drawn (QA).</summary>
    public int Layer => _layer;

    /// <summary>The player whose copy is drawn, -1 for the live grid (QA).</summary>
    public int FogPlayer => _fogPlayer;

    /// <summary>Chunk meshes built (QA).</summary>
    public int Builds { get; private set; }

    /// <summary>Vertices of the quads drawn, without the degenerate padding of the pooled arrays (QA).</summary>
    public int DrawnVertices => 6 * QuadCount;

    /// <summary>Chunks the layer is cut into (QA: <see cref="ChunkMesh"/>).</summary>
    public int ChunkCount => _chunks.Length;

    /// <summary>The mesh of a chunk (row-major by chunk), null while it has never had quads (QA).</summary>
    public ArrayMesh? ChunkMesh(int chunk) => _chunks[chunk]?.Mesh;

    /// <summary>The arrows' frame (1 to 15 of Arrows.tex) the chunk mesh's surface <paramref name="surface"/> draws (QA).</summary>
    public int SurfaceFrame(int chunk, int surface) => _chunks[chunk]?.SurfaceFrames[surface] ?? 0;

    /// <summary>The material this overlay made for the frame, which the mesh's surface of that frame must carry; null before it was needed (QA).</summary>
    public StandardMaterial3D? FrameMaterial(int frame) => _materials[frame];

    /// <summary>The player's copy of a layer's grid (QA, and the HUD's <see cref="Remember"/>).</summary>
    public EdgeGridMemory MemoryFor(int layer) => layer == SimWorld.UndergroundLayer ? _undergroundMemory : _surfaceMemory;

    public override void _Ready()
    {
        for (var i = 0; i < FrameCount; i++)
        {
            _vertices[i] = [];
            _uvs[i] = [];
        }

        _arrays.Resize((int)Mesh.ArrayType.Max);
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
        // Every chunk is built again at the next Show, whatever the old source had: a frame it lacked has no material and was left out of
        // the mesh, so the new source's frame is looked up again (Material) only by a build.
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
    /// Per frame, shown or not: the player's copy of both layers follows what <paramref name="player"/> sees now (-1: nobody, the copy is
    /// left as it is). No allocation unless the map's size changes.
    /// </summary>
    public void Remember(int player)
    {
        if (player < 0)
            return;
        Follow(_surfaceMemory, player);
        if (World.HasUnderground) // a level without one has nothing to remember there (its grid is all rock)
            Follow(_undergroundMemory, player);
    }

    /// <summary>Forgets what the copies hold (<see cref="EdgeGridMemory.Forget"/>): the world is stepped behind a loading screen.</summary>
    public void Forget()
    {
        _surfaceMemory.Forget();
        _undergroundMemory.Forget();
    }

    // Decks lie on the surface only: the underground's copy takes no deck heights (and is not read again for the ground's changes).
    private void Follow(EdgeGridMemory memory, int player)
    {
        var surface = memory.Layer == SimWorld.SurfaceLayer;
        memory.Follow(World, player, UnitShown, ShownVersion, surface ? DeckHeight : null, surface ? _decksVersion ??= () => Terrain.HeightsRevision : null);
    }

    /// <summary>
    /// Shows the grid of <paramref name="layer"/> or hides it. <paramref name="fogPlayer"/> is the player whose copy it draws (fog of war
    /// on), or -1 for the live grid. No allocation unless something changed.
    /// </summary>
    public void Show(bool shown, int layer, int fogPlayer = -1)
    {
        Visible = shown;
        if (!shown)
            return;
        var nav = World.NavFor(layer);
        var memory = fogPlayer >= 0 ? MemoryFor(layer) : null;
        if (memory != null && memory.Player != fogPlayer)
            Follow(memory, fogPlayer); // a caller that did not follow it (Remember) for this player
        // Underground the quads lie on the tunnel floor: the surface's heights change nothing there.
        int source = memory?.Revision ?? nav.Version, heights = layer == SimWorld.UndergroundLayer ? 0 : Terrain.HeightsRevision;
        if (layer == _layer && fogPlayer == _fogPlayer && source == _source && heights == _heights && !_forced)
            return;
        var all = _forced || layer != _layer || fogPlayer != _fogPlayer || nav.Width != _width || nav.Height != _height;
        var sourceChanged = source != _source;
        (_layer, _fogPlayer, _source, _heights, _forced) = (layer, fogPlayer, source, heights, false);
        Rebuild(nav, memory, all, sourceChanged);
    }

    /// <summary>
    /// Works the masks out again where they may have changed and builds the chunks whose arrows or heights changed. <paramref name="all"/>:
    /// the layer, the player or the textures changed, so every mask is worked out and every chunk built.
    /// </summary>
    private void Rebuild(NavGrid nav, EdgeGridMemory? memory, bool all, bool sourceChanged)
    {
        if (nav.Width != _width || nav.Height != _height)
            Resize(nav.Width, nav.Height);
        _dirty.AsSpan().Clear();
        int x0 = 0, y0 = 0, x1 = _width - 1, y1 = _height - 1;
        var masks = all || sourceChanged;
        if (memory != null && memory.TakeChanged(out var cx0, out var cy0, out var cx1, out var cy1))
        {
            // A cell's masks read its neighbours: one cell more on each side.
            if (!all)
                (x0, y0, x1, y1) = (Math.Max(cx0 - 1, 0), Math.Max(cy0 - 1, 0), Math.Min(cx1 + 1, _width - 1), Math.Min(cy1 + 1, _height - 1));
        }
        else if (memory != null && !all)
        {
            masks = false; // the copy did not change: only the heights did
        }

        if (masks)
        {
            var cells = memory != null ? memory.Cells : default;
            var decks = memory != null ? memory.DeckHeights : default;
            for (var y = y0; y <= y1; y++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    int north, south;
                    var i = y * _width + x;
                    float deck;
                    if (memory != null)
                    {
                        north = EdgeGridMasks.North(cells, _width, _height, x, y);
                        south = EdgeGridMasks.South(cells, _width, _height, x, y);
                        deck = (cells[i] & EdgeGridMasks.Deck) == 0 ? float.NaN : float.IsNaN(decks[i]) ? float.NegativeInfinity : decks[i];
                    }
                    else
                    {
                        north = EdgeGridMasks.North(nav, x, y);
                        south = EdgeGridMasks.South(nav, x, y);
                        deck = float.NaN; // the live grid's decks are read by the build
                    }

                    // The deck can change with the masks the same (a deck laid or lost on a cell that stays open): the chunk is drawn again.
                    if (_north[i] == north && _south[i] == south && (_decks[i] == deck || (float.IsNaN(_decks[i]) && float.IsNaN(deck))))
                        continue;
                    _north[i] = (byte)north;
                    _south[i] = (byte)south;
                    _decks[i] = deck;
                    _dirty[y / ChunkCells * _chunksX + x / ChunkCells] = true;
                }
            }
        }

        var underground = _layer == SimWorld.UndergroundLayer;
        for (var c = 0; c < _dirty.Length; c++)
        {
            int chunkX = c % _chunksX * ChunkCells, chunkY = c / _chunksX * ChunkCells;
            var heights = underground ? 0 : Terrain.BlockHeightsRevision(chunkX, chunkY);
            var chunk = _chunks[c];
            if (all || _dirty[c] || (chunk != null && chunk.Heights != heights))
                BuildChunk(c, chunkX, chunkY, heights, nav, memory);
        }
    }

    /// <summary>A layer of another size (another map in the same overlay): the masks and chunks start over.</summary>
    private void Resize(int width, int height)
    {
        foreach (var chunk in _chunks)
            chunk?.Instance.QueueFree();

        (_width, _height) = (width, height);
        _chunksX = (width + ChunkCells - 1) / ChunkCells;
        _chunksY = (height + ChunkCells - 1) / ChunkCells;
        _chunks = new Chunk?[_chunksX * _chunksY];
        _dirty = new bool[_chunks.Length];
        _north = new byte[width * height];
        _south = new byte[width * height];
        _decks = new float[width * height];
        Array.Fill(_decks, float.NaN);
        QuadCount = 0;
    }

    private void BuildChunk(int c, int chunkX, int chunkY, int heights, NavGrid nav, EdgeGridMemory? memory)
    {
        for (var i = 0; i < FrameCount; i++)
        {
            _vertices[i].Clear();
            _uvs[i].Clear();
        }

        var underground = _layer == SimWorld.UndergroundLayer;
        var cells = memory != null ? memory.Cells : default;
        var decks = memory != null ? memory.DeckHeights : default;
        var ground = Ground ?? Height;
        int x1 = Math.Min(chunkX + ChunkCells, _width), y1 = Math.Min(chunkY + ChunkCells, _height), quads = 0;
        for (var y = chunkY; y < y1; y++)
        {
            for (var x = chunkX; x < x1; x++)
            {
                var i = y * _width + x;
                int north = _north[i], south = _south[i];
                if (north == 0 && south == 0)
                    continue;
                // With the fog the ground is live (the terrain's mesh is: the arrows lie on it as drawn) and the deck is the copy's: a deck
                // laid or lost out of sight moves nothing. Without it everything is live.
                float nw, ne, se, sw;
                if (underground)
                {
                    nw = ne = se = sw = TunnelRenderer.Floor + Lift;
                }
                else if (memory != null ? (cells[i] & EdgeGridMasks.Deck) != 0 : nav.IsDeck(x, y))
                {
                    // A deck as the player knows it. The terrain draws a bridge's deck over its own cell only (not at the vertices): the
                    // cell's centre has its height, the deck's or the ground's if that is higher (as the sampler gives it).
                    var centre = memory == null ? Height(x + 0.5f, y + 0.5f) : ground(x + 0.5f, y + 0.5f);
                    if (memory != null && !float.IsNaN(decks[i]))
                        centre = Mathf.Max(centre, decks[i]);
                    nw = ne = se = sw = centre + Lift;
                }
                else
                {
                    var sample = memory != null ? ground : Height;
                    nw = CornerHeight(sample, x, y, 0, 0);
                    ne = CornerHeight(sample, x, y, 1, 0);
                    se = CornerHeight(sample, x, y, 1, 1);
                    sw = CornerHeight(sample, x, y, 0, 1);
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

        var chunk = _chunks[c];
        if (chunk == null)
        {
            if (quads == 0)
                return; // never drawn: nothing to empty
            var mesh = new ArrayMesh();
            var instance = new MeshInstance3D { Name = $"Arrows_{chunkX}_{chunkY}", Mesh = mesh, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            AddChild(instance);
            chunk = _chunks[c] = new Chunk(instance, mesh);
        }

        Builds++;
        QuadCount += quads - chunk.Quads;
        chunk.Quads = quads;
        chunk.Heights = heights;
        chunk.Mesh.ClearSurfaces();
        chunk.Instance.Visible = quads > 0;
        for (var frame = 1; frame < FrameCount; frame++)
        {
            var vertices = _vertices[frame];
            if (vertices.Count == 0 || Material(frame) is not { } material) // no texture in the install: nothing to draw
                continue;
            // Godot copies the arrays into the surface, so one array of each size serves every chunk; the tail past the quads is padded
            // with the first vertex: degenerate triangles.
            var size = (vertices.Count + PadStep - 1) / PadStep;
            var positions = _positionPool[size] ??= new Vector3[size * PadStep];
            var coordinates = _uvPool[size] ??= new Vector2[size * PadStep];
            vertices.CopyTo(positions);
            _uvs[frame].CopyTo(coordinates);
            positions.AsSpan(vertices.Count).Fill(positions[0]);
            coordinates.AsSpan(vertices.Count).Fill(coordinates[0]);
            _arrays[(int)Mesh.ArrayType.Vertex] = positions;
            _arrays[(int)Mesh.ArrayType.TexUV] = coordinates;
            chunk.Mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, _arrays);
            chunk.Mesh.SurfaceSetMaterial(chunk.Mesh.GetSurfaceCount() - 1, material);
            chunk.SurfaceFrames[chunk.Mesh.GetSurfaceCount() - 1] = frame;
        }
    }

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
    /// level's own grid is not read. <paramref name="sample"/> is <see cref="Height"/>, or with the player's copy the ground without decks.
    /// </summary>
    private static float CornerHeight(Func<float, float, float> sample, int x, int y, int dx, int dy) =>
        sample(x + (dx == 0 ? CornerInset : 1 - CornerInset), y + (dy == 0 ? CornerInset : 1 - CornerInset)) + Lift;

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
