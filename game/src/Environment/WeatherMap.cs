using Godot;

namespace Earth2150.Atmosphere;

/// <summary>
/// Low-resolution textures of the local weather over the map and a margin around it (see <see cref="WeatherGlobals"/>):
/// the global <c>weather_map</c> (R wetness, G snow cover, B precipitation now, A cloud density) and the weather pass's
/// haze map (R fog bank, G dust, B ash). Wetness and snow accumulate per texel while systems pass and dry or melt
/// afterwards. Rebuilt a few times per second on the CPU; the upload is a few tens of kilobytes.
/// </summary>
public sealed class WeatherMap
{
    public const int Resolution = 96;
    /// <summary>Cells beyond every map edge that the textures still cover (outskirts).</summary>
    public const float MarginCells = 64f;

    private readonly float[] _wet = new float[Resolution * Resolution];
    private readonly float[] _snow = new float[Resolution * Resolution];
    private readonly byte[] _weather = new byte[Resolution * Resolution * 4];
    private readonly byte[] _haze = new byte[Resolution * Resolution * 4];
    private readonly Image _weatherImage, _hazeImage;

    public ImageTexture Texture { get; }
    public ImageTexture HazeTexture { get; }
    /// <summary>xy = world X/Z of uv (0,0), zw = covered size (cells).</summary>
    public Vector4 Rect { get; }

    public WeatherMap(Vector2 mapCells)
    {
        Rect = new Vector4(-MarginCells, -MarginCells, mapCells.X + 2 * MarginCells, mapCells.Y + 2 * MarginCells);
        _weatherImage = Image.CreateFromData(Resolution, Resolution, false, Image.Format.Rgba8, _weather);
        _hazeImage = Image.CreateFromData(Resolution, Resolution, false, Image.Format.Rgba8, _haze);
        Texture = ImageTexture.CreateFromImage(_weatherImage);
        HazeTexture = ImageTexture.CreateFromImage(_hazeImage);
    }

    /// <summary>World X/Z of a texel's centre.</summary>
    private Vector2 TexelCenter(int x, int y) =>
        new(Rect.X + (x + 0.5f) / Resolution * Rect.Z, Rect.Y + (y + 0.5f) / Resolution * Rect.W);

    /// <summary>Wetness and snow cover at a world X/Z point (bilinear), for the materials that only take one value.</summary>
    public (float Wet, float Snow) GroundAt(Vector2 p)
    {
        var fx = Mathf.Clamp((p.X - Rect.X) / Rect.Z * Resolution - 0.5f, 0f, Resolution - 1.001f);
        var fy = Mathf.Clamp((p.Y - Rect.Y) / Rect.W * Resolution - 0.5f, 0f, Resolution - 1.001f);
        int x = (int)fx, y = (int)fy;
        float tx = fx - x, ty = fy - y;
        float Lerp2(float[] a) => Mathf.Lerp(Mathf.Lerp(a[y * Resolution + x], a[y * Resolution + x + 1], tx),
            Mathf.Lerp(a[(y + 1) * Resolution + x], a[(y + 1) * Resolution + x + 1], tx), ty);
        return (Lerp2(_wet), Lerp2(_snow));
    }

    /// <summary>
    /// Samples the field over the whole texture and integrates wetness and snow over <paramref name="dt"/> game seconds.
    /// </summary>
    public void Rebuild(WeatherField field, double dt, bool upload = true)
    {
        var step = (float)dt;
        var wind = Vector2.Zero;
        for (var y = 0; y < Resolution; y++)
        {
            for (var x = 0; x < Resolution; x++)
            {
                var i = y * Resolution + x;
                var s = field.Sample(TexelCenter(x, y), wind);
                _wet[i] = Mathf.Clamp(_wet[i] + (s.Rain > 0.05f ? s.Rain * 0.03f : -0.006f) * step, 0f, 1f);
                _snow[i] = Mathf.Clamp(_snow[i] + (s.Snow > 0.05f ? s.Snow * 0.008f : -0.0015f) * step, 0f, 1f);
                Write(_weather, i, _wet[i], _snow[i], s.Precipitation, s.Cloud);
                Write(_haze, i, s.Fog, s.Dust, s.Ash, 0f);
            }
        }

        if (upload)
            Upload();
    }

    /// <summary>The whole map gets one weather (option "Neues Wetter" off): every texel holds the focus values.</summary>
    public void Fill(float wet, float snow, float precipitation, float cloud)
    {
        Array.Fill(_wet, wet);
        Array.Fill(_snow, snow);
        for (var i = 0; i < _wet.Length; i++)
        {
            Write(_weather, i, wet, snow, precipitation, cloud);
            Write(_haze, i, 0f, 0f, 0f, 0f);
        }

        Upload();
    }

    private void Upload()
    {
        _weatherImage.SetData(Resolution, Resolution, false, Image.Format.Rgba8, _weather);
        _hazeImage.SetData(Resolution, Resolution, false, Image.Format.Rgba8, _haze);
        Texture.Update(_weatherImage);
        HazeTexture.Update(_hazeImage);
    }

    private static void Write(byte[] data, int i, float r, float g, float b, float a)
    {
        data[i * 4] = (byte)(Mathf.Clamp(r, 0f, 1f) * 255f + 0.5f);
        data[i * 4 + 1] = (byte)(Mathf.Clamp(g, 0f, 1f) * 255f + 0.5f);
        data[i * 4 + 2] = (byte)(Mathf.Clamp(b, 0f, 1f) * 255f + 0.5f);
        data[i * 4 + 3] = (byte)(Mathf.Clamp(a, 0f, 1f) * 255f + 0.5f);
    }

    /// <summary>Tileable cloud noise (R shape, G detail) with mipmaps, made once.</summary>
    public static ImageTexture CreateCloudNoise(int seed)
    {
        const int size = 256;
        var shape = new FastNoiseLite
        {
            Seed = seed, NoiseType = FastNoiseLite.NoiseTypeEnum.SimplexSmooth, Frequency = 0.012f,
            FractalType = FastNoiseLite.FractalTypeEnum.Fbm, FractalOctaves = 4, FractalGain = 0.5f,
        };
        var detail = new FastNoiseLite
        {
            Seed = seed + 1, NoiseType = FastNoiseLite.NoiseTypeEnum.Cellular, Frequency = 0.03f,
            CellularReturnType = FastNoiseLite.CellularReturnTypeEnum.Distance, FractalType = FastNoiseLite.FractalTypeEnum.Fbm,
            FractalOctaves = 3,
        };
        var a = shape.GetSeamlessImage(size, size, false, false, 0.1f, true);
        var b = detail.GetSeamlessImage(size, size, false, false, 0.1f, true);
        var bytes = new byte[size * size * 2];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                bytes[(y * size + x) * 2] = (byte)(a.GetPixel(x, y).R * 255f);
                bytes[(y * size + x) * 2 + 1] = (byte)(255 - (byte)(b.GetPixel(x, y).R * 255f));
            }
        }

        var image = Image.CreateFromData(size, size, false, Image.Format.Rg8, bytes);
        image.GenerateMipmaps();
        return ImageTexture.CreateFromImage(image);
    }
}
