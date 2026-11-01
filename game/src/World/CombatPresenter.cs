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
/// effects (BarrelExplosionId, the missile's beam, ExplosionId, KillExplosionId) or stand-in flashes.
/// Where shots start and end: CombatPresenter.Shots.cs. Combat status (see CombatPresenter.Status.cs): shield hits flash
/// the original shield bubble, laser heat makes the target glow, disabled units crackle with the original "disable"
/// sparks, and heat kills explode brighter.
/// </summary>
public partial class CombatPresenter : Node3D
{
    private readonly Dictionary<int, ProjectileVisual> _projectiles = new();
    // Reused per frame (no allocations while syncing projectiles).
    private readonly HashSet<int> _alive = [];
    private readonly List<int> _gone = [];
    private SimulationView _view = null!;

    /// <summary>Plays the weapons', impacts' and explosions' sounds (off for the main menu's background battle).</summary>
    public bool Sounds { get; set; } = true;

    public void Attach(SimulationView view)
    {
        _view = view;
        view.BeforeTick += StorePrevious;
        view.TickEvents += OnTickEvents;
        ResetStatus();
    }

    public override void _Process(double delta)
    {
        if (_view?.World == null)
            return;
        if (_status.Count > 0)
            UpdateStatus();
        if (_beams.Count > 0)
            UpdateBeams();

        // Sync with the simulation's live projectiles and interpolate their flight.
        var alive = _alive;
        alive.Clear();
        foreach (var projectile in _view.World.Projectiles)
        {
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
            var shown = _view.Reveals(projectile.Position, projectile.Layer); // fog of war, layer shown
            visual.Node.Visible = shown;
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
            _projectiles[id].Node.QueueFree();
            if (_projectiles[id].Bolt is { } bolt && IsInstanceValid(bolt))
                bolt.QueueFree();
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
                    if (weapon != null && weapon.ProjectileSpeed == Simulation.Math.Fix.Zero)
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
                    if (!SpawnEffect(explosion, at))
                        Flash.Spawn(this, at, new Color(1f, 0.65f, 0.3f), size: 0.35f, life: 0.25f, light: 2.5f);
                    PlaySound(SoundOf(ammo, e2 => (e2 as Missile)?.ExplosionId), at);
                    break;
                }

                case UnitDamaged damaged:
                    OnUnitDamaged(damaged);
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
                        Flash.Spawn(this, at, new Color(1f, 0.6f, 0.2f), size: 1.1f, life: 0.7f, light: 6f);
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
                        Flash.Spawn(this, at, new Color(1f, 0.55f, 0.2f), size: 1.4f, life: 0.9f, light: 8f);
                        Flash.Spawn(this, at + Vector3.Up * 0.4f, new Color(0.25f, 0.22f, 0.2f, 0.8f), size: 1.8f, life: 2.5f, light: 0f, additive: false);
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
    private bool SpawnEffect(string? entityName, Vector3 at, EffectOptions? options = null)
    {
        var mesh = EffectMeshOf(entityName);
        return mesh != null && EffectFactory.Spawn(this, mesh, at, options) != null;
    }

    /// <summary>
    /// The original effects that shots of <paramref name="weaponIds"/> (muzzle flash, beam or projectile, impact) and the
    /// destruction of <paramref name="types"/> spawn here. The first spawn of an effect builds its meshes, particles and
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
            Add((Rules.Find(weapon?.AmmoId ?? "")?.Model as Missile)?.ExplosionId);
        }

