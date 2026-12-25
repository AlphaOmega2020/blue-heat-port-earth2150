using Earth2150.Atmosphere;
using Godot;
using Xunit;

namespace Earth2150.Rendering.Tests;

/// <summary>
/// The day factors of the daylight (issue #106): factors on the sun's and the fill's energy, keyed on the sun's height, that
/// bring the day down to the original's, leave the night alone and ease under clouds. Run on the climates of the game's
/// clock, which every game uses.
/// </summary>
public class DayCycleTests
{
    private const float Step = 0.05f; // hours

    // Nodes far from 1, so a correction that leaks shows in every field it touches.
    private static readonly DayCycle.DayLevelNode[] TestNodes = [new(20f, 1f, 1f), new(30f, 1.3f, 0.8f), new(60f, 0.7f, 1.2f)];

    public static TheoryData<string> Climates => new() { "winter", "summer" };

    private static Climate OnGameClock(string name) => (name == "winter" ? Climate.Winter : Climate.Summer).OnGameClock();

    [Theory]
    [MemberData(nameof(Climates))]
    public void Day_factors_change_nothing_at_night(string climateName)
    {
        var climate = OnGameClock(climateName);
        int night = 0, changedByDay = 0;
        for (var hour = 0f; hour < 24f; hour += Step)
        {
            var day = DayCycle.Sample(hour, climate);
            var plain = DayCycle.Sample(hour, climate, []);
            if (day.SunElevation > -4f)
            {
                if (day.LightEnergy != plain.LightEnergy && day.AmbientEnergy != plain.AmbientEnergy)
                    changedByDay++;
                continue;
            }

            night++;
            AssertSame(day, plain, hour);
        }

        // The sample holds hours on both sides, and the factors do act by day.
        Assert.True(night > 100, $"{night} samples at night");
        Assert.True(changedByDay > 100, $"{changedByDay} samples changed by day");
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
    public void Day_factors_are_interpolated_on_the_sun_height_between_two_nodes(string climateName, int span, float targetElevation)
    {
        var climate = OnGameClock(climateName);
        var hour = climate.SunriseHour;
        while (hour <= climate.NoonHour && DayCycle.Sun(hour, climate).Elevation < targetElevation)
            hour += Step;
        Assert.True(hour <= climate.NoonHour, $"the sun of {climateName} does not reach {targetElevation}° by noon");
        var day = DayCycle.Sample(hour, climate, TestNodes);
        var plain = DayCycle.Sample(hour, climate, []);

        DayCycle.DayLevelNode a = TestNodes[span - 1], b = TestNodes[span];
        Assert.InRange(day.SunElevation, a.Elevation + 2f, b.Elevation - 2f); // strictly between the nodes
        var t = (day.SunElevation - a.Elevation) / (b.Elevation - a.Elevation);
        var sun = a.Sun + (b.Sun - a.Sun) * t;
        var fill = a.Fill + (b.Fill - a.Fill) * t;
        Assert.NotEqual(sun, fill, 3); // distinct, so a swapped pair fails
        Assert.NotEqual(a.Sun, sun, 3); // not a node's value either
        Assert.NotEqual(b.Sun, sun, 3);
        Assert.NotEqual(a.Fill, fill, 3);
        Assert.NotEqual(b.Fill, fill, 3);

        Assert.Equal(sun, day.SunFactor, 4);
        Assert.Equal(fill, day.FillFactor, 4);
        Assert.Equal(plain.LightEnergy, day.PlainSun);
        Assert.Equal(plain.AmbientEnergy, day.PlainFill);
        Assert.Equal(plain.LightEnergy * day.SunFactor, day.LightEnergy, 5);
        Assert.Equal(plain.AmbientEnergy * day.FillFactor, day.AmbientEnergy, 5);
    }

    // Light on flat ground: sun and flat fill as linear luminance, times the exposure (the sky's share follows the fill).
    private static float FlatLight(Daylight day) =>
        (day.LightColor.SrgbToLinear().Luminance * day.LightEnergy * Mathf.Max(-day.LightDirection.Y, 0f)
         + day.AmbientColor.SrgbToLinear().Luminance * day.AmbientEnergy) * day.Exposure;

    [Theory]
    [MemberData(nameof(Climates))]
    public void Flat_ground_does_not_brighten_from_noon_to_dusk(string climateName)
    {
        var climate = OnGameClock(climateName);
        var noon = FlatLight(DayCycle.Sample(climate.NoonHour, climate));
        var lowest = noon;
        var samples = 0;
        for (var hour = climate.NoonHour; hour < 24f; hour += Step)
        {
            var day = DayCycle.Sample(hour, climate);
            if (day.SunElevation < -2f)
                break; // the moon takes over
            samples++;
            var light = FlatLight(day);
            Assert.True(light <= lowest * 1.05f, $"{light:0.000} at {hour:0.00} h ({day.SunElevation:0.0}°) after {lowest:0.000}");
            lowest = Mathf.Min(lowest, light);
        }

        Assert.True(samples > 50, $"{samples} samples");
        Assert.True(lowest < noon * 0.7f, $"dusk {lowest:0.000}, noon {noon:0.000}"); // the trigger: the evening does get darker
    }

    [Theory]
    [MemberData(nameof(Climates))]
    public void Clouds_take_half_of_the_day_factors_back(string climateName)
    {
        var climate = OnGameClock(climateName);
        DayCycle.DayLevelNode[] nodes = [new(20f, 1f, 1f), new(25f, 0.4f, 0f)]; // distinct, and a factor of 0 must recover too
        var day = DayCycle.Sample(climate.NoonHour, climate, nodes);
        var plain = DayCycle.Sample(climate.NoonHour, climate, []);
        Assert.Equal(0.4f, day.SunFactor, 5); // the trigger: the nodes act at noon
        Assert.Equal(0f, day.FillFactor);

        AssertSame(DayCycle.UnderClouds(day, 0f), day, climate.NoonHour);

        var overcast = DayCycle.UnderClouds(day, 1f);
        Assert.Equal(0.7f, overcast.SunFactor, 5);
        Assert.Equal(0.5f, overcast.FillFactor, 5);
        Assert.Equal(plain.LightEnergy * 0.7f, overcast.LightEnergy, 5);
        Assert.Equal(plain.AmbientEnergy * 0.5f, overcast.AmbientEnergy, 5);
    }

    [Theory]
    [MemberData(nameof(Climates))]
    public void Above_the_last_node_the_sun_and_the_fill_keep_the_last_nodes_factors(string climateName)
    {
        var climate = OnGameClock(climateName);
        DayCycle.DayLevelNode[] nodes = [new(20f, 1f, 1f), new(25f, 1.4f, 0.6f)]; // the sun's and the fill's factor differ
        var day = DayCycle.Sample(climate.NoonHour, climate, nodes);
        Assert.True(day.SunElevation > nodes[^1].Elevation, $"{day.SunElevation:0.0}° at noon"); // the trigger: above the last node
        Assert.Equal(1.4f, day.SunFactor, 5);
        Assert.Equal(0.6f, day.FillFactor, 5);
    }
}
