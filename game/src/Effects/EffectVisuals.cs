using Earth2150.Core;
using EarthTool.MSH.Assets;
using Godot;
using P = Earth2150.Effects.EffectShaders.P;

namespace Earth2150.Effects;

/// <summary>
/// Explosion / Smoke / Shockwave / Line (camera-facing) and FlatExplosion / Keelwater (flat) rectangles. The rectangle
/// lanes (x0, y1, x1, y0) are interpolated by phase; billboards honour the world-unit camera-depth offset (fifth Size
/// value), flat quads lie in the local ground plane at that height.
/// </summary>
public sealed class SpriteVisual : EffectVisual
{
    private static QuadMesh? _quad;
    private readonly ShaderMaterial _material;
    private readonly bool _additive;
    private readonly bool _attached;

    public MeshInstance3D Instance { get; }

    internal static void ClearShared() => _quad = null;

    public SpriteVisual(EffectRecord record, EffectTexture texture, bool flat, int order)
    {
        var x = record.X;
        _additive = x.UsesAdditiveBlending;
        // Attached-particle handlers (Shockwave, Line, Keelwater) ignore the alpha mode.
        _attached = record.Type is DynamicEffectType.Shockwave or DynamicEffectType.Line or DynamicEffectType.Keelwater;
        _material = EffectShaders.CreateMaterial(EffectShaderKind.Sprite, _additive, texture);
        var extent = EffectTiming.MaxExtent(x);
        _material.SetShaderParameter(P.FlatMode, flat);
        // Shockwave records are never drawn by the shipped game's primary renderer; wrapping their strip texture into
        // a ring is an interpretation (see EffectFactory notes).
        _material.SetShaderParameter(P.Polar, record.Type == DynamicEffectType.Shockwave);
        _material.SetShaderParameter(P.FlatHeight, flat ? x.EffectDepthOffset : 0f);
        _material.SetShaderParameter(P.DepthOffset, flat ? 0f : x.EffectDepthOffset);
        _material.SetShaderParameter(P.SoftDistance, flat ? 0f : Mathf.Clamp(extent * 0.4f, 0.05f, 1.2f));
        _material.SetShaderParameter(P.Energy, _additive ? EffectFactory.AdditiveEnergy : 1f);

        var r = extent + Mathf.Abs(x.EffectDepthOffset) + 0.5f;
        Instance = new MeshInstance3D
        {
            Name = "Sprite",
            Mesh = _quad ??= new QuadMesh { Size = Vector2.One },
            MaterialOverride = _material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            SortingOffset = order * 0.01f,
            CustomAabb = new Aabb(new Vector3(-r, -r, -r), new Vector3(2 * r, 2 * r, 2 * r)),
        };
        record.Content.AddChild(Instance);
    }

    public override void Update(EffectRecord record, FrameSample sample, EffectFrame frame)
    {
        var x = record.X;
        _material.SetShaderParameter(P.Rect, EffectTiming.Rect(x, sample.Phase));
        _material.SetShaderParameter(P.CellA, EffectTiming.AtlasCell(x, sample.FrameA));
        _material.SetShaderParameter(P.CellB, EffectTiming.AtlasCell(x, sample.FrameB));
        _material.SetShaderParameter(P.Layers, new Vector3(0, 0, sample.Mix));
        _material.SetShaderParameter(P.Tint, VisibleColor(record, frame));
        var alpha = _attached ? Mathf.Lerp(x.StartAlpha, x.EndAlpha, sample.Phase) : EffectTiming.Alpha(x, sample, frame.Clock);
        _material.SetShaderParameter(P.Alpha, alpha);
    }
}

/// <summary>
/// Track and MappedExplosion: the original tessellates every terrain cell under the rectangle and maps the texture
/// frame onto it. A <see cref="Decal"/> does the same on any surface. Additive mapped explosions (ground glow) become
/// emissive decals; Track ignores the serialized RGB and only fades its alpha.
/// </summary>
public sealed class DecalVisual : EffectVisual
{
    private readonly Decal _decal;
    private readonly EffectTexture _texture;
    private readonly bool _additive;
    private readonly bool _track;
    private int _frame = int.MinValue;

