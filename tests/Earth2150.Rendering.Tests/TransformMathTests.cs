using Godot;
using Xunit;

namespace Earth2150.Rendering.Tests;

/// <summary>The transform products the unit lights work out on the components (issue #22) against Godot's own.</summary>
public class TransformMathTests
{
    [Fact]
    public void The_product_matches_godots()
    {
        var a = new Transform3D(new Basis(new Vector3(0.3f, 1, 0.2f).Normalized(), 1.1f) * Basis.FromScale(new Vector3(1.2f, 0.8f, 1)), new Vector3(5, -2, 9));
        var b = new Transform3D(Basis.LookingAt(new Vector3(-0.4f, 0.1f, 1).Normalized(), Vector3.Up) * Basis.FromScale(new Vector3(0.3f, 0.3f, 2)), new Vector3(0.5f, 1.5f, -0.7f));
        AssertClose(a * b, TransformMath.Multiply(a, b));
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(-2.3f, 1f)]
    [InlineData(0.9f, 0.25f)]
    public void A_yaw_and_a_height_scale_compose_as_a_nodes_rotation_and_scale(float yaw, float heightScale)
    {
        var position = new Vector3(31.5f, 2.25f, 17.5f);
        var expected = new Transform3D(Basis.FromEuler(new Vector3(0, yaw, 0)).Scaled(new Vector3(1, heightScale, 1)), position);
        AssertClose(expected, TransformMath.YawScaled(position, yaw, heightScale));
    }

    private static void AssertClose(Transform3D expected, Transform3D actual)
    {
        Assert.True(expected.IsEqualApprox(actual), $"expected {expected}, got {actual}");
    }
}
