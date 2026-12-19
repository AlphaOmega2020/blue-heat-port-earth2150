using Earth2150.Effects;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using EarthTool.PAR.Models;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Presents the mass-destruction line and the weather's strikes from the simulation (SimWorld.SuperWeapons,
/// SimWorld.Weather) with the original's assets: the ballistic missile's model (NEMHR4) on its arc with its smoke trail
/// (SMOKE_HR), the plasma blast (NEMPLB) after the cannon's muzzle effect (SHT_PL_BIG), meteors (NEMMETEOR*) with their
/// trails (SMOKE_METEOR*), the impacts' explosions (EXP_AT_SM1, EXP_PL_BIG1, EXP_FIRE_BIG1, lightning EXP_EL1) and their
/// sounds; SDI lasers and anti-rocket launchers firing at a missile draw a beam to it. Lightning bolts themselves are
/// the weather system's (EnvironmentController.SimWeather). Fog of war: strikes and impacts show where the player sees; the
/// missiles and launches of the player watched (<see cref="FogOfWar.Watched"/>: the local player, in a replay the one chosen)
/// show under the fog too. A replay's whole map has no fog, so everybody's show there.
/// </summary>
public partial class SuperWeaponPresenter : Node3D, IExplosionHost
{
    private readonly Dictionary<int, MissileVisual> _missiles = [];
    private readonly HashSet<int> _alive = [];
    private readonly List<int> _gone = [];
    /// <summary>The trail emitters of missiles that are gone and still fade (see <see cref="EndTrail"/>).</summary>
    private readonly List<EffectInstance> _ended = [];
    private SimulationView _view = null!;

    /// <summary>The slowest game speed an effect is run at (as CombatPresenter's): a paused clock must not stretch it endlessly.</summary>
    private const float MinEffectSpeed = 0.05f;

    /// <summary>Plays sounds (off for the menu's background battle).</summary>
    public bool Sounds { get; set; } = true;

    /// <summary>Launches of silos and cannons shown since the start (for QaDriver's checks).</summary>
    internal int LaunchesShown { get; private set; }

    /// <summary>Whether a missile is shown now, and whether its smoke trail is (for QaDriver's checks).</summary>
    internal (bool Missile, bool Smoke) ShownAs(int missileId) =>
        _missiles.TryGetValue(missileId, out var visual) ? (visual.Node.Visible, visual.Trail is { Visible: true }) : (false, false);

    /// <summary>Whether something of <paramref name="owner"/>'s at a place on the surface is shown: the watched player's own, or in sight.</summary>
    private bool IsShownOf(int owner, FixVec2 at) => owner == _view.Fog?.Watched || _view.Reveals(at, SimWorld.SurfaceLayer);

    private static Formats.Par.ParDatabase Rules => Core.GameAssets.Rules;

    public void Attach(SimulationView view)
    {
        _view = view;
        view.TickEvents += OnTickEvents;
        Explosions.Clear(); // parts waiting for another world's ticks; also builds the player here, not at the first hit
    }

    /// <summary>
    /// Whether the world is shown and running live: not hidden (a campaign home base while the mission is shown) and not
    /// fast-forwarding a save (the view's own or its leader's).
    /// </summary>
    private bool Live => _view.Presenting && !_view.Hold && _view.Leader?.Hold != true;

    public override void _ExitTree()
    {
        if (_view != null)
            _view.TickEvents -= OnTickEvents;
    }

    // Whether the clock's view advanced since the previous frame: its world stepped (tick) or its interpolation moved (alpha).
    private bool _clockAdvanced;
    private int _clockTick = -1;
    private float _clockAlpha = -1f;

    /// <summary>Whose view the previous frame showed (null: everybody's, a replay's whole map).</summary>
    private int? _shownFor;

    private void NoteClock()
    {
        var clock = _view.Leader ?? _view;
        var tick = clock.World?.Tick ?? -1;
        _clockAdvanced = tick != _clockTick || clock.Alpha != _clockAlpha;
        _clockTick = tick;
        _clockAlpha = clock.Alpha;
    }

