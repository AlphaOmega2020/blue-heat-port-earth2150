using System.Globalization;
using System.Text.RegularExpressions;

namespace Earth2150.Rendering;

/// <summary>Option "Texturen hochskalieren": the originals, or the cache of one of the external upscalers (values are saved by key, not number).</summary>
public enum UpscaleMethod
{
    Off,
    /// <summary>Real-ESRGAN (realesrgan-x4plus, 4× shrunk to 2×): sharp, adds fine detail of its own.</summary>
    RealEsrgan,
    /// <summary>waifu2x (upconv_7_photo, noise level 0, 2×): stays close to the original, only cleaner and sharper.</summary>
    Waifu2x,
    /// <summary>RealSR (DF2K, 4× shrunk to 2×): the sharpest and most detailed, can look grainy.</summary>
    RealSr,
}

/// <summary>
/// Engine-free facts of one external upscaler (the Godot side is <see cref="UpscaleTool"/>): the pinned official
/// download, which files are taken from its zip, the command line of a folder run, the scale its network works at, how
/// its output is finished (<see cref="UpscaleImaging"/>) and where its cache lives. Every method has its own cache
/// folder and manifest, so switching methods never mixes their frames.
/// </summary>
public sealed class UpscaleToolSpec
{
    public required UpscaleMethod Method { get; init; }
    /// <summary>Settings value, <c>--upscale=</c> value and cache folder: <c>realesrgan</c>, <c>waifu2x</c>.</summary>
    public required string Key { get; init; }
    /// <summary>Name shown to the player (a proper name, not translated).</summary>
    public required string Name { get; init; }
    public required string ExeName { get; init; }
    public required string DownloadUrl { get; init; }
    public required string DownloadSha256 { get; init; }
    public required long DownloadBytes { get; init; }
    public required string Version { get; init; }
    public required string SourceUrl { get; init; }
    /// <summary>Program or folder given by hand: <c>--realesrgan=PATH</c>, <c>--waifu2x=PATH</c>.</summary>
    public required string PathArgument { get; init; }
    public required string EnvironmentVariable { get; init; }
    public required string DefaultDirectory { get; init; }
    /// <summary>Folder every entry of the zip sits in ("" when the files are at its top).</summary>
    public required string ZipRoot { get; init; }
    /// <summary>Files taken from the zip, relative to <see cref="ZipRoot"/> (the demo pictures and video are left out).</summary>
    public required Regex WantedEntry { get; init; }
    /// <summary>A line of the program's usage text that <c>-h</c> must print.</summary>
    public required string HelpMarker { get; init; }
    public required string DefaultModel { get; init; }
    /// <summary>Scale the network runs at; its output is resampled to the stored scale.</summary>
    public required int NetworkScale { get; init; }
    /// <summary>Version of the steps around the network; a cache written by another version is converted again.</summary>
    public required int PipelineVersion { get; init; }
    /// <summary>
    /// Finishing: true mixes some of the bicubic original back in, restores the fine contrast and takes the colour of the
    /// original (<see cref="UpscaleImaging.Compose"/>, for a network that invents detail and smooths the painted grain);
    /// false keeps the network's picture and only gives it the original's alpha (<see cref="UpscaleImaging.ComposeDirect"/>).
    /// </summary>
    public required bool RestoreOriginal { get; init; }
    /// <summary>The player colour textures (SIDECOLOR*) are upscaled too (a method that keeps their soft pattern).</summary>
    public required bool UpscalesSideColours { get; init; }

    /// <summary>
    /// Cache folder name of one network and stored scale, e.g. <c>realesrgan-x4plus-x2</c>, <c>waifu2x-upconv_7_photo-n0-x2</c>,
    /// <c>realsr-DF2K-x2</c>.
    /// </summary>
    public string VariantName(string model, int scale) =>
        Method == UpscaleMethod.RealEsrgan ? UpscaleCatalog.VariantName(model, scale) : $"{Key}-{model}-x{scale}";

