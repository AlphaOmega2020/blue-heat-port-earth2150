using Earth2150.Formats;
using Earth2150.Formats.Tex;
using Earth2150.Formats.Wd;
using Earth2150.Rendering;
using Xunit;

namespace Earth2150.Rendering.Tests;

/// <summary>The three upscaling methods (UpscaleMethod.cs): settings, caches, command lines, downloads and output handling.</summary>
public class UpscaleMethodTests
{
    [Theory]
    [InlineData("off", UpscaleMethod.Off)]
    [InlineData("false", UpscaleMethod.Off)]
    [InlineData("0", UpscaleMethod.Off)]
    [InlineData("on", UpscaleMethod.RealEsrgan)] // builds with the on/off switch had only Real-ESRGAN
    [InlineData("true", UpscaleMethod.RealEsrgan)]
    [InlineData("realesrgan", UpscaleMethod.RealEsrgan)]
    [InlineData("Real-ESRGAN", UpscaleMethod.RealEsrgan)]
    [InlineData("waifu2x", UpscaleMethod.Waifu2x)]
    [InlineData(" WAIFU2X ", UpscaleMethod.Waifu2x)]
    [InlineData("realsr", UpscaleMethod.RealSr)]
    public void Method_names_parse(string value, UpscaleMethod expected) => Assert.Equal(expected, UpscaleTools.Parse(value));

    [Fact]
    public void Unknown_names_are_rejected_and_keys_round_trip()
    {
        Assert.Null(UpscaleTools.Parse("cugan"));
        Assert.Null(UpscaleTools.Parse(""));
        Assert.Null(UpscaleTools.Parse(null));
        foreach (var method in Enum.GetValues<UpscaleMethod>())
            Assert.Equal(method, UpscaleTools.Parse(UpscaleTools.Key(method)));
    }

    [Fact]
    public void Older_settings_keep_their_choice()
    {
        // Only the old switch: true was Real-ESRGAN, so a finished conversion stays in use.
        Assert.Equal(UpscaleMethod.RealEsrgan, UpscaleTools.FromSettings(null, true));
        Assert.Equal(UpscaleMethod.Off, UpscaleTools.FromSettings(null, false));
        Assert.Equal(UpscaleMethod.Off, UpscaleTools.FromSettings(null, null));
        // The method wins over the old switch (which new builds write too, true only for Real-ESRGAN).
        Assert.Equal(UpscaleMethod.Waifu2x, UpscaleTools.FromSettings("waifu2x", false));
        Assert.Equal(UpscaleMethod.Off, UpscaleTools.FromSettings("off", true));
        Assert.Equal(UpscaleMethod.RealSr, UpscaleTools.FromSettings("realsr", false));
        // An unknown method (a later build's) falls back to the old switch.
        Assert.Equal(UpscaleMethod.RealEsrgan, UpscaleTools.FromSettings("future-method", true));
    }

