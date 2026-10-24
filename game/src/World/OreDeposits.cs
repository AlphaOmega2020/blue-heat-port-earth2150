using Earth2150.Core;
using Earth2150.Menu;
using Earth2150.Simulation;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Ore deposits as the original showed them (option "Rohstoffvorkommen anzeigen" in Optionen › Welt &amp; Wetter, default
/// on like the original's console variable <c>Graph.Resources</c>, applies live; <c>--ore-deposits=on|off</c> for test
/// runs):
/// <list type="bullet">
/// <item>the glint of <c>Textures\resource.tex</c> (read from the install) on every cell with ore, sized by the cell's ore
/// (<see cref="OreGlint"/>), drawn by the terrain shader itself (<c>shaders/ore_glints.gdshaderinc</c>): no nodes or
/// extra draw calls, one texture lookup per terrain pixel. This node keeps the shader's ore map (one byte per cell)
/// up to date;</item>
/// <item>on the minimap, cells with more than <see cref="OreGlint.MinimapThreshold"/> ore in white, as the original's
/// minimap marked them (<see cref="MinimapOverlay"/>, drawn by UI.Minimap).</item>
/// </list>
/// Both show what the local player knows (<see cref="OreMemory"/>: nothing unexplored, the last seen amount out of
/// sight), following the fog of war's own switches for the world and the minimap. The mine placement's catchment reads
/// the same (<see cref="ShownOre"/>). Surface only: the original's ore plane and glints have no underground layer, and
/// the terrain (with its glints) is hidden while the tunnels are shown. Presentation only.
/// </summary>
public partial class OreDeposits : Node
{
    public const string GlintTexturePath = @"Textures\resource.tex";
    /// <summary>The original minimap's ore colour: <c>Interface\Legend.tex</c>, row 6 (the ore scale), last entry.</summary>
    public static readonly Color MinimapColor = Colors.White;

    private static readonly StringName OreMap = "ore_map", OreGlintParam = "ore_glint", OreStrength = "ore_strength";

    private static readonly bool? Forced = OS.GetCmdlineUserArgs()
        .Select(a => a.StartsWith("--ore-deposits=", StringComparison.OrdinalIgnoreCase) ? a[15..] : null)
        .LastOrDefault(a => a != null) is { } value
        ? !(value.Equals("off", StringComparison.OrdinalIgnoreCase) || value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase))
        : null;

    /// <summary>Whether deposits are shown: the option, unless <c>--ore-deposits=on|off</c> decides.</summary>
    public static bool Enabled
    {
        get
        {
            if (Forced is { } forced)
                return forced;
            GameSettings.EnsureLoaded();
            return GameSettings.OreDeposits;
        }
    }

    public SimWorld World { get; init; } = null!;

    private SimulationView? _view;
    private OreMemory _memory = null!;
    private byte[] _shown = [], _mapShown = [], _mapPixels = [];
    private Image? _image, _mapImage;
    private ImageTexture? _texture, _mapTexture;
    private Texture2D? _glint;
    private bool _glintLoaded;
    private TerrainRenderer? _terrain;
    private ShaderMaterial? _material;
    private float _strength, _appliedStrength = -1f;
    private int _tick = -1, _version = -1;
    private (bool Fog, bool MapFog, int Player) _fogKey = (false, false, int.MinValue);

    /// <summary>How strongly the glints are shown now (eased to 0 or 1 when the option changes).</summary>
    public float Strength => _strength;

    /// <summary>Whether the glints are on the terrain now (texture found, terrain material set, not faded out).</summary>
    public bool OnTerrain => _material != null && _glint != null && _appliedStrength > 0f;

    /// <summary>The minimap's ore marks (one pixel per cell), or null while the option is off.</summary>
    public Texture2D? MinimapOverlay => Enabled ? _mapTexture : null;

    /// <summary>Ore the local player is shown on a cell (0: none, unexplored); also while the option is off.</summary>
    public int ShownOre(int x, int y) =>
        (uint)x < (uint)_memory.Width && (uint)y < (uint)_memory.Height ? _shown[y * _memory.Width + x] : 0;

    /// <summary>Cells showing a glint, and their ore (QA).</summary>
    public (int Cells, int Ore) ShownTotals()
    {
        int cells = 0, ore = 0;
        foreach (var i in _memory.Cells)
        {
            if (_shown[i] == 0)
                continue;
            cells++;
            ore += _shown[i];
        }

        return (cells, ore);
    }

    /// <summary>Cells marked on the minimap (QA).</summary>
    public int MinimapCells()
    {
        var count = 0;
        foreach (var i in _memory.Cells)
            count += OreGlint.OnMinimap(_mapShown[i]) ? 1 : 0;
        return count;
    }

    public override void _Ready()
    {
        _view = GetParent() as SimulationView;
        _memory = new OreMemory(World.Resources);
        int width = _memory.Width, height = _memory.Height;
        _shown = new byte[width * height];
        _mapShown = new byte[width * height];
        _mapPixels = new byte[width * height * 4];
        _image = Image.CreateFromData(width, height, false, Image.Format.R8, _shown);
        _texture = ImageTexture.CreateFromImage(_image);
        _mapImage = Image.CreateFromData(width, height, false, Image.Format.Rgba8, _mapPixels);
        _mapTexture = ImageTexture.CreateFromImage(_mapImage);
        _strength = Enabled ? 1f : 0f;
        Refresh();
        ApplyMaterial();
    }

    public override void _Process(double delta)
    {
        var target = Enabled ? 1f : 0f;
        var step = (float)delta * 4f;
        _strength = _strength < target ? MathF.Min(_strength + step, target) : MathF.Max(_strength - step, target);
        Refresh();
        ApplyMaterial();
    }

    /// <summary>
    /// Brings the shown ore up to date when the world ticked, the vision was rebuilt or a fog switch changed: the
    /// remembered ore of the cells in sight, then what the world and the minimap show (re-uploaded only on a change).
    /// Only the cells that had ore are visited (a few thousand at most).
    /// </summary>
    private void Refresh()
    {
        var vision = World.Vision;
        var fog = _view?.Fog;
        var key = (fog != null && FogOfWar.Enabled, fog != null && FogOfWar.MinimapEnabled, fog?.Player ?? -1);
        if (World.Tick == _tick && vision.Version == _version && key == _fogKey)
            return;
        _tick = World.Tick;
        _version = vision.Version;
        _fogKey = key;

        var visible = vision.VisibleMasks;
        var explored = vision.ExploredMasks;
        _memory.Observe(World.Resources, visible, key.Item3);
        if (_memory.Fill(_shown, World.Resources, visible, explored, key.Item3, key.Item1))
        {
            _image!.SetData(_memory.Width, _memory.Height, false, Image.Format.R8, _shown);
            _texture!.Update(_image);
        }

        if (_memory.Fill(_mapShown, World.Resources, visible, explored, key.Item3, key.Item2))
        {
            foreach (var i in _memory.Cells)
            {
                var marked = OreGlint.OnMinimap(_mapShown[i]);
                _mapPixels[i * 4] = (byte)(MinimapColor.R * 255);
                _mapPixels[i * 4 + 1] = (byte)(MinimapColor.G * 255);
                _mapPixels[i * 4 + 2] = (byte)(MinimapColor.B * 255);
                _mapPixels[i * 4 + 3] = marked ? (byte)255 : (byte)0;
            }

            _mapImage!.SetData(_memory.Width, _memory.Height, false, Image.Format.Rgba8, _mapPixels);
            _mapTexture!.Update(_mapImage);
        }
    }

    /// <summary>Gives the terrain's material the ore map and glint (again after the terrain was rebuilt) and the strength.</summary>
    private void ApplyMaterial()
    {
        if (_terrain == null || !IsInstanceValid(_terrain))
            _terrain = GetParent()?.GetParent()?.GetChildren().OfType<TerrainRenderer>().FirstOrDefault();
        var material = _terrain?.TerrainMaterial;
        if (material == null)
            return;
        if (!_glintLoaded && _strength > 0f)
        {
            _glintLoaded = true;
            _glint = GameAssets.Files != null ? GameAssets.GetTexture(GlintTexturePath) : null;
            _material = null;
        }

        if (material != _material)
        {
            _material = material;
            material.SetShaderParameter(OreMap, _texture!);
            material.SetShaderParameter(OreGlintParam, _glint != null ? _glint : default(Variant));
            _appliedStrength = -1f;
        }

        var strength = _glint != null ? _strength : 0f;
        if (strength == _appliedStrength)
            return;
        _appliedStrength = strength;
        material.SetShaderParameter(OreStrength, strength);
    }
}
