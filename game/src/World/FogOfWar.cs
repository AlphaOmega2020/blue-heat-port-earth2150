using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.World;

/// <summary>How fog of war is drawn (option "Nebel des Krieges" in Optionen › Spielablauf).</summary>
public enum FogOfWarStyle
{
    /// <summary>As in the original: unexplored land under a thick, drifting mist that follows the light; explored land clear.</summary>
    Original,
    /// <summary>Darkened: explored land out of sight dimmed, unexplored land dark (the earlier look).</summary>
    Modern,
}

/// <summary>
/// Presents the simulation's vision (<see cref="SimWorld.Vision"/>) for the player whose vision is shown (<see cref="Player"/>) as a full-screen pass over the
/// world, in one of two styles (<see cref="Style"/>):
/// <list type="bullet">
/// <item><see cref="FogOfWarStyle.Original"/> (shaders/fog_of_war_mist.gdshader): unexplored cells lie under a soft,
/// noise-textured mist that drifts slowly, thickens with the distance into the unexplored area, lets hills near the
/// edge rise out of it and fills valleys. Its colour follows the light (the scene's sun or moon and ambient light,
/// mixed with <c>env_daylight</c> colours) and the local weather; underground it is a dark smoke. Explored cells stay clear, with an optional faint shade out of
/// sight (<see cref="OutOfSightShade"/>, default none like the original). Zoomed out it shows more of its own billows
/// and the relief of the land beneath (from the blurred ground heights, not the scene).</item>
/// <item><see cref="FogOfWarStyle.Modern"/> (shaders/fog_of_war.gdshader): a multiply that dims explored cells out of
/// sight and darkens unexplored ones (its tints are lifted at night by the EnvironmentController).</item>
/// </list>
/// Beyond the map edge (the outskirts) both styles continue the edge's state, blurred along the edge, and fade it out
/// over a couple of dozen cells (the mist thins away; the Modern tint eases to a mild dim). Both passes draw before the
/// weather pass (<see cref="PassPriority"/>), so clouds, cloud shadows and haze lie over the fog.
/// The vision grid is uploaded as one texel per cell (R = visible, G = explored, B = distance into the unexplored area,
/// A = blurred ground height) and blended over time (<see cref="BlendSeconds"/>, the mist edge over
/// <see cref="MistSeconds"/>) so sight edges glide instead of popping. The minimap gets an overlay with unexplored cells
/// black in both styles. Which units are shown is decided by <see cref="SimulationView"/> through <see cref="Reveals(Unit)"/>.
/// <para>Fog is on by default for skirmish and missions; <c>--fog=off</c> or <see cref="Enabled"/> (skirmish setup)
/// turn the presentation off. The simulation's rules (targeting needs sight) apply either way.</para>
/// </summary>
public partial class FogOfWar : Node3D
{
    /// <summary>Seconds for a cell to fade between fogged and visible.</summary>
    public const float BlendSeconds = 0.3f;
    /// <summary>Seconds for the mist's depth channel to move by <see cref="DepthCells"/> (the mist recedes like fog lifting).</summary>
    public const float MistSeconds = 1.2f;
    /// <summary>Distance into the unexplored area (cells) that the depth channel can hold.</summary>
    public const float DepthCells = 16f;
    /// <summary>
    /// Render priority of both passes: after the scene's transparent effects, before the weather pass (99), so the
    /// weather's clouds, cloud shadows and haze draw over the fog (it reads no vision, and hidden units are not drawn).
    /// </summary>
    private const int PassPriority = 98;
    /// <summary>Radius (cells) of the box blur that turns the terrain into the mist's reference ground height.</summary>
    private const int GroundBlurRadius = 5;
    /// <summary>Share of the scene's light in the mist colour (the rest is the env_daylight grey-white/night blue).</summary>
    private const float LightMix = 0.7f;

    private static readonly Color MinimapShade = new(0.02f, 0.03f, 0.05f);
    /// <summary>Minimap shade of explored cells out of sight in the Modern style (unexplored cells are black in both).</summary>
    private const float MinimapExploredAlpha = 0.4f;