        foreach (var type in types)
            Add((Rules.Find(type.Split('#')[0].Trim())?.Model as EarthTool.PAR.Models.Abstracts.InteractableEntity)?.KillExplosionId);
        return meshes;
    }

    /// <summary>
    /// While a level loads (a game, or the menu's background battle): spawns under <paramref name="parent"/> every effect
    /// the factions' weapons and losses can show (muzzle flashes, beams, impacts, explosions), the plain flash and beam,
    /// and one of each missile body, once, out of sight at <paramref name="hidden"/> (a point below the ground in the
    /// middle of the first view). The first frame builds their particles, meshes and materials and compiles their shaders,
    /// which would otherwise stall the first shots of each weapon (up to 55 ms in one tick) and the first rocket of each
    /// type in flight (up to 25 ms). Returns the number of effects.
    /// </summary>
    public static int WarmUp(Node parent, IReadOnlyCollection<Formats.Par.ParFaction> factions, Vector3 hidden)
    {
        var weapons = Rules.OfKind(Formats.Par.ParEntityKind.Weapon).Where(w => factions.Contains(w.Faction)).Select(w => w.Name).ToList();
        var types = Rules.Entities.Where(e => factions.Contains(e.Faction) && e.Category is Formats.Par.ParCategory.Unit or Formats.Par.ParCategory.Building)
            .Select(e => e.Name).ToList();
        var root = new Node3D { Name = "EffectWarmup" };
        parent.AddChild(root);
        root.GlobalPosition = hidden;
        Flash.Spawn(root, hidden, new Color(1f, 0.6f, 0.3f), size: 0.3f, life: 0.3f, light: 0f);
        Flash.Spawn(root, hidden, new Color(0.3f, 0.3f, 0.3f, 0.8f), size: 0.3f, life: 0.3f, light: 0f, additive: false);
        Beam.Spawn(root, hidden, hidden + Vector3.Right, new Color(1f, 0.3f, 0.2f));
        var count = 0;
        foreach (var mesh in EffectMeshes(weapons, types))
        {
            if (EffectFactory.Spawn(root, mesh, hidden) != null)
                count++;
        }

        // Missile bodies (rockets): the mesh read and its materials, as CreateProjectile builds them.
        var bodies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var weapon in weapons)
        {
            var ammo = (Rules.Find(weapon)?.Model as Weapon)?.AmmoId;
            if (string.IsNullOrEmpty(ammo) || Rules.Find(ammo)?.Mesh is not { Length: > 0 } mesh || !bodies.Add(mesh))
                continue;
            Node3D? body = Core.GameAssets.InstantiateMesh($"meshes\\{mesh}.msh");
            body ??= EffectFactory.Create(mesh, new EffectOptions { Loop = true, Lights = false, Sparks = false });
            if (body == null)
                continue;
            root.AddChild(body);
            body.Position = Vector3.Zero;
        }

        // Shown for a moment (shaders compile on the first frame), then gone; one-shot effects free themselves earlier.
        parent.GetTree().CreateTimer(1.0).Timeout += () =>
        {
            if (IsInstanceValid(root))
                root.QueueFree();
        };
        return count;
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
    /// Projectile body: the missile's original model (rockets; models face +X, the holder looks along -Z) or its
    /// sprite effect, else a glowing tracer. A missile whose effect is a beam (the LC electro cannons' lightning, the hero's
    /// laser) is drawn as a bolt from the shot in flight back to the muzzle instead of a beam of the effect's default
    /// length. It starts at the muzzle its WeaponFired event gave (see CombatPresenter.Shots).
    /// </summary>
    private ProjectileVisual CreateProjectile(Projectile projectile)
    {
        var holder = new Node3D();
        var missile = (Rules.Find(projectile.Weapon.Id)?.Model as Weapon)?.AmmoId;
        var mesh = string.IsNullOrEmpty(missile) ? null : Rules.Find(missile)?.Mesh;
        Node3D? body = null;
        EffectInstance? bolt = null;
        if (!string.IsNullOrEmpty(mesh))
        {
            if (Core.GameAssets.InstantiateMesh($"meshes\\{mesh}.msh") is { } model)
            {
                model.RotationDegrees = new Vector3(0, 90, 0);
                body = model;
            }
            else if (EffectFactory.Create(mesh, new EffectOptions { Loop = true, Lights = false, Sparks = false }) is { } effect)
            {
                if (DrawsBeam(effect))
                    bolt = effect;
                else
                    body = effect;
            }
        }

        // Where it was fired (a projectile is created after its first step); without its event (a loaded save), where it is.
        var known = _shots.Remove(projectile.Id, out var shot);
        var start = known ? shot.Muzzle : _view.ToWorld(projectile.Position, projectile.Layer, 0.3f);
        var start2D = known ? shot.From : new Vector2(projectile.Position.X.ToFloat(), projectile.Position.Y.ToFloat());
        if (bolt != null)
        {
            bolt.LoopDelay = 0f; // a steady bolt while the shot flies
            AddChild(bolt);
            bolt.GlobalPosition = start;
            bolt.Target = Vector3.Zero;
            body = new Node3D(); // the bolt is the shot; the holder only carries its position
        }

        body ??= new MeshInstance3D
        {
            Mesh = new CapsuleMesh { Radius = 0.03f, Height = 0.32f, RadialSegments = 6, Rings = 1 },
            RotationDegrees = new Vector3(90, 0, 0),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = Flash.Emissive(WeaponColor(projectile.Weapon.Id), additive: true),
        };
        holder.AddChild(body);
        AddChild(holder);
        holder.GlobalPosition = start;
        return new ProjectileVisual(holder)
        {
            Previous = start, Current = start, Muzzle = start, Bolt = bolt, ShooterId = projectile.ShooterId, WeaponIndex = shot.WeaponIndex,
            Barrel = shot.Barrel, Start2D = start2D,
        };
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

    private sealed class ProjectileVisual(Node3D node)
    {
        public Node3D Node { get; } = node;
        public Vector3 Previous { get; set; }
        public Vector3 Current { get; set; }
        /// <summary>The muzzle it left (a bolt's far end follows the shooter's muzzle).</summary>
        public Vector3 Muzzle { get; set; }
        /// <summary>Where the simulated shot started on the ground (the shooter's position).</summary>
        public Vector2 Start2D { get; init; }
        /// <summary>A beam effect drawn from the shot back to the muzzle (electro bolts), or null.</summary>
        public EffectInstance? Bolt { get; init; }
        public int ShooterId { get; init; }
        public int WeaponIndex { get; init; }
        public int Barrel { get; init; }
    }
}

