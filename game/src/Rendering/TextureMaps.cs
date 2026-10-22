using Godot;

namespace Earth2150.Rendering;

/// <summary>
/// Material maps derived from an original diffuse texture (no hand-made art), for <see cref="MaterialFactory"/>:
/// a normal map from its luminance (panel lines become grooves, painted highlights raised), and an ORM map
/// (R = occlusion, G = roughness, B = metallic) from colour heuristics: grey mid-tone panels read as worn metal,
/// saturated paint as painted metal, dark texels as rough. Also keeps alpha-tested textures from thinning out in
/// their smaller mips.
/// </summary>
public static class TextureMaps
{
    /// <summary>Relief of generated normal maps: luminance steps per texel become slopes of this factor.</summary>
    private const float NormalStrength = 2f;

    /// <summary>
    /// Normal map (OpenGL convention, as Godot expects: green = up in the image) of the image's luminance,
    /// lightly blurred so painted noise does not turn into glitter. Mipmapped. <paramref name="relief"/> scales the
    /// slopes: an upscaled texture passes its scale, so the relief per original texel stays the same.
    /// </summary>
    public static ImageTexture NormalMap(Image source, float relief = 1f) => ImageTexture.CreateFromImage(NormalMapImage(source, relief));

    /// <summary>The image of <see cref="NormalMap"/> (no texture yet, so it can be made off the main thread).</summary>
    public static Image NormalMapImage(Image source, float relief = 1f)
    {
        var (width, height, rgba) = Pixels(source);
        var luminance = Blur(Luminance(rgba), width, height);
        float H(int x, int y) => luminance[Math.Clamp(y, 0, height - 1) * width + Math.Clamp(x, 0, width - 1)];

        var data = new byte[width * height * 4];
        var scale = NormalStrength * relief / 8f;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var gx = H(x + 1, y - 1) + 2 * H(x + 1, y) + H(x + 1, y + 1) - H(x - 1, y - 1) - 2 * H(x - 1, y) - H(x - 1, y + 1);
                var gy = H(x - 1, y + 1) + 2 * H(x, y + 1) + H(x + 1, y + 1) - H(x - 1, y - 1) - 2 * H(x, y - 1) - H(x + 1, y - 1);
                // Image rows grow downwards; the green channel points up.
                var n = new Vector3(-gx * scale, gy * scale, 1f).Normalized();
                var i = (y * width + x) * 4;
                data[i] = (byte)(n.X * 127.5f + 127.5f);
                data[i + 1] = (byte)(n.Y * 127.5f + 127.5f);
                data[i + 2] = (byte)(n.Z * 127.5f + 127.5f);
                data[i + 3] = 255;
            }
        }

        var image = Image.CreateFromData(width, height, false, Image.Format.Rgba8, data);
        image.GenerateMipmaps();
        return image;
    }

    /// <summary>
    /// ORM map (R = ambient occlusion from crevices darker than their surroundings, G = roughness, B = metallic).
    /// <paramref name="painted"/> marks surfaces that are paint all over (side colours, banners). Mipmapped.
    /// </summary>
    public static ImageTexture OrmMap(Image source, bool painted) => ImageTexture.CreateFromImage(OrmMapImage(source, painted));

    /// <summary>The image of <see cref="OrmMap"/> (no texture yet, so it can be made off the main thread).</summary>
    public static Image OrmMapImage(Image source, bool painted)
    {
        var (width, height, rgba) = Pixels(source);
        var luminance = Luminance(rgba);
        var surroundings = Blur(Blur(luminance, width, height), width, height);
        var data = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            float r = rgba[i * 4] / 255f, g = rgba[i * 4 + 1] / 255f, b = rgba[i * 4 + 2] / 255f;
            var max = Math.Max(r, Math.Max(g, b));
            var saturation = max > 0.01f ? (max - Math.Min(r, Math.Min(g, b))) / max : 0f;
            var l = luminance[i];

            float roughness, metallic;
            if (painted)
            {
                roughness = 0.42f + (1f - l) * 0.15f;
                metallic = 0.15f;
            }
            else
            {
                // Grey mid-tones: bare or worn metal; saturated colour: paint; dark: rubber, grime, painted shadow.
                var metal = SmoothStep(0.28f, 0.1f, saturation) * SmoothStep(0.18f, 0.42f, l) * SmoothStep(0.97f, 0.8f, l);
                var dark = SmoothStep(0.22f, 0.06f, l);
                metallic = metal * 0.55f;
                roughness = Lerp(0.66f, 0.42f, metal);
                roughness = Lerp(roughness, 0.9f, dark);
            }

            var cavity = Math.Clamp((surroundings[i] - l) * 2.5f, 0f, 0.45f);
            data[i * 4] = (byte)((1f - cavity) * 255f + 0.5f);
            data[i * 4 + 1] = (byte)(Math.Clamp(roughness, 0f, 1f) * 255f + 0.5f);
            data[i * 4 + 2] = (byte)(Math.Clamp(metallic, 0f, 1f) * 255f + 0.5f);
            data[i * 4 + 3] = 255;
        }

        var image = Image.CreateFromData(width, height, false, Image.Format.Rgba8, data);
        image.GenerateMipmaps();
        return image;
    }

    /// <summary>
    /// Scales the alpha of every mip so the share of texels above <paramref name="cutoff"/> matches mip 0: alpha-tested
    /// foliage and railings keep their density from afar instead of dissolving.
    /// </summary>
    public static void PreserveAlphaCoverage(Image image, float cutoff = 0.5f)
    {
        if (!image.HasMipmaps() || image.GetFormat() != Image.Format.Rgba8)
            return;

        var data = image.GetData();
        var width = image.GetWidth();
        var height = image.GetHeight();
        var target = -1f;
        var offset = 0;
        for (var level = 0; width > 0 && height > 0 && offset < data.Length; level++)
        {
            var count = width * height;
            if (level == 0)
            {
                target = Coverage(data, offset, count, 1f, cutoff);
            }
            else if (target > 0f)
            {
                // Binary search for the scale that restores the coverage of mip 0.
                float low = 0.5f, high = 8f;
                for (var step = 0; step < 12; step++)
                {
                    var mid = (low + high) / 2f;
                    if (Coverage(data, offset, count, mid, cutoff) < target)
                        low = mid;
                    else
                        high = mid;
                }

                for (var i = 0; i < count; i++)
                    data[offset + i * 4 + 3] = (byte)Math.Min(data[offset + i * 4 + 3] * high + 0.5f, 255f);
            }

            offset += count * 4;
            if (width == 1 && height == 1)
                break;
            width = Math.Max(width / 2, 1);
            height = Math.Max(height / 2, 1);
        }

        image.SetData(image.GetWidth(), image.GetHeight(), true, Image.Format.Rgba8, data);
    }

    private static float Coverage(byte[] data, int offset, int count, float scale, float cutoff)
    {
        var limit = cutoff * 255f;
        var covered = 0;
        for (var i = 0; i < count; i++)
        {
            if (data[offset + i * 4 + 3] * scale > limit)
                covered++;
        }

        return covered / (float)count;
    }

    /// <summary>Mip 0 of an image as RGBA8 bytes.</summary>
    private static (int Width, int Height, byte[] Rgba) Pixels(Image source)
    {
        var image = source;
        if (image.GetFormat() != Image.Format.Rgba8 || image.HasMipmaps())
        {
            image = (Image)source.Duplicate();
            image.ClearMipmaps();
            image.Convert(Image.Format.Rgba8);
        }

        return (image.GetWidth(), image.GetHeight(), image.GetData());
    }

    private static float[] Luminance(byte[] rgba)
    {
        var result = new float[rgba.Length / 4];
        for (var i = 0; i < result.Length; i++)
            result[i] = (0.299f * rgba[i * 4] + 0.587f * rgba[i * 4 + 1] + 0.114f * rgba[i * 4 + 2]) / 255f;
        return result;
    }

    /// <summary>3x3 binomial blur with clamped borders.</summary>
    private static float[] Blur(float[] source, int width, int height)
    {
        var result = new float[source.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                float sum = 0f, weight = 0f;
                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var w = (dx == 0 ? 2f : 1f) * (dy == 0 ? 2f : 1f);
                        sum += source[Math.Clamp(y + dy, 0, height - 1) * width + Math.Clamp(x + dx, 0, width - 1)] * w;
                        weight += w;
                    }
                }

                result[y * width + x] = sum / weight;
            }
        }

        return result;
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
