using Earth2150.Formats;
using Earth2150.Formats.Msh;
using Earth2150.Formats.Par;
using Earth2150.Formats.Tex;
using Earth2150.Formats.Wd;
using Earth2150.Modding;
using Earth2150.Rendering;
using EarthTool.MSH.Assets;
using Godot;

namespace Earth2150.Core;

/// <summary>
/// Access to the original game data, converted lazily to Godot resources and cached.
/// Original assets are read from the user's installation at runtime and never redistributed.
/// </summary>
public static class GameAssets
{
    private static readonly Dictionary<string, Texture2D?> Textures = new();
    private static readonly Dictionary<string, Image.AlphaMode> TextureAlpha = new();
    private static readonly Dictionary<string, Material> Materials = new();
    private static readonly Dictionary<string, Node3D?> MeshTemplates = new();
    private static readonly Dictionary<string, MeshInfo> MeshInfos = new();
    private static readonly Dictionary<string, MaterialFactory.DerivedMaps?> DerivedMaps = new();
    private static ParDatabase? _rules;
    private static IReadOnlyList<ObjDefEntry>? _loadouts;

    /// <summary>Game rules from Parameters\EARTH2150.par (patched by Update001).</summary>
    public static ParDatabase Rules => _rules ??= ParDatabase.Load(RequireFiles());

    private static Formats.Text.LanguageFile? _language;
    private static string? _languageCode;

    /// <summary>
    /// The install's string table (Language\language.lan, in the install's language), loaded on first use; an empty
    /// table when the install has none, so every lookup falls back to the port's own text.
    /// </summary>
    public static Formats.Text.LanguageFile Language => _language ??= RequireFiles() is var fs && fs.Exists(Formats.Text.LanguageFile.DefaultPath)
        ? Formats.Text.LanguageFile.Load(fs)
        : Formats.Text.LanguageFile.Empty;

    /// <summary>
    /// Localized text for a translation id (the installation's language); unknown ids are returned unchanged. For a
    /// fixed id use <see cref="Menu.MenuText.T"/>, which falls back to the port's own text when an install lacks it.
    /// </summary>
    public static string Translate(string id) => Language.Get(id);

    /// <summary>
    /// The install's language as an ISO 639-1 code, "" when unknown: GOG's info file in the game folder ("language":
    /// "German", <see cref="GameInstall.GogLanguage"/>), else guessed from language.lan's common words
    /// (<see cref="Formats.Text.LanguageFile.GuessLanguage"/>; Steam has no info file). It chooses the automatic UI
    /// language (Menu.GameSettings.EffectiveUiLanguage) and German-only cosmetics, never game logic.
    /// </summary>
    public static string LanguageCode
    {
        get
        {
            if (_languageCode != null)
                return _languageCode;
            if (Files == null)
                return "";
            var gog = UiText.LanguageCodeOf(GameInstall.GogLanguage(GameDirectory));
            _languageCode = gog.Length > 0 ? gog : Language.GuessLanguage();
            LanguageSource = gog.Length > 0 ? "GOG info" : _languageCode.Length > 0 ? "language.lan" : "";
            GD.Print($"Install language: {(_languageCode.Length > 0 ? _languageCode : "unknown")}{(LanguageSource.Length > 0 ? $" ({LanguageSource})" : "")}");
            return _languageCode;
        }
    }

    /// <summary>Where <see cref="LanguageCode"/> came from: "GOG info", "language.lan" or "" (log lines).</summary>
    public static string LanguageSource { get; private set; } = "";

    /// <summary>Sample unit loadouts from Parameters\objdef.txt ("CHASSIS # WEAPON@SUBWEAPON ...").</summary>
    public static IReadOnlyList<ObjDefEntry> Loadouts => _loadouts ??= ObjDefFile.Load(RequireFiles());

