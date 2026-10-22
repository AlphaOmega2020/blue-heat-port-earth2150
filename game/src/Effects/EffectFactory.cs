using Godot;

namespace Earth2150.Effects;

/// <summary>
/// Turns the dynamic MSH files of Meshes.wd (explosions, smoke, lasers, lightning, tracks, ...) into self-animating
/// <see cref="EffectInstance"/> nodes. Every record of the dynamic tree keeps the original timing (lifetime or periodic
/// frames, start→end rectangle, alpha ramp, Position→Position2 child motion, ScaleableObject scale) and is rendered
/// with a modern equivalent (MSH_FORMAT.md "Effect dispatch and field consumption"):
/// <list type="bullet">
/// <item>Explosion, Smoke, Line: camera-facing sprite-sheet billboard (cross-faded frames, soft particles, camera-depth
/// offset, additive or alpha blending). Smoke is tinted by an ambient-light stand-in × the record's light gain.</item>
/// <item>FlatExplosion: the same sprite lying in the local ground plane at the fifth Size value.</item>
/// <item>Keelwater: flat foam sprite on the water plane with the water colour.</item>
/// <item>Shockwave: never drawn by the shipped primary renderer; rendered as a billboard whose strip texture is wrapped
/// into a ring (interpretation).</item>
/// <item>Track, MappedExplosion: <see cref="Decal"/> projected on whatever is below (container texture frames; additive
/// mapped explosions become emissive ground glow).</item>
/// <item>ScaleableObject: the referenced static mesh (NEXSFERA, NEXSHOCK, NEXATOM*) with the effect texture/frames,
/// interpolated uniform scale inherited by children. Sphere: NEXSPHERE with the 0..15 lifetime frame.</item>
/// <item>Laser, LaserWall: camera-facing textured ribbon to <see cref="EffectInstance.Target"/>; ElectricalCannon:
/// 10..30 jagged segments re-randomized ~25×/s; Lightning: 31-point bolt from 12 units above the target. Unshaded HDR
/// so they bloom.</item>
/// <item>Group (type 0): container only.</item>
/// <item>Terrain lights: <see cref="OmniLight3D"/> one unit above the record with the light-type intensity profile
/// (Const/Pyramid/Trapezium/Random); co-located radial lights merge by per-channel maximum like the original grid.</item>
/// <item>Extras: Smoke/Keelwater particle templates can run as GPU particle emitters (spawn rate, particle lifetime and
/// rise speed from earth2150.par); fiery one-shot explosions get a GPU spark burst, fires get rising embers.</item>
/// </list>
/// Lifetimes come from earth2150.par (Explosion ticks, Smoke particle times) when the effect is referenced there.
/// </summary>
public static partial class EffectFactory
{
    /// <summary>Multiplier for additive sprites (1 = original brightness; overlapping layers exceed 1 and bloom).</summary>
    public const float AdditiveEnergy = 1.0f;

    /// <summary>HDR multiplier for lasers and lightning.</summary>
    public const float BeamEnergy = 2.0f;

    /// <summary>Emission energy of additive ground decals (MappedExplosion glow).</summary>
    public const float DecalGlowEnergy = 1.0f;

    /// <summary>Vertical projection depth of terrain decals (Track, MappedExplosion).</summary>
    public const float DecalHeight = 3f;

    /// <summary>Light energy per unit of the record's terrain-light colour.</summary>
    public const float LightEnergyScale = 0.7f;

    /// <summary>Radius of the original radial terrain light (1/(d²+1) cut below 0.05 is about 4.4 cells).</summary>
    public const float LightRange = 4.5f;

    /// <summary>Height above the endpoint where the Lightning bolt starts.</summary>
    public const float LightningHeight = 12f;

    /// <summary>How often per second jagged bolts are re-randomized (the original did it every rendered frame).</summary>
    public const float BoltRegenerateRate = 25f;

    /// <summary>Stand-in for the global water RGB that Keelwater billboards use.</summary>
    public static readonly Color WaterColor = new(0.78f, 0.88f, 0.92f);
}
