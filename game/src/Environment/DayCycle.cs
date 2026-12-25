using Godot;

namespace Earth2150.Atmosphere;

/// <summary>Lighting of one moment: what <see cref="EnvironmentController"/> applies to the sun, sky, ambient light and fog.</summary>
public struct Daylight
{
    /// <summary>Sun elevation in degrees (negative at night); grading and lights key on it.</summary>
    public float SunElevation;
    /// <summary>Direction the main light travels (sun by day, moon by night), Godot space.</summary>
    public Vector3 LightDirection;
    public Color LightColor;
    public float LightEnergy;
    public Color SkyTop, SkyHorizon, GroundHorizon, GroundBottom;
    public Color AmbientColor;
    public float AmbientEnergy;
    /// <summary>The sun's and the fill's energy before the day factors (<see cref="LightEnergy"/> and <see cref="AmbientEnergy"/> without them).</summary>
    public float PlainSun, PlainFill;
    public Color FogColor;
    public float FogDensity;
    public float FogSunScatter;
    public float Exposure;
    public float Saturation;
    /// <summary>0 by day, 1 at night: unit and building lights follow it.</summary>
    public float Night;
    /// <summary>
    /// The day factors already in <see cref="LightEnergy"/> and <see cref="AmbientEnergy"/> (1 once the sun is 4 degrees down). The fill's
    /// also belongs on the sky's share of the ambient light, which the environment's ambient light energy does not scale (<see cref="EnvironmentController"/>).
    /// </summary>
    public float SunFactor, FillFactor;
}

/// <summary>
/// Sun and moon path and the colour grading through dawn, day, dusk and night. Grading keys on the sun's elevation
/// rather than the clock, so every climate gets the same look at the same sun height. Nights are moonlit and lifted
/// by exposure so units and terrain stay readable.
/// </summary>
public static class DayCycle
{
    private const float NightDepth = 38f; // lowest sun elevation, at midnight
    private const float MinLightElevation = 7f; // keeps grazing light (and its shadows) usable at sunrise/sunset
    private const float NoonEnergy = 1.4f;
    private const float MoonEnergy = 0.3f;
    private static readonly Color MoonColor = new(0.6f, 0.71f, 1f);

    private readonly record struct Grade(float Elevation, Color SkyTop, Color SkyHorizon, Color Ambient, float AmbientEnergy, Color Fog,
        float Exposure, float Saturation);

    // Elevation-keyed grading. Daytime keeps the original's sky and fog colours but trades some flat ambient fill for
    // direct sun, so bright sand and snow keep their contrast at midday instead of washing out.
    private static readonly Grade[] Grades =
    [
        new(-20f, new(0.008f, 0.014f, 0.04f), new(0.03f, 0.045f, 0.09f), new(0.38f, 0.48f, 0.82f), 0.34f, new(0.045f, 0.06f, 0.11f), 1.45f, 0.7f),
        new(-10f, new(0.018f, 0.032f, 0.085f), new(0.08f, 0.09f, 0.17f), new(0.42f, 0.48f, 0.78f), 0.4f, new(0.08f, 0.09f, 0.16f), 1.5f, 0.74f),
        new(-4f, new(0.07f, 0.11f, 0.27f), new(0.4f, 0.3f, 0.37f), new(0.56f, 0.52f, 0.72f), 0.52f, new(0.26f, 0.23f, 0.31f), 1.45f, 0.86f),
        new(1f, new(0.19f, 0.28f, 0.5f), new(0.98f, 0.55f, 0.32f), new(0.8f, 0.62f, 0.55f), 0.5f, new(0.74f, 0.52f, 0.4f), 1.22f, 1f),
        new(8f, new(0.26f, 0.39f, 0.63f), new(0.92f, 0.73f, 0.56f), new(0.9f, 0.8f, 0.72f), 0.52f, new(0.76f, 0.68f, 0.6f), 1.08f, 1.04f),
        new(20f, new(0.31f, 0.45f, 0.65f), new(0.75f, 0.75f, 0.76f), new(0.94f, 0.96f, 1f), 0.52f, new(0.69f, 0.71f, 0.76f), 1.0f, 1.05f),
        new(45f, new(0.32f, 0.45f, 0.62f), new(0.72f, 0.74f, 0.76f), new(0.92f, 0.95f, 1f), 0.5f, new(0.68f, 0.72f, 0.78f), 0.97f, 1.06f),
    ];