/// <summary>Short-lived glowing sphere (muzzle flash, impact, explosion, smoke) with an optional light pulse.</summary>
public partial class Flash : MeshInstance3D
{
    private float _life, _age, _size, _lightEnergy;
    private OmniLight3D? _light;
    private StandardMaterial3D _material = null!;
    private Color _color;

    public static void Spawn(Node parent, Vector3 position, Color color, float size, float life, float light, bool additive = true)
    {
        var flash = new Flash
        {
            Mesh = new SphereMesh { Radius = 0.5f, Height = 1f, RadialSegments = 12, Rings = 6 },
            CastShadow = ShadowCastingSetting.Off,
            _life = life,
            _size = size,
            _color = color,
            _lightEnergy = light,
        };
        flash._material = Emissive(color, additive);
        flash.MaterialOverride = flash._material;
        parent.AddChild(flash);
        flash.GlobalPosition = position;
        flash.Scale = Vector3.One * size * 0.3f;
        if (light > 0)
        {
            flash._light = new OmniLight3D { LightColor = color, LightEnergy = light, OmniRange = size * 4 + 1.5f, ShadowEnabled = false };
            flash.AddChild(flash._light);
        }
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
        if (_age >= _life)
            QueueFree();
    }
}

/// <summary>Stand-in instant-hit beam (weapons without a beam effect, e.g. sonic) that fades out quickly.</summary>
public partial class Beam : MeshInstance3D
{
    private float _age;
    private StandardMaterial3D _material = null!;
    private Color _color;

    public static Beam Spawn(Node parent, Vector3 from, Vector3 to, Color color)
    {
        var beam = new Beam
        {
            // A unit cylinder along +Y, stretched to the beam's length (SetEnds).
            Mesh = new CylinderMesh { TopRadius = 0.025f, BottomRadius = 0.025f, Height = 1f, RadialSegments = 6, Rings = 1 },
            CastShadow = ShadowCastingSetting.Off,
            _color = color,
        };
        beam._material = Flash.Emissive(color, additive: true);
        beam.MaterialOverride = beam._material;
        parent.AddChild(beam);
        beam.SetEnds(from, to);
        return beam;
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
        if (t >= 1)
            QueueFree();
    }
}
