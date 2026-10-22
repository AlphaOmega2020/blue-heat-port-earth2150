using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Formats.Tex;
using Earth2150.Rendering;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Textures the terrain shader (shaders/terrain.gdshader) derives from an original tile set, built once per set and
/// cached: normal maps of all 512 tiles from their luminance, and per terrain type a tileable detail texture made from
/// that type's plain tiles. Also packs the corner terrain types of every cell, which the detail layer needs.
/// Nothing is painted by hand; everything comes from the player's own tile sets.
/// </summary>
public static class TerrainTextures
{
    /// <summary>Terrain types per tile set (corner codes have 3 bits); plain tiles of type t are t * 16 + 0..7.</summary>
    public const int TypeCount = 8;

    /// <summary>Relief of the tile normal maps: luminance steps per texel become slopes of this factor.</summary>
    private const float TileStrength = 2.2f;
    private const float DetailStrength = 2.6f;
    /// <summary>Box blur radius (texels) whose result the detail luminance is measured against (a high-pass).</summary>
    private const int DetailBlurRadius = 6;

    private static readonly Dictionary<int, Texture2DArray> Normals = new();
    private static readonly Dictionary<int, (Texture2DArray Detail, Vector3[] Colors)> TypeSets = new();
    private static readonly Dictionary<int, ushort[]?> Codes = new();
    private static readonly float[] SrgbToLinear = Enumerable.Range(0, 256).Select(i =>
    {
        var c = i / 255f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }).ToArray();

    /// <summary>
    /// Normal maps of the tiles of Terrains\TERENn.TEX (same layers as <see cref="TerrainRenderer.LoadTileSet"/>):
    /// RGB = normal in tile uv space (u right, v down, z up), A = height (luminance). Mipmapped, cached.
    /// </summary>
    public static Texture2DArray TileNormals(int number)
    {
        if (Normals.TryGetValue(number, out var cached))
            return cached;

        var array = ArrayOf(NormalImages(LoadTiles(number)));
        Normals[number] = array;
        return array;
    }

    /// <summary>The layers of <see cref="TileNormals"/> (mipmapped images; any thread).</summary>
    private static List<Image> NormalImages(IReadOnlyList<TexImage> frames)
    {
        var strength = TileStrength * TexelScale(frames);
        var images = new Image[frames.Count];
        Parallel.For(0, frames.Count, t =>
        {
            var height = Luminance(frames[t].Mips[0]);
            var data = NormalMap(height, frames[t].Width, frames[t].Height, strength, wrap: false);
            for (var i = 0; i < height.Length; i++)
                data[i * 4 + 3] = (byte)Math.Clamp(height[i] * 255f + 0.5f, 0f, 255f);
            var image = Image.CreateFromData(frames[t].Width, frames[t].Height, false, Image.Format.Rgba8, data);
            image.GenerateMipmaps();
            images[t] = image;
        });
        return [.. images];
    }

    private static Texture2DArray ArrayOf(IEnumerable<Image> images)
    {
        var layers = new Godot.Collections.Array<Image>();
        foreach (var image in images)
            layers.Add(image);
        var array = new Texture2DArray();
        array.CreateFromImages(layers);
        return array;
    }

    /// <summary>
    /// Per terrain type a tileable 2x2 arrangement of its first four plain tiles: RG = normal xy, B = linear luminance
    /// relative to its blurred surroundings × 0.5 (fine grain only), plus each type's average linear colour.
    /// </summary>
    public static (Texture2DArray Detail, Vector3[] Colors) TypeDetail(int number)
    {
        if (TypeSets.TryGetValue(number, out var cached))
            return cached;

        var (images, colors) = DetailImages(LoadTiles(number));
        TypeSets[number] = (ArrayOf(images), colors);
        return TypeSets[number];
    }

