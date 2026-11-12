using Earth2150.Atmosphere;
using Godot;
using Xunit;

namespace Earth2150.Rendering.Tests;

/// <summary>The instance buffer of the unit lights' flares and beams (issue #22).</summary>
public class GlowBufferTests
{
    [Fact]
    public void An_instance_is_written_in_the_multimesh_layout()
    {
        var buffer = new GlowBuffer();
        buffer.EnsureCapacity(1);
        var basis = new Basis(new Vector3(1, 2, 3), new Vector3(4, 5, 6), new Vector3(7, 8, 9)); // columns X, Y, Z
        buffer.Add(new Transform3D(basis, new Vector3(10, 11, 12)), new Color(0.1f, 0.2f, 0.3f, 0.4f));

        // Row by row, each row the basis columns' components and then the origin's; the custom data after it.
        float[] expected = [1, 4, 7, 10, 2, 5, 8, 11, 3, 6, 9, 12, 0.1f, 0.2f, 0.3f, 0.4f];
        Assert.Equal(expected, buffer.Data.Take(GlowBuffer.Stride));
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void A_parent_and_a_local_transform_are_written_as_their_product()
    {
        var parent = new Transform3D(new Basis(Vector3.Up, 0.7f) * Basis.FromScale(new Vector3(1, 1.3f, 1)), new Vector3(12, 3, -4));
        var local = new Transform3D(Basis.LookingAt(new Vector3(1, -0.12f, 0.3f).Normalized(), Vector3.Up) * Basis.FromScale(new Vector3(0.4f, 0.4f, 2.2f)), new Vector3(0.6f, 0.4f, -0.2f));
        var product = new GlowBuffer();
        product.EnsureCapacity(1);
        product.Add(parent, local, new Color(0.8f, 0.6f, 0.4f, 1f), 0.5f);
        var reference = new GlowBuffer();
        reference.EnsureCapacity(1);
        reference.Add(parent * local, new Color(0.4f, 0.3f, 0.2f, 0.5f));

        for (var i = 0; i < GlowBuffer.Stride; i++)
            Assert.Equal(reference.Data[i], product.Data[i], 1e-5f);
    }

    [Fact]
    public void Filling_within_the_capacity_allocates_nothing()
    {
        var buffer = new GlowBuffer();
        buffer.EnsureCapacity(500);
        var transform = new Transform3D(Basis.LookingAt(new Vector3(1, -0.1f, 0.2f).Normalized(), Vector3.Up), new Vector3(3, 1, 4));
        Fill(buffer, transform); // warm up
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < 10; frame++)
            Fill(buffer, transform);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(500, buffer.Count);
    }

    [Fact]
    public void Instances_beyond_the_capacity_are_dropped_and_counted()
    {
        var buffer = new GlowBuffer();
        buffer.EnsureCapacity(64);
        for (var i = 0; i < 70; i++)
            buffer.Add(Transform3D.Identity, Colors.White);
        Assert.Equal(64, buffer.Count);
        Assert.Equal(6, buffer.Dropped);
        buffer.Clear();
        Assert.Equal(0, buffer.Dropped);
    }

    [Fact]
    public void The_capacity_doubles_and_keeps_the_buffer_whole()
    {
        var buffer = new GlowBuffer();
        Assert.True(buffer.EnsureCapacity(100));
        Assert.Equal(128, buffer.Capacity);
        Assert.Equal(128 * GlowBuffer.Stride, buffer.Data.Length);
        Assert.False(buffer.EnsureCapacity(128));
        Assert.True(buffer.EnsureCapacity(129));
        Assert.Equal(256, buffer.Capacity);
    }

    [Fact]
    public void The_bounds_enclose_every_origin_with_the_margin()
    {
        var buffer = new GlowBuffer();
        buffer.EnsureCapacity(2);
        Assert.Equal(new Aabb(), buffer.Bounds(3));
        buffer.Add(new Transform3D(Basis.Identity, new Vector3(1, 2, 3)), Colors.White);
        buffer.Add(new Transform3D(Basis.Identity, new Vector3(-4, 5, 0)), Colors.White);
        var bounds = buffer.Bounds(3);
        Assert.Equal(new Vector3(-7, -1, -3), bounds.Position);
        Assert.Equal(new Vector3(11, 9, 9), bounds.Size);
    }

    private static void Fill(GlowBuffer buffer, Transform3D transform)
    {
        buffer.Clear();
        for (var i = 0; i < 500; i++)
            buffer.Add(transform, new Color(0.9f, 0.8f, 0.7f));
    }
}
