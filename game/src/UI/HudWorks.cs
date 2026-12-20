using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Line placement preview for walls, laser fences and bridges: translucent original pieces along the planned line
/// (ED walls already in their connected variants, bridges at their deck height), tinted green or red, plus the cells
/// as a ground overlay (blocked cells red, laser beam cells blue). A plan without pieces (a bridge before its start cell is set,
/// or no cell left to work) marks the cell under the cursor, red when the plan is refused (has a problem), green otherwise; the same
/// for every works tool (walls, bridges, levelling, trenches) and for the mines.
/// </summary>
public partial class WorksGhost : Node3D
{
    private static readonly Color ValidColor = new(0.35f, 1f, 0.5f);
    private static readonly Color BlockedColor = new(1f, 0.3f, 0.25f);
    private static readonly Color BeamColor = new(0.45f, 0.75f, 1f);

    private readonly List<Node3D> _models = [];
    private MeshInstance3D _overlay = null!;
    private StandardMaterial3D _validTint = null!, _blockedTint = null!, _overlayMaterial = null!;
    private string _shown = "";

    public SimWorld World { get; init; } = null!;
    public TerrainGrid Terrain { get; init; } = null!;
    public Func<float, float, float> Height { get; init; } = null!;
    /// <summary>What the player knows of the map (GameHud.KnownSites), for the walls a piece joins; null from it: the map as it is.</summary>
    public Func<SiteKnowledge?>? KnownSites { get; init; }

