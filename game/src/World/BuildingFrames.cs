using System.Runtime.InteropServices;
using Earth2150.Simulation;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Selection frames of the buildings on the surface (issue #60), drawn on the ground and the water by an overlay
/// material (<c>shaders/building_frames.gdshader</c>) on the surface's meshes, so a frame lies on the terrain as drawn
/// on any slope, after the ground was levelled or dug, and on the surface over water. One node per world;
/// <see cref="UnitView"/> shows and hides its frame here. Each frame the node reads the frames' places from their views
/// (a view replaced while selected is placed only once it is presented), keeps those of hidden views for when they
/// show again, and uploads the shader's data only when something changed. The overlay is put only on the meshes a
/// frame reaches (terrain and water chunks, the outskirts' patches next to the map): on every surface mesh it drew the
/// whole visible map a second time, about 0.3 ms of GPU time at whole-map zoom. Units, underground buildings and bridge
/// pieces keep their <see cref="SelectionRing"/>. Presentation only.
/// </summary>
public partial class BuildingFrames : Node
{
    /// <summary>Texels (four floats each) per frame in the shader's data.</summary>
    private const int Texels = 3;
    private const int Floats = Texels * 4;

    /// <summary>The least size of a frame on screen in pixels from its centre, before the overlay scale (the shader's min_radius_px).</summary>
    private const float MinPixels = 10f;

    /// <summary>Pixels beyond a frame's outline where its glow has faded out, before the overlay scale (the shader's GLOW_PX).</summary>
    private const float GlowPixels = 16f;

    /// <summary>Cells per side of the squares the frames are listed by, and frame numbers per row of the list.</summary>
    private const int BinCells = 4, ListWidth = 4096;

    /// <summary>
    /// Most rows the frame list gets: 4096 × 4096 entries (Godot's largest texture is 16384 texels a side), so every
    /// square's start in the list, held as a float in the squares' texture, stays exact (2^24). Beyond the capacity the
    /// squares keep their first frames only (see <see cref="Index"/>).
    /// </summary>
    private const int MaxListRows = 4096;

    /// <summary>
    /// Frames per row of the data texture, which grows by whole rows: one row of every frame would pass the largest texture
    /// size (16384 texels) at 5461 frames, and a double-click can select far more.
    /// </summary>
    private const int FramesPerRow = 256;

    private static readonly StringName FrameData = "frame_data", FrameBins = "frame_bins", FrameList = "frame_list", FrameBounds = "frame_bounds", UiScale = "ui_scale";
    private static readonly NodePath OutskirtsPath = "Outskirts";

    private readonly List<UnitView> _views = [];
    private readonly List<Color> _colors = [];
    private readonly List<GeometryInstance3D> _surfaces = [];
    private readonly List<Rect2> _areas = [];
    private readonly List<bool> _covered = [];
    private readonly ShaderMaterial?[] _materials = new ShaderMaterial?[4];
    private ShaderMaterial _overlay = null!; // made in _Ready, which runs before any _Process (the only other user)
    private float[] _data = [], _uploaded = [];
    private byte[] _bytes = [];
    private int _capacity, _count = -1, _terrainChildren = -1, _outskirtsChildren = -1;
    private Image? _image;
    private ImageTexture? _texture;
    private TerrainRenderer? _terrain;
    private float _scale = -1f;
    // The frames by area of the map (see the shader): per square its start in the list and its count, and the list.
    private int _binsX, _binsY, _listRows;
    private int[] _binCounts = [], _binCursor = [], _binEnds = [];
    private float[] _bins = [], _list = [];
    private byte[] _binBytes = [], _listBytes = [];
    private Image? _binImage, _listImage;
    private ImageTexture? _binTexture, _listTexture;

    public SimWorld World { get; init; } = null!; // set by SimulationView.Initialize, the only creator, before AddChild

    /// <summary>Takes the overlay off the surface meshes when this node leaves (they may outlive it).</summary>
    public override void _ExitTree()
    {
        for (var s = 0; s < _surfaces.Count; s++)
        {
            if (_covered[s] && IsInstanceValid(_surfaces[s]))
                _surfaces[s].MaterialOverlay = null;
            _covered[s] = false;
        }

        _count = -1;
    }

    /// <summary>Frames shown now (QA).</summary>
    public int Count => _count < 0 ? 0 : _count;

    /// <summary>Surface meshes that draw the overlay now (QA).</summary>
    public int Covered
    {
        get
        {
            var n = 0;
            foreach (var covered in _covered)
                n += covered ? 1 : 0;
            return n;
        }
    }

    /// <summary>Covered meshes that draw the map's liquid or the outskirts' sea (QA).</summary>
    public int CoveredLiquid
    {
        get
        {
            var n = 0;
            for (var s = 0; s < _surfaces.Count; s++)
            {
                if (_covered[s] && IsInstanceValid(_surfaces[s]) && _surfaces[s].MaterialOverride is { } material &&
                    (material == _materials[1] || material == _materials[3]))
                    n++;
            }

            return n;
        }
    }

    public override void _Ready()
    {
        _overlay = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/building_frames.gdshader"), RenderPriority = 1 };
        _overlay.SetShaderParameter("corner_share", SelectionRing.BoxCorner);
        _overlay.SetShaderParameter("bin_cells", (float)BinCells);
        Grow(1);
        _binsX = Math.Max(1, (World.Nav.Width + BinCells - 1) / BinCells);
        _binsY = Math.Max(1, (World.Nav.Height + BinCells - 1) / BinCells);
        _binCounts = new int[_binsX * _binsY];
        _binCursor = new int[_binsX * _binsY];
        _binEnds = new int[_binsX * _binsY];
        _bins = new float[_binsX * _binsY * 2];
        _binBytes = new byte[_bins.Length * sizeof(float)];
        _binImage = Image.CreateFromData(_binsX, _binsY, false, Image.Format.Rgf, _binBytes);
        _binTexture = ImageTexture.CreateFromImage(_binImage);
        _overlay.SetShaderParameter(FrameBins, _binTexture);
        GrowList(16);
    }

    /// <summary>Shows a building's frame in a colour (sRGB, with alpha), or changes its colour.</summary>
    public void Show(UnitView view, Color color)
    {
        var i = _views.IndexOf(view);
        if (i >= 0)
        {
            _colors[i] = color;
            return;
        }

        _views.Add(view);
        _colors.Add(color);
    }

    /// <summary>The colour of a view's frame, if it has one (QA).</summary>
    public Color? ColorOf(UnitView view)
    {
        var i = _views.IndexOf(view);
        return i < 0 ? null : _colors[i];
    }

    /// <summary>Hides a building's frame.</summary>
    public void Hide(UnitView view)
    {
        var i = _views.IndexOf(view);
        if (i < 0)
            return;
        _views.RemoveAt(i);
        _colors.RemoveAt(i);
    }

    public override void _Process(double delta)
    {
        var count = 0;
        Vector2 low = new(float.MaxValue, float.MaxValue), high = new(float.MinValue, float.MinValue);
        var scale = UnitOverlayScale.Current;
        // World units per pixel of the 3D render (below full render scale it has fewer lines than the window) and unit of
        // distance from the camera, across the view's line of sight: with a frame's distance and the slant of the ground
        // seen there, how far its least size and glow reach beyond its sides.
        var camera = GetViewport().GetCamera3D();
        var height = GetViewport().GetVisibleRect().Size.Y * GetViewport().Scaling3DScale;
        var perDistance = camera != null && height > 0f ? 2f * MathF.Tan(Mathf.DegToRad(camera.Fov) * 0.5f) / height : 0f;
        for (var i = _views.Count - 1; i >= 0; i--)
        {
            var view = _views[i];
            if (!IsInstanceValid(view) || !view.IsInsideTree() || view.IsQueuedForDeletion())
            {
                _views.RemoveAt(i);
                _colors.RemoveAt(i);
                continue;
            }

            // A hidden view (the other layer shown, or fogged) keeps its entry for when it shows again; a new view (one
            // replaced while selected) stands at the origin until it is presented.
            if (!view.IsVisibleInTree() || !view.Placed)
                continue;
            if (count == _capacity)
                Grow(_capacity / FramesPerRow * 2);
            var (centre, half) = view.FrameBox();
            var transform = view.GlobalTransform;
            var at = transform * new Vector3(centre.X, 0f, centre.Y);
            var axis = new Vector2(transform.Basis.X.X, transform.Basis.X.Z).Normalized();
            var color = _colors[i].SrgbToLinear();
            // Only the glow is stretched by the slant: a pixel on the ground seen at a slant covers 1 / sin(elevation) more
            // of it (a quarter more for the ground's own slopes). The glow of a frame seen at a grazing slant is let fade
            // towards the listing radius (the shader fades every frame out towards it) rather than listed across the whole
            // map. The least size reaches about 14 px to the corners at any slant. In steps of powers of two, so that a
            // zoom does not list the frames again on every frame.
            var margin = 64f;
            if (camera != null)
            {
                var eye = camera.GlobalPosition;
                var distance = Mathf.Max(eye.DistanceTo(at), 0.01f);
                var elevation = Mathf.Max((eye.Y - at.Y) / distance, 0.2f);
                margin = scale * perDistance * distance * (MinPixels * 1.415f + GlowPixels / elevation) * 1.25f;
            }

            var step = 0.25f;
            while (step < margin)
                step *= 2f;
            // The listing radius: the corners' reach plus the margin. The squares list the frame by it, the overlay is put
            // on the meshes it touches, and the shader fades the frame out towards it.
            var reach = Mathf.Max(half.X, half.Y) * 1.415f + step;
            var o = count * Floats;
            _data[o] = at.X;
            _data[o + 1] = at.Z;
            _data[o + 2] = reach;
            _data[o + 3] = at.Y;
            _data[o + 4] = axis.X;
            _data[o + 5] = axis.Y;
            _data[o + 6] = half.X;
            _data[o + 7] = half.Y;
            _data[o + 8] = color.R;
            _data[o + 9] = color.G;
            _data[o + 10] = color.B;
            _data[o + 11] = _colors[i].A;
            low = new Vector2(Mathf.Min(low.X, at.X - reach), Mathf.Min(low.Y, at.Z - reach));
            high = new Vector2(Mathf.Max(high.X, at.X + reach), Mathf.Max(high.Y, at.Z + reach));
            count++;
        }

        var rescanned = FindSurfaces();
        var changed = count != _count || scale != _scale || !_data.AsSpan(0, count * Floats).SequenceEqual(_uploaded.AsSpan(0, count * Floats));
        if (changed)
        {
            if (count > 0)
            {
                _data.AsSpan(0, count * Floats).CopyTo(_uploaded);
                MemoryMarshal.AsBytes(_data.AsSpan()).CopyTo(_bytes);
                _image!.SetData(FramesPerRow * Texels, _capacity / FramesPerRow, false, Image.Format.Rgbaf, _bytes); // Grow made both in _Ready
                _texture!.Update(_image);
                _overlay.SetShaderParameter(FrameBounds, new Vector4(low.X, low.Y, high.X, high.Y));
            }

            if (scale != _scale)
                _overlay.SetShaderParameter(UiScale, scale);
            _count = count;
            _scale = scale;
            Index(count);
        }

        if (changed || rescanned)
            Cover(count);
    }

    /// <summary>
    /// Lists the frames by the squares of the map their listing radius touches (their corners, and the least size on screen
    /// and the glow at their distance from the camera), so that a pixel tests only the frames near it.
    /// </summary>
    private void Index(int count)
    {
        Array.Clear(_binCounts);
        var total = 0;
        for (var pass = 0; pass < 2; pass++)
        {
            for (var f = 0; f < count; f++)
            {
                var o = f * Floats;
                var r = _data[o + 2];
                int x0 = Bin(_data[o] - r, _binsX), x1 = Bin(_data[o] + r, _binsX);
                int y0 = Bin(_data[o + 1] - r, _binsY), y1 = Bin(_data[o + 1] + r, _binsY);
                for (var y = y0; y <= y1; y++)
                {
                    for (var x = x0; x <= x1; x++)
                    {
                        var b = y * _binsX + x;
                        if (pass == 0)
                        {
                            // Past the list's capacity a square gets no more frames; the fill pass visits them in the same order.
                            if (total < MaxListRows * ListWidth)
                            {
                                _binCounts[b]++;
                                total++;
                            }
                        }
                        else if (_binCursor[b] < _binEnds[b])
                        {
                            _list[_binCursor[b]++] = f;
                        }
                    }
                }
            }

            if (pass > 0)
                break;
            if (total > _listRows * ListWidth)
                GrowList(Math.Min(MaxListRows, (total + ListWidth - 1) / ListWidth * 2));
            var start = 0;
            for (var b = 0; b < _binCounts.Length; b++)
            {
                _bins[b * 2] = start;
                _bins[b * 2 + 1] = _binCounts[b];
                _binCursor[b] = start;
                start += _binCounts[b];
                _binEnds[b] = start;
            }
        }

        MemoryMarshal.AsBytes(_bins.AsSpan()).CopyTo(_binBytes);
        _binImage!.SetData(_binsX, _binsY, false, Image.Format.Rgf, _binBytes); // _Ready made both
        _binTexture!.Update(_binImage);
        MemoryMarshal.AsBytes(_list.AsSpan()).CopyTo(_listBytes);
        _listImage!.SetData(ListWidth, _listRows, false, Image.Format.Rf, _listBytes); // GrowList made both in _Ready
        _listTexture!.Update(_listImage);
    }

    private static int Bin(float at, int bins) => Math.Clamp((int)MathF.Floor(at / BinCells), 0, bins - 1);

    /// <summary>Makes room for <paramref name="rows"/> rows of the frame list: a new texture, given to the overlay.</summary>
    private void GrowList(int rows)
    {
        _listRows = rows;
        _list = new float[rows * ListWidth];
        _listBytes = new byte[_list.Length * sizeof(float)];
        _listImage = Image.CreateFromData(ListWidth, rows, false, Image.Format.Rf, _listBytes);
        _listTexture = ImageTexture.CreateFromImage(_listImage);
        _overlay.SetShaderParameter(FrameList, _listTexture);
    }

    /// <summary>Puts the overlay on the surface meshes a frame reaches and takes it off the others.</summary>
    private void Cover(int count)
    {
        for (var s = 0; s < _surfaces.Count; s++)
        {
            var area = _areas[s];
            var reached = false;
            for (var f = 0; f < count && !reached; f++)
            {
                var o = f * Floats;
                reached = area.Grow(_data[o + 2]).HasPoint(new Vector2(_data[o], _data[o + 1]));
            }

            if (reached == _covered[s])
                continue;
            _covered[s] = reached;
            if (IsInstanceValid(_surfaces[s]))
                _surfaces[s].MaterialOverlay = reached ? _overlay : null;
        }
    }

    /// <summary>
    /// The meshes of the map's ground and liquid and of the outskirts' ground and sea, with their areas on the map;
    /// looked for again when the terrain or one of these materials is new (a level built, the water style switched) or
    /// meshes were added or removed. Returns whether it looked again.
    /// </summary>
    private bool FindSurfaces()
    {
        if (_terrain == null || !IsInstanceValid(_terrain))
        {
            _terrain = FindTerrain();
            _terrainChildren = -1;
        }

        if (_terrain == null)
            return false;
        var outskirts = _terrain.GetNodeOrNull<Outskirts>(OutskirtsPath);
        var same = _materials[0] == _terrain.TerrainMaterial && _materials[1] == _terrain.LiquidMaterial && _materials[2] == outskirts?.GroundMaterial &&
                   _materials[3] == outskirts?.SeaMaterial && _terrainChildren == _terrain.GetChildCount() && _outskirtsChildren == (outskirts?.GetChildCount() ?? -1);
        if (same)
            return false;
        _materials[0] = _terrain.TerrainMaterial;
        _materials[1] = _terrain.LiquidMaterial;
        _materials[2] = outskirts?.GroundMaterial;
        _materials[3] = outskirts?.SeaMaterial;
        _terrainChildren = _terrain.GetChildCount();
        _outskirtsChildren = outskirts?.GetChildCount() ?? -1;
        for (var s = 0; s < _surfaces.Count; s++)
        {
            if (_covered[s] && IsInstanceValid(_surfaces[s]))
                _surfaces[s].MaterialOverlay = null;
        }

        _surfaces.Clear();
        _areas.Clear();
        _covered.Clear();
        Collect(_terrain);
        if (outskirts != null)
            Collect(outskirts);
        return true;
    }

    private void Collect(Node parent)
    {
        for (var i = 0; i < parent.GetChildCount(); i++)
        {
            if (parent.GetChild(i) is not GeometryInstance3D { MaterialOverride: ShaderMaterial material } surface || Array.IndexOf(_materials, material) < 0)
                continue;
            var box = surface.GlobalTransform * surface.GetAabb();
            _surfaces.Add(surface);
            _areas.Add(new Rect2(box.Position.X, box.Position.Z, box.Size.X, box.Size.Z));
            _covered.Add(false);
        }
    }

    /// <summary>
    /// Makes room for <paramref name="rows"/> rows of <see cref="FramesPerRow"/> frames: a new data texture, given to the
    /// overlay.
    /// </summary>
    private void Grow(int rows)
    {
        var capacity = rows * FramesPerRow;
        var data = new float[capacity * Floats];
        _data.AsSpan().CopyTo(data);
        _data = data;
        _uploaded = new float[capacity * Floats];
        _bytes = new byte[capacity * Floats * sizeof(float)];
        _capacity = capacity;
        _count = -1; // upload again
        _image = Image.CreateFromData(FramesPerRow * Texels, rows, false, Image.Format.Rgbaf, _bytes);
        _texture = ImageTexture.CreateFromImage(_image);
        _overlay.SetShaderParameter(FrameData, _texture);
    }

    /// <summary>The terrain next to this node's parent (as <see cref="PlacementMarks"/> finds it).</summary>
    private TerrainRenderer? FindTerrain()
    {
        if (GetParent()?.GetParent() is not { } root)
            return null;
        for (var i = 0; i < root.GetChildCount(); i++)
        {
            if (root.GetChild(i) is TerrainRenderer terrain)
                return terrain;
        }

        return null;
    }
}
