using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Formats.Tex;
using Earth2150.Rendering;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Renders a <see cref="TerrainGrid"/> as chunked meshes with the tile-array shader, plus an optional water plane.
/// Godot space: game cell (x, y) covers X in [x, x+1] and Z in [y, y+1]; heights become Y.
/// </summary>
public partial class TerrainRenderer : Node3D
{
    public const int ChunkCells = 32;

    private static readonly Dictionary<int, Texture2DArray> TileSets = new();
    private static readonly Dictionary<int, Color[]> TileColors = new();

    // Option "Texturen hochskalieren" switched (at a map load or live): the tile sets load again (originals or upscaled).
    static TerrainRenderer() => TextureUpscale.Switched += TileSets.Clear;

    /// <summary>Numbers of the tile sets loaded as texture arrays.</summary>
    public static IEnumerable<int> LoadedTileSets => TileSets.Keys.ToArray();

    /// <summary>A live texture switch (Rendering.TextureSwitch): the prepared tile array becomes the cached set.</summary>
    public static void InstallTileSet(int number, Texture2DArray tiles) => TileSets[number] = tiles;

    /// <summary><see cref="TextureUpscale.Generation"/> the tile textures of this terrain were taken at.</summary>
    private int _textureGeneration = -1;

    private TerrainGrid? _grid;
    /// <summary>Bridge decks by cell: <see cref="SampleHeight"/> returns at least the deck there.</summary>
    private readonly Dictionary<(int X, int Y), float> _decks = new();

    /// <summary>
    /// Lays a bridge deck over a cell (or removes it with null): units, the camera and ground picking then use the
    /// deck height there. Set by level bridges and finished bridge pieces (see WorksVisuals).
    /// </summary>
    public void SetDeck(int x, int y, float? height)
    {
        if (height is { } h)
            _decks[(x, y)] = h;
        else
            _decks.Remove((x, y));
        _grid?.MarkHeightsChanged(x, y, x + 1, y + 1); // the cell's own vertices: the sampler draws a deck over its own cell
    }

    /// <summary>Chunks (by their first cell) whose vertices changed in <see cref="SetHeights"/> and are not rebuilt yet.</summary>
    private readonly HashSet<(int X, int Y)> _staleChunks = [];

    /// <summary>
    /// Takes new heights for the vertices <paramref name="x0"/>..<paramref name="x1"/> × <paramref name="y0"/>..<paramref name="y1"/>
    /// (builders' flatten and trench orders and sites levelling their ground, see SimWorld.Terraform and SimWorld.SiteGround) and
    /// only marks the chunks they touch: the caller rebuilds them once with <see cref="RebuildStaleChunks"/> after the last
    /// rectangle, so a chunk several rectangles touch is built once.
    /// </summary>
    public void SetHeights(int x0, int y0, int x1, int y1, Func<int, int, float> height)
    {
        if (_grid == null)
            return;
        x0 = Math.Max(x0, 0);
        y0 = Math.Max(y0, 0);
        x1 = Math.Min(x1, _grid.VerticesX - 1);
        y1 = Math.Min(y1, _grid.VerticesY - 1);
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
                _grid.Heights[y * _grid.VerticesX + x] = height(x, y);
        }

        _grid.MarkHeightsChanged(x0, y0, x1, y1);

