using System.Diagnostics;
using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Menu;
using Earth2150.Rendering;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Non-playable landscape around a level (option "Umgebung jenseits des Kartenrands", <c>--outskirts=on|off</c>):
/// the ground continues beyond the map edge so the world does not end in a black void. Presentation only: it is not in
/// the simulation, the navigation grid, ground picking (<see cref="TerrainRenderer.RayIntersect"/> stays on the map),
/// the minimap or the camera limits. A child of the <see cref="TerrainRenderer"/>, so the underground view hides it
/// with the surface.
/// <para>Shape and types come from <see cref="OutskirtField"/> (deterministic per level id). The mesh is a set of
/// square rings around the map whose vertex spacing doubles outwards (1, 2, 4 … 128 cells; about 4,100 cells in all,
/// so even the lowest camera sees mountains, not the end of the world, on the horizon), with skirts hiding the cracks
/// between rings. It is drawn with the map's own terrain shader in its outskirts mode: the map's tiles continue
/// mirrored for about a cell, then the level's terrain types (its own plain tiles, projected from the side on slopes)
/// follow two generated type maps, and the ground is slightly desaturated and darkened outward as the border cue.
/// Weather, snow, wetness and day/night act on it like on the map. Where the edge lies under water, the water goes on
/// at the edge's own level in the level's water (or lava) material, and the level's own trees and stones are scattered
/// over the land near the map (one MultiMesh per kind). If anything fails, the caller falls back to the void.</para>
/// </summary>
public partial class Outskirts : Node3D
{
    /// <summary>Rings around the map: vertex spacing and width in cells.</summary>
    private static readonly (int Step, int Width)[] Rings = [(1, 24), (2, 32), (4, 64), (8, 128), (16, 256), (32, 512), (64, 1024), (128, 2048)];
    /// <summary>Near type map: cells per texel and reach beyond the map; the far map covers the rest.</summary>
    private const int NearTexel = 4, NearReach = 1024, FarTexel = 32;
    private const int ChunkSteps = 64;

    private static bool? _forced;

