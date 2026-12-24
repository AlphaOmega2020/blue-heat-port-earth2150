using Earth2150.Menu;
using Earth2150.Simulation;
using Godot;

namespace Earth2150.World;

/// <summary>
/// The light map barrier (option "Kartengrenze anzeigen" in Optionen › Grafik, default on, applies live;
/// <c>--map-boundary=on|off</c> for test runs). Only with the <see cref="Outskirts"/>, whose child it is: without them
/// the black void marks the edge and nothing changes. The line stands where vehicles stop: on the inner edge of the map's closed border
/// (the vertices M + 1 to W - M - 1 of a level with margin M and W vertices, Simulation.Navigation.TerrainBake.InBorder), as a faint, soft, cool white-cyan
/// survey line on the ground, the water and lava (<c>shaders/map_boundary.gdshaderinc</c>, drawn by the surfaces'
/// own shaders, so the fog of war and weather passes cover it like the ground), stronger close to the camera and a
/// barely visible thread at whole-map zoom, brightening where the units of the player watched (everybody's with the whole map shown) are within
/// <see cref="UnitReach"/> cells of it, on either side (aircraft and ships get past it); the land and sea beyond the map's own edge are a little greyer and darker over about
/// <see cref="CueWidth"/> cells (a soft gradient). Presentation only; switched off in the menu background.
/// <para>The shaders get one texel per vertex of the line's loop (clockwise from its top-left corner): R = how close
/// the units of the player watched are (eased in and out over time, snapping when the player watched changes), G = the
/// edge's water level (the ground's line fades out below it and the water's surface draws it instead).</para>
/// </summary>
public partial class MapBoundary : Node
{
    /// <summary>Cells from the edge within which the units of the player watched brighten the line.</summary>
    public const float UnitReach = 8f;
    /// <summary>Desaturation and darkening beyond the edge, reached this many cells out, while the barrier is shown.</summary>
    public const float Desaturate = 0.3f, Darken = 0.14f, CueWidth = 16f;
    /// <summary>The outskirts' own border cue without the barrier (the terrain shader's defaults).</summary>
    private const float PlainDesaturate = 0.2f, PlainDarken = 0.1f, PlainCueWidth = 24f;
    /// <summary>Marker for a dry edge vertex in the profile's water level channel.</summary>
    private const float Dry = -1000f;
    /// <summary>Marker for "no player watched yet" (-1 stands for everybody).</summary>
    private const int NotYet = -2;