    private static readonly (float Elevation, Color Color)[] SunColors =
    [
        (-2f, new(1f, 0.34f, 0.14f)),
        (3f, new(1f, 0.5f, 0.26f)),
        (10f, new(1f, 0.73f, 0.5f)),
        (22f, new(1f, 0.89f, 0.77f)),
        (40f, new(1f, 0.95f, 0.88f)),
        (60f, new(1f, 0.96f, 0.9f)),
    ];

    /// <summary>A sun-height node of the day factors: factors on the sun's and the fill's energy.</summary>
    internal readonly record struct DayLevelNode(float Elevation, float Sun, float Fill);

    // The day's brightness against the original (#106). The original lights its ground per vertex with
    // clamp(Diffuse + Ambient * max(0, N.L)) per channel: 0x60A630 takes N.L from the height map (times a per-cell factor
    // that is 1 on open ground in clear weather) and 0x5BC310 adds local light, clamps and scales by the cell's visibility.
    // Its static meshes (0x5B9EF0) and edge-grid arrows (0x615A90) use the same formula. The table it names "Ambient" is
    // the sun's part, "Diffuse" the fill. Both run over 516 steps a day (0x5CFF70); at noon (key 3) they are
    // (0.75, 0.75, 0.6) and 0.35 grey, the sun's path is the same in every season, and no level overrides them (the .lgh
    // file 0x5CE270 reads next to the tile set is in no archive of the Steam install). The port's sun height depends on the
    // climate, so the factors are keyed on the elevation and fitted on paired captures (docs/roadmap/rendering.md "daylight
    // against the original"). Sun and fill share a factor: scaling all of the light alike keeps the hue, and on lit surfaces
    // it equals a lower exposure, without dimming what glows by itself. The low sun on snow stays above the original's,
    // because the port's nights are lifted on purpose and the evening should not sink far below the night after it.
    private static readonly DayLevelNode[] DayLevel =
    [
        new(-4f, 1f, 1f), // from here down the night stays as it was
        new(3f, 0.76f, 0.76f), // eases the evening into the lifted night
        new(11f, 0.52f, 0.52f), // 17:00 on snow (_Skirmish16, winter), held above the original's
        new(22.8f, 0.42f, 0.42f), // 17:00 on grass and sand (_Skirmish8, summer)
        new(28.9f, 0.49f, 0.49f), // noon on snow, fitted on the 11:40 pair (27.9°, factor 0.479)
        new(45f, 0.35f, 0.35f), // level with noon: the sun's energy is full from here up
        new(59.7f, 0.305f, 0.305f), // noon on grass and sand
    ];

    /// <summary>Sun elevation (degrees) and compass azimuth (degrees, 0 north, 90 east) at a clock time.</summary>
    public static (float Elevation, float Azimuth) Sun(float hour, Climate climate)
    {
        hour = Mathf.PosMod(hour, 24f);
        var dayLength = climate.SunsetHour - climate.SunriseHour;
        var sinceSunrise = Mathf.PosMod(hour - climate.SunriseHour, 24f);
        if (sinceSunrise <= dayLength)
        {
            var f = sinceSunrise / dayLength;
            return (climate.NoonElevation * Mathf.Sin(Mathf.Pi * f), 90f + 180f * f);
        }

        var g = (sinceSunrise - dayLength) / (24f - dayLength);
        return (-NightDepth * Mathf.Sin(Mathf.Pi * g), 270f + 180f * g);
    }

    /// <summary>Unit vector from the ground towards a sky position (Godot: north = -Z, east = +X).</summary>
    public static Vector3 SkyDirection(float elevationDegrees, float azimuthDegrees)
    {
        float el = Mathf.DegToRad(elevationDegrees), az = Mathf.DegToRad(azimuthDegrees);
        return new Vector3(Mathf.Sin(az) * Mathf.Cos(el), Mathf.Sin(el), -Mathf.Cos(az) * Mathf.Cos(el));
    }

    public static Daylight Sample(float hour, Climate climate) => Sample(hour, climate, DayLevel);