    /// <summary>Whether levels get outskirts: the option, unless <c>--outskirts=on|off</c> decides.</summary>
    public static bool Enabled
    {
        get
        {
            _forced ??= OS.GetCmdlineUserArgs().Select(a => a.StartsWith("--outskirts=", StringComparison.OrdinalIgnoreCase) ? a[12..] : null)
                .LastOrDefault(a => a != null) is { } value
                ? !(value.Equals("off", StringComparison.OrdinalIgnoreCase) || value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase))
                : null;
            if (_forced is { } forced)
                return forced;
            GameSettings.EnsureLoaded();
            return GameSettings.Outskirts;
        }
    }

    /// <summary>Milliseconds the last generation took (field, meshes and type maps).</summary>
    public static double LastGenerationMs { get; private set; }

    private ShaderMaterial? _material;
    private ShaderMaterial? _seaMaterial;

    /// <summary>The ground's material: a copy of the map's terrain material in its outskirts mode.</summary>
    public ShaderMaterial? GroundMaterial => _material;

    /// <summary>The sea's water (or lava) material, or null without a sea.</summary>
    public ShaderMaterial? SeaMaterial => _seaMaterial;

    private static readonly string[] Nature = ["TREE", "STONE", "ROCK", "BUSH", "PLANT", "PALM", "CACT", "GRASS"];
    private bool _subscribed;

    /// <summary>
    /// Generates the outskirts of a level and adds them under <paramref name="terrain"/> (after its Build). Returns null
    /// when the terrain has no material (nothing built) or generation failed (logged; the caller shows the void).
    /// </summary>
    public static Outskirts? Attach(TerrainRenderer terrain, TerrainGrid grid, string levelId, Node3D? scenery = null)
    {
        if (terrain.TerrainMaterial is not { } source)
            return null;
        var clock = Stopwatch.StartNew();
        OutskirtField field;
        Outskirts node;
        (int Vertices, int Chunks) stats;
        int decoration;
        try
        {
            field = new OutskirtField(grid, TerrainTextures.CornerTypes(grid), OutskirtField.Seed(levelId));
            node = new Outskirts { Name = "Outskirts" };
            stats = node.Build(field, source, terrain.LiquidMaterial, grid.TileSet);
            decoration = scenery != null ? node.Scatter(field, scenery) : 0;
        }
        catch (Exception e)
        {
            // Presentation only: a level must never fail to load because of its surroundings.
            GD.PushError($"Outskirts {levelId}: {e}");
            return null;
        }

        terrain.AddChild(node);
        // The level's own border rows give way to the rows inside them, on the map and in the mirrored strip beyond it.
        source.SetShaderParameter("seam_rows", OutskirtField.TileRows);
        node._material?.SetShaderParameter("seam_rows", OutskirtField.TileRows);
        // The map's last rows as drawn continue the slope inside them, take their normals across the edge (smoothed over
        // the seam band, so the shading has no crease or line there), and its water reaches the edge where the sea goes on.
        terrain.SetSeam(new TerrainRenderer.EdgeSeam(field.VisualHeight, field.SlopeAt, field.EdgeWaterLevel));
        // The light barrier along the ground's closed border (option "Kartengrenze anzeigen").
        node.AddChild(MapBoundary.Create(terrain, node, field, grid.Margin));
        if (scenery != null)
            SettleBorderObjects(field, grid, scenery);
        LastGenerationMs = clock.Elapsed.TotalMilliseconds;
        GD.Print($"Outskirts {levelId}: {stats.Vertices} vertices in {stats.Chunks} chunks, sea {(field.SeaLevel is { } sea ? sea.ToString("0.##") : "none")}, {decoration} scenery, " +
                 $"{LastGenerationMs:0} ms; {field.Describe()}");
        return node;
    }

    /// <summary>
    /// The level's objects in the border rows (placed on the level's heights at the cell centre, see LevelLoader) move
    /// with the ground as drawn there (<see cref="OutskirtField.VisualHeight"/>), so they neither float nor sink.
    /// Bridge pieces keep their place (their decks carry units at a fixed height).
    /// </summary>
    private static void SettleBorderObjects(OutskirtField field, TerrainGrid grid, Node3D scenery)
    {
        var band = OutskirtField.BorderRows;
        foreach (var model in scenery.GetChildren().OfType<Node3D>())
        {
            if (model is TerrainRenderer or Outskirts)
                continue;
            int x = (int)MathF.Floor(model.Position.X), y = (int)MathF.Floor(model.Position.Z);
            if (x < 0 || y < 0 || x >= grid.CellsX || y >= grid.CellsY || model.GetNodeOrNull("Deck") != null)
                continue;
            if (x >= band && y >= band && x < grid.CellsX - band && y < grid.CellsY - band)
                continue;
            var drawn = (field.VisualHeight(x, y) + field.VisualHeight(x + 1, y) + field.VisualHeight(x, y + 1) + field.VisualHeight(x + 1, y + 1)) / 4f;
            var level = (grid.HeightAt(x, y) + grid.HeightAt(x + 1, y) + grid.HeightAt(x, y + 1) + grid.HeightAt(x + 1, y + 1)) / 4f;
            model.Position += new Vector3(0, drawn - level, 0);
        }
    }

    public override void _EnterTree()
    {
        if (!_subscribed)
        {
            _subscribed = true;
            RenderQuality.Changed += ApplyQuality;
        }

        ApplyQuality();
    }

    public override void _ExitTree()
    {
        if (_subscribed)
        {
            _subscribed = false;
            RenderQuality.Changed -= ApplyQuality;
        }
    }

    private void ApplyQuality() => _material?.SetShaderParameter("quality", RenderQuality.Level);

    /// <summary>
    /// Per terrain type the undecorated plain tiles among layers type * 16 + 0..7 (all four corners of that type, no
    /// decoration flag in TERENn.dat) as a bit mask; all eight when the table is missing.
    /// </summary>
    private static int[] PlainTiles(int tileSet)
    {
        var masks = Enumerable.Repeat(255, 8).ToArray();
        try
        {
            var codes = Formats.Lnd.TileSet.Load(GameAssets.RequireFiles(), tileSet - 1).Codes;
            for (var t = 0; t < 8; t++)
            {
                int plain = 0, clean = 0;
                for (var k = 0; k < 8; k++)
                {
                    var code = codes[t * 16 + k];
                    if ((code & 7) != t || ((code >> 3) & 7) != t || ((code >> 6) & 7) != t || ((code >> 9) & 7) != t)
                        continue;
                    plain |= 1 << k;
                    if ((code & 0x1000) == 0)
                        clean |= 1 << k;
                }

                masks[t] = clean != 0 ? clean : plain != 0 ? plain : 255;
            }
        }
        catch (Exception e)
        {
            GD.PushWarning($"Outskirts: TEREN{tileSet}.dat: {e.Message}");
        }

        return masks;
    }

    private (int Vertices, int Chunks) Build(OutskirtField field, ShaderMaterial source, ShaderMaterial? liquid, int tileSet)
    {
        int width = field.Width, height = field.Height;
        var material = (ShaderMaterial)source.Duplicate();
        material.SetShaderParameter("outskirts", true);
        material.SetShaderParameter("outskirt_plain", PlainTiles(tileSet));
        var (near, nearRect) = TypeMap(field, -NearReach, -NearReach, width + 2 * NearReach, height + 2 * NearReach, NearTexel);
        var reach = Rings.Sum(r => r.Width) + FarTexel;
        var (far, farRect) = TypeMap(field, -reach, -reach, width + 2 * reach, height + 2 * reach, FarTexel);
        material.SetShaderParameter("outskirt_near", near);
        material.SetShaderParameter("outskirt_near_rect", nearRect);
        material.SetShaderParameter("outskirt_far", far);
        material.SetShaderParameter("outskirt_far_rect", farRect);
        _material = material;

        // Patches of every ring (four sides), split into chunks for culling, built in parallel.
        var patches = new List<(float[] Xs, float[] Zs, int Step, int Ring)>();
        float x0 = 0, z0 = 0, x1 = width, z1 = height;
        for (var ring = 0; ring < Rings.Length; ring++)
        {
            var (step, w) = Rings[ring];
            float ox0 = x0 - w, oz0 = z0 - w, ox1 = x1 + w, oz1 = z1 + w;
            void Add(float ax, float bx, float az, float bz)
            {
                var xs = Coordinates(ax, bx, step);
                var zs = Coordinates(az, bz, step);
                for (var i = 0; i < xs.Length - 1; i += ChunkSteps)
                {
                    for (var j = 0; j < zs.Length - 1; j += ChunkSteps)
                        patches.Add((xs[i..Math.Min(i + ChunkSteps + 1, xs.Length)], zs[j..Math.Min(j + ChunkSteps + 1, zs.Length)], step, ring));
                }
            }

            Add(ox0, ox1, oz0, z0); // north
            Add(ox0, ox1, z1, oz1); // south
            Add(ox0, x0, z0, z1); // west
            Add(x1, ox1, z0, z1); // east
            (x0, z0, x1, z1) = (ox0, oz0, ox1, oz1);
        }

        var meshes = new (Vector3[] Positions, Vector3[] Normals, int[] Indices)[patches.Count];
        Parallel.For(0, patches.Count, i => meshes[i] = BuildPatch(field, patches[i].Xs, patches[i].Zs, patches[i].Step));
        var vertices = 0;
        for (var i = 0; i < patches.Count; i++)
        {
            var (positions, normals, indices) = meshes[i];
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = positions;
            arrays[(int)Mesh.ArrayType.Normal] = normals;
            arrays[(int)Mesh.ArrayType.Index] = indices;
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            vertices += positions.Length;
            AddChild(new MeshInstance3D
            {
                Name = $"Ring{patches[i].Ring}_{i}",
                Mesh = mesh,
                MaterialOverride = material,
                // Only the rings near the map lie within the sun's shadow distance.
                CastShadow = patches[i].Ring <= 2 ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off,
            });
        }

        if (field.SeaLevel != null && liquid != null)
            AddSea(field, (ShaderMaterial)liquid.Duplicate(), width, height);
        ApplyQuality();
        return (vertices, patches.Count);
    }

    /// <summary>
    /// Sparse decoration: the level's own small scenery (trees, bushes, rocks: models under <paramref name="scenery"/>
    /// at most 3 cells wide) scattered over the land up to 180 cells beyond the edge, at about the level's density in noisy
    /// clusters, one MultiMesh per kind (one draw each). Returns the number of instances.
    /// </summary>
    private int Scatter(OutskirtField field, Node3D scenery)
    {
        var kinds = new Dictionary<string, (ArrayMesh? Mesh, int Count)>();
        foreach (var model in scenery.GetChildren().OfType<Node3D>())
        {
            // Only the passive nature objects (PA_TREE…, PA_STONE…): no city ruins, trash, walls or bridges.
            var name = model.Name.ToString().ToUpperInvariant();
            if (!name.StartsWith("PA_") || !Nature.Any(name.Contains) || model.GetNodeOrNull("Deck") != null)
                continue;
            var meshes = model.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>().Where(m => m.Mesh != null && m.Visible).ToList();
            if (meshes.Count is 0 or > 6)
                continue;
            var key = string.Join("|", meshes.Select(m => m.Mesh.GetRid().Id));
            if (kinds.TryGetValue(key, out var known))
            {
                kinds[key] = (known.Mesh, known.Count + 1);
                continue;
            }

            ArrayMesh? merged = null;
            if (meshes.All(m => MeshBatcher.CanMerge(m, allowOverrides: true)))
            {
                merged = MeshBatcher.Merge(meshes.Select(m => (m, Relative(model, m))).ToList());
                var box = merged.GetAabb();
                if (box.Size.X > 3f || box.Size.Z > 3f || box.Size.Y > 8f || box.Size.Y < 0.2f)
                    merged = null;
            }

            kinds[key] = (merged, 1);
        }

        var usable = kinds.Values.Where(k => k.Mesh != null).ToList();
        var total = usable.Sum(k => k.Count);
        if (total < 3)
            return 0;

        // About the level's own density, in clusters; candidates on a jittered 4-cell grid.
        var density = MathF.Min(total / (float)(field.Width * field.Height), 0.05f);
        const int grid = 4, reach = 180, margin = 6;
        var seed = field.SeedValue + 77u;
        var transforms = usable.Select(_ => new List<Transform3D>()).ToList();
        for (var gz = -reach; gz < field.Height + reach; gz += grid)
        {
            for (var gx = -reach; gx < field.Width + reach; gx += grid)
            {
                if (gx > -margin - grid && gx < field.Width + margin && gz > -margin - grid && gz < field.Height + margin)
                    continue;
                float x = gx + OutskirtField.Hash(gx, gz, seed) * grid, z = gz + OutskirtField.Hash(gx, gz, seed + 1) * grid;
                var outside = MathF.Max(MathF.Max(-x, x - field.Width), MathF.Max(-z, z - field.Height));
                if (outside < margin)
                    continue;
                var cluster = Math.Clamp((OutskirtField.Noise(x / 35f, z / 35f, seed + 2) - 0.4f) / 0.3f, 0f, 1f);
                if (OutskirtField.Hash(gx, gz, seed + 3) > density * grid * grid * 3f * cluster)
                    continue;
                var h = field.HeightAt(x, z);
                if (field.SeaLevel is { } sea && h < sea + 0.4f)
                    continue;
                var dx = field.HeightAt(x + 1, z) - field.HeightAt(x - 1, z);
                var dz = field.HeightAt(x, z + 1) - field.HeightAt(x, z - 1);
                if (dx * dx + dz * dz > 1.2f)
                    continue;
                // A kind by the level's own mix.
                var pick = OutskirtField.Hash(gx, gz, seed + 4) * total;
                var kind = 0;
                for (; kind < usable.Count - 1 && pick >= usable[kind].Count; kind++)
                    pick -= usable[kind].Count;
                var yaw = OutskirtField.Hash(gx, gz, seed + 5) * Mathf.Tau;
                var scale = 0.85f + OutskirtField.Hash(gx, gz, seed + 6) * 0.3f;
                transforms[kind].Add(new Transform3D(new Basis(Vector3.Up, yaw).Scaled(Vector3.One * scale), new Vector3(x, h - 0.05f, z)));
            }
        }

        var placed = 0;
        for (var k = 0; k < usable.Count; k++)
        {
            if (transforms[k].Count == 0)
                continue;
            var multimesh = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = usable[k].Mesh, InstanceCount = transforms[k].Count };
            for (var i = 0; i < transforms[k].Count; i++)
                multimesh.SetInstanceTransform(i, transforms[k][i]);
            AddChild(new MultiMeshInstance3D { Name = $"Scenery{k}", Multimesh = multimesh });
            placed += transforms[k].Count;
        }

        return placed;
    }

    /// <summary>Transform of a mesh relative to its model (the model's own placement left out).</summary>
    private static Transform3D Relative(Node3D model, Node3D node)
    {
        var transform = Transform3D.Identity;
        for (var current = node; current != null && current != model; current = current.GetParent() as Node3D)
            transform = current.Transform * transform;
        return transform;
    }

    /// <summary>a, a + step, … and b itself (the last interval may be shorter).</summary>
    private static float[] Coordinates(float a, float b, int step)
    {
        var list = new List<float>();
        for (var v = a; v < b - 0.001f; v += step)
            list.Add(v);
        list.Add(b);
        return list.ToArray();
    }

    /// <summary>
    /// One chunk: a height grid with central-difference normals (one extra sample around it), triangles split along the
    /// flatter diagonal, and skirts hanging down from all four borders against cracks between rings of different spacing.
    /// </summary>
    private static (Vector3[], Vector3[], int[]) BuildPatch(OutskirtField field, float[] xs, float[] zs, int step)
    {
        int nx = xs.Length, nz = zs.Length;
        var h = new float[(nx + 2) * (nz + 2)];
        float X(int i) => i < 0 ? xs[0] - step : i >= nx ? xs[nx - 1] + step : xs[i];
        float Z(int j) => j < 0 ? zs[0] - step : j >= nz ? zs[nz - 1] + step : zs[j];
        for (var j = -1; j <= nz; j++)
        {
            for (var i = -1; i <= nx; i++)
                h[(j + 1) * (nx + 2) + i + 1] = field.HeightAt(X(i), Z(j));
        }

        float H(int i, int j) => h[(j + 1) * (nx + 2) + i + 1];
        var skirt = step * 1.5f + 1f;
        var count = nx * nz;
        var skirtCount = 2 * (nx + nz);
        var positions = new Vector3[count + skirtCount];
        var normals = new Vector3[count + skirtCount];
        for (var j = 0; j < nz; j++)
        {
            for (var i = 0; i < nx; i++)
            {
                positions[j * nx + i] = new Vector3(xs[i], H(i, j), zs[j]);
                // Next to the map the normals come from the field's seam slope, which the map's last rows share.
                var (dx, dz) = step == 1 && field.InSeamBand(xs[i], zs[j])
                    ? field.SlopeAt(xs[i], zs[j], 1f)
                    : ((H(i + 1, j) - H(i - 1, j)) / (X(i + 1) - X(i - 1)), (H(i, j + 1) - H(i, j - 1)) / (Z(j + 1) - Z(j - 1)));
                normals[j * nx + i] = new Vector3(-dx, 1f, -dz).Normalized();
            }
        }

        var indices = new List<int>((nx - 1) * (nz - 1) * 6 + skirtCount * 12);
        for (var j = 0; j < nz - 1; j++)
        {
            for (var i = 0; i < nx - 1; i++)
            {
                int a = j * nx + i, b = a + 1, c = a + nx, d = c + 1;
                if (MathF.Abs(positions[a].Y - positions[d].Y) <= MathF.Abs(positions[b].Y - positions[c].Y))
                    indices.AddRange([a, b, d, a, d, c]);
                else
                    indices.AddRange([a, b, c, b, d, c]);
            }
        }

        // Skirts: each border vertex gets a copy below it; both windings, so they show from either side.
        var next = count;
        void Skirt(IReadOnlyList<int> edge)
        {
            var first = next;
            foreach (var v in edge)
            {
                positions[next] = positions[v] - new Vector3(0, skirt, 0);
                normals[next] = normals[v];
                next++;
            }

            for (var k = 0; k < edge.Count - 1; k++)
            {
                int a = edge[k], b = edge[k + 1], c = first + k, d = first + k + 1;
                indices.AddRange([a, b, d, a, d, c, a, d, b, a, c, d]);
            }
        }

        Skirt(Enumerable.Range(0, nx).ToArray());
        Skirt(Enumerable.Range(0, nx).Select(i => (nz - 1) * nx + i).ToArray());
        Skirt(Enumerable.Range(0, nz).Select(j => j * nx).ToArray());
        Skirt(Enumerable.Range(0, nz).Select(j => j * nx + nx - 1).ToArray());
        return (positions, normals, indices.ToArray());
    }

    /// <summary>
    /// Terrain types of the generated ground on a grid (one texel per <paramref name="texel"/> cells): two layers of
    /// type weights (types 0-3, 4-7; soft over about two texels), mipmapped, that the shader blends bilinearly and then
    /// sharpens with noise. Returns the texture and its rectangle (origin, size) in cells.
    /// </summary>
    private static (Texture2DArray, Vector4) TypeMap(OutskirtField field, float x0, float z0, float sizeX, float sizeZ, int texel)
    {
        int w = (int)MathF.Ceiling(sizeX / texel), h = (int)MathF.Ceiling(sizeZ / texel);
        var heights = new float[(w + 2) * (h + 2)];
        Parallel.For(-1, h + 1, j =>
        {
            for (var i = -1; i <= w; i++)
                heights[(j + 1) * (w + 2) + i + 1] = field.HeightAt(x0 + (i + 0.5f) * texel, z0 + (j + 0.5f) * texel);
        });
        var types = new byte[w * h];
        Parallel.For(0, h, j =>
        {
            for (var i = 0; i < w; i++)
            {
                float H(int di, int dj) => heights[(j + 1 + dj) * (w + 2) + i + 1 + di];
                var dx = (H(1, 0) - H(-1, 0)) / (2f * texel);
                var dz = (H(0, 1) - H(0, -1)) / (2f * texel);
                types[j * w + i] = (byte)field.TypeAt(x0 + (i + 0.5f) * texel, z0 + (j + 0.5f) * texel, H(0, 0), MathF.Sqrt(dx * dx + dz * dz));
            }
        });

        // Majority filter, twice: the classification flips between similar types from texel to texel, and single
        // texels would show as square blots; they take their neighbourhood's type, so regions get smooth borders.
        var filtered = new byte[w * h];
        for (var pass = 0; pass < 2; pass++)
        {
            var source = types;
            var target = filtered;
            Parallel.For(0, h, j =>
            {
                Span<int> votes = stackalloc int[8];
                for (var i = 0; i < w; i++)
                {
                    votes.Clear();
                    for (var dj = -1; dj <= 1; dj++)
                    {
                        var row = Math.Clamp(j + dj, 0, h - 1) * w;
                        for (var di = -1; di <= 1; di++)
                            votes[source[row + Math.Clamp(i + di, 0, w - 1)]] += (2 - Math.Abs(di)) * (2 - Math.Abs(dj));
                    }

                    int own = source[j * w + i], best = own;
                    for (var t = 0; t < 8; t++)
                    {
                        if (votes[t] > votes[best])
                            best = t;
                    }

                    target[j * w + i] = (byte)best;
                }
            });
            (types, filtered) = (filtered, types);
        }

        // Weights: each type's share in a 3x3 tent around the texel. Bilinear one-hot weights would give stair-stepped
        // borders along the texel grid; these blend over two texels and the shader cuts them into ragged edges.
        var a = new byte[w * h * 4];
        var b = new byte[w * h * 4];
        Parallel.For(0, h, j =>
        {
            Span<int> share = stackalloc int[8];
            for (var i = 0; i < w; i++)
            {
                share.Clear();
                for (var dj = -1; dj <= 1; dj++)
                {
                    var row = Math.Clamp(j + dj, 0, h - 1) * w;
                    for (var di = -1; di <= 1; di++)
                        share[types[row + Math.Clamp(i + di, 0, w - 1)]] += (2 - Math.Abs(di)) * (2 - Math.Abs(dj));
                }

                for (var t = 0; t < 8; t++)
                {
                    if (share[t] > 0)
                        (t < 4 ? a : b)[(j * w + i) * 4 + (t & 3)] = (byte)(share[t] * 255 / 16);
                }
            }
        });

        var layers = new Godot.Collections.Array<Image>();
        foreach (var data in new[] { a, b })
        {
            var image = Image.CreateFromData(w, h, false, Image.Format.Rgba8, data);
            image.GenerateMipmaps();
            layers.Add(image);
        }

        var array = new Texture2DArray();
        array.CreateFromImages(layers);
        return (array, new Vector4(x0, z0, w * texel, h * texel));
    }

    /// <summary>Gives the sea a new water material (the "Neues Wasser" option changed, see TerrainRenderer.SyncWaterStyle).</summary>
    public void SetLiquid(ShaderMaterial material)
    {
        if (_seaMaterial != null)
            _seaMaterial = material;
        foreach (var child in GetChildren())
        {
            if (child is MeshInstance3D sea && sea.Name.ToString().StartsWith("Sea", StringComparison.Ordinal))
                sea.MaterialOverride = material;
        }
    }

    /// <summary>
    /// The water around the map (the map has its own): the outskirts rings again, coarser, at the surface the field gives
    /// (each wet edge's own level, blurred outward; under the ground over land). It starts exactly at the map's edge,
    /// where the map's water meets it at the same level (TerrainRenderer.SetSeam lets it reach the edge): an overlap
    /// drew the water twice there, as a dark band along the edge. The ring next to the map is finer, so the surface
    /// follows the coast and the dips under the land closely.
    /// </summary>
    private void AddSea(OutskirtField field, ShaderMaterial material, int width, int height)
    {
        _seaMaterial = material;
        float x0 = 0, z0 = 0, x1 = width, z1 = height;
        var index = 0;
        for (var ring = 0; ring < Rings.Length; ring++)
        {
            var (step, w) = Rings[ring];
            var waterStep = ring == 0 ? 2 : Math.Max(step * 4, 8);
            var grow = w;
            float ox0 = x0 - grow, oz0 = z0 - grow, ox1 = x1 + grow, oz1 = z1 + grow;
            foreach (var (ax, bx, az, bz) in new[] { (ox0, ox1, oz0, z0), (ox0, ox1, z1, oz1), (ox0, x0, z0, z1), (x1, ox1, z0, z1) })
            {
                var xs = Coordinates(ax, bx, waterStep);
                var zs = Coordinates(az, bz, waterStep);
                int nx = xs.Length, nz = zs.Length;
                var positions = new Vector3[nx * nz];
                for (var j = 0; j < nz; j++)
                {
                    for (var i = 0; i < nx; i++)
                        positions[j * nx + i] = new Vector3(xs[i], field.WaterSurfaceAt(xs[i], zs[j]) ?? 0f, zs[j]);
                }

                var indices = new List<int>((nx - 1) * (nz - 1) * 6);
                for (var j = 0; j < nz - 1; j++)
                {
                    for (var i = 0; i < nx - 1; i++)
                    {
                        int a = j * nx + i, b = a + 1, c = a + nx, d = c + 1;
                        indices.AddRange([a, b, d, a, d, c]);
                    }
                }

                var arrays = new Godot.Collections.Array();
                arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex] = positions;
                arrays[(int)Mesh.ArrayType.Normal] = Enumerable.Repeat(Vector3.Up, positions.Length).ToArray();
                arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
                var mesh = new ArrayMesh();
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                AddChild(new MeshInstance3D { Name = $"Sea{index++}", Mesh = mesh, MaterialOverride = material, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
            }

            (x0, z0, x1, z1) = (ox0, oz0, ox1, oz1);
        }
    }
}
