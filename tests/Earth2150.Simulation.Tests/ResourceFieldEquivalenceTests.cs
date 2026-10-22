using Earth2150.Simulation.Economy;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>The ring-only resource searches must match a scan of the whole square per ring (the original order).</summary>
public class ResourceFieldEquivalenceTests
{
    private static (int X, int Y)? ReferenceNearest(ResourceField field, int cx, int cy, int maxRadius, Func<(int X, int Y), bool>? skip)
    {
        for (var r = 0; r <= maxRadius; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    if (System.Math.Max(System.Math.Abs(dx), System.Math.Abs(dy)) == r && field[cx + dx, cy + dy] > 0 && (skip == null || !skip((cx + dx, cy + dy))))
                        return (cx + dx, cy + dy);
                }
            }
        }

        return null;
    }

    private static int ReferenceTake(int[] amounts, int width, int height, int cx, int cy, int radius, int amount)
    {
        var taken = 0;
        for (var r = 0; r <= radius && taken < amount; r++)
        {
            for (var dy = -r; dy <= r && taken < amount; dy++)
            {
                for (var dx = -r; dx <= r && taken < amount; dx++)
                {
                    if (System.Math.Max(System.Math.Abs(dx), System.Math.Abs(dy)) != r)
                        continue;
                    int x = cx + dx, y = cy + dy;
                    if ((uint)x >= (uint)width || (uint)y >= (uint)height)
                        continue;
                    var i = y * width + x;
                    var take = System.Math.Min(amounts[i], amount - taken);
                    amounts[i] -= take;
                    taken += take;
                }
            }
        }

        return taken;
    }

    [Theory]
    [InlineData(1, 0.02)]
    [InlineData(2, 0.2)]
    [InlineData(3, 0.001)]
    public void Searches_match_the_full_scan(int seed, double density)
    {
        var random = new Random(seed);
        const int width = 70, height = 50;
        var amounts = new int[width * height];
        for (var i = 0; i < amounts.Length; i++)
            amounts[i] = random.NextDouble() < density ? random.Next(1, 300) : 0;
        var reference = (int[])amounts.Clone();
        var field = new ResourceField(width, height, amounts);
        var skipped = new HashSet<(int, int)>();
        for (var i = 0; i < 2000; i++)
        {
            int cx = random.Next(-5, width + 5), cy = random.Next(-5, height + 5), radius = random.Next(0, 70);
            Func<(int X, int Y), bool> skip = c => skipped.Contains((c.X, c.Y));
            Assert.Equal(ReferenceNearest(new ResourceField(width, height, (int[])reference.Clone()), cx, cy, radius, skip), field.Nearest(cx, cy, radius, skip));
            Assert.Equal(ReferenceNearest(new ResourceField(width, height, (int[])reference.Clone()), cx, cy, radius, null), field.Nearest(cx, cy, radius));
            if (field.Nearest(cx, cy, radius) is { } found && random.Next(3) == 0)
                skipped.Add(found);
            var take = random.Next(1, 400);
            var takeRadius = random.Next(0, 6);
            Assert.Equal(ReferenceTake(reference, width, height, cx, cy, takeRadius, take), field.Take(cx, cy, takeRadius, take));
            Assert.Equal(reference, amounts);
        }
    }
}
