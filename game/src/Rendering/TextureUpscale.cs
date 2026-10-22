using Earth2150.Core;
using Earth2150.Formats.Tex;
using Godot;

namespace Earth2150.Rendering;

/// <summary>
/// Option "Texturen hochskalieren" (Aus / Real-ESRGAN / waifu2x, default off, <c>[graphics] upscale_method</c>): unit,
/// building, scenery and terrain textures come from a one-time conversion by an external upscaler
/// (<see cref="TextureUpscaler"/>, <see cref="UpscaleTool"/>) instead of the originals. Every method has its own cache,
/// <c>user://texture_cache/&lt;method&gt;/&lt;variant&gt;/</c> (or <c>--texture-cache=DIR</c>, then
/// <c>DIR/&lt;variant&gt;</c>; the variant names differ per method), one PNG per frame
/// (<see cref="UpscaleCatalog.FrameFile"/>) plus a manifest naming the method. A frame without its file falls back to
/// the original, and a terrain tile set only switches when all 512 tiles are there.
/// <para>The method in use (<see cref="ActiveMethod"/>) is the same for every texture of a map. It changes when a map is
/// loaded (<see cref="SyncForLevel"/>, called by World.LevelLoader) or live, when the player picks another one
/// (<see cref="ApplyChoice"/>: <see cref="TextureSwitch"/> prepares the new textures in the background and swaps them
/// all in one frame). Test arguments: <c>--upscale=off|on|realesrgan|waifu2x</c> overrides the setting,
/// <c>--upscale-model=NAME</c> (a network of that method; Real-ESRGAN's without a method) and
/// <c>--upscale-scale=2|4</c> pick another cache.</para>
/// </summary>
public static class TextureUpscale
{
    /// <summary>Root of the caches in the game's data folder; each method has its folder in it.</summary>
    public const string DefaultRoot = "user://texture_cache";

    private static bool _argsRead;
    private static UpscaleMethod? _argOverride;
    private static UpscaleMethod? _debugOverride;
    private static string? _model;
    private static int _scale = UpscaleCatalog.DefaultScale;
    private static string? _explicitBase;
    private static UpscaleMethod? _active;
    private static readonly Dictionary<UpscaleMethod, UpscaleManifest?> Manifests = new();
    private static readonly object FramesLock = new();
    /// <summary>The last tile set read (the terrain's renderer and its derived textures both ask for it).</summary>
    private static (UpscaleMethod Method, string Path, IReadOnlyList<TexImage> Frames)? _lastFrames;

    /// <summary>Raised when <see cref="ActiveMethod"/> changed (caches of derived textures clear themselves).</summary>
    public static event Action? Switched;

    /// <summary>Raised after a switch is complete (the live terrains take the new tile textures).</summary>
    public static event Action? Applied;

    /// <summary>Counts the switches; a terrain compares it with the textures it shows.</summary>
    public static int Generation { get; private set; }

    /// <summary>The network of a method's cache (<c>--upscale-model</c> for the method of <c>--upscale</c>, else its default).</summary>
    public static string ModelOf(UpscaleToolSpec tool)
    {
        ReadArgs();
        var modelMethod = _argOverride is { } m && m != UpscaleMethod.Off ? m : UpscaleMethod.RealEsrgan;
        return _model != null && tool.Method == modelMethod ? _model : tool.DefaultModel;
    }

    /// <summary>Stored scale of the caches (<c>--upscale-scale</c>, default <see cref="UpscaleCatalog.DefaultScale"/>).</summary>
    public static int Scale
    {
        get
        {
            ReadArgs();
            return _scale;
        }
    }

    /// <summary>Folder of a method's cache in use, e.g. <c>…/texture_cache/waifu2x/waifu2x-upconv_7_photo-n0-x2</c>.</summary>
    public static string DirectoryOf(UpscaleMethod method)
    {
        ReadArgs();
        var tool = UpscaleTools.For(method) ?? UpscaleTools.RealEsrgan;
        return tool.CacheDirectory(_explicitBase, Normalize(DefaultRoot), ModelOf(tool), Scale);
    }

