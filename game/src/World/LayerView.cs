using Earth2150.Camera;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Switches the game view between the surface and the underground layer: the U key, the tunnel button on the minimap,
/// <c>--underground</c> (start underground) and mission cameras (LookAt with tunnel = 1). Underground, the terrain,
/// water, scenery and surface units are hidden and the tunnels (<see cref="TunnelRenderer"/>), underground scenery and
/// units are shown; the camera keeps its spot and follows the tunnel floor, the fog of war shows the underground
/// vision, the minimap the tunnel map, and selection and orders apply to the active layer. The switch dips the screen
/// to black briefly. Underground geometry and units sit on <see cref="UndergroundRenderLayer"/>, which the sun does not
/// light; the camera gets its own dark <see cref="Godot.Environment"/> while underground.
/// <para>Other presenters hook in through <see cref="UndergroundChanged"/> (e.g. weather and sky are pointless
/// underground) and <see cref="IsUnderground"/>.</para>
/// </summary>
public partial class LayerView : Node
{
    /// <summary>Render layer (bit) of everything underground; lights that must not reach the tunnels leave it out of their cull mask.</summary>
    public const uint UndergroundRenderLayer = 1u << 19;

    private const uint SurfaceRenderLayer = 1u;
    private const float DipOutSeconds = 0.12f;
    private const float DipInSeconds = 0.22f;
    /// <summary>How deep a unit sinks into a surface entrance, and how high it rides up an underground shaft (lift rides).</summary>
    private const float LiftSink = 1.3f, LiftRise = 1.6f;

    private ColorRect _dip = null!;
    private Button? _button;
    private Godot.Environment? _environment;
    private bool _target;
    private bool _pinned;
    private Image? _overview;
    private ImageTexture? _overviewTexture;
    private bool _overviewDirty;
    private float _dipTime = -1f;

    /// <summary>The running game's layer switch (null without an underground, e.g. sandbox or menu background).</summary>
    public static LayerView? Active { get; private set; }

    /// <summary>Raised when the view switches (true = underground), at the darkest moment of the dip.</summary>
    public static event Action<bool>? UndergroundChanged;

    /// <summary>Whether the underground layer is shown.</summary>
    public static bool IsUnderground => Active?.Underground == true;

    /// <summary>Simulation layer of the current view (orders given there target it).</summary>
    public static int ActiveLayer => IsUnderground ? SimWorld.UndergroundLayer : SimWorld.SurfaceLayer;

    /// <summary>Whether something on a simulation layer belongs to the current view.</summary>
    public static bool Shows(int layer) => layer == ActiveLayer;

    public TerrainRenderer Terrain { get; set; } = null!;
    public TunnelRenderer Tunnels { get; set; } = null!;
    public SimulationView View { get; set; } = null!;
    public RtsCamera Camera { get; set; } = null!;
    /// <summary>Surface scenery (hidden underground) and underground scenery (shown only there).</summary>
    public Node3D? SurfaceObjects { get; set; }
    public Node3D? UndergroundObjects { get; set; }
    /// <summary>Minimap that gets the tunnel overview and the layer button.</summary>
    public Minimap? Minimap { get; set; }

    /// <summary>Whether the underground is shown (switches at the middle of the dip).</summary>
    public bool Underground { get; private set; }

    /// <summary>
    /// Builds the tunnels and the layer switch for a level: a <see cref="TunnelRenderer"/> and the <see cref="LayerView"/>,
    /// which goes first among <paramref name="host"/>'s children so HUD hotkeys (the build tray uses U too) see key
    /// presses before it. With a <paramref name="selection"/>, the tunnel digging orders (<see cref="TunnelOrders"/>) are
    /// added last, so their clicks come before the selection's.
    /// </summary>
    /// <param name="standby">A second world's view (the campaign's home base, see Campaigns.CampaignWorlds): it does not
    /// become <see cref="Active"/> when it enters the tree and leaves the camera alone until <see cref="Activate"/>.</param>
    public static LayerView Attach(Node host, TunnelMap map, TerrainRenderer terrain, Node3D? surfaceObjects, Node3D? undergroundObjects,
        SimulationView view, RtsCamera camera, Minimap? minimap, SelectionController? selection = null, int player = 0, bool standby = false)
    {
        var tunnels = new TunnelRenderer { Name = "Tunnels", Visible = false };
        host.AddChild(tunnels);
        tunnels.Build(map);
        var layers = new LayerView
        {
            Name = "LayerView", Terrain = terrain, Tunnels = tunnels, View = view, Camera = camera, Minimap = minimap,
            SurfaceObjects = surfaceObjects, UndergroundObjects = undergroundObjects, Standby = standby,
        };
        host.AddChild(layers);
        host.MoveChild(layers, 0);
        if (selection != null)
            host.AddChild(new TunnelOrders { Name = "TunnelOrders", Layers = layers, Selection = selection, Minimap = minimap, Player = player });
        return layers;
    }

