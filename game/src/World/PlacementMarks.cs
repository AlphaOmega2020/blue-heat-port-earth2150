using Earth2150.Core;
using Earth2150.Effects;
using Earth2150.Simulation;
using Godot;

namespace Earth2150.World;

/// <summary>
/// The plan of a building being placed, on the ground as the original drew it (docs/roadmap/interface.md, "Building
/// placement"): one symbol of <c>Textures\Symbolic.tex</c> (read from the install) on each marked cell, drawn by the
/// terrain shader itself like the ore glints (<c>shaders/placement_marks.gdshaderinc</c>), so it follows the ground and is
/// lit like it; over the water the water shaders draw it on the surface, where it would otherwise fade with the depth
/// (port: the original's water was not deep enough to hide it). Two layers: the plan of the building under the cursor (UI.PlacementGhost) over the spots where a shipyard
/// fits (UI.ShipyardSpots). This node keeps the shader's map of marks (one byte per cell) and uploads it only when a
/// mark changed. Surface only. Presentation only.
/// </summary>
public partial class PlacementMarks : Node
{
    public const string SymbolsPath = @"Textures\Symbolic.tex";

    // Frames of Symbolic.tex: the verdict on a site, the pad of an exit, landing or loading cell, the arrows. Earth2150.exe
    // paints marks 6-9 for the site's status 0-3, 10 for a pad and 11-14 for the arrows (0x53CA20); its frame table
    // (0xA30470, filled at 0x53D720) turns them into frames 8-11, 6 and 20-23. Frame 9 is the lightning, 10 the battery.
    public const int BlockedFrame = 8, NoNetworkFrame = 9, NoRoomFrame = 10, OkFrame = 11, PadFrame = 6;
    /// <summary>The arrow pointing north; east, south and west follow.</summary>
    public const int FirstArrowFrame = 20;

    /// <summary>A mark's bit for a cell that keeps the building off the site (tinted red, port).</summary>
    public const byte BlockingBit = 0x80;

    private static readonly StringName PlanMap = "plan_map", PlanSymbols = "plan_symbols", PlanStrength = "plan_strength", MapCells = "map_cells";

    /// <summary>The mark of a symbol frame, with the blocking bit.</summary>
    public static byte Mark(int frame, bool blocking = false) => (byte)((frame + 1) | (blocking ? BlockingBit : 0));

    /// <summary>The verdict symbol on a site's cells: blocked, or the power it would get.</summary>
    public static int VerdictFrame(bool valid, SitePower power) =>
        !valid ? BlockedFrame : power switch { SitePower.NoNetwork => NoNetworkFrame, SitePower.NoRoom => NoRoomFrame, _ => OkFrame };

    public SimWorld World { get; init; } = null!;

    private int _width, _height;
    private byte[] _plan = [], _spots = [], _cells = [];
    private readonly List<int> _planCells = [], _spotCells = [], _changed = [];
    private Image? _image;
    private ImageTexture? _texture;
    private EffectTexture? _symbols;
    private bool _symbolsLoaded;
    private TerrainRenderer? _terrain;
    private ShaderMaterial? _material, _liquid;
    private float _appliedStrength = -1f;

    /// <summary>The mark shown on a cell (0: none): the plan's, else the shipyard spot's (QA).</summary>
    public byte MarkAt(int x, int y) => (uint)x < (uint)_width && (uint)y < (uint)_height ? _cells[y * _width + x] : (byte)0;

    /// <summary>Cells marked by the plan and by the shipyard spots (QA).</summary>
    public (int Plan, int Spots) Counts => (_planCells.Count, _spotCells.Count);

    /// <summary>Whether the marks are on the terrain now (symbols found, terrain material set, something marked).</summary>
    public bool OnTerrain => _material != null && _symbols != null && _appliedStrength > 0f;

    public override void _Ready()
    {
        _width = World.Nav.Width;
        _height = World.Nav.Height;
        _plan = new byte[_width * _height];
        _spots = new byte[_width * _height];
        _cells = new byte[_width * _height];
        _image = Image.CreateFromData(_width, _height, false, Image.Format.R8, _cells);
        _texture = ImageTexture.CreateFromImage(_image);
    }

    /// <summary>Removes the plan's marks (the spots stay).</summary>
    public void ClearPlan() => Clear(_plan, _planCells);

    /// <summary>Marks a cell of the plan (cells off the map are left out).</summary>
    public void SetPlan(int x, int y, byte mark) => Set(_plan, _planCells, x, y, mark);

    /// <summary>Removes every shipyard spot.</summary>
    public void ClearSpots() => Clear(_spots, _spotCells);

