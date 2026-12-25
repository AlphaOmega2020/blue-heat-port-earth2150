using Earth2150.Atmosphere;
using Xunit;

namespace Earth2150.Rendering.Tests;

/// <summary>
/// The clear-day correction of the daylight (issue #106): factors on the sun's and the fill's energy, keyed on the sun's
/// height, that leave dawn, dusk and night alone and fade out under clouds. Run on the climates of the game's clock,
/// which every game uses.
/// </summary>
public class DayCycleTests
{
    private const float Step = 0.05f; // hours

    // Nodes far from 1, so a correction that leaks shows in every field it touches.
    private static readonly DayCycle.ClearDayNode[] TestNodes = [new(20f, 1f, 1f), new(30f, 1.3f, 0.8f), new(60f, 0.7f, 1.2f)];

    public static TheoryData<string> Climates => new() { "winter", "summer" };

    private static Climate OnGameClock(string name) => (name == "winter" ? Climate.Winter : Climate.Summer).OnGameClock();

    [Theory]
    [MemberData(nameof(Climates))]
    public void Clear_day_correction_changes_nothing_up_to_20_degrees(string climateName)
    {
        var climate = OnGameClock(climateName);
        int low = 0, changedAbove = 0;
        for (var hour = 0f; hour < 24f; hour += Step)
        {
            var corrected = DayCycle.Sample(hour, climate, TestNodes);
            var plain = DayCycle.Sample(hour, climate, []);
            if (corrected.SunElevation > 20f)
            {
                if (corrected.LightEnergy != plain.LightEnergy || corrected.AmbientEnergy != plain.AmbientEnergy)
                    changedAbove++;
                continue;
            }

            low++;
            AssertSame(corrected, plain, hour);
            AssertSame(DayCycle.Sample(hour, climate), plain, hour); // the production table too
        }

        // The sample holds hours on both sides of 20°, and the test nodes do change the light above it.
        Assert.True(low > 100, $"{low} samples up to 20°");
        Assert.True(changedAbove > 0, "the test nodes changed nothing above 20°");
    }

    private static void AssertSame(Daylight corrected, Daylight plain, float hour)
    {
        foreach (var field in typeof(Daylight).GetFields())
            Assert.True(Equals(field.GetValue(corrected), field.GetValue(plain)),
                $"{field.Name} at {hour:0.00} h ({corrected.SunElevation:0.0}°): {field.GetValue(corrected)} instead of {field.GetValue(plain)}");
    }

    // The span: the sun's height falls between TestNodes[span - 1] and TestNodes[span], where each factor is linear.
    [Theory]
    [InlineData("winter", 1, 25f)]
    [InlineData("summer", 2, 40f)]
    public void Clear_day_factors_are_interpolated_on_the_sun_height_between_two_nodes(string climateName, int span, float targetElevation)
    {
        var climate = OnGameClock(climateName);
        var hour = climate.SunriseHour;
        while (hour <= climate.NoonHour && DayCycle.Sun(hour, climate).Elevation < targetElevation)
            hour += Step;
        Assert.True(hour <= climate.NoonHour, $"the sun of {climateName} does not reach {targetElevation}° by noon");
        var day = DayCycle.Sample(hour, climate, TestNodes);
        var plain = DayCycle.Sample(hour, climate, []);

        DayCycle.ClearDayNode a = TestNodes[span - 1], b = TestNodes[span];
        Assert.InRange(day.SunElevation, a.Elevation + 2f, b.Elevation - 2f); // strictly between the nodes
        var t = (day.SunElevation - a.Elevation) / (b.Elevation - a.Elevation);
        var sun = a.Sun + (b.Sun - a.Sun) * t;
        var fill = a.Fill + (b.Fill - a.Fill) * t;
        Assert.NotEqual(sun, fill, 3); // distinct, so a swapped pair fails
        Assert.NotEqual(a.Sun, sun, 3); // not a node's value either
        Assert.NotEqual(b.Sun, sun, 3);
        Assert.NotEqual(a.Fill, fill, 3);
        Assert.NotEqual(b.Fill, fill, 3);

        Assert.Equal(sun, day.ClearSun, 4);
        Assert.Equal(fill, day.ClearFill, 4);
        Assert.Equal(plain.LightEnergy, day.PlainSun);
        Assert.Equal(plain.AmbientEnergy, day.PlainFill);
        Assert.Equal(plain.LightEnergy * day.ClearSun, day.LightEnergy, 5);
        Assert.Equal(plain.AmbientEnergy * day.ClearFill, day.AmbientEnergy, 5);
    }

