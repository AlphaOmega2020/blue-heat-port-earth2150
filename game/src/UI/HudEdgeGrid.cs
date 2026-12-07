using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Simulation;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The original's edge grid ("translateShortcutShowEdgeGrid"): while its key is held (or the minimap's „Wege“ switch is on) every
/// cell around the camera shows lines from its centre towards the neighbours a ground unit standing there can step to, drawn
/// with the install's Textures\Arrows.tex as the original draws them (two quads a cell, <see cref="EdgeGridMasks"/>), on the
/// layer in view. Rebuilt only when the layer, the cells around the camera or the layer's grid change. Presentation only: reads
/// the world.
/// </summary>
public partial class EdgeGridOverlay : Node3D
{
    private const string TexturePath = @"Textures\Arrows.tex";
    private const int FrameCount = 16;
    /// <summary>Cells shown on each side of the camera's focus; the window moves in steps of <see cref="Snap"/> cells.</summary>
    private const int Reach = 40, Snap = 8;
    private const float Lift = 0.07f;
    /// <summary>The original's texture coordinates: half a texel in from the edges (1/32 and 31/32 of the 64-texel frame).</summary>
    private const float Lo = 1f / 32f, Hi = 31f / 32f;

    private readonly List<Vector3>[] _vertices = new List<Vector3>[FrameCount];
    private readonly List<Vector2>[] _uvs = new List<Vector2>[FrameCount];
    private readonly StandardMaterial3D?[] _materials = new StandardMaterial3D?[FrameCount];
    private MeshInstance3D _mesh = null!;
    private int _layer = -1, _version = -1, _x0 = -1, _y0 = -1;

    public SimWorld World { get; init; } = null!;
    public TerrainGrid Terrain { get; init; } = null!;
    /// <summary>Ground height of the surface in view (the underground uses the tunnel floor).</summary>
    public Func<float, float, float> Height { get; init; } = null!;

    /// <summary>Quads drawn (QA).</summary>
    public int QuadCount { get; private set; }

    /// <summary>The cells drawn, from (X0, Y0) to (X1, Y1) exclusive (QA).</summary>
    public (int X0, int Y0, int X1, int Y1) Window { get; private set; }

    /// <summary>The layer drawn (QA).</summary>
    public int Layer => _layer;

    public override void _Ready()
    {
        for (var i = 0; i < FrameCount; i++)
        {
            _vertices[i] = [];
            _uvs[i] = [];
        }

        _mesh = new MeshInstance3D { Name = "Arrows", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(_mesh);
        Visible = false;
    }

    /// <summary>Shows the grid of <paramref name="layer"/> around <paramref name="focus"/> or hides it. No allocation unless it changed.</summary>
    public void Show(bool shown, int layer, Vector3 focus)
    {
        Visible = shown;
        if (!shown)
            return;
        var nav = World.NavFor(layer);
        int x0 = Math.Max(0, ((int)focus.X - Reach) / Snap * Snap), y0 = Math.Max(0, ((int)focus.Z - Reach) / Snap * Snap);
        if (layer == _layer && nav.Version == _version && x0 == _x0 && y0 == _y0)
            return;
        _layer = layer;
        _version = nav.Version;
        _x0 = x0;
        _y0 = y0;
        Rebuild(nav, layer, x0, y0, Math.Min(nav.Width, x0 + 2 * Reach + Snap), Math.Min(nav.Height, y0 + 2 * Reach + Snap));
    }

    private void Rebuild(Simulation.Navigation.NavGrid nav, int layer, int x0, int y0, int x1, int y1)
    {
        for (var i = 0; i < FrameCount; i++)
        {
            _vertices[i].Clear();
            _uvs[i].Clear();
        }

        var underground = layer == SimWorld.UndergroundLayer;
        var quads = 0;
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var north = EdgeGridMasks.North(nav, x, y);
                var south = EdgeGridMasks.South(nav, x, y);
                if (north == 0 && south == 0)
                    continue;
                float nw = CornerHeight(x, y, underground), ne = CornerHeight(x + 1, y, underground);
                float se = CornerHeight(x + 1, y + 1, underground), sw = CornerHeight(x, y + 1, underground);
                if (north != 0)
                {
                    AddQuad(north, x, y, nw, ne, se, sw, turned: false);
                    quads++;
                }

                if (south != 0)
                {
                    AddQuad(south, x, y, nw, ne, se, sw, turned: true);
                    quads++;
                }
            }
        }

        QuadCount = quads;
        Window = (x0, y0, x1, y1);
        var mesh = new ArrayMesh();
        for (var frame = 1; frame < FrameCount; frame++)
        {
            if (_vertices[frame].Count == 0)
                continue;
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = _vertices[frame].ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = _uvs[frame].ToArray();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, Material(frame));
        }

        _mesh.Mesh = mesh;
    }

    /// <summary>One quad over the cell: the texture's top to the north, or turned by 180° (its top to the south).</summary>
    private void AddQuad(int frame, int x, int y, float nw, float ne, float se, float sw, bool turned)
    {
        var vertices = _vertices[frame];
        var uvs = _uvs[frame];
        Vector3 a = new(x, nw, y), b = new(x + 1, ne, y), c = new(x + 1, se, y + 1), d = new(x, sw, y + 1);
        Vector2 ua = turned ? new(Hi, Hi) : new(Lo, Lo), ub = turned ? new(Lo, Hi) : new(Hi, Lo);
        Vector2 uc = turned ? new(Lo, Lo) : new(Hi, Hi), ud = turned ? new(Hi, Lo) : new(Lo, Hi);
        vertices.Add(a);
        uvs.Add(ua);
        vertices.Add(b);
        uvs.Add(ub);
        vertices.Add(c);
        uvs.Add(uc);
        vertices.Add(a);
        uvs.Add(ua);
        vertices.Add(c);
        uvs.Add(uc);
        vertices.Add(d);
        uvs.Add(ud);
    }

    private float CornerHeight(int x, int y, bool underground)
    {
        if (underground)
            return TunnelRenderer.Floor + Lift;
        int ix = Math.Clamp(x, 0, Terrain.CellsX), iy = Math.Clamp(y, 0, Terrain.CellsY);
        return Mathf.Max(Terrain.HeightAt(ix, iy), Height(x, y)) + Lift;
    }

    private StandardMaterial3D Material(int frame) => _materials[frame] ??= new StandardMaterial3D
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        DisableFog = true,
        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps,
        AlbedoTexture = GameAssets.GetTexture(TexturePath, frame),
        RenderPriority = 2,
    };
}