    private static readonly bool? Forced = OS.GetCmdlineUserArgs()
        .Select(a => a.StartsWith("--map-boundary=", StringComparison.OrdinalIgnoreCase) ? a[15..] : null)
        .LastOrDefault(a => a != null) is { } value
        ? !(value.Equals("off", StringComparison.OrdinalIgnoreCase) || value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase))
        : null;

    /// <summary>Whether the barrier is shown: the option, unless <c>--map-boundary=on|off</c> decides.</summary>
    public static bool Enabled
    {
        get
        {
            if (Forced is { } forced)
                return forced;
            GameSettings.EnsureLoaded();
            return GameSettings.MapBoundary;
        }
    }

    private TerrainRenderer _terrain = null!;
    private Outskirts _outskirts = null!;
    /// <summary>The map's size in cells, for the shading beyond it.</summary>
    private int _width, _height;
    /// <summary>The line's rectangle in cells: its corner (the same on both axes) and its size.</summary>
    private int _origin, _lineWidth, _lineHeight, _perimeter;
    /// <summary>Unit closeness per edge vertex: wanted this frame, and shown (eased towards it).</summary>
    private float[] _wanted = [], _shown = [];
    /// <summary>The profile texture's data: R = unit closeness, G = water level, per edge vertex.</summary>
    private float[] _data = [];
    private byte[] _bytes = [];
    private Image? _image;
    private ImageTexture? _profile;
    private float _strength;
    private float _applied = -1f;
    private readonly ShaderMaterial?[] _materials = new ShaderMaterial?[4];
    private SimulationView? _view;
    private bool _inMenu;
    /// <summary>The player (-1: everybody) whose units <see cref="_wanted"/> was last built from; <see cref="NotYet"/> before the first.</summary>
    private int _shownFor = NotYet;

    /// <summary>The barrier of a level's outskirts (added as their child); <paramref name="margin"/>: the level's (LndFile.Margin).</summary>
    public static MapBoundary Create(TerrainRenderer terrain, Outskirts outskirts, OutskirtField field, int margin)
    {
        var node = new MapBoundary { Name = "MapBoundary", _terrain = terrain, _outskirts = outskirts };
        node._width = field.Width;
        node._height = field.Height;
        // The first open cells begin at vertex M + 1, the last end at W - M - 1; a map too small for that keeps the line on its edge.
        var inset = margin >= 0 && 2 * margin + 1 < Math.Min(field.Width, field.Height) ? margin + 1 : 0;
        node._origin = inset;
        node._lineWidth = field.Width - (inset > 0 ? 2 * inset - 1 : 0);
        node._lineHeight = field.Height - (inset > 0 ? 2 * inset - 1 : 0);
        var p = node._perimeter = 2 * (node._lineWidth + node._lineHeight);
        node._wanted = new float[p];
        node._shown = new float[p];
        node._data = new float[p * 2];
        node._bytes = new byte[p * 2 * sizeof(float)];
        for (var i = 0; i < p; i++)
        {
            var (x, y) = node.LineVertex(i);
            node._data[i * 2 + 1] = field.WaterSurface(x, y) ?? Dry;
        }

        Buffer.BlockCopy(node._data, 0, node._bytes, 0, node._bytes.Length);
        node._image = Image.CreateFromData(p, 1, false, Image.Format.Rgf, node._bytes);
        node._profile = ImageTexture.CreateFromImage(node._image);
        return node;
    }

    /// <summary>Vertex <paramref name="i"/> of the line's loop: along its north side, then the east, south and west ones.</summary>
    private (int X, int Y) LineVertex(int i)
    {
        int w = _lineWidth, h = _lineHeight;
        var (x, y) = i < w ? (i, 0) : i < w + h ? (w, i - w) : i < 2 * w + h ? (2 * w + h - i, h) : (0, 2 * (w + h) - i);
        return (_origin + x, _origin + y);
    }

    public override void _Ready()
    {
        // The menu's fly-over shows the outskirts as scenery, without a playable area to mark.
        for (var node = GetParent(); node != null; node = node.GetParent())
            _inMenu |= node is MenuBackground;
        // A level starts with the barrier as the option says; later changes of the option fade it in or out.
        _strength = Enabled && !_inMenu ? 1f : 0f;
    }

    public override void _Process(double delta)
    {
        var dt = (float)delta;
        var target = Enabled && !_inMenu ? 1f : 0f;
        _strength = _strength < target ? MathF.Min(_strength + dt * 4f, target) : MathF.Max(_strength - dt * 4f, target);
        if (_strength > 0f)
            UpdateUnits(dt);
        ApplyMaterials();
    }

    /// <summary>
    /// Marks the edge near the units (surface units, no buildings) of the player watched (<see cref="FogOfWar.Watched"/>: the
    /// local player, in a replay the one chosen, with its whole map everybody's) within <see cref="UnitReach"/> cells of it, on either side:
    /// closer means brighter, spread along the edge over a few cells, eased in quickly and out slowly.
    /// </summary>
    private void UpdateUnits(float dt)
    {
        Array.Clear(_wanted);
        var switched = false;
        if (_view != null && !IsInstanceValid(_view))
            _view = null;
        _view ??= _terrain.GetParent()?.GetNodeOrNull<SimulationView>("Simulation");
        if (_view?.Fog is { } fog)
        {
            var watched = fog.Watched; // null: everybody's units
            // Another player watched (a replay's view): the barrier snaps to theirs, as the fog does, with nothing of the previous view left, also
            // while the world stands still. The first one is no switch: a level starts with the barrier easing in.
            var key = watched ?? -1;
            switched = _shownFor != NotYet && _shownFor != key;
            _shownFor = key;
            float w = _lineWidth, h = _lineHeight;
            foreach (var view in _view.Views)
            {
                var unit = view.Unit;
                if ((watched is { } player && unit.Owner != player) || !unit.IsAlive || unit.IsStructure || unit.Layer != SimWorld.SurfaceLayer || !view.IsInsideTree())
                    continue;
                // The unit's own place, not its node's: a node is presented only after this check, and in a world that was hidden it stands
                // where it was when the world was hidden. So a model drawn away from its unit (the original transporter in flight) does not
                // move the mark: it stays at the unit's place.
                float x = unit.Position.X.ToFloat() - _origin, z = unit.Position.Y.ToFloat() - _origin;
                // A side counts for the units abreast of it; past a corner the unit marks the corner.
                float alongX = Math.Clamp(x, 0f, w), alongZ = Math.Clamp(z, 0f, h);
                float besideX = Math.Abs(x - alongX), besideZ = Math.Abs(z - alongZ);
                Mark(MathF.Abs(z) + besideX, alongX);
                Mark(MathF.Abs(w - x) + besideZ, w + alongZ);
                Mark(MathF.Abs(h - z) + besideX, 2 * w + h - alongX);
                Mark(MathF.Abs(x) + besideZ, 2 * (w + h) - alongZ);
            }
        }

        var changed = false;
        for (var i = 0; i < _perimeter; i++)
        {
            var shown = _shown[i];
            var wanted = _wanted[i];
            if (shown == wanted)
                continue;
            if (switched)
                shown = wanted;
            else
                shown = shown < wanted ? MathF.Min(shown + dt * 2.5f, wanted) : MathF.Max(shown - dt * 0.8f, wanted);
            changed |= MathF.Abs(shown - _data[i * 2]) > 1f / 256f || shown == wanted;
            _shown[i] = shown;
        }

        if (!changed)
            return;
        for (var i = 0; i < _perimeter; i++)
            _data[i * 2] = _shown[i];
        Buffer.BlockCopy(_data, 0, _bytes, 0, _bytes.Length);
        _image!.SetData(_perimeter, 1, false, Image.Format.Rgf, _bytes);
        _profile!.Update(_image);
    }

    /// <summary>How close the nearest marked unit is on the line's north side at a column of the map, as drawn (0 out of reach, 1 at the line; for QaDriver's checks).</summary>
    internal float ClosenessAtTop(int x) => _shown[Math.Clamp(x - _origin, 0, _lineWidth)];

    /// <summary>The first row of cells inside the line (for QaDriver's checks).</summary>
    internal int FirstRow => _origin;

    /// <summary>A unit <paramref name="distance"/> cells from a side, at loop position <paramref name="u"/>.</summary>
    private void Mark(float distance, float u)
    {
        if (distance >= UnitReach)
            return;
        var t = Math.Clamp((distance - 1.5f) / (UnitReach - 1.5f), 0f, 1f);
        var closeness = 1f - t * t * (3f - 2f * t);
        var center = (int)MathF.Round(u);
        for (var k = -10; k <= 10; k++)
        {
            var offset = (center + k - u) / 4f;
            var value = closeness * MathF.Exp(-offset * offset);
            var i = ((center + k) % _perimeter + _perimeter) % _perimeter;
            _wanted[i] = MathF.Max(_wanted[i], value);
        }
    }

    /// <summary>
    /// Gives the map's terrain and water, the outskirts' ground and sea the barrier's parameters whenever its strength
    /// changes or a material is new (the "Neues Wasser" option swaps the water materials live).
    /// </summary>
    private void ApplyMaterials()
    {
        var current = (_terrain.TerrainMaterial, _outskirts.GroundMaterial, _terrain.LiquidMaterial, _outskirts.SeaMaterial);
        var same = _materials[0] == current.Item1 && _materials[1] == current.Item2 && _materials[2] == current.Item3 && _materials[3] == current.Item4;
        if (same && _applied == _strength)
            return;
        _materials[0] = current.Item1;
        _materials[1] = current.Item2;
        _materials[2] = current.Item3;
        _materials[3] = current.Item4;
        _applied = _strength;
        var s = _strength;
        var size = new Vector2(_width, _height);
        var line = new Vector4(_origin, _origin, _lineWidth, _lineHeight);
        for (var k = 0; k < _materials.Length; k++)
        {
            if (_materials[k] is not { } material)
                continue;
            material.SetShaderParameter("boundary_strength", s);
            material.SetShaderParameter("boundary_map", size);
            material.SetShaderParameter("boundary_rect", line);
            material.SetShaderParameter("boundary_profile", _profile!);
            if (k == 1)
            {
                // The outskirts' ground: its own border cue, a little stronger and narrower with the barrier.
                material.SetShaderParameter("outskirt_desaturate", Mathf.Lerp(PlainDesaturate, Desaturate, s));
                material.SetShaderParameter("outskirt_darken", Mathf.Lerp(PlainDarken, Darken, s));
                material.SetShaderParameter("outskirt_cue_width", Mathf.Lerp(PlainCueWidth, CueWidth, s));
            }
            else if (k >= 2)
            {
                material.SetShaderParameter("boundary_desaturate", Desaturate * s);
                material.SetShaderParameter("boundary_darken", Darken * s);
                material.SetShaderParameter("boundary_cue_width", CueWidth);
            }
        }
    }
}
