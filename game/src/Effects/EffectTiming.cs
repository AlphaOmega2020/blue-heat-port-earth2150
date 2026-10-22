using EarthTool.MSH.Assets;
using Godot;

namespace Earth2150.Effects;

/// <summary>Clock state shared by every record of one effect instance during an update.</summary>
public readonly record struct EffectClock(float ElapsedTicks, float DurationTicks)
{
    /// <summary>Lifetime progress E/D in [0, 1].</summary>
    public float Lifetime => DurationTicks <= 0 ? 1f : Mathf.Clamp(ElapsedTicks / DurationTicks, 0f, 1f);

    /// <summary>Ticks remaining until the owning entity is removed.</summary>
    public float RemainingTicks => Mathf.Max(DurationTicks - ElapsedTicks, 0f);
}

/// <summary>Result of evaluating a record's frame logic at one moment.</summary>
public readonly record struct FrameSample(float Phase, int FrameA, int FrameB, float Mix)
{
    /// <summary>Source frame (first frame + index) that the original would show.</summary>
    public int Frame => Mix < 0.5f ? FrameA : FrameB;
}

/// <summary>
/// The original renderer's timing rules (MSH_FORMAT.md "Dynamic runtime semantics"), evaluated with continuous time so
/// frames can be cross-faded. Period 0 ties the sprite to the owner's lifetime; a nonzero period cycles it every
/// <c>period</c> simulation ticks independently of the lifetime.
/// </summary>
public static class EffectTiming
{
    /// <summary>Normal simulation rate of the original (game speed varies it from 5 to 50).</summary>
    public const float TicksPerSecond = 20f;

    public static FrameSample Sample(DynamicEffectExtension x, EffectClock clock, bool smooth)
    {
        var count = x.FrameCount;
        var first = x.FirstSourceFrame;
        if (x.FramePeriodTicks == 0)
        {
            // Lifetime mode: phase = E/D, frame index = C*E/D. The original removes the entity before index C shows.
            var phase = clock.Lifetime;
            if (count <= 1)
                return new FrameSample(phase, first, first, 0f);

            var f = Mathf.Clamp(count * phase, 0f, count - 1);
            var a = (int)f;
            var b = Math.Min(a + 1, count - 1);
            return new FrameSample(phase, first + a, first + b, smooth ? f - a : 0f);
        }

        // Periodic mode: index = (T / P) mod C, phase = index / C. T is the global tick counter (wraps freely).
        var period = (float)(uint)x.FramePeriodTicks;
        var frames = count <= 0 ? 1 : count;
        var t = clock.ElapsedTicks / period;
        var cycle = t % frames;
        var ia = (int)cycle;
        var ib = (ia + 1) % frames;
        var frac = cycle - ia;
        // The original steps phase with the frame index; a continuous phase keeps size/alpha ramps smooth.
        var p = smooth ? cycle / frames : (float)ia / frames;
        return new FrameSample(p, first + ia, first + ib, smooth && count > 1 ? frac : 0f);
    }

    /// <summary>Alpha mode 0 interpolates with the frame phase, any nonzero mode with lifetime progress.</summary>
    public static float Alpha(DynamicEffectExtension x, FrameSample sample, EffectClock clock)
    {
        var t = x.AlphaTimingMode != 0 ? clock.Lifetime : sample.Phase;
        return x.StartAlpha * (1f - t) + x.EndAlpha * t;
    }

    /// <summary>Rectangle lanes (x0, y1, x1, y0) interpolated start to end by phase.</summary>
    public static Vector4 Rect(DynamicEffectExtension x, float phase)
    {
        var a = x.StartEffectRectangle;
        var b = x.EndEffectRectangle;
        return new Vector4(
            Mathf.Lerp(a.X0, b.X0, phase),
            Mathf.Lerp(a.Y1, b.Y1, phase),
            Mathf.Lerp(a.X1, b.X1, phase),
            Mathf.Lerp(a.Y0, b.Y0, phase));
    }

    /// <summary>Largest absolute rectangle lane over the whole animation (for culling bounds and sizing).</summary>
    public static float MaxExtent(DynamicEffectExtension x)
    {
        var a = x.StartEffectRectangle;
        var b = x.EndEffectRectangle;
        return new[] { a.X0, a.X1, a.Y0, a.Y1, b.X0, b.X1, b.Y0, b.Y1 }.Max(Mathf.Abs);
    }

    /// <summary>
    /// Light-type intensity: Const 1, Pyramid min(D, 2m)/D, Trapezium min(D, 3m)/D with m = min(elapsed, remaining),
    /// Random 0.8..1.2 (re-rolled per light rebuild); unknown values behave like Const.
    /// </summary>
    public static float LightIntensity(DynamicEffectExtension x, EffectClock clock, float random01)
    {
        var d = clock.DurationTicks;
        var m = Mathf.Min(clock.ElapsedTicks, clock.RemainingTicks);
        return x.KnownLightType switch
        {
            DynamicLightType.Pyramid when d > 0 => Mathf.Min(d, 2f * m) / d,
            DynamicLightType.Trapezium when d > 0 => Mathf.Min(d, 3f * m) / d,
            DynamicLightType.Random => 0.8f + random01 * 0.4f,
            _ => 1f,
        };
    }

    /// <summary>Atlas cell of <paramref name="frame"/> as (u0, v0, du, dv), using the stored reciprocals like the original.</summary>
    public static Vector4 AtlasCell(DynamicEffectExtension x, int frame)
    {
        var columns = x.SpriteSheetColumnCount;
        if (columns <= 0)
            return new Vector4(0, 0, 1, 1);

        var du = x.ReciprocalColumnCount;
        var dv = x.ReciprocalRowCount;
        if (du == 0f) du = 1f;
        if (dv == 0f) dv = 1f;
        var row = frame / columns;
        var column = frame % columns;
        return new Vector4(column * du, row * dv, du, dv);
    }
}