    /// <summary>The cache folder relative to the game's data folder, for the player (e.g. <c>texture_cache\waifu2x</c>).</summary>
    public static string ShortDirectoryOf(UpscaleMethod method)
    {
        var full = DirectoryOf(method);
        var data = Path.GetFullPath(OS.GetUserDataDir());
        return full.StartsWith(data, StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(full[(data.Length + 1)..]) ?? full : full;
    }

    /// <summary>False under <c>--no-save</c> when the cache is in user://. An explicit <c>--texture-cache</c> stays writable.</summary>
    public static bool IsWritable(UpscaleMethod method) =>
        !(RunFlags.NoSave && DirectoryOf(method).StartsWith(Path.GetFullPath(OS.GetUserDataDir()), StringComparison.OrdinalIgnoreCase));

    /// <summary>The player's choice (<c>[graphics] upscale_method</c>), or <c>--upscale=…</c>, or a debug override.</summary>
    public static UpscaleMethod Requested
    {
        get
        {
            ReadArgs();
            if (_debugOverride is { } debug)
                return debug;
            if (_argOverride is { } forced)
                return forced;
            Menu.GameSettings.EnsureLoaded();
            return Menu.GameSettings.UpscaleMethod;
        }
    }

    /// <summary>The method <c>--upscale=</c> names (debug tools convert and download with it), else Real-ESRGAN.</summary>
    public static UpscaleMethod CommandLineMethod
    {
        get
        {
            ReadArgs();
            return _argOverride is { } m && m != UpscaleMethod.Off ? m : UpscaleMethod.RealEsrgan;
        }
    }

    /// <summary>Debug (live switch checks): the method to use in place of the setting, without saving it; null restores the setting.</summary>
    public static void OverrideRequested(UpscaleMethod? method) => _debugOverride = method;

    /// <summary>The method that should be shown now: the requested one if something of it is converted, else off.</summary>
    public static UpscaleMethod Wanted => Requested is var m && m != UpscaleMethod.Off && HasConversion(m) ? m : UpscaleMethod.Off;

    /// <summary>The method textures load from now (the same for every texture of a map; see <see cref="SyncForLevel"/>).</summary>
    public static UpscaleMethod ActiveMethod => _active ??= Wanted;

    /// <summary>Whether textures load from a cache now.</summary>
    public static bool Active => ActiveMethod != UpscaleMethod.Off;

    /// <summary>True once anything was loaded through <see cref="ActiveMethod"/> (a change then needs a switch).</summary>
    public static bool HasLoaded => _active != null;

    /// <summary>A method's manifest if it was written by that method with its current steps (re-read after a conversion), else null.</summary>
    public static UpscaleManifest? ManifestOf(UpscaleMethod method)
    {
        if (UpscaleTools.For(method) is not { } tool)
            return null;
        lock (Manifests)
        {
            if (!Manifests.TryGetValue(method, out var manifest))
            {
                manifest = UpscaleManifest.Read(Path.Combine(DirectoryOf(method), UpscaleCatalog.ManifestName));
                if (manifest != null && !manifest.IsCurrent(tool))
                    manifest = null; // another method's folder or older steps: convert again
                Manifests[method] = manifest;
            }

            return manifest;
        }
    }

    /// <summary>Something was converted by this method with its current steps (all of it or part of it).</summary>
    public static bool HasConversion(UpscaleMethod method) => ManifestOf(method) is { Converted: > 0 };

    /// <summary>Re-reads the manifests (after a conversion).</summary>
    public static void Refresh()
    {
        lock (Manifests)
            Manifests.Clear();
    }

    /// <summary>
    /// At a map load, before its models and terrain: applies a changed option (or a finished conversion) by swapping the
    /// textures of every cached mesh material and dropping the terrain caches. Does nothing when unchanged or while a
    /// live switch is under way (it finishes with the setting of that moment).
    /// </summary>
    public static void SyncForLevel()
    {
        var wanted = Wanted;
        if (_active == null)
        {
            _active = wanted; // nothing was loaded through a cache yet
            if (wanted != UpscaleMethod.Off)
                GD.Print($"Texture upscaling: {UpscaleTools.Key(wanted)} ({DirectoryOf(wanted)})");
            return;
        }

        if (_active == wanted || TextureSwitch.IsRunning)
            return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        SetActive(wanted);
        GameAssets.ReloadTextures();
        Applied?.Invoke();
        GD.Print($"Texture upscaling: {UpscaleTools.Key(wanted)}, cached materials reloaded in {clock.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// The option changed (options page, also in the pause menu): with textures loaded, they switch live
    /// (<see cref="TextureSwitch"/>: a message while the new ones are prepared, then one short frame). Before anything is
    /// loaded the next load takes the choice.
    /// </summary>
    public static void ApplyChoice(Node anyNode)
    {
        if (_active == null || GameAssets.Files == null)
            return;
        TextureSwitch.Request(anyNode);
    }

    /// <summary>Makes <paramref name="method"/> the active one and empties the caches derived from the old textures (main thread).</summary>
    internal static void SetActive(UpscaleMethod method)
    {
        _active = method;
        Generation++;
        lock (FramesLock)
            _lastFrames = null;
        Switched?.Invoke();
    }

    /// <summary>Raised by a live switch once every prepared texture is in place.</summary>
    internal static void RaiseApplied() => Applied?.Invoke();

    /// <summary>
    /// The upscaled frame of an original texture (normalised path) as an RGBA8 image, or null if the option is off or
    /// the cache does not have it. With <paramref name="mipmaps"/> Godot generates the mip chain.
    /// </summary>
    public static Image? LoadFrame(string path, int frame, bool mipmaps = true) => LoadFrameFrom(ActiveMethod, path, frame, mipmaps);

    /// <summary><see cref="LoadFrame"/> from a given method's cache (any thread; a live switch prepares with it).</summary>
    public static Image? LoadFrameFrom(UpscaleMethod method, string path, int frame, bool mipmaps = true)
    {
        if (method == UpscaleMethod.Off)
            return null;
        var file = UpscaleCatalog.FrameFile(DirectoryOf(method), path, frame);
        if (!IsComplete(file))
            return null;
        var image = LoadPng(file);
        if (image != null && mipmaps)
            image.GenerateMipmaps();
        return image;
    }

    /// <summary>
    /// All <paramref name="count"/> upscaled frames of a texture (the terrain's tile sets) as single-mip RGBA8 frames, or
    /// null unless the option is on and every frame is cached at one size. Decoded in parallel.
    /// </summary>
    public static IReadOnlyList<TexImage>? LoadFrames(string path, int count) => LoadFramesFrom(ActiveMethod, path, count);

    /// <summary><see cref="LoadFrames"/> from a given method's cache (any thread).</summary>
    public static IReadOnlyList<TexImage>? LoadFramesFrom(UpscaleMethod method, string path, int count)
    {
        if (method == UpscaleMethod.Off || count == 0)
            return null;
        lock (FramesLock)
        {
            if (_lastFrames is { } last && last.Method == method && last.Path == path && last.Frames.Count == count)
                return last.Frames;
        }

        var directory = DirectoryOf(method);
        var files = Enumerable.Range(0, count).Select(i => UpscaleCatalog.FrameFile(directory, path, i)).ToArray();
        if (!files.All(IsComplete))
            return null;

        var frames = new TexImage?[count];
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, System.Environment.ProcessorCount - 1) }, i =>
        {
            if (LoadPng(files[i]) is { } image)
                frames[i] = new TexImage(TexFlags.Rgba32, image.GetWidth(), image.GetHeight(), [image.GetData()]);
        });
        if (frames.Any(f => f == null) || frames.Any(f => f!.Width != frames[0]!.Width || f.Height != frames[0]!.Height))
        {
            GD.PushWarning($"Texture upscaling: {path} is incomplete in the cache; using the original.");
            return null;
        }

        var result = frames.Select(f => f!).ToArray();
        lock (FramesLock)
            _lastFrames = (method, path, result);
        return result;
    }

