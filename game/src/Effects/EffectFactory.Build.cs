using Earth2150.Core;
using Earth2150.Formats.Msh;
using EarthTool.MSH.Assets;
using Godot;

namespace Earth2150.Effects;

/// <summary>Build-time choices for <see cref="EffectFactory.Create(string, EffectOptions?)"/>.</summary>
public sealed class EffectOptions
{
    /// <summary>Owner lifetime in seconds; null uses the original parameter file (or an estimate).</summary>
    public float? Duration { get; set; }

    public bool Loop { get; set; }
    public bool AutoFree { get; set; }
    public bool AutoPlay { get; set; } = true;

    /// <summary>Beam endpoint in the effect's local space; null keeps the instance default.</summary>
    public Vector3? Target { get; set; }

    /// <summary>Create OmniLight3D flashes for records with a terrain light.</summary>
    public bool Lights { get; set; } = true;

    /// <summary>Add GPU spark bursts to fiery explosions and embers to fires.</summary>
    public bool Sparks { get; set; } = true;

    /// <summary>
    /// For particle templates (a single Smoke / Keelwater / generic billboard record, see
    /// <see cref="EffectFactory.IsParticleTemplate"/>): emit them continuously like the original Smoke-class emitters.
    /// </summary>
    public bool Emitter { get; set; }

    /// <summary>Emitter spawn rate override (particles per second).</summary>
    public float? EmitterRate { get; set; }

    /// <summary>
    /// Emitter particle lifetime in seconds at game speed 1 (clamped to 2 ticks up to <see cref="EffectParameters.MaxLifetimeTicks"/>);
    /// null looks it up by the particle mesh, which finds the first Smoke entity that lists the mesh: pass the drawn entity's
    /// own when another one may list the same mesh.
    /// </summary>
    public float? EmitterLifetime { get; set; }

    /// <summary>
    /// Emitter rise speed in units per second (clamped as <see cref="EffectParameters.UpSpeedToUnitsPerSecond"/>; a smoke
    /// keeps the gentle-drift floor); null looks it up by the particle mesh as <see cref="EmitterLifetime"/>.
    /// </summary>
    public float? EmitterRise { get; set; }

    public bool SmoothFrames { get; set; } = true;
    public float SpeedScale { get; set; } = 1f;
}

public static partial class EffectFactory
{
    private static readonly Dictionary<string, DynamicMeshAsset?> Assets = new(StringComparer.OrdinalIgnoreCase);
    private static List<string>? _names;

    /// <summary>Names of all dynamic (effect) meshes in the mounted data, sorted. Scans the archive once.</summary>
    public static IReadOnlyList<string> ListEffects()
    {
        if (_names != null)
            return _names;

        _names = [];
        foreach (var entry in GameAssets.RequireFiles().List("meshes\\", ".msh"))
        {
            var bytes = entry.Archive.ReadFramed(entry);
            // Framing 0xD0A1FF with upper bit 0x10 carries an archive-type dword; nonzero selects the dynamic class.
            if (bytes.Length >= 8 && bytes[0] == 0xFF && bytes[1] == 0xA1 && bytes[2] == 0xD0 && (bytes[3] & 0x10) != 0 &&
                BitConverter.ToUInt32(bytes, 4) != 0)
            {
                _names.Add(System.IO.Path.GetFileNameWithoutExtension(entry.Name));
            }
        }

        _names.Sort(StringComparer.OrdinalIgnoreCase);
        return _names;
    }

    /// <summary>Loads (and caches) a dynamic mesh by name ("PYEXP_B1") or path ("meshes\PYEXP_B1.msh").</summary>
    public static DynamicMeshAsset? Load(string meshName)
    {
        var name = NameOf(meshName);
        if (Assets.TryGetValue(name, out var cached))
            return cached;

        DynamicMeshAsset? asset = null;
        var entry = GameAssets.RequireFiles().Find($"meshes\\{name}.msh");
        if (entry != null)
        {
            var result = MeshDecoder.Decode(entry.Archive.ReadFramed(entry));
            asset = result.Value as DynamicMeshAsset;
        }

        Assets[name] = asset;
        return asset;
    }

    public static bool IsEffect(string meshName) => Load(meshName) != null;