    [Theory]
    [MemberData(nameof(Climates))]
    public void Sun_energy_does_not_fall_between_20_and_30_degrees(string climateName)
    {
        var climate = OnGameClock(climateName);
        var samples = 0;
        var previous = float.NaN;
        for (var hour = climate.SunriseHour; hour <= climate.NoonHour; hour += Step)
        {
            var day = DayCycle.Sample(hour, climate);
            if (day.SunElevation is < 20f or > 30f)
                continue;
            samples++;
            Assert.False(day.LightEnergy < previous, $"sun energy falls to {day.LightEnergy:R} from {previous:R} at {hour:0.00} h ({day.SunElevation:0.0}°)");
            previous = day.LightEnergy;
        }

        Assert.True(samples >= 2, $"{samples} samples between 20° and 30°");
    }

    [Theory]
    [MemberData(nameof(Climates))]
    public void Overcast_takes_the_clear_day_correction_back_out(string climateName)
    {
        var climate = OnGameClock(climateName);
        var noon = climate.NoonHour;
        var day = DayCycle.Sample(noon, climate, TestNodes);
        var plain = DayCycle.Sample(noon, climate, []);
        Assert.True(day.SunElevation > 25f, $"{day.SunElevation:0.0}° at noon");
        Assert.NotEqual(plain.LightEnergy, day.LightEnergy); // the trigger: the nodes act at noon
        Assert.NotEqual(plain.AmbientEnergy, day.AmbientEnergy);

        var clear = DayCycle.UnderClouds(day, 0f);
        Assert.Equal(day.LightEnergy, clear.Sun);
        Assert.Equal(day.AmbientEnergy, clear.Fill);

        var overcast = DayCycle.UnderClouds(day, 1f);
        Assert.Equal(plain.LightEnergy, overcast.Sun, 5);
        Assert.Equal(plain.AmbientEnergy, overcast.Fill, 5);

        var half = DayCycle.UnderClouds(day, 0.5f); // halfway between the factor and 1
        Assert.Equal(plain.LightEnergy * (day.ClearSun + 1f) / 2f, half.Sun, 5);
        Assert.Equal(plain.AmbientEnergy * (day.ClearFill + 1f) / 2f, half.Fill, 5);
    }

    [Theory]
    [MemberData(nameof(Climates))]
    public void Above_the_last_node_the_sun_and_the_fill_keep_the_last_nodes_factors(string climateName)
    {
        var climate = OnGameClock(climateName);
        DayCycle.ClearDayNode[] nodes = [new(20f, 1f, 1f), new(25f, 1.4f, 0.6f)]; // the sun's and the fill's factor differ
        var day = DayCycle.Sample(climate.NoonHour, climate, nodes);
        Assert.True(day.SunElevation > nodes[^1].Elevation, $"{day.SunElevation:0.0}° at noon"); // the trigger: above the last node
        Assert.Equal(1.4f, day.ClearSun, 5);
        Assert.Equal(0.6f, day.ClearFill, 5);
    }

    [Fact]
    public void Overcast_gives_the_light_back_even_where_a_factor_is_zero()
    {
        var climate = OnGameClock("summer");
        DayCycle.ClearDayNode[] zero = [new(20f, 1f, 1f), new(25f, 0f, 0f)];
        var noon = climate.NoonHour;
        var day = DayCycle.Sample(noon, climate, zero);
        var plain = DayCycle.Sample(noon, climate, []);
        Assert.Equal(0f, day.LightEnergy); // the trigger: the factors are 0 above the last node
        Assert.Equal(0f, day.AmbientEnergy);

        var overcast = DayCycle.UnderClouds(day, 1f);
        Assert.Equal(plain.LightEnergy, overcast.Sun, 5);
        Assert.Equal(plain.AmbientEnergy, overcast.Fill, 5);
    }
}
