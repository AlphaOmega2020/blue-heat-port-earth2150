using Godot;

namespace Earth2150.Effects;

/// <summary>A node a pool lends out: its holder keeps <see cref="Lease"/> and owns it only while the number still matches.</summary>
public interface IPooledNode
{
    /// <summary>Counts the node's returns to its pool.</summary>
    int Lease { get; }

    /// <summary>Rented (or not pooled at all).</summary>
    bool InUse { get; }
}

/// <summary>What an effect is built with that a rent cannot change: its mesh, and whether it has lights and sparks.</summary>
public readonly record struct EffectPoolKey(string Mesh, bool Lights, bool Sparks)
{
    public static readonly IEqualityComparer<EffectPoolKey> Comparer = new KeyComparer();

    private sealed class KeyComparer : IEqualityComparer<EffectPoolKey>
    {
        public bool Equals(EffectPoolKey a, EffectPoolKey b) =>
            a.Lights == b.Lights && a.Sparks == b.Sparks && string.Equals(a.Mesh, b.Mesh, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(EffectPoolKey key) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(key.Mesh), key.Lights, key.Sparks);
    }
}

/// <summary>
/// The one-shot effects of one owner (the combat presenter), built once and played again (issue #23). Building an
/// effect makes its record nodes, materials, lights and particles (0.2-0.8 ms, at times 10-30 ms); a busy fight spawned
/// several hundred per 10 s. A free instance stays under <see cref="Parent"/>, hidden and not processed
/// (<see cref="EffectInstance.Park"/>), and a finished one comes back by itself once its sparks have died out. Particle
/// emitters (<see cref="EffectOptions.Emitter"/>) are not pooled here: their spawn rate and lifetime are built in (the
/// combat presenter keeps its rockets' smoke trails and its explosions' smoke in a pool of its own, the trails by puff,
/// rate, speed, the puffs' lifetime and rise, the explosions' smoke by puff and Smoke entity).
/// Off with <c>--no-effect-pool</c> (A/B comparisons): the owner then builds and frees every effect per spawn
/// (the meshes and tracer materials stay shared).
/// </summary>
public sealed class EffectPool
{
    /// <summary>Most free instances kept per key; the measured peak of one key in a busy fight was 28 at once.</summary>
    public const int CapPerKey = 64;

    /// <summary>Default beam endpoint of a new instance (<see cref="EffectInstance.Target"/>).</summary>
    private static readonly Vector3 DefaultTarget = new(6, 0, 0);

    private readonly KeyedPool<EffectPoolKey, EffectInstance> _free = new(CapPerKey, EffectPoolKey.Comparer);
    private readonly Action<EffectInstance> _recycle;
    // The shown warm-up instances with the lease they were shown under: one that has finished and been taken again by a
    // shot before ReleaseWarm runs is not the warm-up's to return.
    private readonly List<(EffectInstance Instance, int Lease)> _warming = [];
    private int _warmFrame;

    public EffectPool(Node3D parent)
    {
        Parent = parent;
        _recycle = Return;
    }

    /// <summary>Whether the display is headless (no frame is drawn, so a warm-up waits for none); read once.</summary>
    internal static readonly bool Headless = DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase);

    /// <summary>Off with <c>--no-effect-pool</c>.</summary>
    public static bool Enabled { get; set; } = !OS.GetCmdlineUserArgs().Contains("--no-effect-pool");

    /// <summary>Where the instances live.</summary>
    public Node3D Parent { get; }

    /// <summary>Counts (built, reused, free) for diagnostics.</summary>
    public KeyedPool<EffectPoolKey, EffectInstance> Free => _free;

    /// <summary>
    /// Plays <paramref name="mesh"/> at <paramref name="globalPosition"/>: a free instance, else a new one. Null if the
    /// mesh is not an effect. <paramref name="target"/> is a beam's endpoint in the effect's local space.
    /// </summary>
    public EffectInstance? Spawn(string mesh, Vector3 globalPosition, float speedScale = 1f, Vector3? target = null, bool lights = true,
        bool sparks = true)
    {
        var key = new EffectPoolKey(mesh, lights, sparks);
        if (!_free.TryTake(key, out var instance))
        {
            instance = Build(key);
            if (instance == null)
                return null;
        }

        instance.Rearm(null, speedScale, target ?? DefaultTarget, loop: false);
        instance.GlobalPosition = globalPosition;
        instance.Play();
        return instance;
    }

    /// <summary>
    /// While a level loads: builds free instances of <paramref name="mesh"/> up to <paramref name="count"/>. The first new
    /// one plays at <paramref name="hidden"/> (below the ground) until a frame has been drawn, which compiles its shaders
    /// (<see cref="ReleaseWarm"/>); the others go straight to the free ones. Returns false if the mesh is not an effect.
    /// </summary>
    public bool Reserve(string mesh, int count, Vector3 hidden, bool lights = true, bool sparks = true)
    {
        var key = new EffectPoolKey(mesh, lights, sparks);
        var shown = false;
        for (var have = _free.IdleOf(key); have < count; have++)
        {
            var instance = Build(key);
            if (instance == null)
                return false;
            if (!shown)
            {
                shown = true;
                instance.Rearm(null, 1f, DefaultTarget, loop: false);
                instance.GlobalPosition = hidden;
                instance.Play();
                _warming.Add((instance, instance.Lease));
                _warmFrame = Engine.GetFramesDrawn();
            }
            else
            {
                Return(instance);
            }
        }

        return true;
    }

    /// <summary>Gives the shown warm-up instances back once a frame with them has been drawn (call every frame).</summary>
    public void ReleaseWarm()
    {
        if (_warming.Count == 0 || (Engine.GetFramesDrawn() <= _warmFrame && !Headless))
            return;
        foreach (var (instance, lease) in _warming)
        {
            if (GodotObject.IsInstanceValid(instance) && instance.Lease == lease)
                Return(instance);
        }

        _warming.Clear();
    }

    /// <summary>Takes an instance back (its holder no longer owns it); beyond the cap it is freed.</summary>
    public void Return(EffectInstance instance)
    {
        if (!GodotObject.IsInstanceValid(instance) || !instance.InUse)
            return;
        instance.Park();
        if (!_free.Return(instance.PoolKey, instance))
            instance.QueueFree();
    }

    private EffectInstance? Build(EffectPoolKey key)
    {
        var instance = EffectFactory.Create(key.Mesh, new EffectOptions { Lights = key.Lights, Sparks = key.Sparks, AutoPlay = false });
        if (instance == null)
            return null;
        instance.Recycle = _recycle;
        instance.PoolKey = key;
        Parent.AddChild(instance);
        _free.NoteBuilt();
        return instance;
    }
}
