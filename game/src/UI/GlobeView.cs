using Earth2150.Core;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// A place on the globe: longitude east and latitude north in degrees, as the campaign scripts register missions.
/// <see cref="MissionNumber"/> is the campaign's registration number; <see cref="Available"/> means it can be started now.
/// </summary>
public sealed record GlobeMarker(string Id, int Longitude, int Latitude, Color Color, string Label, bool Highlight = false,
    int? MissionNumber = null, bool Available = false);

/// <summary>
/// The original's 3D Earth (<c>meshes\NEXEARTH1..7.msh</c>, one per campaign chapter, with the three home bases marked
/// on it) rendered in its own little world, with markers for places given by longitude and latitude. It spins by
/// itself, can be dragged round, and turns to face a place on request.
/// <para>Where a longitude and latitude lie on the model was measured from its own base markers (ED's base at 50° E 60° N,
/// UCS's at 84° W 41° N, LC's at 120° E 8° N, as the campaign scripts register them): in the decoded model a place lies at
/// (cos lat cos lon, cos lat sin lon, sin lat), i.e. north is the model's +Z; in Godot space that's
/// (cos lat cos lon, sin lat, −cos lat sin lon).</para>
/// </summary>
public partial class GlobeView : SubViewportContainer
{
    private const float MarkerRadius = 0.515f;

    /// <summary>Campaign chapter 1..7: the model shows Earth as it changes through the story.</summary>
    public int Chapter { get; init; } = 1;

    /// <summary>Turns per second while idle (0 = still).</summary>
    public float SpinSpeed { get; set; } = 0.04f;

    /// <summary>Whether the player can turn the globe by dragging.</summary>
    public bool Draggable { get; init; }

    /// <summary>Distance of the camera in globe radii (smaller = bigger globe).</summary>
    public float CameraDistance { get; init; } = 2.3f;

    /// <summary>Raised when the pointer moves onto or off a marker (null), for tooltips.</summary>
    public event Action<GlobeMarker?>? HoverChanged;

    /// <summary>Raised when a marker is clicked.</summary>
    public event Action<GlobeMarker>? MarkerClicked;

    /// <summary>Raised on every left click on the globe (the HUD's small Earth opens the world map with it).</summary>
    public event Action? Pressed;

    private SubViewport _viewport = null!;
    private Camera3D _camera = null!;
    private Node3D _tilt = null!, _spin = null!;
    private readonly List<(GlobeMarker Marker, MeshInstance3D Node)> _markers = [];
    private float _spinAngle, _tiltAngle = Mathf.DegToRad(18f);
    private float? _targetSpin, _targetTilt;
    private bool _dragging;
    private float _idleTime;
    private GlobeMarker? _hovered;
    private double _time;

    /// <summary>Godot-space position of a place on a globe of the given radius.</summary>
    public static Vector3 SurfacePoint(float longitude, float latitude, float radius)
    {
        float lon = Mathf.DegToRad(longitude), lat = Mathf.DegToRad(latitude);
        return new Vector3(Mathf.Cos(lat) * Mathf.Cos(lon), Mathf.Sin(lat), -Mathf.Cos(lat) * Mathf.Sin(lon)) * radius;
    }

