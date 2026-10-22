using System.Text.Json;
using Earth2150.Formats.Tex;

namespace Earth2150.Rendering;

/// <summary>
/// Engine-free rules of the texture caches (<see cref="TextureUpscale"/>, <see cref="TextureUpscaler"/>): which original
/// textures are upscaled, where each frame's result lives, and the manifest written next to them.
/// <para>Upscaled: the textures of units, buildings and scenery (<c>textures\*.tex</c>, every frame, damage states
/// included) and the seven terrain tile sets (<c>terrains\terenN.tex</c>, 512 tiles each). Not upscaled: effects
/// (flags Special or Animated, alpha-blended sprites without damage states, and the plain effect textures named
/// exp_, laser, pysht, shock, smoke, teleport, nexstart), cursors, the interface, menus, water and lava. The side
/// colours (SIDECOLOR, SIDECOLORB: a soft camouflage pattern per player) only with a method that keeps them
/// (<see cref="UpscaleToolSpec.UpscalesSideColours"/>, waifu2x): Real-ESRGAN turns them into speckle, so with it every
/// player colour stays the original.</para>
/// </summary>
public static class UpscaleCatalog
{
    /// <summary>Network used by default: natural detail for the painted textures (the anime models flatten them).</summary>
    public const string DefaultModel = "realesrgan-x4plus";

    /// <summary>Stored size relative to the original by default: the 4× output shrunk to 2× (see ROADMAP).</summary>
    public const int DefaultScale = 2;

    /// <summary>Scale the network runs at (all bundled models do 4×; the result is resampled to the stored scale).</summary>
    public const int NetworkScale = 4;

    /// <summary>Share of the bicubic original mixed back into the result: keeps some of the painted grain.</summary>
    public const float Grain = 0.2f;

    /// <summary>Version of the steps around the network; a cache written by another version is converted again.</summary>
    public const int PipelineVersion = 3;

    public const string ManifestName = "manifest.json";

    private static readonly string[] EffectPrefixes = ["exp_", "laser", "pysht", "shock", "smoke", "teleport", "nexstart", "sidecolor"];

    /// <summary>True if this original texture (normalised path) is upscaled by <paramref name="tool"/>.</summary>
    public static bool IsEligible(UpscaleToolSpec tool, string path, TexFile tex)
    {
        if (IsSideColourSet(path))
            return tool.UpscalesSideColours && tex.Frames.Count > 0 && tex.Frames.All(f => f.Width >= 16 && f.Height >= 16);
        return IsEligible(path, tex);
    }

    /// <summary>Textures\SIDECOLOR*.TEX: the 16 player colours (camouflage patterns tinted per player).</summary>
    public static bool IsSideColourSet(string path) =>
        path.StartsWith("textures\\sidecolor", StringComparison.Ordinal) && path.EndsWith(".tex", StringComparison.Ordinal);

    /// <summary>True if this original texture (normalised path, see GameFileSystem.Normalize) is upscaled by Real-ESRGAN.</summary>
    public static bool IsEligible(string path, TexFile tex)
    {
        if (tex.Frames.Count == 0)
            return false;
        if (IsTerrainTileSet(path))
            return true;
        if (!path.StartsWith("textures\\", StringComparison.Ordinal))
            return false;

        var name = Path.GetFileNameWithoutExtension(path);
        if (EffectPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)))
            return false;

        var frame = tex.Frames[0];
        var flags = tex.Flags | frame.Flags;
        if ((flags & (TexFlags.Special | TexFlags.Animated | TexFlags.Cursor)) != 0)
            return false;
        var damageStates = flags.HasFlag(TexFlags.DamageStates);
        // Alpha sprites are effects (smoke, fire, sparks), except the damage-state textures of trees and plants.
        if (flags.HasFlag(TexFlags.TgaSpriteSheet) && !damageStates)
            return false;
        // Frame animations (more than a building's four damage states).
        if (tex.Frames.Count > 4 && !damageStates)
            return false;
        return frame.Width >= 16 && frame.Height >= 16 && tex.Frames.All(f => f.Width == frame.Width && f.Height == frame.Height);
    }

    /// <summary>Terrains\TERENn.TEX: 512 tiles shown as one texture array (all of them or none are upscaled).</summary>
    public static bool IsTerrainTileSet(string path) =>
        path.StartsWith("terrains\\teren", StringComparison.Ordinal) && path.EndsWith(".tex", StringComparison.Ordinal);

    /// <summary>Mirror padding (source texels per side) around a picture before the network.</summary>
    public static int Padding(int width, int height) => Math.Clamp(Math.Max(width, height) / 8, 4, 16);

    /// <summary>Cache folder of one network and scale, e.g. <c>realesrgan-x4plus-x2</c>.</summary>
    public static string VariantName(string model, int scale) => $"{model}-x{scale}";

    /// <summary>File of one upscaled frame: <c>ROOT\textures\edbhq\0.png</c>, <c>ROOT\terrains\teren1\511.png</c>.</summary>
    public static string FrameFile(string root, string path, int frame)
    {
        var folder = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        return Path.Combine(root, folder, name, frame.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".png");
    }
}

/// <summary>What a texture cache holds (written by <see cref="TextureUpscaler"/> after each run).</summary>
public sealed class UpscaleManifest
{
    public int Version { get; set; } = UpscaleCatalog.PipelineVersion;
    /// <summary>Method that wrote the cache (<see cref="UpscaleToolSpec.Key"/>); manifests written before there were two are Real-ESRGAN's.</summary>
    public string Method { get; set; } = "realesrgan";
    public string Tool { get; set; } = "";
    public string Model { get; set; } = UpscaleCatalog.DefaultModel;
    public int Scale { get; set; } = UpscaleCatalog.DefaultScale;
    public float Grain { get; set; } = UpscaleCatalog.Grain;
    public DateTime Written { get; set; }
    /// <summary>Every eligible frame of the install has its file.</summary>
    public bool Complete { get; set; }
    public int Frames { get; set; }
    public int Converted { get; set; }
    public long Bytes { get; set; }
    public List<UpscaleManifestEntry> Textures { get; set; } = [];

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>Written by <paramref name="tool"/> with its current steps (another method's or an older cache is not used).</summary>
    public bool IsCurrent(UpscaleToolSpec tool) => Method == tool.Key && Version == tool.PipelineVersion;

    public static UpscaleManifest? Read(string file)
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<UpscaleManifest>(File.ReadAllText(file)) : null;
        }
        catch (Exception)
        {
            return null; // unreadable: treated as missing
        }
    }
}

/// <summary>One upscaled texture: original path, frames and sizes.</summary>
public sealed record UpscaleManifestEntry(string Path, int Frames, int Width, int Height, int UpscaledWidth, int UpscaledHeight);
