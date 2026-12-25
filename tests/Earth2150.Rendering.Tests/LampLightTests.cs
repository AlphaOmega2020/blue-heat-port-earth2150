using Earth2150.Atmosphere;
using Godot;
using Xunit;

namespace Earth2150.Rendering.Tests;

/// <summary>
/// The pools building lamps throw on the ground (<see cref="LampLight"/>), against the original's kernel (EarthTool
/// docs/MSH_FORMAT.md, "Static light runtime semantics", whose addresses are TheMoonProject.exe's; Earth2150.exe's large
/// kernel is 0x617880): amplitude / (d² + 1) from a point one cell up, cut below 0.05, a 12 × 12 footprint, the brighter
/// pool kept where pools overlap (per channel), the sum clamped at 1.
/// </summary>
public sealed class LampLightTests
{
    private static readonly Color White = new(1f, 1f, 1f);

    [Fact]
    public void Right_under_the_lamp_the_pool_is_half_its_amplitude()
    {
        // The vertex under the point: |dx| = |dy| = 0, so d = 256 / 256 = 1 (the constant height) and the light amplitude / 2.
        var map = new LampLight(16, 16);
        map.Stamp(8f, 8f, new Color(1f, 0.6f, 0.2f), 1f);

        var at = map.At(8, 8);
        Assert.Equal(0.5f, at.R, 0.01f);
        Assert.Equal(0.3f, at.G, 0.01f);
        Assert.Equal(0.1f, at.B, 0.01f);
    }

    [Theory]
    // dx in cells, dy in cells, the original's d: largest + middle / 2 + smallest / 4 of (|dx|, |dy|, 1).
    [InlineData(1, 0, 1.5f)] // (1, 1, 0) → 1 + 0.5 + 0
    [InlineData(2, 0, 2.5f)] // (2, 1, 0) → 2 + 0.5
    [InlineData(2, 2, 3.25f)] // (2, 2, 1) → 2 + 1 + 0.25
    [InlineData(3, 1, 3.75f)] // (3, 1, 1) → 3 + 0.5 + 0.25
    public void The_light_falls_off_with_the_originals_distance(int dx, int dy, float d)
    {
        var expected = 1.5f / (d * d + 1f);
        Assert.Equal(expected, LampLight.Attenuation(dx * 256, dy * 256, 1.5f), 4);
        Assert.Equal(expected, LampLight.Attenuation(-dy * 256, -dx * 256, 1.5f), 4);
    }

    [Fact]
    public void Light_under_a_twentieth_is_dropped_and_a_twentieth_kept()
    {
        // d = 4.75 at (4, 1): 1 / (22.5625 + 1) = 0.042 is dropped; an amplitude giving exactly 0.05 survives.
        Assert.Equal(0f, LampLight.Attenuation(4 * 256, 1 * 256, 1f));
        Assert.Equal(LampLight.Cutoff, LampLight.Attenuation(4 * 256, 1 * 256, LampLight.Cutoff * (4.75f * 4.75f + 1f)), 5);
    }

    [Fact]
    public void The_footprint_reaches_five_vertices_back_and_six_ahead()
    {
        // A strong lamp so the cut-off does not end the pool first; the point sits inside cell (20, 20).
        var map = new LampLight(40, 40);
        map.Stamp(20.5f, 20.5f, White, 100f);

        Assert.True(map.At(15, 20).R > 0f);
        Assert.True(map.At(26, 20).R > 0f);
        Assert.True(map.At(20, 26).R > 0f);
        Assert.Equal(0f, map.At(14, 20).R);
        Assert.Equal(0f, map.At(27, 20).R);
        Assert.Equal(0f, map.At(20, 14).R);
    }

    [Fact]
    public void Overlapping_pools_keep_the_brighter_and_do_not_add_up()
    {
        var map = new LampLight(16, 16);
        map.Stamp(8f, 8f, White, 1f);
        var one = map.At(8, 8).R;
        map.Stamp(8f, 8f, White, 1f);
        map.Stamp(9f, 8f, White, 1f);

        Assert.Equal(0.5f, one, 0.01f);
        Assert.Equal(one, map.At(8, 8).R);
        // A weaker red pool over a white one changes nothing; its own colour wins only where it is brighter.
        map.Stamp(8f, 8f, new Color(0.4f, 0f, 0f), 1f);
        Assert.Equal(one, map.At(8, 8).R);
    }

    [Fact]
    public void Overlapping_pools_keep_the_brighter_of_each_channel_apart()
    {
        // A red and a green pool on the same point: red and green are each the pool's 0.5, not one pool replacing the other
        // (what keeping the brighter pool as a whole, or the last stamped, would give) and not their sum.
        var map = new LampLight(16, 16);
        map.Stamp(8f, 8f, new Color(1f, 0f, 0f), 1f);
        map.Stamp(8f, 8f, new Color(0f, 1f, 0f), 1f);

        var at = map.At(8, 8);
        Assert.Equal(0.5f, at.R, 0.01f);
        Assert.Equal(0.5f, at.G, 0.01f);
        Assert.Equal(0f, at.B);
    }

    [Fact]
    public void A_pool_brighter_than_one_lights_no_more_than_one()
    {
        var map = new LampLight(16, 16);
        map.Stamp(8f, 8f, White, LampLight.SpotMul * 4f);

        Assert.Equal(1f, map.At(8, 8).R);
    }

    [Fact]
    public void A_pool_at_the_map_edge_stays_inside_the_texture_and_clearing_empties_it()
    {
        var map = new LampLight(8, 8);
        Assert.True(map.Empty);
        map.Stamp(0.2f, 7.9f, White, 1f);
        map.Stamp(float.NaN, 3f, White, 1f);

        Assert.False(map.Empty);
        Assert.Equal(9, map.Width);
        Assert.True(map.At(0, 8).R > 0f);
        map.Clear();
        Assert.True(map.Empty);
        Assert.Equal(0f, map.At(0, 8).R);
    }
}
