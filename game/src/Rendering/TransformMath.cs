using Godot;

namespace Earth2150.Rendering;

/// <summary>
/// Transform products worked out on the components, for per-frame code over many units (the unit lights, issue #22):
/// there Godot's math operators measured several times slower per call than the arithmetic itself.
/// </summary>
public static class TransformMath
{
    /// <summary><paramref name="a"/> × <paramref name="b"/> (b applied first), as <c>a * b</c>.</summary>
    public static Transform3D Multiply(in Transform3D a, in Transform3D b)
    {
        ref readonly var a0 = ref a.Basis.Row0;
        ref readonly var a1 = ref a.Basis.Row1;
        ref readonly var a2 = ref a.Basis.Row2;
        ref readonly var b0 = ref b.Basis.Row0;
        ref readonly var b1 = ref b.Basis.Row1;
        ref readonly var b2 = ref b.Basis.Row2;
        ref readonly var p = ref a.Origin;
        ref readonly var q = ref b.Origin;
        Transform3D result;
        result.Basis.Row0 = new Vector3(a0.X * b0.X + a0.Y * b1.X + a0.Z * b2.X, a0.X * b0.Y + a0.Y * b1.Y + a0.Z * b2.Y, a0.X * b0.Z + a0.Y * b1.Z + a0.Z * b2.Z);
        result.Basis.Row1 = new Vector3(a1.X * b0.X + a1.Y * b1.X + a1.Z * b2.X, a1.X * b0.Y + a1.Y * b1.Y + a1.Z * b2.Y, a1.X * b0.Z + a1.Y * b1.Z + a1.Z * b2.Z);
        result.Basis.Row2 = new Vector3(a2.X * b0.X + a2.Y * b1.X + a2.Z * b2.X, a2.X * b0.Y + a2.Y * b1.Y + a2.Z * b2.Y, a2.X * b0.Z + a2.Y * b1.Z + a2.Z * b2.Z);
        result.Origin = new Vector3(a0.X * q.X + a0.Y * q.Y + a0.Z * q.Z + p.X, a1.X * q.X + a1.Y * q.Y + a1.Z * q.Z + p.Y, a2.X * q.X + a2.Y * q.Y + a2.Z * q.Z + p.Z);
        return result;
    }

    /// <summary>
    /// The transform of a node at <paramref name="position"/> turned by <paramref name="yaw"/> about Y and scaled by
    /// (1, <paramref name="heightScale"/>, 1), as Godot composes <c>Position</c>, <c>Rotation</c> and <c>Scale</c>.
    /// </summary>
    public static Transform3D YawScaled(Vector3 position, float yaw, float heightScale)
    {
        var (sin, cos) = MathF.SinCos(yaw);
        Transform3D result;
        result.Basis.Row0 = new Vector3(cos, 0, sin);
        result.Basis.Row1 = new Vector3(0, heightScale, 0);
        result.Basis.Row2 = new Vector3(-sin, 0, cos);
        result.Origin = position;
        return result;
    }
}
