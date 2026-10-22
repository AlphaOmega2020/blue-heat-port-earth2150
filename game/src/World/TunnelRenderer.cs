using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Formats.Tex;
using Earth2150.Rendering;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Renders the underground layer from the LND tunnel plane (<see cref="TunnelMap"/>) without a ceiling, so the camera
/// looks into the tunnels from above. Tunnel cells get a floor at <see cref="Floor"/>; every edge between a tunnel cell
/// and rock gets a wall extruded from that tunnel id's cross-section in Terrains\Tunnels.atd (<see cref="TunnelProfiles"/>:
/// the profile bulges behind the edge into the rock), mitred at corners, and a rim on top that fades into the dark rock.
/// Floors, walls and rims use the original per-id textures (Textures\TunnelFloor/TunnelWall/TunnelCeiling.tex); the
/// profiles' Light1/Light2 colours become a few clustered local lights, and a soft key light from above shapes the walls.
/// Everything sits on <see cref="LayerView.UndergroundRenderLayer"/> so the sun does not light it. Shown by
/// <see cref="LayerView"/>; <see cref="RefreshCell"/> rebuilds the geometry around cells builders dig.
/// </summary>
public partial class TunnelRenderer : Node3D
{
    public const int ChunkCells = 32;
    /// <summary>Floor height of the underground layer in Godot units.</summary>
    public const float Floor = TunnelMap.FloorHeight;

    /// <summary>How far the textured rim reaches into the rock before fading to black (cells).</summary>
    private const float RimWidth = 0.55f;
    /// <summary>Profile lights are merged per block of this many cells (keeps the light count low).</summary>
    private const int LightBlock = 3;
    private const int MaxLights = 320;

    private static readonly Dictionary<string, Texture2DArray> TextureArrays = new();
    private static TunnelProfiles? _profiles;
    private static readonly (int X, int Y)[] Sides = [(0, -1), (0, 1), (-1, 0), (1, 0)];

    private TunnelMap? _map;
    private ShaderMaterial? _material;
    private Node3D? _lights;
    private bool _lightsDirty;
    private readonly Dictionary<(int X, int Y), MeshInstance3D> _chunks = new();

    /// <summary>The underground cells shown (null before <see cref="Build"/>).</summary>
    public TunnelMap? Map => _map;

    /// <summary>Profiles of Terrains\Tunnels.atd (loaded once per installation).</summary>
    public static TunnelProfiles Profiles => _profiles ??= TunnelProfiles.Load(GameAssets.RequireFiles());

    public void Build(TunnelMap map)
    {
        _map = map;
        foreach (var child in GetChildren())
            child.QueueFree();
        _chunks.Clear();

        _material = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/tunnel.gdshader") };
        _material.SetShaderParameter("floor_tex", LoadArray(@"Textures\TunnelFloor.tex"));
        _material.SetShaderParameter("wall_tex", LoadArray(@"Textures\TunnelWall.tex"));
        _material.SetShaderParameter("ceiling_tex", LoadArray(@"Textures\TunnelCeiling.tex"));

        for (var cy = 0; cy < map.Height; cy += ChunkCells)
        {
            for (var cx = 0; cx < map.Width; cx += ChunkCells)
                RebuildChunk(cx / ChunkCells, cy / ChunkCells);
        }

        _lights = new Node3D { Name = "Lights" };
        AddChild(_lights);
        PlaceLights();
        // A soft key light from above gives the walls their shape (it lights nothing on the surface).
        AddChild(new DirectionalLight3D
        {
            Name = "Fill",
            LightColor = new Color(1f, 0.94f, 0.84f),
            LightEnergy = 0.55f,
            LightCullMask = LayerView.UndergroundRenderLayer,
            ShadowEnabled = false,
            SkyMode = DirectionalLight3D.SkyModeEnum.LightOnly,
            Transform = new Transform3D(Basis.LookingAt(new Vector3(0.35f, -1f, 0.5f).Normalized(), Vector3.Forward), Vector3.Zero),
        });
    }

