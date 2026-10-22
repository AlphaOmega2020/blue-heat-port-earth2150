using Earth2150.Formats;
using Earth2150.Formats.Tex;
using Earth2150.Formats.Wd;
using Earth2150.Rendering;
using Xunit;

namespace Earth2150.Rendering.Tests;

/// <summary>The image steps around Real-ESRGAN (UpscaleImaging), on small synthetic pictures.</summary>
public class UpscaleImagingTests
{
    [Fact]
    public void Mirror_padding_repeats_the_edge_texel_and_reflects()
    {
        // 2x1 RGB image: A B → padded by 2: B A | A B | B A
        byte[] pixels = [10, 0, 0, 20, 0, 0];
        var padded = UpscaleImaging.MirrorPad(pixels, 2, 1, 3, 2);
        var row = Enumerable.Range(0, 6).Select(x => padded[(2 * 6 + x) * 3]).ToArray(); // middle row
        Assert.Equal([20, 10, 10, 20, 20, 10], row);
        Assert.Equal(6 * 5 * 3, padded.Length);
    }

    [Fact]
    public void Hidden_colour_is_grown_from_the_visible_texels()
    {
        // 3x1: red opaque, black transparent, black transparent.
        byte[] rgba = [200, 10, 10, 255, 0, 0, 0, 0, 0, 0, 0, 0];
        var rgb = UpscaleImaging.OpaqueRgb(rgba, 3, 1);
        Assert.Equal([200, 10, 10, 200, 10, 10, 200, 10, 10], rgb);

        // Nothing visible: colours stay.
        byte[] empty = [5, 6, 7, 0];
        Assert.Equal([5, 6, 7], UpscaleImaging.OpaqueRgb(empty, 1, 1));
    }

    [Theory]
    [InlineData(UpscaleImaging.Filter.Lanczos3, 16, 8)]
    [InlineData(UpscaleImaging.Filter.CatmullRom, 4, 8)]
    public void Resampling_keeps_a_flat_colour_flat(UpscaleImaging.Filter filter, int from, int to)
    {
        var pixels = Enumerable.Repeat((byte)137, from * from * 3).ToArray();
        var result = UpscaleImaging.Resize(pixels, from, from, 3, to, to, filter);
        Assert.Equal(to * to * 3, result.Length);
        Assert.All(result, v => Assert.Equal(137, v));
    }

    [Fact]
    public void Compose_crops_the_padding_and_keeps_the_original_alpha()
    {
        const int size = 8, pad = 4, network = 4, scale = 2;
        // Original: left half opaque grey, right half a transparent cut-out.
        var original = new byte[size * size * 4];
        for (var i = 0; i < size * size; i++)
        {
            var visible = i % size < size / 2;
            original[i * 4] = original[i * 4 + 1] = original[i * 4 + 2] = 120;
            original[i * 4 + 3] = visible ? (byte)255 : (byte)0;
        }

        // "Network" output: the picture area grey, the padding bright red (must not show).
        var full = (size + 2 * pad) * network;
        var output = new byte[full * full * 3];
        for (var y = 0; y < full; y++)
        {
            for (var x = 0; x < full; x++)
            {
                var inside = x >= pad * network && x < (pad + size) * network && y >= pad * network && y < (pad + size) * network;
                var i = (y * full + x) * 3;
                output[i] = inside ? (byte)120 : (byte)255;
                output[i + 1] = output[i + 2] = inside ? (byte)120 : (byte)0;
            }
        }

        var result = UpscaleImaging.Compose(original, size, size, output, 3, network, pad, scale, grain: 0.2f);
        var w = size * scale;
        Assert.Equal(w * w * 4, result.Length);
        for (var i = 0; i < w * w; i++)
        {
            Assert.InRange(result[i * 4], 110, 130); // no red from the padding
            Assert.InRange(result[i * 4 + 1], 110, 130);
            Assert.True(result[i * 4 + 3] is 0 or 255, "a cut-out stays a cut-out");
        }

        // Coverage stays half: left half visible, right half not.
        var visibleCount = Enumerable.Range(0, w * w).Count(i => result[i * 4 + 3] == 255);
        Assert.InRange(visibleCount, w * w / 2 - w, w * w / 2 + w);
        Assert.Equal(255, result[(5 * w + 2) * 4 + 3]);
        Assert.Equal(0, result[(5 * w + w - 2) * 4 + 3]);
    }