    public override void _Ready()
    {
        StandardMaterial3D Tint(Color color) => new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            DisableFog = true,
            AlbedoColor = color with { A = 0.25f },
        };
        _validTint = Tint(ValidColor);
        _blockedTint = Tint(BlockedColor);
        _overlayMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            VertexColorUseAsAlbedo = true,
            DisableFog = true,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            RenderPriority = 2,
        };
        _overlay = new MeshInstance3D { Name = "Cells", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(_overlay);
        Visible = false;
    }

    public void End()
    {
        Clear();
        _overlay.Mesh = null;
        _shown = "";
        Visible = false;
    }

    /// <summary>Shows a plan (rebuilt only when it changed); with no pieces, just the cursor cell.</summary>
    public void Show(WorksPlan plan, (int X, int Y) cursor, int colorIndex)
    {
        Visible = true;
        var key = $"{cursor}|{plan.Problem}|" + string.Join(";", plan.Pieces.Select(p => $"{p.Blueprint},{p.X},{p.Y},{p.Heading},{p.Valid}"));
        if (key == _shown)
            return;
        _shown = key;
        Clear();

        var deck = plan.Kind == WorksKind.Bridge && plan.Pieces.Count > 0
            ? WorksVisuals.DeckHeight(plan.Pieces.Select(p => (p.X, p.Y)).ToList(), World.Nav.IsWater, Terrain.HeightAt, WaterLevel)
            : 0f;
        var wallCells = plan.Kind == WorksKind.Wall ? plan.Pieces.Where(p => p.Valid).Select(p => (p.X, p.Y)).ToHashSet() : [];
        foreach (var piece in plan.Pieces)
        {
            if (piece.Existing != 0)
                continue; // a reused fence post is already standing there
            var (mesh, misHeading) = PieceMesh(plan, piece, wallCells);
            if (mesh == null || GameAssets.InstantiateMesh($"meshes\\{mesh}.msh") is not { } model)
                continue;
            UnitComposer.ApplyPlayer(model, colorIndex, UnitComposer.FactionOf(piece.Blueprint));
            var valid = piece.Valid && plan.CanBuild;
            foreach (var node in model.FindChildren("*", nameof(GeometryInstance3D), recursive: true, owned: false))
            {
                if (node is not GeometryInstance3D geometry)
                    continue;
                geometry.Transparency = 0.35f;
                geometry.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                geometry.MaterialOverlay = valid ? _validTint : _blockedTint;
            }

            var y = plan.Kind == WorksKind.Bridge ? deck : Height(piece.X + 0.5f, piece.Y + 0.5f);
            model.Position = new Vector3(piece.X + 0.5f, y, piece.Y + 0.5f);
            model.Rotation = new Vector3(0, misHeading is { } h ? WorksVisuals.Yaw(h) : -BinaryAngleRadians(piece.Heading), 0);
            AddChild(model);
            _models.Add(model);
        }

        RebuildOverlay(plan, cursor);
    }

    private float WaterLevel(int x, int y) =>
        Mathf.Max(Mathf.Max(Terrain.WaterAt(x, y), Terrain.WaterAt(x + 1, y)), Mathf.Max(Terrain.WaterAt(x, y + 1), Terrain.WaterAt(x + 1, y + 1)));

    private static float BinaryAngleRadians(int angle) => Simulation.Math.BinaryAngle.ToRadians(angle);

    /// <summary>Mesh of a planned piece and, for ED walls, the MIS heading of its connected variant.</summary>
    private (string? Mesh, int? MisHeading) PieceMesh(WorksPlan plan, WorksPiece piece, HashSet<(int, int)> wallCells)
    {
        if (plan.Kind != WorksKind.Wall)
            return (GameAssets.Rules.Find(piece.Blueprint)?.Mesh, null);
        var variants = WorksVisuals.WallVariants(piece.Blueprint);
        if (variants.Count <= 1)
            return (variants.FirstOrDefault()?.Mesh, 64);

        var neighbours = 0;
        foreach (var (dx, dy, bit) in new[] { (0, -1, WorksVisuals.North), (1, 0, WorksVisuals.East), (0, 1, WorksVisuals.South), (-1, 0, WorksVisuals.West) })
        {
            var cell = (piece.X + dx, piece.Y + dy);
            if (wallCells.Contains(cell) || World.WallStandsAt(cell.Item1, cell.Item2, piece.Blueprint, KnownSites?.Invoke()))
                neighbours |= bit;
        }

        var (variant, heading) = WorksVisuals.WallVariant(neighbours);
        return (variants[variant].Mesh, heading);
    }

    private void Clear()
    {
        foreach (var model in _models)
            model.QueueFree();
        _models.Clear();
    }

    private void RebuildOverlay(WorksPlan plan, (int X, int Y) cursor)
    {
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        const float lift = 0.06f;
        void Cell(int x, int y, Color color, float inset)
        {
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

        var any = false;
        foreach (var piece in plan.Pieces)
        {
            var valid = piece.Valid && plan.CanBuild;
            Cell(piece.X, piece.Y, (valid ? ValidColor : BlockedColor) with { A = valid ? 0.3f : 0.55f }, 0.06f);
            any = true;
        }

        // Laser fences: the beam cells between consecutive posts.
        if (plan.Kind == WorksKind.LaserWall)
        {
            for (var i = 1; i < plan.Pieces.Count; i++)
            {
                var (a, b) = (plan.Pieces[i - 1], plan.Pieces[i]);
                var steps = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
                for (var s = 1; s < steps; s++)
                    Cell(a.X + Math.Sign(b.X - a.X) * s, a.Y + Math.Sign(b.Y - a.Y) * s, BeamColor with { A = 0.35f }, 0.25f);
            }
        }

        if (!any)
            Cell(cursor.X, cursor.Y, (plan.CanBuild ? ValidColor : BlockedColor) with { A = 0.4f }, 0.12f);

        st.SetMaterial(_overlayMaterial);
        _overlay.Mesh = st.Commit();
    }

    private float CornerHeight(float x, float y)
    {
        int ix = Mathf.Clamp(Mathf.RoundToInt(x), 0, Terrain.CellsX), iy = Mathf.Clamp(Mathf.RoundToInt(y), 0, Terrain.CellsY);
        return Mathf.Max(Terrain.HeightAt(ix, iy), Height(x, y));
    }
}

/// <summary>
/// Terraforming in the world: applies the simulation's <see cref="TerrainChanged"/> events to the terrain mesh (and
/// the grid the HUD and camera read heights from), and marks the cells of the local player's flatten and trench
/// orders still to be worked (the current one brighter, filling up with its progress).
/// </summary>
public partial class TerraformPresenter : Node3D
{
    private static readonly Color Pending = new(0.85f, 0.35f, 0.05f, 0.5f);
    private static readonly Color Working = new(0.95f, 0.6f, 0.05f, 0.85f);

    private MeshInstance3D _cells = null!;
    private StandardMaterial3D _material = null!;
    private string _shown = "";
    private double _recheck;

    public SimWorld World { get; init; } = null!;
    public SimulationView View { get; init; } = null!;
    public TerrainGrid Terrain { get; init; } = null!;
    public int Player { get; init; }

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
        _cells = new MeshInstance3D { Name = "Cells", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(_cells);
        View.TickEvents += OnTickEvents;
    }

