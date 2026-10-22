namespace Earth2150.Rendering;

/// <summary>
/// Engine-free image steps around Real-ESRGAN (<see cref="TextureUpscaler"/>), on tightly packed 8-bit pixels with
/// rows from the top: before the network, cut-out alpha is removed and its hidden colour filled from the visible
/// neighbours (<see cref="OpaqueRgb"/>), and the picture is mirror-padded so the network sees no artificial border
/// (<see cref="MirrorPad"/>); afterwards the padding is cut off, the result is resampled to the target size, a little
/// of the plainly filtered original is mixed back in, the fine contrast the network smooths away is restored, the
/// colour is the original's, and the alpha is the original's, filtered and, if it was a cut-out, thresholded again
/// (<see cref="Compose"/>).
/// </summary>
public static class UpscaleImaging
{
    /// <summary>Alpha from which a texel's colour counts as visible (others are filled from their neighbours).</summary>
    public const byte VisibleAlpha = 64;

    public enum Filter
    {
        /// <summary>Lanczos (3 lobes), for shrinking the network's 4× output.</summary>
        Lanczos3,
        /// <summary>Catmull-Rom bicubic, for enlarging the original.</summary>
        CatmullRom,
    }

    /// <summary>True if every texel is fully opaque.</summary>
    public static bool IsOpaque(byte[] rgba)
    {
        for (var i = 3; i < rgba.Length; i += 4)
        {
            if (rgba[i] != 255)
                return false;
        }

        return true;
    }

    /// <summary>True if the alpha is a cut-out: only 0 and 255, with at least one transparent texel.</summary>
    public static bool IsCutout(byte[] rgba)
    {
        var any = false;
        for (var i = 3; i < rgba.Length; i += 4)
        {
            if (rgba[i] is not (0 or 255))
                return false;
            any |= rgba[i] == 0;
        }

        return any;
    }

    /// <summary>
    /// RGB of an RGBA image in which the colour of hidden texels (alpha below <see cref="VisibleAlpha"/>) is grown in
    /// from the visible ones (mean of the known 8-neighbours, ring by ring), so filters and the network see no dark or
    /// random fringe behind cut-out edges. Images without visible texels keep their colour.
    /// </summary>
    public static byte[] OpaqueRgb(byte[] rgba, int width, int height)
    {
        var count = width * height;
        var rgb = new float[count * 3];
        var known = new bool[count];
        var missing = 0;
        for (var i = 0; i < count; i++)
        {
            rgb[i * 3] = rgba[i * 4];
            rgb[i * 3 + 1] = rgba[i * 4 + 1];
            rgb[i * 3 + 2] = rgba[i * 4 + 2];
            known[i] = rgba[i * 4 + 3] >= VisibleAlpha;
            if (!known[i])
                missing++;
        }

        if (missing > 0 && missing < count)
        {
            var grown = new List<int>();
            while (missing > 0)
            {
                grown.Clear();
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        var i = y * width + x;
                        if (known[i])
                            continue;
                        float r = 0, g = 0, b = 0;
                        var n = 0;
                        for (var dy = -1; dy <= 1; dy++)
                        {
                            var ny = y + dy;
                            if (ny < 0 || ny >= height)
                                continue;
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                var nx = x + dx;
                                if ((dx == 0 && dy == 0) || nx < 0 || nx >= width || !known[ny * width + nx])
                                    continue;
                                var j = (ny * width + nx) * 3;
                                r += rgb[j];
                                g += rgb[j + 1];
                                b += rgb[j + 2];
                                n++;
                            }
                        }

                        if (n == 0)
                            continue;
                        rgb[i * 3] = r / n;
                        rgb[i * 3 + 1] = g / n;
                        rgb[i * 3 + 2] = b / n;
                        grown.Add(i);
                    }
                }

