using Earth2150.Effects;
using EarthTool.PAR.Models;
using Godot;

namespace Earth2150.World;

/// <summary>
/// The rockets' exhaust and smoke trails, as in the original: a missile's <c>SmokeId</c> names a Smoke entity
/// (earth2150.par) whose own mesh burns at the rocket's tail (the additive flicker <c>SMOKE_SRF</c>, <c>SMOKE_MRF</c>,
/// the LC's <c>SMOKE_AR</c>) and which leaves puffs behind that live <c>SmokeTime</c> ticks (<c>SMOKE_SR</c>:
/// <c>SMOKE_SR1</c>, 16 ticks, growing from 0.06 to 0.16 and fading; <c>SMOKE_MR</c> 18 ticks; <c>SMOKE_AR</c> 8).
/// Rockets (<c>MIS_SR*</c>, <c>MIS_MR*</c>, <c>MIS_LCHC</c>) have one in the port; bullets, shells, plasma and ion have
/// none (<c>MIS_RANTI</c> has the <c>SMOKE_SR</c> entity too, but the port draws no shot of it: it intercepts at once,
/// as a beam). The super weapons' missiles and meteors draw theirs in <see cref="SuperWeaponPresenter"/>.
/// <para>
/// Spacing: the original's trail is a row of separate puffs about a quarter cell apart (a screenshot of a medium-zoom
/// fight: rocket NEMSR 0.25 cell long, puffs 0.22 wide, 0.25-0.3 apart). That is the Smoke entity's
/// <c>NewSmokeDistance</c> (16 for <c>SMOKE_SR</c>, 18 <c>SMOKE_MR</c>) read as 1/64 cell of flight; the port spaces the
/// puffs so, at most one a tick (<c>SmokeFrequency</c> 1). The unit is taken from the picture, not read from the
/// executable; one puff every tick would be 0.16 cell apart at the rockets' speed (40/256 cell a tick) and run together.
/// That <c>NewSmokeDistance</c> is a distance of flight, <c>SmokeFrequency</c> a gap in ticks and <c>SmokeTime</c> a puff's
/// lifetime in ticks are the meanings EarthTool's PAR models give the fields, from their names and values, not read from
/// the executable [M] (docs/formats/PAR.md).
/// </para>
/// <para>
/// The puffs come from a GPU emitter (<see cref="EffectOptions.Emitter"/>, <see cref="EffectParameters"/>) that follows the
/// rocket's tail and leaves its particles where they were spawned; when the shot is gone it stops spawning and the last
/// puffs fade out. The impacts' explosions (<see cref="ExplosionPlayer"/>) take their smoke from the same pool.
/// Simplification: the Smoke entity lists three puff meshes (the same size, alpha and lifetime), the port draws all with the
/// first; how the original picks among them was not read.
/// </para>
/// <para>
/// A trail follows the game speed like its rocket (a pause freezes the puffs with it; the speed is read from the clock's
/// view, the leader of a linked one such as the home base), and its emitter's visibility box
/// is widened by the length of the trail (the missile's speed times the puffs' lifetime): the puffs lie that far behind
/// the emitter, which moves, so the standing box would cut a rocket's trail once the rocket is out of sight.
/// A puff's lifetime and rise are those of the Smoke entity that is drawn (<see cref="SmokeEmitterData.ParticleTicks"/>),
/// not the ones the effect factory finds by the puff mesh, which are the first listing entity's. A Smoke record's rise has a
/// floor of 0.12 cells a second (EffectFactory.Build.cs, EmitterSettings), so a puff with <c>SmokeUpSpeed</c> 0 still drifts
/// up slowly.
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
    /// puffs a second at game speed 1 (see the spacing above), the missile's speed in cells a second at game speed 1 (the
    /// trail's length is that times the puffs' lifetime), the puffs' lifetime in seconds and rise in cells a second (the
    /// drawn Smoke entity's own) and the trails' pool key; nulls without a Smoke entity.
    /// </summary>
    private readonly record struct MissileSmoke(string? Flame, string? Puff, float Rate, float Speed, float Lifetime, float Rise, string? TrailKey);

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
            var speed = Math.Min(Math.Max(missile.Speed, 0) / 256f, EffectParameters.MaxTrailCellsPerTick) * EffectTiming.TicksPerSecond;
            if (smoke.Puff is { } puff)
            {
                // At most one a tick (SmokeFrequency 1); a puff every NewSmokeDistance/64 cell of flight, the missile flying
                // Speed/256 cell a tick.
                var perTick = 1f / Math.Max(smoke.FrequencyTicks, 1);
                if (smoke.Spacing > 0 && missile.Speed > 0)
                    perTick = Math.Min(perTick, missile.Speed / 256f / smoke.Spacing);
                rate = perTick * EffectTiming.TicksPerSecond;
                // The speed is in the key: it sets the emitter's visibility box (BuildEmitter). So are the lifetime and the rise,
                // which two Smoke entities may differ in with the same puff mesh. Round-trip format ("R"): a rounded key would
                // let two emitters with different parameters (modded PAR) share one. Built once, then cached with the smoke.
                key = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"{puff}@{rate:R}@{speed:R}@{smoke.ParticleTicks}@{smoke.RiseUnitsPerSecond:R}");
            }

            cached = new MissileSmoke(smoke.Own, smoke.Puff, rate, speed, smoke.ParticleSeconds, smoke.RiseUnitsPerSecond, key);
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
    /// A puff emitter of <paramref name="puff"/> at <paramref name="rate"/> a second whose puffs live <paramref name="lifetime"/>
    /// seconds and rise <paramref name="rise"/> cells a second (the drawn Smoke entity's), not yet playing: pooled under
    /// <paramref name="key"/> (it comes back by itself once its puffs have faded), or freed when done. An emitter that
    /// moves at <paramref name="speed"/> cells a second (a trail) gets a visibility box that covers the puffs it leaves behind.
    /// </summary>
    private EffectInstance? BuildEmitter(string puff, float rate, float lifetime, float rise, string key, float speed = 0f)
    {
        var emitter = EffectFactory.Create(puff,
            new EffectOptions { Emitter = true, EmitterRate = rate, EmitterLifetime = lifetime, EmitterRise = rise, AutoPlay = false, Lights = false, Sparks = false });
        if (emitter == null)
            return null;
        emitter.ExtendVisibility(speed * emitter.Duration); // Duration is the puffs' lifetime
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
    private EffectInstance? RentEmitter(string puff, float rate, float lifetime, float rise, string key, Vector3 at, float speed = 0f)
    {
        if (!EffectPool.Enabled || !_trails.TryTake(key, out var emitter))
            emitter = BuildEmitter(puff, rate, lifetime, rise, key, speed);
        if (emitter == null)
            return null;
        // The puffs' lifetime and rate are in ticks: they follow the game speed, as the beams do (SpawnBeams).
        emitter.Rearm(null, (float)Math.Max(ClockScale, MinEffectSpeed), Vector3.Zero, loop: false);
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
            RentEmitter(puff, smoke.Rate, smoke.Lifetime, smoke.Rise, key, visual.Node.GlobalTransform * visual.Tail, smoke.Speed) is not { } trail)
            return;
        // A trail runs at the game's speed, a pause included (UpdateTrail), but never at 0: see EndTrail.
        trail.SetSpeed((float)Math.Max(ClockScale, MinEffectSpeed));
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

        // The pauses only set the clock view's time scale to 0 (the scene tree runs on): the puffs freeze with the rocket.
        // So do the waits of a world that does not step while the speed is above 0 (a network game's wait for the peers, the
        // end of a replay): puffs only while the clock's world advanced this frame (NoteClock), or they would pile up where the
        // rocket stands. Not a test of the tail's own movement: at a low speed and a high frame rate it moves less than any limit.
        var scale = (float)ClockScale;
        trail.GlobalPosition = visual.Node.GlobalTransform * visual.Tail;
        trail.SetSpeed(scale);
        trail.Emitting = _clockAdvanced && !Holding && shown && scale > 0f; // not while a save fast-forwards (ticks jump)
    }

    /// <summary>The shot is gone: its trail stops spawning, its puffs fade where they are.</summary>
    private void EndTrail(ProjectileVisual visual)
    {
        if (visual.Trail is { } trail && IsInstanceValid(trail) && trail.InUse && trail.Lease == visual.TrailLease)
        {
            // The last puffs fade by the emitter's own time, which a speed of 0 (a pause) would never advance.
            trail.SetSpeed((float)Math.Max(ClockScale, MinEffectSpeed));
            trail.Stop();
        }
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
        if (RentEmitter(puff, smoke.StandingRate, smoke.ParticleSeconds, smoke.RiseUnitsPerSecond, key, at) is { } emitter)
            emitter.EmitTime = smoke.EmitTicks / EffectTiming.TicksPerSecond;
        AddTiming(started);
    }

    /// <summary>An explosion part's effect mesh here (<see cref="IExplosionHost"/>).</summary>
    public bool SpawnPart(string mesh, Vector3 at) => SpawnMesh(mesh, at) != null;

    /// <summary>Whether the hit's layer is still the one shown (<see cref="IExplosionHost"/>).</summary>
    public bool Shows(int layer) => LayerView.Shows(layer);

    /// <summary>While a level loads: free trails of <paramref name="smoke"/> up to the reserve (see <see cref="WarmUp"/>).</summary>
    private void ReserveTrails(MissileSmoke smoke)
    {
        if (smoke is { Puff: { } puff, TrailKey: { } key })
            ReserveEmitters(puff, smoke.Rate, smoke.Lifetime, smoke.Rise, key, TrailReserve, smoke.Speed);
    }

    /// <summary>While a level loads: free standing emitters of an explosion's smoke (see <see cref="WarmUp"/>).</summary>
    private void ReserveSmoke(SmokeEmitterData? smoke)
    {
        if (smoke is { Puff: { } puff, StandingKey: { } key, Limited: true })
            ReserveEmitters(puff, smoke.StandingRate, smoke.ParticleSeconds, smoke.RiseUnitsPerSecond, key, SmokeReserve);
    }

    private void ReserveEmitters(string puff, float rate, float lifetime, float rise, string key, int count, float speed = 0f)
    {
        for (var i = _trails.IdleOf(key); i < count; i++)
        {
            if (BuildEmitter(puff, rate, lifetime, rise, key, speed) is not { } emitter)
                return;
            ReturnEmitter(emitter, key);
        }
    }
}