    public override void _Process(double delta)
    {
        if (_view?.World is not { } world)
            return;
        NoteClock();
        _alive.Clear();
        var live = Live;
        var drawn = 0; // the missiles in flight that have a visual
        var watched = _view.Fog?.Watched;
        var switched = watched != _shownFor; // a replay shows another player's view
        _shownFor = watched;
        foreach (var missile in world.SuperMissiles)
        {
            _alive.Add(missile.Id);
            if (!_missiles.TryGetValue(missile.Id, out var visual))
            {
                // Not built while the world is not Live (a save's fast-forward, the hidden mission world): a meteor shower would
                // build and free dozens of invisible models and trail emitters. It gets its visual on its first Live frame and
                // starts mid-flight there, its trail from there.
                if (!live)
                    continue;
                _missiles[missile.Id] = visual = CreateMissile(missile);
            }

            drawn++;
            var t = Mathf.Clamp(missile.Elapsed - 1 + _view.Alpha, 0f, missile.Duration);
            var at = PointAt(missile, t);
            var ahead = PointAt(missile, Mathf.Min(t + 0.5f, missile.Duration + 0.5f));
            visual.Node.GlobalPosition = at;
            if (ahead.DistanceSquaredTo(at) > 1e-6f)
                visual.Node.LookAt(ahead, Mathf.Abs((ahead - at).Normalized().Dot(Vector3.Up)) > 0.98f ? Vector3.Forward : Vector3.Up);
            // Hidden at the top of its climb (the original's ballistic wait): not drawn.
            var shown = !missile.IsHidden && IsShownOf(missile.Owner, missile.Position);
            visual.Node.Visible = shown;
            // A missile that flies out of sight leaves its last puffs to fade. A change of the player watched takes every puff laid
            // so far away (they would give the missile's path away, and in a paused replay they would not fade): a trail that stays
            // shown puffs anew from here, the trails of missiles already gone go in DropEndedTrails.
            if (visual.Trail is { } smoke)
            {
                if (switched)
                    smoke.ClearParticles();
                if (shown || switched)
                    smoke.Visible = shown;
            }

            UpdateTrail(visual, at, shown);
        }

        // While not Live (a save fast-forwards, or the hidden mission world, whose presenter keeps processing; SimulationView
        // does not skip this presenter's tick handler then, see OnTickEvents) the queued parts are dropped, the ones not yet
        // due too, so none plays late after a switch back or after the loading screen. The hidden home base is not processed
        // at all: ExplosionPlayer drops its overdue parts when it runs again.
        if (live)
            _explosions?.Advance(world.Tick, (_view.Leader ?? _view).MaxStepsPerFrame);
        else
            _explosions?.Clear();

        // Every visual belongs to a missile in flight: nothing to remove (a missile without a visual yet is in _alive only).
        if (_missiles.Count != drawn)
            RemoveGone();
        if (switched)
            DropEndedTrails();
    }

    /// <summary>Frees the visuals of the missiles that are gone (the ones in <see cref="_missiles"/> but not in <see cref="_alive"/>).</summary>
    private void RemoveGone()
    {
        // Collected into a reused list (no allocation per frame), then removed.
        _gone.Clear();
        foreach (var id in _missiles.Keys)
        {
            if (!_alive.Contains(id))
                _gone.Add(id);
        }

        foreach (var id in _gone)
        {
            var gone = _missiles[id];
            gone.Node.QueueFree();
            EndTrail(gone);
            _missiles.Remove(id);
        }
    }

