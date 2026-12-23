using Earth2150.Effects;
using Earth2150.Simulation;
using EarthTool.PAR.Models;
using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Presents combat from simulation events: projectiles follow the simulated shots (interpolated per frame), instant-hit
/// weapons draw their beam from the muzzle to the target, and shots, impacts and destroyed units spawn the original
/// effects (BarrelExplosionId, the missile's beam, ExplosionId, KillExplosionId) or stand-in flashes. Rockets burn their
/// exhaust and leave their smoke trail (the missile's SmokeId): CombatPresenter.Trails.cs.
/// Where shots start and end: CombatPresenter.Shots.cs. Combat status (see CombatPresenter.Status.cs): shield hits flash
/// the original shield bubble, laser heat makes the target glow, disabled units crackle with the original "disable"
/// sparks, and heat kills explode brighter. The domes over UCS construction sites sound and show the effect at their edges:
/// CombatPresenter.Domes.cs.
/// </summary>
public partial class CombatPresenter : Node3D
{
    private readonly Dictionary<int, ProjectileVisual> _projectiles = new();
    // Reused per frame (no allocations while syncing projectiles).
    private readonly HashSet<int> _alive = [];
    private readonly List<int> _gone = [];
    private SimulationView _view = null!;
    private ExplosionPlayer? _explosions;

    // The impacts' explosions with all their parts and smoke (ExplosionParts).
    private ExplosionPlayer Explosions => _explosions ??= new ExplosionPlayer(this);

    // The game speed: a linked view (the campaign's home base) has no clock of its own, the clock sets its leader's.
    private double ClockScale => (_view?.Leader ?? _view)?.TimeScale ?? 1;

    // Whether the clock's view advanced since the previous frame: its world stepped (tick) or its interpolation moved (alpha).
    // Trails puff only then (UpdateTrail): a frame rate does not matter, a world that stands still (a pause, a network game
    // waiting for its peers) puffs nothing.
    private bool _clockAdvanced;
    private int _clockTick = -1;
    private float _clockAlpha = -1f;

    private void NoteClock()
    {
        var clock = _view.Leader ?? _view;
        var tick = clock.World?.Tick ?? -1;
        _clockAdvanced = tick != _clockTick || clock.Alpha != _clockAlpha;
        _clockTick = tick;
        _clockAlpha = clock.Alpha;
    }

    // A save fast-forwards (the view, or the leader of a linked one, is held): nothing is shown, no trails are built.
    private bool Holding => _view.Hold || _view.Leader?.Hold == true;

    // The slowest speed an effect gets while the game is paused: at 0 its time never runs, so a stopped trail would never finish.
    private const float MinEffectSpeed = 0.05f;

    /// <summary>Plays the weapons', impacts' and explosions' sounds (off for the main menu's background battle).</summary>
    public bool Sounds { get; set; } = true;

    public void Attach(SimulationView view)
    {
        _view = view;
        view.BeforeTick += StorePrevious;
        view.TickEvents += OnTickEvents;
        ResetStatus();
        Explosions.Clear(); // parts waiting for another world's ticks; also builds the player here, not at the first hit
        ClearDomeLoops();
    }