    /// <summary>Attachment metadata of an original mesh (decodes it if needed), or null if missing/dynamic.</summary>
    public static MeshInfo? GetMeshInfo(string path)
    {
        var key = GameFileSystem.Normalize(path);
        if (!MeshInfos.ContainsKey(key))
            InstantiateMesh(path, original: true)?.Free();
        return MeshInfos.GetValueOrDefault(key);
    }

    public static GameFileSystem? Files { get; private set; }
    public static string? GameDirectory { get; private set; }

    /// <summary>
    /// Mounts the installation. Lookup order (see <see cref="GameInstall.Find"/>): --game-dir=..., the folder the player
    /// chose in the menu ([game] dir), EARTH2150_DIR, the installer's registry entry, the GOG registry key, the default
    /// GOG folders and the Steam libraries. --game-dir=none mounts nothing (tests of the first-start screen).
    /// </summary>
    public static bool Mount(string? overrideDirectory, out string error)
    {
        error = "";
        if (Files != null)
            return true;

        // The folder the player chose (in the menu or the installer) counts like an explicit --game-dir.
        Menu.GameSettings.EnsureLoaded();
        var saved = Menu.GameSettings.GameDirectory;
        GameDirectory = string.Equals(overrideDirectory, "none", StringComparison.OrdinalIgnoreCase)
            ? null // --game-dir=none: test runs of the first-start screen on a PC that has the game
            : GameInstall.Find(overrideDirectory ?? (saved.Length > 0 ? saved : null));
        if (GameDirectory == null)
        {
            // German source text; the menu shows it through UiText.L in the UI language.
            error = UiText.N("Earth 2150: Escape from the Blue Planet wurde auf diesem PC nicht gefunden (GOG oder Steam).");
            return false;
        }

        Files = GameFileSystem.Mount(GameDirectory);
        GD.Print($"Mounted {GameDirectory} ({Files.Archives.Count} archives)");
        Menu.GameSettings.ApplyLanguage(); // the default UI language follows the install's
        return true;
    }

    /// <summary>Frees cached templates and closes the archives (cached nodes are outside the scene tree).</summary>
    public static void Shutdown()
    {
        foreach (var template in MeshTemplates.Values)
            template?.Free();
        MeshTemplates.Clear();
        MeshInfos.Clear();
        _rules = null;
        _loadouts = null;
        _playerColors = null;
        _language = null;
        _languageCode = null;
        Materials.Clear();
        DerivedMaps.Clear();
        Textures.Clear();
        TextureAlpha.Clear();
        Files?.Dispose();
        Files = null;
    }

    public static GameFileSystem RequireFiles() =>
        Files ?? throw new InvalidOperationException("Game data not mounted.");

    /// <summary>
    /// Loads one frame of a TEX file as a mipmapped texture, or null if missing. Frames select e.g. one of the 16
    /// player colours of SIDECOLOR textures; out-of-range frames wrap.
    /// </summary>
    public static Texture2D? GetTexture(string path, int frame = 0)
    {
        var key = FrameKey(path, frame);
        if (Textures.TryGetValue(key, out var cached))
            return cached;

        Texture2D? texture = null;
        var entry = RequireFiles().Find(path);
        if (entry != null)
        {
            try
            {
                // Option "Texturen hochskalieren": the upscaled copy when the active method's cache has it.
                var (image, alpha) = TextureImage(TextureUpscale.ActiveMethod, path, frame, TexFile.Parse(entry.Read()).Frames);
                TextureAlpha[key] = alpha;
                texture = ImageTexture.CreateFromImage(image);
            }
            catch (Exception e)
            {
                GD.PushWarning($"Texture {path}: {e.Message}");
            }
        }
        else if (!path.EndsWith("\\banner.tex", StringComparison.OrdinalIgnoreCase))
        {
            // (The generic banner is always replaced by the faction banner, see UnitComposer.ApplyPlayer.)
            GD.PushWarning($"Texture not found: {path}");
        }

        Textures[key] = texture;
        return texture;
    }