    /// <summary>
    /// A mission camera asks for a layer (LookAt's tunnel argument). Ignored when the view was pinned with
    /// <c>--underground</c> (screenshots of the tunnels).
    /// </summary>
    public void RequestLayer(int layer)
    {
        if (!_pinned)
            SetUnderground(layer == SimWorld.UndergroundLayer);
    }

    /// <summary>A second world's view: not <see cref="Active"/> until <see cref="Activate"/> (see <see cref="Attach"/>).</summary>
    public bool Standby { get; init; }

    /// <summary>The camera's ground for this view: the tunnel floor while underground, else the terrain or water surface.</summary>
    public Func<float, float, float> HeightSampler => (x, z) => Underground ? TunnelRenderer.Floor : Terrain.SampleSurface(x, z);

    /// <summary>Makes this the running game's layer switch (the world it belongs to is shown now).</summary>
    public void Activate()
    {
        Active = this;
        Camera.HeightSampler = HeightSampler;
        Camera.Camera.Environment = Underground ? UndergroundEnvironment() : null;
    }

    public override void _EnterTree()
    {
        if (!Standby)
            Active = this;
    }

    public override void _ExitTree()
    {
        if (Active == this)
            Active = null;
        if (View != null)
            View.TickEvents -= OnTickEvents;
    }

    public override void _Ready()
    {
        // The camera keeps its spot but follows the floor of the layer shown.
        if (Active == this)
            Camera.HeightSampler = HeightSampler;

        var overlay = new CanvasLayer { Name = "LayerDip", Layer = 1 };
        AddChild(overlay);
        _dip = new ColorRect { Color = new Color(0, 0, 0, 0), MouseFilter = Control.MouseFilterEnum.Ignore };
        _dip.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        overlay.AddChild(_dip);

        // The sun (and lightning) light the surface only; the tunnels have their own lights.
        foreach (var light in Atmosphere.EnvironmentController.Instance?.FindChildren("*", nameof(DirectionalLight3D), true, false).OfType<DirectionalLight3D>() ?? [])
            light.LightCullMask &= ~UndergroundRenderLayer;
        if (UndergroundObjects != null)
            SetRenderLayer(UndergroundObjects, underground: true);
        foreach (var view in View.Views)
            SetRenderLayer(view, view.Unit.Layer == SimWorld.UndergroundLayer);
        View.TickEvents += OnTickEvents;

        if (Minimap != null && Tunnels.Map is { } map)
        {
            _overview = Overview(map);
            _overviewTexture = ImageTexture.CreateFromImage(_overview);
            Minimap.UndergroundTexture = _overviewTexture;
            _button = CreateButton();
            Minimap.AddChild(_button);
        }

        _pinned = !Standby && OS.GetCmdlineUserArgs().Contains("--underground");
        Apply(_pinned);
        _target = Underground;
    }

    /// <summary>Switches to the other layer (with the dip).</summary>
    public void Toggle() => SetUnderground(!_target);

    /// <summary>Shows the underground (true) or the surface; <paramref name="instant"/> skips the dip.</summary>
    public void SetUnderground(bool underground, bool instant = false)
    {
        _target = underground;
        if (instant)
        {
            _dipTime = -1f;
            _dip.Color = new Color(0, 0, 0, 0);
            if (Underground != underground)
                Apply(underground);
            return;
        }

        if (_dipTime < 0)
        {
            if (underground != Underground)
                _dipTime = 0f;
        }
        else if (_dipTime > DipOutSeconds)
        {
            // Fading back in: darken again from the current darkness.
            _dipTime = DipOutSeconds * (1f - (_dipTime - DipOutSeconds) / DipInSeconds);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput || @event is not InputEventKey { Pressed: true, Echo: false } key || !InputBindings.Is(KeyActions.ToggleLayer, key))
            return;
        Toggle();
        GetViewport().SetInputAsHandled();
    }