    public override void _Process(double delta)
    {
        ReleaseWarm();
        if (_view?.World == null)
            return;
        NoteClock();
        if (_domeLoops.Count > 0)
            UpdateDomeLoops();
        if (_status.Count > 0 || _viewsMade != _view.ViewsMade)
            UpdateStatus();
        if (_beams.Count > 0)
            UpdateBeams();
        _explosions?.Advance(_view.World.Tick, (_view.Leader ?? _view).MaxStepsPerFrame); // later than a frame steps: not running

        // Sync with the simulation's live projectiles and interpolate their flight.
        var alive = _alive;
        alive.Clear();
        foreach (var projectile in _view.World.Projectiles)
        {
            // Beams are drawn from their WeaponFired event (CombatPresenter.Shots); a burst shot's area wave is not a missile.
            if (projectile.Flight is ShotFlight.Beam or ShotFlight.Sonic || projectile.Phase == SimWorld.WavePhaseOfShots)
                continue;
            alive.Add(projectile.Id);
            if (!_projectiles.TryGetValue(projectile.Id, out var visual))
            {
                visual = CreateProjectile(projectile);
                _projectiles[projectile.Id] = visual;
            }

            visual.Current = ShotPoint(projectile, visual);
            var p = visual.Previous.Lerp(visual.Current, _view.Alpha);
            if (p.DistanceSquaredTo(visual.Node.GlobalPosition) > 1e-6f)
                visual.Node.LookAt(p + (p - visual.Node.GlobalPosition), Vector3.Up);
            visual.Node.GlobalPosition = p;
            // Fog of war, layer shown; a ballistic shell is not seen while it waits hidden at the top of its climb.
            var shown = _view.Reveals(projectile.Position, projectile.Layer) &&
                        !(projectile.Flight == ShotFlight.Ballistic && projectile.Path.IsHidden(projectile.Age));
            visual.Node.Visible = shown;
            if (visual.TrailPending && !Holding)
            {
                visual.TrailPending = false;
                StartTrail(visual); // created while a save fast-forwarded: its trail starts once the views are shown
            }

            UpdateTrail(visual, shown);
            if (visual.Bolt is { } bolt)
            {
                // A bolt reaches from the shot in flight back to the muzzle (both may move).
                visual.Muzzle = ShownMuzzle(visual.ShooterId, visual.WeaponIndex, visual.Barrel) ?? visual.Muzzle;
                bolt.GlobalPosition = p;
                bolt.Target = ShotGeometry.LocalTarget(GlobalBasis, p, visual.Muzzle);
                bolt.Visible = shown;
            }
        }

        if (_projectiles.Count == alive.Count)
            return; // every visual still has its projectile
        _gone.Clear();
        foreach (var id in _projectiles.Keys)
        {
            if (!alive.Contains(id))
                _gone.Add(id);
        }

        foreach (var id in _gone)
        {
            ReleaseVisual(_projectiles[id]);
            _projectiles.Remove(id);
        }
    }

    private void StorePrevious()
    {
        foreach (var visual in _projectiles.Values)
            visual.Previous = visual.Current;
    }