    /// <summary>
    /// Cache folder of one network and scale: with <c>--texture-cache=DIR</c> (<paramref name="explicitBase"/>) the variant
    /// folder in DIR (the variant names differ per method), else <c>&lt;user cache root&gt;/&lt;key&gt;/&lt;variant&gt;</c>.
    /// </summary>
    public string CacheDirectory(string? explicitBase, string userCacheRoot, string model, int scale) =>
        explicitBase != null ? Path.Combine(explicitBase, VariantName(model, scale)) : Path.Combine(userCacheRoot, Key, VariantName(model, scale));

    /// <summary>The program's arguments for upscaling every picture of <paramref name="input"/> into <paramref name="output"/> (PNG).</summary>
    public IReadOnlyList<string> Arguments(string input, string output, string model, string exe)
    {
        var tool = Path.GetDirectoryName(exe) ?? "";
        var scale = NetworkScale.ToString(CultureInfo.InvariantCulture);
        if (Method == UpscaleMethod.Waifu2x)
        {
            var (folder, noise) = UpscaleTools.Waifu2xModel(model);
            return ["-i", input, "-o", output, "-n", noise.ToString(CultureInfo.InvariantCulture), "-s", scale, "-m", Path.Combine(tool, "models-" + folder), "-f", "png"];
        }

        if (Method == UpscaleMethod.RealSr)
            return ["-i", input, "-o", output, "-s", scale, "-m", Path.Combine(tool, "models-" + model), "-f", "png"];

        return ["-i", input, "-o", output, "-n", model, "-s", scale, "-m", Path.Combine(tool, "models"), "-f", "png"];
    }

    /// <summary>The model files the run needs next to the program.</summary>
    public IReadOnlyList<string> ModelFiles(string exe, string model)
    {
        var tool = Path.GetDirectoryName(exe) ?? "";
        if (Method == UpscaleMethod.Waifu2x)
        {
            var (folder, noise) = UpscaleTools.Waifu2xModel(model);
            var name = (noise < 0 ? "" : $"noise{noise}_") + $"scale{NetworkScale}.0x_model";
            return [Path.Combine(tool, "models-" + folder, name + ".param"), Path.Combine(tool, "models-" + folder, name + ".bin")];
        }

        if (Method == UpscaleMethod.RealSr)
            return [Path.Combine(tool, "models-" + model, $"x{NetworkScale}.param"), Path.Combine(tool, "models-" + model, $"x{NetworkScale}.bin")];

        return [Path.Combine(tool, "models", model + ".param"), Path.Combine(tool, "models", model + ".bin")];
    }

    /// <summary>Where a zip entry is unpacked to, relative to the tool folder, or null if it is not wanted (fixed names only).</summary>
    public string? ExtractPath(string entry)
    {
        var name = entry.Replace('\\', '/');
        if (!name.StartsWith(ZipRoot, StringComparison.Ordinal))
            return null;
        name = name[ZipRoot.Length..];
        return WantedEntry.IsMatch(name) && !name.Contains("..", StringComparison.Ordinal) ? name : null;
    }

    /// <summary>True if the text <c>-h</c> printed is this program's usage text.</summary>
    public bool IsUsageText(string text) =>
        text.Contains(Path.GetFileNameWithoutExtension(ExeName), StringComparison.OrdinalIgnoreCase) && text.Contains(HelpMarker, StringComparison.Ordinal);

    public override string ToString() => Name;
}