    public DecalVisual(EffectRecord record, EffectTexture texture, int order)
    {
        _texture = texture;
        _additive = record.X.UsesAdditiveBlending;
        _track = record.Type == DynamicEffectType.Track;
        _decal = new Decal
        {
            Name = "Decal",
            // Texture U runs along the rectangle's Y lanes in the original UV formula: rotate so decal X follows game Y.
            RotationDegrees = new Vector3(0, 90, 0),
            UpperFade = 0.35f,
            LowerFade = 0.35f,
            NormalFade = 0.2f,
            AlbedoMix = _additive ? 0f : 1f,
            SortingOffset = order * 0.01f,
        };
        record.Content.AddChild(_decal);
    }

    public override void Reset() => _frame = int.MinValue;

    public override void Update(EffectRecord record, FrameSample sample, EffectFrame frame)
    {
        var x = record.X;
        var rect = EffectTiming.Rect(x, sample.Phase);
        var spanX = Mathf.Max(Mathf.Abs(rect.Z - rect.X), 0.01f);
        var spanY = Mathf.Max(Mathf.Abs(rect.Y - rect.W), 0.01f);
        _decal.Size = new Vector3(spanY, EffectFactory.DecalHeight, spanX);
        _decal.Position = new Vector3((rect.X + rect.Z) * 0.5f, 0, -(rect.Y + rect.W) * 0.5f);

        var index = _texture.WrapFrame(sample.Frame);
        if (index != _frame)
        {
            _frame = index;
            var tex = _texture.GetFrame(index);
            if (_additive)
                _decal.TextureEmission = tex;
            else
                _decal.TextureAlbedo = tex;
        }

        var alpha = Mathf.Clamp(EffectTiming.Alpha(x, sample, frame.Clock), 0f, 1f);
        if (_track)
        {
            _decal.Modulate = new Color(1, 1, 1, alpha);
        }
        else
        {
            var color = VisibleColor(record, frame);
            _decal.Modulate = new Color(color, alpha);
            if (_additive)
                _decal.EmissionEnergy = alpha * EffectFactory.DecalGlowEnergy;
        }
    }
}

/// <summary>
/// ScaleableObject (a static mesh such as NEXSFERA/NEXSHOCK/NEXATOM*, scaled by the record) and Sphere (the built-in
/// NEXSPHERE with a lifetime-selected 0..15 frame). The effect texture replaces the mesh's own material; container
/// frames are array layers so they cross-fade.
/// </summary>
public sealed class MeshVisual : EffectVisual
{
    private readonly ShaderMaterial _material;
    private readonly EffectTexture _texture;
    private readonly bool _sphere;

    public MeshVisual(EffectRecord record, EffectTexture texture, string meshName, bool sphere, int order)
    {
        _texture = texture;
        _sphere = sphere;
        var additive = record.X.UsesAdditiveBlending;
        _material = EffectShaders.CreateMaterial(EffectShaderKind.Mesh, additive, texture);
        _material.SetShaderParameter(P.Energy, additive ? EffectFactory.AdditiveEnergy : 1f);
        _material.SetShaderParameter(P.SoftDistance, 0.15f);

        var model = GameAssets.InstantiateMesh($"meshes\\{meshName}.msh", original: true)
                    ?? GameAssets.InstantiateMesh("meshes\\XXDEFAULT.msh", original: true);
        if (model == null)
        {
            GD.PushWarning($"Effect mesh '{meshName}' not found.");
            return;
        }

        model.Name = meshName;
        foreach (var node in model.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false))
        {
            if (node is MeshInstance3D mesh)
            {
                mesh.MaterialOverride = _material;
                mesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                mesh.SortingOffset = order * 0.01f;
            }
        }