    /// <summary>The moment's lighting with the day-factor nodes <paramref name="levels"/> (tests pass their own).</summary>
    internal static Daylight Sample(float hour, Climate climate, ReadOnlySpan<DayLevelNode> levels)
    {
        var (elevation, azimuth) = Sun(hour, climate);
        var result = new Daylight { SunElevation = elevation };

        // One shadowed directional light plays both sun and moon: it fades out around sunset (-2..10 degrees),
        // turns around while dark, and fades in as the moon from -2 down to -9 degrees.
        var sunWeight = Mathf.SmoothStep(-2f, 12f, elevation);
        if (elevation > -2f)
        {
            var direction = SkyDirection(Mathf.Max(elevation, MinLightElevation), azimuth);
            result.LightDirection = -direction;
            result.LightEnergy = NoonEnergy * sunWeight * (0.55f + 0.45f * Mathf.SmoothStep(10f, 45f, elevation));
            result.LightColor = Ramp(SunColors, elevation) * climate.SunTint;
        }
        else
        {
            // The moon runs opposite the sun, 25..55 degrees high through the night.
            var night = Mathf.Clamp(-elevation / NightDepth, 0f, 1f);
            var moon = SkyDirection(25f + 30f * night, azimuth + 180f);
            result.LightDirection = -moon;
            result.LightEnergy = MoonEnergy * (1f - Mathf.SmoothStep(-9f, -2f, elevation));
            result.LightColor = MoonColor;
        }

        var grade = Interpolate(elevation);
        result.SkyTop = grade.SkyTop * climate.SkyTint;
        result.SkyHorizon = grade.SkyHorizon * climate.SkyTint;
        // The sky's lower half is what the camera sees beyond the map edge: keep it near black, like the original's
        // void around the map (upward-facing terrain takes its sky light from the upper half, so lighting is unaffected).
        result.GroundHorizon = grade.SkyHorizon * 0.08f;
        result.GroundBottom = new Color(0.012f, 0.012f, 0.014f);
        result.AmbientColor = grade.Ambient + climate.NightGlow * (1f - sunWeight);
        result.AmbientEnergy = grade.AmbientEnergy;
        result.FogColor = grade.Fog * climate.SkyTint;
        result.FogDensity = 0.0012f + climate.Haze;
        result.FogSunScatter = 0.25f * Mathf.SmoothStep(-3f, 2f, elevation) * (1f - Mathf.SmoothStep(8f, 25f, elevation));
        result.Exposure = grade.Exposure;
        result.Saturation = grade.Saturation * climate.Saturation;
        result.Night = 1f - Mathf.SmoothStep(-5f, 7f, elevation);

        (result.PlainSun, result.PlainFill) = (result.LightEnergy, result.AmbientEnergy);
        (result.SunFactor, result.FillFactor) = DayFactors(levels, elevation);
        result.LightEnergy *= result.SunFactor;
        result.AmbientEnergy *= result.FillFactor;
        return result;
    }

    private static Grade Interpolate(float elevation)
    {
        if (elevation <= Grades[0].Elevation)
            return Grades[0];
        for (var i = 1; i < Grades.Length; i++)
        {
            if (elevation > Grades[i].Elevation)
                continue;
            Grade a = Grades[i - 1], b = Grades[i];
            var t = Mathf.SmoothStep(0f, 1f, (elevation - a.Elevation) / (b.Elevation - a.Elevation));
            return new Grade(elevation, a.SkyTop.Lerp(b.SkyTop, t), a.SkyHorizon.Lerp(b.SkyHorizon, t), a.Ambient.Lerp(b.Ambient, t),
                Mathf.Lerp(a.AmbientEnergy, b.AmbientEnergy, t), a.Fog.Lerp(b.Fog, t), Mathf.Lerp(a.Exposure, b.Exposure, t),
                Mathf.Lerp(a.Saturation, b.Saturation, t));
        }

        return Grades[^1];
    }

    /// <summary>
    /// The moment's lighting with the day factors eased as clouds close in and the sun stands high: as they are at
    /// <paramref name="overcast"/> 0, at most halfway back to 1 at 1 with a sun 45 degrees up or more, not eased at all at 10 degrees
    /// and below (so the easing never brightens a low sun's ground). The clouds already take most of the sun away, and with the full
    /// factors on top a rainy noon came out darker than the lifted night. A port decision, not measured against the original,
    /// whose clouds only darken (docs/formats/ECO.md).
    /// </summary>
    public static Daylight UnderClouds(Daylight day, float overcast)
    {
        var back = 0.5f * overcast * Mathf.SmoothStep(10f, 45f, day.SunElevation);
        day.SunFactor = Mathf.Lerp(day.SunFactor, 1f, back);
        day.FillFactor = Mathf.Lerp(day.FillFactor, 1f, back);
        day.LightEnergy = day.PlainSun * day.SunFactor;
        day.AmbientEnergy = day.PlainFill * day.FillFactor;
        return day;
    }