    public override void _Process(double delta)
    {
        if (_overviewDirty && _overview != null)
        {
            _overviewDirty = false;
            _overviewTexture?.Update(_overview);
        }

        if (_dipTime < 0)
            return;
        _dipTime += (float)delta;
        float darkness;
        if (_dipTime < DipOutSeconds)
        {
            darkness = _dipTime / DipOutSeconds;
        }
        else
        {
            if (Underground != _target)
                Apply(_target);
            darkness = 1f - (_dipTime - DipOutSeconds) / DipInSeconds;
        }

        darkness = Mathf.Clamp(darkness, 0f, 1f);
        _dip.Color = new Color(0, 0, 0, Mathf.SmoothStep(0f, 1f, darkness));
        if (_dipTime >= DipOutSeconds + DipInSeconds)
            _dipTime = -1f;
    }

    /// <summary>Intersection of a ray with the ground of the layer shown (terrain or tunnel floor), or null.</summary>
    public Vector3? PickGround(Vector3 origin, Vector3 direction) =>
        Underground ? Tunnels.RayIntersect(origin, direction) : Terrain.RayIntersect(origin, direction);

    /// <summary>
    /// Vertical offset of a unit riding an entrance's lift: it sinks into a surface entrance or rises up an underground
    /// shaft, and comes out of the other end on the new layer.
    /// </summary>
    public static float LiftOffset(Unit unit, float alpha)
    {
        if (unit.LiftTicks <= 0)
            return 0f;
        var half = SimWorld.LiftDuration / 2f;
        var ticks = Mathf.Max(unit.LiftTicks - alpha, 0f);
        var down = unit.LiftTarget == SimWorld.UndergroundLayer;
        if (unit.Layer != unit.LiftTarget)
        {
            var leaving = Mathf.SmoothStep(0f, 1f, Mathf.Clamp((SimWorld.LiftDuration - ticks) / half, 0f, 1f));
            return (down ? -LiftSink : LiftRise) * leaving;
        }

        var arriving = Mathf.SmoothStep(0f, 1f, Mathf.Clamp(ticks / half, 0f, 1f));
        return (down ? LiftRise : -LiftSink) * arriving;
    }

    /// <summary>Puts every visual of a node tree on the underground or the surface render layer (sun lighting).</summary>
    public static void SetRenderLayer(Node root, bool underground)
    {
        if (root is VisualInstance3D visual)
            visual.Layers = underground ? (visual.Layers & ~SurfaceRenderLayer) | UndergroundRenderLayer : (visual.Layers & ~UndergroundRenderLayer) | SurfaceRenderLayer;
        foreach (var child in root.GetChildren())
            SetRenderLayer(child, underground);
    }

    private void Apply(bool underground)
    {
        Underground = underground;
        Terrain.Visible = !underground;
        Tunnels.Visible = underground;
        if (SurfaceObjects != null)
            SurfaceObjects.Visible = !underground;
        if (UndergroundObjects != null)
            UndergroundObjects.Visible = underground;
        if (View.Fog != null)
            View.Fog.Layer = underground ? SimWorld.UndergroundLayer : SimWorld.SurfaceLayer;
        if (_button != null)
            _button.ButtonPressed = underground;
        if (Active != this)
            return; // a world not shown: the camera and the other presenters belong to the world shown
        Camera.Camera.Environment = underground ? UndergroundEnvironment() : null;
        UndergroundChanged?.Invoke(underground);
    }

