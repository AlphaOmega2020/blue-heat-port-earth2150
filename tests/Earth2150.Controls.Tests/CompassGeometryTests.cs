using Earth2150.UI;
using Godot;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>
/// The HUD compass shows the camera's real heading and tilt 1:1, over the whole range from straight down to the
/// flattest view, without leaving its square.
/// </summary>
public class CompassGeometryTests
{
    private const float Degree = MathF.PI / 180f;

    /// <summary>A camera as RtsCamera places it: turned by <paramref name="yaw"/> (0 north, growing west), <paramref name="pitch"/> below the horizon.</summary>
    private static Basis CameraBasis(float yaw, float pitch)
    {
        var forward = new Vector3(-MathF.Sin(yaw) * MathF.Cos(pitch), -MathF.Sin(pitch), -MathF.Cos(yaw) * MathF.Cos(pitch));
        var up = new Vector3(-MathF.Sin(yaw) * MathF.Sin(pitch), MathF.Cos(pitch), -MathF.Cos(yaw) * MathF.Sin(pitch));
        var right = forward.Cross(up);
        return new Basis(right, up, -forward);
    }

    public static TheoryData<float, float> Views()
    {
        var data = new TheoryData<float, float>();
        foreach (var yaw in new[] { 0f, 35f, 90f, 135f, 180f, -45f, -90f, -170f })
        {
            // From straight down to the camera's flattest angle (8°, RtsCamera's lower clamp) and below.
            foreach (var pitch in new[] { 90f, 89f, 78f, 57f, 45f, 28f, 24f, 15f, 8f, 3f })
                data.Add(yaw, pitch);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Views))]
    public void Orientation_is_the_cameras(float yawDegrees, float pitchDegrees)
    {
        var (heading, tilt) = CompassGeometry.Orientation(CameraBasis(yawDegrees * Degree, pitchDegrees * Degree));
        Assert.True(MathF.Abs(Mathf.AngleDifference(heading, yawDegrees * Degree)) < 0.001f, $"heading {heading / Degree} for yaw {yawDegrees}");
        Assert.Equal(pitchDegrees, tilt / Degree, 0.05f);
    }

    [Theory]
    [MemberData(nameof(Views))]
    public void Needle_and_disc_match_the_view_of_the_ground(float yawDegrees, float pitchDegrees)
    {
        // What the camera shows of the ground at the centre of the screen is its orthographic view (screen y down).
        var basis = CameraBasis(yawDegrees * Degree, pitchDegrees * Degree);
        Vector2 Screen(Vector3 ground) => new(ground.Dot(basis.X), -ground.Dot(basis.Y));
        var (heading, tilt) = CompassGeometry.Orientation(basis);

        var north = Screen(new Vector3(0, 0, -1));
        var tip = CompassGeometry.NeedleTip(heading, tilt);
        Assert.True((north - tip).Length() < 1e-4f, $"north on screen {north}, needle {tip}");

        // A ground circle becomes an ellipse with the axis ratio sin(tilt): the disc's squash, with no lower limit.
        var along = Screen(new Vector3(-MathF.Sin(heading), 0, -MathF.Cos(heading))).Length();
        var across = Screen(new Vector3(MathF.Cos(heading), 0, -MathF.Sin(heading))).Length();
        Assert.Equal(along / across, CompassGeometry.Squash(tilt), 0.0005f);
    }

    [Fact]
    public void Squash_follows_the_whole_tilt_range()
    {
        // The old drawing stopped at 0.42 (about 25°); the camera goes down to 8°.
        Assert.Equal(MathF.Sin(8 * Degree), CompassGeometry.Squash(8 * Degree), 1e-5f);
        Assert.True(CompassGeometry.Squash(8 * Degree) < 0.2f);
        Assert.Equal(1f, CompassGeometry.Squash(90 * Degree), 1e-5f);
        var last = 0f;
        for (var degrees = 0; degrees <= 90; degrees++)
        {
            var squash = CompassGeometry.Squash(degrees * Degree);
            Assert.True(squash > last || degrees == 0, $"{degrees}°");
            last = squash;
        }
    }

    [Fact]
    public void Disc_and_rim_stay_inside_the_square()
    {
        const float size = 132f;
        for (var tenths = 0; tenths <= 900; tenths++)
        {
            var tilt = tenths / 10f * Degree;
            var (top, bottom) = CompassGeometry.Extent(size, tilt);
            var (_, radius, squash, rim) = CompassGeometry.Layout(size, tilt);
            Assert.True(top >= -size / 2 - 1e-3f && bottom <= size / 2 + 1e-3f, $"{tenths / 10f}°: {top}..{bottom}");
            Assert.True(radius <= size / 2 + 1e-4f, $"{tenths / 10f}°: radius {radius}");
            // Centred, and the face keeps its true squash.
            Assert.Equal(0f, top + bottom, 1e-3f);
            Assert.Equal(CompassGeometry.Squash(tilt), squash, 1e-6f);
            Assert.True(rim >= 0 && rim <= size * CompassGeometry.RimShare + 1e-4f);
        }

        // Straight down: the whole square, no rim; flat: a thin face over its rim.
        Assert.Equal(size / 2, CompassGeometry.Layout(size, 90 * Degree).Radius, 1e-3f);
        Assert.Equal(0f, CompassGeometry.Layout(size, 90 * Degree).Rim, 1e-3f);
        Assert.True(CompassGeometry.Layout(size, 8 * Degree).Rim > 6f);
    }

    [Fact]
    public void Bearing_and_tilt_in_degrees()
    {
        Assert.Equal(0, CompassGeometry.Bearing(0));
        Assert.Equal(270, CompassGeometry.Bearing(90 * Degree)); // yaw grows towards the west
        Assert.Equal(90, CompassGeometry.Bearing(-90 * Degree));
        Assert.Equal(180, CompassGeometry.Bearing(MathF.PI));
        Assert.Equal(0, CompassGeometry.Bearing(2 * MathF.PI));
        Assert.Equal(45, CompassGeometry.Bearing(-405 * Degree));
        Assert.Equal(8, CompassGeometry.TiltDegrees(8 * Degree));
        Assert.Equal(90, CompassGeometry.TiltDegrees(MathF.PI / 2));
    }
}