    /// <summary>Material for mesh surfaces referencing <paramref name="texturePath"/> (as stored in MSH files).</summary>
    public static Material GetMeshMaterial(string texturePath, int frame = 0)
    {
        var key = FrameKey(texturePath, frame);
        if (Materials.TryGetValue(key, out var cached))
            return cached;

        var texture = GetTexture(texturePath, frame);
        // ResourceName is the plain texture path so surfaces can be recognised (side colours, banners).
        var material = MaterialFactory.CreateMeshMaterial(GameFileSystem.Normalize(texturePath), texture, TextureAlpha.GetValueOrDefault(key, Image.AlphaMode.None));
        if (texture != null && RenderQuality.Level >= RenderQuality.Medium)
            MaterialFactory.ApplyMaps(material, MapsOf(texturePath), RenderQuality.Level);
        else
            MaterialFactory.ApplyWetness(material, MaterialFactory.Wetness);
        HookQuality();
        Materials[key] = material;
        return material;
    }

    private static bool _qualityHooked;

    /// <summary>
    /// Weather wetness 0..1 for unit and building materials (darker, glossier when wet); called by the environment
    /// each frame with the value it also gives the terrain (global shader parameter <c>weather_wetness</c>).
    /// </summary>
    public static void SetWetness(float wetness)
    {
        if (!MaterialFactory.SetWetness(wetness))
            return;
        foreach (var material in Materials.Values)
        {
            if (material is StandardMaterial3D standard)
                MaterialFactory.ApplyWetness(standard, MaterialFactory.Wetness);
        }
    }

    /// <summary>Cached mesh materials follow the texture quality setting (derived maps on or off).</summary>
    private static void HookQuality()
    {
        if (_qualityHooked)
            return;
        _qualityHooked = true;
        RenderQuality.Changed += () =>
        {
            foreach (var material in Materials.Values)
            {
                if (material is StandardMaterial3D { AlbedoTexture: not null } standard)
                    MaterialFactory.ApplyMaps(standard, RenderQuality.Level >= RenderQuality.Medium ? MapsOf(standard.ResourceName) : null, RenderQuality.Level);
            }
        };
    }

    /// <summary>
    /// Reloads every cached texture and gives the cached mesh materials the new ones and their derived maps: the
    /// switch of <see cref="TextureUpscale"/> at a map load (models placed before keep working, with the new look).
    /// The images are made in parallel (<see cref="PrepareTextureSwap"/>).
    /// </summary>
    public static void ReloadTextures()
    {
        var (textures, maps) = LoadedTextureKeys();
        ApplyTextureSwap(PrepareTextureSwap(TextureUpscale.ActiveMethod, textures, maps));
    }

