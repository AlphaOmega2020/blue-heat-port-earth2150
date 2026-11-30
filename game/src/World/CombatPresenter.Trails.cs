using Earth2150.Effects;
using EarthTool.PAR.Models;
using Godot;

namespace Earth2150.World;

/// <summary>
/// The rockets' exhaust and smoke trails, as in the original: a missile's <c>SmokeId</c> names a Smoke entity
/// (earth2150.par) whose own mesh burns at the rocket's tail (the additive flicker <c>SMOKE_SRF</c>, <c>SMOKE_MRF</c>,
/// the LC's <c>SMOKE_AR</c>) and which leaves puffs behind that live <c>SmokeTime</c> ticks (<c>SMOKE_SR</c>:
/// <c>SMOKE_SR1</c>, 16 ticks, growing from 0.06 to 0.16 and fading; <c>SMOKE_MR</c> 18 ticks; <c>SMOKE_AR</c> 8).
/// Rockets (<c>MIS_SR*</c>, <c>MIS_MR*</c>, <c>MIS_LCHC</c>) have one; bullets, shells, plasma and ion have none. The super
/// weapons' missiles and meteors draw theirs in <see cref="SuperWeaponPresenter"/>.
/// <para>
/// Spacing: the original's trail is a row of separate puffs about a quarter cell apart (a screenshot of a medium-zoom
/// fight: rocket NEMSR 0.25 cell long, puffs 0.22 wide, 0.25-0.3 apart). That is the Smoke entity's
/// <c>NewSmokeDistance</c> (16 for <c>SMOKE_SR</c>, 18 <c>SMOKE_MR</c>) read as 1/64 cell of flight; the port spaces the
/// puffs so, at most one a tick (<c>SmokeFrequency</c> 1). The unit is taken from the picture, not read from the
/// executable; one puff every tick would be 0.16 cell apart at the rockets' speed (40/256 cell a tick) and run together.
/// </para>
/// <para>
/// The puffs come from a GPU emitter (<see cref="EffectOptions.Emitter"/>, <see cref="EffectParameters"/>) that follows the
/// rocket's tail and leaves its particles where they were spawned; when the shot is gone it stops spawning and the last
/// puffs fade out. The impacts' explosions (<see cref="ExplosionPlayer"/>) take their smoke from the same pool. Simplification: the original takes turns between the Smoke entity's three puff meshes, the port
/// draws all with the first (the three have the same size, alpha and lifetime).
/// </para>
/// </summary>
public partial class CombatPresenter : IExplosionHost
{
    // Trails linger for their puffs' lifetime after their rocket is gone, so a busy fight has more of them than rockets.
    private const int TrailReserve = 24;
    // Explosions' smoke (SMOKE_GROUND): heavy hits only, under 2 s each.
    private const int SmokeReserve = 4;

    private static readonly Dictionary<string, MissileSmoke> SmokeCache = new(StringComparer.OrdinalIgnoreCase);

    // Free puff emitters, the rockets' trails by MissileSmoke.TrailKey and the explosions' smoke by
    // SmokeEmitterData.StandingKey (the puff mesh and its rate are built into an emitter).
    private readonly KeyedPool<string, EffectInstance> _trails = new(EffectPool.CapPerKey, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A missile's smoke: the exhaust (its Smoke entity's own effect mesh), the puff (the first particle template), the
    /// puffs a second at game speed 1 (see the spacing above), and the trails' pool key; nulls without a Smoke entity.
    /// </summary>
    private readonly record struct MissileSmoke(string? Flame, string? Puff, float Rate, string? TrailKey);