    private void OnTickEvents(IReadOnlyList<SimEvent> events)
    {
        ReleaseWarm(); // the reserve shown by the warm-up, before the first shots take from it
        PlayDomes();
        foreach (var e in events)
        {
            switch (e)
            {
                case WeaponFired fired:
                {
                    // Fog of war: shots are seen (and heard) when either end is in sight.
                    if (!_view.Reveals(fired.From, fired.Layer) && !_view.Reveals(fired.To, fired.Layer))
                        break;
                    var weapon = _view.World.Find(fired.UnitId)?.Weapons.ElementAtOrDefault(fired.WeaponIndex)?.Stats;
                    var weaponRules = weapon == null ? null : Rules.Find(weapon.Id)?.Model as Weapon;
                    var color = WeaponColor(weapon?.Id ?? "");

                    // Instant-hit weapons (lasers, sonic): the missile is a beam from the muzzle to the target's aim point
                    // (CombatPresenter.Shots); the others fly from the muzzle as projectiles.
                    // Bullets and shells hit at once (SimWorld.Projectiles): the muzzle flash and the hit show them.
                    if (weapon != null && (weapon.Flight is ShotFlight.Beam or ShotFlight.Sonic ||
                                           (weapon.Flight == ShotFlight.Legacy && weapon.ProjectileSpeed == Simulation.Math.Fix.Zero)))
                        SpawnBeams(fired, weapon, weaponRules, color);
                    else
                        StartProjectile(fired, weapon, weaponRules, color);

                    PlaySound(SoundOf(weapon?.Id), _view.ToWorld(fired.From, fired.Layer, 0.3f));
                    break;
                }

                case ProjectileImpact impact:
                {
                    if (!_view.Reveals(impact.At, impact.Layer))
                        break;
                    var at = ImpactPoint(impact);
                    var ammo = (Rules.Find(impact.WeaponId)?.Model as Weapon)?.AmmoId;
                    var explosion = (Rules.Find(ammo ?? "")?.Model as Missile)?.ExplosionId;
                    // All its parts at their ticks and its smoke (EXP_FIRE_BIG1: SMOKE_GROUND). The weapon's base ammunition: the event
                    // does not name the researched one, so the atomic EXP_AT_SM1 of a researched MIS_BOMB4 or MIS_HR4 never shows here.
                    if (!Explosions.Play(explosion, at, impact.Layer, _view.World.Tick))
                        SpawnFlash(at, new Color(1f, 0.65f, 0.3f), size: 0.35f, life: 0.25f, light: 2.5f);
                    PlaySound(SoundOf(ammo, e2 => (e2 as Missile)?.ExplosionId), at);
                    break;
                }

                case UnitDamaged damaged:
                    OnUnitDamaged(damaged);
                    break;

                case BeamEnded ended:
                    EndBeams(ended.ProjectileId);
                    break;

                case MineExploded mine:
                {
                    // A mine going off (SimWorld.Mines): the mine entity's KillExplosionId (EXP_FIRE_MED1).
                    var cell = Simulation.Math.FixVec2.CellCenter(mine.X, mine.Y);
                    if (!_view.Reveals(cell, mine.Layer))
                        break;
                    var at = _view.ToWorld(cell, mine.Layer, 0.2f);
                    PlaySound(SoundOf(mine.Type, e2 => e2.KillExplosionId), at);
                    if (!SpawnEffect((Rules.Find(mine.Type)?.Model as EarthTool.PAR.Models.Abstracts.InteractableEntity)?.KillExplosionId, at))
                        SpawnFlash(at, new Color(1f, 0.6f, 0.2f), size: 1.1f, life: 0.7f, light: 6f);
                    break;
                }

                case UnitDestroyed destroyed:
                {
                    var heatKill = OnStatusUnitDestroyed(destroyed.UnitId);
                    for (var w = 0; w < 4; w++)
                        _barrels.Remove(((long)destroyed.UnitId << 3) | (uint)w);
                    if (!_view.Reveals(destroyed.At, destroyed.Layer))
                        break;
                    var at = _view.ToWorld(destroyed.At, destroyed.Layer, 0.4f);
                    var type = destroyed.TypeId.Split('#')[0].Trim();
                    PlaySound(SoundOf(type, e2 => e2.KillExplosionId), at);
                    var kill = (Rules.Find(type)?.Model as EarthTool.PAR.Models.Abstracts.InteractableEntity)?.KillExplosionId;
                    if (!SpawnEffect(kill, at))
                    {
                        SpawnFlash(at, new Color(1f, 0.55f, 0.2f), size: 1.4f, life: 0.9f, light: 8f);
                        SpawnFlash(at + Vector3.Up * 0.4f, new Color(0.25f, 0.22f, 0.2f, 0.8f), size: 1.8f, life: 2.5f, light: 0f, additive: false);
                    }

                    if (heatKill)
                        HeatBlast(at, kill);
                    break;
                }
            }
        }
    }

    private static Formats.Par.ParDatabase Rules => Core.GameAssets.Rules;

    private static readonly Dictionary<string, string?> EffectMeshCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Spawns the original effect of an explosion/missile entity (its Mesh is a dynamic effect mesh). Multi-explosions
    /// without a mesh of their own fall back to their first sub-explosion. Returns false if there is no usable effect.
    /// </summary>
    private bool SpawnEffect(string? entityName, Vector3 at, float speedScale = 1f)
    {
        var mesh = EffectMeshOf(entityName);
        return mesh != null && SpawnMesh(mesh, at, speedScale) != null;
    }