/// <summary>The upscalers the option offers, and how the option is read from settings and the command line.</summary>
public static partial class UpscaleTools
{
    /// <summary>
    /// The official Windows build of Real-ESRGAN (realesrgan-ncnn-vulkan 20220424 from release v0.2.5.0, BSD-3-Clause,
    /// by Xintao Wang; 45,474,481 bytes as in GitHub's asset listing by xinntao).
    /// </summary>
    public static readonly UpscaleToolSpec RealEsrgan = new()
    {
        Method = UpscaleMethod.RealEsrgan,
        Key = "realesrgan",
        Name = "Real-ESRGAN",
        ExeName = "realesrgan-ncnn-vulkan.exe",
        DownloadUrl = "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-windows.zip",
        DownloadSha256 = "abc02804e17982a3be33675e4d471e91ea374e65b70167abc09e31acb412802d",
        DownloadBytes = 45_474_481,
        Version = "realesrgan-ncnn-vulkan 20220424 (Real-ESRGAN v0.2.5.0)",
        SourceUrl = "https://github.com/xinntao/Real-ESRGAN",
        PathArgument = "--realesrgan",
        EnvironmentVariable = "EARTH2150_REALESRGAN",
        DefaultDirectory = "user://tools/realesrgan",
        ZipRoot = "",
        WantedEntry = RealEsrganEntry(),
        HelpMarker = "-n model-name",
        DefaultModel = UpscaleCatalog.DefaultModel,
        NetworkScale = UpscaleCatalog.NetworkScale,
        PipelineVersion = UpscaleCatalog.PipelineVersion,
        RestoreOriginal = true,
        UpscalesSideColours = false,
    };

    /// <summary>
    /// The official Windows build of waifu2x-ncnn-vulkan by nihui (release 20250915, MIT; 35,497,352 bytes and the
    /// SHA-256 as in GitHub's asset listing, built by the project's release workflow). Model upconv_7_photo at noise
    /// level 0: the faithful counterpart to Real-ESRGAN (see docs/ROADMAP.md).
    /// </summary>
    public static readonly UpscaleToolSpec Waifu2x = new()
    {
        Method = UpscaleMethod.Waifu2x,
        Key = "waifu2x",
        Name = "waifu2x",
        ExeName = "waifu2x-ncnn-vulkan.exe",
        DownloadUrl = "https://github.com/nihui/waifu2x-ncnn-vulkan/releases/download/20250915/waifu2x-ncnn-vulkan-20250915-windows.zip",
        DownloadSha256 = "7425be94b94e4c8f37a1e433ac0e0100c43790e2c37418f4b65d8235adfbdc87",
        DownloadBytes = 35_497_352,
        Version = "waifu2x-ncnn-vulkan 20250915",
        SourceUrl = "https://github.com/nihui/waifu2x-ncnn-vulkan",
        PathArgument = "--waifu2x",
        EnvironmentVariable = "EARTH2150_WAIFU2X",
        DefaultDirectory = "user://tools/waifu2x",
        ZipRoot = "waifu2x-ncnn-vulkan-20250915-windows/",
        WantedEntry = Waifu2xEntry(),
        HelpMarker = "-n noise-level",
        DefaultModel = "upconv_7_photo-n0",
        NetworkScale = 2,
        PipelineVersion = 1,
        RestoreOriginal = false,
        UpscalesSideColours = true,
    };

    /// <summary>
    /// The official Windows build of RealSR by nihui (realsr-ncnn-vulkan 20220728, MIT; the network RealSR by Xiaozhong
    /// Ji et al., Tencent YouTu Lab, Apache-2.0; 64,005,701 bytes as in GitHub's asset listing, built by the project's
    /// release workflow; GitHub lists no digest for it, the SHA-256 is of that asset). Model DF2K at 4×, finished like
    /// Real-ESRGAN: the sharpest and most detailed method, but grainy where the original is noisy.
    /// </summary>
    public static readonly UpscaleToolSpec RealSr = new()
    {
        Method = UpscaleMethod.RealSr,
        Key = "realsr",
        Name = "RealSR",
        ExeName = "realsr-ncnn-vulkan.exe",
        DownloadUrl = "https://github.com/nihui/realsr-ncnn-vulkan/releases/download/20220728/realsr-ncnn-vulkan-20220728-windows.zip",
        DownloadSha256 = "db77ca8247642e2b694f1ce0fed3d91f557b75464ff343f5168465fe414223b3",
        DownloadBytes = 64_005_701,
        Version = "realsr-ncnn-vulkan 20220728",
        SourceUrl = "https://github.com/nihui/realsr-ncnn-vulkan",
        PathArgument = "--realsr",
        EnvironmentVariable = "EARTH2150_REALSR",
        DefaultDirectory = "user://tools/realsr",
        ZipRoot = "realsr-ncnn-vulkan-20220728-windows/",
        WantedEntry = RealSrEntry(),
        HelpMarker = "realsr model path",
        DefaultModel = "DF2K",
        NetworkScale = 4,
        PipelineVersion = 1,
        RestoreOriginal = true,
        UpscalesSideColours = false,
    };

