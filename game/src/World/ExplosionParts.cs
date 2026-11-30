using Earth2150.Effects;
using EarthTool.PAR.Models;
using EarthTool.PAR.Models.Abstracts;
using Godot;

namespace Earth2150.World;

/// <summary>
/// A Smoke entity of earth2150.par as the presenters draw it: <see cref="Own"/> is its own mesh (null for
/// <c>SMOKE_NULL</c>, the original's "no mesh", a 0.02-cell dot), <see cref="Puff"/> the first of its three puff meshes
/// (a particle template), <see cref="FrequencyTicks"/> how often a standing one puffs, <see cref="EmitTicks"/> how long it
/// puffs (<c>StartingTime + SmokingTime + EndingTime</c>; 10000 and more: as long as its owner lives) and
/// <see cref="Spacing"/> the cells of flight between two puffs of a moving one (<c>NewSmokeDistance</c> / 64, see
/// CombatPresenter.Trails).
/// </summary>
public sealed record SmokeEmitterData(string Name, string? Own, string? Puff, int FrequencyTicks, int EmitTicks, float Spacing)
{
    /// <summary>The puffs a second of a standing emitter at game speed 1 (one every <see cref="FrequencyTicks"/> ticks).</summary>
    public float StandingRate => EffectTiming.TicksPerSecond / Math.Max(FrequencyTicks, 1);

    /// <summary>Puffs for a limited time (an explosion's smoke), not for as long as an owner lives (a trail, a fire).</summary>
    public bool Limited => EmitTicks is > 0 and < 10000;

    /// <summary>The pool key of a standing emitter of this smoke (its puff mesh and rate are built in).</summary>
    public string? StandingKey { get; } = Puff == null ? null : $"{Puff}@{Name}";
}

/// <summary>One part of an explosion: its effect mesh and smoke, <see cref="DelayTicks"/> after the explosion starts.</summary>
public readonly record struct ExplosionPart(int DelayTicks, string? Mesh, SmokeEmitterData? Smoke);

/// <summary>
/// What an explosion entity of earth2150.par shows: an <c>Explosion</c> its mesh and its <c>SmokeId</c> (<c>EXP_FIRE_BIG1</c>,
/// the hit of heavy rockets, bombs and meteors, leaves <c>SMOKE_GROUND</c> behind: a puff every 4 ticks for 17 ticks,
/// each living 24 ticks and growing from 0.4 to 1.5 cells); a <c>MultiExplosion</c> its sub-objects, each
/// <c>Time</c><i>n</i> ticks after the start (<c>EXP_AT_SM1</c>, the atomic hit of <c>MIS_HR4</c> and <c>MIS_BOMB4</c>:
/// the sphere and the first shockwave at once, the mushroom after 20 ticks, the second shockwave after 25). Not drawn:
/// the sub-objects' <c>Angle</c>/<c>Dist4X</c> offsets (all 0 for the weapons' explosions; the units' and buildings' losses
/// use them for their debris) and the <c>FlyingWaste</c> debris itself.
/// </summary>
public static class ExplosionParts
{
    /// <summary>The original's "no mesh" Smoke mesh: an invisible dot.</summary>
    public const string NoMesh = "SMOKE_NULL";

    private static readonly Dictionary<string, SmokeEmitterData?> Smokes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, ExplosionPart[]> Parts = new(StringComparer.OrdinalIgnoreCase);

    private static Formats.Par.ParDatabase Rules => Core.GameAssets.Rules;

    /// <summary>The Smoke entity <paramref name="name"/> (<see cref="SmokeEmitterData"/>), or null.</summary>
    public static SmokeEmitterData? Smoke(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        if (Smokes.TryGetValue(name, out var known))
            return known;
        SmokeEmitterData? data = null;
        if (Rules.Find(name) is { Model: EarthTool.PAR.Models.Smoke smoke } entity)
        {
            var own = entity.Mesh is { } mesh && !mesh.Equals(NoMesh, StringComparison.OrdinalIgnoreCase) && EffectFactory.IsEffect(mesh) ? mesh : null;
            var puff = !string.IsNullOrEmpty(smoke.Mesh1) && EffectFactory.Load(smoke.Mesh1) is { } asset && EffectFactory.IsParticleTemplate(asset)
                ? smoke.Mesh1
                : null;
            data = new SmokeEmitterData(entity.Name, own, puff, smoke.SmokeFrequency, smoke.StartingTime + smoke.SmokingTime + smoke.EndingTime,
                smoke.NewSmokeDistance / 64f);
        }

        Smokes[name] = data;
        return data;
    }