        record.Content.AddChild(model);
    }

    public override void Update(EffectRecord record, FrameSample sample, EffectFrame frame)
    {
        var x = record.X;
        Vector3 layers;
        float alpha;
        if (_sphere)
        {
            // Sphere ignores the serialized frame/alpha fields: frame = clamp((elapsed << 4) / duration, .., 15).
            var f = Mathf.Clamp(16f * frame.Clock.Lifetime, 0f, 15f);
            var a = (int)f;
            layers = new Vector3(_texture.WrapFrame(a), _texture.WrapFrame(Math.Min(a + 1, 15)), frame.SmoothFrames ? f - a : 0f);
            alpha = 1f;
        }
        else
        {
            layers = new Vector3(_texture.WrapFrame(sample.FrameA), _texture.WrapFrame(sample.FrameB), sample.Mix);
            alpha = EffectTiming.Alpha(x, sample, frame.Clock);
        }

        _material.SetShaderParameter(P.Layers, layers);
        _material.SetShaderParameter(P.Alpha, alpha);
        _material.SetShaderParameter(P.Tint, VisibleColor(record, frame));
    }
}

/// <summary>Ribbon geometry of the original beam handlers.</summary>
public enum BeamShape
{
    /// <summary>Laser / LaserWall: one segment from the entity origin to its endpoint.</summary>
    Straight,

    /// <summary>ElectricalCannon: 10..30 jagged segments between origin and endpoint, re-randomized every frame.</summary>
    Electrical,

    /// <summary>Lightning: 30 jagged segments from 12 units above the endpoint down to it.</summary>
    Lightning,
}

/// <summary>
/// Laser, LaserWall, ElectricalCannon and Lightning. The original widens the strip with a heading-based side vector;
/// here the side vector is computed per vertex so the ribbon always faces the camera (no paper-thin beams), rendered
/// unshaded with HDR energy so it blooms.
/// </summary>
public sealed class BeamVisual : EffectVisual
{
    private readonly ShaderMaterial _material;
    private readonly ImmediateMesh _mesh = new();
    private readonly BeamShape _shape;
    private readonly bool _mirrorU;
    private readonly List<Vector3> _points = [];
    private readonly List<Vector3> _noise = [];
    private Vector3 _lastTarget = new(float.NaN, 0, 0);
    private int _lastSlot = -1;

    public BeamVisual(EffectRecord record, EffectTexture texture, BeamShape shape, int order)
    {
        _shape = shape;
        var x = record.X;
        var additive = x.UsesAdditiveBlending;
        _mirrorU = x.RibbonHalfWidth < 0;
        _material = EffectShaders.CreateMaterial(EffectShaderKind.Beam, additive, texture);
        _material.SetShaderParameter(P.HalfWidth, Mathf.Abs(x.RibbonHalfWidth));
        _material.SetShaderParameter(P.Energy, EffectFactory.BeamEnergy);
        var instance = new MeshInstance3D
        {
            Name = "Beam",
            Mesh = _mesh,
            MaterialOverride = _material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            ExtraCullMargin = Mathf.Abs(x.RibbonHalfWidth) * 2f + 2f,
            SortingOffset = order * 0.01f,
        };
        record.Content.AddChild(instance);
    }

    public override void Reset()
    {
        _lastSlot = -1;
        _lastTarget = new Vector3(float.NaN, 0, 0);
    }

    public override void Update(EffectRecord record, FrameSample sample, EffectFrame frame)
    {
        var x = record.X;
        var target = frame.TargetIn(record.Content);
        var slot = _shape == BeamShape.Straight ? 0 : (int)(frame.TimeSeconds * EffectFactory.BoltRegenerateRate);
        if (slot != _lastSlot || !target.IsEqualApprox(_lastTarget))
        {
            _lastSlot = slot;
            _lastTarget = target;
            Rebuild(record, target, frame);
        }

        _material.SetShaderParameter(P.CellA, Cell(x, sample.FrameA));
        _material.SetShaderParameter(P.CellB, Cell(x, sample.FrameB));
        _material.SetShaderParameter(P.Layers, new Vector3(0, 0, sample.Mix));
        _material.SetShaderParameter(P.Tint, VisibleColor(record, frame));
        _material.SetShaderParameter(P.Alpha, EffectTiming.Alpha(x, sample, frame.Clock));
    }

