using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Building placement preview: a translucent ghost of the building snapped to the cell under the cursor, tinted green
/// or red, and its plan on the ground as the original showed it (World.PlacementMarks, docs/roadmap/interface.md
/// "Building placement"): one verdict symbol on every footprint cell (blocked, no power network in reach, network short
/// of power, or fine), a pad on the exit, landing or loading cells, and the arrow in front of it that shows which way it
/// faces. Port: the cells that keep the building off the site are tinted red. Headings are MIS headings in 90° steps
/// (0 north, 64 east, 128 south, 192 west). Mines and LC mining refineries also show their catchment (port: the
/// original had none): the 7 × 7 cells they take ore from (World.MineCatchment) outlined in gold, the cells with ore the
/// player knows of tinted by their amount, and a label with what that ore is worth.
/// </summary>
public partial class PlacementGhost : Node3D
{
    private static readonly Color ValidColor = new(0.35f, 1f, 0.5f);
    private static readonly Color BlockedColor = new(1f, 0.3f, 0.25f);
    private static readonly Color OreColor = new(1f, 0.8f, 0.32f);

    /// <summary>How often the power the plan shows is read again while the ghost stands still (ticks).</summary>
    private const int PowerRecheckTicks = 5;

    private Node3D? _model;
    private MeshInstance3D _overlay = null!;
    private Label3D _label = null!;
    private StandardMaterial3D _tint = null!;
    private StandardMaterial3D _overlayMaterial = null!;
    private (int X, int Y, int Heading) _shown = (int.MinValue, 0, 0);
    private string? _problem;
    private (int X, int Y, int Heading) _powerAt = (int.MinValue, 0, 0);
    private int _powerTick;
    private readonly List<(int X, int Y, byte Mark)> _marks = [], _shownMarks = [];

    public SimWorld World { get; init; } = null!;
    public TerrainGrid Terrain { get; init; } = null!;
    public Func<float, float, float> Height { get; init; } = null!;
    /// <summary>Ore the player knows of on a cell (World.OreDeposits.ShownOre); none without it.</summary>
    public Func<int, int, int>? KnownOre { get; init; }
    /// <summary>Where the plan goes on the ground (World.SimulationView.Marks); none without it.</summary>
    public Func<PlacementMarks?>? Marks { get; init; }
    /// <summary>The player placing the building (whose power networks the plan shows).</summary>
    public int Player { get; private set; }
    /// <summary>Whether the building would get power there, as the plan's symbol shows it.</summary>
    public SitePower Power { get; private set; }
    /// <summary>The plan's marks on the ground: cell and mark (World.PlacementMarks.Mark), footprint first, then pads and the arrow.</summary>
    public IReadOnlyList<(int X, int Y, byte Mark)> PlanMarks => _shownMarks;

    /// <summary>Whether the ghost's building takes ore from around it (a mine or an LC mining refinery).</summary>
    public bool ShowsCatchment => Design != null && MineCatchment.Applies(Design.Stats.Structure);
    /// <summary>Cells of the shown catchment (0 for other buildings).</summary>
    public int CatchmentCells { get; private set; }
    /// <summary>Known ore within the catchment, and the credits it would make.</summary>
    public int CatchmentOre { get; private set; } = -1;
    public int CatchmentCredits { get; private set; }
    /// <summary>The label's text over the ghost ("" without a catchment).</summary>
    public string CatchmentText => _label.Visible ? _label.Text : "";

