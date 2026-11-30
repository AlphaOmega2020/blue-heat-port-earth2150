using EarthTool.MSH.Assets;
using Godot;
using P = Earth2150.Effects.EffectShaders.P;

namespace Earth2150.Effects;

/// <summary>
/// GPU particle systems used where they improve on the original: emitters for the smoke / keelwater particle
/// templates (the original spawns one billboard per tick from a Smoke-class emitter and never moves it except for the
/// emitter's rise speed), and spark / ember bursts for fiery explosions.
/// </summary>
public static class EffectParticles
{
    private static Texture2D? _sparkTexture;

    internal static void ClearShared() => _sparkTexture = null;

    /// <summary>
    /// Continuous emitter that draws every particle with the record's own animation (rectangle growth, alpha ramp,
    /// sprite-sheet frames) evaluated from the particle's age in the shader. With <paramref name="exactRate"/> the emitter
    /// has <paramref name="rate"/> × lifetime particles, rounded and kept between 2 and 256, so it spawns that rate a second
    /// (Amount / Lifetime) only when rate × lifetime is a whole number within 2..256 (SMOKE_SR: 12.5 × 0.8 s = 10), else it is
    /// off by up to half a particle per lifetime because of the rounding (more where the 2..256 clamp applies); without it a little more (a smoke's own rate is only
    /// an estimate).
    /// </summary>
    public static GpuParticles3D CreateEmitter(EffectRecord record, EffectTexture texture, float lifetime, float rate,
        float riseSpeed, EffectFrame frame, bool exactRate = false)
    {
        var x = record.X;
        var flat = record.Type is DynamicEffectType.Keelwater or DynamicEffectType.FlatExplosion;
        var smoke = record.Type == DynamicEffectType.Smoke;
        var additive = x.UsesAdditiveBlending;
        var extent = EffectTiming.MaxExtent(x);

        var material = EffectShaders.CreateMaterial(EffectShaderKind.SpriteParticles, additive, texture);
        var a = x.StartEffectRectangle;
        var b = x.EndEffectRectangle;
        material.SetShaderParameter(P.Rect0, new Vector4(a.X0, a.Y1, a.X1, a.Y0));
        material.SetShaderParameter(P.Rect1, new Vector4(b.X0, b.Y1, b.X1, b.Y0));
        material.SetShaderParameter(P.AlphaRange, new Vector2(x.StartAlpha, x.EndAlpha));
        material.SetShaderParameter(P.Frames, new Vector4(x.FirstSourceFrame, Math.Max(x.FrameCount, 1),
            Math.Max(x.SpriteSheetColumnCount, 1), (uint)x.FramePeriodTicks));
        material.SetShaderParameter(P.Reciprocals, new Vector2(
            x.ReciprocalColumnCount == 0 ? 1f : x.ReciprocalColumnCount,
            x.ReciprocalRowCount == 0 ? 1f : x.ReciprocalRowCount));
        material.SetShaderParameter(P.Smooth, frame.SmoothFrames ? 1f : 0f);
        material.SetShaderParameter(P.TickRate, EffectTiming.TicksPerSecond);
        material.SetShaderParameter(P.Spin, smoke ? 1f : 0f);
        material.SetShaderParameter(P.Tint, ColorOf(record, frame));
        material.SetShaderParameter(P.Energy, additive ? EffectFactory.AdditiveEnergy : 1f);
        material.SetShaderParameter(P.FlatMode, flat);
        material.SetShaderParameter(P.FlatHeight, flat ? x.EffectDepthOffset : 0f);
        material.SetShaderParameter(P.DepthOffset, flat ? 0f : x.EffectDepthOffset);
        material.SetShaderParameter(P.SoftDistance, flat ? 0f : Mathf.Clamp(extent * 0.4f, 0.05f, 1.2f));

        var process = new ParticleProcessMaterial
        {
            Direction = Vector3.Up,
            Spread = smoke ? 12f : 0f,
            InitialVelocityMin = riseSpeed * 0.8f,
            InitialVelocityMax = riseSpeed * 1.2f,
            Gravity = Vector3.Zero,
            AngleMin = smoke ? -180f : 0f,
            AngleMax = smoke ? 180f : 0f,
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = Mathf.Max(0.02f, extent * 0.15f),
        };

        var amount = exactRate ? Math.Clamp((int)MathF.Round(rate * lifetime), 2, 256) : Math.Clamp((int)Mathf.Ceil(rate * lifetime) + 1, 2, 256);
        var reach = extent * 2f + riseSpeed * lifetime + 1f;
        return new GpuParticles3D
        {
            Name = "Emitter",
            Amount = amount,
            Lifetime = lifetime,
            ProcessMaterial = process,
            DrawPass1 = new QuadMesh { Size = Vector2.One, Material = material },
            LocalCoords = false,
            DrawOrder = additive ? GpuParticles3D.DrawOrderEnum.Index : GpuParticles3D.DrawOrderEnum.ViewDepth,
            VisibilityAabb = new Aabb(new Vector3(-reach, -reach, -reach), new Vector3(2 * reach, 2 * reach + riseSpeed * lifetime, 2 * reach)),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Emitting = false,
        };
    }