    /// <summary>
    /// The original effects that shots of <paramref name="weaponIds"/> (muzzle flash, beam or projectile, impact) and the
    /// destruction of <paramref name="types"/> and the scaffolds they go up in spawn here. The first spawn of an effect builds its meshes, particles and
    /// shaders (up to 100 ms); the main menu's background battle spawns each one out of sight before it is needed.
    /// </summary>
    public static IReadOnlyList<string> EffectMeshes(IEnumerable<string> weaponIds, IEnumerable<string> types)
    {
        var meshes = new List<string>();
        void Add(string? entity)
        {
            if (EffectMeshOf(entity) is { } mesh && !meshes.Contains(mesh, StringComparer.OrdinalIgnoreCase))
                meshes.Add(mesh);
        }

        foreach (var id in weaponIds)
        {
            var weapon = Rules.Find(id)?.Model as Weapon;
            Add(weapon?.BarrelExplosionId);
            Add(weapon?.AmmoId);
            foreach (var part in ExplosionParts.Of((Rules.Find(weapon?.AmmoId ?? "")?.Model as Missile)?.ExplosionId))
            {
                if (part.Mesh != null && !meshes.Contains(part.Mesh, StringComparer.OrdinalIgnoreCase))
                    meshes.Add(part.Mesh);
            }
        }

        foreach (var type in types)
        {
            var entity = Rules.Find(type.Split('#')[0].Trim());
            Add((entity?.Model as EarthTool.PAR.Models.Abstracts.InteractableEntity)?.KillExplosionId);
            Add(Formats.Par.ParScaffold.ShowOf(Rules, entity)?.Effect);
        }

        return meshes;
    }

    /// <summary>Effect mesh of an explosion/missile entity (see <see cref="SpawnEffect"/>), or null.</summary>
    private static string? EffectMeshOf(string? entityName)
    {
        if (string.IsNullOrEmpty(entityName))
            return null;
        if (!EffectMeshCache.TryGetValue(entityName, out var mesh))
        {
            mesh = null;
            var entity = Rules.Find(entityName);
            var candidates = new List<string?> { entity?.Mesh };
            candidates.AddRange(entity?.StringValues.Take(8) ?? []); // multi-explosions list their parts by name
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

            EffectMeshCache[entityName] = mesh;
        }

        return mesh;
    }
    private static readonly Dictionary<string, string?> SoundCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Sound pack of an entity (weapon, explosion), or of the entity it references via <paramref name="via"/>.</summary>
    private static string? SoundOf(string? entityName, Func<EarthTool.PAR.Models.Abstracts.InteractableEntity, string?>? via = null)
    {
        if (string.IsNullOrEmpty(entityName))
            return null;
        var key = via == null ? entityName : entityName + "|via";
        if (SoundCache.TryGetValue(key, out var cached))
            return cached;

        string? pack = null;
        if (Core.GameAssets.Rules.Find(entityName)?.Model is EarthTool.PAR.Models.Abstracts.InteractableEntity e)
        {
            if (via == null)
                pack = e.SoundPackId;
            else if (via(e) is { Length: > 0 } other && Core.GameAssets.Rules.Find(other)?.Model is EarthTool.PAR.Models.Abstracts.InteractableEntity referenced)
                pack = referenced.SoundPackId;
        }

        pack = string.IsNullOrEmpty(pack) ? null : pack;
        SoundCache[key] = pack;
        return pack;
    }

    private void PlaySound(string? pack, Vector3 at)
    {
        if (pack != null && Sounds)
            Audio.AudioService.Instance?.PlayAt(pack, at);
    }

    /// <summary>
    /// A projectile's visual (<see cref="BuildVisual"/>, from the pool when it has one), at the muzzle its WeaponFired event
    /// gave (see CombatPresenter.Shots).
    /// </summary>
    private ProjectileVisual CreateProjectile(Projectile projectile)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var visual = RentVisual(projectile.Weapon.Id);

