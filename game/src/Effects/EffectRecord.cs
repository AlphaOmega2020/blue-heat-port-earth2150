using System.Text;
using Earth2150.Core;
using EarthTool.MSH.Assets;
using Godot;

namespace Earth2150.Effects;

/// <summary>Per-frame inputs shared by all records of one <see cref="EffectInstance"/>.</summary>
public sealed class EffectFrame
{
    public EffectClock Clock;
    public bool SmoothFrames = true;

    /// <summary>Beam endpoint in the instance's local space (Godot axes).</summary>
    public Vector3 Target;

    /// <summary>Approximation of the sampled terrain light (0..1) that Smoke and attached billboards are modulated by.</summary>
    public float AmbientLight = 0.85f;

    public float LightEnergy = 1f;
    public float TimeSeconds;
    public Camera3D? Camera;
    public Random Random = new();
    public Node3D Instance = null!;

    /// <summary><see cref="Target"/> expressed in the local space of <paramref name="node"/>.</summary>
    public Vector3 TargetIn(Node3D node) => node == Instance ? Target : node.ToLocal(Instance.ToGlobal(Target));
}

/// <summary>
/// One record of the dynamic tree as Godot nodes. <see cref="Node"/> carries the translation interpolated by the parent
/// (Position → Position2 over the parent's phase); <see cref="Content"/> holds the visual and the child records and is
/// scaled by ScaleableObject records so descendants inherit the scale, like the original's model matrix.
/// </summary>
public sealed class EffectRecord
{
    public DynamicObject Source { get; }
    public DynamicEffectExtension X => Source.Extension;
    public DynamicEffectType? Type => X.KnownEffectType;
    public Node3D Node { get; }
    public Node3D Content { get; }
    public EffectVisual? Visual { get; set; }
    public EffectLight? Light { get; set; }
    public List<EffectRecord> Children { get; } = [];
    public Vector3 StartPosition { get; }
    public Vector3 EndPosition { get; }

    public string MeshName => Encoding.ASCII.GetString(X.MeshNameBytes.ToArray());
    public string TexturePath => Encoding.ASCII.GetString(X.TexturePathBytes.ToArray());

    public EffectRecord(DynamicObject source, int index)
    {
        Source = source;
        Node = new Node3D { Name = $"{index:00}_{source.Extension.KnownEffectType?.ToString() ?? source.Extension.EffectType.ToString()}" };
        Content = Node;
        if (Type == DynamicEffectType.ScalableObject)
        {
            Content = new Node3D { Name = "Scaled" };
            Node.AddChild(Content);
        }

        StartPosition = GameSpace.FromMsh(source.Extension.ChildStartTranslation);
        EndPosition = GameSpace.FromMsh(source.Extension.ChildEndTranslation);
    }

    public void Update(EffectFrame frame)
    {
        var sample = EffectTiming.Sample(X, frame.Clock, frame.SmoothFrames);
        if (Type == DynamicEffectType.ScalableObject)
        {
            var scale = Mathf.Lerp(X.StartModelScale, X.EndModelScale, sample.Phase);
            // A zero scale collapses the target in the original; keep the basis invertible for Godot.
            var s = Mathf.Abs(scale) < 1e-3f ? 1e-3f * (scale < 0 ? -1 : 1) : scale;
            Content.Scale = new Vector3(s, s, s);
        }

        Visual?.Update(this, sample, frame);
        Light?.Update(this, sample, frame);
        foreach (var child in Children)
        {
            child.Node.Position = child.StartPosition.Lerp(child.EndPosition, sample.Phase);
            child.Update(frame);
        }
    }

    /// <summary>Depth-first enumeration of this record and its descendants.</summary>
    public IEnumerable<EffectRecord> All()
    {
        yield return this;
        foreach (var child in Children)
        foreach (var r in child.All())
            yield return r;
    }
}

