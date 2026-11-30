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
/// puffs fade out. Simplification: the original takes turns between the Smoke entity's three puff meshes, the port
/// draws all with the first (the three have the same size, alpha and lifetime).
/// </para>
/// </summary>
public partial class CombatPresenter
{
    // Trails linger for their puffs' lifetime after their rocket is gone, so a busy fight has more of them than rockets.
    private const int TrailReserve = 24;

    private static readonly Dictionary<string, MissileSmoke> SmokeCache = new(StringComparer.OrdinalIgnoreCase);

    // Free trails by MissileSmoke.TrailKey (the puff mesh and its rate, both built into the emitter).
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
        if (!string.IsNullOrEmpty(missile?.SmokeId) && Rules.Find(missile.SmokeId) is { Model: Smoke smoke } entity)
        {
            var flame = entity.Mesh is { } own && EffectFactory.IsEffect(own) ? own : null;
            string? puff = null, key = null;
            var rate = 0f;
            if (!string.IsNullOrEmpty(smoke.Mesh1) && EffectFactory.Load(smoke.Mesh1) is { } asset && EffectFactory.IsParticleTemplate(asset))
            {
                puff = smoke.Mesh1;
                // At most one a tick (SmokeFrequency 1); a puff every NewSmokeDistance/64 cell of flight, the missile flying
                // Speed/256 cell a tick.
                var perTick = 1f / Math.Max(smoke.SmokeFrequency, 1);
                if (smoke.NewSmokeDistance > 0 && missile.Speed > 0)
                    perTick = Math.Min(perTick, missile.Speed / (4f * smoke.NewSmokeDistance));
                rate = perTick * EffectTiming.TicksPerSecond;
                key = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{puff}@{rate:0.###}");
            }

            cached = new MissileSmoke(flame, puff, rate, key);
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

    /// <summary>A puff emitter for a trail, not yet playing: pooled (it comes back by itself once its puffs have faded), or freed when done.</summary>
    private EffectInstance? BuildTrail(MissileSmoke smoke)
    {
        if (smoke.Puff is not { } puff || smoke.TrailKey is not { } key)
            return null;
        var trail = EffectFactory.Create(puff,
            new EffectOptions { Emitter = true, EmitterRate = smoke.Rate, AutoPlay = false, Lights = false, Sparks = false });
        if (trail == null)
            return null;
        if (EffectPool.Enabled)
        {
            trail.Recycle = t => ReturnTrail(t, key); // built once per trail, not per shot
            _trails.NoteBuilt();
        }
        else
        {
            trail.AutoFree = true;
        }

        AddChild(trail);
        return trail;
    }

    /// <summary>Starts a trail of <paramref name="smoke"/> at <paramref name="at"/>: a free one, else a new one.</summary>
    private EffectInstance? RentTrail(MissileSmoke smoke, Vector3 at)
    {
        if (!EffectPool.Enabled || smoke.TrailKey == null || !_trails.TryTake(smoke.TrailKey, out var trail))
            trail = BuildTrail(smoke);
        if (trail == null)
            return null;
        // The puffs' lifetime and rate are in ticks: they follow the game speed, as the beams do (SpawnBeams).
        trail.Rearm(null, (float)Math.Max(_view?.TimeScale ?? 1, 0.05), Vector3.Zero, loop: false);
        trail.GlobalPosition = at;
        trail.Play();
        return trail;
    }

    private void ReturnTrail(EffectInstance trail, string key)
    {
        if (!trail.InUse)
            return;
        trail.Park();
        if (!_trails.Return(key, trail))
            trail.QueueFree();
    }

    /// <summary>Gives <paramref name="visual"/> the trail of its weapon's missile, starting at its tail.</summary>
    private void StartTrail(ProjectileVisual visual)
    {
        if (visual.Smoke.Puff == null || RentTrail(visual.Smoke, visual.Node.GlobalTransform * visual.Tail) is not { } trail)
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

    /// <summary>While a level loads: free trails of <paramref name="smoke"/> up to the reserve (see <see cref="WarmUp"/>).</summary>
    private void ReserveTrails(MissileSmoke smoke)
    {
        if (smoke.TrailKey is not { } key)
            return;
        for (var i = _trails.IdleOf(key); i < TrailReserve; i++)
        {
            if (BuildTrail(smoke) is not { } trail)
                return;
            ReturnTrail(trail, key);
        }
    }
}
