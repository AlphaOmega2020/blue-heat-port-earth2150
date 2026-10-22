using Earth2150.Formats.Lnd;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Building placement preview: a translucent ghost of the building snapped to the cell under the cursor, tinted green
/// or red, plus its footprint cells as a ground overlay (blocked cells red). Headings are MIS headings in 90° steps
/// (0 north, 64 east, 128 south, 192 west).
/// </summary>
public partial class PlacementGhost : Node3D
{
    private static readonly Color ValidColor = new(0.35f, 1f, 0.5f);
    private static readonly Color BlockedColor = new(1f, 0.3f, 0.25f);

    private Node3D? _model;
    private MeshInstance3D _overlay = null!;
    private StandardMaterial3D _tint = null!;
    private StandardMaterial3D _overlayMaterial = null!;
    private (int X, int Y, int Heading) _shown = (int.MinValue, 0, 0);

    public SimWorld World { get; init; } = null!;
    public TerrainGrid Terrain { get; init; } = null!;
    public Func<float, float, float> Height { get; init; } = null!;

    public BuildingDesign? Design { get; private set; }
    public int MisHeading { get; private set; } = 128;
    public (int X, int Y) Anchor { get; private set; }
    public List<(int X, int Y)> Footprint { get; private set; } = [];
    public bool Valid { get; private set; }
    public bool HasPosition { get; private set; }

    public override void _Ready()
    {
        _tint = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            DisableFog = true,
            AlbedoColor = ValidColor with { A = 0.2f },
        };
        _overlayMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            VertexColorUseAsAlbedo = true,
            DisableFog = true,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            RenderPriority = 2,
        };
        _overlay = new MeshInstance3D { Name = "Footprint", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(_overlay);
        Visible = false;
    }

    public void Begin(BuildingDesign design, int colorIndex)
    {
        End();
        Design = design;
        _model = UnitComposer.Compose(design.Blueprint);
        if (_model != null)
        {
            UnitComposer.ApplyPlayer(_model, colorIndex, UnitComposer.FactionOf(design.Blueprint));
            foreach (var node in _model.FindChildren("*", nameof(GeometryInstance3D), recursive: true, owned: false))
            {
                if (node is not GeometryInstance3D geometry)
                    continue;
                geometry.Transparency = 0.3f;
                geometry.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                geometry.MaterialOverlay = _tint;
            }

            AddChild(_model);
        }

        HasPosition = false;
        _shown = (int.MinValue, 0, 0);
        Visible = true;
    }

    public void End()
    {
        _model?.QueueFree();
        _model = null;
        Design = null;
        Visible = false;
        HasPosition = false;
        Footprint = [];
        _overlay.Mesh = null;
    }

    /// <summary>Rotates by 90° steps (positive = clockwise seen from above).</summary>
    public void Rotate(int steps)
    {
        MisHeading = ((MisHeading + steps * 64) % 256 + 256) % 256;
        if (HasPosition)
            MoveTo(Anchor.X, Anchor.Y, force: true);
    }

    public void MoveTo(int x, int y, bool force = false)
    {
        if (Design == null)
            return;
        HasPosition = true;
        Anchor = (x, y);
        if (!force && _shown == (x, y, MisHeading))
        {
            UpdateValidity();
            return;
        }

        // Shipyards turn their dock towards the water, production buildings their door towards open ground, by themselves
        // where only another heading fits (R still rotates).
        if (Design.Stats.Structure is { Shipyard: true } or { Role: Simulation.Units.StructureRole.Factory } && !SiteFits(x, y, MisHeading))
        {
            for (var step = 1; step < 4; step++)
            {
                var heading = (MisHeading + step * 64) % 256;
                if (SiteFits(x, y, heading))
                {
                    MisHeading = heading;
                    break;
                }
            }
        }

        _shown = (x, y, MisHeading);
        Footprint = LevelLoader.FootprintCells(Design.Blueprint, x, y, MisHeading);
        if (_model != null)
        {
            _model.Position = new Vector3(x + 0.5f, Height(x + 0.5f, y + 0.5f), y + 0.5f);
            _model.Rotation = new Vector3(0, -BinaryAngle.ToRadians(LevelLoader.SimHeading(MisHeading)), 0);
        }

        UpdateValidity(rebuild: true);
    }

    private bool SiteFits(int x, int y, int misHeading) =>
        Design != null && World.SiteProblem(Design.Stats, LevelLoader.FootprintCells(Design.Blueprint, x, y, misHeading), LevelLoader.SimHeading(misHeading), (x, y)) == null;

    /// <summary>Validity changes as units/buildings move, so it is re-checked every frame.</summary>
    private void UpdateValidity(bool rebuild = false)
    {
        // The simulation's own rule (shipyards stand on the shore line with the dock towards the water, see SimWorld.Naval).
        var valid = Design != null && World.SiteProblem(Design.Stats, Footprint, LevelLoader.SimHeading(MisHeading), Anchor) == null;
        if (valid != Valid || rebuild)
        {
            Valid = valid;
            _tint.AlbedoColor = (valid ? ValidColor : BlockedColor) with { A = 0.2f };
            RebuildOverlay();
        }
    }

    private void RebuildOverlay()
    {
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        const float inset = 0.05f, lift = 0.06f;
        foreach (var (x, y) in Footprint)
        {
            var passable = Design?.Stats.Structure?.Shipyard == true ? World.ShipyardCellFree(x, y) : World.Nav.IsPassable(x, y);
            var color = (passable ? (Valid ? ValidColor : ValidColor.Lerp(BlockedColor, 0.4f)) : BlockedColor) with { A = passable ? 0.22f : 0.5f };
            Vector3 V(float cx, float cy) => new(cx, CornerHeight(cx, cy) + lift, cy);
            var a = V(x + inset, y + inset);
            var b = V(x + 1 - inset, y + inset);
            var c = V(x + 1 - inset, y + 1 - inset);
            var d = V(x + inset, y + 1 - inset);
            foreach (var v in new[] { a, b, c, a, c, d })
            {
                st.SetColor(color);
                st.AddVertex(v);
            }
        }

        // Bright outline along the footprint's outer edges.
        var cells = Footprint.ToHashSet();
        var edge = (Valid ? ValidColor : BlockedColor) with { A = 0.95f };
        const float w = 0.07f;
        void Quad(Vector2 a, Vector2 b, Vector2 inward)
        {
            Vector3 V(Vector2 p) => new(p.X, CornerHeight(p.X, p.Y) + lift + 0.01f, p.Y);
            var q = new[] { V(a), V(b), V(b + inward * w), V(a), V(b + inward * w), V(a + inward * w) };
            foreach (var v in q)
            {
                st.SetColor(edge);
                st.AddVertex(v);
            }
        }

        foreach (var (x, y) in Footprint)
        {
            if (!cells.Contains((x, y - 1)))
                Quad(new Vector2(x, y), new Vector2(x + 1, y), Vector2.Down);
            if (!cells.Contains((x, y + 1)))
                Quad(new Vector2(x, y + 1), new Vector2(x + 1, y + 1), Vector2.Up);
            if (!cells.Contains((x - 1, y)))
                Quad(new Vector2(x, y), new Vector2(x, y + 1), Vector2.Right);
            if (!cells.Contains((x + 1, y)))
                Quad(new Vector2(x + 1, y), new Vector2(x + 1, y + 1), Vector2.Left);
        }

        st.SetMaterial(_overlayMaterial);
        _overlay.Mesh = Footprint.Count > 0 ? st.Commit() : null;
    }

    private float CornerHeight(float x, float y)
    {
        int ix = Mathf.Clamp(Mathf.RoundToInt(x), 0, Terrain.CellsX), iy = Mathf.Clamp(Mathf.RoundToInt(y), 0, Terrain.CellsY);
        return Mathf.Max(Terrain.HeightAt(ix, iy), Height(x, y));
    }
}