    [Fact]
    public void Compose_leaves_opaque_textures_opaque()
    {
        const int size = 4;
        var original = Enumerable.Range(0, size * size).SelectMany(_ => new byte[] { 150, 50, 60, 255 }).ToArray();
        var pad = UpscaleCatalog.Padding(size, size);
        var full = (size + 2 * pad) * 4;
        var output = Enumerable.Repeat((byte)90, full * full * 3).ToArray();
        var result = UpscaleImaging.Compose(original, size, size, output, 3, 4, pad, 4, grain: 0f);
        Assert.True(UpscaleImaging.IsOpaque(result));
        // Brightness from the network (flat 90 here), colour from the original (red).
        Assert.All(Enumerable.Range(0, result.Length / 4), i =>
            Assert.InRange(0.299 * result[i * 4] + 0.587 * result[i * 4 + 1] + 0.114 * result[i * 4 + 2], 88.5, 91.5));
        Assert.True(result[0] > result[1] + 50, "the original's hue survives");
    }

    [Fact]
    public void Compose_restores_the_contrast_the_network_smoothed_away()
    {
        // Original: a texel checkerboard 80/160. "Network": the same at a third of the contrast.
        const int size = 16, scale = 2;
        var original = new byte[size * size * 4];
        for (var i = 0; i < size * size; i++)
        {
            var v = (byte)((i % size + i / size) % 2 == 0 ? 80 : 160);
            original[i * 4] = original[i * 4 + 1] = original[i * 4 + 2] = v;
            original[i * 4 + 3] = 255;
        }

        var pad = UpscaleCatalog.Padding(size, size);
        var full = (size + 2 * pad) * 4;
        var output = new byte[full * full * 3];
        for (var y = 0; y < full; y++)
        {
            for (var x = 0; x < full; x++)
            {
                var sx = ((x / 4 - pad) % size + size) % size;
                var sy = ((y / 4 - pad) % size + size) % size;
                var v = (byte)((sx + sy) % 2 == 0 ? 107 : 133);
                output[(y * full + x) * 3] = output[(y * full + x) * 3 + 1] = output[(y * full + x) * 3 + 2] = v;
            }
        }

        double Spread(byte[] rgba, int n)
        {
            var values = Enumerable.Range(0, n).Select(i => (double)rgba[i * 4 + 1]).ToArray();
            var mean = values.Average();
            return Math.Sqrt(values.Average(v => (v - mean) * (v - mean)));
        }

        var flat = UpscaleImaging.Compose(original, size, size, output, 3, 4, pad, scale, grain: 0f);
        // The network gave a spread of 13 against the original's 40: the texture comes back most of the way.
        Assert.InRange(Spread(flat, size * size * scale * scale), 13 * 1.5, 42);
    }
}

/// <summary>What is upscaled, checked against the installed game's textures.</summary>
public class UpscaleCatalogTests
{
    [Fact]
    public void Units_buildings_trees_and_terrain_are_upscaled_effects_and_side_colours_are_not()
    {
        var dir = GameInstall.Find();
        Assert.NotNull(dir);
        using var files = GameFileSystem.Mount(dir);
        bool Eligible(string path) => UpscaleCatalog.IsEligible(path, TexFile.Parse(files.Read(path)));

        Assert.True(Eligible(@"textures\edbhq.tex"));   // ED headquarters (4 damage states)
        Assert.True(Eligible(@"textures\ucsuta.tex"));  // UCS unit
        Assert.True(Eligible(@"textures\lcucr1.tex"));  // LC unit
        Assert.True(Eligible(@"textures\net1.tex"));    // tree (alpha, damage states)
        Assert.True(Eligible(@"textures\edbr.tex"));    // railing (cut-out alpha)
        Assert.True(Eligible(@"terrains\teren1.tex"));  // snow tile set
        Assert.False(Eligible(@"textures\sidecolor.tex"));
        Assert.False(Eligible(@"textures\smoke1.tex"));
        Assert.False(Eligible(@"textures\exp_ar.tex"));
        Assert.False(Eligible(@"textures\neglow1.tex"));
        Assert.False(Eligible(@"terrains\water.tex"));
        Assert.False(Eligible(@"terrains\lava.tex"));

        var all = files.Paths.Where(p => p.EndsWith(".tex", StringComparison.Ordinal)).Where(Eligible).ToList();
        Assert.Equal(7, all.Count(UpscaleCatalog.IsTerrainTileSet));
        Assert.InRange(all.Count, 250, 330);
    }

    [Fact]
    public void Frames_live_in_one_folder_per_texture()
    {
        var root = Path.Combine("C:", "cache", UpscaleCatalog.VariantName(UpscaleCatalog.DefaultModel, UpscaleCatalog.DefaultScale));
        Assert.EndsWith("realesrgan-x4plus-x2", root);
        Assert.Equal(Path.Combine(root, "textures", "edbhq", "3.png"), UpscaleCatalog.FrameFile(root, @"textures\edbhq.tex", 3));
        Assert.Equal(Path.Combine(root, "terrains", "teren1", "511.png"), UpscaleCatalog.FrameFile(root, @"terrains\teren1.tex", 511));
    }
}