    /// <summary>
    /// The smoke trail's emitter of a missile whose Smoke entity is <paramref name="smoke"/>: one GPU puff emitter for the
    /// missile's whole flight, as the rockets' in CombatPresenter.Trails, built once here and moved with the missile
    /// (<see cref="UpdateTrail"/>), not an effect per puff. It puffs once per <see cref="SmokeEmitterData.Spacing"/> cells of
    /// flight (<c>NewSmokeDistance</c> / 64 [M]: half a cell for <c>SMOKE_HR</c> and the first three meteors, a cell for the
    /// big ones) at the missile's speed (the ballistic path's, 1/256 cell a tick of the rules' <c>Speed</c>; a meteor's own
    /// <c>Speed</c> / 64, the simulation's fallback 2 without one), at most one puff a tick. The port does not apply
    /// <c>SmokeFrequency</c> to these moving trails (100 for these Smoke entities: read as ticks, one puff every 5 s); which
    /// field the original uses for them was not read [M]. The spacing is the target: a missile that flies more than
    /// <see cref="SmokeEmitterData.Spacing"/> a tick (one puff a tick at most) leaves its puffs one tick's flight apart
    /// instead. A missile that flies slower than its top speed (the silo missile's first 30 ticks) puffs closer together. The
    /// puffs live and rise as this entity says (a Smoke record's rise has a floor of 0.12 cells a second, see
    /// CombatPresenter.Trails). Null without a puff mesh or
    /// spacing, or when the puff mesh is no particle template.
    /// </summary>
    private EffectInstance? BuildTrail(SuperMissile missile, SmokeEmitterData? smoke)
    {
        if (smoke is not { Puff: { } puff, Spacing: > 0f })
            return null;
        var perTick = CellsPerTick(missile);
        var rate = Math.Min(perTick / smoke.Spacing, 1f) * EffectTiming.TicksPerSecond;
        var trail = EffectFactory.Create(puff, new EffectOptions
        {
            Emitter = true, EmitterRate = rate, EmitterLifetime = smoke.ParticleSeconds, EmitterRise = smoke.RiseUnitsPerSecond,
            Lights = false, Sparks = false,
        });
        if (trail == null)
            return null;
        if (!trail.IsEmitter)
        {
            // Not a particle template (a modded Smoke entity): a plain effect would play once and never free itself here.
            trail.Free();
            return null;
        }

        // The puffs stay where they were left (the emitter's particles are in world space), up to speed × lifetime behind it.
        trail.ExtendVisibility(perTick * EffectTiming.TicksPerSecond * trail.Duration);
        trail.Visible = false; // until the missile is shown (_Process)
        AddChild(trail);
        return trail;
    }

    /// <summary>
    /// A missile's top speed in cells a tick: the ballistic path's, else a meteor's own (the simulation's fallback 2 without
    /// one); bounded by <see cref="EffectParameters.MaxTrailCellsPerTick"/> against malformed rules.
    /// </summary>
    private static float CellsPerTick(SuperMissile missile)
    {
        var perTick = missile.Path is { } path ? path.Speed.ToFloat() : missile.Stats.Speed > Fix.Zero ? missile.Stats.Speed.ToFloat() : 2f;
        return Math.Clamp(perTick, 0f, EffectParameters.MaxTrailCellsPerTick);
    }

    /// <summary>
    /// Keeps a missile's trail emitter on the missile, puffing only while the missile is shown (it starts again where it
    /// shows, after its hidden wait) and the world is <see cref="Live"/>, at the game speed of the clock's view (the
    /// leader's of a linked one such as the home base): a pause freezes the puffs with the missile.
    /// </summary>
    private void UpdateTrail(MissileVisual visual, Vector3 at, bool shown)
    {
        if (visual.Trail is not { } trail)
            return;
        var clock = _view.Leader ?? _view;
        var scale = (float)clock.TimeScale;
        // A jump longer than the missile can fly in a frame (a home base processed again after a while): no puffs this frame,
        // so none is laid along the jump.
        var reach = visual.TrailStep * clock.MaxStepsPerFrame + 1f;
        var jumped = trail.GlobalPosition.DistanceSquaredTo(at) > reach * reach;
        // Puffs only while the clock's world advanced this frame (its tick or its interpolation changed, whatever the frame
        // rate): a world that does not step while the speed is above 0 (a network game's wait for the peers, the end of a
        // replay) must not puff in one place.
        trail.GlobalPosition = at;
        trail.SetSpeed(scale);
        trail.Emitting = _clockAdvanced && shown && Live && scale > 0f && !jumped;
    }

