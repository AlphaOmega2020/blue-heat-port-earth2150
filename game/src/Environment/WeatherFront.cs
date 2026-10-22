using Godot;

namespace Earth2150.Atmosphere;

/// <summary>
/// One weather event with the original's envelope: ramps up over <see cref="Up"/>, holds for <see cref="Hold"/>, fades
/// over <see cref="Down"/> (all in game seconds). Mission fronts are local (<see cref="Center"/> and <see cref="Range"/>
/// in cells, like <c>Rain(x, y, range, upTime, constTime, downTime, intensity)</c>); climate fronts cover the map.
/// </summary>
public sealed class WeatherFront
{
    /// <summary>Distance (cells) over which a local front fades out beyond its range.</summary>
    private const float EdgeWidth = 24f;

    public Precipitation Precipitation { get; init; }
    /// <summary>Precipitation intensity 0..1 (the scripts' 1..10 divided by 10).</summary>
    public float Intensity { get; init; }
    /// <summary>Thunderstorm activity 0..1: lightning rate and gusts.</summary>
    public float Storm { get; init; }
    /// <summary>Lightning strength 0..1.</summary>
    public float StormPower { get; init; }
    /// <summary>Wind speed in cells per second and the compass direction it blows towards (radians, 0 north, π/2 east).</summary>
    public float Wind { get; init; }
    public float WindAngle { get; init; }
    public Vector2? Center { get; init; }
    public float Range { get; init; }
    public double Start { get; init; }
    public double Up { get; init; }
    public double Hold { get; init; }
    public double Down { get; init; }
    /// <summary>Started by the mission script (stops the random climate weather).</summary>
    public bool Scripted { get; init; }

    public double End => Start + Up + Hold + Down;

    /// <summary>Strength 0..1 at game time <paramref name="time"/>.</summary>
    public float Envelope(double time)
    {
        var t = time - Start;
        if (t < 0 || t >= Up + Hold + Down)
            return 0f;
        if (t < Up)
            return (float)(t / Up);
        if (t < Up + Hold)
            return 1f;
        return (float)(1 - (t - Up - Hold) / Math.Max(Down, 1e-3));
    }

    /// <summary>How much of the front reaches a map position (Godot X/Z): 1 inside its range, fading outside.</summary>
    public float Coverage(Vector2 point) =>
        Center is not { } center ? 1f : 1f - Mathf.SmoothStep(Range, Range + EdgeWidth, point.DistanceTo(center));

    /// <summary>Wind as a Godot X/Z vector (north = -Z).</summary>
    public Vector2 WindVector => new Vector2(Mathf.Sin(WindAngle), -Mathf.Cos(WindAngle)) * Wind;
}

/// <summary>The weather at the camera this frame, blended from all fronts.</summary>
public struct WeatherState
{
    public float Rain, Snow, Ash;
    /// <summary>Cloud cover 0..1 (darkens and greys the light).</summary>
    public float Overcast;
    public float Storm;
    /// <summary>Wind at the camera, cells per second (Godot X/Z).</summary>
    public Vector2 Wind;
    /// <summary>Current lightning flash brightness (0 = none).</summary>
    public float Flash;
    /// <summary>Blown dust and sand (desert storms) and fog-bank thickness at the camera, 0..1 (weather systems only).</summary>
    public float Dust, Fog;

    public readonly float Precipitation => Mathf.Max(Rain, Mathf.Max(Snow, Ash));
}