        // Where it was fired (a projectile is created after its first step); without its event (a loaded save), where it is.
        var known = _shots.Remove(projectile.Id, out var shot);
        var start = known ? shot.Muzzle : _view.ToWorld(projectile.Position, projectile.Layer, 0.3f);
        visual.Start2D = known ? shot.From : new Vector2(projectile.Position.X.ToFloat(), projectile.Position.Y.ToFloat());
        if (visual.Bolt is { } bolt)
        {
            bolt.GlobalPosition = start;
            bolt.Target = Vector3.Zero;
        }

        visual.Node.GlobalPosition = start;
        visual.Previous = visual.Current = visual.Muzzle = start;
        visual.ShooterId = projectile.ShooterId;
        visual.WeaponIndex = shot.WeaponIndex;
        visual.Barrel = shot.Barrel;
        // Rockets: the smoke trail, from the muzzle (CombatPresenter.Trails); not while a save fast-forwards (a load would build
        // hundreds of trails that nobody sees): a rocket still in flight when the load ends gets it in _Process.
        visual.TrailPending = true;
        if (!Holding)
        {
            visual.TrailPending = false;
            StartTrail(visual);
        }

        AddTiming(started);
        return visual;
    }

    /// <summary>Colour by weapon family from the original naming (L = laser, S/H S = sonic, C = cannon/chain, R = rockets, P = plasma).</summary>
    private static Color WeaponColor(string id)
    {
        var name = id.ToUpperInvariant();
        if (name.Contains("WSL") || name.Contains("WHL") || name.Contains("CSL") || name.Contains("CHL")) return new Color(1f, 0.25f, 0.2f);
        if (name.Contains("WSS") || name.Contains("WHS") || name.Contains("WAS")) return new Color(0.5f, 0.8f, 1f);
        if (name.Contains("WSI") || name.Contains("WHI") || name.Contains("PL")) return new Color(0.4f, 1f, 0.9f);
        if (name.Contains("R")) return new Color(1f, 0.8f, 0.4f);
        return new Color(1f, 0.9f, 0.6f);
    }

    /// <summary>A projectile's holder and body; pooled by <see cref="Key"/>, so the shot's fields change with every rent.</summary>
    private sealed class ProjectileVisual(Node3D node)
    {
        public Node3D Node { get; } = node;
        /// <summary>The pool key (<see cref="VisualOf"/>).</summary>
        public required string Key { get; init; }
        /// <summary>A beam effect drawn from the shot back to the muzzle (electro bolts), or null; it belongs to this visual.</summary>
        public EffectInstance? Bolt { get; init; }
        /// <summary>The missile's sprite effect as the body, or null.</summary>
        public EffectInstance? BodyEffect { get; init; }
        /// <summary>The glowing tracer as the body, or null (its material follows the weapon's colour).</summary>
        public MeshInstance3D? Tracer { get; init; }
        /// <summary>A rocket's exhaust at its tail (its Smoke entity's own mesh), or null; part of the visual.</summary>
        public EffectInstance? Flame { get; init; }
        /// <summary>The missile's exhaust and smoke trail (see CombatPresenter.Trails); default without.</summary>
        public MissileSmoke Smoke { get; init; }
        /// <summary>Where the exhaust burns and the trail leaves, in the holder's space (the model's back end).</summary>
        public Vector3 Tail { get; init; }
        /// <summary>The trail of the current shot (a presenter child that outlives it while its puffs fade), or null.</summary>
        public EffectInstance? Trail { get; set; }
        /// <summary>The trail's <see cref="IPooledNode.Lease"/> when this shot got it.</summary>
        public int TrailLease { get; set; }
        /// <summary>The shot was created while a save fast-forwarded, so its trail is still to start (<see cref="Holding"/>).</summary>
        public bool TrailPending { get; set; }
        /// <summary>Shown for a shot (or the warm-up); false once given back (<see cref="ReleaseVisual"/>).</summary>
        public bool InUse { get; set; } = true;
        public Vector3 Previous { get; set; }
        public Vector3 Current { get; set; }
        /// <summary>The muzzle it left (a bolt's far end follows the shooter's muzzle).</summary>
        public Vector3 Muzzle { get; set; }
        /// <summary>Where the simulated shot started on the ground (the shooter's position).</summary>
        public Vector2 Start2D { get; set; }
        public int ShooterId { get; set; }
        public int WeaponIndex { get; set; }
        public int Barrel { get; set; }
    }
}