    public BuildingDesign? Design { get; private set; }
    /// <summary>
    /// Placing an add-on (solar cell, reactor, ...) of this building: the site must also touch it or one of its add-ons
    /// (Simulation.SimWorld.AddOnSiteProblem). Null: an ordinary building.
    /// </summary>
    public Simulation.Units.Unit? AddOnMaster { get; set; }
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
        // The catchment's ore, like the floating credit texts but smaller and steady (fixed size, ~16 px at 1080p).
        _label = new Label3D
        {
            Name = "CatchmentLabel",
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            FixedSize = true,
            NoDepthTest = true,
            PixelSize = 0.0007f,
            FontSize = 30,
            OutlineSize = 10,
            OutlineModulate = new Color(0, 0, 0, 0.8f),
            Font = HudStyle.Bold,
            RenderPriority = 10,
            OutlineRenderPriority = 9,
            Visible = false,
        };
        AddChild(_label);
        Visible = false;
    }

    /// <summary>Starts placing <paramref name="design"/> for <paramref name="player"/> (also its colour).</summary>
    public void Begin(BuildingDesign design, int player)
    {
        End();
        Design = design;
        Player = player;
        _model = UnitComposer.Compose(design.Blueprint);
        if (_model != null)
        {
            UnitComposer.ApplyPlayer(_model, player, UnitComposer.FactionOf(design.Blueprint));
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
        CatchmentOre = -1;
        CatchmentCells = 0;
        _label.Visible = false;
        Visible = true;
    }

    public void End()
    {
        _model?.QueueFree();
        _model = null;
        Design = null;
        AddOnMaster = null;
        Visible = false;
        HasPosition = false;
        Footprint = [];
        _overlay.Mesh = null;
        _label.Visible = false;
        CatchmentOre = -1;
        CatchmentCells = 0;
        _problem = null;
        _powerAt = (int.MinValue, 0, 0);
        Power = SitePower.Ok;
        if (_shownMarks.Count > 0)
            Marks?.Invoke()?.ClearPlan();
        _shownMarks.Clear();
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
            _model.Rotation = new Vector3(0, -BinaryAngle.ToRadians(LevelLoader.SimHeading(MisHeading)), 0);

        UpdateValidity(rebuild: true);
    }

    /// <summary>
    /// The model at the level its ground would get (SimWorld.SiteGround), re-checked with the validity: work next to the site
    /// changes it while the cursor stands still. Without terrain heights on the ground under the anchor's centre.
    /// </summary>
    private void PlaceModel()
    {
        if (_model == null || Design == null)
            return;
        var (x, y) = Anchor;
        var level = World.SiteGroundLevel(Design.Stats, Footprint, Anchor, LevelLoader.SimHeading(MisHeading));
        var position = new Vector3(x + 0.5f, level is { } raw ? raw / 256f : Height(x + 0.5f, y + 0.5f), y + 0.5f);
        if (_model.Position != position)
            _model.Position = position;
    }

    private bool SiteFits(int x, int y, int misHeading) =>
        Design != null && Problem(LevelLoader.FootprintCells(Design.Blueprint, x, y, misHeading), misHeading, (x, y)) == null;

    /// <summary>The simulation's rule for the site: a building's, or an add-on's (next to its building).</summary>
    private string? Problem(IReadOnlyList<(int X, int Y)> footprint, int misHeading, (int X, int Y) anchor) =>
        Design == null ? "not a building"
        : AddOnMaster is { } master ? World.AddOnSiteProblem(master, Design.Stats, footprint, LevelLoader.SimHeading(misHeading), anchor)
        : World.SiteProblem(Design.Stats, footprint, LevelLoader.SimHeading(misHeading), anchor);

    /// <summary>Validity changes as units/buildings move, so it is re-checked every frame (the catchment's ore and the plan too).</summary>
    private void UpdateValidity(bool rebuild = false)
    {
        // The simulation's own rule (shipyards stand on the shore line with the dock towards the water, see SimWorld.Naval).
        _problem = Design != null ? Problem(Footprint, MisHeading, Anchor) : "not a building";
        PlaceModel();
        var valid = _problem == null;
        var ore = UpdateCatchment();
        if (valid != Valid || rebuild || ore)
        {
            Valid = valid;
            _tint.AlbedoColor = (valid ? ValidColor : BlockedColor) with { A = 0.2f };
            RebuildOverlay();
        }

        UpdatePower();
        UpdateMarks();
    }

    /// <summary>Reads the power the site would get when the ghost moved or turned, and every few ticks while it stands.</summary>
    private void UpdatePower()
    {
        if (Design == null || (_powerAt == (Anchor.X, Anchor.Y, MisHeading) && World.Tick - _powerTick < PowerRecheckTicks))
            return;
        _powerAt = (Anchor.X, Anchor.Y, MisHeading);
        _powerTick = World.Tick;
        // An add-on draws its power through its building.
        Power = AddOnMaster != null ? SitePower.Ok : World.PlacementPower(Player, FixVec2.CellCenter(Anchor.X, Anchor.Y), Design.Stats);
    }

    /// <summary>
    /// The plan on the ground: the verdict symbol on every footprint cell, a pad on each service cell (SimWorld.ServiceCells),
    /// the facing arrow; a cell that keeps the building off the site marked as blocking. Handed to the marks only when it changed.
    /// </summary>
    private void UpdateMarks()
    {
        if (Marks?.Invoke() is not { } marks || Design == null || !HasPosition)
            return;
        var stats = Design.Stats;
        var heading = LevelLoader.SimHeading(MisHeading);
        var verdict = PlacementMarks.VerdictFrame(Valid, Power);
        _marks.Clear();
        for (var i = 0; i < Footprint.Count; i++)
        {
            var (x, y) = Footprint[i];
            _marks.Add((x, y, PlacementMarks.Mark(verdict, World.SiteCellBlocked(stats, x, y))));
        }

        Span<ServiceCell> service = stackalloc ServiceCell[SimWorld.MaxServiceCells];
        var count = SimWorld.ServiceCells(stats, Anchor, heading, Footprint, service);
        for (var i = 0; i < count; i++)
        {
            var cell = service[i];
            // A factory's door also blocks when it opens into a pocket (SimWorld.AccessProblem); a cell whose corners the level
            // puts out of true (SimWorld.SiteGround) blocks too.
            var blocking = World.ServiceCellBlocked(stats, cell) || World.ServiceCellGroundBlocked(stats, Footprint, cell) ||
                           (cell.Kind == ServiceKind.Exit && _problem == "exit blocked");
            _marks.Add((cell.X, cell.Y, PlacementMarks.Mark(PlacementMarks.PadFrame, blocking)));
        }

        if (SimWorld.FacingArrow(Footprint, heading, service[..count], out var arrow, out var direction))
            _marks.Add((arrow.X, arrow.Y, PlacementMarks.Mark(PlacementMarks.FirstArrowFrame + direction)));

        if (_marks.Count == _shownMarks.Count)
        {
            var same = true;
            for (var i = 0; i < _marks.Count && same; i++)
                same = _marks[i] == _shownMarks[i];
            if (same)
                return;
        }

        marks.ClearPlan();
        foreach (var (x, y, mark) in _marks)
            marks.SetPlan(x, y, mark);
        _shownMarks.Clear();
        _shownMarks.AddRange(_marks);
    }

    /// <summary>The catchment's known ore and its label; returns whether the ore changed (the overlay shows it per cell).</summary>
    private bool UpdateCatchment()
    {
        if (!ShowsCatchment || !HasPosition)
        {
            _label.Visible = false;
            CatchmentCells = 0;
            return false;
        }

        var (x, y) = Anchor;
        var ore = MineCatchment.Ore(KnownOre ?? ((_, _) => 0), x, y, Terrain.CellsX, Terrain.CellsY);
        _label.Position = new Vector3(x + 0.5f, Height(x + 0.5f, y + 0.5f) + 3.2f, y + 0.5f);
        _label.Visible = true;
        CatchmentCells = MineCatchment.CellCount(x, y, Terrain.CellsX, Terrain.CellsY);
        if (ore == CatchmentOre)
            return false;
        CatchmentOre = ore;
        CatchmentCredits = MineCatchment.Credits(Design!.Stats.Structure!.Role, ore);
        _label.Text = ore > 0 ? UiText.F("Rohstoffe in Reichweite: {0} CR", HudStyle.Number(CatchmentCredits)) : UiText.L("Keine Rohstoffe in Reichweite");
        _label.Modulate = ore > 0 ? OreColor : new Color(0.85f, 0.85f, 0.85f);
        return true;
    }

    /// <summary>The catchment overlay of a mine (the footprint's own cells are the plan's, World.PlacementMarks).</summary>
    private void RebuildOverlay()
    {
        if (!ShowsCatchment || !HasPosition || Footprint.Count == 0)
        {
            _overlay.Mesh = null;
            return;
        }

        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        AddCatchment(st, 0.06f);
        st.SetMaterial(_overlayMaterial);
        _overlay.Mesh = st.Commit();
    }

    /// <summary>
    /// The catchment under the footprint: cells with known ore tinted gold by their amount (faintly where there is none),
    /// and a thin gold line around the square, kept subtle next to the footprint's own colours.
    /// </summary>
    private void AddCatchment(SurfaceTool st, float lift)
    {
        var (ax, ay) = Anchor;
        var footprint = Footprint.ToHashSet();
        var cells = MineCatchment.Cells(ax, ay, Terrain.CellsX, Terrain.CellsY).ToList();
        var area = cells.ToHashSet();
        Vector3 V(float cx, float cy, float above) => new(cx, CornerHeight(cx, cy) + lift + above, cy);
        foreach (var (x, y) in cells)
        {
            if (footprint.Contains((x, y)))
                continue;
            var ore = KnownOre?.Invoke(x, y) ?? 0;
            var color = OreColor with { A = ore > 0 ? 0.12f + 0.3f * Mathf.Min(ore / 255f, 1f) : 0.035f };
            Vector3 a = V(x, y, -0.01f), b = V(x + 1, y, -0.01f), c = V(x + 1, y + 1, -0.01f), d = V(x, y + 1, -0.01f);
            foreach (var v in new[] { a, b, c, a, c, d })
            {
                st.SetColor(color);
                st.AddVertex(v);
            }
        }

        var edge = OreColor with { A = 0.75f };
        const float w = 0.05f;
        void Line(Vector2 p, Vector2 q, Vector2 inward)
        {
            var quad = new[] { V(p.X, p.Y, 0f), V(q.X, q.Y, 0f), V(q.X + inward.X * w, q.Y + inward.Y * w, 0f), V(p.X, p.Y, 0f), V(q.X + inward.X * w, q.Y + inward.Y * w, 0f), V(p.X + inward.X * w, p.Y + inward.Y * w, 0f) };
            foreach (var v in quad)
            {
                st.SetColor(edge);
                st.AddVertex(v);
            }
        }

        foreach (var (x, y) in cells)
        {
            if (!area.Contains((x, y - 1)))
                Line(new Vector2(x, y), new Vector2(x + 1, y), Vector2.Down);
            if (!area.Contains((x, y + 1)))
                Line(new Vector2(x, y + 1), new Vector2(x + 1, y + 1), Vector2.Up);
            if (!area.Contains((x - 1, y)))
                Line(new Vector2(x, y), new Vector2(x, y + 1), Vector2.Right);
            if (!area.Contains((x + 1, y)))
                Line(new Vector2(x + 1, y), new Vector2(x + 1, y + 1), Vector2.Left);
        }
    }

    private float CornerHeight(float x, float y)
    {
        int ix = Mathf.Clamp(Mathf.RoundToInt(x), 0, Terrain.CellsX), iy = Mathf.Clamp(Mathf.RoundToInt(y), 0, Terrain.CellsY);
        return Mathf.Max(Terrain.HeightAt(ix, iy), Height(x, y));
    }
}