/// <summary>Visible primitive of one record.</summary>
public abstract class EffectVisual
{
    public abstract void Update(EffectRecord record, FrameSample sample, EffectFrame frame);

    /// <summary>Called when the instance (re)starts, e.g. to re-randomize.</summary>
    public virtual void Reset()
    {
    }

    /// <summary>Visible RGB per the original handler: Smoke and attached billboards are modulated by sampled light.</summary>
    protected static Color VisibleColor(EffectRecord record, EffectFrame frame)
    {
        var c = record.X.VisibleEffectColor;
        var color = new Color(c.X, c.Y, c.Z);
        switch (record.Type)
        {
            case DynamicEffectType.Smoke:
            case DynamicEffectType.Shockwave:
            case DynamicEffectType.Line:
                var lit = Mathf.Min(1f, frame.AmbientLight * record.X.VisibleTerrainLightGain);
                color = new Color(color.R * lit, color.G * lit, color.B * lit);
                break;
            case DynamicEffectType.Keelwater:
                color = EffectFactory.WaterColor;
                break;
        }

        return color;
    }
}

/// <summary>
/// Radial (or line) terrain light of a record as a modern dynamic light. The original stamps the light into the
/// terrain-light grid one unit above the entity with falloff 1/(d²+1) cut below 0.05 (radius ≈ 4.4 cells).
/// </summary>
public sealed class EffectLight
{
    private readonly OmniLight3D _light;
    private readonly bool _line;
    private readonly bool _useIntensity;
    private System.Numerics.Vector3 _color;
    private float _baseEnergy;
    private float _random = 0.5f;
    private int _lastTick = -1;

    public EffectLight(EffectRecord record, bool line)
    {
        _line = line;
        // LaserWall rasterizes its line without the light-type intensity.
        _useIntensity = record.Type != DynamicEffectType.LaserWall;
        _light = new OmniLight3D
        {
            Name = "Light",
            OmniRange = EffectFactory.LightRange,
            OmniAttenuation = 1f,
            ShadowEnabled = false,
            LightEnergy = 0f,
            Position = new Vector3(0, 1f, 0),
        };
        SetColor(record.X.TerrainLightColor);
        record.Node.AddChild(_light);
    }

    /// <summary>
    /// Folds another co-located radial light into this one. The original keeps the per-channel maximum of radial
    /// lights in its terrain-light grid instead of adding them, so stacked layers of one explosion do not sum up.
    /// </summary>
    public void Merge(System.Numerics.Vector3 color) => SetColor(System.Numerics.Vector3.Max(_color, color));

    /// <summary>Called when the instance (re)starts: the flicker draws a new value on the first tick.</summary>
    public void Reset()
    {
        _lastTick = -1;
        _random = 0.5f;
        _light.LightEnergy = 0f;
    }

    private void SetColor(System.Numerics.Vector3 c)
    {
        _color = c;
        var max = Mathf.Max(c.X, Mathf.Max(c.Y, c.Z));
        _baseEnergy = max * EffectFactory.LightEnergyScale;
        _light.LightColor = new Color(c.X / max, c.Y / max, c.Z / max);
    }

    public void Update(EffectRecord record, FrameSample sample, EffectFrame frame)
    {
        var tick = (int)frame.Clock.ElapsedTicks;
        if (tick != _lastTick)
        {
            _lastTick = tick;
            _random = (float)frame.Random.NextDouble();
        }

        var intensity = _useIntensity ? EffectTiming.LightIntensity(record.X, frame.Clock, _random) : 1f;
        _light.LightEnergy = _baseEnergy * intensity * frame.LightEnergy;
        if (_line)
        {
            // A line light from the entity origin to its endpoint: one light at the middle covering the segment.
            var target = frame.TargetIn(record.Node);
            _light.Position = target * 0.5f + new Vector3(0, 1f, 0);
            _light.OmniRange = EffectFactory.LightRange + target.Length() * 0.5f;
        }
    }
}