    public override void _ExitTree() => View.TickEvents -= OnTickEvents;

    // Ground changed since the terrain was last redrawn: a site levelling its ground (SimWorld.SiteGround) reports its
    // rectangle at most every 5 ticks, and a redraw rebuilds whole chunks, so the rectangles are collected (each once) and
    // redrawn a few times a second.
    private readonly List<(int X0, int Y0, int X1, int Y1)> _dirty = [];
    private double _redraw;
    private const double RedrawInterval = 0.25;
    private Func<int, int, float>? _height;

    private void OnTickEvents(IReadOnlyList<SimEvent> events)
    {
        foreach (var e in events)
        {
            if (e is not TerrainChanged changed || World.Heights == null)
                continue;
            var rect = (changed.X0, changed.Y0, changed.X1, changed.Y1);
            if (!_dirty.Contains(rect))
                _dirty.Add(rect);
        }
    }

    private void RedrawGround(double delta)
    {
        _redraw -= delta;
        if (_dirty.Count == 0 || _redraw > 0 || World.Heights is not { } heights)
            return;
        _redraw = RedrawInterval;
        _height ??= (x, y) => World.Heights![x, y] / 256f; // World.Heights is set: checked above, never unset afterwards
        var terrain = WorksVisuals.TerrainOf(View);
        foreach (var (x0, y0, x1, y1) in _dirty)
        {
            if (terrain != null)
                terrain.SetHeights(x0, y0, x1, y1, _height);
            else
                UpdateGrid(x0, y0, x1, y1, heights);
        }

        terrain?.RebuildStaleChunks(); // every chunk the rectangles touch once, however many rectangles touch it
        _dirty.Clear();
        _shown = ""; // the markers follow the new ground
    }

    /// <summary>Without a terrain node (tests, odd scenes) only the shared grid is updated.</summary>
    private void UpdateGrid(int x0, int y0, int x1, int y1, Simulation.Navigation.TerrainHeights heights)
    {
        for (var y = Math.Max(y0, 0); y <= Math.Min(y1, Terrain.VerticesY - 1); y++)
        {
            for (var x = Math.Max(x0, 0); x <= Math.Min(x1, Terrain.VerticesX - 1); x++)
                Terrain.Heights[y * Terrain.VerticesX + x] = heights[x, y] / 256f;
        }

        Terrain.MarkHeightsChanged(x0, y0, x1, y1);
    }

    public override void _Process(double delta)
    {
        Visible = !LayerView.IsUnderground; // surface markers stay off the tunnel view
        RedrawGround(delta);
        _recheck -= delta;
        if (_recheck > 0)
            return;
        _recheck = 0.2;

        var jobs = World.TerraformJobs.Where(j => j.Player == Player && j.Index < j.Cells.Count).ToList();
        var key = string.Join(";", jobs.Select(j => $"{j.Id}:{j.Index}:{j.Progress * 8 / Math.Max(j.TicksPerCell, 1)}"));
        if (key == _shown)
            return;
        _shown = key;

        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        var any = false;
        foreach (var job in jobs)
        {
            for (var i = job.Index; i < job.Cells.Count; i++)
            {
                var (x, y) = job.Cells[i];
                var current = i == job.Index;
                Quad(st, x, y, 0.06f, 1f, current ? Pending with { A = 0.6f } : Pending);
                if (current)
                    Quad(st, x, y, 0.2f, (float)job.Progress / Math.Max(job.TicksPerCell, 1), Working);
                any = true;
            }
        }

        st.SetMaterial(_material);
        _cells.Mesh = any ? st.Commit() : null;
    }

    /// <summary>A cell quad on the ground, inset at the sides; <paramref name="fill"/> is the share of it drawn from the north.</summary>
    private void Quad(SurfaceTool st, int x, int y, float inset, float fill, Color color)
    {
        Vector3 V(float px, float pz) => new(px, Terrain.HeightAt(Mathf.RoundToInt(px), Mathf.RoundToInt(pz)) + 0.07f, pz);
        var bottom = y + inset + (1 - 2 * inset) * Mathf.Clamp(fill, 0f, 1f);
        var a = V(x + inset, y + inset);
        var b = V(x + 1 - inset, y + inset);
        var c = V(x + 1 - inset, bottom);
        var d = V(x + inset, bottom);
        foreach (var v in new[] { a, b, c, a, c, d })
        {
            st.SetColor(color);
            st.AddVertex(v);
        }
    }
}