    private byte[] _target = [];
    private byte[] _display = [];
    private byte[] _shade = [];
    private float[] _distance = [];
    private byte[] _ground = [];
    private Image? _image;
    private ImageTexture? _texture;
    private Image? _minimapImage;
    private ImageTexture? _minimapTexture;
    private int _version = -1;
    private bool _wasEnabled;
    private bool _wasMinimap;
    private FogOfWarStyle _builtStyle;
    private float _builtShade = -1f;
    private bool _primed;
    private bool _depthDirty = true;
    private int _shownLayer;
    private int _shownPlayer;
    private ShaderMaterial? _material;
    private ShaderMaterial? _mistMaterial;
    private MeshInstance3D? _pass;
    private MeshInstance3D? _mistPass;
    private DirectionalLight3D? _sun;
    /// <summary>The light last set on the mist, linear; null while no mist is shown (the QA's daylight checks read it).</summary>
    internal Vector3? MistLight { get; private set; }

    /// <summary>
    /// Whether fog of war is presented: set per game (default on; <c>--fog=off</c> (or 0/false/no) starts with it off)
    /// and turned off by the option <see cref="HiddenByOption"/> outside network games.
    /// </summary>
    public static bool Enabled
    {
        get => _enabled && !(HiddenByOption && !Net.NetGame.Active);
        set => _enabled = value;
    }

    private static bool _enabled = !OS.GetCmdlineUserArgs().Any(a =>
        a.Equals("--fog=off", StringComparison.OrdinalIgnoreCase) || a.Equals("--fog=0", StringComparison.Ordinal) ||
        a.Equals("--fog=false", StringComparison.OrdinalIgnoreCase) || a.Equals("--fog=no", StringComparison.OrdinalIgnoreCase));

    /// <summary>Option "Nebel des Krieges: Aus": shows the whole map and every unit (presentation only; the simulation's sight rules stay).</summary>
    public static bool HiddenByOption { get; set; }

    /// <summary>
    /// Option "Nebel des Krieges: Nur Minikarte": with <see cref="HiddenByOption"/> the game world shows everything, but
    /// the minimap keeps the fog (unexplored black, enemies only in sight, buildings once seen). Ignored in network games
    /// like <see cref="HiddenByOption"/>, where the fog stays on everywhere.
    /// </summary>
    public static bool MinimapKeepsFog { get; set; }

    /// <summary>Whether the minimap shows fog of war: whenever the world does, and with "Nur Minikarte" on its own.</summary>
    public static bool MinimapEnabled =>
        _enabled && (Net.NetGame.Active || !HiddenByOption || MinimapKeepsFog);

    private static FogOfWarStyle _style = FogOfWarStyle.Original;
    private static readonly FogOfWarStyle? ForcedStyle = OS.GetCmdlineUserArgs()
        .Select(a => a.StartsWith("--fog-style=", StringComparison.OrdinalIgnoreCase) ? a[12..] : null)
        .LastOrDefault(a => a != null) is { } forced && Enum.TryParse<FogOfWarStyle>(forced, true, out var parsed) ? parsed : null;

    /// <summary>Presentation style (applies live; set from the options). <c>--fog-style=original|modern</c> overrides it.</summary>
    public static FogOfWarStyle Style
    {
        get => ForcedStyle ?? _style;
        set => _style = value;
    }

    /// <summary>
    /// Original style: how much explored cells out of sight are darkened (0 = not at all, as in the original; 0.15 is a
    /// faint cue). <c>--fog-dim=X</c> sets it for test runs.
    /// </summary>
    public static float OutOfSightShade { get; set; } = OS.GetCmdlineUserArgs()
        .Select(a => a.StartsWith("--fog-dim=", StringComparison.OrdinalIgnoreCase) ? a[10..] : null)
        .LastOrDefault(a => a != null) is { } dim && float.TryParse(dim, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var shade) ? Math.Clamp(shade, 0f, 1f) : 0f;

    public SimWorld World { get; set; } = null!;

    /// <summary>The player whose vision is shown (the one the camera belongs to; a replay can switch it). Switching snaps.</summary>
    public int Player { get; set; }

    /// <summary>The bit of <see cref="Player"/> in a mask of player slots; 0 for one without vision (no player slot).</summary>
    internal int PlayerBit => Simulation.Vision.VisionGrid.IsPlayer(Player) ? 1 << Player : 0;

    /// <summary>
    /// A replay shows the whole map ("Sicht: alles", GameSession.ViewAs) and not what one player knows. Not the same as a fog that is off
    /// (<see cref="Enabled"/>): a game without fog, or with the option off, still keeps the enemies' mines from the player.
    /// </summary>
    public bool WholeMap { get; set; }