/// <summary>
/// Short-lived glowing sphere (muzzle flash, impact, explosion, smoke) with an optional light pulse. The combat presenter
/// pools them (<see cref="Recycle"/>); other callers build one per <see cref="Spawn"/> and it frees itself.
/// </summary>
public partial class Flash : MeshInstance3D, IPooledNode
{
    private static SphereMesh? _sphere;
    private float _life, _age, _size, _lightEnergy;
    private OmniLight3D? _light;
    private StandardMaterial3D _material = null!;
    private Color _color;

    /// <summary>Counts the flash's returns to its pool.</summary>
    public int Lease { get; private set; }

    /// <summary>Rented from its pool (always true for a flash without a pool).</summary>
    public bool InUse { get; private set; } = true;

    /// <summary>Gives a pooled flash back to its pool when it has faded instead of freeing it.</summary>
    internal Action<Flash>? Recycle { get; set; }

    /// <summary>Blends additively (the pool key).</summary>
    public bool Additive { get; private set; }

    public static void Spawn(Node parent, Vector3 position, Color color, float size, float life, float light, bool additive = true)
    {
        var flash = Build(additive, withLight: false); // Play adds the light only if this flash is lit
        parent.AddChild(flash);
        flash.Play(position, color, size, life, light);
    }

    /// <summary>
    /// A flash not yet in the tree; <see cref="Play"/> shows it. A pooled flash gets its light here, hidden
    /// (<paramref name="withLight"/>), so that a lit use does not add one during a spawn.
    /// </summary>
    internal static Flash Build(bool additive, bool withLight = true)
    {
        var flash = new Flash
        {
            // One sphere for all flashes; each keeps its own material, whose colour fades.
            Mesh = _sphere ??= new SphereMesh { Radius = 0.5f, Height = 1f, RadialSegments = 12, Rings = 6 },
            CastShadow = ShadowCastingSetting.Off,
            Additive = additive,
        };
        flash._material = Emissive(Colors.White, additive);
        flash.MaterialOverride = flash._material;
        if (withLight)
            flash.AddLight();
        return flash;
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_light))]
    private void AddLight()
    {
        _light = new OmniLight3D { ShadowEnabled = false, Visible = false };
        AddChild(_light);
    }

    /// <summary>(Re)starts the flash at <paramref name="position"/> (it must be in the tree).</summary>
    internal void Play(Vector3 position, Color color, float size, float life, float light)
    {
        _life = life;
        _size = size;
        _color = color;
        _lightEnergy = light;
        _age = 0f;
        _material.AlbedoColor = color;
        GlobalPosition = position;
        Scale = Vector3.One * size * 0.3f;
        if (light > 0)
        {
            if (_light == null)
                AddLight();
            _light.LightColor = color;
            _light.LightEnergy = light;
            _light.OmniRange = size * 4 + 1.5f;
            _light.Visible = true;
        }
        else if (_light != null)
        {
            _light.Visible = false;
        }

        InUse = true;
        Visible = true;
        ProcessMode = ProcessModeEnum.Inherit;
    }

    /// <summary>Takes a pooled flash out of play: hidden and not processed.</summary>
    internal void Park()
    {
        InUse = false;
        Lease++;
        Visible = false;
        ProcessMode = ProcessModeEnum.Disabled;
    }

    public static StandardMaterial3D Emissive(Color color, bool additive) => new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        BlendMode = additive ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix,
        AlbedoColor = color,
        ProximityFadeEnabled = true,
        ProximityFadeDistance = 0.3f,
    };

    public override void _Process(double delta)
    {
        _age += (float)delta;
        var t = Mathf.Clamp(_age / _life, 0f, 1f);
        Scale = Vector3.One * _size * Mathf.Lerp(0.3f, 1f, Mathf.Sqrt(t));
        _material.AlbedoColor = new Color(_color.R, _color.G, _color.B, _color.A * (1 - t) * (1 - t));
        if (_light != null)
            _light.LightEnergy = _lightEnergy * (1 - t);
        if (_age < _life)
            return;
        if (Recycle != null)
            Recycle(this);
        else
            QueueFree();
    }
}

