using Earth2150.Simulation.Math;
using Xunit;

namespace Earth2150.Simulation.Tests;

public class MathTests
{
    [Theory]
    [InlineData(2.5, 4.0, 10.0)]
    [InlineData(-1.25, 3.0, -3.75)]
    [InlineData(0.125, 1000.0, 125.0)]
    public void Multiplication_is_accurate(double a, double b, double expected) =>
        Assert.Equal(expected, (Fix.FromFloat(a) * Fix.FromFloat(b)).ToFloat(), 2);

    [Fact]
    public void Division_is_accurate() =>
        Assert.Equal(1.0 / 3.0, (Fix.One / Fix.FromInt(3)).ToFloat(), 4);

    [Theory]
    [InlineData(2.0)]
    [InlineData(16.0)]
    [InlineData(0.25)]
    [InlineData(12345.678)]
    public void Sqrt_is_accurate(double value) =>
        Assert.Equal(System.Math.Sqrt(value), Fix.Sqrt(Fix.FromFloat(value)).ToFloat(), 2);

    [Fact]
    public void Atan2_is_within_a_quarter_degree_everywhere()
    {
        for (var deg = 0; deg < 360; deg += 3)
        {
            var rad = deg * System.Math.PI / 180;
            var x = Fix.FromFloat(System.Math.Cos(rad) * 7.3);
            var y = Fix.FromFloat(System.Math.Sin(rad) * 7.3);
            var expected = (int)System.Math.Round(deg / 360.0 * BinaryAngle.FullTurn) & 0xFFFF;
            var error = System.Math.Abs(BinaryAngle.Delta(expected, BinaryAngle.Atan2(y, x)));
            Assert.True(error < 46, $"{deg}°: error {error} units"); // 46 units ≈ 0.25°
        }
    }

    [Fact]
    public void TurnTowards_takes_the_short_way()
    {
        Assert.Equal(65536 - 100, BinaryAngle.TurnTowards(0, 60000, 100));
        Assert.Equal(60000, BinaryAngle.TurnTowards(60100, 60000, 500));
    }
}