/// <summary>
/// Rally flags and dashed ground lines for the selected factories and supply centres, and dashed lines for the selected
/// harvesters' routes (Simulation SimWorld.Routes; GameHud.Routes.cs).
/// </summary>
public partial class RallyMarkers : Node3D
{
    private readonly List<(MeshInstance3D Line, Node3D Flag, int FactoryId, (int, int) Rally)> _markers = [];
    private readonly List<(int Id, (int X, int Y) Rally, Vector2 From)> _wantedRallies = [];
    // Route lines by their end cells; rebuilt only when the set changes.
    private readonly List<(MeshInstance3D Line, (int, int, int, int) Ends)> _routes = [];
    private readonly List<(int, int, int, int)> _wantedRoutes = [];
    // The two triangles of one dash, reused by DashedLine.
    private readonly Vector3[] _quad = new Vector3[6];
    // The builder of a dashed line, reused for every line.
    private readonly SurfaceTool _tool = new();

    /// <summary>Route lines shown (QA).</summary>
    public int RouteLineCount => _routes.Count;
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
    public void Show(List<int> factoryIds)
    {
        // Called every frame: a reused list and plain loops, no allocation.
        _wantedRallies.Clear();
        foreach (var id in factoryIds)
        {
            if (World.Find(id) is { RallyPoint: { } rally } u)
                _wantedRallies.Add((u.Id, rally, new Vector2(u.Position.X.ToFloat(), u.Position.Y.ToFloat())));
        }

        for (var i = _markers.Count - 1; i >= 0; i--)
        {
            var m = _markers[i];
            if (WantsRally(m.FactoryId, m.Rally))
                continue;
            m.Line.QueueFree();
            m.Flag.QueueFree();
            _markers.RemoveAt(i);
        }

        foreach (var w in _wantedRallies)
        {
            if (HasMarker(w.Id))
                continue;
            var to = new Vector2(w.Rally.X + 0.5f, w.Rally.Y + 0.5f);
            var line = new MeshInstance3D { Mesh = DashedLine(w.From, to, Color), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            AddChild(line);
            var flag = CreateFlag();
            flag.Position = new Vector3(to.X, Height(to.X, to.Y), to.Y);
            AddChild(flag);
            _markers.Add((line, flag, w.Id, w.Rally));
        }
    }

    private bool WantsRally(int id, (int, int) rally)
    {
        foreach (var w in _wantedRallies)
        {
            if (w.Id == id && w.Rally == rally)
                return true;
        }

        return false;
    }

    private bool HasMarker(int id)
    {
        foreach (var m in _markers)
        {
            if (m.FactoryId == id)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Dashed lines for the routes of these harvesters: a transporter's mine to its refinery, a harvester's point to its refinery;
    /// with one end only, from the unit's cell. Units without a route order get none.
    /// </summary>
    public void ShowRoutes(List<Simulation.Units.Unit> harvesters)
    {
        _wantedRoutes.Clear();
        foreach (var unit in harvesters)
        {
            if (!unit.RouteSet)
                continue;
            (int X, int Y)? from = unit.HarvestPoint ?? (World.Find(unit.RouteSource) is { IsAlive: true } mine ? mine.Position.Cell : null);
            (int X, int Y)? to = World.Find(unit.RouteDestination) is { IsAlive: true } refinery ? refinery.Position.Cell : null;
            if (from is { } f && to is { } t)
                AddRoute(f, t);
            else if ((from ?? to) is { } end)
                AddRoute(unit.Position.Cell, end);
        }

        // Only the lines whose ends changed are rebuilt (a one-ended route follows its unit's cell, a moved point), each into the mesh
        // of a line no longer wanted; nodes are made only for more lines than before and freed only for fewer.
        foreach (var ends in _wantedRoutes)
        {
            if (HasRoute(ends))
                continue;
            var (fx, fy, tx, ty) = ends;
            var from = new Vector2(fx + 0.5f, fy + 0.5f);
            var to = new Vector2(tx + 0.5f, ty + 0.5f);
            if (StaleRoute() is var stale and >= 0)
            {
                DashedLine(from, to, GameHud.RouteColor, (ArrayMesh)_routes[stale].Line.Mesh);
                _routes[stale] = (_routes[stale].Line, ends);
                continue;
            }

            var line = new MeshInstance3D { Mesh = DashedLine(from, to, GameHud.RouteColor), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            AddChild(line);
            _routes.Add((line, ends));
        }

        for (var i = _routes.Count - 1; i >= 0; i--)
        {
            if (_wantedRoutes.Contains(_routes[i].Ends))
                continue;
            _routes[i].Line.QueueFree();
            _routes.RemoveAt(i);
        }
    }

    /// <summary>The index of a route line whose ends are no longer wanted, or -1.</summary>
    private int StaleRoute()
    {
        for (var i = 0; i < _routes.Count; i++)
        {
            if (!_wantedRoutes.Contains(_routes[i].Ends))
                return i;
        }

        return -1;
    }

    private bool HasRoute((int, int, int, int) ends)
    {
        foreach (var route in _routes)
        {
            if (route.Ends == ends)
                return true;
        }

        return false;
    }

    private void AddRoute((int X, int Y) from, (int X, int Y) to)
    {
        var ends = (from.X, from.Y, to.X, to.Y);
        if (from != to && !_wantedRoutes.Contains(ends)) // units sharing a route draw it once
            _wantedRoutes.Add(ends);
    }

    public override void _Process(double delta)
    {
        // Gentle wave so the flag reads as a marker, not scenery.
        var t = (float)Time.GetTicksMsec() / 1000f;
        foreach (var m in _markers)
            m.Flag.GetChild<Node3D>(1).Rotation = new Vector3(0, Mathf.Sin(t * 3f) * 0.25f, 0);
    }

    /// <summary>The dashed line as a mesh: a new one, or <paramref name="into"/> emptied and filled again (no new mesh per change).</summary>
    private ArrayMesh DashedLine(Vector2 from, Vector2 to, Color color, ArrayMesh? into = null)
    {
        var st = _tool;
        st.Clear();
        into?.ClearSurfaces();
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
            (_quad[0], _quad[1], _quad[2], _quad[3], _quad[4], _quad[5]) = (a, b, c, a, c, d);
            foreach (var v in _quad)
            {
                st.SetColor(color with { A = alpha });
                st.AddVertex(v);
            }
        }

        st.SetMaterial(_material);
        return st.Commit(into);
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