    /// <summary>The smoke of a missile's <c>SmokeId</c> (<see cref="MissileSmoke"/>), cached.</summary>
    private static MissileSmoke SmokeOf(string? missileId)
    {
        if (string.IsNullOrEmpty(missileId))
            return default;
        if (SmokeCache.TryGetValue(missileId, out var cached))
            return cached;

        cached = default;
        var missile = Rules.Find(missileId)?.Model as Missile;
        if (missile != null && ExplosionParts.Smoke(missile.SmokeId) is { } smoke)
        {
            string? key = null;
            var rate = 0f;
            if (smoke.Puff is { } puff)
            {
                // At most one a tick (SmokeFrequency 1); a puff every NewSmokeDistance/64 cell of flight, the missile flying
                // Speed/256 cell a tick.
                var perTick = 1f / Math.Max(smoke.FrequencyTicks, 1);
                if (smoke.Spacing > 0 && missile.Speed > 0)
                    perTick = Math.Min(perTick, missile.Speed / 256f / smoke.Spacing);
                rate = perTick * EffectTiming.TicksPerSecond;
                key = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{puff}@{rate:0.###}");
            }

            cached = new MissileSmoke(smoke.Own, smoke.Puff, rate, key);
        }

        SmokeCache[missileId] = cached;
        return cached;
    }

    /// <summary>
    /// Where the trail leaves a rocket in its holder's space: the back end of its model on its axis (the holder looks along
    /// -Z, so the back is the largest Z). Computed once per visual, before the holder enters the tree.
    /// </summary>
    private static Vector3 TailOf(Node3D body)
    {
        Aabb? box = null;
        Visit(body, body.Transform);
        return box is { } b ? new Vector3(b.GetCenter().X, b.GetCenter().Y, b.End.Z) : Vector3.Zero;

        void Visit(Node3D node, Transform3D toHolder)
        {
            if (node is MeshInstance3D { Mesh: not null } mesh)
            {
                var part = toHolder * mesh.GetAabb();
                box = box is { } known ? known.Merge(part) : part;
            }

            foreach (var child in node.GetChildren())
            {
                if (child is Node3D child3D)
                    Visit(child3D, toHolder * child3D.Transform);
            }
        }
    }

    /// <summary>
    /// A puff emitter of <paramref name="puff"/> at <paramref name="rate"/> a second, not yet playing: pooled under
    /// <paramref name="key"/> (it comes back by itself once its puffs have faded), or freed when done.
    /// </summary>
    private EffectInstance? BuildEmitter(string puff, float rate, string key)
    {
        var emitter = EffectFactory.Create(puff, new EffectOptions { Emitter = true, EmitterRate = rate, AutoPlay = false, Lights = false, Sparks = false });
        if (emitter == null)
            return null;
        if (EffectPool.Enabled)
        {
            emitter.Recycle = e => ReturnEmitter(e, key); // built once per emitter, not per use
            _trails.NoteBuilt();
        }
        else
        {
            emitter.AutoFree = true;
        }

        AddChild(emitter);
        return emitter;
    }

    /// <summary>Starts a puff emitter at <paramref name="at"/> (see <see cref="BuildEmitter"/>): a free one, else a new one.</summary>
    private EffectInstance? RentEmitter(string puff, float rate, string key, Vector3 at)
    {
        if (!EffectPool.Enabled || !_trails.TryTake(key, out var emitter))
            emitter = BuildEmitter(puff, rate, key);
        if (emitter == null)
            return null;
        // The puffs' lifetime and rate are in ticks: they follow the game speed, as the beams do (SpawnBeams).
        emitter.Rearm(null, (float)Math.Max(_view?.TimeScale ?? 1, 0.05), Vector3.Zero, loop: false);
        emitter.GlobalPosition = at;
        emitter.Play();
        return emitter;
    }

    private void ReturnEmitter(EffectInstance emitter, string key)
    {
        if (!emitter.InUse)
            return;
        emitter.Park();
        if (!_trails.Return(key, emitter))
            emitter.QueueFree();
    }

    /// <summary>Gives <paramref name="visual"/> the trail of its weapon's missile, starting at its tail.</summary>
    private void StartTrail(ProjectileVisual visual)
    {
        if (visual.Smoke is not { Puff: { } puff, TrailKey: { } key } smoke ||
            RentEmitter(puff, smoke.Rate, key, visual.Node.GlobalTransform * visual.Tail) is not { } trail)
            return;
        visual.Trail = trail;
        visual.TrailLease = trail.Lease;
    }

    /// <summary>Keeps a visual's trail on its rocket's tail, spawning puffs only while the rocket is shown.</summary>
    private void UpdateTrail(ProjectileVisual visual, bool shown)
    {
        if (visual.Trail is not { } trail)
            return;
        if (!IsInstanceValid(trail) || !trail.InUse || trail.Lease != visual.TrailLease)
        {
            visual.Trail = null;
            return;
        }

        trail.GlobalPosition = visual.Node.GlobalTransform * visual.Tail;
        trail.Emitting = shown;
    }

    /// <summary>The shot is gone: its trail stops spawning, its puffs fade where they are.</summary>
    private void EndTrail(ProjectileVisual visual)
    {
        if (visual.Trail is { } trail && IsInstanceValid(trail) && trail.InUse && trail.Lease == visual.TrailLease)
            trail.Stop();
        visual.Trail = null;
    }

    /// <summary>
    /// An explosion's smoke where it went off (<see cref="IExplosionHost"/>; <c>SMOKE_GROUND</c> after <c>EXP_FIRE_BIG1</c>):
    /// a puff every <c>SmokeFrequency</c> ticks for its <c>EmitTicks</c>, then the last puffs fade.
    /// </summary>
    public void SpawnSmoke(SmokeEmitterData smoke, Vector3 at)
    {
        if (smoke is not { Puff: { } puff, StandingKey: { } key, Limited: true })
            return;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        if (RentEmitter(puff, smoke.StandingRate, key, at) is { } emitter)
            emitter.EmitTime = smoke.EmitTicks / EffectTiming.TicksPerSecond;
        AddTiming(started);
    }

    /// <summary>An explosion part's effect mesh here (<see cref="IExplosionHost"/>).</summary>
    public bool SpawnPart(string mesh, Vector3 at) => SpawnMesh(mesh, at) != null;

    /// <summary>While a level loads: free trails of <paramref name="smoke"/> up to the reserve (see <see cref="WarmUp"/>).</summary>
    private void ReserveTrails(MissileSmoke smoke)
    {
        if (smoke is { Puff: { } puff, TrailKey: { } key })
            ReserveEmitters(puff, smoke.Rate, key, TrailReserve);
    }

    /// <summary>While a level loads: free standing emitters of an explosion's smoke (see <see cref="WarmUp"/>).</summary>
    private void ReserveSmoke(SmokeEmitterData? smoke)
    {
        if (smoke is { Puff: { } puff, StandingKey: { } key, Limited: true })
            ReserveEmitters(puff, smoke.StandingRate, key, SmokeReserve);
    }

    private void ReserveEmitters(string puff, float rate, string key, int count)
    {
        for (var i = _trails.IdleOf(key); i < count; i++)
        {
            if (BuildEmitter(puff, rate, key) is not { } emitter)
                return;
            ReturnEmitter(emitter, key);
        }
    }
}