    /// <summary>
    /// A colour lit by the fill (the haze) with the day's fill factor: the factor scales the light, so it is applied in linear
    /// light (Godot linearises the fog's light colour), not on the sRGB value. A factor of 1 gives the colour back; alpha is kept.
    /// </summary>
    public static Color Dim(Color srgb, float factor)
    {
        if (factor == 1f)
            return srgb;
        var dimmed = (srgb.SrgbToLinear() * factor).LinearToSrgb();
        dimmed.A = srgb.A;
        return dimmed;
    }

    /// <summary>
    /// The ambient light's sky share and the weight of its energy for a fill factor, from the sky's share without it. The share falls
    /// with the factor, and the flat colour (the only part the energy scales) gets the weight it gains by that, so the whole fill
    /// follows the factor and keeps its hue: flat * energy * weight * (1 - share) + sky * share
    /// = factor * (flat * energy * (1 - skyContribution) + sky * skyContribution).
    /// </summary>
    public static (float SkyShare, float EnergyWeight) AmbientSky(float skyContribution, float fillFactor)
    {
        var share = skyContribution * fillFactor;
        return (share, (1f - skyContribution) / (1f - share));
    }

    /// <summary>The precipitation's brightness at night, and the least it has by day.</summary>
    private const float NightPrecipitation = 0.4f;

    /// <summary>
    /// The brightness of rain, snow, ash and dust (unshaded particles, so nothing lights them): <paramref name="daylight"/> (0..1)
    /// takes it from the night's floor to the day's, which is the fill factor in linear light (<see cref="Dim"/> on white: the
    /// tint is sRGB) and never under the floor, lowered by the storm and lifted by lightning. A factor of 1 gives the brightness
    /// the particles had before the day factors (1 by day).
    /// </summary>
    public static float PrecipitationBrightness(float daylight, float fillFactor, float storm, float flash)
    {
        var day = Mathf.Max(Dim(Colors.White, fillFactor).R, NightPrecipitation);
        return Mathf.Lerp(NightPrecipitation, day, daylight) * Mathf.Lerp(1f, 0.75f, storm) + flash * 0.8f;
    }

    /// <summary>
    /// How much direct light the cloud shadows have to take away (0..1): the sun before the day factors, because a shadow is a
    /// share of the light and not a brightness, so the shadows keep their strength (#106).
    /// </summary>
    public static float CloudSunlight(in Daylight day) =>
        Mathf.Clamp(day.PlainSun / 1.25f, 0f, 1f) * Mathf.SmoothStep(-2f, 8f, day.SunElevation + 6f * day.Night);

    /// <summary>The light on the weather pass's fog, dust and clouds: sun and fill with the day factors in them, and lightning.</summary>
    public static Color WeatherLight(in Daylight day, float overcast, float flash) =>
        day.LightColor * day.LightEnergy * Mathf.Max(Mathf.Sin(Mathf.DegToRad(day.SunElevation)), 0.1f) * (1f - 0.7f * overcast)
        + day.AmbientColor * day.AmbientEnergy * 0.9f + new Color(0.7f, 0.76f, 1f) * flash * 0.6f;

    /// <summary>Day factors at a sun height: (1, 1) up to the first node, linear between nodes, the last node above.</summary>
    private static (float Sun, float Fill) DayFactors(ReadOnlySpan<DayLevelNode> nodes, float elevation)
    {
        if (nodes.Length == 0 || elevation <= nodes[0].Elevation)
            return (1f, 1f);
        for (var i = 1; i < nodes.Length; i++)
        {
            if (elevation > nodes[i].Elevation)
                continue;
            DayLevelNode a = nodes[i - 1], b = nodes[i];
            var t = (elevation - a.Elevation) / (b.Elevation - a.Elevation);
            return (Mathf.Lerp(a.Sun, b.Sun, t), Mathf.Lerp(a.Fill, b.Fill, t));
        }

        return (nodes[^1].Sun, nodes[^1].Fill);
    }

    private static Color Ramp((float Elevation, Color Color)[] keys, float elevation)
    {
        if (elevation <= keys[0].Elevation)
            return keys[0].Color;
        for (var i = 1; i < keys.Length; i++)
        {
            if (elevation <= keys[i].Elevation)
                return keys[i - 1].Color.Lerp(keys[i].Color, (elevation - keys[i - 1].Elevation) / (keys[i].Elevation - keys[i - 1].Elevation));
        }

        return keys[^1].Color;
    }
}