    /// <summary>Hot debris sparks thrown out by an explosion (one shot) or embers rising from a fire (continuous).</summary>
    public static GpuParticles3D CreateSparks(Color color, float size, bool embers)
    {
        var hot = new Color(Mathf.Max(color.R, 0.4f) * 5f, Mathf.Max(color.G, 0.3f) * 3.6f, Mathf.Max(color.B, 0.15f) * 2f);
        var gradient = new Gradient
        {
            Offsets = [0f, 0.25f, 1f],
            Colors = [new Color(hot.R * 1.3f, hot.G * 1.3f, hot.B * 1.3f, 1f), new Color(hot.R, hot.G * 0.6f, hot.B * 0.3f, 1f), new Color(hot.R * 0.4f, hot.G * 0.12f, 0f, 0f)],
        };
        var process = new ParticleProcessMaterial
        {
            Direction = Vector3.Up,
            Spread = embers ? 20f : 70f,
            InitialVelocityMin = embers ? 0.5f : 2.5f * Mathf.Sqrt(size),
            InitialVelocityMax = embers ? 1.3f : 6.5f * Mathf.Sqrt(size),
            Gravity = embers ? new Vector3(0, 0.35f, 0) : new Vector3(0, -9.8f, 0),
            DampingMin = embers ? 0.2f : 0.8f,
            DampingMax = embers ? 0.4f : 1.6f,
            ScaleMin = 0.6f,
            ScaleMax = 1.2f,
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = Mathf.Max(0.05f, size * 0.25f),
            ColorRamp = new GradientTexture1D { Gradient = gradient, UseHdr = true },
            TurbulenceEnabled = embers,
            TurbulenceNoiseStrength = 0.6f,
            TurbulenceNoiseScale = 2f,
        };

        var material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            VertexColorUseAsAlbedo = true,
            AlbedoTexture = _sparkTexture ??= CreateSparkTexture(),
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DisableFog = true,
            DisableReceiveShadows = true,
        };

        var amount = embers ? 10 : Math.Clamp((int)(14 + 18 * size), 14, 64);
        return new GpuParticles3D
        {
            Name = embers ? "Embers" : "Sparks",
            Amount = amount,
            Lifetime = embers ? 1.6f : 0.9f,
            OneShot = !embers,
            Explosiveness = embers ? 0f : 0.92f,
            Randomness = 0.5f,
            ProcessMaterial = process,
            DrawPass1 = new QuadMesh { Size = embers ? new Vector2(0.035f, 0.1f) : new Vector2(0.045f, 0.32f), Material = material },
            TransformAlign = GpuParticles3D.TransformAlignEnum.ZBillboardYToVelocity,
            LocalCoords = false,
            VisibilityAabb = new Aabb(new Vector3(-8, -2, -8), new Vector3(16, 12, 16)),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Emitting = false,
        };
    }

    private static Color ColorOf(EffectRecord record, EffectFrame frame)
    {
        var c = record.X.VisibleEffectColor;
        var color = new Color(c.X, c.Y, c.Z);
        if (record.Type == DynamicEffectType.Keelwater)
            return EffectFactory.WaterColor;
        if (record.Type is DynamicEffectType.Smoke or DynamicEffectType.Shockwave or DynamicEffectType.Line or DynamicEffectType.Explosion)
        {
            // Generic attached billboards are modulated by sampled terrain light × the fourth Color value.
            var lit = Mathf.Min(1f, frame.AmbientLight * record.X.VisibleTerrainLightGain);
            if (!record.X.UsesAdditiveBlending)
                color = new Color(color.R * lit, color.G * lit, color.B * lit);
        }

        return color;
    }

    private static Texture2D CreateSparkTexture()
    {
        var gradient = new Gradient
        {
            Offsets = [0f, 0.35f, 1f],
            Colors = [Colors.White, new Color(1, 1, 1, 0.6f), new Color(1, 1, 1, 0)],
        };
        return new GradientTexture2D
        {
            Gradient = gradient,
            Fill = GradientTexture2D.FillEnum.Radial,
            FillFrom = new Vector2(0.5f, 0.5f),
            FillTo = new Vector2(0.5f, 0f),
            Width = 32,
            Height = 32,
        };
    }
}
