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

    /// <summary>
    /// Sine of a binary angle at the original's resolution of 256 steps per turn (Earth2150.exe steers its missiles by
    /// sine and cosine tables of 256 entries, 0xA69D00 and 0xA69900): the step is the angle's top eight bits. The values
    /// are sin(2πi/256) × 65536 rounded, written out so that no peer computes them.
    /// </summary>
    public static Fix Sin(int angle)
    {
        var step = (angle >> 8) & 255;
        var quarter = step & 63;
        var value = (step & 64) == 0 ? QuarterSine[quarter] : QuarterSine[64 - quarter];
        return Fix.FromRaw(step < 128 ? value : -value);
    }

    /// <summary>Cosine at the same resolution as <see cref="Sin"/>.</summary>
    public static Fix Cos(int angle) => Sin(angle + FullTurn / 4);

    /// <summary>sin(2πi/256) × 65536 for i = 0..64, rounded.</summary>
    private static readonly int[] QuarterSine =
    [
        0, 1608, 3216, 4821, 6424, 8022, 9616, 11204, 12785, 14359, 15924, 17479, 19024,
        20557, 22078, 23586, 25080, 26558, 28020, 29466, 30893, 32303, 33692, 35062, 36410, 37736,
        39040, 40320, 41576, 42806, 44011, 45190, 46341, 47464, 48559, 49624, 50660, 51665, 52639,
        53581, 54491, 55368, 56212, 57022, 57798, 58538, 59244, 59914, 60547, 61145, 61705, 62228,
        62714, 63162, 63572, 63944, 64277, 64571, 64827, 65043, 65220, 65358, 65457, 65516, 65536,
    ];
}