    private Vector4 Cell(DynamicEffectExtension x, int frame)
    {
        var cell = EffectTiming.AtlasCell(x, frame);
        // Negative half-width swaps the strip sides, mirroring U.
        return _mirrorU ? new Vector4(cell.X + cell.Z, cell.Y, -cell.Z, cell.W) : cell;
    }

    private void Rebuild(EffectRecord record, Vector3 target, EffectFrame frame)
    {
        _points.Clear();
        switch (_shape)
        {
            case BeamShape.Straight:
                _points.Add(Vector3.Zero);
                _points.Add(target);
                break;
            case BeamShape.Electrical:
                BuildElectrical(target, frame.Random);
                break;
            case BeamShape.Lightning:
                BuildLightning(record, target, frame);
                break;
        }

        _mesh.ClearSurfaces();
        if (_points.Count < 2)
            return;

        _mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles);
        for (var i = 0; i + 1 < _points.Count; i++)
        {
            var t0 = Tangent(i);
            var t1 = Tangent(i + 1);
            // Original emission order per segment: (L[i], L[i+1], R[i]) then (R[i], L[i+1], R[i+1]); V by segment end.
            Vertex(_points[i], t0, 0, 0);
            Vertex(_points[i + 1], t1, 0, 1);
            Vertex(_points[i], t0, 1, 0);
            Vertex(_points[i], t0, 1, 0);
            Vertex(_points[i + 1], t1, 0, 1);
            Vertex(_points[i + 1], t1, 1, 1);
        }

        _mesh.SurfaceEnd();
    }

    private void Vertex(Vector3 p, Vector3 tangent, float side, float v)
    {
        _mesh.SurfaceSetNormal(tangent);
        _mesh.SurfaceSetUV(new Vector2(side, v));
        _mesh.SurfaceAddVertex(p);
    }

    private Vector3 Tangent(int i)
    {
        var a = _points[Math.Max(i - 1, 0)];
        var b = _points[Math.Min(i + 1, _points.Count - 1)];
        var t = b - a;
        return t.LengthSquared() > 1e-10f ? t.Normalized() : Vector3.Up;
    }

    /// <summary>CRT-style jitter q = ((rand() &amp; 63) - 16) / 16, in [-1, 2.9375].</summary>
    private static float Jitter(Random random) => (random.Next(64) - 16) / 16f;

    private void BuildElectrical(Vector3 target, Random random)
    {
        // k = clamp((|dx_raw| >> 6) + (|dy_raw| >> 6), 5, 15) with 8.8 fixed point, i.e. 4 per world unit.
        var k = Math.Clamp((int)(Mathf.Abs(target.X) * 4f) + (int)(Mathf.Abs(target.Z) * 4f), 5, 15);
        var pairs = 2 * k + 1;
        var perpendicular = new Vector3(target.Z, 0, -target.X) / (2f * pairs);
        _noise.Clear();
        _noise.Add(Vector3.Zero);
        for (var i = 1; i <= k; i++)
            _noise.Add(_noise[i - 1] + perpendicular * Jitter(random));

        var segments = 2 * k;
        for (var i = 0; i <= segments; i++)
        {
            var n = i == segments ? Vector3.Zero : _noise[Math.Min(i, segments - i)];
            _points.Add(target * ((float)i / segments) + n);
        }
    }

    private void BuildLightning(EffectRecord record, Vector3 target, EffectFrame frame)
    {
        // 31 pairs from 12 units above the endpoint down to it; noise accumulates along the camera's side vector.
        var halfWidth = Mathf.Abs(record.X.RibbonHalfWidth);
        var side = Vector3.Right;
        if (frame.Camera != null && record.Content.IsInsideTree())
            side = (record.Content.GlobalBasis.Inverse() * frame.Camera.GlobalBasis.X).Normalized();
        var h = side * halfWidth;
        _noise.Clear();
        _noise.Add(Vector3.Zero);
        for (var i = 1; i <= 15; i++)
            _noise.Add(_noise[i - 1] + h * Jitter(frame.Random));

        var top = target + new Vector3(0, EffectFactory.LightningHeight, 0);
        for (var i = 0; i <= 30; i++)
            _points.Add(top.Lerp(target, i / 30f) + _noise[Math.Min(i, 30 - i)]);
    }
}
