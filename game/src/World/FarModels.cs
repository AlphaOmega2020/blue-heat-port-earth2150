using Earth2150.Rendering;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Far-zoom models of unit views (see <see cref="UnitView"/> and <see cref="SimulationView.FarModelHeight"/>): the
/// whole model merged into one mesh (<see cref="MeshBatcher.Merge"/>), turrets at their mount yaw and animated parts in
/// the pose they had when the mesh was built. From that height a unit is a few pixels tall, so one draw per unit
/// replaces the 5-15 instances of the full model (chassis, legs, wheels, turrets, barrels, banners) in culling, depth
/// prepass and drawing, and the parts are not posed. Shared per unit type and player colour; models that cannot be
/// merged (e.g. glTF replacements with vertex colours or skins) keep their full model.
/// </summary>
public static class FarModels
{
    /// <summary>New far meshes built per frame (the first zoom-out over a big battle spreads its work).</summary>
    private const int BuildsPerFrame = 6;

    private static readonly Dictionary<string, ArrayMesh?> Cache = new();
    private static ulong _frame;
    private static int _built;

    /// <summary>Far meshes built so far (null entries: models that keep their full model) and the time spent (diagnostics).</summary>
    public static int Count => Cache.Count;

    public static TimeSpan BuildTime { get; private set; }

    /// <summary>Off with <c>--no-far-models</c> (A/B comparisons).</summary>
    public static bool Enabled { get; set; } = !OS.GetCmdlineUserArgs().Contains("--no-far-models");

    /// <summary>
    /// The far mesh for a model's geometry, or null if it cannot be merged. <paramref name="pending"/> is set when the
    /// per-frame budget is used up (ask again next frame).
    /// </summary>
    public static ArrayMesh? Get(string key, Node3D model, IReadOnlyList<MeshInstance3D> meshes, out bool pending)
    {
        pending = false;
        if (Cache.TryGetValue(key, out var cached))
            return cached;

        var frame = Engine.GetProcessFrames();
        if (frame != _frame)
        {
            _frame = frame;
            _built = 0;
        }

        if (_built >= BuildsPerFrame)
        {
            pending = true;
            return null;
        }

        _built++;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        ArrayMesh? mesh = null;
        if (meshes.Count > 0 && meshes.All(m => GodotObject.IsInstanceValid(m) && MeshBatcher.CanMerge(m, allowOverrides: true)))
            mesh = MeshBatcher.Merge(meshes.Select(m => (m, RestTransform(model, m))).ToList());
        Cache[key] = mesh;
        BuildTime += System.Diagnostics.Stopwatch.GetElapsedTime(start);
        return mesh;
    }

    /// <summary>Transform of a mesh relative to the model, with turrets at their mount yaw instead of their live aim.</summary>
    private static Transform3D RestTransform(Node3D model, Node3D node)
    {
        var transform = Transform3D.Identity;
        for (var current = node; current != null && current != model; current = current.GetParent() as Node3D)
        {
            var local = current.Transform;
            if (current.HasMeta(UnitComposer.BaseYawMeta))
                local = new Transform3D(new Basis(Vector3.Up, (float)current.GetMeta(UnitComposer.BaseYawMeta)), current.Position);
            transform = local * transform;
        }

        return transform;
    }
}
