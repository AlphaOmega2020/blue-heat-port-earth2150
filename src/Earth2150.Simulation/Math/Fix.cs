using System.Globalization;

namespace Earth2150.Simulation.Math;

/// <summary>
/// Deterministic 48.16 fixed-point number. All game state uses this instead of float/double so results are
/// bit-identical across machines. Conversions from float are only for setup/tests; ToFloat only for presentation.
/// </summary>
public readonly struct Fix : IEquatable<Fix>, IComparable<Fix>
{
    public const int FractionBits = 16;
    public const long OneRaw = 1L << FractionBits;

    public readonly long Raw;

    private Fix(long raw) => Raw = raw;

    public static readonly Fix Zero = new(0);
    public static readonly Fix One = new(OneRaw);
    public static readonly Fix Half = new(OneRaw / 2);
    public static readonly Fix MaxValue = new(long.MaxValue);

    public static Fix FromRaw(long raw) => new(raw);
    public static Fix FromInt(int value) => new((long)value << FractionBits);
    public static Fix FromRatio(int numerator, int denominator) => new(((long)numerator << FractionBits) / denominator);

    /// <summary>Setup/tests only; never use in simulation code paths.</summary>
    public static Fix FromFloat(double value) => new((long)System.Math.Round(value * OneRaw));

    public float ToFloat() => Raw / (float)OneRaw;
    public int FloorToInt() => (int)(Raw >> FractionBits);
    public int RoundToInt() => (int)((Raw + OneRaw / 2) >> FractionBits);

    public static Fix operator +(Fix a, Fix b) => new(a.Raw + b.Raw);
    public static Fix operator -(Fix a, Fix b) => new(a.Raw - b.Raw);
    public static Fix operator -(Fix a) => new(-a.Raw);
    // Multiplication and division are exact in 128 bits. Operands that fit 64-bit arithmetic (all game values in
    // practice) take a fast path with bit-identical results: |a|, |b| < 2^31 cannot overflow a long product, and the
    // arithmetic shift and truncating division match Int128's.
    public static Fix operator *(Fix a, Fix b)
    {
        long x = a.Raw, y = b.Raw;
        if ((ulong)(x + int.MaxValue) <= 2UL * int.MaxValue && (ulong)(y + int.MaxValue) <= 2UL * int.MaxValue)
            return new((x * y) >> FractionBits);
        return new((long)(((Int128)x * y) >> FractionBits));
    }

    public static Fix operator /(Fix a, Fix b)
    {
        var x = a.Raw;
        if ((ulong)(x + (1L << 46)) < 1UL << 47)
            return new((x << FractionBits) / b.Raw);
        return new((long)(((Int128)x << FractionBits) / b.Raw));
    }

    /// <summary>The 128-bit reference of <see cref="op_Multiply(Fix, Fix)"/> (tests).</summary>
    public static Fix MultiplyReference(Fix a, Fix b) => new((long)(((Int128)a.Raw * b.Raw) >> FractionBits));

    /// <summary>The 128-bit reference of <see cref="op_Division(Fix, Fix)"/> (tests).</summary>
    public static Fix DivideReference(Fix a, Fix b) => new((long)(((Int128)a.Raw << FractionBits) / b.Raw));
    public static Fix operator *(Fix a, int b) => new(a.Raw * b);
    public static Fix operator /(Fix a, int b) => new(a.Raw / b);

    public static bool operator <(Fix a, Fix b) => a.Raw < b.Raw;
    public static bool operator >(Fix a, Fix b) => a.Raw > b.Raw;
    public static bool operator <=(Fix a, Fix b) => a.Raw <= b.Raw;
    public static bool operator >=(Fix a, Fix b) => a.Raw >= b.Raw;
    public static bool operator ==(Fix a, Fix b) => a.Raw == b.Raw;
    public static bool operator !=(Fix a, Fix b) => a.Raw != b.Raw;

    public static Fix Abs(Fix a) => new(System.Math.Abs(a.Raw));
    public static Fix Min(Fix a, Fix b) => a.Raw <= b.Raw ? a : b;
    public static Fix Max(Fix a, Fix b) => a.Raw >= b.Raw ? a : b;
    public static Fix Clamp(Fix v, Fix min, Fix max) => Min(Max(v, min), max);

    /// <summary>Integer square root on the raw value (exact, deterministic): floor(sqrt(raw * 2^16)).</summary>
    public static Fix Sqrt(Fix a)
    {
        if (a.Raw <= 0)
            return Zero;
        if (a.Raw < 1L << 46)
        {
            // Fast path: a floating-point estimate corrected to the exact integer floor, so the result is the same as
            // the integer Newton iteration below on every machine.
            var m = (ulong)a.Raw << FractionBits; // < 2^62
            var r = (ulong)System.Math.Sqrt(m);
            while (r * r > m)
                r--;
            while ((r + 1) * (r + 1) <= m)
                r++;
            return new((long)r);
        }

        return SqrtReference(a);
    }

    /// <summary>The integer Newton square root (reference for <see cref="Sqrt"/>, used for very large values).</summary>
    public static Fix SqrtReference(Fix a)
    {
        if (a.Raw <= 0)
            return Zero;
        // sqrt(raw / 2^16) * 2^16 = sqrt(raw * 2^16)
        var n = (UInt128)(ulong)a.Raw << FractionBits;
        UInt128 x = n, y = (x + 1) >> 1;
        while (y < x)
        {
            x = y;
            y = (x + n / x) >> 1;
        }

        return new((long)x);
    }

    public bool Equals(Fix other) => Raw == other.Raw;
    public override bool Equals(object? obj) => obj is Fix f && Equals(f);
    public override int GetHashCode() => Raw.GetHashCode();
    public int CompareTo(Fix other) => Raw.CompareTo(other.Raw);
    public override string ToString() => ToFloat().ToString("0.####", CultureInfo.InvariantCulture);
}
