using Earth2150.Core;
using Earth2150.Rendering;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Portrait icons for unit, building and research types: each model is rendered once in an offscreen SubViewport
/// (own world, studio lighting, transparent background) and cached as an <see cref="ImageTexture"/>. <see cref="Get"/>
/// returns the texture immediately (transparent until rendered) and fills it in a few frames later, so controls can
/// show it right away. A small pool of viewports renders several portraits per frame.
/// </summary>
public partial class PortraitCache : Node
{
    public const int Resolution = 192;
    private const int Slots = 4;
    private const int FramesToRender = 2;

    /// <summary>The headless display server renders nothing, so its portraits stay transparent. Since Godot 4.8 its dummy
    /// texture storage also logs an error for every read-back, hundreds per run, so they are not read back there.</summary>
    private static readonly bool Headless = DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase);

    private readonly Dictionary<string, ImageTexture> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(string Key, string Blueprint, int Color)> _pending = new();
    private readonly List<Slot> _slots = [];

    private sealed class Slot
    {
        public required SubViewport Viewport;
        public required Node3D Stage;
        public required Camera3D Camera;
        public string? Key;
        public Node3D? Model;
        public int Frames;
    }

    public override void _Ready()
    {
        for (var i = 0; i < Slots; i++)
            _slots.Add(CreateSlot(i));
    }

    /// <summary>Portrait of a blueprint ("CHASSIS # WEAPON ..."), building type or mesh name, in a player colour.</summary>
    public Texture2D Get(string blueprint, int playerColor)
    {
        var key = $"{blueprint}|{playerColor}";
        if (_cache.TryGetValue(key, out var texture))
            return texture;

        var empty = Image.CreateEmpty(Resolution, Resolution, false, Image.Format.Rgba8);
        texture = ImageTexture.CreateFromImage(empty);
        _cache[key] = texture;
        _pending.Enqueue((key, blueprint, playerColor));
        return texture;
    }

    public override void _Process(double delta)
    {
        foreach (var slot in _slots)
        {
            if (slot.Key != null)
            {
                if (++slot.Frames > FramesToRender)
                    Finish(slot);
                continue;
            }

            while (_pending.Count > 0 && slot.Key == null)
                Start(slot, _pending.Dequeue());
        }
    }

    private void Start(Slot slot, (string Key, string Blueprint, int Color) job)
    {
        Node3D? model;
        try
        {
            model = job.Blueprint.Contains('#') || GameAssets.Rules.Find(job.Blueprint) != null
                ? UnitComposer.Compose(job.Blueprint)
                : GameAssets.InstantiateMesh($"meshes\\{job.Blueprint}.msh");
        }
        catch (Exception e)
        {
            GD.PushWarning($"Portrait {job.Blueprint}: {e.Message}");
            model = null;
        }

        if (model == null)
            return; // stays transparent; the caller shows its fallback text

        UnitComposer.ApplyPlayer(model, job.Color, UnitComposer.FactionOf(job.Blueprint));
        // Meshes face +X (east); turn them so the camera sees the front three-quarter view.
        model.RotationDegrees = new Vector3(0, -150, 0);
        slot.Stage.AddChild(model);

        var bounds = Bounds(model, model.Transform) ?? new Aabb(new Vector3(-1, 0, -1), new Vector3(2, 1, 2));
        var center = bounds.GetCenter();
        var radius = Mathf.Max(bounds.Size.Length() * 0.5f, 0.3f);
        var fov = Mathf.DegToRad(slot.Camera.Fov);
        var distance = radius / Mathf.Sin(fov * 0.5f) * 0.92f;
        var direction = new Vector3(0.62f, 0.62f, 0.9f).Normalized();
        slot.Camera.LookAtFromPosition(center + direction * distance, center, Vector3.Up);
        slot.Camera.Near = Mathf.Max(distance - radius * 2f, 0.01f);
        slot.Camera.Far = distance + radius * 2f;

        slot.Model = model;
        slot.Key = job.Key;
        slot.Frames = 0;
        slot.Viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
    }

    private void Finish(Slot slot)
    {
        var image = Headless ? null : slot.Viewport.GetTexture().GetImage();
        if (image != null && _cache.TryGetValue(slot.Key!, out var texture))
        {
            if (image.GetFormat() != Image.Format.Rgba8)
                image.Convert(Image.Format.Rgba8);
            texture.SetImage(image);
        }

        slot.Viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        slot.Model?.QueueFree();
        slot.Model = null;
        slot.Key = null;
    }

    private Slot CreateSlot(int index)
    {
        var viewport = new SubViewport
        {
            Name = $"Portrait{index}",
            Size = new Vector2I(Resolution, Resolution),
            TransparentBg = true,
            OwnWorld3D = true,
            Msaa3D = Viewport.Msaa.Msaa4X,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            RenderTargetClearMode = SubViewport.ClearMode.Always,
        };
        AddChild(viewport);

        var environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.ClearColor,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.62f, 0.66f, 0.72f),
            AmbientLightEnergy = 0.75f,
            TonemapMode = Godot.Environment.ToneMapper.Aces,
            TonemapExposure = 1.15f,
        };
        viewport.AddChild(new WorldEnvironment { Environment = environment });
        viewport.AddChild(new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-48, 35, 0),
            LightEnergy = 1.5f,
            LightColor = new Color(1f, 0.96f, 0.9f),
        });
        viewport.AddChild(new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-20, -150, 0),
            LightEnergy = 0.55f,
            LightColor = new Color(0.65f, 0.78f, 1f),
        });

        var stage = new Node3D { Name = "Stage" };
        viewport.AddChild(stage);
        var camera = new Camera3D { Fov = 26, Current = true };
        viewport.AddChild(camera);
        return new Slot { Viewport = viewport, Stage = stage, Camera = camera };
    }

    /// <summary>Bounds of all meshes below a node, in the parent space of <paramref name="node"/>.</summary>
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