    /// <summary>
    /// The player whose own knowledge is shown (mines, hidden vehicles, artefacts, super-weapon missiles, the map barrier, the campaign
    /// transporter), or null while a replay shows everybody's
    /// (<see cref="WholeMap"/>).
    /// </summary>
    public int? Watched => WholeMap ? null : Player;

    /// <summary>Layer whose vision is shown (0 surface, 1 underground; set by <see cref="LayerView"/>). Switching snaps.</summary>
    public int Layer { get; set; }

    /// <summary>
    /// What the fog's pictures show of a cell now, for checks (QaDriver): in sight and explored in the world, explored on the minimap, and
    /// whether the world's picture of it has settled (no blend under way, the mist's depth included).
    /// </summary>
    internal (bool Visible, bool Explored, bool OnMinimap, bool Settled) Shown(int x, int y)
    {
        var i = (y * World.Vision.Width + x) * 4;
        return (_display[i] == 255, _display[i + 1] == 255, i < _shade.Length && _shade[i] != 0, // RebuildTarget: pure black only where unexplored
            _display.AsSpan(i, 4).SequenceEqual(_target.AsSpan(i, 4)));
    }

    /// <summary>Minimap overlay (one pixel per cell: unexplored black, out of sight shaded in the Modern style), or null.</summary>
    public Texture2D? MinimapOverlay => MinimapEnabled ? _minimapTexture : null;

    public override void _Ready()
    {
        int width = World.Vision.Width, height = World.Vision.Height;
        _target = new byte[width * height * 4];
        _display = new byte[width * height * 4];
        _distance = new float[width * height];
        _image = Image.CreateFromData(width, height, false, Image.Format.Rgba8, _display);
        _texture = ImageTexture.CreateFromImage(_image);
        _minimapImage = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
        _minimapTexture = ImageTexture.CreateFromImage(_minimapImage);

        // The water shader needs the vision too (sun glints); the terrain is a sibling of the SimulationView.
        var terrains = GetParent()?.GetParent()?.GetChildren().OfType<TerrainRenderer>().ToList() ?? [];
        foreach (var terrain in terrains)
            terrain.SetFog(_texture!);

        // Both passes draw before the weather pass (priority 99): clouds, their shadows and haze lie over the fog.
        var material = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/fog_of_war.gdshader"), RenderPriority = PassPriority };
        _material = material;
        material.SetShaderParameter(ShaderNames.FogVision, _texture);
        material.SetShaderParameter(ShaderNames.MapCells, new Vector2(width, height));
        _pass = AddPass("FogPass", material);

        var mist = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/fog_of_war_mist.gdshader"), RenderPriority = PassPriority };
        _mistMaterial = mist;
        mist.SetShaderParameter(ShaderNames.FogVision, _texture);
        mist.SetShaderParameter(ShaderNames.MapCells, new Vector2(width, height));
        mist.SetShaderParameter(ShaderNames.DepthCells, DepthCells);
        _mistPass = AddPass("MistPass", mist);

        // The mist's reference ground: the terrain blurred over a few cells (hills rise out of the mist, valleys fill).
        var range = BuildGround(width, height, terrains.FirstOrDefault());
        mist.SetShaderParameter(ShaderNames.HeightRange, range);
        for (var i = 0; i < width * height; i++)
            _target[i * 4 + 3] = _display[i * 4 + 3] = _ground[i];
        UpdatePasses();
    }

    /// <summary>A full-screen pass (the vertex shader covers the screen; the margin only keeps it from being culled).</summary>
    private MeshInstance3D AddPass(string name, ShaderMaterial material)
    {
        var pass = new MeshInstance3D
        {
            Name = name,
            Mesh = new QuadMesh { Size = new Vector2(2, 2) },
            MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            GIMode = GeometryInstance3D.GIModeEnum.Disabled,
            ExtraCullMargin = 16384,
        };
        AddChild(pass);
        return pass;
    }

    /// <summary>Whether the player whose vision is shown (<see cref="Player"/>) currently sees the unit (always true while fog is off).</summary>
    public bool Reveals(Unit unit) => !Enabled || World.IsVisibleTo(Player, unit);

    /// <summary>Whether a map position is currently visible to the player whose vision is shown (effects, projectiles).</summary>
    public bool Reveals(FixVec2 position) => !Enabled || World.IsCellVisible(Player, position.Cell.X, position.Cell.Y);

    /// <summary>Whether a position on a layer is currently visible to the player whose vision is shown.</summary>
    public bool Reveals(FixVec2 position, int layer) => !Enabled || World.IsCellVisible(Player, position.Cell.X, position.Cell.Y, layer);

