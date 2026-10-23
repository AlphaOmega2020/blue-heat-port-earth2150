using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The reach of the player's power networks on the ground (the original's "Energiereichweite zeigen",
/// translateShortcutPowerNetwork): every cell whose centre a connected power plant or transmitter reaches with its
/// PowerTransmitterRange (the original's octagonal distance, Simulation.SimWorld.PowerDistance) is tinted faintly in the
/// power colour, with a brighter line along the edge; each network has its own shade. While a building is placed, the
/// ghost's anchor says whether it would be in reach ("Im Energienetz" / "Außer Reichweite der Energie"); a plant or
/// transmitter shows its own reach and connect range around the cursor. Presentation only: reads the world.
/// </summary>
public partial class PowerNetworkOverlay : Node3D
{
    private static readonly Color[] Shades =
    [
        new(0.45f, 0.82f, 1f), new(0.55f, 1f, 0.75f), new(0.85f, 0.75f, 1f), new(1f, 0.85f, 0.5f), new(0.6f, 0.95f, 0.95f),
    ];

    private MeshInstance3D _mesh = null!;
    private MeshInstance3D _ghostMesh = null!;
    private Label3D _label = null!;
    private StandardMaterial3D _material = null!;
    private string _shownKey = "";
    private string _ghostKey = "";

    public SimWorld World { get; init; } = null!;
    public Formats.Lnd.TerrainGrid Terrain { get; init; } = null!;
    public Func<float, float, float> Height { get; init; } = null!;
    public int Player { get; set; }

