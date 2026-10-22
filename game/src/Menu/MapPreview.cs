using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.World;
using Godot;

namespace Earth2150.Menu;

/// <summary>A start position drawn on a <see cref="MapPreview"/> (cell coordinates).</summary>
public readonly record struct PreviewMarker(int X, int Y, Color Color, string Label, bool Highlight = false, bool Dimmed = false, bool Small = false);

/// <summary>
/// Top-down map preview: every cell in its tile's average colour (the original tile set), hill-shaded, with lakes
/// tinted by depth, plus numbered start-position markers. Previews are generated once per level and cached.
/// </summary>
public partial class MapPreview : Control
{
    private static readonly Dictionary<string, ImageTexture> Cache = new(StringComparer.OrdinalIgnoreCase);

    private ImageTexture? _texture;
    private Vector2 _cells;
    private IReadOnlyList<PreviewMarker> _markers = [];
    private string? _error;

    public Color Accent { get; set; } = MenuStyle.Neutral;

    public IReadOnlyList<PreviewMarker> Markers
    {
        get => _markers;
        set
        {
            _markers = value;
            QueueRedraw();
        }
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        ClipContents = true;
    }

    public void SetMap(MapInfo? map)
    {
        _error = null;
        _texture = null;
        _cells = Vector2.Zero;
        if (map != null)
        {
            try
            {
                _texture = Texture(map.Id, out _cells);
            }
            catch (Exception e)
            {
                _error = e.Message;
                GD.PushWarning($"Menu: no preview for {map.Id}: {e.Message}");
            }
        }

        QueueRedraw();
    }

    /// <summary>Preview texture of a level (cached).</summary>
    public static ImageTexture Texture(string levelId, out Vector2 cells)
    {
        var grid = LevelCatalog.Terrain(levelId);
        cells = new Vector2(grid.CellsX, grid.CellsY);
        if (!Cache.TryGetValue(levelId, out var texture))
        {
            texture = ImageTexture.CreateFromImage(Render(grid));
            Cache[levelId] = texture;
        }

        return texture;
    }

    /// <summary>Area of the control the map occupies (aspect-correct, centred).</summary>
    public Rect2 MapArea()
    {
        if (_cells == Vector2.Zero)
            return new Rect2(Vector2.Zero, Size);
        var scale = Mathf.Min(Size.X / _cells.X, Size.Y / _cells.Y);
        var size = _cells * scale;
        return new Rect2((Size - size) / 2, size);
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.015f, 0.02f, 0.025f, 0.85f));
        if (_texture == null)
        {
            if (_error != null)
                DrawString(MenuStyle.Regular, new Vector2(MenuStyle.Pxf(12), Size.Y / 2), UiText.L("Keine Vorschau"), HorizontalAlignment.Left, -1, MenuStyle.Px(14), MenuStyle.TextFaint);
            return;
        }

        var area = MapArea();
        DrawTextureRect(_texture, area, false);
        // Subtle vignette frame.
        DrawRect(area, MenuStyle.Line with { A = 0.6f }, filled: false, width: 1f);

        var radius = Mathf.Clamp(area.Size.X / 26f, MenuStyle.Pxf(9), MenuStyle.Pxf(15));
        var font = MenuStyle.Bold;
        var fontSize = Mathf.RoundToInt(radius * 1.1f);
        foreach (var marker in _markers)
        {
            var p = area.Position + new Vector2(marker.X + 0.5f, marker.Y + 0.5f) / _cells * area.Size;
            var alpha = marker.Dimmed ? 0.4f : 1f;
            if (marker.Small)
            {
                DrawCircle(p, radius * 0.45f + MenuStyle.Pxf(1.5f), new Color(0, 0, 0, 0.7f * alpha), antialiased: true);
                DrawCircle(p, radius * 0.45f, marker.Color with { A = alpha }, antialiased: true);
                continue;
            }

            if (marker.Highlight)
            {
                DrawCircle(p, radius * 1.75f, Colors.White with { A = 0.16f }, antialiased: true);
                DrawArc(p, radius * 1.55f, 0, Mathf.Tau, 40, Colors.White, MenuStyle.Pxf(2), antialiased: true);
            }

            DrawCircle(p, radius + MenuStyle.Pxf(2), new Color(0, 0, 0, 0.7f * alpha), antialiased: true);
            DrawCircle(p, radius, marker.Color with { A = alpha }, antialiased: true);
            var textColor = marker.Color.Luminance > 0.6f ? new Color(0.05f, 0.05f, 0.05f, alpha) : Colors.White with { A = alpha };
            var textSize = font.GetStringSize(marker.Label, HorizontalAlignment.Left, -1, fontSize);
            DrawString(font, p + new Vector2(-textSize.X / 2, fontSize * 0.36f), marker.Label, HorizontalAlignment.Left, -1, fontSize, textColor);
        }
    }

    /// <summary>Cell colours from the tile set's average tile colours, lit from the north-west, lakes tinted by depth.</summary>
    public static Image Render(TerrainGrid grid)
    {
        var colors = TerrainRenderer.TileAverageColors(grid.TileSet);
        var image = Image.CreateEmpty(grid.CellsX, grid.CellsY, false, Image.Format.Rgba8);
        var light = new Vector3(-0.55f, 1.0f, -0.65f).Normalized();
        var deep = new Color(0.05f, 0.17f, 0.24f);
        var shallow = new Color(0.16f, 0.36f, 0.42f);
        for (var y = 0; y < grid.CellsY; y++)
        {
            for (var x = 0; x < grid.CellsX; x++)
            {
                var dx = (grid.HeightAt(x + 1, y) + grid.HeightAt(x + 1, y + 1) - grid.HeightAt(x, y) - grid.HeightAt(x, y + 1)) * 0.5f;
                var dz = (grid.HeightAt(x, y + 1) + grid.HeightAt(x + 1, y + 1) - grid.HeightAt(x, y) - grid.HeightAt(x + 1, y)) * 0.5f;
                var normal = new Vector3(-dx * 1.6f, 1f, -dz * 1.6f).Normalized();
                var shade = 0.5f + 0.7f * Mathf.Max(normal.Dot(light), 0f);
                var color = colors[grid.Tiles[y * grid.CellsX + x] % colors.Length] * shade;

                var ground = (grid.HeightAt(x, y) + grid.HeightAt(x + 1, y) + grid.HeightAt(x, y + 1) + grid.HeightAt(x + 1, y + 1)) * 0.25f;
                var water = Mathf.Max(Mathf.Max(grid.WaterAt(x, y), grid.WaterAt(x + 1, y)), Mathf.Max(grid.WaterAt(x, y + 1), grid.WaterAt(x + 1, y + 1)));
                if (water > ground)
                {
                    var depth = Mathf.Clamp((water - ground) / 2.5f, 0f, 1f);
                    color = color.Lerp(shallow.Lerp(deep, depth), 0.55f + 0.4f * depth);
                }

                color.A = 1f;
                image.SetPixel(x, y, color);
            }
        }

        return image;
    }
}