                if (grown.Count == 0)
                    break;
                foreach (var i in grown)
                    known[i] = true;
                missing -= grown.Count;
            }
        }

        var result = new byte[count * 3];
        for (var i = 0; i < result.Length; i++)
            result[i] = (byte)Math.Clamp(rgb[i] + 0.5f, 0f, 255f);
        return result;
    }

    /// <summary>Copy with <paramref name="pad"/> texels added on every side, mirrored at the border (edge texel repeated).</summary>
    public static byte[] MirrorPad(byte[] pixels, int width, int height, int channels, int pad)
    {
        int w = width + 2 * pad, h = height + 2 * pad;
        var result = new byte[w * h * channels];
        for (var y = 0; y < h; y++)
        {
            var sy = Mirror(y - pad, height);
            for (var x = 0; x < w; x++)
            {
                var sx = Mirror(x - pad, width);
                Buffer.BlockCopy(pixels, (sy * width + sx) * channels, result, (y * w + x) * channels, channels);
            }
        }

        return result;
    }

    /// <summary>Index reflected into 0..size-1 (… 1 0 | 0 1 … size-1 | size-1 size-2 …).</summary>
    private static int Mirror(int i, int size)
    {
        if (size == 1)
            return 0;
        var period = 2 * size;
        i %= period;
        if (i < 0)
            i += period;
        return i < size ? i : period - 1 - i;
    }

    /// <summary>The rectangle (x, y, w, h) of an image <paramref name="width"/> texels wide.</summary>
    public static byte[] Crop(byte[] pixels, int width, int channels, int x, int y, int w, int h)
    {
        var result = new byte[w * h * channels];
        for (var row = 0; row < h; row++)
            Buffer.BlockCopy(pixels, ((y + row) * width + x) * channels, result, row * w * channels, w * channels);
        return result;
    }

    /// <summary>Separable resampling with clamped borders. Shrinking widens the kernel by the factor (no aliasing).</summary>
    public static byte[] Resize(byte[] pixels, int width, int height, int channels, int newWidth, int newHeight, Filter filter)
    {
        if (newWidth == width && newHeight == height)
            return (byte[])pixels.Clone();
        var source = new float[pixels.Length];
        for (var i = 0; i < pixels.Length; i++)
            source[i] = pixels[i];

        // Horizontal pass: width → newWidth (rows unchanged), then vertical: height → newHeight.
        var horizontal = ResizeAxis(source, width, height, channels, newWidth, filter, horizontal: true);
        var vertical = ResizeAxis(horizontal, newWidth, height, channels, newHeight, filter, horizontal: false);
        var result = new byte[newWidth * newHeight * channels];
        for (var i = 0; i < result.Length; i++)
            result[i] = (byte)Math.Clamp(vertical[i] + 0.5f, 0f, 255f);
        return result;
    }

    private static float[] ResizeAxis(float[] source, int width, int height, int channels, int newSize, Filter filter, bool horizontal)
    {
        var oldSize = horizontal ? width : height;
        var outWidth = horizontal ? newSize : width;
        var outHeight = horizontal ? height : newSize;
        var result = new float[outWidth * outHeight * channels];
        var (indices, weights) = Kernel(oldSize, newSize, filter);
        var taps = indices.Length / newSize;
        var lines = horizontal ? height : width;
        for (var line = 0; line < lines; line++)
        {
            for (var o = 0; o < newSize; o++)
            {
                var outIndex = (horizontal ? line * outWidth + o : o * outWidth + line) * channels;
                for (var c = 0; c < channels; c++)
                {
                    var sum = 0f;
                    for (var t = 0; t < taps; t++)
                    {
                        var s = indices[o * taps + t];
                        var inIndex = (horizontal ? line * width + s : s * width + line) * channels + c;
                        sum += source[inIndex] * weights[o * taps + t];
                    }

                    result[outIndex + c] = sum;
                }
            }
        }

        return result;
    }

    /// <summary>Source indices and normalised weights per output texel (a fixed number of taps each).</summary>
    private static (int[] Indices, float[] Weights) Kernel(int oldSize, int newSize, Filter filter)
    {
        var scale = (double)oldSize / newSize;
        var stretch = Math.Max(scale, 1.0);
        var support = (filter == Filter.Lanczos3 ? 3.0 : 2.0) * stretch;
        var taps = (int)Math.Ceiling(support) * 2 + 1;
        var indices = new int[newSize * taps];
        var weights = new float[newSize * taps];
        for (var o = 0; o < newSize; o++)
        {
            var center = (o + 0.5) * scale - 0.5;
            var first = (int)Math.Floor(center - support) + 1;
            var total = 0.0;
            for (var t = 0; t < taps; t++)
            {
                var s = first + t;
                var w = Weight((s - center) / stretch, filter);
                indices[o * taps + t] = Math.Clamp(s, 0, oldSize - 1);
                weights[o * taps + t] = (float)w;
                total += w;
            }

            for (var t = 0; t < taps; t++)
                weights[o * taps + t] = (float)(weights[o * taps + t] / total);
        }

        return (indices, weights);
    }

    private static double Weight(double x, Filter filter)
    {
        x = Math.Abs(x);
        if (filter == Filter.Lanczos3)
        {
            if (x < 1e-9)
                return 1;
            if (x >= 3)
                return 0;
            var px = Math.PI * x;
            return 3 * Math.Sin(px) * Math.Sin(px / 3) / (px * px);
        }

        // Catmull-Rom (a = -0.5).
        if (x < 1)
            return 1.5 * x * x * x - 2.5 * x * x + 1;
        if (x < 2)
            return -0.5 * x * x * x + 2.5 * x * x - 4 * x + 2;
        return 0;
    }

    /// <summary>Largest factor by which <see cref="Compose"/> restores the fine luminance contrast the network removed.</summary>
    public const float MaxContrastGain = 1.8f;

    /// <summary>Share of the bicubic original where the network flattened all of the original's local texture.</summary>
    public const float FlattenedShare = 0.8f;

    /// <summary>
    /// The final texture (RGBA8, <paramref name="width"/> × <paramref name="height"/> times <paramref name="scale"/>)
    /// from the network's output (<paramref name="network"/>, RGB or RGBA with <paramref name="networkChannels"/>
    /// channels, padded by <paramref name="pad"/> source texels on every side, at <paramref name="networkScale"/>) and
    /// the original RGBA:
    /// <list type="number">
    /// <item>the padding is cut off and the rest resampled to the target size (Lanczos); its luminance is mixed with the
    /// bicubic original's by <paramref name="grain"/>, and by up to <see cref="FlattenedShare"/> where the network left
    /// little of the local texture the original has (snow and grass speckle it turned into flat patches);</item>
    /// <item>the network treats the painted texel noise as noise and smooths it away (grass and sand tiles lose about
    /// 40 % of their contrast, which reads as washed out from afar): the luminance around its local mean (a Gaussian of
    /// two original texels) is scaled until its spread at the original resolution matches the original's again (at
    /// most <see cref="MaxContrastGain"/>);</item>
    /// <item>the colour (chroma) is the bicubic original's, so hues and saturation stay those of the original art; the
    /// network contributes the sharper luminance;</item>
    /// <item>the alpha is the original's (bicubic; a cut-out is thresholded at 128 so it stays one).</item>
    /// </list>
    /// </summary>
    public static byte[] Compose(byte[] original, int width, int height, byte[] network, int networkChannels, int networkScale, int pad,
        int scale, float grain)
    {
        var networkWidth = (width + 2 * pad) * networkScale;
        var crop = Crop(network, networkWidth, networkChannels, pad * networkScale, pad * networkScale, width * networkScale, height * networkScale);
        int w = width * scale, h = height * scale;
        var upscaled = Resize(crop, width * networkScale, height * networkScale, networkChannels, w, h, Filter.Lanczos3);

        var rgb = OpaqueRgb(original, width, height);
        var plain = Resize(rgb, width, height, 3, w, h, Filter.CatmullRom);

        // Luminance of the network and of the bicubic original. Where the network flattened texture the original has
        // (its local spread well below the bicubic one), more of the original is taken; elsewhere grain.
        var sigma = 2f * scale;
        var networkLuma = new float[w * h];
        var plainLuma = new float[w * h];
        for (var i = 0; i < networkLuma.Length; i++)
        {
            networkLuma[i] = Luma(upscaled[i * networkChannels], upscaled[i * networkChannels + 1], upscaled[i * networkChannels + 2]);
            plainLuma[i] = Luma(plain[i * 3], plain[i * 3 + 1], plain[i * 3 + 2]);
        }

        var networkSpread = LocalSpread(networkLuma, w, h, sigma);
        var plainSpread = LocalSpread(plainLuma, w, h, sigma);
        var luma = new float[w * h];
        for (var i = 0; i < luma.Length; i++)
        {
            var flattened = plainSpread[i] > 1e-3f ? Math.Clamp(1f - networkSpread[i] / plainSpread[i], 0f, 1f) : 0f;
            var share = Math.Max(grain, FlattenedShare * flattened);
            luma[i] = networkLuma[i] + (plainLuma[i] - networkLuma[i]) * share;
        }

        // The gain that restores the original's spread, applied around the local mean.
        var originalLuma = new float[width * height];
        for (var i = 0; i < originalLuma.Length; i++)
            originalLuma[i] = Luma(rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]);
        var spread = Spread(BoxDown(luma, w, h, scale));
        var gain = spread > 1e-3f ? Math.Clamp(Spread(originalLuma) / spread, 1f, MaxContrastGain) : 1f;
        var localMean = gain > 1.001f ? GaussianBlur(luma, w, h, sigma) : luma;

        var alpha = ScaledAlpha(original, width, height, scale);
        var result = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var target = localMean[i] + (luma[i] - localMean[i]) * gain;
            var shift = target - Luma(plain[i * 3], plain[i * 3 + 1], plain[i * 3 + 2]);
            for (var c = 0; c < 3; c++)
                result[i * 4 + c] = (byte)Math.Clamp(plain[i * 3 + c] + shift + 0.5f, 0f, 255f);
            result[i * 4 + 3] = alpha?[i] ?? 255;
        }

        return result;
    }

    /// <summary>
    /// The final texture for a network that stays close to the original (waifu2x): the padding is cut off and the rest
    /// resampled to the target size if the network ran at another scale (Lanczos); colour and detail are the network's,
    /// the alpha is the original's (bicubic; a cut-out is thresholded at 128 so it stays one). Same arguments as
    /// <see cref="Compose"/>.
    /// </summary>
    public static byte[] ComposeDirect(byte[] original, int width, int height, byte[] network, int networkChannels, int networkScale, int pad, int scale)
    {
        var networkWidth = (width + 2 * pad) * networkScale;
        var crop = Crop(network, networkWidth, networkChannels, pad * networkScale, pad * networkScale, width * networkScale, height * networkScale);
        int w = width * scale, h = height * scale;
        var upscaled = Resize(crop, width * networkScale, height * networkScale, networkChannels, w, h, Filter.Lanczos3);
        var alpha = ScaledAlpha(original, width, height, scale);
        var result = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            result[i * 4] = upscaled[i * networkChannels];
            result[i * 4 + 1] = upscaled[i * networkChannels + 1];
            result[i * 4 + 2] = upscaled[i * networkChannels + 2];
            result[i * 4 + 3] = alpha?[i] ?? 255;
        }

        return result;
    }

    /// <summary>The original's alpha at <paramref name="scale"/> (bicubic; a cut-out is thresholded at 128), or null if it is opaque.</summary>
    private static byte[]? ScaledAlpha(byte[] original, int width, int height, int scale)
    {
        if (IsOpaque(original))
            return null;
        var source = new byte[width * height];
        for (var i = 0; i < source.Length; i++)
            source[i] = original[i * 4 + 3];
        var alpha = Resize(source, width, height, 1, width * scale, height * scale, Filter.CatmullRom);
        if (IsCutout(original))
        {
            for (var i = 0; i < alpha.Length; i++)
                alpha[i] = alpha[i] >= 128 ? (byte)255 : (byte)0;
        }

        return alpha;
    }

    /// <summary>Largest difference of mean brightness (0-255) between a network's output and the original that counts as plausible.</summary>
    public const float MaxMeanShift = 40f;

    /// <summary>Smallest share of the original's brightness spread a network's output must keep to count as plausible.</summary>
    public const float MinSpreadShare = 0.25f;

    /// <summary>
    /// False if a network's output (padded, at <paramref name="networkScale"/>) cannot be the original upscaled: its mean
    /// brightness over the visible texels, averaged back to the original's size, is off by more than
    /// <see cref="MaxMeanShift"/>, or it lost almost all of the original's contrast (less than <see cref="MinSpreadShare"/>
    /// of its spread, when the original has some). Catches the rare black or empty pictures a GPU run writes, so they are
    /// converted again instead of being cached.
    /// </summary>
    public static bool IsPlausible(byte[] original, int width, int height, byte[] network, int networkChannels, int networkScale, int pad)
    {
        var networkWidth = (width + 2 * pad) * networkScale;
        if (network.Length < networkWidth * (height + 2 * pad) * networkScale * networkChannels)
            return false;
        var mine = new List<float>();
        var theirs = new List<float>();
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var o = (y * width + x) * 4;
                if (original[o + 3] < VisibleAlpha)
                    continue;
                float sum = 0;
                for (var dy = 0; dy < networkScale; dy++)
                {
                    for (var dx = 0; dx < networkScale; dx++)
                    {
                        var n = (((pad + y) * networkScale + dy) * networkWidth + (pad + x) * networkScale + dx) * networkChannels;
                        sum += Luma(network[n], network[n + 1], network[n + 2]);
                    }
                }

                theirs.Add(sum / (networkScale * networkScale));
                mine.Add(Luma(original[o], original[o + 1], original[o + 2]));
            }
        }

        if (mine.Count == 0)
            return true; // nothing visible to compare
        if (Math.Abs(mine.Average() - theirs.Average()) > MaxMeanShift)
            return false;
        var spread = Spread(mine.ToArray());
        return spread < 4f || Spread(theirs.ToArray()) >= MinSpreadShare * spread;
    }

    private static float Luma(float r, float g, float b) => 0.299f * r + 0.587f * g + 0.114f * b;

    /// <summary>Standard deviation around each texel (Gaussian window).</summary>
    private static float[] LocalSpread(float[] values, int width, int height, float sigma)
    {
        var squares = new float[values.Length];
        for (var i = 0; i < values.Length; i++)
            squares[i] = values[i] * values[i];
        var mean = GaussianBlur(values, width, height, sigma);
        var meanSquares = GaussianBlur(squares, width, height, sigma);
        for (var i = 0; i < mean.Length; i++)
            mean[i] = MathF.Sqrt(Math.Max(meanSquares[i] - mean[i] * mean[i], 0f));
        return mean;
    }

    /// <summary>Standard deviation.</summary>
    private static float Spread(float[] values)
    {
        double sum = 0, squares = 0;
        foreach (var v in values)
        {
            sum += v;
            squares += v * v;
        }

        var mean = sum / values.Length;
        return (float)Math.Sqrt(Math.Max(squares / values.Length - mean * mean, 0));
    }

    /// <summary>Mean of each <paramref name="factor"/>² block.</summary>
    private static float[] BoxDown(float[] values, int width, int height, int factor)
    {
        int w = width / factor, h = height / factor;
        var result = new float[w * h];
        for (var y = 0; y < h * factor; y++)
        {
            for (var x = 0; x < w * factor; x++)
                result[y / factor * w + x / factor] += values[y * width + x];
        }

        for (var i = 0; i < result.Length; i++)
            result[i] /= factor * factor;
        return result;
    }

    /// <summary>Separable Gaussian blur (clamped borders).</summary>
    private static float[] GaussianBlur(float[] values, int width, int height, float sigma)
    {
        var radius = (int)Math.Ceiling(sigma * 3);
        var kernel = new float[radius * 2 + 1];
        var total = 0f;
        for (var i = -radius; i <= radius; i++)
            total += kernel[i + radius] = MathF.Exp(-i * i / (2 * sigma * sigma));
        for (var i = 0; i < kernel.Length; i++)
            kernel[i] /= total;

        var horizontal = new float[values.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var sum = 0f;
                for (var k = -radius; k <= radius; k++)
                    sum += values[y * width + Math.Clamp(x + k, 0, width - 1)] * kernel[k + radius];
                horizontal[y * width + x] = sum;
            }
        }

        var result = new float[values.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var sum = 0f;
                for (var k = -radius; k <= radius; k++)
                    sum += horizontal[Math.Clamp(y + k, 0, height - 1) * width + x] * kernel[k + radius];
                result[y * width + x] = sum;
            }
        }

        return result;
    }
}