    /// <summary>The methods in the order the option shows them (waifu2x is recommended).</summary>
    public static IReadOnlyList<UpscaleToolSpec> All { get; } = [Waifu2x, RealEsrgan, RealSr];

    public static UpscaleToolSpec? For(UpscaleMethod method) => All.FirstOrDefault(t => t.Method == method);

    [GeneratedRegex(@"^(realesrgan-ncnn-vulkan\.exe|vcomp140d?\.dll|README_windows\.md|models/[A-Za-z0-9_.-]+\.(param|bin))$")]
    private static partial Regex RealEsrganEntry();

    [GeneratedRegex(@"^(waifu2x-ncnn-vulkan\.exe|vcomp140d?\.dll|README\.md|LICENSE|models-[A-Za-z0-9_]+/[A-Za-z0-9_.-]+\.(param|bin))$")]
    private static partial Regex Waifu2xEntry();

    [GeneratedRegex(@"^(realsr-ncnn-vulkan\.exe|vcomp140d?\.dll|README\.md|LICENSE|models-[A-Za-z0-9_]+/[A-Za-z0-9_.-]+\.(param|bin))$")]
    private static partial Regex RealSrEntry();

    /// <summary>A waifu2x model name: the folder <c>models-NAME</c> and the noise level, e.g. <c>upconv_7_photo-n0</c>, <c>cunet-n-1</c>.</summary>
    public static (string Folder, int Noise) Waifu2xModel(string model)
    {
        var at = model.LastIndexOf("-n", StringComparison.Ordinal);
        if (at > 0 && int.TryParse(model[(at + 2)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var noise) && noise is >= -1 and <= 3)
            return (model[..at], noise);
        return (model, 0);
    }

    /// <summary>Settings and <c>--upscale=</c> value of a method.</summary>
    public static string Key(UpscaleMethod method) => For(method)?.Key ?? "off";

    /// <summary>
    /// A method from a settings or <c>--upscale=</c> value: <c>off</c> (also false, 0, aus), <c>on</c> (also true, 1;
    /// Real-ESRGAN, the method of builds with the on/off switch), <c>realesrgan</c>, <c>waifu2x</c>, <c>realsr</c>. Null if
    /// unknown.
    /// </summary>
    public static UpscaleMethod? Parse(string? value)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "off" or "false" or "0" or "aus" or "none":
                return UpscaleMethod.Off;
            case "on" or "true" or "1" or "realesrgan" or "real-esrgan" or "esrgan":
                return UpscaleMethod.RealEsrgan;
            case "waifu2x" or "w2x":
                return UpscaleMethod.Waifu2x;
            case "realsr" or "real-sr":
                return UpscaleMethod.RealSr;
            default:
                return null;
        }
    }

    /// <summary>
    /// The saved choice: <c>[graphics] upscale_method</c> when it holds a known method, else the older switch
    /// <c>upscale_textures</c> (true was Real-ESRGAN), else off.
    /// </summary>
    public static UpscaleMethod FromSettings(string? method, bool? legacySwitch) =>
        Parse(method) ?? (legacySwitch == true ? UpscaleMethod.RealEsrgan : UpscaleMethod.Off);
}
