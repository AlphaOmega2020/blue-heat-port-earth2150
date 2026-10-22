using System.Globalization;
using Earth2150.Camera;
using Earth2150.Core;
using EarthTool.MSH.Assets;
using Godot;

namespace Earth2150.Effects;

/// <summary>
/// Debug gallery for every dynamic MSH effect (scenes/debug/EffectsGallery.tscn). Each effect loops on a grid cell
/// with its name; particle templates (smoke, keelwater) run as emitters. User arguments (after "--"):
///   --effect=PREFIX[,PREFIX...]  only effects whose name starts with one of the prefixes
///   --game-dir=PATH              original installation (otherwise auto-detected)
///   --camera=X,Z,DIST            camera focus (Godot X/Z) and distance
///   --spacing=UNITS              grid spacing (default 9)
///   --max-duration=SECONDS       cap very long lifetimes (craters, tracks) so loops stay watchable (default 12)
///   --speed=FACTOR               game-speed multiplier
///   --no-emitters                play particle templates once instead of as emitters
///   --no-sparks / --no-lights    disable the GPU spark bursts / dynamic lights
///   --capture                    hidden automated run (see RunFlags)
/// </summary>
public partial class EffectsGallery : Node3D
{
    private readonly Dictionary<string, string> _args = new(StringComparer.OrdinalIgnoreCase);
    private Label _hud = null!;
    private int _count;

