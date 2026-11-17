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
        buffer.Fit(1);
        var basis = new Basis(new Vector3(1, 2, 3), new Vector3(4, 5, 6), new Vector3(7, 8, 9)); // columns X, Y, Z
        buffer.Add(new Transform3D(basis, new Vector3(10, 11, 12)), new Color(0.1f, 0.2f, 0.3f, 0.4f));

        // Row by row, each row the basis columns' components and then the origin's; the custom data after it.
        float[] expected = [1, 4, 7, 10, 2, 5, 8, 11, 3, 6, 9, 12, 0.1f, 0.2f, 0.3f, 0.4f];
        Assert.Equal(expected, buffer.Data.Take(GlowBuffer.Stride));
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void Each_instance_starts_one_stride_after_the_one_before()
    {
        var buffer = new GlowBuffer();
        buffer.Fit(3);
        buffer.Add(new Transform3D(Basis.Identity, new Vector3(1, 2, 3)), new Color(0.1f, 0.2f, 0.3f, 0.4f));
        buffer.Add(new Transform3D(Basis.FromScale(new Vector3(2, 3, 4)), new Vector3(5, 6, 7)), new Color(0.5f, 0.6f, 0.7f, 0.8f));
        buffer.Add(new Transform3D(Basis.Identity, new Vector3(8, 9, 10)), new Color(0.9f, 1f, 0f, 1f));

        float[] second = [2, 0, 0, 5, 0, 3, 0, 6, 0, 0, 4, 7, 0.5f, 0.6f, 0.7f, 0.8f];
        float[] third = [1, 0, 0, 8, 0, 1, 0, 9, 0, 0, 1, 10, 0.9f, 1f, 0f, 1f];
        Assert.Equal(second, buffer.Data.Skip(GlowBuffer.Stride).Take(GlowBuffer.Stride));
        Assert.Equal(third, buffer.Data.Skip(2 * GlowBuffer.Stride).Take(GlowBuffer.Stride));
        Assert.Equal(3, buffer.Count);
    }

    [Fact]
    public void A_parent_and_a_local_transform_are_written_as_their_product()
    {
        var parent = new Transform3D(new Basis(Vector3.Up, 0.7f) * Basis.FromScale(new Vector3(1, 1.3f, 1)), new Vector3(12, 3, -4));
        var local = new Transform3D(Basis.LookingAt(new Vector3(1, -0.12f, 0.3f).Normalized(), Vector3.Up) * Basis.FromScale(new Vector3(0.4f, 0.4f, 2.2f)), new Vector3(0.6f, 0.4f, -0.2f));
        var product = new GlowBuffer();
        product.Fit(1);
        product.Add(parent, local, new Color(0.8f, 0.6f, 0.4f, 1f), 0.5f);
        var reference = new GlowBuffer();
        reference.Fit(1);
        reference.Add(parent * local, new Color(0.4f, 0.3f, 0.2f, 0.5f));

        for (var i = 0; i < GlowBuffer.Stride; i++)
            Assert.Equal(reference.Data[i], product.Data[i], 1e-5f);
    }

    [Fact]
    public void Filling_within_the_capacity_allocates_nothing()
    {
        var buffer = new GlowBuffer();
        buffer.Fit(500);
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
        buffer.Fit(64);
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
        Assert.True(buffer.Fit(100));
        Assert.Equal(128, buffer.Capacity);
        Assert.Equal(128 * GlowBuffer.Stride, buffer.Data.Length);
        Assert.False(buffer.Fit(128));
        Assert.True(buffer.Fit(129));
        Assert.Equal(256, buffer.Capacity);
    }

    [Fact]
    public void The_capacity_shrinks_once_it_is_four_times_what_is_needed()
    {
        var buffer = new GlowBuffer();
        buffer.Fit(1000);
        Assert.Equal(1024, buffer.Capacity);
        for (var i = 0; i < 1000; i++)
            buffer.Add(Transform3D.Identity, Colors.White);

        // 300 still need 512: 1024 is only twice that, so it stays.
        Assert.False(buffer.Fit(300));
        Assert.Equal(1024, buffer.Capacity);
        // 200 need 256: a quarter of 1024, so it shrinks to twice that, and no more instances are counted than it holds.
        Assert.True(buffer.Fit(200));
        Assert.Equal(512, buffer.Capacity);
        Assert.Equal(512 * GlowBuffer.Stride, buffer.Data.Length);
        Assert.Equal(512, buffer.Count);
        Assert.False(buffer.Fit(200));
        // Never below the smallest capacity.
        Assert.True(buffer.Fit(0));
        Assert.Equal(128, buffer.Capacity);
        Assert.False(buffer.Fit(0));
        Assert.Equal(GlowBuffer.MinCapacity * 2, buffer.Capacity);
    }

    [Fact]
    public void The_bounds_enclose_every_origin_with_the_margin()
    {
        var buffer = new GlowBuffer();
        buffer.Fit(2);
        Assert.Equal(new Aabb(), buffer.Bounds(3));
        buffer.Add(new Transform3D(Basis.Identity, new Vector3(1, 2, 3)), Colors.White);
        buffer.Add(new Transform3D(Basis.Identity, new Vector3(-4, 5, 0)), Colors.White);
        var bounds = buffer.Bounds(3);
        Assert.Equal(new Vector3(-7, -1, -3), bounds.Position);
        Assert.Equal(new Vector3(11, 9, 9), bounds.Size);
    }

    [Fact]
    public void The_bounds_of_a_new_frame_forget_the_frame_before()
    {
        var buffer = new GlowBuffer();
        buffer.Fit(2);
        buffer.Add(new Transform3D(Basis.Identity, new Vector3(-50, -50, -50)), Colors.White);
        buffer.Add(new Transform3D(Basis.Identity, new Vector3(50, 50, 50)), Colors.White);
        buffer.Clear();
        Assert.Equal(new Aabb(), buffer.Bounds(1));
        buffer.Add(new Transform3D(Basis.Identity, new Vector3(2, 3, 4)), Colors.White);
        var bounds = buffer.Bounds(1);
        Assert.Equal(new Vector3(1, 2, 3), bounds.Position);
        Assert.Equal(new Vector3(2, 2, 2), bounds.Size);
    }

    private static void Fill(GlowBuffer buffer, Transform3D transform)
    {
        buffer.Clear();
        for (var i = 0; i < 500; i++)
            buffer.Add(transform, new Color(0.9f, 0.8f, 0.7f));
    }
}
