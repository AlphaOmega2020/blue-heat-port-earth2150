using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Godot;

namespace Earth2150.UI.Designer;

/// <summary>
/// Live 3D view of the design being edited: the assembled unit (<see cref="UnitComposer"/>) on a turntable in its own
/// world, with the portrait studio lighting and a faction-accent pedestal. The camera eases to frame each new model.
/// </summary>
public partial class DesignPreview : SubViewportContainer
{
    private const float TurnDegreesPerSecond = 22;

    private SubViewport _viewport = null!;
    private Node3D _turntable = null!;
    private Node3D? _model;
    private Camera3D _camera = null!;
    private MeshInstance3D _pedestal = null!;
    private MeshInstance3D _ring = null!;
    private string _blueprint = "";
    private Vector3 _center, _targetCenter;
    private float _radius = 2, _targetRadius = 2;

    public override void _Ready()
    {
        Stretch = true;
        MouseFilter = MouseFilterEnum.Ignore;

        _viewport = new SubViewport
        {
            Name = "Viewport",
            TransparentBg = true,
            OwnWorld3D = true,
            Msaa3D = Viewport.Msaa.Msaa4X,
            RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible,
        };
        AddChild(_viewport);

        var environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.ClearColor,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.62f, 0.66f, 0.72f),
            AmbientLightEnergy = 0.75f,
            TonemapMode = Godot.Environment.ToneMapper.Aces,
            TonemapExposure = 1.15f,
        };
        _viewport.AddChild(new WorldEnvironment { Environment = environment });
        _viewport.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-48, 35, 0), LightEnergy = 1.5f, LightColor = new Color(1f, 0.96f, 0.9f), ShadowEnabled = true });
        _viewport.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-20, -150, 0), LightEnergy = 0.55f, LightColor = new Color(0.65f, 0.78f, 1f) });

        _turntable = new Node3D { Name = "Turntable", RotationDegrees = new Vector3(0, -150, 0) };
        _viewport.AddChild(_turntable);

        // Pedestal: a dark disc with a thin glowing accent ring, scaled to the model.
        _pedestal = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 1, BottomRadius = 1.04f, Height = 0.06f, RadialSegments = 64 },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.07f, 0.085f, 0.1f), Roughness = 0.55f, Metallic = 0.4f },
        };
        _viewport.AddChild(_pedestal);
        _ring = new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = 0.992f, OuterRadius = 1.008f, Rings = 96, RingSegments = 6 },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = HudStyle.Accent.Darkened(0.15f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded },
        };
        _viewport.AddChild(_ring);

        _camera = new Camera3D { Fov = 28, Current = true };
        _viewport.AddChild(_camera);
    }

    /// <summary>Shows a blueprint ("CHASSIS # PART@SUB ...") in a player's colour; does nothing if it is already shown.</summary>
    public void Display(string blueprint, int playerColor, ParFaction faction)
    {
        if (blueprint == _blueprint)
            return;
        _blueprint = blueprint;
        _model?.QueueFree();
        _model = null;
        try
        {
            _model = UnitComposer.Compose(blueprint);
        }
        catch (Exception e)
        {
            GD.PushWarning($"Designer preview {blueprint}: {e.Message}");
        }

        if (_model == null)
            return;
        UnitComposer.ApplyPlayer(_model, playerColor, faction);
        _turntable.AddChild(_model);

        // Frame the model by its bounds; the first model snaps, later ones ease over.
        var bounds = Bounds(_model, Transform3D.Identity) ?? new Aabb(new Vector3(-1, 0, -1), new Vector3(2, 1, 2));
        // Turn around the model's footprint centre, not its mesh origin.
        _model.Position = new Vector3(-bounds.GetCenter().X, 0, -bounds.GetCenter().Z);
        var footprint = Mathf.Max(new Vector2(bounds.Size.X, bounds.Size.Z).Length() * 0.5f, 0.4f);
        // Fit the model and its pedestal; aim a little below the middle so the pedestal's front edge stays in view.
        _targetRadius = Mathf.Max(Mathf.Max(bounds.Size.Length() * 0.5f, footprint * 0.95f), 0.35f);
        _targetCenter = new Vector3(0, bounds.Position.Y + bounds.Size.Y * 0.4f, 0);
        var ground = bounds.Position.Y;
        _pedestal.Scale = new Vector3(footprint * 0.92f, Mathf.Max(footprint * 0.5f, 0.3f), footprint * 0.92f);
        _pedestal.Position = new Vector3(0, ground - 0.03f * _pedestal.Scale.Y, 0);
        _ring.Scale = new Vector3(footprint * 0.94f, 1, footprint * 0.94f);
        _ring.Position = new Vector3(0, ground, 0);
        if (_center == Vector3.Zero)
        {
            _center = _targetCenter;
            _radius = _targetRadius;
        }

        PlaceCamera();
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree())
            return;
        var dt = (float)delta;
        _turntable.RotateY(Mathf.DegToRad(TurnDegreesPerSecond) * dt);
        var t = 1 - Mathf.Exp(-6 * dt);
        _center = _center.Lerp(_targetCenter, t);
        _radius = Mathf.Lerp(_radius, _targetRadius, t);
        PlaceCamera();
    }

    private void PlaceCamera()
    {
        var fov = Mathf.DegToRad(_camera.Fov);
        var aspect = Size.Y > 0 ? Mathf.Clamp(Size.X / Size.Y, 0.5f, 3f) : 1;
        // Fit the bounding sphere into the narrower of the two view angles.
        var halfAngle = Mathf.Min(fov * 0.5f, Mathf.Atan(Mathf.Tan(fov * 0.5f) * aspect));
        var distance = _radius / Mathf.Sin(halfAngle) * 0.8f;
        var direction = new Vector3(0, 0.42f, 1).Normalized();
        _camera.LookAtFromPosition(_center + direction * distance, _center, Vector3.Up);
        _camera.Near = Mathf.Max(distance - _radius * 3f, 0.01f);
        _camera.Far = distance + _radius * 3f;
    }

    /// <summary>Bounds of all visible meshes below a node, in the space <paramref name="transform"/> maps to.</summary>
    private static Aabb? Bounds(Node node, Transform3D transform)
    {
        Aabb? result = node is MeshInstance3D { Mesh: not null, Visible: true } mesh ? transform * mesh.Mesh.GetAabb() : null;
        foreach (var child in node.GetChildren())
        {
            var childTransform = child is Node3D n3 ? transform * n3.Transform : transform;
            if (Bounds(child, childTransform) is { } b)
                result = result is { } r ? r.Merge(b) : b;
        }

        return result;
    }
}
