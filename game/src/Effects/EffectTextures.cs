using Earth2150.Core;
using Earth2150.Formats.Tex;
using Earth2150.Formats.Wd;
using Earth2150.Rendering;
using Godot;

namespace Earth2150.Effects;

/// <summary>
/// A TEX file prepared for effects. Every frame of the file (one for a sprite sheet, N for a container such as
/// Tracks.tex or nexsfera3x.tex) becomes a layer of one <see cref="Texture2DArray"/>, so sprite-sheet cells and
/// container frames are both selected in the shader without swapping materials. Decals cannot sample arrays, so
/// per-frame <see cref="ImageTexture"/>s are created on demand.
/// </summary>
public sealed class EffectTexture
{
    private readonly Image[] _images;
    private ImageTexture?[]? _frames;

    public string Path { get; }
    public Texture2DArray Array { get; }
    public int FrameCount => _images.Length;
    public int Width { get; }
    public int Height { get; }

    internal EffectTexture(string path, Image[] images)
    {
        Path = path;
        _images = images;
        Width = images[0].GetWidth();
        Height = images[0].GetHeight();
        Array = new Texture2DArray { ResourceName = path };
        var error = Array.CreateFromImages(new Godot.Collections.Array<Image>(images));
        if (error != Error.Ok)
            GD.PushWarning($"Effect texture {path}: Texture2DArray creation failed ({error}).");
    }

    /// <summary>Frame <paramref name="index"/> (wrapped into range) as a standalone texture, e.g. for decals.</summary>
    public ImageTexture GetFrame(int index)
    {
        _frames ??= new ImageTexture?[_images.Length];
        index = WrapFrame(index);
        return _frames[index] ??= ImageTexture.CreateFromImage(_images[index]);
    }

    /// <summary>Container frame lookup: the original binds <c>first + index</c> through the texture's own frame list.</summary>
    public int WrapFrame(int index) => ((index % FrameCount) + FrameCount) % FrameCount;
}

/// <summary>Loads and caches effect textures from the mounted game data.</summary>
public static class EffectTextures
{
    /// <summary>The original falls back to this texture whenever a referenced one cannot be opened.</summary>
    public const string DefaultTexturePath = "Textures\\Default.tex";

    private static readonly Dictionary<string, EffectTexture?> Cache = new();
    private static EffectTexture? _white;
    private static EffectTexture? _softDot;

    public static EffectTexture? Get(string path)
    {
        if (string.IsNullOrEmpty(path))
            return null;

        var key = GameFileSystem.Normalize(path);
        if (Cache.TryGetValue(key, out var cached))
            return cached;

        var texture = Load(key);
        if (texture == null && key != GameFileSystem.Normalize(DefaultTexturePath))
        {
            GD.PushWarning($"Effect texture '{path}' missing; using {DefaultTexturePath} like the original.");
            texture = Get(DefaultTexturePath);
        }

        Cache[key] = texture;
        return texture;
    }

    /// <summary>1x1 white texture for untextured primitives.</summary>
    public static EffectTexture White => _white ??= new EffectTexture("white", [Image.CreateFromData(1, 1, false, Image.Format.Rgba8, [255, 255, 255, 255])]);

    /// <summary>Procedural soft radial dot, used for records that reference no texture.</summary>
    public static EffectTexture SoftDot => _softDot ??= new EffectTexture("soft-dot", [CreateSoftDot(64)]);

    /// <summary>Procedural soft horizontal band (strip texture), the fallback for untextured shockwave rings.</summary>
    public static EffectTexture SoftBand => _softBand ??= new EffectTexture("soft-band", [CreateSoftBand(64)]);

    public static void Clear()
    {
        Cache.Clear();
        _white = null;
        _softDot = null;
        _softBand = null;
    }

    private static EffectTexture? _softBand;

    private static Image CreateSoftBand(int size)
    {
        var data = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            var v = Mathf.Abs((y + 0.5f) / size * 2f - 1f);
            var a = (byte)(Mathf.Pow(Mathf.Clamp(1f - v * 1.6f, 0f, 1f), 2f) * 255f);
            for (var x = 0; x < size; x++)
            {
                var i = (y * size + x) * 4;
                data[i] = data[i + 1] = data[i + 2] = 255;
                data[i + 3] = a;
            }
        }

        var image = Image.CreateFromData(size, size, false, Image.Format.Rgba8, data);
        image.GenerateMipmaps();
        return image;
    }

    private static EffectTexture? Load(string key)
    {
        var entry = GameAssets.RequireFiles().Find(key);
        if (entry == null)
            return null;

        try
        {
            var tex = TexFile.Parse(entry.Read());
            var images = new Image[tex.Frames.Count];
            for (var i = 0; i < images.Length; i++)
            {
                var image = TextureFactory.CreateImage(tex.Frames[i]);
                if (i > 0 && (image.GetWidth() != images[0].GetWidth() || image.GetHeight() != images[0].GetHeight()))
                {
                    image.Resize(images[0].GetWidth(), images[0].GetHeight());
                    image.GenerateMipmaps();
                }

                images[i] = image;
            }

            return images.Length == 0 ? null : new EffectTexture(key, images);
        }
        catch (Exception e)
        {
            GD.PushWarning($"Effect texture {key}: {e.Message}");
            return null;
        }
    }

    private static Image CreateSoftDot(int size)
    {
        var data = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var dx = (x + 0.5f) / size * 2f - 1f;
                var dy = (y + 0.5f) / size * 2f - 1f;
                var falloff = Mathf.Clamp(1f - Mathf.Sqrt(dx * dx + dy * dy), 0f, 1f);
                var i = (y * size + x) * 4;
                data[i] = data[i + 1] = data[i + 2] = 255;
                data[i + 3] = (byte)(falloff * falloff * 255f);
            }
        }

        var image = Image.CreateFromData(size, size, false, Image.Format.Rgba8, data);
        image.GenerateMipmaps();
        return image;
    }
}
