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
/// the weather system's (EnvironmentController.SimWeather). Fog of war: strikes and impacts show where the player sees.
/// </summary>
public partial class SuperWeaponPresenter : Node3D, IExplosionHost
{
    private readonly Dictionary<int, MissileVisual> _missiles = [];
    private readonly HashSet<int> _alive = [];
    private SimulationView _view = null!;

    /// <summary>Plays sounds (off for the menu's background battle).</summary>
    public bool Sounds { get; set; } = true;

    /// <summary>The local player (own missiles show in flight even under the fog).</summary>
    public int LocalPlayer { get; set; }

    private static Formats.Par.ParDatabase Rules => Core.GameAssets.Rules;

    public void Attach(SimulationView view)
    {
        _view = view;
        view.TickEvents += OnTickEvents;
    }

    public override void _ExitTree()
    {
        if (_view != null)
            _view.TickEvents -= OnTickEvents;
    }

    public override void _Process(double delta)
    {
        if (_view?.World is not { } world)
            return;
        _alive.Clear();
        foreach (var missile in world.SuperMissiles)
        {
            _alive.Add(missile.Id);
            if (!_missiles.TryGetValue(missile.Id, out var visual))
                _missiles[missile.Id] = visual = CreateMissile(missile);
            var t = Mathf.Clamp(missile.Elapsed - 1 + _view.Alpha, 0f, missile.Duration);
            var at = PointAt(missile, t);
            var ahead = PointAt(missile, Mathf.Min(t + 0.5f, missile.Duration + 0.5f));
            visual.Node.GlobalPosition = at;
            if (ahead.DistanceSquaredTo(at) > 1e-6f)
                visual.Node.LookAt(ahead, Mathf.Abs((ahead - at).Normalized().Dot(Vector3.Up)) > 0.98f ? Vector3.Forward : Vector3.Up);
            // Hidden at the top of its climb (the original's ballistic wait): not drawn.
            var shown = !missile.IsHidden && (missile.Owner == LocalPlayer || _view.Reveals(missile.Position, SimWorld.SurfaceLayer));
            visual.Node.Visible = shown;
            LeaveTrail(visual, at, shown);
        }

        _explosions?.Advance(world.Tick);

        if (_missiles.Count == _alive.Count)
            return;
        foreach (var id in _missiles.Keys.Where(id => !_alive.Contains(id)).ToList())
        {
            _missiles[id].Node.QueueFree();
            _missiles.Remove(id);
        }
    }

    /// <summary>
    /// The smoke trail: a puff of the Smoke entity's first mesh every <see cref="SmokeEmitterData.Spacing"/> cells of flight
    /// (<c>NewSmokeDistance</c> / 64, as the rockets' in CombatPresenter.Trails: half a cell for <c>SMOKE_HR</c> and the first
    /// three meteors, a cell for the big ones), laid along the way since the last one. None while the missile is hidden (it
    /// starts again where it shows).
    /// </summary>
    private void LeaveTrail(MissileVisual visual, Vector3 at, bool shown)
    {
        if (visual.Trail is not { Puff: { } puff, Spacing: > 0f } trail)
            return;
        if (!shown || !visual.Trailing)
        {
            visual.LastPuff = at;
            visual.Trailing = shown;
            return;
        }

        var left = visual.LastPuff.DistanceTo(at);
        for (var i = 0; left >= trail.Spacing; i++)
        {
            if (i == 4)
            {
                visual.LastPuff = at; // a jump (a frame hitch): no line of puffs across it
                break;
            }

            visual.LastPuff = visual.LastPuff.MoveToward(at, trail.Spacing);
            left -= trail.Spacing;
            EffectFactory.Spawn(this, puff, visual.LastPuff, new EffectOptions { Lights = false, Sparks = false });
        }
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
        return new MissileVisual(holder) { Trail = ExplosionParts.Smoke((entity?.Model as Missile)?.SmokeId) };
    }

    private static Color GlowOf(string missile) =>
        missile.StartsWith("MIS_PCP", StringComparison.OrdinalIgnoreCase) ? new Color(0.45f, 0.9f, 1f) : new Color(1f, 0.6f, 0.25f);

    private void OnTickEvents(IReadOnlyList<SimEvent> events)
    {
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
        if (!_view.Reveals(launched.From, SimWorld.SurfaceLayer) && building.Owner != LocalPlayer)
            return;
        var rules = Rules.Find(building.TypeId.Split('#')[0].Trim())?.Model as Building;
        if (!SpawnEffect(EffectMesh(rules?.ShootExplosionId), at))
        {
            // A silo has no muzzle effect of its own: the launch flash and a cloud of the missile's smoke round the silo.
            Flash.Spawn(this, at, new Color(1f, 0.75f, 0.4f), size: 1.6f, life: 0.6f, light: 12f);
            // The puff mesh: the Smoke entity's own mesh is SMOKE_NULL, an invisible dot.
            var smoke = ExplosionParts.Smoke((Rules.Find(launched.MissileType)?.Model as Missile)?.SmokeId)?.Puff;
            for (var i = 0; smoke != null && i < 8; i++)
            {
                var angle = i * Mathf.Tau / 8;
                SpawnEffect(smoke, at + new Vector3(Mathf.Cos(angle) * 0.9f, 0.2f * (i % 3), Mathf.Sin(angle) * 0.9f));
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
        if (!Explosions.Play((Rules.Find(impact.MissileType)?.Model as Missile)?.ExplosionId, at, impact.Tick))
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

    /// <summary>An explosion's smoke where it went off: puffs for its time, then the emitter frees itself.</summary>
    public void SpawnSmoke(SmokeEmitterData smoke, Vector3 at)
    {
        if (smoke is not { Puff: { } puff, Limited: true } ||
            EffectFactory.Create(puff, new EffectOptions { Emitter = true, EmitterRate = smoke.StandingRate, Lights = false, Sparks = false }) is not { } emitter)
            return;
        emitter.AutoFree = true;
        emitter.EmitTime = smoke.EmitTicks / EffectTiming.TicksPerSecond;
        AddChild(emitter);
        emitter.GlobalPosition = at;
    }

    private sealed class MissileVisual(Node3D node)
    {
        public Node3D Node { get; } = node;
        /// <summary>The missile's Smoke entity (its trail), or null.</summary>
        public SmokeEmitterData? Trail { get; init; }
        /// <summary>Where the last puff was left.</summary>
        public Vector3 LastPuff { get; set; }
        /// <summary>Shown and leaving its trail since the last frame.</summary>
        public bool Trailing { get; set; }
    }
}