    /// <summary>Whether the minimap shows the unit live: always without minimap fog, else friendly or in sight.</summary>
    public bool RevealsOnMinimap(Unit unit) => !MinimapEnabled || IsFriendly(unit) || World.IsVisibleTo(Player, unit);

    /// <summary>Whether the unit belongs to the player whose vision is shown or to an ally sharing vision (never hidden).</summary>
    public bool IsFriendly(Unit unit) => World.SharesVision(unit.Owner, Player) || unit.Owner == Player;

    public override void _Process(double delta)
    {
        var vision = World.VisionFor(Layer);
        if (Layer != _shownLayer || Player != _shownPlayer || Enabled != _wasEnabled)
        {
            // Another layer or player, or the fog switched off or on (a replay's view): the vision snaps in like the first one, as the units
            // and buildings shown do, also while the world stands still and no new version of the vision comes.
            _shownLayer = Layer;
            _shownPlayer = Player;
            _wasEnabled = Enabled;
            _version = -1;
            _primed = false;
            _depthDirty = true;
        }

        if (vision.Version != _version || MinimapEnabled != _wasMinimap || Style != _builtStyle || OutOfSightShade != _builtShade)
        {
            _version = vision.Version;
            _wasMinimap = MinimapEnabled;
            _builtStyle = Style;
            _builtShade = OutOfSightShade;
            RebuildTarget(vision);
            UpdatePasses();
        }

        UpdateMistLight();

        // The first real vision snaps in; later changes fade.
        var step = _primed ? Math.Max((int)(255 * delta / BlendSeconds), 1) : 255;
        var mistStep = _primed ? Math.Max((int)(255 * delta / MistSeconds), 1) : 255;
        _primed |= vision.Version > 0;
        if (!Blend(_display, _target, (byte)Math.Min(step, 255), (byte)Math.Min(mistStep, 255)))
            return;
        _image!.SetData(vision.Width, vision.Height, false, Image.Format.Rgba8, _display);
        _texture!.Update(_image);
    }

    /// <summary>Shader parameter names, created once (a string argument is converted to a new StringName on every call; these run every frame).</summary>
    private static class ShaderNames
    {
        public static readonly StringName DepthCells = "depth_cells";
        public static readonly StringName FogVision = "fog_vision";
        public static readonly StringName HeightRange = "height_range";
        public static readonly StringName LightMix = "light_mix";
        public static readonly StringName MapCells = "map_cells";
        public static readonly StringName MistLight = "mist_light";
        public static readonly StringName OutOfSight = "out_of_sight";
        public static readonly StringName Underground = "underground";
    }

    /// <summary>Shows the pass of the current style (none while fog is off) and sets the layer's mist.</summary>
    private void UpdatePasses()
    {
        var on = Enabled && Simulation.Vision.VisionGrid.IsPlayer(Player);
        if (_pass != null)
            _pass.Visible = on && Style == FogOfWarStyle.Modern;
        if (_mistPass != null)
            _mistPass.Visible = on && Style == FogOfWarStyle.Original;
        _mistMaterial?.SetShaderParameter(ShaderNames.Underground, Layer == SimWorld.UndergroundLayer ? 1f : 0f);
        _mistMaterial?.SetShaderParameter(ShaderNames.OutOfSight, OutOfSightShade);
    }

    /// <summary>
    /// Lights the mist like the terrain: the main light (sun by day, moon by night, from the EnvironmentController) on an
    /// upward-facing cloud top plus the ambient light. Without them the shader falls back to <c>env_daylight</c> colours.
    /// </summary>
    private void UpdateMistLight()
    {
        MistLight = null;
        if (_mistMaterial == null || _mistPass?.Visible != true)
            return;
        if (_sun == null || !IsInstanceValid(_sun))
            _sun = Atmosphere.EnvironmentController.Instance?.GetNodeOrNull<DirectionalLight3D>("Sun");
        var environment = GetWorld3D()?.Environment;
        if (_sun == null || environment == null)
        {
            _mistMaterial.SetShaderParameter(ShaderNames.LightMix, 0f);
            return;
        }

        // A directional light shines along its -Z axis, so +Z points at the sun (or moon); Y is its elevation's sine.
        var up = Mathf.Clamp(_sun.GlobalBasis.Z.Normalized().Y, 0f, 1f);
        var direct = _sun.Visible ? _sun.LightColor.SrgbToLinear() * (_sun.LightEnergy * (0.35f + 0.65f * up)) : Colors.Black;
        var light = direct + environment.AmbientLightColor.SrgbToLinear() * (Atmosphere.EnvironmentController.Instance?.AppliedEnergy.Fill ?? environment.AmbientLightEnergy);
        var mistLight = new Vector3(light.R, light.G, light.B);
        MistLight = mistLight;
        _mistMaterial.SetShaderParameter(ShaderNames.MistLight, mistLight);
        // Mostly the scene's light, partly the plain day/night colours, so tinted climates keep a grey-white mist by day.
        _mistMaterial.SetShaderParameter(ShaderNames.LightMix, LightMix);
    }

