using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Minimap: hillshaded terrain overview (each cell coloured with its tile's average colour), rich ore cells in white
/// (World.OreDeposits), units as player-coloured dots, and the camera's real view footprint. Left click/drag moves the
/// camera; right click orders the selection.
/// The terrain, fog and unit dots are redrawn <see cref="RedrawInterval"/> apart (hundreds of dots are not worth
/// re-recording every frame); the view footprint is an overlay child redrawn every frame.
/// </summary>
public partial class Minimap : Control
{
    /// <summary>Seconds between redraws of the unit dots.</summary>
    private const double RedrawInterval = 0.1;

    private Texture2D? _terrainTexture;
    private Vector2 _mapCells;
    private bool _dragging;
    private double _redrawIn;
    private (Transform3D, float, Vector2, bool) _footprintKey;
    private readonly List<Vector2> _footprintHits = [];
    private MinimapFootprint? _footprint;

    /// <summary>Overview of the underground layer, drawn instead of the terrain while it is shown (see LayerView).</summary>
    public Texture2D? UndergroundTexture { get; set; }

    public Camera.RtsCamera Camera { get; set; } = null!;
    public SimulationView? Simulation { get; set; }
    public Func<Vector2, Vector3?>? GroundPicker { get; set; }
    /// <summary>Invoked with a map cell when the player right-clicks the minimap.</summary>
    public Action<int, int>? OrderMove { get; set; }

    public void SetTerrain(TerrainGrid grid)
    {
        _mapCells = new Vector2(grid.CellsX, grid.CellsY);
        _terrainTexture = ImageTexture.CreateFromImage(RenderOverview(grid));
        QueueRedraw();
    }

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(260, 260);
        MouseFilter = MouseFilterEnum.Stop;
        ClipContents = true; // the view footprint can extend beyond the map when zoomed far out
        _footprint = new MinimapFootprint { Name = "Footprint", Map = this, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_footprint);
        _footprint.SetAnchorsPreset(LayoutPreset.FullRect);
    }

    public override void _Process(double delta)
    {
        _redrawIn -= delta;
        if (_redrawIn <= 0)
        {
            _redrawIn = RedrawInterval;
            QueueRedraw();
        }

        _footprint?.QueueRedraw();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput || _mapCells == Vector2.Zero)
            return;

        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } left:
                _dragging = left.Pressed;
                if (left.Pressed)
                    JumpTo(left.Position);
                AcceptEvent();
                break;
            case InputEventMouseMotion motion when _dragging:
                JumpTo(motion.Position);
                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true } right:
                // A move order in both mouse schemes ([port]: the original's minimap buttons were not checked). The GUI takes the
                // press first, so the original scheme's cancelling and turning right button (SelectionController.Mouse.cs) never sees it.
                var cell = ToMap(right.Position);
                OrderMove?.Invoke(Mathf.FloorToInt(cell.X), Mathf.FloorToInt(cell.Y));
                AcceptEvent();
                break;
        }
    }

    public override void _Draw()
    {
        var area = MapArea();
        DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.05f, 0.07f, 0.08f, 0.85f));
        if (_terrainTexture == null)
            return;

        DrawTextureRect(LayerView.IsUnderground && UndergroundTexture != null ? UndergroundTexture : _terrainTexture, area, false);
        // Ore: cells rich in ore in white, as on the original's minimap (World.OreDeposits; surface only, before the fog).
        if (!LayerView.IsUnderground && Simulation?.Ore?.MinimapOverlay is { } ore)
            DrawTextureRect(ore, area, false);
        // Fog of war: unexplored cells are black (as in the original, both styles); in the Modern style explored cells out
        // of sight are dimmed (FogOfWar.MinimapOverlay). Hidden enemies are left out below.
        if (Simulation?.Fog?.MinimapOverlay is { } fog)
            DrawTextureRect(fog, area, false);

        if (Simulation?.World != null)
        {
            var dot = Mathf.Max(area.Size.X / _mapCells.X * 1.6f, 2.5f);
            // Buildings destroyed out of sight keep their dots until their place is seen, as their models do, and their place among the
            // others: drawn in the order of their ids, as the world's units are, so that dots on top of each other do not tell either.
            var ghosts = Simulation.Ghosts;
            var units = Simulation.World.Units;
            var g = 0;
            for (var i = 0; i < units.Count; i++)
            {
                for (; g < ghosts.Count && ghosts[g].Unit.Id < units[i].Id; g++)
                    DrawDot(Simulation, ghosts[g].Unit, dot);
                DrawDot(Simulation, units[i], dot);
            }

            for (; g < ghosts.Count; g++)
                DrawDot(Simulation, ghosts[g].Unit, dot);
        }

        // The view footprint and the frame are drawn on top by the overlay child (see MinimapFootprint).
    }

    private void DrawDot(SimulationView simulation, Unit unit, float size)
    {
        if (!simulation.IsShownOnMinimap(unit))
            return;
        var p = ToScreen(new Vector2(unit.Position.X.ToFloat(), unit.Position.Y.ToFloat()));
        DrawRect(new Rect2(p - Vector2.One * size / 2, Vector2.One * size), GameAssets.PlayerColor(simulation.OwnerOnMinimap(unit)));
    }

    /// <summary>The overlay's drawing (every frame): view footprint, then the map frame.</summary>
    internal void DrawOverlay(Control canvas)
    {
        if (_terrainTexture == null)
            return;
        DrawViewFootprint(canvas);
        canvas.DrawRect(MapArea(), new Color(0.6f, 0.75f, 0.8f, 0.6f), filled: false, width: 1f);
    }

    /// <summary>Projects the four screen corners onto the ground and outlines the visible area.</summary>
    private void DrawViewFootprint(Control canvas)
    {
        if (GroundPicker == null)
            return;
        var screen = GetViewport().GetVisibleRect().Size;
        // The ground picks (ray marches over the terrain) are redone only when the view changes.
        var key = (Camera.Camera.GlobalTransform, Camera.Camera.Fov, screen, LayerView.IsUnderground);
        if (key != _footprintKey)
        {
            _footprintKey = key;
            _footprintHits.Clear();
            var corners = new[] { Vector2.Zero, new Vector2(screen.X, 0), screen, new Vector2(0, screen.Y) };
            foreach (var corner in corners)
            {
                var hit = GroundPicker(corner) ?? FallbackGround(corner);
                if (hit is { } h)
                    _footprintHits.Add(new Vector2(h.X, h.Z));
            }
        }

        var points = new List<Vector2>(5);
        foreach (var hit in _footprintHits)
            points.Add(ToScreen(hit));

        if (points.Count == 4)
        {
            points.Add(points[0]);
            canvas.DrawPolyline(points.ToArray(), new Color(1, 1, 1, 0.9f), 1.5f, antialiased: true);
        }
    }

    /// <summary>Intersection with the plane at the camera focus height (for screen corners above the horizon or off-map).</summary>
    private Vector3? FallbackGround(Vector2 screen)
    {
        var origin = Camera.Camera.ProjectRayOrigin(screen);
        var direction = Camera.Camera.ProjectRayNormal(screen);
        var height = Camera.GlobalPosition.Y;
        if (direction.Y > -0.01f)
            direction.Y = -0.01f; // clamp to the horizon so the footprint stays finite
        return origin + direction * ((height - origin.Y) / direction.Y);
    }

    private void JumpTo(Vector2 local)
    {
        var cell = ToMap(local);
        Camera.LookAtPoint(new Vector3(cell.X, 0, cell.Y), instant: false);
    }

    private Rect2 MapArea()
    {
        var margin = 6f;
        var available = Size - Vector2.One * margin * 2;
        var scale = Mathf.Min(available.X / Mathf.Max(_mapCells.X, 1), available.Y / Mathf.Max(_mapCells.Y, 1));
        var size = _mapCells * scale;
        return new Rect2((Size - size) / 2, size);
    }

    private Vector2 ToScreen(Vector2 cell)
    {
        var area = MapArea();
        return area.Position + cell / _mapCells * area.Size;
    }

    private Vector2 ToMap(Vector2 local)
    {
        var area = MapArea();
        return ((local - area.Position) / area.Size * _mapCells).Clamp(Vector2.Zero, _mapCells);
    }

    private static Image RenderOverview(TerrainGrid grid)
    {
        var colors = TerrainRenderer.TileAverageColors(grid.TileSet);
        var image = Image.CreateEmpty(grid.CellsX, grid.CellsY, false, Image.Format.Rgba8);
        var light = new Vector3(-0.6f, 1.2f, -0.5f).Normalized();
        for (var y = 0; y < grid.CellsY; y++)
        {
            for (var x = 0; x < grid.CellsX; x++)
            {
                var dx = grid.HeightAt(x + 1, y) - grid.HeightAt(x, y);
                var dz = grid.HeightAt(x, y + 1) - grid.HeightAt(x, y);
                var normal = new Vector3(-dx, 1f, -dz).Normalized();
                var shade = 0.55f + 0.6f * Mathf.Max(normal.Dot(light), 0f);
                var color = colors[grid.Tiles[y * grid.CellsX + x] % colors.Length] * shade;
                var h = (grid.HeightAt(x, y) + grid.HeightAt(x + 1, y + 1)) * 0.5f;
                if (grid.WaterLevel is { } water && h < water)
                    color = color.Lerp(new Color(0.12f, 0.3f, 0.38f), 0.65f);
                color.A = 1f;
                image.SetPixel(x, y, color);
            }
        }

        return image;
    }
}

/// <summary>Minimap overlay redrawn every frame: the camera's view footprint and the map frame (see <see cref="Minimap"/>).</summary>
public partial class MinimapFootprint : Control
{
    public Minimap? Map { get; set; }

    public override void _Draw() => Map?.DrawOverlay(this);
}
