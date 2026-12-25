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
    /// <summary>The sun's and the fill's energy before the clear-day factors (<see cref="LightEnergy"/> and <see cref="AmbientEnergy"/> without them).</summary>
    public float PlainSun, PlainFill;
    public Color FogColor;
    public float FogDensity;
    public float FogSunScatter;
    public float Exposure;
    public float Saturation;
    /// <summary>0 by day, 1 at night: unit and building lights follow it.</summary>
    public float Night;
    /// <summary>
    /// Clear-day factors already in <see cref="LightEnergy"/> and <see cref="AmbientEnergy"/> (1 up to 20 degrees):
    /// <see cref="DayCycle.UnderClouds"/> fades them out as clouds close in, so overcast days stay as they were.
    /// </summary>
    public float ClearSun, ClearFill;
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

    /// <summary>A sun-height node of the clear-day correction: factors on the sun's and the fill's energy.</summary>
    internal readonly record struct ClearDayNode(float Elevation, float Sun, float Fill);

    // Clear-day brightness against the original (#106). The original lights its ground per vertex with
    // clamp(Diffuse + Ambient * max(0, N.L)) per channel: 0x60A630 takes N.L from the height map (times a per-cell factor
    // that is 1 on open ground in clear weather) and 0x5BC310 adds local light, clamps and scales by the cell's visibility.
    // Its static meshes (0x5B9EF0) and edge-grid arrows (0x615A90) use the same formula. The table it names "Ambient" is
    // the sun's part, "Diffuse" the fill. Both run over 516 steps a day (0x5CFF70); at noon (key 3) they are
    // (0.75, 0.75, 0.6) and 0.35 grey, the sun's path is the same in every season, and no level overrides them (the .lgh
    // file 0x5CE270 reads next to the tile set is in no archive of the Steam install). The port's sun height depends on the
    // climate, so the factors are keyed on the elevation, each node fitted on one measured pair (docs/roadmap/rendering.md
    // "Daylight against the original"); nothing changes up to 20 degrees. Every factor stays 1 until the pairs are measured.
    // The fill factor lowers the real fill by less than its value: AmbientLightEnergy scales only the flat ambient colour,
    // not the sky's share of the ambient light (EnvironmentController).
    private static readonly ClearDayNode[] ClearDay =
    [
        new(20f, 1f, 1f),
        new(28.9f, 1f, 1f), // noon on snow (_Skirmish16, winter, 12:00 on the game clock)
        new(59.7f, 1f, 1f), // noon on grass and sand (_Skirmish8, summer, 12:00 on the game clock)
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

    public static Daylight Sample(float hour, Climate climate) => Sample(hour, climate, ClearDay);

    /// <summary>The moment's lighting with the clear-day nodes <paramref name="clearDay"/> (tests pass their own).</summary>
    internal static Daylight Sample(float hour, Climate climate, ReadOnlySpan<ClearDayNode> clearDay)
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
        (result.ClearSun, result.ClearFill) = ClearDayFactors(clearDay, elevation);
        result.LightEnergy *= result.ClearSun;
        result.AmbientEnergy *= result.ClearFill;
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
    /// Sun and fill energy with the clear-day factors faded out as clouds close in: full at <paramref name="overcast"/> 0,
    /// gone at 1, so overcast days keep their light until they are measured against the original.
    /// </summary>
    public static (float Sun, float Fill) UnderClouds(in Daylight day, float overcast) =>
        (day.PlainSun * Mathf.Lerp(day.ClearSun, 1f, overcast), day.PlainFill * Mathf.Lerp(day.ClearFill, 1f, overcast));

    /// <summary>Clear-day factors at a sun height: (1, 1) up to the first node, linear between nodes, the last node above.</summary>
    private static (float Sun, float Fill) ClearDayFactors(ReadOnlySpan<ClearDayNode> nodes, float elevation)
    {
        if (nodes.Length == 0 || elevation <= nodes[0].Elevation)
            return (1f, 1f);
        for (var i = 1; i < nodes.Length; i++)
        {
            if (elevation > nodes[i].Elevation)
                continue;
            ClearDayNode a = nodes[i - 1], b = nodes[i];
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
