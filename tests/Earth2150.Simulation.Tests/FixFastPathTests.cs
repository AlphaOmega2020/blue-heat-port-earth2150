using Earth2150.Simulation.Math;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>The 64-bit fast paths of <see cref="Fix"/> must give bit-identical results to the 128-bit reference.</summary>
public class FixFastPathTests
{
    private static IEnumerable<long> Values()
    {
        var random = new Random(2150);
        long[] edges =
        [
            0, 1, -1, 2, -2, 3, 65535, 65536, 65537, -65536, int.MaxValue, int.MinValue, int.MaxValue - 1L, -(long)int.MaxValue,
            (long)int.MaxValue + 1, (1L << 46) - 1, 1L << 46, -(1L << 46), -(1L << 46) - 1, (1L << 47) + 5, 1L << 40, -(1L << 40),
            1L << 50, -(1L << 50), 1L << 62, long.MaxValue / 3,
        ];
        foreach (var e in edges)
            yield return e;
        for (var i = 0; i < 20000; i++)
        {
            // Mostly game-sized values (up to a few thousand cells), some anywhere in the range.
            var bits = random.Next(0, 4) == 0 ? random.Next(1, 63) : random.Next(1, 34);
            var v = random.NextInt64(0, 1L << bits);
            yield return random.Next(2) == 0 ? v : -v;
        }
    }

    [Fact]
    public void Multiplication_matches_the_128_bit_reference()
    {
        var values = Values().ToArray();
        for (var i = 0; i < values.Length; i++)
        {
            for (var j = i % 17; j < values.Length; j += 97)
            {
                Fix a = Fix.FromRaw(values[i]), b = Fix.FromRaw(values[j]);
                if (System.Math.Abs((double)values[i] * values[j]) / 65536 > 9e18)
                    continue; // the result itself would not fit (overflow is unspecified for both)
                Assert.Equal(Fix.MultiplyReference(a, b).Raw, (a * b).Raw);
            }
        }
    }

    [Fact]
    public void Division_matches_the_128_bit_reference()
    {
        var values = Values().ToArray();
        for (var i = 0; i < values.Length; i++)
        {
            for (var j = i % 13; j < values.Length; j += 89)
            {
                if (values[j] == 0 || System.Math.Abs((double)values[i] * 65536 / values[j]) > 9e18)
                    continue;
                Fix a = Fix.FromRaw(values[i]), b = Fix.FromRaw(values[j]);
                Assert.Equal(Fix.DivideReference(a, b).Raw, (a / b).Raw);
            }
        }
    }

    [Fact]
    public void Sqrt_matches_the_integer_newton_reference()
    {
        foreach (var v in Values())
        {
            var a = Fix.FromRaw(v);
            Assert.Equal(Fix.SqrtReference(a).Raw, Fix.Sqrt(a).Raw);
        }

        // Every perfect square and its neighbours in the fast range's low end, and around the fast/slow boundary.
        for (long r = 0; r < 3000; r++)
        {
            foreach (var raw in new[] { r * r, r * r + 1, r * r - 1, r * r * 65536, r * r * 65536 - 1 })
                Assert.Equal(Fix.SqrtReference(Fix.FromRaw(raw)).Raw, Fix.Sqrt(Fix.FromRaw(raw)).Raw);
        }

        for (var raw = (1L << 46) - 2000; raw < (1L << 46) + 2000; raw++)
            Assert.Equal(Fix.SqrtReference(Fix.FromRaw(raw)).Raw, Fix.Sqrt(Fix.FromRaw(raw)).Raw);
    }
}