/// <summary>
/// Stand-in instant-hit beam (weapons without a beam effect, e.g. sonic) that fades out quickly. The combat presenter
/// pools them (<see cref="Recycle"/>); other callers build one per <see cref="Spawn"/> and it frees itself.
/// </summary>
public partial class Beam : MeshInstance3D, IPooledNode
{
    private static CylinderMesh? _cylinder;
    private float _age;
    private StandardMaterial3D _material = null!;
    private Color _color;

    /// <summary>Counts the beam's returns to its pool.</summary>
    public int Lease { get; private set; }

    /// <summary>Rented from its pool (always true for a beam without a pool).</summary>
    public bool InUse { get; private set; } = true;

    /// <summary>Gives a pooled beam back to its pool when it has faded instead of freeing it.</summary>
    internal Action<Beam>? Recycle { get; set; }

    public static Beam Spawn(Node parent, Vector3 from, Vector3 to, Color color)
    {
        var beam = Build();
        parent.AddChild(beam);
        beam.Play(from, to, color);
        return beam;
    }

    /// <summary>A beam not yet in the tree; <see cref="Play"/> shows it.</summary>
    internal static Beam Build()
    {
        var beam = new Beam
        {
            // A unit cylinder along +Y, stretched to the beam's length (SetEnds); one for all beams.
            Mesh = _cylinder ??= new CylinderMesh { TopRadius = 0.025f, BottomRadius = 0.025f, Height = 1f, RadialSegments = 6, Rings = 1 },
            CastShadow = ShadowCastingSetting.Off,
        };
        beam._material = Flash.Emissive(Colors.White, additive: true);
        beam.MaterialOverride = beam._material;
        return beam;
    }

    /// <summary>(Re)starts the beam from <paramref name="from"/> to <paramref name="to"/> (it must be in the tree).</summary>
    internal void Play(Vector3 from, Vector3 to, Color color)
    {
        _color = color;
        _age = 0f;
        _material.AlbedoColor = color;
        SetEnds(from, to);
        InUse = true;
        Visible = true;
        ProcessMode = ProcessModeEnum.Inherit;
    }

    /// <summary>Takes a pooled beam out of play: hidden and not processed.</summary>
    internal void Park()
    {
        InUse = false;
        Lease++;
        Visible = false;
        ProcessMode = ProcessModeEnum.Disabled;
    }

    /// <summary>Runs the beam from <paramref name="from"/> to <paramref name="to"/> (world space; both ends may move).</summary>
    public void SetEnds(Vector3 from, Vector3 to) => Stretch(this, from, to);

    /// <summary>Places a unit cylinder along +Y (<paramref name="node"/>) from <paramref name="from"/> to <paramref name="to"/> (world space).</summary>
    public static void Stretch(Node3D node, Vector3 from, Vector3 to)
    {
        var length = Mathf.Max(from.DistanceTo(to), 1e-3f);
        node.GlobalPosition = (from + to) / 2;
        // Cylinder axis is +Y: orient it along the beam and stretch it to the length.
        var axis = (to - from) / length;
        var side = axis.Cross(Vector3.Up).LengthSquared() < 1e-4f ? Vector3.Right : axis.Cross(Vector3.Up).Normalized();
        node.GlobalBasis = new Basis(side, axis * length, side.Cross(axis));
    }

    public override void _Process(double delta)
    {
        _age += (float)delta;
        var t = Mathf.Clamp(_age / 0.15f, 0f, 1f);
        _material.AlbedoColor = new Color(_color.R, _color.G, _color.B, 1 - t);
        if (t < 1)
            return;
        if (Recycle != null)
            Recycle(this);
        else
            QueueFree();
    }
}