    /// <summary>
    /// Moves every display value towards its target by at most <paramref name="step"/> (R, G, A) or
    /// <paramref name="mistStep"/> (B, the mist depth), vectorised; same result as min(current + step, target) going up
    /// and max(current - step, target) going down. Returns whether anything changed.
    /// </summary>
    private static bool Blend(byte[] display, byte[] target, byte step, byte mistStep)
    {
        var current = display.AsSpan();
        var goal = (ReadOnlySpan<byte>)target;
        if (current.SequenceEqual(goal))
            return false;
        var i = 0;
        if (System.Numerics.Vector.IsHardwareAccelerated && System.Numerics.Vector<byte>.Count % 4 == 0)
        {
            var width = System.Numerics.Vector<byte>.Count;
            // Texels are RGBA: the step pattern repeats every four bytes, and vectors start on texel boundaries.
            Span<byte> pattern = stackalloc byte[width];
            for (var k = 0; k < width; k++)
                pattern[k] = k % 4 == 2 ? mistStep : step;
            var steps = new System.Numerics.Vector<byte>(pattern);
            for (; i <= current.Length - width; i += width)
            {
                var d = new System.Numerics.Vector<byte>(current[i..]);
                var t = new System.Numerics.Vector<byte>(goal[i..]);
                if (d == t)
                    continue;
                var up = System.Numerics.Vector.GreaterThan(t, d);
                var down = System.Numerics.Vector.LessThan(t, d);
                // Differences wrap where they do not apply; the masks keep only the right one per byte.
                var raise = System.Numerics.Vector.Min(t - d, steps) & up;
                var lower = System.Numerics.Vector.Min(d - t, steps) & down;
                (d + raise - lower).CopyTo(current[i..]);
            }
        }

        for (; i < current.Length; i++)
        {
            int c = current[i], t = goal[i];
            var s = i % 4 == 2 ? mistStep : step;
            if (c != t)
                current[i] = (byte)(c < t ? Math.Min(c + s, t) : Math.Max(c - s, t));
        }

        return true;
    }

    private void RebuildTarget(Simulation.Vision.VisionGrid vision)
    {
        var visible = vision.VisibleMasks;
        var explored = vision.ExploredMasks;
        var bit = 1 << Player;
        var enabled = Enabled && Simulation.Vision.VisionGrid.IsPlayer(Player);
        var mapEnabled = MinimapEnabled && Simulation.Vision.VisionGrid.IsPlayer(Player);
        var modern = Style == FogOfWarStyle.Modern;
        var shade = _shade.Length == visible.Length * 4 ? _shade : _shade = new byte[visible.Length * 4];
        var outOfSight = modern ? MinimapExploredAlpha : OutOfSightShade;
        var exploredChanged = false;
        for (var i = 0; i < visible.Length; i++)
        {
            var seen = !enabled || (visible[i] & bit) != 0;
            var known = !enabled || (explored[i] & bit) != 0;
            _target[i * 4] = seen ? (byte)255 : (byte)0;
            var g = known ? (byte)255 : (byte)0;
            exploredChanged |= _target[i * 4 + 1] != g;
            _target[i * 4 + 1] = g;

            // Minimap: unexplored black (as the original), explored terrain as it is (Modern: dimmed out of sight). It
            // follows its own switch, so "Nur Minikarte" keeps it fogged while the world shows everything.
            var mapSeen = !mapEnabled || (visible[i] & bit) != 0;
            var mapKnown = !mapEnabled || (explored[i] & bit) != 0;
            var black = !mapKnown;
            shade[i * 4] = black ? (byte)0 : (byte)(MinimapShade.R * 255);
            shade[i * 4 + 1] = black ? (byte)0 : (byte)(MinimapShade.G * 255);
            shade[i * 4 + 2] = black ? (byte)0 : (byte)(MinimapShade.B * 255);
            shade[i * 4 + 3] = (byte)(255 * (mapSeen ? 0f : mapKnown ? outOfSight : 1f));
        }

        if (exploredChanged || _depthDirty)
        {
            _depthDirty = false;
            UpdateDepth(vision.Width, vision.Height);
        }

        _minimapImage!.SetData(vision.Width, vision.Height, false, Image.Format.Rgba8, shade);
        _minimapTexture!.Update(_minimapImage);
    }