    private void OnTickEvents(IReadOnlyList<SimEvent> events)
    {
        foreach (var e in events)
        {
            if (e is UnitLayerChanged changed && View.ViewOf(changed.UnitId) is { } view)
                SetRenderLayer(view, changed.Layer == SimWorld.UndergroundLayer);
            else if (e is TunnelDug dug && Tunnels.Map is { } map && map.Set(dug.X, dug.Y, (byte)dug.TunnelId))
            {
                // A builder opened a cell: new walls around it, and the minimap's tunnel map.
                Tunnels.RefreshCell(dug.X, dug.Y);
                if (_overview != null)
                {
                    for (var dy = -1; dy <= 1; dy++)
                    {
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            if (map.InBounds(dug.X + dx, dug.Y + dy))
                                _overview.SetPixel(dug.X + dx, dug.Y + dy, OverviewColor(map, dug.X + dx, dug.Y + dy));
                        }
                    }

                    _overviewDirty = true;
                }
            }
        }
    }

    /// <summary>Dark background, cool ambient light, SSAO as chosen in the options, glow for the lamps.</summary>
    private Godot.Environment UndergroundEnvironment()
    {
        _environment ??= new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.01f, 0.01f, 0.012f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.68f, 0.66f, 0.64f),
            AmbientLightEnergy = 0.85f,
            TonemapMode = Godot.Environment.ToneMapper.Aces,
            TonemapExposure = 1.2f,
            SsaoRadius = 0.9f,
            SsaoIntensity = 1.8f,
            GlowEnabled = true,
            GlowIntensity = 0.55f,
            GlowBloom = 0.04f,
        };
        _environment.SsaoEnabled = GetViewport().FindWorld3D()?.Environment?.SsaoEnabled ?? true;
        return _environment;
    }

    private static string LayerTooltip() => Menu.MenuText.T("translateShortcutToggleTunnels", "Zur Tunnelansicht") +
                                             (InputBindings.Label(KeyActions.ToggleLayer) is { Length: > 0 } key ? $" ({key})" : "");

    private Button CreateButton()
    {
        var button = new Button
        {
            Name = "LayerButton",
            ToggleMode = true,
            FocusMode = Control.FocusModeEnum.None,
            Text = Menu.MenuText.T("translateInterfaceBarTunnels", "Tunnel"),
            TooltipText = LayerTooltip(),
            Position = HudStyle.Px(8, 8),
        };
        button.MouseEntered += () => button.TooltipText = LayerTooltip(); // follows rebinding
        button.AddThemeFontSizeOverride("font_size", HudStyle.Px(13));
        button.AddThemeFontOverride("font", HudStyle.Medium);
        var normal = HudStyle.Box(new Color(0.06f, 0.07f, 0.08f, 0.88f), new Color(0.35f, 0.42f, 0.46f, 0.8f), 1, 3, 4);
        normal.ContentMarginLeft = normal.ContentMarginRight = HudStyle.Pxf(8);
        var hover = (StyleBoxFlat)normal.Duplicate();
        hover.BorderColor = HudStyle.Accent;
        var pressed = (StyleBoxFlat)normal.Duplicate();
        pressed.BgColor = new Color(0.16f, 0.13f, 0.06f, 0.95f);
        pressed.BorderColor = HudStyle.Credits;
        button.AddThemeStyleboxOverride("normal", normal);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("hover_pressed", pressed);
        button.AddThemeColorOverride("font_pressed_color", HudStyle.Credits);
        button.Pressed += Toggle;
        return button;
    }

    private static Color[]? _floorColors;

    /// <summary>Minimap image of the underground: tunnels in their floor colours, rock next to them dimly, the rest dark.</summary>
    private static Image Overview(TunnelMap map)
    {
        var image = Image.CreateEmpty(map.Width, map.Height, false, Image.Format.Rgba8);
        for (var y = 0; y < map.Height; y++)
        {
            for (var x = 0; x < map.Width; x++)
                image.SetPixel(x, y, OverviewColor(map, x, y));
        }

        return image;
    }

    private static Color OverviewColor(TunnelMap map, int x, int y)
    {
        _floorColors ??= Formats.Tex.TexFile.Parse(GameAssets.RequireFiles().Read(@"Textures\TunnelFloor.tex")).Frames.Select(f =>
        {
            var last = f.Mips[^1];
            return new Color(last[0] / 255f, last[1] / 255f, last[2] / 255f);
        }).ToArray();
        var id = map.TunnelId(x, y);
        if (id >= 0)
        {
            // Brighten the dark floor art so corridors read at minimap size.
            var floor = _floorColors[id % _floorColors.Length].Lerp(new Color(0.82f, 0.78f, 0.68f), 0.45f);
            return floor with { A = 1f };
        }

        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                if (map.IsTunnel(x + dx, y + dy))
                    return new Color(0.2f, 0.19f, 0.17f);
            }
        }

        return new Color(0.035f, 0.035f, 0.04f);
    }
}