    /// <summary>The missile is gone: its trail stops puffing, its last puffs fade where they are, then it frees itself.</summary>
    private void EndTrail(MissileVisual visual)
    {
        if (visual.Trail is not { } trail)
            return;
        visual.Trail = null;
        if (!IsInstanceValid(trail))
            return;
        // The last puffs fade by the emitter's own time, which a speed of 0 (a pause) would never advance.
        trail.SetSpeed(Math.Max((float)(_view.Leader ?? _view).TimeScale, MinEffectSpeed));
        trail.AutoFree = true;
        trail.Stop();
        // Kept until it frees itself (a few seconds): a change of the player watched takes it away. The ones that have freed themselves
        // are forgotten here, so the list stays as long as the trails that fade.
        for (var i = _ended.Count - 1; i >= 0; i--)
        {
            if (!IsInstanceValid(_ended[i]))
                _ended.RemoveAt(i);
        }

        _ended.Add(trail);
    }

    /// <summary>
    /// A change of the player watched takes the fading trails of the missiles already gone with it: their puffs were laid in the
    /// previous view and would stay on the ground (twenty times longer in a pause, see <see cref="EndTrail"/>).
    /// </summary>
    private void DropEndedTrails()
    {
        foreach (var trail in _ended)
        {
            if (IsInstanceValid(trail))
                trail.QueueFree();
        }

        _ended.Clear();
    }

    /// <summary>Where a missile is at a fractional tick of its flight (Godot space; heights are cells).</summary>
    private static Vector3 PointAt(SuperMissile missile, float tick)
    {
        if (missile.Path is { } path)
        {
            // The ballistic flight (BallisticPath): between the simulation's ticks.
            var whole = Mathf.FloorToInt(tick);
            var (a, ha) = path.At(whole);
            var (b, hb) = path.At(whole + 1);
            var w = tick - whole;
            return new Vector3(Mathf.Lerp(a.X.ToFloat(), b.X.ToFloat(), w), Mathf.Lerp(ha.ToFloat(), hb.ToFloat(), w), Mathf.Lerp(a.Y.ToFloat(), b.Y.ToFloat(), w));
        }

        var d = Mathf.Max(missile.Duration, 1);
        var f = Mathf.Clamp(tick / d, 0f, 1f);
        float fx = missile.From.X.ToFloat(), fy = missile.From.Y.ToFloat(), tx = missile.To.X.ToFloat(), ty = missile.To.Y.ToFloat();
        var height = Mathf.Lerp(missile.FromHeight.ToFloat(), missile.ToHeight.ToFloat(), f) + missile.Apex.ToFloat() * 4f * f * (1f - f);
        return new Vector3(Mathf.Lerp(fx, tx, f), height, Mathf.Lerp(fy, ty, f));
    }