    /// <summary>Rebuilds the geometry around a cell whose tunnel value changed (e.g. a builder dug it).</summary>
    public void RefreshCell(int x, int y)
    {
        if (_map == null)
            return;
        var chunks = new HashSet<(int, int)>();
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                if (_map.InBounds(x + dx, y + dy))
                    chunks.Add(((x + dx) / ChunkCells, (y + dy) / ChunkCells));
            }
        }

        foreach (var (cx, cy) in chunks)
            RebuildChunk(cx, cy);
        _lightsDirty = true;
    }

    public override void _Process(double delta)
    {
        if (!_lightsDirty || _lights == null)
            return;
        _lightsDirty = false;
        foreach (var light in _lights.GetChildren())
            light.QueueFree();
        PlaceLights();
    }

    /// <summary>Height of the tunnel floor (the same everywhere).</summary>
    public float SampleHeight(float x, float z) => Floor;

    /// <summary>Intersection of a ray with the tunnel floor plane inside the map, or null.</summary>
    public Vector3? RayIntersect(Vector3 origin, Vector3 direction)
    {
        if (_map == null || Mathf.Abs(direction.Y) < 1e-5f)
            return null;
        var t = (Floor - origin.Y) / direction.Y;
        if (t <= 0)
            return null;
        var hit = origin + direction * t;
        return hit.X >= 0 && hit.Z >= 0 && hit.X <= _map.Width && hit.Z <= _map.Height ? hit : null;
    }

    private void RebuildChunk(int cx, int cy)
    {
        if (_chunks.Remove((cx, cy), out var old))
            old.QueueFree();
        var mesh = BuildChunk(cx * ChunkCells, cy * ChunkCells);
        if (mesh == null)
            return;
        var chunk = new MeshInstance3D
        {
            Name = $"Chunk_{cx}_{cy}",
            Mesh = mesh,
            MaterialOverride = _material,
            Layers = LayerView.UndergroundRenderLayer,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(chunk);
        _chunks[(cx, cy)] = chunk;
    }

    private ArrayMesh? BuildChunk(int x0, int y0)
    {
        var map = _map!;
        var mesh = new MeshData();
        for (var y = y0; y < Math.Min(y0 + ChunkCells, map.Height); y++)
        {
            for (var x = x0; x < Math.Min(x0 + ChunkCells, map.Width); x++)
            {
                var id = map.TunnelId(x, y);
                if (id < 0)
                    continue;
                AddFloor(mesh, x, y, id);
                var profile = Profiles.Get(id);
                foreach (var side in Sides)
                {
                    if (!map.IsTunnel(x + side.X, y + side.Y))
                        AddWall(mesh, x, y, side, id, profile);
                }
            }
        }

        return mesh.Commit();
    }

    /// <summary>Floor quad of a tunnel cell, darkened at corners next to rock (soft occlusion).</summary>
    private void AddFloor(MeshData mesh, int x, int y, int id)
    {
        var map = _map!;
        Color Shade(int vx, int vy)
        {
            var rock = 0;
            for (var dy = -1; dy <= 0; dy++)
            {
                for (var dx = -1; dx <= 0; dx++)
                {
                    if (!map.IsTunnel(vx + dx, vy + dy))
                        rock++;
                }
            }

            var light = 1f - 0.14f * rock;
            return new Color(light, light, light);
        }

        var frame = new Vector2(id, 0);
        mesh.Quad(
            new Vertex(new Vector3(x, Floor, y), Vector3.Up, new Vector2(0, 0), frame, Shade(x, y)),
            new Vertex(new Vector3(x + 1, Floor, y), Vector3.Up, new Vector2(1, 0), frame, Shade(x + 1, y)),
            new Vertex(new Vector3(x + 1, Floor, y + 1), Vector3.Up, new Vector2(1, 1), frame, Shade(x + 1, y + 1)),
            new Vertex(new Vector3(x, Floor, y + 1), Vector3.Up, new Vector2(0, 1), frame, Shade(x, y + 1)));
    }

    /// <summary>
    /// Wall along the edge between tunnel cell (x, y) and the rock cell beside it, plus the rim on top. Each profile
    /// point lies <c>X</c> behind the edge; at both ends the wall is mitred with the neighbouring wall: straight on
    /// when the contour continues, around the tunnel's corner, or around the rock's corner (preferred when the rock
    /// touches another tunnel diagonally).
    /// </summary>
    private void AddWall(MeshData mesh, int x, int y, (int X, int Y) side, int id, TunnelProfile profile)
    {
        var map = _map!;
        var n = new Vector2(side.X, side.Y);
        var tangent = side.X == 0 ? new Vector2(1, 0) : new Vector2(0, 1);
        // Edge end points A (low tangent coordinate) and B.
        var a = new Vector2(x + Math.Max(side.X, 0), y + Math.Max(side.Y, 0));
        var b = a + tangent;

        Vector2 Miter(Vector2 s)
        {
            var (sx, sy) = ((int)s.X, (int)s.Y);
            if (map.IsTunnel(x + side.X + sx, y + side.Y + sy))
                return n - s; // rock corner: meets the wall of the tunnel diagonally across
            if (map.IsTunnel(x + sx, y + sy))
                return n; // the wall continues straight
            return n + s; // corner of this tunnel cell
        }

        var miterA = Miter(-tangent);
        var miterB = Miter(tangent);
        // Texture u runs left to right as seen from inside the tunnel (right = n × up).
        var right = new Vector3(side.X, 0, side.Y).Cross(Vector3.Up);
        var uA = right.Dot(new Vector3(tangent.X, 0, tangent.Y)) > 0 ? 0f : 1f;
        var frame = new Vector2(id, 1);
        var points = profile.Points;
        var outward = new Vector3(n.X, 0, n.Y);

        for (var k = 0; k + 1 < points.Count; k++)
        {
            var p0 = points[k];
            var p1 = points[k + 1];
            float dOut = p1.X - p0.X, dUp = p1.Z - p0.Z;
            if (Mathf.Abs(dOut) < 1e-4f && Mathf.Abs(dUp) < 1e-4f)
                continue;
            // Facing into the tunnel: rotate the profile segment by 90°.
            var normal = (outward * -dUp + Vector3.Up * dOut).Normalized();
            Vertex At(Vector2 end, Vector2 miter, float u, TunnelPoint p)
            {
                var flat = end + miter * p.X;
                var light = Mathf.Clamp(p.Light, 0.15f, 1.2f);
                return new Vertex(new Vector3(flat.X, Floor + p.Z, flat.Y), normal, new Vector2(u, 1f - p.V), frame, new Color(light, light, light));
            }

            mesh.Quad(At(a, miterA, uA, p0), At(b, miterB, 1 - uA, p0), At(b, miterB, 1 - uA, p1), At(a, miterA, uA, p1), normal);
        }

        // Rim on top of the wall, fading out into the dark rock (ceiling texture in world space so it tiles seamlessly).
        var top = points[^1];
        var outer = Math.Max(RimWidth, top.X + 0.25f);
        var rimFrame = new Vector2(id, 2);
        var height = Floor + top.Z;
        Vertex Rim(Vector2 end, Vector2 miter, float offset, float light)
        {
            var flat = end + miter * offset;
            return new Vertex(new Vector3(flat.X, height, flat.Y), Vector3.Up, flat, rimFrame, new Color(light, light, light));
        }

        mesh.Quad(Rim(a, miterA, top.X, 0.62f), Rim(b, miterB, top.X, 0.62f), Rim(b, miterB, outer, 0f), Rim(a, miterA, outer, 0f), Vector3.Up);
    }

    /// <summary>
    /// Lights of the lit tunnel ids (those with Light1/Light2 in their profile) along their walls, merged per
    /// <see cref="LightBlock"/>² cells into one omni light with the average colour.
    /// </summary>
    private void PlaceLights()
    {
        var map = _map!;
        var blocks = new Dictionary<(int, int), (Vector3 Position, Vector3 Color, int Count)>();
        for (var y = 0; y < map.Height; y++)
        {
            for (var x = 0; x < map.Width; x++)
            {
                var id = map.TunnelId(x, y);
                if (id < 0 || Profiles.Get(id) is not { Lights.Count: > 0 } profile || profile.Id != id)
                    continue;
                foreach (var side in Sides)
                {
                    if (map.IsTunnel(x + side.X, y + side.Y))
                        continue;
                    var light = profile.Lights[0];
                    // In front of the wall's middle, at least at head height of the units.
                    var position = new Vector3(x + 0.5f + side.X * 0.15f, Floor + Mathf.Clamp(light.Z, 0.7f, 1.3f), y + 0.5f + side.Y * 0.15f);
                    var color = new Vector3(light.R, light.G, light.B);
                    var key = (x / LightBlock, y / LightBlock);
                    blocks[key] = blocks.TryGetValue(key, out var sum) ? (sum.Position + position, sum.Color + color, sum.Count + 1) : (position, color, 1);
                }
            }
        }

        foreach (var (_, (position, color, count)) in blocks.OrderByDescending(b => b.Value.Count).ThenBy(b => b.Key).Take(MaxLights))
        {
            var c = color / count;
            _lights!.AddChild(new OmniLight3D
            {
                Position = position / count,
                LightColor = new Color(c.X, c.Y, c.Z),
                LightEnergy = Mathf.Lerp(1.1f, 2.2f, Mathf.Clamp((count - 1) / 4f, 0f, 1f)),
                OmniRange = 3.6f,
                OmniAttenuation = 1.3f,
                ShadowEnabled = false,
                LightSpecular = 0.3f,
            });
        }
    }

    /// <summary>A tunnel texture container (64 frames, one per tunnel id) as a Texture2DArray, cached.</summary>
    private static Texture2DArray LoadArray(string path)
    {
        if (TextureArrays.TryGetValue(path, out var cached))
            return cached;
        var tex = TexFile.Parse(GameAssets.RequireFiles().Read(path));
        var images = new Godot.Collections.Array<Image>();
        foreach (var frame in tex.Frames)
            images.Add(TextureFactory.CreateImage(frame));
        var array = new Texture2DArray();
        array.CreateFromImages(images);
        TextureArrays[path] = array;
        return array;
    }

    private readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector2 Uv2, Color Color);

    /// <summary>Accumulates triangles (front faces clockwise, as Godot expects) for one chunk.</summary>
    private sealed class MeshData
    {
        private readonly List<Vector3> _positions = [];
        private readonly List<Vector3> _normals = [];
        private readonly List<Vector2> _uvs = [];
        private readonly List<Vector2> _uv2s = [];
        private readonly List<Color> _colors = [];
        private readonly List<int> _indices = [];

        /// <summary>Adds a quad a-b-c-d (any winding); it is turned to face along <paramref name="facing"/> (default: a's normal).</summary>
        public void Quad(Vertex a, Vertex b, Vertex c, Vertex d, Vector3? facing = null)
        {
            var start = _positions.Count;
            foreach (var v in new[] { a, b, c, d })
            {
                _positions.Add(v.Position);
                _normals.Add(v.Normal);
                _uvs.Add(v.Uv);
                _uv2s.Add(v.Uv2);
                _colors.Add(v.Color);
            }

            // Godot's front faces are clockwise: cross(b - a, c - a) points away from the viewer.
            var cross = (b.Position - a.Position).Cross(c.Position - a.Position);
            if (cross.LengthSquared() < 1e-10f)
                cross = (c.Position - a.Position).Cross(d.Position - a.Position);
            var flip = cross.Dot(facing ?? a.Normal) > 0;
            if (flip)
                _indices.AddRange([start, start + 2, start + 1, start, start + 3, start + 2]);
            else
                _indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
        }

        public ArrayMesh? Commit()
        {
            if (_indices.Count == 0)
                return null;
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = _positions.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = _normals.ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = _uvs.ToArray();
            arrays[(int)Mesh.ArrayType.TexUV2] = _uv2s.ToArray();
            arrays[(int)Mesh.ArrayType.Color] = _colors.ToArray();
            arrays[(int)Mesh.ArrayType.Index] = _indices.ToArray();
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            return mesh;
        }
    }
}