        // Cells x0-1..x1 use these vertices; a vertex on a chunk border belongs to both chunks.
        for (var cy = Math.Max(y0 - 1, 0) / ChunkCells * ChunkCells; cy <= Math.Min(y1, _grid.CellsY - 1); cy += ChunkCells)
        {
            for (var cx = Math.Max(x0 - 1, 0) / ChunkCells * ChunkCells; cx <= Math.Min(x1, _grid.CellsX - 1); cx += ChunkCells)
                _staleChunks.Add((cx, cy));
        }
    }

    /// <summary>Rebuilds the chunks <see cref="SetHeights"/> marked, each once.</summary>
    public void RebuildStaleChunks()
    {
        if (_grid != null)
        {
            foreach (var (cx, cy) in _staleChunks)
            {
                if (GetNodeOrNull<MeshInstance3D>($"Chunk_{cx}_{cy}") is { } chunk)
                    chunk.Mesh = BuildChunk(_grid, cx, cy, Math.Min(ChunkCells, _grid.CellsX - cx), Math.Min(ChunkCells, _grid.CellsY - cy), _seam);
            }
        }

        _staleChunks.Clear();
    }

    /// <summary>Terrain height at a grid vertex, ignoring bridge decks (0 outside the map).</summary>
    public float VertexHeight(int x, int y) =>
        _grid == null || x < 0 || y < 0 || x >= _grid.VerticesX || y >= _grid.VerticesY ? 0 : _grid.HeightAt(x, y);

    /// <summary>
    /// The mesh of the chunk that draws cell (<paramref name="x"/>, <paramref name="y"/>) as it is built now (QA reads the heights and the
    /// split of a cell back from it): the chunk's first cell and its width in cells come out too (its vertices are a row of
    /// <c>cellsX + 1</c> a line, its indices six a cell in row-major order, see <see cref="BuildChunk"/>). Null outside the map or before
    /// <see cref="Build"/>.
    /// </summary>
    public ArrayMesh? ChunkMeshOf(int x, int y, out int firstX, out int firstY, out int cellsX)
    {
        firstX = x / ChunkCells * ChunkCells;
        firstY = y / ChunkCells * ChunkCells;
        cellsX = _grid == null ? 0 : Math.Min(ChunkCells, _grid.CellsX - firstX);
        return _grid == null || x < 0 || y < 0 || x >= _grid.CellsX || y >= _grid.CellsY
            ? null
            : GetNodeOrNull<MeshInstance3D>($"Chunk_{firstX}_{firstY}")?.Mesh as ArrayMesh;
    }

    private ShaderMaterial? _waterMaterial;
    /// <summary>Fog vision given to <see cref="SetFog"/> (applied again when the water material is swapped).</summary>
    private Texture2D? _fogVision;
    /// <summary>Whether the water material is the modern one (<see cref="WaterStyle"/>).</summary>
    private bool _modernWater;

    public Vector2 SizeCells => _grid == null ? Vector2.Zero : new Vector2(_grid.CellsX, _grid.CellsY);

    /// <summary>
    /// Fog of war vision texture (one texel per cell, see <see cref="FogOfWar"/>) for the water shader, which fades sun
    /// glints out of sight; the full-screen fog pass darkens everything else.
    /// </summary>
    public void SetFog(Texture2D vision)
    {
        _fogVision = vision;
        _waterMaterial?.SetShaderParameter("fog_vision", vision);
        _waterMaterial?.SetShaderParameter("fog_map_cells", SizeCells);
    }

    public void Build(TerrainGrid grid)
    {
        _grid = grid;
        _seam = null;
        foreach (var child in GetChildren())
            child.QueueFree();

        var material = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/terrain.gdshader") };
        SetTileTextures(material, grid.TileSet);
        material.SetShaderParameter("tile_map", CreateTileMap(grid));
        material.SetShaderParameter("map_cells", new Vector2(grid.CellsX, grid.CellsY));
        _terrainMaterial = material;

        for (var cy = 0; cy < grid.CellsY; cy += ChunkCells)
        {
            for (var cx = 0; cx < grid.CellsX; cx += ChunkCells)
            {
                var chunk = new MeshInstance3D
                {
                    Name = $"Chunk_{cx}_{cy}",
                    Mesh = BuildChunk(grid, cx, cy, Math.Min(ChunkCells, grid.CellsX - cx), Math.Min(ChunkCells, grid.CellsY - cy)),
                    MaterialOverride = material,
                };
                AddChild(chunk);
            }
        }

        var waterMaterial = CreateLiquidMaterial(grid.TileSet);
        _waterMaterial = waterMaterial;
        if (grid.WaterLevels != null)
        {
            // Original levels: each lake has its own surface level per vertex.
            for (var cy = 0; cy < grid.CellsY; cy += ChunkCells)
            {
                for (var cx = 0; cx < grid.CellsX; cx += ChunkCells)
                {
                    var mesh = BuildWaterChunk(grid, cx, cy, Math.Min(ChunkCells, grid.CellsX - cx), Math.Min(ChunkCells, grid.CellsY - cy), _seam);
                    if (mesh != null)
                        AddChild(new MeshInstance3D { Name = $"Water_{cx}_{cy}", Mesh = mesh, MaterialOverride = waterMaterial, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
                }
            }
        }
        else if (grid.WaterLevel is { } level)
        {
            AddChild(new MeshInstance3D
            {
                Name = "Water",
                Mesh = new PlaneMesh { Size = new Vector2(grid.CellsX, grid.CellsY), SubdivideWidth = 0, SubdivideDepth = 0 },
                Position = new Vector3(grid.CellsX / 2f, level, grid.CellsY / 2f),
                MaterialOverride = waterMaterial,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            });
        }

        HookQuality();
    }

    /// <summary>
    /// Water surface for quads touching a wet vertex. Corners without their own level (dry shore vertices) take the
    /// highest level of the quad so the surface stays flat and meets the shoreline; the depth fade hides the seam.
    /// With the outskirts (<paramref name="seam"/>, see <see cref="SetSeam"/>), vertices in the last rows without a level
    /// take the level the sea continues at, so the water reaches the edge and meets the sea there, over the ground as
    /// drawn.
    /// </summary>
    private static ArrayMesh? BuildWaterChunk(TerrainGrid grid, int x0, int y0, int cellsX, int cellsY, EdgeSeam? seam = null)
    {
        float LevelAt(int vx, int vy) => grid.WaterAt(vx, vy) is var own and > 0 ? own : seam?.Water(vx, vy) ?? 0f;
        bool Wet(int vx, int vy) => LevelAt(vx, vy) > (seam?.Height(vx, vy) ?? grid.HeightAt(vx, vy));
        var positions = new List<Vector3>();
        var colors = new List<Color>();
        var indices = new List<int>();
        for (var y = y0; y < y0 + cellsY; y++)
        {
            for (var x = x0; x < x0 + cellsX; x++)
            {
                if (!Wet(x, y) && !Wet(x + 1, y) && !Wet(x, y + 1) && !Wet(x + 1, y + 1))
                    continue;

                var max = Mathf.Max(Mathf.Max(LevelAt(x, y), LevelAt(x + 1, y)), Mathf.Max(LevelAt(x, y + 1), LevelAt(x + 1, y + 1)));
                float Level(int vx, int vy) => LevelAt(vx, vy) is var level and > 0 ? level : max;
                var start = positions.Count;
                positions.Add(new Vector3(x, Level(x, y), y));
                positions.Add(new Vector3(x + 1, Level(x + 1, y), y));
                positions.Add(new Vector3(x, Level(x, y + 1), y + 1));
                positions.Add(new Vector3(x + 1, Level(x + 1, y + 1), y + 1));
                // Alpha 0 at corners without a level of their own: the surface fades out where a lake ends over ground
                // below its level instead of stopping at a straight quad edge.
                foreach (var (vx, vy) in new[] { (x, y), (x + 1, y), (x, y + 1), (x + 1, y + 1) })
                    colors.Add(new Color(1, 1, 1, LevelAt(vx, vy) > 0 ? 1 : 0));
                indices.AddRange([start, start + 1, start + 3, start, start + 3, start + 2]);
            }
        }

        if (positions.Count == 0)
            return null;

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = positions.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = Enumerable.Repeat(Vector3.Up, positions.Count).ToArray();
        arrays[(int)Mesh.ArrayType.Color] = colors.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    /// <summary>Bilinear terrain height at a Godot X/Z position (for the camera and unit placement): the ground (<see cref="SampleGround"/>) or the bridge deck over the cell, if higher.</summary>
    public float SampleHeight(float x, float z)
    {
        var height = SampleGround(x, z, out var ix, out var iz);
        return _decks.Count > 0 && _decks.TryGetValue((ix, iz), out var deck) ? Mathf.Max(height, deck) : height;
    }

    /// <summary>The height of the deck laid over the cell (<see cref="SetDeck"/>), or NaN where there is none.</summary>
    public float DeckAt(int x, int y) => _decks.TryGetValue((x, y), out var deck) ? deck : float.NaN;

    /// <summary>
    /// Bilinear terrain height at a Godot X/Z position as <see cref="SampleHeight"/> takes it, without the bridge decks: the ground as the
    /// terrain's mesh draws it (the outskirts' seam at the map's edge included).
    /// </summary>
    public float SampleGround(float x, float z) => SampleGround(x, z, out _, out _);

    /// <summary>The ground's height; <paramref name="ix"/>, <paramref name="iz"/> receive the cell the position falls in (clamped to the map), which a bridge deck is looked up by.</summary>
    private float SampleGround(float x, float z, out int ix, out int iz)
    {
        if (_grid == null)
        {
            (ix, iz) = (int.MinValue, int.MinValue); // no cell: no deck is read
            return 0;
        }

        x = Mathf.Clamp(x, 0, _grid.VerticesX - 1.001f);
        z = Mathf.Clamp(z, 0, _grid.VerticesY - 1.001f);
        ix = (int)x;
        iz = (int)z;
        float fx = x - ix, fz = z - iz;
        // The last rows as drawn with the outskirts (see SetSeam), so units and the camera stay on the ground there.
        var band = OutskirtField.BorderRows;
        // No delegate for the grid's method (it would be a new one per call; picking marches a ray through this).
        var seam = _seam != null && (ix < band || iz < band || ix + 1 > _grid.CellsX - band || iz + 1 > _grid.CellsY - band)
            ? _seam.Height
            : null;
        float h00, h10, h01, h11;
        if (seam != null)
        {
            (h00, h10, h01, h11) = (seam(ix, iz), seam(ix + 1, iz), seam(ix, iz + 1), seam(ix + 1, iz + 1));
        }
        else
        {
            (h00, h10, h01, h11) = (_grid.HeightAt(ix, iz), _grid.HeightAt(ix + 1, iz), _grid.HeightAt(ix, iz + 1), _grid.HeightAt(ix + 1, iz + 1));
        }

        var top = Mathf.Lerp(h00, h10, fx);
        var bottom = Mathf.Lerp(h01, h11, fx);
        return Mathf.Lerp(top, bottom, fz);
    }

    /// <summary>
    /// Water surface height at a Godot X/Z position (highest lake level among the cell's corners; 0 where there is
    /// none). Lakes are flat, so no interpolation is needed; hover units and ships float on it.
    /// </summary>
    public float SampleWater(float x, float z)
    {
        if (_grid == null)
            return 0;
        int ix = Mathf.Clamp((int)x, 0, _grid.VerticesX - 1), iz = Mathf.Clamp((int)z, 0, _grid.VerticesY - 1);
        return Mathf.Max(Mathf.Max(_grid.WaterAt(ix, iz), _grid.WaterAt(ix + 1, iz)), Mathf.Max(_grid.WaterAt(ix, iz + 1), _grid.WaterAt(ix + 1, iz + 1)));
    }

    /// <summary>
    /// The surface the camera rests on: the ground, or the water surface where it is higher (lakes and seas), so the
    /// camera never dives under the water (its surface is not drawn from below).
    /// </summary>
    public float SampleSurface(float x, float z)
    {
        var ground = SampleHeight(x, z);
        var water = SampleWater(x, z);
        return water > ground ? water : ground;
    }

    /// <summary>First intersection of a ray with the terrain (ray march + bisection), or null.</summary>
    public Vector3? RayIntersect(Vector3 origin, Vector3 direction, float maxDistance = 2000f)
    {
        if (_grid == null)
            return null;

        direction = direction.Normalized();
        const float step = 0.5f;
        var previous = 0f;
        for (var t = step; t < maxDistance; t += step)
        {
            var p = origin + direction * t;
            if (p.Y > SampleHeight(p.X, p.Z))
            {
                previous = t;
                continue;
            }

            float lo = previous, hi = t;
            for (var i = 0; i < 12; i++)
            {
                var mid = (lo + hi) / 2;
                var m = origin + direction * mid;
                if (m.Y > SampleHeight(m.X, m.Z)) lo = mid;
                else hi = mid;
            }

            var hit = origin + direction * hi;
            var inside = hit.X >= 0 && hit.Z >= 0 && hit.X <= _grid.CellsX && hit.Z <= _grid.CellsY;
            return inside ? hit : null;
        }

        return null;
    }

    /// <summary>
    /// How the map's border meets the outskirts (from <see cref="OutskirtField"/>, set by <see cref="Outskirts.Attach"/>):
    /// <paramref name="Height"/> gives the vertices as drawn (the last rows continue the slope inside them),
    /// <paramref name="Slope"/> the normals' slopes in the band across the edge (shared with the outskirts' vertices, so
    /// the shading has no crease or line there), and <paramref name="Water"/> the level the sea continues at near the
    /// edge, so the map's water reaches the edge and meets the sea. Presentation only.
    /// </summary>
    public sealed record EdgeSeam(Func<int, int, float> Height, Func<float, float, float, (float X, float Z)> Slope, Func<int, int, float?> Water);

    private EdgeSeam? _seam;

    /// <summary>Whether a chunk starting at cx, cy reaches into the seam band along the map edge.</summary>
    private bool AtSeam(int cx, int cy) =>
        _grid != null && (cx <= OutskirtField.SeamBand || cy <= OutskirtField.SeamBand ||
                          cx + ChunkCells >= _grid.CellsX - OutskirtField.SeamBand || cy + ChunkCells >= _grid.CellsY - OutskirtField.SeamBand);

    /// <summary>Sets <see cref="_seam"/> and rebuilds the terrain and water chunks along the map edge.</summary>
    public void SetSeam(EdgeSeam? seam)
    {
        _seam = seam;
        if (_grid == null)
            return;
        _grid.MarkHeightsChanged();
        for (var cy = 0; cy < _grid.CellsY; cy += ChunkCells)
        {
            for (var cx = 0; cx < _grid.CellsX; cx += ChunkCells)
            {
                if (!AtSeam(cx, cy))
                    continue;
                int cellsX = Math.Min(ChunkCells, _grid.CellsX - cx), cellsY = Math.Min(ChunkCells, _grid.CellsY - cy);
                if (GetNodeOrNull<MeshInstance3D>($"Chunk_{cx}_{cy}") is { } chunk)
                    chunk.Mesh = BuildChunk(_grid, cx, cy, cellsX, cellsY, seam);
                // Original levels with per-vertex water only (generated maps have one plane over the whole map).
                if (_grid.WaterLevels == null || _waterMaterial == null)
                    continue;
                var water = BuildWaterChunk(_grid, cx, cy, cellsX, cellsY, seam);
                var node = GetNodeOrNull<MeshInstance3D>($"Water_{cx}_{cy}");
                if (node == null && water != null)
                    AddChild(new MeshInstance3D { Name = $"Water_{cx}_{cy}", Mesh = water, MaterialOverride = _waterMaterial, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
                else if (node != null)
                    node.Mesh = water;
            }
        }
    }

    /// <summary>
    /// Whether the terrain's mesh splits the cell (x, y) along its north-west to south-east diagonal: original levels store the split
    /// diagonal (0 is this one, 1 = north-east to south-west); otherwise the flatter diagonal by the heights drawn at the cell's corners.
    /// </summary>
    private static bool SplitsNorthwestSoutheast(TerrainGrid grid, int x, int y, float nw, float ne, float sw, float se) =>
        grid.Diagonals is { } diagonals ? diagonals[y * grid.CellsX + x] == 0 : Mathf.Abs(nw - se) <= Mathf.Abs(ne - sw);

    /// <summary>
    /// <see cref="SplitsNorthwestSoutheast(TerrainGrid, int, int, float, float, float, float)"/> for the cell as this terrain draws it
    /// now (the outskirts' seam at the map's edge included), the same decision as its mesh: for overlays that follow the ground.
    /// </summary>
    public bool SplitsNorthwestSoutheast(int x, int y) =>
        _grid == null || SplitsNorthwestSoutheast(_grid, x, y, VertexHeight(_grid, _seam, x, y), VertexHeight(_grid, _seam, x + 1, y),
            VertexHeight(_grid, _seam, x, y + 1), VertexHeight(_grid, _seam, x + 1, y + 1));

    /// <summary>The height the mesh draws at vertex (gx, gy): the outskirts' seam near the map's edge, else the level's own (as BuildChunk).</summary>
    private static float VertexHeight(TerrainGrid grid, EdgeSeam? seam, int gx, int gy)
    {
        var band = OutskirtField.SeamBand;
        return seam != null && (gx < band || gy < band || gx > grid.CellsX - band || gy > grid.CellsY - band) ? seam.Height(gx, gy) : grid.HeightAt(gx, gy);
    }

    private static ArrayMesh BuildChunk(TerrainGrid grid, int x0, int y0, int cellsX, int cellsY, EdgeSeam? seam = null)
    {
        var vx = cellsX + 1;
        var vy = cellsY + 1;
        var positions = new Vector3[vx * vy];
        var normals = new Vector3[vx * vy];
        var band = OutskirtField.SeamBand;
        for (var y = 0; y < vy; y++)
        {
            for (var x = 0; x < vx; x++)
            {
                int gx = x0 + x, gy = y0 + y;
                if (seam != null && (gx < band || gy < band || gx > grid.CellsX - band || gy > grid.CellsY - band))
                {
                    positions[y * vx + x] = new Vector3(gx, seam.Height(gx, gy), gy);
                    var (sx, sz) = seam.Slope(gx, gy, 1f);
                    normals[y * vx + x] = new Vector3(-sx, 1f, -sz).Normalized();
                    continue;
                }

                // Central differences over the whole grid so normals are continuous across chunk borders.
                positions[y * vx + x] = new Vector3(gx, grid.HeightAt(gx, gy), gy);
                var dx = grid.HeightAt(gx + 1, gy) - grid.HeightAt(gx - 1, gy);
                var dz = grid.HeightAt(gx, gy + 1) - grid.HeightAt(gx, gy - 1);
                normals[y * vx + x] = new Vector3(-dx, 2f, -dz).Normalized();
            }
        }

        var indices = new int[cellsX * cellsY * 6];
        var i = 0;
        for (var y = 0; y < cellsY; y++)
        {
            for (var x = 0; x < cellsX; x++)
            {
                int a = y * vx + x, b = a + 1, c = a + vx, d = c + 1;
                // Clockwise when seen from above (Godot front face).
                if (SplitsNorthwestSoutheast(grid, x0 + x, y0 + y, positions[a].Y, positions[b].Y, positions[c].Y, positions[d].Y))
                {
                    indices[i++] = a; indices[i++] = b; indices[i++] = d;
                    indices[i++] = a; indices[i++] = d; indices[i++] = c;
                }
                else
                {
                    indices[i++] = a; indices[i++] = b; indices[i++] = c;
                    indices[i++] = b; indices[i++] = d; indices[i++] = c;
                }
            }
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = positions;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Index] = indices;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    /// <summary>Per cell: R = tile layer, G = orientation bits, B = packed corner terrain types (TerrainTextures), A = 0.</summary>
    private static ImageTexture CreateTileMap(TerrainGrid grid)
    {
        var corners = TerrainTextures.CornerTypes(grid);
        var data = new float[grid.CellsX * grid.CellsY * 4];
        for (var c = 0; c < grid.CellsX * grid.CellsY; c++)
        {
            data[c * 4] = grid.Tiles[c];
            data[c * 4 + 1] = grid.TileOrientation[c];
            data[c * 4 + 2] = corners[c];
        }

        var bytes = new byte[data.Length * sizeof(float)];
        Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
        return ImageTexture.CreateFromImage(Image.CreateFromData(grid.CellsX, grid.CellsY, false, Image.Format.Rgbaf, bytes));
    }

    /// <summary>
    /// The level's liquid is lava instead of water (set before <see cref="Build"/>): MIS mode 2, which only Volcanic and
    /// Lava Pits levels use, next to the original LAVA.TEX animation in TerrainsEx.wd.
    /// </summary>
    public bool Lava { get; set; }

    /// <summary>Water (or lava, see <see cref="Lava"/>) shaded with the original animation frames and colours.</summary>
    private ShaderMaterial CreateLiquidMaterial(int tileSet)
    {
        if (Lava)
        {
            var lava = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/lava.gdshader") };
            if (TerrainTextures.LiquidFrames("LAVA.TEX") is { } frames)
            {
                lava.SetShaderParameter("lava_frames", frames.Frames);
                lava.SetShaderParameter("frame_count", frames.Frames.GetLayers());
            }

            return lava;
        }

        // Option "Neues Wasser" (remembered so a change of the option can swap the material, see SyncWaterStyle).
        _modernWater = WaterStyle.Modern;
        if (_modernWater)
            return CreateModernWater(tileSet);

        var water = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/water.gdshader") };
        water.SetShaderParameter("wave_normals", TerrainTextures.WaveNormals());
        if (TerrainTextures.LiquidFrames("WATER.TEX") is { } sheen)
        {
            water.SetShaderParameter("sheen_frames", sheen.Frames);
            water.SetShaderParameter("sheen_frame_count", sheen.Frames.GetLayers());
        }

        // Winter water is icier and clearer.
        if (tileSet == 1)
        {
            water.SetShaderParameter("shallow_color", new Color(0.24f, 0.4f, 0.46f));
            water.SetShaderParameter("deep_color", new Color(0.04f, 0.13f, 0.2f));
        }

        return water;
    }

    /// <summary>
    /// The modern water (<see cref="WaterStyle"/>): the surface (shaders/water_modern.gdshader) with the absorption and
    /// caustics pass (water_modern_absorb.gdshader) as its next pass, drawn just before it by its lower render priority.
    /// </summary>
    private static ShaderMaterial CreateModernWater(int tileSet)
    {
        var absorb = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/water_modern_absorb.gdshader"), RenderPriority = -1 };
        var water = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/water_modern.gdshader"), NextPass = absorb };
        water.SetShaderParameter("wave_normals", TerrainTextures.WaveNormals());
        // Winter water is icier and clearer.
        if (tileSet == 1)
        {
            water.SetShaderParameter("shallow_color", new Color(0.3f, 0.5f, 0.56f));
            water.SetShaderParameter("deep_color", new Color(0.05f, 0.16f, 0.24f));
            absorb.SetShaderParameter("absorption", new Vector3(0.32f, 0.11f, 0.075f));
        }

        return water;
    }

    /// <summary>The modern water draws the wakes of ships and hover units moving this frame (<see cref="WaterWakes"/>).</summary>
    public override void _Process(double delta)
    {
        if (_modernWater && !Lava && _waterMaterial != null)
        {
            var focus = GetViewport().GetCamera3D()?.GlobalPosition ?? Vector3.Zero;
            WaterWakes.Upload(_waterMaterial, new Vector2(focus.X, focus.Z));
        }
    }

    /// <summary>
    /// Follows the "Neues Wasser" option live (<see cref="WaterStyle.Changed"/>): builds the other water material and puts
    /// it on the map's water and the outskirts' sea. Lava stays as it is.
    /// </summary>
    private void SyncWaterStyle()
    {
        if (Lava || _grid == null || _waterMaterial is not { } old || WaterStyle.Modern == _modernWater)
            return;
        var fresh = CreateLiquidMaterial(_grid.TileSet);
        _waterMaterial = fresh;
        ApplyQuality();
        // The sea beyond the edge gets a copy without the fog vision, as when the level was loaded.
        GetNodeOrNull<Outskirts>("Outskirts")?.SetLiquid((ShaderMaterial)fresh.Duplicate());
        foreach (var child in GetChildren())
        {
            if (child is MeshInstance3D mesh && mesh.MaterialOverride == old)
                mesh.MaterialOverride = fresh;
        }

        if (_fogVision != null)
            SetFog(_fogVision);
    }

    private ShaderMaterial? _terrainMaterial;
    private bool _qualityHooked, _qualitySubscribed;

    /// <summary>The terrain material of the chunks (null before <see cref="Build"/>); the outskirts draw with a copy.</summary>
    public ShaderMaterial? TerrainMaterial => _terrainMaterial;

    /// <summary>The water (or lava) material (null before <see cref="Build"/>); the outskirts' sea uses a copy.</summary>
    public ShaderMaterial? LiquidMaterial => _waterMaterial;

    /// <summary>Follows the texture quality setting (RenderQuality) on the terrain and water materials.</summary>
    private void HookQuality()
    {
        ApplyQuality();
        if (!_qualityHooked)
        {
            // Subscribed only while in the tree (the terrain may be taken out, e.g. while another layer is shown).
            _qualityHooked = true;
            TreeEntered += () =>
            {
                SubscribeQuality(true);
                ApplyQuality();
                SyncWaterStyle();
            };
            TreeExiting += () => SubscribeQuality(false);
        }

        SubscribeQuality(IsInsideTree());
    }

    private void SubscribeQuality(bool on)
    {
        if (on == _qualitySubscribed)
            return;
        _qualitySubscribed = on;
        if (on)
        {
            RenderQuality.Changed += ApplyQuality;
            WaterStyle.Changed += SyncWaterStyle;
            TextureUpscale.Applied += RefreshTileTextures;
            RefreshTileTextures(); // switched while this terrain was out of the tree (the campaign's other world)
        }
        else
        {
            RenderQuality.Changed -= ApplyQuality;
            WaterStyle.Changed -= SyncWaterStyle;
            TextureUpscale.Applied -= RefreshTileTextures;
        }
    }

    /// <summary>
    /// The tile set and everything derived from it (relief, detail, cliff layers) on a terrain material: the map's and
    /// the outskirts' copy. 64 texels per tile, more when upscaled.
    /// </summary>
    private void SetTileTextures(ShaderMaterial material, int tileSet)
    {
        var tiles = LoadTileSet(tileSet);
        material.SetShaderParameter("tiles", tiles);
        material.SetShaderParameter("tile_texels", (float)tiles.GetWidth());
        // Remaster: relief, soft tile borders and detail derived from the tile set (see TerrainTextures).
        material.SetShaderParameter("tile_normals", TerrainTextures.TileNormals(tileSet));
        var (detail, typeColors) = TerrainTextures.TypeDetail(tileSet);
        material.SetShaderParameter("type_detail", detail);
        material.SetShaderParameter("type_color", typeColors);
        material.SetShaderParameter("type_albedo", TerrainTextures.TypeAlbedo(tileSet));
        _textureGeneration = TextureUpscale.Generation;
    }

    /// <summary>After a texture switch (option "Texturen hochskalieren", live or at a map load): the new tiles on the map and its outskirts.</summary>
    private void RefreshTileTextures()
    {
        if (_grid == null || _terrainMaterial == null || _textureGeneration == TextureUpscale.Generation)
            return;
        SetTileTextures(_terrainMaterial, _grid.TileSet);
        if (GetNodeOrNull<Outskirts>("Outskirts")?.GroundMaterial is { } outskirts)
            SetTileTextures(outskirts, _grid.TileSet);
    }

    /// <summary>Number n of the map's tile set (Terrains\TERENn.TEX), 0 before <see cref="Build"/>.</summary>
    public int TileSetNumber => _grid?.TileSet ?? 0;

    /// <summary>The tile array the map's material shows (tests and debug checks of a texture switch).</summary>
    public Texture2DArray? TileTextures => _terrainMaterial?.GetShaderParameter("tiles").As<Texture2DArray>();

    private void ApplyQuality()
    {
        _terrainMaterial?.SetShaderParameter("quality", RenderQuality.Level);
        _waterMaterial?.SetShaderParameter("quality", RenderQuality.Level);
        // The modern water's absorption pass (null for the default water and lava).
        (_waterMaterial?.NextPass as ShaderMaterial)?.SetShaderParameter("quality", RenderQuality.Level);
    }

    /// <summary>Average colour of every tile in a set (its 1x1 mip), e.g. for the minimap.</summary>
    public static Color[] TileAverageColors(int number)
    {
        if (TileColors.TryGetValue(number, out var cached))
            return cached;

        var tex = LoadTileSetFile(number);
        var colors = tex.Frames.Select(f =>
        {
            var last = f.Mips[^1];
            return new Color(last[0] / 255f, last[1] / 255f, last[2] / 255f);
        }).ToArray();
        TileColors[number] = colors;
        return colors;
    }

    private static TexFile LoadTileSetFile(int number) =>
        TexFile.Parse(GameAssets.RequireFiles().Read($"Terrains\\TEREN{number}.TEX"));

    /// <summary>Terrains\TERENn.TEX (512 tiles of 64x64 with full mip chains) as a Texture2DArray, cached.</summary>
    public static Texture2DArray LoadTileSet(int number)
    {
        if (TileSets.TryGetValue(number, out var cached))
            return cached;

        var tex = LoadTileSetFile(number);
        var images = new Godot.Collections.Array<Image>();
        // Option "Texturen hochskalieren": all tiles from the active method's cache, else the originals.
        foreach (var frame in TextureUpscale.LoadFrames($"terrains\\teren{number}.tex", tex.Frames.Count) ?? tex.Frames)
            images.Add(TextureFactory.CreateImage(frame));

        var array = new Texture2DArray();
        array.CreateFromImages(images);
        TileSets[number] = array;
        return array;
    }
}