/// <summary>Rally flags and dashed ground lines for the selected factories.</summary>
public partial class RallyMarkers : Node3D
{
    private readonly List<(MeshInstance3D Line, Node3D Flag, int FactoryId, (int, int) Rally)> _markers = [];
    private StandardMaterial3D _material = null!;

    public SimWorld World { get; init; } = null!;
    public Func<float, float, float> Height { get; init; } = null!;
    public Color Color { get; set; } = new(1f, 0.85f, 0.35f);

    public override void _Ready()
    {
        _material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            VertexColorUseAsAlbedo = true,
            DisableFog = true,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            RenderPriority = 1,
        };
    }

    /// <summary>Shows markers for these factory ids (only those with a rally point).</summary>
    public void Show(IEnumerable<int> factoryIds)
    {
        var wanted = factoryIds
            .Select(World.Find)
            .Where(u => u is { RallyPoint: not null })
            .Select(u => (Id: u!.Id, Rally: u.RallyPoint!.Value, From: new Vector2(u.Position.X.ToFloat(), u.Position.Y.ToFloat())))
            .ToList();

        for (var i = _markers.Count - 1; i >= 0; i--)
        {
            var m = _markers[i];
            if (wanted.Any(w => w.Id == m.FactoryId && w.Rally == m.Rally))
                continue;
            m.Line.QueueFree();
            m.Flag.QueueFree();
            _markers.RemoveAt(i);
        }

        foreach (var w in wanted)
        {
            if (_markers.Any(m => m.FactoryId == w.Id))
                continue;
            var to = new Vector2(w.Rally.X + 0.5f, w.Rally.Y + 0.5f);
            var line = new MeshInstance3D { Mesh = DashedLine(w.From, to), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            AddChild(line);
            var flag = CreateFlag();
            flag.Position = new Vector3(to.X, Height(to.X, to.Y), to.Y);
            AddChild(flag);
            _markers.Add((line, flag, w.Id, w.Rally));
        }
    }

    public override void _Process(double delta)
    {
        // Gentle wave so the flag reads as a marker, not scenery.
        var t = (float)Time.GetTicksMsec() / 1000f;
        foreach (var m in _markers)
            m.Flag.GetChild<Node3D>(1).Rotation = new Vector3(0, Mathf.Sin(t * 3f) * 0.25f, 0);
    }

    private ArrayMesh DashedLine(Vector2 from, Vector2 to)
    {
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        var length = from.DistanceTo(to);
        var dir = length > 0.01f ? (to - from) / length : Vector2.Right;
        var side = new Vector2(-dir.Y, dir.X) * 0.07f;
        const float dash = 0.45f, gap = 0.3f;
        for (var s = 0.8f; s < length - 0.2f; s += dash + gap)
        {
            var e = Mathf.Min(s + dash, length - 0.2f);
            var p0 = from + dir * s;
            var p1 = from + dir * e;
            Vector3 V(Vector2 p) => new(p.X, Height(p.X, p.Y) + 0.08f, p.Y);
            var a = V(p0 - side);
            var b = V(p0 + side);
            var c = V(p1 + side);
            var d = V(p1 - side);
            var alpha = 0.35f + 0.55f * (s / Mathf.Max(length, 0.01f));
            foreach (var v in new[] { a, b, c, a, c, d })
            {
                st.SetColor(Color with { A = alpha });
                st.AddVertex(v);
            }
        }

        st.SetMaterial(_material);
        return st.Commit();
    }

    private Node3D CreateFlag()
    {
        var root = new Node3D { Name = "RallyFlag" };
        var poleMaterial = new StandardMaterial3D { AlbedoColor = new Color(0.85f, 0.87f, 0.9f), Roughness = 0.5f };
        var flagMaterial = new StandardMaterial3D
        {
            AlbedoColor = Color,
            EmissionEnabled = true,
            Emission = Color * 0.6f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
        root.AddChild(new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.035f, BottomRadius = 0.045f, Height = 1.7f, RadialSegments = 8 },
            Position = new Vector3(0, 0.85f, 0),
            MaterialOverride = poleMaterial,
        });
        var cloth = new Node3D { Position = new Vector3(0, 1.45f, 0) };
        var tri = new SurfaceTool();
        tri.Begin(Mesh.PrimitiveType.Triangles);
        tri.AddVertex(new Vector3(0, 0.22f, 0));
        tri.AddVertex(new Vector3(0.75f, 0f, 0));
        tri.AddVertex(new Vector3(0, -0.22f, 0));
        tri.GenerateNormals();
        cloth.AddChild(new MeshInstance3D { Mesh = tri.Commit(), MaterialOverride = flagMaterial });
        root.AddChild(cloth);
        root.AddChild(new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = 0.32f, OuterRadius = 0.4f, Rings = 24, RingSegments = 4 },
            Scale = new Vector3(1, 0.06f, 1),
            Position = new Vector3(0, 0.05f, 0),
            MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = Color, DisableFog = true },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
        return root;
    }
}

