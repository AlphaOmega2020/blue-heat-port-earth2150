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
    public Color FogColor;
    public float FogDensity;
    public float FogSunScatter;
    public float Exposure;
    public float Saturation;
    /// <summary>0 by day, 1 at night: unit and building lights follow it.</summary>
    public float Night;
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

    public static Daylight Sample(float hour, Climate climate)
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
