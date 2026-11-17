using Godot;

namespace Earth2150.Atmosphere;

/// <summary>
/// The instance data of one MultiMesh of unit lights (flares or beams, <see cref="UnitLights"/>): per instance its
/// transform and a colour in the MultiMesh buffer layout (12 floats of the 3D transform, row by row with the origin last
/// in each row, then 4 floats of custom data), filled anew every frame. The buffer is resized only in
/// <see cref="Fit"/>, outside the per-frame filling, so <see cref="Add"/> never allocates; instances beyond the capacity
/// are dropped. Godot-free apart from its math types, so it is tested on its own.
/// </summary>
public sealed class GlowBuffer
{
    /// <summary>Floats per instance: a 3D transform and the custom data.</summary>
    public const int Stride = 16;

    private float[] _data = [];
    private float _minX, _minY, _minZ, _maxX, _maxY, _maxZ;

    /// <summary>The buffer, <see cref="Capacity"/> × <see cref="Stride"/> floats (what the MultiMesh takes whole).</summary>
    public float[] Data => _data;

    /// <summary>Instances the buffer holds (the MultiMesh's instance count).</summary>
    public int Capacity => _data.Length / Stride;

    /// <summary>Instances added since <see cref="Clear"/> (the MultiMesh's visible instance count).</summary>
    public int Count { get; private set; }

    /// <summary>Instances that did not fit since <see cref="Clear"/> (a capacity not raised in time; diagnostics).</summary>
    public int Dropped { get; private set; }

    /// <summary>
    /// The box around the origins of the instances added since <see cref="Clear"/>, grown by <paramref name="margin"/>
    /// on every side (the flares' and beams' own size); empty while there are none.
    /// </summary>
    public Aabb Bounds(float margin) =>
        Count == 0
            ? new Aabb()
            : new Aabb(new Vector3(_minX - margin, _minY - margin, _minZ - margin),
                new Vector3(_maxX - _minX + 2 * margin, _maxY - _minY + 2 * margin, _maxZ - _minZ + 2 * margin));

    /// <summary>The smallest capacity the buffer is given.</summary>
    public const int MinCapacity = 64;

    /// <summary>
    /// Fits the buffer to <paramref name="instances"/>: it grows to the next power of two times <see cref="MinCapacity"/>
    /// that holds them, and shrinks to twice that once it is four times as large (the MultiMesh takes the whole buffer
    /// every frame, so a big battle's capacity would otherwise be copied on for the rest of the game). Returns whether
    /// the capacity changed.
    /// </summary>
    public bool Fit(int instances)
    {
        var needed = MinCapacity;
        while (needed < instances)
            needed *= 2;
        int capacity;
        if (needed > Capacity)
            capacity = needed;
        else if (Capacity >= needed * 4)
            capacity = needed * 2;
        else
            return false;
        Array.Resize(ref _data, capacity * Stride);
        Count = Math.Min(Count, capacity);
        return true;
    }

    /// <summary>Starts a new frame's instances.</summary>
    public void Clear()
    {
        Count = 0;
        Dropped = 0;
    }

    /// <summary>Adds an instance at <paramref name="transform"/> with <paramref name="custom"/> as its custom data.</summary>
    public void Add(in Transform3D transform, Color custom) => Add(Transform3D.Identity, transform, custom, 1f);

    /// <summary>
    /// Adds an instance at <paramref name="parent"/> × <paramref name="local"/> with <paramref name="color"/> ×
    /// <paramref name="strength"/> as its custom data. The product is worked out here on the components (it is what
    /// every frame of the unit lights does, so it avoids the math types' operators).
    /// </summary>
    public void Add(in Transform3D parent, in Transform3D local, Color color, float strength)
    {
        if (Count >= Capacity)
        {
            Dropped++;
            return;
        }

        ref readonly var a0 = ref parent.Basis.Row0;
        ref readonly var a1 = ref parent.Basis.Row1;
        ref readonly var a2 = ref parent.Basis.Row2;
        ref readonly var b0 = ref local.Basis.Row0;
        ref readonly var b1 = ref local.Basis.Row1;
        ref readonly var b2 = ref local.Basis.Row2;
        ref readonly var p = ref parent.Origin;
        ref readonly var q = ref local.Origin;
        var d = _data;
        var i = Count * Stride;
        // Row r of the product: row r of the parent's basis times the local basis; its origin the parent's basis times
        // the local origin, plus the parent's origin.
        d[i] = a0.X * b0.X + a0.Y * b1.X + a0.Z * b2.X;
        d[i + 1] = a0.X * b0.Y + a0.Y * b1.Y + a0.Z * b2.Y;
        d[i + 2] = a0.X * b0.Z + a0.Y * b1.Z + a0.Z * b2.Z;
        var x = d[i + 3] = a0.X * q.X + a0.Y * q.Y + a0.Z * q.Z + p.X;
        d[i + 4] = a1.X * b0.X + a1.Y * b1.X + a1.Z * b2.X;
        d[i + 5] = a1.X * b0.Y + a1.Y * b1.Y + a1.Z * b2.Y;
        d[i + 6] = a1.X * b0.Z + a1.Y * b1.Z + a1.Z * b2.Z;
        var y = d[i + 7] = a1.X * q.X + a1.Y * q.Y + a1.Z * q.Z + p.Y;
        d[i + 8] = a2.X * b0.X + a2.Y * b1.X + a2.Z * b2.X;
        d[i + 9] = a2.X * b0.Y + a2.Y * b1.Y + a2.Z * b2.Y;
        d[i + 10] = a2.X * b0.Z + a2.Y * b1.Z + a2.Z * b2.Z;
        var z = d[i + 11] = a2.X * q.X + a2.Y * q.Y + a2.Z * q.Z + p.Z;
        d[i + 12] = color.R * strength;
        d[i + 13] = color.G * strength;
        d[i + 14] = color.B * strength;
        d[i + 15] = color.A * strength;
        if (Count == 0)
        {
            _minX = _maxX = x;
            _minY = _maxY = y;
            _minZ = _maxZ = z;
        }
        else
        {
            _minX = MathF.Min(_minX, x);
            _minY = MathF.Min(_minY, y);
            _minZ = MathF.Min(_minZ, z);
            _maxX = MathF.Max(_maxX, x);
            _maxY = MathF.Max(_maxY, y);
            _maxZ = MathF.Max(_maxZ, z);
        }

        Count++;
    }
}