    public override void _Ready()
    {
        Stretch = true;
        MouseFilter = MouseFilterEnum.Stop;

        _viewport = new SubViewport
        {
            Name = "Globe", OwnWorld3D = true, TransparentBg = true, Msaa3D = Viewport.Msaa.Msaa4X,
            RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible,
        };
        AddChild(_viewport);

        _viewport.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.ClearColor, BackgroundColor = new Color(0, 0, 0, 0),
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color(0.42f, 0.47f, 0.58f),
                AmbientLightEnergy = 0.9f, GlowEnabled = true, GlowIntensity = 0.6f, TonemapMode = Godot.Environment.ToneMapper.Filmic,
            },
        });
        _viewport.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-28, -38, 0), LightEnergy = 1.35f, LightColor = new Color(1f, 0.97f, 0.92f) });

        _camera = new Camera3D { Fov = 30f, Position = new Vector3(0, 0, CameraDistance), Current = true };
        _viewport.AddChild(_camera);

        _tilt = new Node3D { Name = "Tilt" };
        _viewport.AddChild(_tilt);
        _spin = new Node3D { Name = "Spin" };
        _tilt.AddChild(_spin);

        var chapter = Math.Clamp(Chapter, 1, 7);
        if (GameAssets.Files != null && GameAssets.InstantiateMesh($"meshes\\NEXEARTH{chapter}.msh", original: true) is { } earth)
            _spin.AddChild(earth);
        else
            _spin.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.5f, Height = 1f }, MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.1f, 0.25f, 0.4f) } });

        ApplyRotation();
    }

    /// <summary>Replaces the markers.</summary>
    public void SetMarkers(IEnumerable<GlobeMarker> markers)
    {
        foreach (var (_, node) in _markers)
            node.QueueFree();
        _markers.Clear();
        foreach (var marker in markers)
        {
            var size = marker.Highlight ? 0.026f : 0.016f;
            var node = new MeshInstance3D
            {
                Mesh = new SphereMesh { Radius = size, Height = size * 2f, RadialSegments = 12, Rings = 6 },
                MaterialOverride = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    AlbedoColor = marker.Color * (marker.Highlight ? 1.6f : 1.15f),
                },
                Position = SurfacePoint(marker.Longitude, marker.Latitude, MarkerRadius),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            _spin.AddChild(node);
            _markers.Add((marker, node));
        }
    }

    /// <summary>Turns the globe (smoothly unless <paramref name="instant"/>) so a place faces the viewer.</summary>
    public void Face(float longitude, float latitude, bool instant = false)
    {
        // A place at longitude lon faces the camera (+Z) once the globe has turned by -(lon + 90°) round its axis,
        // and the tilt brings its latitude to the middle.
        var spin = -Mathf.DegToRad(longitude + 90f);
        _targetSpin = _spinAngle + Mathf.AngleDifference(_spinAngle, spin);
        _targetTilt = Mathf.Clamp(Mathf.DegToRad(latitude), -1.1f, 1.1f);
        _idleTime = 0;
        if (instant)
        {
            _spinAngle = _targetSpin.Value;
            _tiltAngle = _targetTilt.Value;
            _targetSpin = _targetTilt = null;
            ApplyRotation();
        }
    }

    public override void _Process(double delta)
    {
        var dt = (float)delta;
        _time += delta;
        _idleTime += dt;
        if (_targetSpin is { } spin)
        {
            var t = 1f - Mathf.Exp(-6f * dt);
            _spinAngle = Mathf.Lerp(_spinAngle, spin, t);
            _tiltAngle = Mathf.Lerp(_tiltAngle, _targetTilt ?? _tiltAngle, t);
            if (Mathf.Abs(_spinAngle - spin) < 0.002f)
                _targetSpin = _targetTilt = null;
        }
        else if (!_dragging && _idleTime > 4f)
        {
            _spinAngle += Mathf.Tau * SpinSpeed * dt;
        }

        // Highlighted markers pulse.
        var pulse = 1f + 0.35f * Mathf.Sin((float)_time * 4f);
        foreach (var (marker, node) in _markers)
            node.Scale = Vector3.One * (marker.Highlight ? pulse : 1f);
        ApplyRotation();
    }

    private void ApplyRotation()
    {
        _spin.Rotation = new Vector3(0, _spinAngle, 0);
        _tilt.Rotation = new Vector3(_tiltAngle, 0, 0);
    }

    public override void _GuiInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } button:
                if (button.Pressed)
                {
                    if (MarkerAt(button.Position) is { } marker)
                        MarkerClicked?.Invoke(marker);
                    Pressed?.Invoke();
                    _dragging = Draggable;
                }
                else
                {
                    _dragging = false;
                }

                AcceptEvent();
                break;

            case InputEventMouseMotion motion:
                if (_dragging)
                {
                    _targetSpin = _targetTilt = null;
                    _spinAngle += motion.Relative.X * 0.01f;
                    _tiltAngle = Mathf.Clamp(_tiltAngle + motion.Relative.Y * 0.01f, -1.1f, 1.1f);
                    _idleTime = 0;
                    AcceptEvent();
                }

                var hovered = MarkerAt(motion.Position);
                if (hovered != _hovered)
                {
                    _hovered = hovered;
                    HoverChanged?.Invoke(hovered);
                }

                break;
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationMouseExit && _hovered != null)
        {
            _hovered = null;
            HoverChanged?.Invoke(null);
        }
    }

    /// <summary>The marker on the near side of the globe closest to a point of this control, within a few pixels.</summary>
    private GlobeMarker? MarkerAt(Vector2 local)
    {
        GlobeMarker? best = null;
        var bestDistance = Mathf.Max(10f, Size.X * 0.03f);
        foreach (var (marker, node) in _markers)
        {
            var world = node.GlobalPosition;
            if (world.Dot(_camera.GlobalPosition) <= 0.05f)
                continue; // behind the globe
            var distance = _camera.UnprojectPosition(world).DistanceTo(local);
            if (distance < bestDistance)
            {
                best = marker;
                bestDistance = distance;
            }
        }

        return best;
    }
}