    /// <summary>The layers and type colours of <see cref="TypeDetail"/> (any thread).</summary>
    private static (List<Image> Images, Vector3[] Colors) DetailImages(IReadOnlyList<TexImage> frames)
    {
        var tile = frames[0].Width;
        var size = tile * 2;
        var texelScale = TexelScale(frames);
        var colors = new Vector3[TypeCount];
        var layers = new byte[TypeCount][];
        Parallel.For(0, TypeCount, type =>
        {
            var rgba = TypeBlock(frames, type);
            var linear = new float[size * size];
            var sum = Vector3.Zero;
            for (var i = 0; i < linear.Length; i++)
            {
                float r = SrgbToLinear[rgba[i * 4]], g = SrgbToLinear[rgba[i * 4 + 1]], b = SrgbToLinear[rgba[i * 4 + 2]];
                linear[i] = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                sum += new Vector3(r, g, b);
            }

            colors[type] = sum / linear.Length;
            var blurred = BoxBlurWrap(linear, size, size, (int)MathF.Round(DetailBlurRadius * texelScale));
            var data = NormalMap(Luminance(rgba), size, size, DetailStrength * texelScale, wrap: true);
            for (var i = 0; i < linear.Length; i++)
            {
                data[i * 4 + 2] = (byte)Math.Clamp(linear[i] / Math.Max(blurred[i], 1e-4f) * 0.5f * 255f + 0.5f, 0f, 255f);
                data[i * 4 + 3] = 255;
            }

            layers[type] = data;
        });

        var images = new List<Image>();
        foreach (var data in layers)
        {
            var image = Image.CreateFromData(size, size, false, Image.Format.Rgba8, data);
            image.GenerateMipmaps();
            images.Add(image);
        }

        return (images, colors);
    }

    private static readonly Dictionary<int, Texture2DArray> TypeAlbedos = new();

    /// <summary>
    /// Per terrain type the same tileable 2x2 block of plain tiles in colour (mipmapped), which the terrain shader
    /// projects from the side onto cliffs, where the top-down tile would stretch. Cached.
    /// </summary>
    public static Texture2DArray TypeAlbedo(int number)
    {
        if (TypeAlbedos.TryGetValue(number, out var cached))
            return cached;

        var array = ArrayOf(AlbedoImages(LoadTiles(number)));
        TypeAlbedos[number] = array;
        return array;
    }

    /// <summary>The layers of <see cref="TypeAlbedo"/> (any thread).</summary>
    private static List<Image> AlbedoImages(IReadOnlyList<TexImage> frames)
    {
        var size = frames[0].Width * 2;
        var images = new List<Image>();
        for (var type = 0; type < TypeCount; type++)
        {
            var image = Image.CreateFromData(size, size, false, Image.Format.Rgba8, TypeBlock(frames, type));
            image.GenerateMipmaps();
            images.Add(image);
        }

        return images;
    }

    /// <summary>A tile set and everything derived from it, made off the main thread for a texture switch (<see cref="Prepare"/>).</summary>
    public sealed class PreparedSet
    {
        public required int Number { get; init; }
        public required List<Image> Tiles { get; init; }
        public required List<Image> Normals { get; init; }
        public required List<Image> Detail { get; init; }
        public required Vector3[] Colors { get; init; }
        public required List<Image> Albedo { get; init; }
    }

    /// <summary>The tile sets whose textures are built (in use by a terrain or its derived layers).</summary>
    public static IEnumerable<int> LoadedSets => Normals.Keys.Concat(TypeSets.Keys).Concat(TypeAlbedos.Keys).Concat(TerrainRenderer.LoadedTileSets).Distinct();

    /// <summary>
    /// Any thread: tile set <paramref name="number"/> as <paramref name="method"/> shows it (all upscaled tiles when its
    /// cache has every one, else the originals) with its normal maps and detail layers.
    /// </summary>
    public static PreparedSet Prepare(UpscaleMethod method, int number)
    {
        var original = TexFile.Parse(GameAssets.RequireFiles().Read($"Terrains\\TEREN{number}.TEX")).Frames;
        var frames = TextureUpscale.LoadFramesFrom(method, $"terrains\\teren{number}.tex", original.Count) ?? original;
        var tiles = new Image[frames.Count];
        Parallel.For(0, frames.Count, t => tiles[t] = TextureFactory.CreateImage(frames[t]));
        var (detail, colors) = DetailImages(frames);
        return new PreparedSet
        {
            Number = number, Tiles = [.. tiles], Normals = NormalImages(frames), Detail = detail, Colors = colors, Albedo = AlbedoImages(frames),
        };
    }