    [Fact]
    public void Every_method_has_its_own_cache()
    {
        var root = Path.Combine("C:", "data", "texture_cache");
        string Default(UpscaleToolSpec t) => t.CacheDirectory(null, root, t.DefaultModel, 2);
        // The Real-ESRGAN cache stays where builds with one method wrote it.
        Assert.Equal(Path.Combine(root, "realesrgan", "realesrgan-x4plus-x2"), Default(UpscaleTools.RealEsrgan));
        Assert.Equal(Path.Combine(root, "waifu2x", "waifu2x-upconv_7_photo-n0-x2"), Default(UpscaleTools.Waifu2x));
        Assert.Equal(Path.Combine(root, "realsr", "realsr-DF2K-x2"), Default(UpscaleTools.RealSr));

        // --texture-cache=DIR: one folder for all, the variant names still differ.
        var test = Path.Combine("D:", "test");
        var dirs = UpscaleTools.All.Select(t => t.CacheDirectory(test, root, t.DefaultModel, 2)).ToList();
        Assert.Equal(dirs.Count, dirs.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(dirs, d => Assert.StartsWith(test, d));
        Assert.Equal(3, UpscaleTools.All.Select(t => t.Key).Distinct().Count());
    }

    [Fact]
    public void A_manifest_is_used_only_by_the_method_that_wrote_it()
    {
        var waifu = new UpscaleManifest { Method = "waifu2x", Version = UpscaleTools.Waifu2x.PipelineVersion, Converted = 10 };
        Assert.True(waifu.IsCurrent(UpscaleTools.Waifu2x));
        Assert.False(waifu.IsCurrent(UpscaleTools.RealEsrgan));
        Assert.False(waifu.IsCurrent(UpscaleTools.RealSr));
        Assert.False(new UpscaleManifest { Method = "waifu2x", Version = 99 }.IsCurrent(UpscaleTools.Waifu2x)); // other steps: convert again

        // Manifests written before there were several methods have no method: they are Real-ESRGAN's.
        var old = UpscaleManifest.Read(WriteTemp("{\"Version\":3,\"Tool\":\"realesrgan-ncnn-vulkan 20220424\",\"Model\":\"realesrgan-x4plus\",\"Converted\":5}"));
        Assert.NotNull(old);
        Assert.Equal("realesrgan", old!.Method);
        Assert.True(old.IsCurrent(UpscaleTools.RealEsrgan));
        Assert.False(old.IsCurrent(UpscaleTools.Waifu2x));

        var written = UpscaleManifest.Read(WriteTemp(waifu.ToJson()));
        Assert.Equal("waifu2x", written!.Method);
    }

    private static string WriteTemp(string text)
    {
        var file = Path.Combine(Path.GetTempPath(), $"upscale-manifest-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, text);
        return file;
    }

    [Fact]
    public void Command_lines_of_each_tool()
    {
        var exe = Path.Combine("C:", "tools", "waifu2x", "waifu2x-ncnn-vulkan.exe");
        var tools = Path.GetDirectoryName(exe)!;
        Assert.Equal(["-i", "in", "-o", "out", "-n", "0", "-s", "2", "-m", Path.Combine(tools, "models-upconv_7_photo"), "-f", "png"],
            UpscaleTools.Waifu2x.Arguments("in", "out", "upconv_7_photo-n0", exe));
        Assert.Equal(["-i", "in", "-o", "out", "-n", "-1", "-s", "2", "-m", Path.Combine(tools, "models-cunet"), "-f", "png"],
            UpscaleTools.Waifu2x.Arguments("in", "out", "cunet-n-1", exe));
        Assert.Equal([Path.Combine(tools, "models-upconv_7_photo", "noise0_scale2.0x_model.param"), Path.Combine(tools, "models-upconv_7_photo", "noise0_scale2.0x_model.bin")],
            UpscaleTools.Waifu2x.ModelFiles(exe, "upconv_7_photo-n0"));
        Assert.Equal(Path.Combine(tools, "models-cunet", "scale2.0x_model.param"), UpscaleTools.Waifu2x.ModelFiles(exe, "cunet-n-1")[0]);

        Assert.Equal(["-i", "in", "-o", "out", "-s", "4", "-m", Path.Combine(tools, "models-DF2K"), "-f", "png"],
            UpscaleTools.RealSr.Arguments("in", "out", "DF2K", exe));
        Assert.Equal(Path.Combine(tools, "models-DF2K", "x4.bin"), UpscaleTools.RealSr.ModelFiles(exe, "DF2K")[1]);

        // Real-ESRGAN as before.
        Assert.Equal(["-i", "in", "-o", "out", "-n", "realesrgan-x4plus", "-s", "4", "-m", Path.Combine(tools, "models"), "-f", "png"],
            UpscaleTools.RealEsrgan.Arguments("in", "out", "realesrgan-x4plus", exe));
    }

    [Fact]
    public void Downloads_are_pinned_and_unpack_fixed_names_only()
    {
        foreach (var tool in UpscaleTools.All)
        {
            Assert.StartsWith("https://github.com/", tool.DownloadUrl);
            Assert.Matches("^[0-9a-f]{64}$", tool.DownloadSha256);
            Assert.InRange(tool.DownloadBytes, 10_000_000, 100_000_000);
        }

        var w = UpscaleTools.Waifu2x;
        Assert.Equal("waifu2x-ncnn-vulkan.exe", w.ExtractPath("waifu2x-ncnn-vulkan-20250915-windows/waifu2x-ncnn-vulkan.exe"));
        Assert.Equal("models-upconv_7_photo/noise0_scale2.0x_model.bin", w.ExtractPath("waifu2x-ncnn-vulkan-20250915-windows/models-upconv_7_photo/noise0_scale2.0x_model.bin"));
        Assert.Equal("LICENSE", w.ExtractPath("waifu2x-ncnn-vulkan-20250915-windows/LICENSE"));
        Assert.Null(w.ExtractPath("waifu2x-ncnn-vulkan-20250915-windows/"));                     // folder
        Assert.Null(w.ExtractPath("waifu2x-ncnn-vulkan.exe"));                                     // outside the release folder
        Assert.Null(w.ExtractPath("waifu2x-ncnn-vulkan-20250915-windows/../evil.exe"));
        Assert.Null(w.ExtractPath("waifu2x-ncnn-vulkan-20250915-windows/models-x/../../evil.bin"));
        Assert.Null(w.ExtractPath("waifu2x-ncnn-vulkan-20250915-windows/other.exe"));

        var r = UpscaleTools.RealSr;
        Assert.Equal("models-DF2K/x4.param", r.ExtractPath("realsr-ncnn-vulkan-20220728-windows/models-DF2K/x4.param"));
        Assert.Equal("realsr-ncnn-vulkan.exe", r.ExtractPath("realsr-ncnn-vulkan-20220728-windows/realsr-ncnn-vulkan.exe"));
        Assert.Null(r.ExtractPath("realsr-ncnn-vulkan-20220728-windows/input.jpg"));

        // Real-ESRGAN's zip has its files at the top, the demo pictures and video stay out.
        Assert.Equal("models/realesrgan-x4plus.bin", UpscaleTools.RealEsrgan.ExtractPath("models/realesrgan-x4plus.bin"));
        Assert.Null(UpscaleTools.RealEsrgan.ExtractPath("onepiece_demo.mp4"));
    }

    [Fact]
    public void The_help_check_knows_each_tool()
    {
        const string waifu = "Usage: waifu2x-ncnn-vulkan -i infile -o outfile [options]...\n  -n noise-level       denoise level (-1/0/1/2/3, default=0)";
        const string realsr = "Usage: realsr-ncnn-vulkan -i infile -o outfile [options]...\n  -m model-path        realsr model path (default=models-DF2K_JPEG)";
        Assert.True(UpscaleTools.Waifu2x.IsUsageText(waifu));
        Assert.False(UpscaleTools.Waifu2x.IsUsageText(realsr));
        Assert.True(UpscaleTools.RealSr.IsUsageText(realsr));
        Assert.False(UpscaleTools.RealEsrgan.IsUsageText(waifu));
        Assert.False(UpscaleTools.Waifu2x.IsUsageText("vkCreateInstance failed -9"));
    }

    [Fact]
    public void Waifu2x_output_keeps_its_picture_and_takes_the_original_alpha()
    {
        // 8x8 original: left half visible, right half cut out; a 2x network output with red padding.
        const int size = 8, network = 2;
        var pad = UpscaleCatalog.Padding(size, size);
        var original = new byte[size * size * 4];
        for (var i = 0; i < size * size; i++)
        {
            original[i * 4] = 40;
            original[i * 4 + 1] = 160;
            original[i * 4 + 2] = 90;
            original[i * 4 + 3] = i % size < size / 2 ? (byte)255 : (byte)0;
        }

        var full = (size + 2 * pad) * network;
        var output = new byte[full * full * 3];
        for (var y = 0; y < full; y++)
        {
            for (var x = 0; x < full; x++)
            {
                var inside = x >= pad * network && x < (pad + size) * network && y >= pad * network && y < (pad + size) * network;
                var i = (y * full + x) * 3;
                output[i] = inside ? (byte)(x % 2 == 0 ? 30 : 50) : (byte)255; // the network's own fine detail
                output[i + 1] = inside ? (byte)160 : (byte)0;
                output[i + 2] = inside ? (byte)90 : (byte)0;
            }
        }

        Assert.True(UpscaleImaging.IsPlausible(original, size, size, output, 3, network, pad));
        var result = UpscaleImaging.ComposeDirect(original, size, size, output, 3, network, pad, 2);
        var w = size * 2;
        Assert.Equal(w * w * 4, result.Length);
        for (var i = 0; i < w * w; i++)
        {
            Assert.InRange(result[i * 4 + 1], 150, 170); // no red padding
            Assert.True(result[i * 4 + 3] is 0 or 255, "a cut-out stays a cut-out");
        }

        // Detail and colour are the network's (alternating 30/50), not smoothed towards the original.
        Assert.Equal(30, result[(3 * w + 2) * 4]);
        Assert.Equal(50, result[(3 * w + 3) * 4]);
        Assert.Equal(255, result[(5 * w + 2) * 4 + 3]);
        Assert.Equal(0, result[(5 * w + w - 2) * 4 + 3]);
    }

    [Fact]
    public void A_black_or_flat_network_picture_is_not_cached()
    {
        // Original: a texel checkerboard 60/200 (it has contrast to lose).
        const int size = 16;
        var pad = UpscaleCatalog.Padding(size, size);
        var original = new byte[size * size * 4];
        for (var i = 0; i < size * size; i++)
        {
            var v = (byte)((i % size + i / size) % 2 == 0 ? 60 : 200);
            original[i * 4] = original[i * 4 + 1] = original[i * 4 + 2] = v;
            original[i * 4 + 3] = 255;
        }

        byte[] Output(int scale, Func<int, int, byte> value)
        {
            var full = (size + 2 * pad) * scale;
            var data = new byte[full * full * 3];
            for (var y = 0; y < full; y++)
            {
                for (var x = 0; x < full; x++)
                    data[(y * full + x) * 3] = data[(y * full + x) * 3 + 1] = data[(y * full + x) * 3 + 2] = value(x, y);
            }

            return data;
        }

        byte Faithful(int x, int y, int scale) => (byte)((((x / scale) - pad + size) % size + ((y / scale) - pad + size) % size) % 2 == 0 ? 60 : 200);
        Assert.True(UpscaleImaging.IsPlausible(original, size, size, Output(2, (x, y) => Faithful(x, y, 2)), 3, 2, pad));
        Assert.True(UpscaleImaging.IsPlausible(original, size, size, Output(4, (x, y) => Faithful(x, y, 4)), 3, 4, pad));
        Assert.False(UpscaleImaging.IsPlausible(original, size, size, Output(2, (_, _) => 0), 3, 2, pad));     // black (seen once from waifu2x)
        Assert.False(UpscaleImaging.IsPlausible(original, size, size, Output(2, (_, _) => 130), 3, 2, pad));   // flat
        Assert.False(UpscaleImaging.IsPlausible(original, size, size, new byte[12], 3, 2, pad));                // too small
    }
}

/// <summary>Which textures each method upscales, checked against the installed game's textures.</summary>
public class UpscaleEligibilityTests
{
    [Fact]
    public void Only_waifu2x_upscales_the_player_colours()
    {
        var dir = GameInstall.Find();
        Assert.NotNull(dir);
        using var files = GameFileSystem.Mount(dir);
        bool Eligible(UpscaleToolSpec tool, string path) => UpscaleCatalog.IsEligible(tool, path, TexFile.Parse(files.Read(path)));

        foreach (var side in new[] { @"textures\sidecolor.tex", @"textures\sidecolorb.tex" })
        {
            Assert.True(Eligible(UpscaleTools.Waifu2x, side));
            Assert.False(Eligible(UpscaleTools.RealEsrgan, side));
            Assert.False(Eligible(UpscaleTools.RealSr, side));
        }

        // Everything else is the same for every method: units, buildings, trees, terrain yes; effects, water, lava no.
        foreach (var tool in UpscaleTools.All)
        {
            Assert.True(Eligible(tool, @"textures\edbhq.tex"));
            Assert.True(Eligible(tool, @"textures\net1.tex"));
            Assert.True(Eligible(tool, @"terrains\teren4.tex"));
            Assert.False(Eligible(tool, @"textures\smoke1.tex"));
            Assert.False(Eligible(tool, @"textures\exp_ar.tex"));
            Assert.False(Eligible(tool, @"terrains\water.tex"));
            Assert.False(Eligible(tool, @"terrains\lava.tex"));
        }

        var all = files.Paths.Where(p => p.EndsWith(".tex", StringComparison.Ordinal)).Select(p => (Path: p, Tex: TexFile.Parse(files.Read(p)))).ToList();
        int Count(UpscaleToolSpec tool) => all.Count(t => UpscaleCatalog.IsEligible(tool, t.Path, t.Tex));
        Assert.Equal(Count(UpscaleTools.RealEsrgan) + 2, Count(UpscaleTools.Waifu2x));
        Assert.Equal(Count(UpscaleTools.RealEsrgan), Count(UpscaleTools.RealSr));
    }
}
