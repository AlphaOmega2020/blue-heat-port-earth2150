using Earth2150.Effects;
using EarthTool.PAR.Models;
using EarthTool.PAR.Models.Abstracts;
using Godot;

namespace Earth2150.World;

/// <summary>
/// A Smoke entity of earth2150.par as the presenters draw it: <see cref="Own"/> is its own mesh (null for
/// <c>SMOKE_NULL</c>, the original's "no mesh", a 0.02-cell dot), <see cref="Puff"/> the first of its three puff meshes
/// (a particle template), <see cref="FrequencyTicks"/> how often a standing one puffs, <see cref="EmitTicks"/> how long it
/// puffs (<c>StartingTime + SmokingTime + EndingTime</c>, at most <see cref="EffectParameters.MaxLifetimeTicks"/>; 10000 and more: as long as its owner lives),
/// <see cref="Spacing"/> the cells of flight between two puffs of a moving one (<c>NewSmokeDistance</c> / 64, see
/// CombatPresenter.Trails), <see cref="ParticleTicks"/> how long a puff lives (<c>SmokeTime1</c>, the first mesh's, 2 to
/// <see cref="EffectParameters.MaxLifetimeTicks"/>) and <see cref="RiseUnitsPerSecond"/> how fast it rises
/// (<c>SmokeUpSpeed</c>, at most <see cref="EffectParameters.MaxUpSpeed"/>). Those two are this entity's own: the effect
/// factory's lookup by puff mesh finds the first entity that lists the mesh, which may be another one (<c>SMOKE_METEOR5</c>
/// lists the mesh of <c>SMOKE_METEOR4</c>, which has another <c>SmokeTime</c>). The fields' meanings are those of EarthTool's
/// PAR models, taken from their names and values, not read from the executable [M].
/// </summary>
public sealed record SmokeEmitterData(string Name, string? Own, string? Puff, int FrequencyTicks, int EmitTicks, float Spacing,
    int ParticleTicks, float RiseUnitsPerSecond)
{
    /// <summary>How long a puff lives in seconds at game speed 1.</summary>
    public float ParticleSeconds => ParticleTicks / EffectTiming.TicksPerSecond;

    /// <summary>The puffs a second of a standing emitter at game speed 1 (one every <see cref="FrequencyTicks"/> ticks).</summary>
    public float StandingRate => EffectTiming.TicksPerSecond / Math.Max(FrequencyTicks, 1);

    /// <summary>Puffs for a limited time (an explosion's smoke), not for as long as an owner lives (a trail, a fire).</summary>
    public bool Limited => EmitTicks is > 0 and < UnlimitedTicks;

    /// <summary>
    /// An emit time of this many ticks and more means "as long as the owner lives": the port's reading of the 10000 that
    /// the trails and fires carry in <c>SmokingTime</c>, applied to the three times together [M].
    /// </summary>
    public const int UnlimitedTicks = 10000;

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
/// the sphere and the first shockwave at once, the mushroom after 20 ticks, the second shockwave after 25; the combat
/// presenter draws a weapon's hit with its base ammunition's explosion, as the hit event does not name the researched
/// ammunition, so a researched <c>MIS_BOMB4</c> shows <c>MIS_BOMB1</c>'s and the artillery's <c>MIS_HR4</c> shell
/// <c>MIS_HR1</c>'s; the silo's ballistic <c>MIS_HR4</c> is drawn right). That
/// <c>Time</c><i>n</i> are delays in ticks, that a smoke puffs every <c>SmokeFrequency</c> ticks for its three times together
/// and that its puffs live <c>SmokeTime</c> ticks are the meanings EarthTool's PAR models give the fields, taken from the
/// names and the values, not read from the executable [M] (docs/formats/PAR.md). Not drawn:
/// the sub-objects' <c>Angle</c>/<c>Dist4X</c> offsets (all 0 for the weapons' explosions; the units' and buildings' losses
/// use them for their debris) and the <c>FlyingWaste</c> debris itself. Limits against runaway data: at most 32 parts
/// per explosion, 1000 ticks of delay and five levels of nested sub-explosions (the explosion itself and four below it).
/// </summary>
public static class ExplosionParts
{
    /// <summary>The original's "no mesh" Smoke mesh: an invisible dot.</summary>
    public const string NoMesh = "SMOKE_NULL";

    /// <summary>Most parts of one explosion (the original's have a handful), so that a runaway entry cannot flood the game.</summary>
    private const int MaxParts = 32;

    /// <summary>Longest delay of a part in ticks (the original's data: 60), so that no sum of delays can overflow.</summary>
    private const int MaxTicks = 1000;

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
            // Summed in long and clamped (a malformed entry must not wrap round into a small valid time); negative parts count 0.
            var emitTicks = (int)Math.Clamp((long)Math.Max(smoke.StartingTime, 0) + Math.Max(smoke.SmokingTime, 0) + Math.Max(smoke.EndingTime, 0),
                0L, int.MaxValue);
            // A limited time is bounded by the longest particle life, so a malformed entry cannot keep a standing smoke puffing
            // for minutes a hit; 10000 and more keep their "as long as the owner lives" meaning (Limited is unchanged by the cap).
            if (emitTicks < SmokeEmitterData.UnlimitedTicks)
                emitTicks = Math.Min(emitTicks, EffectParameters.MaxLifetimeTicks);
            data = new SmokeEmitterData(entity.Name, own, puff, smoke.SmokeFrequency, emitTicks, smoke.NewSmokeDistance / 64f,
                Math.Clamp(smoke.SmokeTime1, 2, EffectParameters.MaxLifetimeTicks), EffectParameters.UpSpeedToUnitsPerSecond(smoke.SmokeUpSpeed));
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
        var path = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Collect(name, 0, parts, path, depth: 0))
            GD.PushWarning($"Explosion {name} has more than {MaxParts} parts: the rest is not drawn.");
        return Parts[name] = parts.ToArray();
    }

    /// <summary>
    /// Adds the parts of <paramref name="name"/> at <paramref name="delay"/> ticks; <paramref name="path"/> holds the
    /// explosions being flattened, so a sub-object that names one of them (a cycle in the data) is skipped. True when the
    /// <see cref="MaxParts"/> cap cut the list.
    /// </summary>
    private static bool Collect(string name, int delay, List<ExplosionPart> parts, HashSet<string> path, int depth)
    {
        if (depth > 4)
            return false;
        var rule = Rules.Find(name);
        if (rule is null)
        {
            // Not a PAR entity: the name may be an effect mesh itself (an earlier lookup allowed it).
            if (!EffectFactory.IsEffect(name))
                return false;
            if (parts.Count >= MaxParts)
                return true;
            parts.Add(new ExplosionPart(delay, name, null));
            return false;
        }

        if (rule is not { Model: InteractableEntity entity } found || !path.Add(name))
            return false;
        var cut = false;
        switch (entity)
        {
            case MultiExplosion multi:
                Add(found.Mesh is { } ownMesh && EffectFactory.IsEffect(ownMesh) ? ownMesh : null, multi.SmokeId);
                foreach (var (sub, time) in (ReadOnlySpan<(string, int)>)
                         [(multi.SubObject1, multi.Time1), (multi.SubObject2, multi.Time2), (multi.SubObject3, multi.Time3), (multi.SubObject4, multi.Time4),
                          (multi.SubObject5, multi.Time5), (multi.SubObject6, multi.Time6), (multi.SubObject7, multi.Time7), (multi.SubObject8, multi.Time8)])
                {
                    if (cut)
                        break; // the cap is reached: no point in walking the rest
                    if (!string.IsNullOrEmpty(sub))
                        cut |= Collect(sub, Math.Min(delay + Math.Clamp(time, 0, MaxTicks), MaxTicks), parts, path, depth + 1);
                }

                break;
            case EarthTool.PAR.Models.Smoke:
                if (Smoke(found.Name) is { } smoke && (smoke.Own != null || smoke is { Limited: true, Puff: not null }))
                    AddPart(new ExplosionPart(delay, smoke.Own, smoke.Limited ? smoke : null));
                break;
            case FlyingWaste:
                break; // debris: not drawn (see above)
            default:
                Add(found.Mesh is { } mesh && EffectFactory.IsEffect(mesh) ? mesh : null, entity.SmokeId);
                break;
        }

        path.Remove(name);
        return cut;

        void Add(string? mesh, string? smokeId)
        {
            var smoke = Smoke(smokeId);
            if (mesh != null || smoke is { Limited: true, Puff: not null })
                AddPart(new ExplosionPart(delay, mesh, smoke is { Limited: true } ? smoke : null));
        }

        void AddPart(ExplosionPart part)
        {
            if (parts.Count < MaxParts)
                parts.Add(part);
            else
                cut = true;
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

    /// <summary>
    /// Whether <paramref name="layer"/> is the one the player looks at: a delayed part is asked again when it is due, as the
    /// player may have switched layers since the hit. Not the fog of war: the callers checked that at the hit.
    /// </summary>
    bool Shows(int layer);
}

/// <summary>
/// Plays explosion entities with all their parts (<see cref="ExplosionParts"/>): the first ones at once, the later ones at
/// their simulation tick (so they wait while the game is paused and follow its speed). A hit the player saw (the callers
/// check the fog of war before <see cref="Play"/>) plays out even if its sight is lost meanwhile (a nuke that kills the only
/// unit seeing it keeps its mushroom); a later part is dropped only if the host no longer shows the hit's layer when it is
/// due (<see cref="IExplosionHost.Shows"/>): the player switched to another layer. A presenter that was not running
/// (the home base's while a mission is shown, a load that fast-forwards a save) must not fire a pile of old parts, an atomic
/// mushroom minutes late, when it runs again: <see cref="Advance"/> drops a part that is overdue by more than the ticks its
/// caller's clock can step in one frame (SimulationView.MaxStepsPerFrame, which follows the time scale), which a running
/// presenter never is.
/// </summary>
public sealed class ExplosionPlayer(IExplosionHost host)
{
    // Room for 128 waiting parts. In the original's rules only the atomic hit (EXP_AT_SM1) has delayed parts, two per hit, so
    // queueing a hit allocates nothing in the tick handler unless more than 128 parts wait at once (a modded explosion can
    // queue up to 32); the list then grows (doubling) and keeps its size. MaxParts bounds one explosion, not the queue.
    private readonly List<(int Tick, ExplosionPart Part, Vector3 At, int Layer)> _pending = new(128);

    /// <summary>
    /// Plays <paramref name="explosion"/> at <paramref name="at"/> at simulation tick <paramref name="tick"/>, the world's
    /// current tick as <see cref="Advance"/> sees it (not the event's, which is the tick before the step). The hit is on
    /// <paramref name="layer"/>: the later parts ask the host (<see cref="IExplosionHost.Shows"/>) about it when due. The
    /// caller has checked that the player sees the hit. False when it has no effect mesh (the caller may draw a
    /// stand-in); its smoke is played either way.
    /// </summary>
    public bool Play(string? explosion, Vector3 at, int layer, int tick)
    {
        var shown = false;
        foreach (var part in ExplosionParts.Of(explosion))
        {
            if (part.DelayTicks <= 0)
                shown |= Spawn(part, at);
            else
            {
                _pending.Add((tick + part.DelayTicks, part, at, layer));
                shown |= part.Mesh != null;
            }
        }

        return shown;
    }

    /// <summary>
    /// Plays the parts due by simulation tick <paramref name="tick"/> (call every frame), in the order they were added. A due
    /// part overdue by more than <paramref name="maxLate"/> ticks is dropped unplayed: the presenter was not running. Pass the
    /// most ticks the clock view steps in one frame (SimulationView.MaxStepsPerFrame, of the leader of a linked world), which
    /// bounds how late a running presenter finds a part. A due part whose layer the host no longer shows is dropped too.
    /// </summary>
    public void Advance(int tick, int maxLate)
    {
        var count = _pending.Count;
        var kept = 0; // the waiting ones are compacted in place, no allocation
        for (var i = 0; i < count; i++)
        {
            var entry = _pending[i];
            if (entry.Tick > tick)
            {
                _pending[kept++] = entry;
                continue;
            }

            if (tick - entry.Tick <= maxLate && host.Shows(entry.Layer))
                Spawn(entry.Part, entry.At);
        }

        if (kept < count)
            _pending.RemoveRange(kept, count - kept);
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