    /// <summary>Main thread, after the switch (<see cref="TextureUpscale.Switched"/> emptied the caches): the prepared set becomes the cached one.</summary>
    public static void Install(PreparedSet set)
    {
        TerrainRenderer.InstallTileSet(set.Number, ArrayOf(set.Tiles));
        Normals[set.Number] = ArrayOf(set.Normals);
        TypeSets[set.Number] = (ArrayOf(set.Detail), set.Colors);
        TypeAlbedos[set.Number] = ArrayOf(set.Albedo);
    }

    /// <summary>The first four plain tiles of a terrain type as a 2x2 RGBA8 block: they fit next to each other, so it tiles.</summary>
    private static byte[] TypeBlock(IReadOnlyList<TexImage> frames, int type)
    {
        var tile = frames[0].Width;
        var size = tile * 2;
        var rgba = new byte[size * size * 4];
        for (var q = 0; q < 4; q++)
        {
            var index = Math.Min(type * 16 + q, frames.Count - 1);
            var source = frames[index].Width == tile ? frames[index].Mips[0] : frames[0].Mips[0];
            int ox = q % 2 * tile, oy = q / 2 * tile;
            for (var y = 0; y < tile; y++)
                Buffer.BlockCopy(source, y * tile * 4, rgba, ((oy + y) * size + ox) * 4, tile * 4);
        }

        return rgba;
    }

    /// <summary>
    /// Corner terrain types of every cell, packed as top-left + 8 top-right + 64 bottom-left + 512 bottom-right, read
    /// back from the chosen tile's corner codes (TERENn.dat) through its orientation. All zero if the codes are missing.
    /// </summary>
    public static float[] CornerTypes(TerrainGrid grid)
    {
        var result = new float[grid.CellsX * grid.CellsY];
        if (TileCodes(grid.TileSet) is not { } codes)
            return result;

        for (var c = 0; c < result.Length; c++)
        {
            var tile = grid.Tiles[c];
            if (tile >= codes.Length)
                continue;
            var code = codes[tile];
            int flags = grid.TileOrientation[c];
            int Corner(int x, int y)
            {
                // Same mapping as the shader's orient(): quad corner → tile image corner (0 BL, 1 BR, 2 TR, 3 TL).
                int u = x, v = y;
                if ((flags & 4) != 0) u = 1 - u;
                if ((flags & 8) != 0) v = 1 - v;
                for (var i = 0; i < (flags & 3); i++)
                    (u, v) = (1 - v, u);
                var k = v == 1 ? u : u == 1 ? 2 : 3;
                return (code >> (3 * k)) & 7;
            }

            result[c] = Corner(0, 0) + 8 * Corner(1, 0) + 64 * Corner(0, 1) + 512 * Corner(1, 1);
        }

        return result;
    }