    /// <summary>The parts of the explosion entity <paramref name="name"/>, sub-explosions flattened (empty without any).</summary>
    public static ExplosionPart[] Of(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return [];
        if (Parts.TryGetValue(name, out var known))
            return known;
        var parts = new List<ExplosionPart>();
        Collect(name, 0, parts, depth: 0);
        return Parts[name] = parts.ToArray();
    }

    private static void Collect(string name, int delay, List<ExplosionPart> parts, int depth)
    {
        if (depth > 4 || Rules.Find(name) is not { Model: InteractableEntity entity } found)
            return;
        switch (entity)
        {
            case MultiExplosion multi:
                Add(null, multi.SmokeId);
                foreach (var (sub, time) in (ReadOnlySpan<(string, int)>)
                         [(multi.SubObject1, multi.Time1), (multi.SubObject2, multi.Time2), (multi.SubObject3, multi.Time3), (multi.SubObject4, multi.Time4),
                          (multi.SubObject5, multi.Time5), (multi.SubObject6, multi.Time6), (multi.SubObject7, multi.Time7), (multi.SubObject8, multi.Time8)])
                {
                    if (!string.IsNullOrEmpty(sub))
                        Collect(sub, delay + Math.Max(time, 0), parts, depth + 1);
                }

                break;
            case EarthTool.PAR.Models.Smoke:
                if (Smoke(found.Name) is { } smoke)
                    parts.Add(new ExplosionPart(delay, smoke.Own, smoke));
                break;
            case FlyingWaste:
                break; // debris: not drawn (see above)
            default:
                Add(found.Mesh is { } mesh && EffectFactory.IsEffect(mesh) ? mesh : null, entity.SmokeId);
                break;
        }

        void Add(string? mesh, string? smokeId)
        {
            var smoke = Smoke(smokeId);
            if (mesh != null || smoke is { Limited: true, Puff: not null })
                parts.Add(new ExplosionPart(delay, mesh, smoke is { Limited: true } ? smoke : null));
        }
    }
}

/// <summary>What draws an explosion's parts (<see cref="ExplosionPlayer"/>).</summary>
public interface IExplosionHost
{
    /// <summary>Plays the effect mesh at <paramref name="at"/>; false if it is no effect.</summary>
    bool SpawnPart(string mesh, Vector3 at);

    /// <summary>Puffs <paramref name="smoke"/> at <paramref name="at"/> for its <see cref="SmokeEmitterData.EmitTicks"/>.</summary>
    void SpawnSmoke(SmokeEmitterData smoke, Vector3 at);
}

/// <summary>
/// Plays explosion entities with all their parts (<see cref="ExplosionParts"/>): the first ones at once, the later ones at
/// their simulation tick (so they wait while the game is paused and follow its speed).
/// </summary>
public sealed class ExplosionPlayer(IExplosionHost host)
{
    private readonly List<(int Tick, ExplosionPart Part, Vector3 At)> _pending = [];

    /// <summary>
    /// Plays <paramref name="explosion"/> at <paramref name="at"/> at simulation tick <paramref name="tick"/>. False when it
    /// has no effect mesh (the caller may draw a stand-in); its smoke is played either way.
    /// </summary>
    public bool Play(string? explosion, Vector3 at, int tick)
    {
        var shown = false;
        foreach (var part in ExplosionParts.Of(explosion))
        {
            if (part.DelayTicks <= 0)
                shown |= Spawn(part, at);
            else
            {
                _pending.Add((tick + part.DelayTicks, part, at));
                shown |= part.Mesh != null;
            }
        }

        return shown;
    }

    /// <summary>Plays the parts due by simulation tick <paramref name="tick"/> (call every frame).</summary>
    public void Advance(int tick)
    {
        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            var (due, part, at) = _pending[i];
            if (due > tick)
                continue;
            _pending.RemoveAt(i);
            Spawn(part, at);
        }
    }

    /// <summary>Forgets the parts still waiting (a new world).</summary>
    public void Clear() => _pending.Clear();

    private bool Spawn(ExplosionPart part, Vector3 at)
    {
        var shown = part.Mesh != null && host.SpawnPart(part.Mesh, at);
        if (part.Smoke is { Puff: not null } smoke)
            host.SpawnSmoke(smoke, at);
        return shown;
    }
}