    /// <summary>Creates a ready-to-add effect node, or null if <paramref name="meshName"/> is not a dynamic mesh.</summary>
    public static EffectInstance? Create(string meshName, EffectOptions? options = null)
    {
        var asset = Load(meshName);
        return asset == null ? null : Create(asset, NameOf(meshName), options);
    }

    /// <summary>Creates an effect, adds it under <paramref name="parent"/> at a global position, and frees it when done.</summary>
    public static EffectInstance? Spawn(Node parent, string meshName, Vector3 globalPosition, EffectOptions? options = null)
    {
        options ??= new EffectOptions();
        options.AutoFree = !options.Loop && !options.Emitter;
        var instance = Create(meshName, options);
        if (instance == null)
            return null;
        parent.AddChild(instance);
        instance.GlobalPosition = globalPosition;
        return instance;
    }

    public static EffectInstance Create(DynamicMeshAsset asset, string name, EffectOptions? options = null)
    {
        options ??= new EffectOptions();
        var instance = new EffectInstance
        {
            Name = name,
            Duration = options.Duration ?? DefaultDuration(asset, name),
            Loop = options.Loop,
            AutoFree = options.AutoFree,
            AutoPlay = options.AutoPlay,
            SmoothFrames = options.SmoothFrames,
            SpeedScale = options.SpeedScale,
        };
        if (options.Target.HasValue)
            instance.Target = options.Target.Value;

        var content = new Node3D { Name = "Content" };
        var rootObject = asset.RootDynamicObject;
        if (options.Emitter && IsParticleTemplate(asset))
        {
            var record = new EffectRecord(rootObject, 0);
            var frame = new EffectFrame { SmoothFrames = options.SmoothFrames, AmbientLight = instance.AmbientLight };
            var texture = EffectTextures.Get(record.TexturePath) ?? EffectTextures.SoftDot;
            var (lifetime, rate, rise) = EmitterSettings(record, name, instance.Duration, options);
            if (options.EmitterRate.HasValue)
                rate = options.EmitterRate.Value;
            instance.Duration = lifetime;
            var emitter = EffectParticles.CreateEmitter(record, texture, lifetime, rate, rise, frame, exactRate: options.EmitterRate.HasValue);
            record.Node.Free(); // only its data was needed; the node never enters the tree
            instance.Initialize(name, asset, content, null, emitter, null, null);
            return instance;
        }

        var index = 0;
        var root = BuildRecord(rootObject, ref index, options, Vector3.Zero, new Dictionary<Vector3I, EffectLight>());
        content.AddChild(root.Node);

        GpuParticles3D? sparks = null, embers = null;
        if (options.Sparks)
            (sparks, embers) = CreateSparkSystems(root);

        instance.Initialize(name, asset, content, root, null, sparks, embers);
        return instance;
    }

    /// <summary>
    /// True for single Smoke / Keelwater records without children: the templates that the original's Smoke-class
    /// emitters (earth2150.par) spawn as attached particles.
    /// </summary>
    public static bool IsParticleTemplate(DynamicMeshAsset asset)
    {
        var root = asset.RootDynamicObject;
        return root.Children.Count == 0 && root.Extension.KnownEffectType is DynamicEffectType.Smoke or DynamicEffectType.Keelwater;
    }

    /// <summary>
    /// Owner lifetime in seconds: the Explosion entity's ticks from earth2150.par, else the particle lifetime of the
    /// Smoke emitter that spawns it, else the original weapon timings for beams, else an estimate from the frames.
    /// </summary>
    public static float DefaultDuration(DynamicMeshAsset asset, string name)
    {
        if (EffectParameters.TryGetExplosionTicks(name, out var ticks) && ticks > 0)
            return ticks / EffectTiming.TicksPerSecond;
        if (EffectParameters.TryGetParticleTicks(name, out ticks) && ticks > 0)
            return ticks / EffectTiming.TicksPerSecond;

        // Beam effects live as long as the weapon fires (missile entities in the PAR: lasers 20 ticks, electrical
        // cannons 8, weather lightning 4); their spark children follow the beam.
        var beam = 0f;
        var estimate = 0f;
        Visit(asset.RootDynamicObject);
        if (beam > 0)
            return beam / EffectTiming.TicksPerSecond;
        return Mathf.Clamp(estimate, 8f, 200f) / EffectTiming.TicksPerSecond;

        void Visit(DynamicObject o)
        {
            var x = o.Extension;
            beam = Mathf.Max(beam, x.KnownEffectType switch
            {
                DynamicEffectType.Laser or DynamicEffectType.LaserWall => 20f,
                DynamicEffectType.ElectricalCannon => 8f,
                DynamicEffectType.Lightning => 4f,
                _ => 0f,
            });
            var t = x.KnownEffectType switch
            {
                DynamicEffectType.Sphere => 16f,
                DynamicEffectType.Track or DynamicEffectType.MappedExplosion when x.FrameCount <= 1 => 120f,
                DynamicEffectType.Smoke or DynamicEffectType.Keelwater => 32f,
                DynamicEffectType.Group => 0f,
                _ when x.FramePeriodTicks == 0 && x.FrameCount > 1 => x.FrameCount * 2f,
                _ => 24f,
            };
            estimate = Mathf.Max(estimate, t);
            foreach (var c in o.Children)
                Visit(c);
        }
    }

