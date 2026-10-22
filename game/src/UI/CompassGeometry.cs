using Godot;

namespace Earth2150.UI;

/// <summary>
/// Engine-free geometry of the HUD compass (<see cref="HudCompass"/>): the camera's real heading and tilt, read from its
/// orientation, and the disc they make. The compass is drawn as the camera sees a flat compass lying on the ground at
/// its focus: an orthographic view of it, which is exactly what the perspective view shows at the centre of the screen.
/// The needle turns with the heading, the disc is squashed to sin(tilt) and its rim shows below the face, over the
/// camera's whole range from straight down to its flattest angle (no lower limit, unlike the original's camera range).
/// Godot's vector types are plain C# structs, so tests/Earth2150.Controls.Tests links this file.
/// </summary>
public static class CompassGeometry
{
    /// <summary>Thickness of the disc's rim as a share of its diameter (seen from the side when the view is flat).</summary>
    public const float RimShare = 0.05f;

    /// <summary>
    /// Heading and tilt of a camera whose global orientation is <paramref name="basis"/> (Godot cameras look along −Z,
    /// +Y up). Heading in radians: 0 when the view looks north (−Z), growing as it turns west, like <c>RtsCamera.Yaw</c>.
    /// Tilt in radians below the horizon: π/2 looking straight down.
    /// </summary>
    public static (float Heading, float Tilt) Orientation(Basis basis)
    {
        var forward = -basis.Z.Normalized();
        var up = basis.Y.Normalized();
        // Forward plus up points the same way along the ground as forward alone, but never vanishes, so straight down
        // still has the heading the screen's top points to.
        var ground = forward + up;
        var heading = MathF.Atan2(-ground.X, -ground.Z);
        var tilt = MathF.Asin(Math.Clamp(-forward.Y, -1f, 1f));
        return (heading, tilt);
    }

    /// <summary>Vertical squash of the disc seen at <paramref name="tilt"/>: 1 from straight above, sin(tilt) below that, down to the flattest view.</summary>
    public static float Squash(float tilt) => Math.Clamp(MathF.Sin(tilt), 0f, 1f);

    /// <summary>The needle's north tip for a disc of radius 1 (screen axes, y down): turned by the heading, squashed by the tilt.</summary>
    public static Vector2 NeedleTip(float heading, float tilt) => new(MathF.Sin(heading), -MathF.Cos(heading) * Squash(tilt));

    /// <summary>Compass bearing of the view in whole degrees: 0 north, 90 east, 180 south, 270 west.</summary>
    public static int Bearing(float heading)
    {
        var degrees = (int)MathF.Round(-heading * 180f / MathF.PI) % 360;
        return degrees < 0 ? degrees + 360 : degrees;
    }

    /// <summary>Tilt in whole degrees below the horizon (90: straight down).</summary>
    public static int TiltDegrees(float tilt) => (int)MathF.Round(tilt * 180f / MathF.PI);

    /// <summary>
    /// The disc in a square of side <paramref name="size"/>: the face's centre below the square's centre
    /// (<paramref name="size"/> units, negative is up), its radius, its squash and the rim's depth under the face. Face and
    /// rim together stay centred in the square and inside it at every tilt (no clipping); the face keeps its true squash.
    /// </summary>
    public static (float FaceOffsetY, float Radius, float Squash, float Rim) Layout(float size, float tilt)
    {
        var squash = Squash(tilt);
        var rimShare = RimShare * Math.Clamp(MathF.Cos(tilt), 0f, 1f);
        // Face height (squash) plus rim may pass the square by a hair just below straight down: shrink both to fit.
        var fit = Math.Min(1f, 1f / (squash + rimShare));
        var radius = size / 2f * fit;
        var rim = size * rimShare * fit;
        return (-rim / 2f, radius, squash, rim);
    }

    /// <summary>Top and bottom of face and rim around the square's centre (both within ±size/2).</summary>
    public static (float Top, float Bottom) Extent(float size, float tilt)
    {
        var (offset, radius, squash, rim) = Layout(size, tilt);
        return (offset - radius * squash, offset + radius * squash + rim);
    }
}