    /// <summary>
    /// The mist's depth channel: each cell's distance (cells, capped at <see cref="DepthCells"/>) to the nearest explored
    /// cell, by a two-pass chamfer transform over the explored channel (0 inside explored land).
    /// </summary>
    private void UpdateDepth(int width, int height)
    {
        var dist = _distance;
        const float Far = DepthCells + 2f, Diagonal = 1.41421356f;
        for (var i = 0; i < dist.Length; i++)
            dist[i] = _target[i * 4 + 1] != 0 ? 0f : Far;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var d = dist[row + x];
                if (d == 0f)
                    continue;
                if (x > 0)
                    d = Math.Min(d, dist[row + x - 1] + 1f);
                if (y > 0)
                {
                    var up = row - width + x;
                    d = Math.Min(d, dist[up] + 1f);
                    if (x > 0)
                        d = Math.Min(d, dist[up - 1] + Diagonal);
                    if (x < width - 1)
                        d = Math.Min(d, dist[up + 1] + Diagonal);
                }

                dist[row + x] = d;
            }
        }

        for (var y = height - 1; y >= 0; y--)
        {
            var row = y * width;
            for (var x = width - 1; x >= 0; x--)
            {
                var d = dist[row + x];
                if (d == 0f)
                    continue;
                if (x < width - 1)
                    d = Math.Min(d, dist[row + x + 1] + 1f);
                if (y < height - 1)
                {
                    var down = row + width + x;
                    d = Math.Min(d, dist[down] + 1f);
                    if (x > 0)
                        d = Math.Min(d, dist[down - 1] + Diagonal);
                    if (x < width - 1)
                        d = Math.Min(d, dist[down + 1] + Diagonal);
                }

                dist[row + x] = d;
            }
        }

        for (var i = 0; i < dist.Length; i++)
            _target[i * 4 + 2] = (byte)(Math.Min(dist[i], DepthCells) / DepthCells * 255f + 0.5f);
    }

    /// <summary>
    /// Fills <see cref="_ground"/> with the terrain's height per cell, box-blurred twice over
    /// <see cref="GroundBlurRadius"/> cells and normalised; returns (lowest height, range) for the shader.
    /// </summary>
    private Vector2 BuildGround(int width, int height, TerrainRenderer? terrain)
    {
        _ground = new byte[width * height];
        if (terrain == null)
            return new Vector2(0f, 1f);
        var heights = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                heights[y * width + x] = (terrain.VertexHeight(x, y) + terrain.VertexHeight(x + 1, y) +
                    terrain.VertexHeight(x, y + 1) + terrain.VertexHeight(x + 1, y + 1)) * 0.25f;
            }
        }

        var scratch = new float[heights.Length];
        for (var pass = 0; pass < 2; pass++)
        {
            BoxBlur(heights, scratch, width, height, GroundBlurRadius, horizontal: true);
            BoxBlur(scratch, heights, width, height, GroundBlurRadius, horizontal: false);
        }

        float low = heights.Min(), high = heights.Max();
        var range = Math.Max(high - low, 0.01f);
        for (var i = 0; i < heights.Length; i++)
            _ground[i] = (byte)Math.Clamp((heights[i] - low) / range * 255f + 0.5f, 0f, 255f);
        return new Vector2(low, range);
    }

    private static void BoxBlur(float[] source, float[] destination, int width, int height, int radius, bool horizontal)
    {
        int lines = horizontal ? height : width, length = horizontal ? width : height;
        for (var line = 0; line < lines; line++)
        {
            int Index(int k) => horizontal ? line * width + Math.Clamp(k, 0, length - 1) : Math.Clamp(k, 0, length - 1) * width + line;
            var sum = 0f;
            for (var k = -radius; k <= radius; k++)
                sum += source[Index(k)];
            for (var k = 0; k < length; k++)
            {
                destination[horizontal ? line * width + k : k * width + line] = sum / (2 * radius + 1);
                sum += source[Index(k + radius + 1)] - source[Index(k - radius)];
            }
        }
    }
}