/// <summary>"+200" style text that rises and fades above a world position.</summary>
public partial class FloatingText : Label3D
{
    private double _age;
    private Vector3 _start;
    public double Lifetime { get; set; } = 1.8;

    public static FloatingText Spawn(Node parent, Vector3 position, string text, Color color)
    {
        var label = new FloatingText
        {
            Text = text,
            Modulate = color,
            OutlineModulate = new Color(0, 0, 0, 0.85f),
            // Fixed size: drawn as if one unit from the camera, so the pixel size sets the on-screen height (~22 px at 1080p).
            OutlineSize = 14,
            FontSize = 40,
            PixelSize = 0.0007f,
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            NoDepthTest = true,
            FixedSize = true,
            Font = HudStyle.Bold,
            RenderPriority = 10,
            OutlineRenderPriority = 9,
            Position = position,
        };
        label._start = position;
        parent.AddChild(label);
        return label;
    }

    public override void _Process(double delta)
    {
        _age += delta;
        var t = (float)(_age / Lifetime);
        Position = _start + Vector3.Up * (0.4f + t * 1.6f);
        var alpha = t < 0.15f ? t / 0.15f : 1f - Mathf.Max(0, (t - 0.55f) / 0.45f);
        Modulate = Modulate with { A = alpha };
        OutlineModulate = OutlineModulate with { A = alpha * 0.85f };
        if (t >= 1)
            QueueFree();
    }
}