    /// <summary>Cells the shown networks reach (QA).</summary>
    public int ReachCells { get; private set; }
    /// <summary>The text at the placement ghost ("" when none is shown).</summary>
    public string GhostText => _label.Visible ? _label.Text : "";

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
        _mesh = new MeshInstance3D { Name = "Reach", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(_mesh);
        _ghostMesh = new MeshInstance3D { Name = "GhostReach", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(_ghostMesh);
        _label = new Label3D
        {
            Name = "ReachLabel",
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

    /// <summary>
    /// Shows the networks' reach (or hides it), and around a ghost being placed whether its building would have power.
    /// <paramref name="ghost"/>: the anchor cell and stats of a building being placed, or null.
    /// </summary>
    public void Show(bool networks, (int X, int Y, UnitStats Stats)? ghost)
    {
        Visible = networks || ghost != null;
        if (!Visible)
            return;
        var sources = networks ? World.PowerReachSources(Player).ToList() : [];
        var key = string.Join(";", sources.Select(s => $"{s.Id}:{s.PowerNetwork}"));
        if (key != _shownKey)
        {
            _shownKey = key;
            RebuildReach(sources);
        }

        ShowGhost(ghost);
    }

    private void ShowGhost((int X, int Y, UnitStats Stats)? ghost)
    {
        if (ghost is not { Stats.Structure: { NeedsNetwork: true } s } g || Player == SimWorld.NeutralOwner)
        {
            _label.Visible = false;
            _ghostMesh.Mesh = null;
            _ghostKey = "";
            return;
        }

        var position = FixVec2.CellCenter(g.X, g.Y);
        var connector = s.IsPowerPlant || s.Transmitter;
        var inReach = World.InPowerReach(Player, position, connector);
        _label.Position = new Vector3(g.X + 0.5f, Height(g.X + 0.5f, g.Y + 0.5f) + 2.6f, g.Y + 0.5f);
        _label.Visible = true;
        _label.Text = connector
            ? inReach ? UiText.L("Verbindet sich mit dem Energienetz") : s.IsPowerPlant ? UiText.L("Neues Energienetz") : UiText.L("Kein Energienetz in Verbindungsreichweite")
            : inReach ? UiText.L("Im Energienetz") : UiText.L("Außer Reichweite der Energie");
        _label.Modulate = inReach || s.IsPowerPlant ? HudStyle.Power : HudStyle.Warn;

        // A plant or transmitter: its own reach (filled) and connect range (outline) around the cursor.
        var ghostKey = connector ? $"{g.X},{g.Y},{s.PowerRange},{s.ConnectRange}" : "";
        if (ghostKey == _ghostKey)
            return;
        _ghostKey = ghostKey;
        if (!connector)
        {
            _ghostMesh.Mesh = null;
            return;
        }

        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        var reach = Cells(position, s.PowerRange);
        AddArea(st, reach, HudStyle.Power with { A = 0.10f }, HudStyle.Power with { A = 0.9f }, 0.08f);
        if (s.ConnectRange > s.PowerRange)
            AddArea(st, Cells(position, s.ConnectRange), new Color(1, 1, 1, 0), HudStyle.Power with { A = 0.45f }, 0.09f);
        st.SetMaterial(_material);
        _ghostMesh.Mesh = st.Commit();
    }

    /// <summary>The cells (within the map) whose centre is within <paramref name="range"/> of <paramref name="from"/>.</summary>
    private HashSet<(int X, int Y)> Cells(FixVec2 from, int range)
    {
        var cells = new HashSet<(int X, int Y)>();
        var (cx, cy) = from.Cell;
        var limit = Math.Min(range, Math.Max(Terrain.CellsX, Terrain.CellsY));
        for (var y = Math.Max(cy - limit, 0); y <= Math.Min(cy + limit, Terrain.CellsY - 1); y++)
        {
            for (var x = Math.Max(cx - limit, 0); x <= Math.Min(cx + limit, Terrain.CellsX - 1); x++)
            {
                if (SimWorld.PowerDistance(from, FixVec2.CellCenter(x, y)) <= range)
                    cells.Add((x, y));
            }
        }

        return cells;
    }

    private void RebuildReach(List<Unit> sources)
    {
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        var networks = sources.Select(s => s.PowerNetwork).Distinct().Order().ToList();
        var covered = new HashSet<(int X, int Y)>();
        foreach (var network in networks)
        {
            var cells = new HashSet<(int X, int Y)>();
            foreach (var source in sources.Where(s => s.PowerNetwork == network))
                cells.UnionWith(Cells(source.Position, source.Stats.Structure!.PowerRange));
            cells.ExceptWith(covered); // where networks overlap the first one's shade stays
            covered.UnionWith(cells);
            var shade = Shades[networks.IndexOf(network) % Shades.Length];
            AddArea(st, cells, shade with { A = 0.09f }, shade with { A = 0.7f }, 0.05f);
        }

        ReachCells = covered.Count;
        st.SetMaterial(_material);
        _mesh.Mesh = covered.Count > 0 ? st.Commit() : null;
    }

    /// <summary>Cells tinted with <paramref name="fill"/> and a line of <paramref name="edge"/> along the area's border.</summary>
    private void AddArea(SurfaceTool st, HashSet<(int X, int Y)> cells, Color fill, Color edge, float lift)
    {
        Vector3 V(float x, float y, float above) => new(x, CornerHeight(x, y) + lift + above, y);
        if (fill.A > 0)
        {
            foreach (var (x, y) in cells)
            {
                Vector3 a = V(x, y, 0), b = V(x + 1, y, 0), c = V(x + 1, y + 1, 0), d = V(x, y + 1, 0);
                foreach (var v in new[] { a, b, c, a, c, d })
                {
                    st.SetColor(fill);
                    st.AddVertex(v);
                }
            }
        }

        const float w = 0.08f;
        void Line(Vector2 p, Vector2 q, Vector2 inward)
        {
            var quad = new[]
            {
                V(p.X, p.Y, 0.01f), V(q.X, q.Y, 0.01f), V(q.X + inward.X * w, q.Y + inward.Y * w, 0.01f),
                V(p.X, p.Y, 0.01f), V(q.X + inward.X * w, q.Y + inward.Y * w, 0.01f), V(p.X + inward.X * w, p.Y + inward.Y * w, 0.01f),
            };
            foreach (var v in quad)
            {
                st.SetColor(edge);
                st.AddVertex(v);
            }
        }

        foreach (var (x, y) in cells)
        {
            if (!cells.Contains((x, y - 1)))
                Line(new Vector2(x, y), new Vector2(x + 1, y), Vector2.Down);
            if (!cells.Contains((x, y + 1)))
                Line(new Vector2(x, y + 1), new Vector2(x + 1, y + 1), Vector2.Up);
            if (!cells.Contains((x - 1, y)))
                Line(new Vector2(x, y), new Vector2(x, y + 1), Vector2.Right);
            if (!cells.Contains((x + 1, y)))
                Line(new Vector2(x + 1, y), new Vector2(x + 1, y + 1), Vector2.Left);
        }
    }

    private float CornerHeight(float x, float y)
    {
        int ix = Mathf.Clamp(Mathf.RoundToInt(x), 0, Terrain.CellsX), iy = Mathf.Clamp(Mathf.RoundToInt(y), 0, Terrain.CellsY);
        return Mathf.Max(Terrain.HeightAt(ix, iy), Height(x, y));
    }
}