    private static ImageTexture? _waveNormals;
    private static readonly Dictionary<string, (Texture2DArray Frames, Color Average)> Liquids = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Tileable wave normal map for the water shader (256², mipmapped): a sum of sine waves with whole-number wave
    /// counts across the texture, so it repeats seamlessly. Generated once.
    /// </summary>
    public static ImageTexture WaveNormals()
    {
        if (_waveNormals != null)
            return _waveNormals;

        const int size = 256;
        var random = new Random(2150);
        var waves = new List<(float Kx, float Ky, float Amplitude, float Phase)>();
        while (waves.Count < 28)
        {
            int kx = random.Next(-14, 15), ky = random.Next(-14, 15);
            var k = MathF.Sqrt(kx * kx + ky * ky);
            if (k < 2f)
                continue;
            waves.Add((kx, ky, 1f / MathF.Pow(k, 1.3f), (float)(random.NextDouble() * Math.Tau)));
        }

        var data = new byte[size * size * 4];
        var step = MathF.Tau / size;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                float dx = 0, dy = 0;
                foreach (var (kx, ky, a, phase) in waves)
                {
                    var c = MathF.Cos((kx * x + ky * y) * step + phase) * a;
                    dx += c * kx;
                    dy += c * ky;
                }

                // Slopes per texture repeat; the factor keeps typical waves around 10-20 degrees.
                var n = new Vector3(-dx * 0.09f, -dy * 0.09f, 1f).Normalized();
                var i = (y * size + x) * 4;
                data[i] = (byte)(n.X * 127.5f + 127.5f);
                data[i + 1] = (byte)(n.Y * 127.5f + 127.5f);
                data[i + 2] = (byte)(n.Z * 127.5f + 127.5f);
                data[i + 3] = 255;
            }
        }

        var image = Image.CreateFromData(size, size, false, Image.Format.Rgba8, data);
        image.GenerateMipmaps();
        _waveNormals = ImageTexture.CreateFromImage(image);
        return _waveNormals;
    }

    /// <summary>
    /// The frames of an original liquid animation (Terrains\WATER.TEX: 24 frames, LAVA.TEX: 16) as a Texture2DArray,
    /// and their average colour (sRGB). Cached; null if the file is missing.
    /// </summary>
    public static (Texture2DArray Frames, Color Average)? LiquidFrames(string file)
    {
        if (Liquids.TryGetValue(file, out var cached))
            return cached;
        if (GameAssets.RequireFiles().Find($"Terrains\\{file}") is not { } entry)
            return null;

        var frames = TexFile.Parse(entry.Read()).Frames;
        var images = new Godot.Collections.Array<Image>();
        long r = 0, g = 0, b = 0, a = 0;
        foreach (var frame in frames)
        {
            // The frames do not quite tile: cross-fade their borders with a half-offset copy so no grid shows.
            var image = Image.CreateFromData(frame.Width, frame.Height, false, Image.Format.Rgba8, Tileable(frame.Mips[0], frame.Width, frame.Height));
            image.GenerateMipmaps();
            images.Add(image);
            var pixels = frame.Mips[0];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                r += pixels[i];
                g += pixels[i + 1];
                b += pixels[i + 2];
                a += pixels[i + 3];
            }
        }

        var count = frames.Sum(f => f.Mips[0].Length / 4) * 255f;
        var array = new Texture2DArray();
        array.CreateFromImages(images);
        var result = (array, new Color(r / count, g / count, b / count, a / count));
        Liquids[file] = result;
        return result;
    }

    /// <summary>
    /// Seamless version of an RGBA8 image: near its borders it fades into a copy shifted by half its size (whose own
    /// seam lies in the middle, where the original is kept).
    /// </summary>
    private static byte[] Tileable(byte[] rgba, int w, int h)
    {
        var result = new byte[rgba.Length];
        var margin = Math.Max(w, h) / 4f;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var edge = Math.Min(Math.Min(x + 0.5f, w - x - 0.5f), Math.Min(y + 0.5f, h - y - 0.5f));
                var m = 1f - Math.Clamp(edge / margin, 0f, 1f);
                m = m * m * (3 - 2 * m);
                int i = (y * w + x) * 4, j = ((y + h / 2) % h * w + (x + w / 2) % w) * 4;
                for (var c = 0; c < 4; c++)
                    result[i + c] = (byte)(rgba[i + c] + (rgba[j + c] - rgba[i + c]) * m + 0.5f);
            }
        }

        return result;
    }

    private static ushort[]? TileCodes(int number)
    {
        if (Codes.TryGetValue(number, out var cached))
            return cached;
        ushort[]? codes = null;
        try
        {
            codes = Formats.Lnd.TileSet.Load(GameAssets.RequireFiles(), number - 1).Codes;
        }
        catch (Exception e)
        {
            GD.PushWarning($"TEREN{number}.dat: {e.Message} (terrain detail uses one type)");
        }

        Codes[number] = codes;
        return codes;
    }

    private static (int Number, IReadOnlyList<TexImage> Tiles)? _lastTiles;

    /// <summary>
    /// The tiles of Terrains\TERENn.TEX, parsed once for the derived textures: the upscaled tiles when the option
    /// "Texturen hochskalieren" is on (the same ones TerrainRenderer.LoadTileSet shows), else the originals.
    /// </summary>
    private static IReadOnlyList<TexImage> LoadTiles(int number)
    {
        if (_lastTiles is { } last && last.Number == number)
            return last.Tiles;
        var tiles = TexFile.Parse(GameAssets.RequireFiles().Read($"Terrains\\TEREN{number}.TEX")).Frames;
        tiles = TextureUpscale.LoadFrames($"terrains\\teren{number}.tex", tiles.Count) ?? tiles;
        _lastTiles = (number, tiles);
        return tiles;
    }

    /// <summary>Texels per original texel of the loaded tiles (1, or the upscaling factor): keeps relief and detail scale.</summary>
    private static float TexelScale(IReadOnlyList<TexImage> tiles) => tiles[0].Width / 64f;

    // Option "Texturen hochskalieren" switched (at a map load, or live, which installs prepared sets right after):
    // everything derived from the tiles is built again.
    static TerrainTextures() => TextureUpscale.Switched += () =>
    {
        Normals.Clear();
        TypeSets.Clear();
        TypeAlbedos.Clear();
        _lastTiles = null;
    };

    /// <summary>Perceptual luminance (0..1) of RGBA8 pixels, used as height.</summary>
    private static float[] Luminance(byte[] rgba)
    {
        var result = new float[rgba.Length / 4];
        for (var i = 0; i < result.Length; i++)
            result[i] = (0.299f * rgba[i * 4] + 0.587f * rgba[i * 4 + 1] + 0.114f * rgba[i * 4 + 2]) / 255f;
        return result;
    }

    /// <summary>Sobel normals of a height field as RGBA8 (A left at 0 for the caller).</summary>
    private static byte[] NormalMap(float[] height, int w, int h, float strength, bool wrap)
    {
        float H(int x, int y)
        {
            if (wrap)
            {
                x = (x % w + w) % w;
                y = (y % h + h) % h;
            }
            else
            {
                x = Math.Clamp(x, 0, w - 1);
                y = Math.Clamp(y, 0, h - 1);
            }

            return height[y * w + x];
        }

        var data = new byte[w * h * 4];
        // A Sobel kernel sums 8 central differences per texel.
        var scale = strength / 8f;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var gx = H(x + 1, y - 1) + 2 * H(x + 1, y) + H(x + 1, y + 1) - H(x - 1, y - 1) - 2 * H(x - 1, y) - H(x - 1, y + 1);
                var gy = H(x - 1, y + 1) + 2 * H(x, y + 1) + H(x + 1, y + 1) - H(x - 1, y - 1) - 2 * H(x, y - 1) - H(x + 1, y - 1);
                var n = new Vector3(-gx * scale, -gy * scale, 1f).Normalized();
                var i = (y * w + x) * 4;
                data[i] = (byte)(n.X * 127.5f + 127.5f);
                data[i + 1] = (byte)(n.Y * 127.5f + 127.5f);
                data[i + 2] = (byte)(n.Z * 127.5f + 127.5f);
            }
        }

        return data;
    }

    private static float[] BoxBlurWrap(float[] source, int w, int h, int radius)
    {
        var horizontal = new float[source.Length];
        var result = new float[source.Length];
        var n = 2 * radius + 1;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var sum = 0f;
                for (var k = -radius; k <= radius; k++)
                    sum += source[y * w + ((x + k) % w + w) % w];
                horizontal[y * w + x] = sum / n;
            }
        }

        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var sum = 0f;
                for (var k = -radius; k <= radius; k++)
                    sum += horizontal[((y + k) % h + h) % h * w + x];
                result[y * w + x] = sum / n;
            }
        }

        return result;
    }
}
