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

    private static readonly Climate[] AllClimates =
        [Climate.Winter, Climate.EarlySpring, Climate.Spring, Climate.Summer, Climate.Desert, Climate.Volcanic, Climate.LavaPits];

    private static Climate OnGameClock(string name) => AllClimates.Single(c => c.Name == name).OnGameClock();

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

    // The climates with a night glow (volcanic, lava pits) add it to the ambient light as the sun goes, while the factor rises back
    // to 1, so by this measure their evening brightens a little before it is gone: by up to about 15 % and 35 % (measured at the last
    // sun height before the moon, -1°); the bounds leave a little room. The others do not brighten by more than 5 %.
    [Theory]
    [InlineData("winter", 1.05f)]
    [InlineData("early spring", 1.05f)]
    [InlineData("spring", 1.05f)]
    [InlineData("summer", 1.05f)]
    [InlineData("desert", 1.05f)]
    [InlineData("volcanic", 1.2f)]
    [InlineData("lava pits", 1.4f)]
    public void Flat_ground_does_not_brighten_from_noon_to_dusk(string climateName, float bound)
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
            Assert.True(light <= lowest * bound, $"{light:0.000} at {hour:0.00} h ({day.SunElevation:0.0}°) after {lowest:0.000}");
            lowest = Mathf.Min(lowest, light);
        }

        Assert.True(samples > 50, $"{samples} samples");
        Assert.True(lowest < noon * 0.7f, $"dusk {lowest:0.000}, noon {noon:0.000}"); // the trigger: the evening does get darker
    }

    // The brightness fitted to the paired captures with the original (#106, docs/roadmap/rendering.md): the flat ground's light at
    // the four moments, on the game's clock. The tolerance is the capture pairs' own.
    [Theory]
    [InlineData("summer", 12f, 59.7f, 0.453f)] // grass and sand at noon
    [InlineData("summer", 17f, 22.8f, 0.321f)] // 17:00 on grass and sand
    [InlineData("winter", 11f + 40f / 60f, 27.9f, 0.414f)] // snow at 11:40, where the pair was taken (the node at 28.9° is 12:00)
    [InlineData("winter", 17f, 11f, 0.240f)] // 17:00 on snow
    public void Flat_ground_is_as_bright_as_fitted(string climateName, float hour, float elevation, float expected)
    {
        var climate = OnGameClock(climateName);
        var day = DayCycle.Sample(hour, climate);
        Assert.Equal(elevation, day.SunElevation, 0.1f); // the trigger: the moment is the one fitted
        Assert.InRange(FlatLight(day), expected * 0.95f, expected * 1.05f);
    }

    // Winter's noon sun (30°) is between the clouds' easing (10° and 45°), summer's (62°) above it: half of the factors at most.
    [Theory]
    [InlineData("winter", 0.5f)]
    [InlineData("winter", 1f)]
    [InlineData("summer", 0.5f)]
    [InlineData("summer", 1f)]
    public void Clouds_take_the_day_factors_back_by_the_cover_and_the_sun_height(string climateName, float cover)
    {
        var climate = OnGameClock(climateName);
        DayCycle.DayLevelNode[] nodes = [new(20f, 1f, 1f), new(25f, 0.4f, 0f)]; // distinct, and a factor of 0 must recover too
        var day = DayCycle.Sample(climate.NoonHour, climate, nodes);
        var plain = DayCycle.Sample(climate.NoonHour, climate, []);
        Assert.Equal(0.4f, day.SunFactor, 5); // the trigger: the nodes act at noon
        Assert.Equal(0f, day.FillFactor);

        AssertSame(DayCycle.UnderClouds(day, 0f), day, climate.NoonHour);

        float ease; // how far the sun's height lets the clouds take the factors back: all of the half from 45°, 0.6 of it at winter's noon
        if (climateName == "summer")
            ease = 1f;
        else
        {
            ease = Mathf.SmoothStep(10f, 45f, day.SunElevation);
            Assert.InRange(ease, 0.55f, 0.65f);
        }

        var back = 0.5f * cover * ease;
        var overcast = DayCycle.UnderClouds(day, cover);
        Assert.Equal(0.4f + 0.6f * back, overcast.SunFactor, 5);
        Assert.Equal(back, overcast.FillFactor, 5);
        Assert.Equal(plain.LightEnergy * overcast.SunFactor, overcast.LightEnergy, 5);
        Assert.Equal(plain.AmbientEnergy * overcast.FillFactor, overcast.AmbientEnergy, 5);
        if (climateName == "summer")
            Assert.Equal(cover == 1f ? 0.5f : 0.25f, overcast.FillFactor, 5); // the plain half
    }

    // The clouds' easing does not lift a low sun's factors: nothing is taken back at 10° and below, next to nothing a degree above.
    // (What Apply does to the fill under a closed sky is not in this measure.)
    [Theory]
    [InlineData("winter", 17f, 11f)] // 17:00 on snow
    [InlineData("summer", 17.75f, 9.6f)]
    public void Cloud_easing_does_not_lift_a_low_suns_factors(string climateName, float hour, float elevation)
    {
        var climate = OnGameClock(climateName);
        var day = DayCycle.Sample(hour, climate);
        Assert.Equal(elevation, day.SunElevation, 0.1f);
        Assert.True(day.SunFactor < 0.6f && day.FillFactor < 0.6f, $"factors {day.SunFactor:0.00}, {day.FillFactor:0.00}"); // the trigger: the factors act

        var overcast = DayCycle.UnderClouds(day, 1f);
        Assert.True(overcast.SunFactor <= day.SunFactor + 0.01f, $"sun factor {overcast.SunFactor:0.000} after {day.SunFactor:0.000}");
        Assert.True(overcast.FillFactor <= day.FillFactor + 0.01f, $"fill factor {overcast.FillFactor:0.000} after {day.FillFactor:0.000}");
        Assert.True(FlatLight(overcast) <= FlatLight(day) * 1.01f, $"{FlatLight(overcast):0.000} after {FlatLight(day):0.000}");
        if (elevation <= 10f)
            AssertSame(overcast, day, hour);
    }

    // Distinct values: a fill factor, two sky shares, a flat colour and a sky that all differ.
    [Theory]
    [InlineData(0.55f, 0.305f)]
    [InlineData(0.3f, 0.52f)]
    public void The_sky_share_of_the_ambient_light_follows_the_fill_factor(float skyContribution, float factor)
    {
        const float flatColor = 0.7f, skyLight = 0.2f, energy = 1.3f; // the flat colour, the sky's light and the cycle's fill energy
        var (share, weight) = DayCycle.AmbientSky(skyContribution, factor);
        Assert.Equal(skyContribution * factor, share, 5);
        Assert.NotEqual(skyContribution, share, 2); // the trigger: the share moves

        // Godot's ambient light: the energy scales the flat colour only, the sky's share is added as it is.
        static float Mix(float flat, float sky, float skyShare, float flatEnergy) => flat * flatEnergy * (1f - skyShare) + sky * skyShare;
        var base0 = Mix(flatColor, skyLight, skyContribution, energy);
        Assert.Equal(factor * base0, Mix(flatColor, skyLight, share, energy * factor * weight), 5);
        Assert.NotEqual(base0, factor * base0, 2); // the factor does something

        var (unchangedShare, unchangedWeight) = DayCycle.AmbientSky(skyContribution, 1f);
        Assert.Equal(skyContribution, unchangedShare);
        Assert.Equal(1f, unchangedWeight, 5);
    }

    // The sRGB value of a linear light level (the standard transfer function, written out here and not taken from Godot).
    private static float Srgb(float linear) => linear <= 0.0031308f ? 12.92f * linear : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;

    // Distinct factors, and a storm and a flash that differ: each term of the brightness moves it on its own.
    [Theory]
    [InlineData(0.305f, 1f, 0f, 0f)] // noon on grass: the day's end alone
    [InlineData(0.52f, 1f, 0f, 0f)] // 17:00 on snow
    [InlineData(0.52f, 1f, 1f, 0f)] // the storm's share
    [InlineData(0.52f, 1f, 0f, 0.3f)] // lightning
    [InlineData(0.52f, 0.5f, 0.4f, 0.2f)] // dawn: the factor reaches half way
    public void Precipitation_by_day_follows_the_fill_factor_in_linear_light(float factor, float daylight, float storm, float flash)
    {
        var wantedDay = Srgb(factor);
        var wanted = (0.4f + (wantedDay - 0.4f) * daylight) * (1f - 0.25f * storm) + flash * 0.8f;
        Assert.Equal(wanted, DayCycle.PrecipitationBrightness(daylight, factor, storm, flash), 4);
        Assert.True(Mathf.Abs(wantedDay - factor) > 0.1f, $"{wantedDay:0.000} against {factor:0.000}"); // the trigger: sRGB differs from the factor itself
        Assert.True(wantedDay < 0.9f, $"{wantedDay:0.000}"); // and the factor lowers the day's end
    }

    [Theory]
    [InlineData(0f, 0f, 0f)]
    [InlineData(0.3f, 0f, 0f)]
    [InlineData(0.6f, 0.5f, 0f)]
    [InlineData(1f, 1f, 0.25f)]
    public void Precipitation_without_a_day_factor_is_as_it_was(float daylight, float storm, float flash)
    {
        var before = Mathf.Lerp(0.4f, 1f, daylight) * Mathf.Lerp(1f, 0.75f, storm) + flash * 0.8f; // the line Apply had before the factor
        Assert.Equal(before, DayCycle.PrecipitationBrightness(daylight, 1f, storm, flash), 5);
    }

    [Theory]
    [InlineData(0.1f)] // a factor that would take the day's end under the night's floor
    [InlineData(0f)]
    public void Precipitation_by_day_is_not_darker_than_at_night(float factor)
    {
        var night = DayCycle.PrecipitationBrightness(0f, factor, 0f, 0f);
        Assert.Equal(0.4f, night, 5);
        Assert.True(Srgb(factor) < 0.4f, $"{Srgb(factor):0.000}"); // the trigger: the factor alone would go under the floor
        Assert.Equal(night, DayCycle.PrecipitationBrightness(1f, factor, 0f, 0f), 5);
    }

    // The factors leave the cloud shadows alone and scale the light on the weather pass: sun and fill have distinct factors.
    [Theory]
    [MemberData(nameof(Climates))]
    public void Cloud_shadows_keep_their_strength_and_the_weather_pass_is_lit_with_the_day_factors(string climateName)
    {
        var climate = OnGameClock(climateName);
        DayCycle.DayLevelNode[] nodes = [new(20f, 1f, 1f), new(25f, 0.4f, 0.7f)];
        var day = DayCycle.Sample(climate.NoonHour, climate, nodes);
        var plain = DayCycle.Sample(climate.NoonHour, climate, []);
        Assert.Equal(0.4f, day.SunFactor, 5); // the trigger: the nodes act at noon

        Assert.Equal(DayCycle.CloudSunlight(plain), DayCycle.CloudSunlight(day), 5);
        Assert.True(DayCycle.CloudSunlight(day) > 0.5f, $"{DayCycle.CloudSunlight(day):0.000}");

        var sun = plain;
        sun.AmbientEnergy = 0f;
        var fill = plain;
        fill.LightEnergy = 0f;
        var wanted = DayCycle.WeatherLight(sun, 0.3f, 0f) * 0.4f + DayCycle.WeatherLight(fill, 0.3f, 0f) * 0.7f;
        var got = DayCycle.WeatherLight(day, 0.3f, 0f);
        Assert.Equal(wanted.R, got.R, 4);
        Assert.Equal(wanted.G, got.G, 4);
        Assert.Equal(wanted.B, got.B, 4);
    }

    [Fact]
    public void The_haze_is_dimmed_in_linear_light()
    {
        var haze = new Color(0.69f, 0.71f, 0.76f, 0.8f); // distinct channels and an alpha
        const float factor = 0.4f;
        var dimmed = DayCycle.Dim(haze, factor);

        // The light scales by the factor: what Godot linearises from the sRGB colour is the factor times the colour's.
        var wanted = haze.SrgbToLinear() * factor;
        var got = dimmed.SrgbToLinear();
        Assert.Equal(wanted.R, got.R, 4);
        Assert.Equal(wanted.G, got.G, 4);
        Assert.Equal(wanted.B, got.B, 4);
        Assert.Equal(haze.A, dimmed.A); // alpha is kept
        // The trigger: scaling the sRGB value would give another colour.
        Assert.True(Mathf.Abs(dimmed.G - haze.G * factor) > 0.1f, $"{dimmed.G:0.000} against {haze.G * factor:0.000}");

        Assert.Equal(haze, DayCycle.Dim(haze, 1f)); // a factor of 1 gives the colour back, as it is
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