    public override void _Ready()
    {
        ParseArgs();
        SetupEnvironment();
        var camera = new RtsCamera { Name = "RtsCamera", MinDistance = 2f };
        AddChild(camera);
        SetupHud();

        if (!GameAssets.Mount(_args.GetValueOrDefault("game-dir"), out var error))
        {
            _hud.Text = error;
            GD.PushError(error);
            return;
        }

        var prefixes = _args.GetValueOrDefault("effect", "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var names = EffectFactory.ListEffects()
            .Where(n => prefixes.Length == 0 || prefixes.Any(p => n.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var spacing = Float("spacing", 9f);
        var maxDuration = Float("max-duration", 12f);
        var columns = Math.Clamp((int)Mathf.Ceil(Mathf.Sqrt(names.Count * 1.4f)), 1, Math.Max(names.Count, 1));
        var rows = (names.Count + columns - 1) / columns;
        var extent = new Vector2(Math.Max(columns - 1, 0) * spacing, Math.Max(rows - 1, 0) * spacing);
        AddGround(extent, spacing);

        foreach (var name in names)
        {
            var cell = new Vector3(_count % columns * spacing, 0, _count / columns * spacing);
            if (AddEffect(name, cell, spacing, maxDuration))
                _count++;
        }

        camera.Bounds = new Rect2(-spacing * 2, -spacing * 2, extent.X + spacing * 4, extent.Y + spacing * 4);
        var center = new Vector3(extent.X / 2, 0, extent.Y / 2);
        var distance = names.Count <= 1 ? 9f : Mathf.Clamp(Mathf.Max(extent.X, extent.Y) * 0.8f, 12f, 300f);
        camera.LookAtPoint(center, distance);
        if (_args.TryGetValue("camera", out var cam))
        {
            var parts = cam.Split(',').Select(p => float.Parse(p, CultureInfo.InvariantCulture)).ToArray();
            camera.LookAtPoint(new Vector3(parts[0], 0, parts[1]), parts.Length > 2 ? parts[2] : null);
        }

        GD.Print($"EffectsGallery: {_count} of {names.Count} effects (filter '{string.Join(",", prefixes)}')");
    }

    public override void _ExitTree()
    {
        EffectFactory.ClearCache();
        GameAssets.Shutdown();
    }

    public override void _Process(double delta)
    {
        _hud.Text = $"{_count} effects   {Engine.GetFramesPerSecond()} FPS\n" +
                    "WASD/arrows: pan   wheel: zoom   Q/E, R/F: rotate & tilt   (--effect=PREFIX to filter)";
    }

    private bool AddEffect(string name, Vector3 cell, float spacing, float maxDuration)
    {
        var asset = EffectFactory.Load(name);
        if (asset == null)
            return false;

        var template = EffectFactory.IsParticleTemplate(asset);
        var emitter = template && !_args.ContainsKey("no-emitters");
        var options = new EffectOptions
        {
            Loop = true,
            Emitter = emitter,
            Sparks = !_args.ContainsKey("no-sparks"),
            Lights = !_args.ContainsKey("no-lights"),
            SpeedScale = Float("speed", 1f),
        };
        var instance = EffectFactory.Create(asset, name, options);
        instance.Duration = Mathf.Min(instance.Duration, maxDuration);
        instance.LoopDelay = Mathf.Clamp(instance.Duration * 0.5f, 0.15f, 0.5f);
        // Effects are authored around a hit point that is usually above the ground; lift parts placed below it, and
        // lift tiny airborne sprites (muzzle flashes, bullet hits, rocket exhaust) so the ground does not cover them.
        var lift = -Mathf.Min(LowestPoint(asset.RootDynamicObject, 0f), 0f);
        if (asset.RootDynamicObject.Children.Count == 0 && EffectTiming.MaxExtent(asset.RootDynamicObject.Extension) <= 0.2f &&
            asset.RootDynamicObject.Extension.KnownEffectType is DynamicEffectType.Explosion or DynamicEffectType.Smoke)
            lift = Mathf.Max(lift, 0.5f);
        instance.Position = cell + new Vector3(0, lift, 0);

        var rootType = asset.RootDynamicObject.Extension.KnownEffectType;
        var types = Types(asset.RootDynamicObject);
        if (types.Contains(DynamicEffectType.Lightning))
        {
            // The bolt drops 12 units onto its endpoint (the ground); its spark children sit 5 units below the entity.
            instance.Target = new Vector3(0, -instance.Position.Y, 0);
        }
        else if (types.Overlaps([DynamicEffectType.Laser, DynamicEffectType.LaserWall, DynamicEffectType.ElectricalCannon]))
        {
            instance.Position += new Vector3(-spacing * 0.3f, 1f, 0);
            instance.Target = new Vector3(spacing * 0.6f, -0.6f, 0);
        }
        else if (rootType == DynamicEffectType.Sphere)
        {
            instance.Position += new Vector3(0, 1f, 0);
        }

        AddChild(instance);

        var summary = string.Join(", ", types.Where(t => t != DynamicEffectType.Group).Select(t => t.ToString()));
        var seconds = instance.Duration.ToString("0.##", CultureInfo.InvariantCulture);
        var mode = emitter ? $"emitter, particle {seconds}s" : $"{seconds}s";
        AddLabel($"{name}\n{summary} ({mode})", cell + new Vector3(0, 0.02f, spacing * 0.36f));
        GD.Print($"  {name,-22} {mode,-26} {RecordList(asset.RootDynamicObject)}");
        return true;
    }

    /// <summary>Lowest Godot-Y of any record origin (child translations) or flat quad in the tree.</summary>
    private static float LowestPoint(DynamicObject o, float parentY)
    {
        var x = o.Extension;
        var y = parentY + Mathf.Min(GameSpace.FromMsh(x.ChildStartTranslation).Y, GameSpace.FromMsh(x.ChildEndTranslation).Y);
        var lowest = x.KnownEffectType == DynamicEffectType.FlatExplosion ? y + x.EffectDepthOffset : y;
        foreach (var c in o.Children)
            lowest = Mathf.Min(lowest, LowestPoint(c, y));
        return lowest;
    }

    private static HashSet<DynamicEffectType> Types(DynamicObject o)
    {
        var set = new HashSet<DynamicEffectType>();
        Collect(o);
        return set;

        void Collect(DynamicObject d)
        {
            if (d.Extension.KnownEffectType is { } t)
                set.Add(t);
            foreach (var c in d.Children)
                Collect(c);
        }
    }

    private static string RecordList(DynamicObject o)
    {
        var x = o.Extension;
        var own = x.KnownEffectType?.ToString() ?? $"#{x.EffectType}";
        return o.Children.Count == 0 ? own : $"{own}[{string.Join(" ", o.Children.Select(RecordList))}]";
    }

    private void AddLabel(string text, Vector3 position)
    {
        AddChild(new Label3D
        {
            Text = text,
            Position = position,
            FontSize = 48,
            PixelSize = 0.009f,
            RotationDegrees = new Vector3(-90, 0, 0),
            Modulate = new Color(0.8f, 0.86f, 0.95f),
            OutlineSize = 8,
            Width = 900,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        });
    }

    private void SetupEnvironment()
    {
        var environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.02f, 0.025f, 0.035f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.32f, 0.35f, 0.42f),
            AmbientLightEnergy = 0.55f,
            TonemapMode = Godot.Environment.ToneMapper.Aces,
            TonemapExposure = 1.0f,
            GlowEnabled = true,
            GlowIntensity = 0.6f,
            GlowStrength = 1.0f,
            GlowBloom = 0f,
            GlowHdrThreshold = 1.0f,
            GlowBlendMode = Godot.Environment.GlowBlendModeEnum.Screen,
        };
        environment.SetGlowLevel(1, 1f);
        environment.SetGlowLevel(2, 1f);
        environment.SetGlowLevel(3, 1f);
        environment.SetGlowLevel(4, 0.6f);
        environment.SetGlowLevel(5, 0.4f);
        AddChild(new WorldEnvironment { Name = "WorldEnvironment", Environment = environment });

        AddChild(new DirectionalLight3D
        {
            Name = "Moon",
            RotationDegrees = new Vector3(-55, -30, 0),
            LightEnergy = 1.0f,
            LightColor = new Color(0.75f, 0.82f, 1f),
            ShadowEnabled = false,
        });
    }

    private void AddGround(Vector2 extent, float spacing)
    {
        var size = new Vector2(extent.X + spacing * 4, extent.Y + spacing * 4);
        AddChild(new MeshInstance3D
        {
            Name = "Ground",
            Mesh = new PlaneMesh { Size = size },
            Position = new Vector3(extent.X / 2, 0, extent.Y / 2),
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.36f, 0.35f, 0.33f), Roughness = 0.95f },
        });
    }

    private void SetupHud()
    {
        var layer = new CanvasLayer { Name = "Hud" };
        _hud = new Label { Position = new Vector2(16, 12), Modulate = new Color(1, 1, 1, 0.9f) };
        _hud.AddThemeFontSizeOverride("font_size", 16);
        _hud.AddThemeConstantOverride("outline_size", 4);
        _hud.AddThemeColorOverride("font_outline_color", Colors.Black);
        layer.AddChild(_hud);
        AddChild(layer);
    }

    private void ParseArgs()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            var trimmed = arg.TrimStart('-');
            var eq = trimmed.IndexOf('=');
            if (eq < 0)
                _args[trimmed] = "";
            else
                _args[trimmed[..eq]] = trimmed[(eq + 1)..];
        }
    }

    private float Float(string key, float fallback) =>
        _args.TryGetValue(key, out var v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : fallback;
}