    /// <summary>The images of a texture switch, made off the main thread (<see cref="PrepareTextureSwap"/>).</summary>
    public sealed class TextureSwap
    {
        public Dictionary<string, (Image? Image, Image.AlphaMode Alpha)> Textures { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, (Image Normal, Image Orm)?> Maps { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Main thread: the keys of every loaded texture and of every derived map in use (cached maps and the paths of the
    /// textured mesh materials); a switch prepares exactly these.
    /// </summary>
    public static (string[] Textures, string[] Maps) LoadedTextureKeys()
    {
        var maps = new HashSet<string>(DerivedMaps.Keys, StringComparer.Ordinal);
        foreach (var (key, material) in Materials)
        {
            if (material is StandardMaterial3D { AlbedoTexture: not null })
                maps.Add(SplitKey(key).Path);
        }

        return (Textures.Keys.ToArray(), maps.ToArray());
    }

    /// <summary>
    /// Any thread: the images of the given texture keys and derived maps as <paramref name="method"/> shows them (its
    /// cache where it has the frame, else the original), made in parallel. Touches no cache of the running game.
    /// </summary>
    public static TextureSwap PrepareTextureSwap(UpscaleMethod method, IReadOnlyList<string> textureKeys, IReadOnlyList<string> mapKeys)
    {
        var files = RequireFiles();
        var parsed = new System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<TexImage>?>(StringComparer.Ordinal);
        IReadOnlyList<TexImage>? Frames(string path) => parsed.GetOrAdd(path, p =>
        {
            try
            {
                return files.Find(p) is { } entry ? TexFile.Parse(entry.Read()).Frames : null;
            }
            catch (Exception e)
            {
                GD.PushWarning($"Texture {p}: {e.Message}");
                return null;
            }
        });

        var textures = new (Image? Image, Image.AlphaMode Alpha)[textureKeys.Count];
        var maps = new (Image Normal, Image Orm)?[mapKeys.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, System.Environment.ProcessorCount - 1) };
        Parallel.For(0, textureKeys.Count, options, i =>
        {
            var (path, frame) = SplitKey(textureKeys[i]);
            try
            {
                textures[i] = Frames(path) is { Count: > 0 } frames ? TextureImage(method, path, frame, frames) : (null, Image.AlphaMode.None);
            }
            catch (Exception e)
            {
                GD.PushWarning($"Texture {path}: {e.Message}");
            }
        });
        Parallel.For(0, mapKeys.Count, options, i =>
        {
            try
            {
                maps[i] = Frames(mapKeys[i]) is { Count: > 0 } frames ? MapImages(method, mapKeys[i], frames) : null;
            }
            catch (Exception e)
            {
                GD.PushWarning($"Texture maps {mapKeys[i]}: {e.Message}");
            }
        });

        var swap = new TextureSwap();
        for (var i = 0; i < textureKeys.Count; i++)
            swap.Textures[textureKeys[i]] = textures[i];
        for (var i = 0; i < mapKeys.Count; i++)
            swap.Maps[mapKeys[i]] = maps[i];
        return swap;
    }

    /// <summary>
    /// Main thread: makes the prepared images the cached textures and derived maps and gives every cached mesh material
    /// its new ones, all in this frame. Textures loaded after the keys were taken are loaded again from the active source.
    /// </summary>
    public static void ApplyTextureSwap(TextureSwap swap)
    {
        foreach (var key in Textures.Keys.Where(k => !swap.Textures.ContainsKey(k)).ToList())
        {
            Textures.Remove(key);
            TextureAlpha.Remove(key);
        }

        foreach (var (key, (image, alpha)) in swap.Textures)
        {
            Textures[key] = image != null ? ImageTexture.CreateFromImage(image) : null;
            if (image != null)
                TextureAlpha[key] = alpha;
            else
                TextureAlpha.Remove(key);
        }

        DerivedMaps.Clear();
        foreach (var (key, maps) in swap.Maps)
            DerivedMaps[key] = maps is { } m ? new MaterialFactory.DerivedMaps(ImageTexture.CreateFromImage(m.Normal), ImageTexture.CreateFromImage(m.Orm)) : null;

        foreach (var (key, material) in Materials)
        {
            if (material is not StandardMaterial3D { AlbedoTexture: not null } standard)
                continue;
            var (path, frame) = SplitKey(key);
            if (GetTexture(path, frame) is not { } texture)
                continue;
            standard.AlbedoTexture = texture;
            if (RenderQuality.Level >= RenderQuality.Medium)
                MaterialFactory.ApplyMaps(standard, MapsOf(path), RenderQuality.Level);
        }
    }

    /// <summary>
    /// Debug checks of a texture switch: the loaded textures (their texels and object ids), the textured mesh materials
    /// and how many of them show a texture that is in the cache now.
    /// </summary>
    public static (long Texels, ulong[] Ids, int Materials, int Current) TextureStats()
    {
        var loaded = Textures.Values.Where(t => t != null).Select(t => t!).ToList();
        var current = new HashSet<ulong>(loaded.Select(t => t.GetInstanceId()));
        var materials = Materials.Values.OfType<StandardMaterial3D>().Where(m => m.AlbedoTexture != null).ToList();
        return (loaded.Sum(t => (long)t.GetWidth() * t.GetHeight()), [.. current], materials.Count,
            materials.Count(m => current.Contains(m.AlbedoTexture.GetInstanceId())));
    }

    /// <summary>Path and frame of a texture or material key (<see cref="FrameKey"/>).</summary>
    private static (string Path, int Frame) SplitKey(string key)
    {
        var hash = key.LastIndexOf('#');
        return hash < 0 ? (key, 0) : (key[..hash], int.Parse(key[(hash + 1)..], System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>One frame as <paramref name="method"/> shows it (mipmapped; cut-outs keep their coverage) and its alpha mode.</summary>
    private static (Image Image, Image.AlphaMode Alpha) TextureImage(UpscaleMethod method, string path, int frame, IReadOnlyList<TexImage> frames)
    {
        var image = TextureUpscale.LoadFrameFrom(method, GameFileSystem.Normalize(path), frame % frames.Count) ??
                    TextureFactory.CreateImage(frames[frame % frames.Count]);
        var alpha = image.DetectAlpha();
        if (alpha == Image.AlphaMode.Bit)
            TextureMaps.PreserveAlphaCoverage(image);
        return (image, alpha);
    }

    /// <summary>
    /// The normal and ORM images derived from frame 0 as <paramref name="method"/> shows it (an upscaled one keeps its
    /// relief per original texel). Side colours and banners count as paint.
    /// </summary>
    private static (Image Normal, Image Orm) MapImages(UpscaleMethod method, string key, IReadOnlyList<TexImage> frames)
    {
        var original = frames[0];
        var image = TextureUpscale.LoadFrameFrom(method, key, 0, mipmaps: false) ?? TextureFactory.CreateImage(original, mipmaps: false);
        var painted = key.Contains("sidecolor", StringComparison.OrdinalIgnoreCase) || key.Contains("banner", StringComparison.OrdinalIgnoreCase);
        return (TextureMaps.NormalMapImage(image, (float)image.GetWidth() / original.Width), TextureMaps.OrmMapImage(image, painted));
    }

    /// <summary>
    /// Normal and roughness/metal/occlusion maps derived from frame 0 of a texture (all frames share them), cached.
    /// Side colours and banners count as paint.
    /// </summary>
    private static MaterialFactory.DerivedMaps? MapsOf(string texturePath)
    {
        var key = GameFileSystem.Normalize(texturePath);
        if (DerivedMaps.TryGetValue(key, out var cached))
            return cached;

        MaterialFactory.DerivedMaps? maps = null;
        if (RequireFiles().Find(key) is { } entry)
        {
            try
            {
                // From the texture actually shown (an upscaled one keeps its relief per original texel).
                var (normal, orm) = MapImages(TextureUpscale.ActiveMethod, key, TexFile.Parse(entry.Read()).Frames);
                maps = new MaterialFactory.DerivedMaps(ImageTexture.CreateFromImage(normal), ImageTexture.CreateFromImage(orm));
            }
            catch (Exception e)
            {
                GD.PushWarning($"Texture maps {texturePath}: {e.Message}");
            }
        }

        DerivedMaps[key] = maps;
        return maps;
    }

    private static Color[]? _playerColors;
    private static Dictionary<int, int>? _colorFrames;

    /// <summary>
    /// Colours chosen in game setup (player → SIDECOLOR frame). Null restores the default, where player p uses frame p.
    /// </summary>
    public static void SetPlayerColorFrames(IReadOnlyDictionary<int, int>? frames) =>
        _colorFrames = frames?.ToDictionary(f => f.Key, f => f.Value);

    /// <summary>
    /// SIDECOLOR frame shown for <paramref name="player"/> (see <see cref="SetPlayerColorFrames"/>). A negative player (no
    /// owner, <c>SimWorld.NeutralOwner</c>) gets frame 0, the yellow a model wears unpainted.
    /// </summary>
    public static int ColorFrameOf(int player) =>
        player < 0 ? 0 : _colorFrames != null && _colorFrames.TryGetValue(player, out var frame) ? frame : player;

    /// <summary>A player's colour: the average of the player's frame of the original 16-colour SIDECOLOR texture.</summary>
    public static Color PlayerColor(int player)
    {
        var index = ColorFrameOf(player);
        _playerColors ??= TexFile.Parse(RequireFiles().Read("Textures\\SIDECOLOR.tex")).Frames.Select(frame =>
        {
            long r = 0, g = 0, b = 0;
            var pixels = frame.Mips[0];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                r += pixels[i];
                g += pixels[i + 1];
                b += pixels[i + 2];
            }

            var n = pixels.Length / 4 * 255f;
            var color = new Color(r / n, g / n, b / n);
            // Brighten hues, but keep white, grey and black (frames 8-10) apart, like the menu's swatches.
            return color.S > 0.2f
                ? Color.FromHsv(color.H, Mathf.Min(color.S * 1.15f, 1f), Mathf.Clamp(color.V * 1.5f, 0.72f, 1f))
                : Color.FromHsv(color.H, color.S, Mathf.Clamp(color.V * 1.25f, 0.16f, 0.96f));
        }).ToArray();
        return _playerColors[index % _playerColors.Length];
    }

    private static string FrameKey(string path, int frame) =>
        frame == 0 ? GameFileSystem.Normalize(path) : $"{GameFileSystem.Normalize(path)}#{frame}";

    /// <summary>
    /// Instantiates a static mesh (e.g. "meshes\EDBHQ.msh") as a node tree, or null if missing/dynamic.
    /// A replacement model from a mod (see <see cref="ModelOverrides"/>) wins unless <paramref name="original"/> is set.
    /// </summary>
    public static Node3D? InstantiateMesh(string path, bool original = false)
    {
        var key = GameFileSystem.Normalize(path);
        var name = System.IO.Path.GetFileNameWithoutExtension(key);
        if (!original && ModelOverrides.Has(name))
        {
            key = "override:" + key;
            if (!MeshTemplates.TryGetValue(key, out var overrideTemplate))
            {
                overrideTemplate = ModelOverrides.Load(name);
                // A failed load is not kept: Has is false from then on, until the mods are scanned again and the file
                // is tried anew.
                if (overrideTemplate != null)
                    MeshTemplates[key] = overrideTemplate;
            }

            if (overrideTemplate != null)
                return overrideTemplate.Duplicate() as Node3D;
            key = GameFileSystem.Normalize(path);
        }

        if (!MeshTemplates.TryGetValue(key, out var template))
        {
            template = null;
            var entry = RequireFiles().Find(key);
            if (entry != null)
            {
                var result = MeshDecoder.Decode(entry.Archive.ReadFramed(entry));
                if (result.Value is StaticMeshAsset mesh)
                {
                    template = MeshFactory.Build(mesh);
                    template.Name = System.IO.Path.GetFileNameWithoutExtension(entry.Name);
                    MeshInfos[key] = MeshInfo.From(mesh);
                }
            }

            MeshTemplates[key] = template;
        }

        // Game models draw with their rigid parts merged (MeshBatcher); exports and effects keep the original parts.
        if (template != null && !original && MeshBatcher.Enabled)
        {
            var batchedKey = "batched:" + key;
            if (!MeshTemplates.TryGetValue(batchedKey, out var batched))
            {
                batched = template.Duplicate() as Node3D;
                if (batched != null)
                    MeshBatcher.MergeRigidParts(batched);
                MeshTemplates[batchedKey] = batched;
            }

            if (batched != null)
                return batched.Duplicate() as Node3D;
        }

        return template?.Duplicate() as Node3D;
    }
}