    public static void ClearCache()
    {
        Assets.Clear();
        _names = null;
        EffectTextures.Clear();
        EffectParameters.Clear();
        EffectShaders.Clear();
        SpriteVisual.ClearShared();
        EffectParticles.ClearShared();
    }

    /// <summary>"meshes\PYEXP_B1.msh", "PYEXP_B1.msh" or "PYEXP_B1" → "PYEXP_B1" (casing kept; lookups ignore case).</summary>
    private static string NameOf(string meshName)
    {
        var name = meshName.Replace('/', '\\');
        var slash = name.LastIndexOf('\\');
        if (slash >= 0)
            name = name[(slash + 1)..];
        return name.EndsWith(".msh", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    private static EffectRecord BuildRecord(DynamicObject source, ref int index, EffectOptions options, Vector3 origin,
        Dictionary<Vector3I, EffectLight> radialLights)
    {
        var order = index;
        var record = new EffectRecord(source, index++);
        var type = record.Type;
        var texture = EffectTextures.Get(record.TexturePath);
        switch (type)
        {
            case DynamicEffectType.Explosion:
            case DynamicEffectType.Smoke:
            case DynamicEffectType.Line:
                record.Visual = new SpriteVisual(record, texture ?? EffectTextures.SoftDot, flat: false, order);
                break;
            case DynamicEffectType.Shockwave:
                record.Visual = new SpriteVisual(record, texture ?? EffectTextures.SoftBand, flat: false, order);
                break;
            case DynamicEffectType.FlatExplosion:
            case DynamicEffectType.Keelwater:
                record.Visual = new SpriteVisual(record, texture ?? EffectTextures.SoftDot, flat: true, order);
                break;
            case DynamicEffectType.Track:
            case DynamicEffectType.MappedExplosion:
                if (texture != null)
                    record.Visual = new DecalVisual(record, texture, order);
                break;
            case DynamicEffectType.ScalableObject:
                record.Visual = new MeshVisual(record, texture ?? EffectTextures.White, record.MeshName, sphere: false, order);
                break;
            case DynamicEffectType.Sphere:
                record.Visual = new MeshVisual(record, texture ?? EffectTextures.White, "NEXSPHERE", sphere: true, order);
                break;
            case DynamicEffectType.Laser:
            case DynamicEffectType.LaserWall:
                record.Visual = new BeamVisual(record, texture ?? EffectTextures.SoftDot, BeamShape.Straight, order);
                break;
            case DynamicEffectType.ElectricalCannon:
                record.Visual = new BeamVisual(record, texture ?? EffectTextures.SoftDot, BeamShape.Electrical, order);
                break;
            case DynamicEffectType.Lightning:
                record.Visual = new BeamVisual(record, texture ?? EffectTextures.SoftDot, BeamShape.Lightning, order);
                break;
        }

        var light = record.X.TerrainLightColor;
        if (options.Lights && Mathf.Max(light.X, Mathf.Max(light.Y, light.Z)) > 0.01f)
        {
            switch (type)
            {
                case DynamicEffectType.Explosion:
                case DynamicEffectType.ScalableObject:
                case DynamicEffectType.MappedExplosion:
                case DynamicEffectType.FlatExplosion:
                    var key = (Vector3I)(origin * 2f).Round();
                    if (radialLights.TryGetValue(key, out var existing))
                        existing.Merge(light);
                    else
                        radialLights[key] = record.Light = new EffectLight(record, line: false);
                    break;
                case DynamicEffectType.Laser:
                case DynamicEffectType.LaserWall:
                case DynamicEffectType.Lightning:
                    record.Light = new EffectLight(record, line: true);
                    break;
            }
        }

        foreach (var child in source.Children)
        {
            var c = BuildRecord(child, ref index, options, origin + GameSpace.FromMsh(child.Extension.ChildStartTranslation), radialLights);
            record.Children.Add(c);
            record.Content.AddChild(c.Node);
            c.Node.Position = c.StartPosition;
        }

        return record;
    }

    /// <summary>
    /// Lifetime, spawn rate and rise speed for an emitted particle template: looked up by its mesh, the lifetime and the rise
    /// replaced by <see cref="EffectOptions.EmitterLifetime"/> and <see cref="EffectOptions.EmitterRise"/> when set.
    /// </summary>
    private static (float Lifetime, float Rate, float Rise) EmitterSettings(EffectRecord record, string name, float duration, EffectOptions options)
    {
        float lifetime = duration, rate = 6f, rise = record.Type == DynamicEffectType.Smoke ? 0.3f : 0f;
        if (EffectParameters.TryGetEmitter(name, out var info))
        {
            var index = Math.Max(Array.FindIndex(info.Meshes, m => m.Equals(name, StringComparison.OrdinalIgnoreCase)), 0);
            // Clamped: a malformed SmokeTime (int.MaxValue) would keep a stopped pooled emitter waiting for years (the
            // original's largest is 120 ticks).
            lifetime = Math.Clamp(info.ParticleTicks[index], 2, EffectParameters.MaxLifetimeTicks) / EffectTiming.TicksPerSecond;
            rate = Mathf.Max(EffectTiming.TicksPerSecond / Mathf.Max(info.FrequencyTicks, 1), 1.5f);
            rise = info.UpSpeedUnitsPerSecond; // already clamped to EffectParameters.MaxUpSpeed
            if (record.Type == DynamicEffectType.Smoke)
                rise = Mathf.Max(rise, 0.12f); // a gentle drift keeps stacked puffs from looking frozen
        }

        if (options.EmitterLifetime is { } own)
            lifetime = Mathf.Clamp(own, 2f / EffectTiming.TicksPerSecond, EffectParameters.MaxLifetimeTicks / EffectTiming.TicksPerSecond);
        if (options.EmitterRise is { } up)
        {
            rise = Mathf.Clamp(up, 0f, EffectParameters.UpSpeedToUnitsPerSecond(EffectParameters.MaxUpSpeed));
            if (record.Type == DynamicEffectType.Smoke)
                rise = Mathf.Max(rise, 0.12f); // the same floor
        }

        return (lifetime, rate, rise);
    }

    /// <summary>Sparks for one-shot fiery explosions (radial lights, lifetime animation); embers for fires.</summary>
    private static (GpuParticles3D? Sparks, GpuParticles3D? Embers) CreateSparkSystems(EffectRecord root)
    {
        EffectRecord? burst = null;
        EffectRecord? fire = null;
        foreach (var r in root.All())
        {
            var x = r.X;
            var light = x.TerrainLightColor;
            var bright = Mathf.Max(light.X, Mathf.Max(light.Y, light.Z));
            if (r.Type != DynamicEffectType.Explosion || bright < 0.3f)
                continue;
            if (x.FramePeriodTicks == 0 && EffectTiming.MaxExtent(x) >= 0.3f)
                burst ??= r;
            else if (x.FramePeriodTicks != 0 && x.KnownLightType == DynamicLightType.Random)
                fire ??= r;
        }

        GpuParticles3D? sparks = null, embers = null;
        if (burst != null)
        {
            var c = burst.X.TerrainLightColor;
            sparks = EffectParticles.CreateSparks(new Color(c.X, c.Y, c.Z), EffectTiming.MaxExtent(burst.X), embers: false);
        }

        if (fire != null)
        {
            var c = fire.X.TerrainLightColor;
            embers = EffectParticles.CreateSparks(new Color(c.X, c.Y, c.Z), EffectTiming.MaxExtent(fire.X), embers: true);
        }

        return (sparks, embers);
    }
}