    /// <summary>Removes the shipyard spots outside <paramref name="area"/> (cells of the map).</summary>
    public void ClearSpotsOutside(Rect2I area)
    {
        var kept = 0;
        for (var k = 0; k < _spotCells.Count; k++)
        {
            var i = _spotCells[k];
            if (area.HasPoint(new Vector2I(i % _width, i / _width)))
            {
                _spotCells[kept++] = i;
                continue;
            }

            _spots[i] = 0;
            _changed.Add(i);
        }

        _spotCells.RemoveRange(kept, _spotCells.Count - kept);
    }

    /// <summary>Marks a shipyard spot (0: none).</summary>
    public void SetSpot(int x, int y, byte mark)
    {
        if ((uint)x >= (uint)_width || (uint)y >= (uint)_height)
            return;
        var i = y * _width + x;
        if (_spots[i] == mark)
            return;
        if (mark == 0)
            _spotCells.Remove(i);
        else if (_spots[i] == 0)
            _spotCells.Add(i);
        _spots[i] = mark;
        _changed.Add(i);
    }

    private void Clear(byte[] layer, List<int> cells)
    {
        foreach (var i in cells)
        {
            layer[i] = 0;
            _changed.Add(i);
        }

        cells.Clear();
    }

    private void Set(byte[] layer, List<int> cells, int x, int y, byte mark)
    {
        if ((uint)x >= (uint)_width || (uint)y >= (uint)_height || mark == 0)
            return;
        var i = y * _width + x;
        if (layer[i] == mark)
            return;
        if (layer[i] == 0)
            cells.Add(i);
        layer[i] = mark;
        _changed.Add(i);
    }

    public override void _Process(double delta)
    {
        if (_changed.Count > 0)
        {
            var changed = false;
            foreach (var i in _changed)
            {
                var mark = _plan[i] != 0 ? _plan[i] : _spots[i];
                changed |= _cells[i] != mark;
                _cells[i] = mark;
            }

            _changed.Clear();
            if (changed)
            {
                _image!.SetData(_width, _height, false, Image.Format.R8, _cells); // _Ready made both (_changed is empty before it)
                _texture!.Update(_image);
            }
        }

        ApplyMaterial();
    }

    /// <summary>
    /// Gives the terrain's and the water's materials the map and the symbols (again after the terrain was rebuilt or the
    /// water style changed), on while anything is marked. On the water the marks lie on the surface: below it they would
    /// fade with the depth (a shipyard's exit pad, its arrow, the spots on the coast).
    /// </summary>
    private void ApplyMaterial()
    {
        var strength = _planCells.Count + _spotCells.Count > 0 ? 1f : 0f;
        if (strength == 0f && _appliedStrength <= 0f)
            return;
        if (_terrain == null || !IsInstanceValid(_terrain))
            _terrain = FindTerrain();
        var material = _terrain?.TerrainMaterial;
        if (material == null)
            return;
        var liquid = _terrain!.LiquidMaterial; // TerrainMaterial is set: the terrain is there
        if (!_symbolsLoaded && strength > 0f)
        {
            _symbolsLoaded = true;
            _symbols = GameAssets.Files != null ? EffectTextures.Get(SymbolsPath) : null;
            if (_symbols == null || _symbols.FrameCount <= FirstArrowFrame + 3)
            {
                GD.PushWarning($"{SymbolsPath} not found or too short: no building plan on the ground.");
                _symbols = null;
            }

            _material = null;
            _liquid = null;
        }

        if (material != _material)
        {
            _material = material;
            Bind(material);
            _appliedStrength = -1f;
        }

        if (liquid != _liquid)
        {
            // Lava's shader has no plan; the parameters it does not know are kept unused.
            _liquid = liquid;
            if (liquid != null)
            {
                Bind(liquid);
                liquid.SetShaderParameter(MapCells, new Vector2(_width, _height)); // the terrain's own is set with it
            }
            _appliedStrength = -1f;
        }

        strength = _symbols != null ? strength : 0f;
        if (strength == _appliedStrength)
            return;
        _appliedStrength = strength;
        material.SetShaderParameter(PlanStrength, strength);
        _liquid?.SetShaderParameter(PlanStrength, strength);
    }

    /// <summary>The plan's map and symbols on a material.</summary>
    private void Bind(ShaderMaterial material)
    {
        material.SetShaderParameter(PlanMap, _texture!); // made in _Ready
        material.SetShaderParameter(PlanSymbols, _symbols != null ? _symbols.Array : default(Variant));
    }

    /// <summary>The terrain next to this node's parent, looked for without allocating (asked every frame until it is there).</summary>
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