    private static Image? LoadPng(string file)
    {
        try
        {
            var image = new Image();
            if (image.LoadPngFromBuffer(File.ReadAllBytes(file)) != Error.Ok || image.IsEmpty())
                return null;
            if (image.GetFormat() != Image.Format.Rgba8)
                image.Convert(Image.Format.Rgba8);
            return image;
        }
        catch (Exception e)
        {
            GD.PushWarning($"Texture upscaling: {file}: {e.Message}");
            return null;
        }
    }

    /// <summary>A converted file counts when it exists and has content (like the media cache).</summary>
    public static bool IsComplete(string file)
    {
        var info = new FileInfo(file);
        return info.Exists && info.Length > 0;
    }

    private static void ReadArgs()
    {
        if (_argsRead)
            return;
        _argsRead = true;
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            var eq = arg.IndexOf('=');
            if (eq < 0)
                continue;
            var value = arg[(eq + 1)..].Trim('"');
            switch (arg[..eq])
            {
                case "--upscale":
                    _argOverride = UpscaleTools.Parse(value);
                    if (_argOverride == null)
                        GD.PushWarning($"--upscale={value}: expected off, on, realesrgan or waifu2x");
                    break;
                case "--upscale-model":
                    _model = value;
                    break;
                case "--upscale-scale":
                    _scale = Math.Clamp(int.TryParse(value, out var scale) ? scale : UpscaleCatalog.DefaultScale, 1, UpscaleCatalog.NetworkScale);
                    break;
                case "--texture-cache":
                    _explicitBase = Normalize(value);
                    break;
            }
        }
    }

    private static string Normalize(string path) =>
        Path.GetFullPath(path.StartsWith("user://", StringComparison.Ordinal) || path.StartsWith("res://", StringComparison.Ordinal)
            ? ProjectSettings.GlobalizePath(path)
            : path);
}
