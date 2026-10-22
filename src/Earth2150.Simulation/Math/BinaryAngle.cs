namespace Earth2150.Simulation.Math;

/// <summary>Angles as 16-bit binary angles (65536 = full turn), computed with integer arithmetic only.</summary>
public static class BinaryAngle
{
    public const int FullTurn = 65536;

    /// <summary>
    /// Deterministic atan2. 0 = +X (east), increasing towards +Y (south on the map).
    /// Octant reduction + atan(z) ≈ (π/4)z + 0.273·z(1−z); max error ≈ 0.22°.
    /// </summary>
    public static int Atan2(Fix y, Fix x)
    {
        if (x == Fix.Zero && y == Fix.Zero)
            return 0;

        long ax = System.Math.Abs(x.Raw), ay = System.Math.Abs(y.Raw);
        var swap = ay > ax;
        // z in [0, 1] as 16.16
        var z = swap ? (ax << 16) / ay : (ay << 16) / ax;
        // 8192 = π/4 in binary-angle units; 2847 ≈ 0.273 * 65536 / (2π) * 2^0
        var angle = (8192 * z + ((2847 * z * (65536 - z)) >> 16)) >> 16;
        if (swap)
            angle = 16384 - angle;
        if (x.Raw < 0)
            angle = 32768 - angle;
        if (y.Raw < 0)
            angle = -angle;
        return (int)(angle & 0xFFFF);
    }

    /// <summary>Signed shortest difference b - a in (-32768, 32768].</summary>
    public static int Delta(int a, int b)
    {
        var d = (b - a) & 0xFFFF;
        return d > 32768 ? d - 65536 : d;
    }

    /// <summary>Turns <paramref name="current"/> towards <paramref name="target"/> by at most <paramref name="maxStep"/>.</summary>
    public static int TurnTowards(int current, int target, int maxStep)
    {
        var delta = Delta(current, target);
        if (System.Math.Abs(delta) <= maxStep)
            return target & 0xFFFF;
        return (current + System.Math.Sign(delta) * maxStep) & 0xFFFF;
    }

    public static float ToRadians(int angle) => angle * (MathF.PI * 2f / FullTurn);
}