    private MissileVisual CreateMissile(SuperMissile missile)
    {
        var holder = new Node3D { Name = $"Super{missile.Id}" };
        AddChild(holder);
        var entity = Rules.Find(missile.Stats.Id);
        var mesh = entity?.Mesh;
        Node3D? body = null;
        if (!string.IsNullOrEmpty(mesh))
        {
            if (Core.GameAssets.InstantiateMesh($"meshes\\{mesh}.msh") is { } model)
            {
                // Models face +X; the holder looks along -Z.
                model.RotationDegrees = new Vector3(0, 90, 0);
                body = model;
            }
            else
            {
                body = EffectFactory.Create(mesh, new EffectOptions { Loop = true, Lights = true, Sparks = false });
            }
        }

        body ??= new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.25f, Height = 0.5f },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = Flash.Emissive(new Color(1f, 0.6f, 0.3f), additive: true),
        };
        holder.AddChild(body);
        // A glow so the missile reads from far out (the original's are small models).
        holder.AddChild(new OmniLight3D { LightColor = GlowOf(missile.Stats.Id), LightEnergy = 2.5f, OmniRange = 4f, ShadowEnabled = false });
        return new MissileVisual(holder)
        {
            Trail = BuildTrail(missile, ExplosionParts.Smoke((entity?.Model as Missile)?.SmokeId)), TrailStep = CellsPerTick(missile),
        };
    }

    private static Color GlowOf(string missile) =>
        missile.StartsWith("MIS_PCP", StringComparison.OrdinalIgnoreCase) ? new Color(0.45f, 0.9f, 1f) : new Color(1f, 0.6f, 0.25f);

    private void OnTickEvents(IReadOnlyList<SimEvent> events)
    {
        // SimulationView.IsSimulationSide does not exclude this handler, so it also runs for a save's fast-forward and for a
        // world that is not shown; everything it does is presentation (effects, sounds, queued explosion parts), for nobody.
        if (!Live)
            return;
        foreach (var e in events)
        {
            switch (e)
            {
                case SuperWeaponLaunched launched:
                    OnLaunched(launched);
                    break;
                case SuperMissileImpact impact:
                    OnImpact(impact);
                    break;
                case MissileIntercepted intercepted:
                    OnIntercepted(intercepted);
                    break;
                case LightningStruck strike when _view.Reveals(strike.At, SimWorld.SurfaceLayer):
                {
                    var at = new Vector3(strike.At.X.ToFloat(), strike.Height.ToFloat() + 0.1f, strike.At.Y.ToFloat());
                    SpawnEffect(Explosion(strike.MissileType), at);
                    Flash.Spawn(this, at + Vector3.Up * 0.5f, new Color(0.7f, 0.85f, 1f), size: 2f, life: 0.35f, light: 10f);
                    break;
                }
            }
        }
    }

    private void OnLaunched(SuperWeaponLaunched launched)
    {
        var world = _view.World;
        var building = world.Find(launched.BuildingId);
        // Meteors start in the sky (no launch flash); their rush is heard where they start.
        if (building == null || launched.MissileType.StartsWith("WEATHER", StringComparison.OrdinalIgnoreCase))
        {
            if (_view.Reveals(launched.To, SimWorld.SurfaceLayer))
                PlaySound(SoundOf(launched.MissileType), _view.ToWorld(launched.To, 8f));
            return;
        }

        var at = _view.ToWorld(launched.From, 1.2f);
        if (!IsShownOf(building.Owner, launched.From))
            return;
        LaunchesShown++;
        var rules = Rules.Find(building.TypeId.Split('#')[0].Trim())?.Model as Building;
        if (!SpawnEffect(EffectMesh(rules?.ShootExplosionId), at))
        {
            // A silo has no muzzle effect of its own: the launch flash and a cloud of the missile's smoke round the silo.
            Flash.Spawn(this, at, new Color(1f, 0.75f, 0.4f), size: 1.6f, life: 0.6f, light: 12f);
            // The puff mesh: the Smoke entity's own mesh is SMOKE_NULL, an invisible dot. Each puff lives as that entity says.
            if (ExplosionParts.Smoke((Rules.Find(launched.MissileType)?.Model as Missile)?.SmokeId) is { Puff: { } puff } smoke)
            {
                for (var i = 0; i < 8; i++)
                {
                    var angle = i * Mathf.Tau / 8;
                    var cloud = at + new Vector3(Mathf.Cos(angle) * 0.9f, 0.2f * (i % 3), Mathf.Sin(angle) * 0.9f);
                    EffectFactory.Spawn(this, puff, cloud, new EffectOptions { Duration = smoke.ParticleSeconds });
                }
            }
        }

        PlaySound(rules?.SoundPackId, at);
        PlaySound(SoundOf(launched.MissileType), at);
    }

    private void OnImpact(SuperMissileImpact impact)
    {
        if (!_view.Reveals(impact.At, SimWorld.SurfaceLayer))
            return;
        var at = new Vector3(impact.At.X.ToFloat(), impact.Height.ToFloat() + 0.2f, impact.At.Y.ToFloat());
        var stats = _view.World.Units.Select(u => u.Stats.Structure?.Super?.Missile).FirstOrDefault(m => m?.Id == impact.MissileType);
        var radius = stats?.AreaRadius.ToFloat() ?? Rules.Find(impact.MissileType)?.Model switch { Missile m => m.HitRange, _ => 2 };
        var explosion = Explosion(impact.MissileType);
        // All its parts at their ticks (EXP_AT_SM1: sphere, shockwaves, mushroom) and its smoke (EXP_FIRE_BIG1: SMOKE_GROUND).
        if (!Explosions.Play((Rules.Find(impact.MissileType)?.Model as Missile)?.ExplosionId, at, SimWorld.SurfaceLayer, _view.World.Tick))
            Flash.Spawn(this, at, new Color(1f, 0.6f, 0.25f), size: radius * 1.5f, life: 1.2f, light: 14f);
        // The big ones: rings of the missile's explosions over the area and a short flash that lights the land around.
        if (radius >= 4f)
        {
            var plasma = impact.MissileType.StartsWith("MIS_PCP", StringComparison.OrdinalIgnoreCase);
            Flash.Spawn(this, at + Vector3.Up * 1.2f, plasma ? new Color(0.55f, 0.9f, 1f) : new Color(1f, 0.8f, 0.55f), size: radius * 0.9f, life: 0.7f,
                light: 40f);
            var ring = explosion ?? EffectMesh("EXP_FIRE_BIG1");
            foreach (var (share, count) in new[] { (0.3f, 4), (0.65f, (int)radius + 2) })
            {
                for (var i = 0; i < count; i++)
                {
                    var angle = (i + share) * Mathf.Tau / count;
                    var r = radius * share;
                    var p = new Vector3(at.X + Mathf.Cos(angle) * r, 0, at.Z + Mathf.Sin(angle) * r);
                    p.Y = _view.HeightSampler(p.X, p.Z) + 0.2f;
                    SpawnEffect(ring, p);
                }
            }
        }

        PlaySound(SoundOf(impact.MissileType, e2 => (e2 as Missile)?.ExplosionId), at);
    }

    private void OnIntercepted(MissileIntercepted intercepted)
    {
        var world = _view.World;
        var at = new Vector3(intercepted.At.X.ToFloat(), intercepted.Height.ToFloat(), intercepted.At.Y.ToFloat());
        if (!_view.Reveals(intercepted.At, SimWorld.SurfaceLayer))
            return;
        if (world.Find(intercepted.ShooterId) is { } shooter)
        {
            var weapon = shooter.Weapons.ElementAtOrDefault(intercepted.WeaponIndex)?.Stats;
            var from = _view.ToWorld(shooter.Position, (weapon?.MountHeight.ToFloat() ?? 0.8f) + 0.4f);
            var laser = (weapon?.AmmoType ?? 2) == 2;
            Beam.Spawn(this, from, at, laser ? new Color(1f, 0.25f, 0.2f) : new Color(1f, 0.8f, 0.4f));
            PlaySound(SoundOf(weapon?.Id), from);
        }

        if (!SpawnEffect(EffectMesh("EXP_FIRE_SM1"), at))
            Flash.Spawn(this, at, new Color(1f, 0.7f, 0.35f), size: 1.2f, life: 0.5f, light: 6f);
        Flash.Spawn(this, at, new Color(1f, 0.85f, 0.5f), size: 1.6f, life: 0.4f, light: 8f);
    }

    // ---------------------------------------------------------------- effects and sounds

    private static readonly Dictionary<string, string?> EffectMeshes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The effect mesh of an effect entity (its Mesh, or that of its first part), or null.</summary>
    private static string? EffectMesh(string? entityName)
    {
        if (string.IsNullOrEmpty(entityName))
            return null;
        if (EffectMeshes.TryGetValue(entityName, out var known))
            return known;
        string? mesh = null;
        var entity = Rules.Find(entityName);
        var candidates = new List<string?> { entity?.Mesh, entityName };
        candidates.AddRange(entity?.StringValues.Take(8) ?? []);
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrEmpty(candidate))
                continue;
            var name = Rules.Find(candidate)?.Mesh ?? candidate;
            if (EffectFactory.IsEffect(name))
            {
                mesh = name;
                break;
            }
        }

        EffectMeshes[entityName] = mesh;
        return mesh;
    }

    private static string? Explosion(string missile) => EffectMesh((Rules.Find(missile)?.Model as Missile)?.ExplosionId);

    private bool SpawnEffect(string? mesh, Vector3 at) => mesh != null && EffectFactory.Spawn(this, mesh, at) != null;

    private static string? SoundOf(string? entityName, Func<EarthTool.PAR.Models.Abstracts.InteractableEntity, string?>? via = null)
    {
        if (string.IsNullOrEmpty(entityName) || Rules.Find(entityName)?.Model is not EarthTool.PAR.Models.Abstracts.InteractableEntity e)
            return null;
        if (via == null)
            return string.IsNullOrEmpty(e.SoundPackId) ? null : e.SoundPackId;
        return via(e) is { Length: > 0 } other && Rules.Find(other)?.Model is EarthTool.PAR.Models.Abstracts.InteractableEntity referenced &&
               !string.IsNullOrEmpty(referenced.SoundPackId)
            ? referenced.SoundPackId
            : null;
    }

    private void PlaySound(string? pack, Vector3 at)
    {
        if (pack != null && Sounds)
            Audio.AudioService.Instance?.PlayAt(pack, at);
    }

    // ---------------------------------------------------------------- explosions (IExplosionHost)

    private ExplosionPlayer? _explosions;
    private ExplosionPlayer Explosions => _explosions ??= new ExplosionPlayer(this);

    public bool SpawnPart(string mesh, Vector3 at) => SpawnEffect(mesh, at);

    public bool Shows(int layer) => LayerView.Shows(layer);

    /// <summary>
    /// An explosion's smoke where it went off: puffs for its time, then the emitter frees itself. It runs at the game
    /// speed it started with (as CombatPresenter's, floored so a pause does not make it last forever); its puffs live and
    /// rise as the drawn Smoke entity says.
    /// </summary>
    public void SpawnSmoke(SmokeEmitterData smoke, Vector3 at)
    {
        var speed = (float)Math.Max((_view.Leader ?? _view).TimeScale, MinEffectSpeed);
        if (smoke is not { Puff: { } puff, Limited: true } ||
            EffectFactory.Create(puff, new EffectOptions
            {
                Emitter = true, EmitterRate = smoke.StandingRate, EmitterLifetime = smoke.ParticleSeconds, EmitterRise = smoke.RiseUnitsPerSecond,
                Lights = false, Sparks = false, SpeedScale = speed,
            }) is not { } emitter)
            return;
        emitter.AutoFree = true;
        emitter.EmitTime = smoke.EmitTicks / EffectTiming.TicksPerSecond;
        AddChild(emitter);
        emitter.GlobalPosition = at;
    }

    private sealed class MissileVisual(Node3D node)
    {
        public Node3D Node { get; } = node;
        /// <summary>The missile's smoke trail emitter (a child of the presenter, not of <see cref="Node"/>), or null; null once ended.</summary>
        public EffectInstance? Trail { get; set; }
        /// <summary>The missile's top speed in cells a tick (a move longer than a frame can fly is a jump, see UpdateTrail).</summary>
        public float TrailStep { get; init; }
    }
}
