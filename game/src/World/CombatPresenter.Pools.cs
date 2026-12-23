using System.Diagnostics;
using System.Globalization;
using Earth2150.Effects;
using Earth2150.Modding;
using Earth2150.Simulation;
using EarthTool.MSH.Assets;
using EarthTool.PAR.Models;
using Godot;

namespace Earth2150.World;

/// <summary>
/// The presenter's pools (issue #23): its effects (<see cref="EffectPool"/>), flashes, stand-in beams and projectile
/// visuals are built once and shown again instead of being built for every shot and freed. A free one stays a hidden,
/// unprocessed child of the presenter. Effects that sit on a unit's view (the shield bubble, the disabled sparks) and
/// those of other presenters are built per spawn. While a level loads, <see cref="WarmUp"/> builds a reserve
/// per effect, so the first fight takes them from the pool. Off with <c>--no-effect-pool</c> (A/B comparisons).
/// <para>
/// Every spawn (taken or built) is timed per frame; <c>--frame-probe</c> prints the window's worst frame and the counts
/// as an <c>EFFECT POOL</c> line (<see cref="PoolReport"/>).
/// </para>
/// </summary>
public partial class CombatPresenter
{
    // Reserves per key, from the most at once in the main menu's busy battle (2026-11-12, ED and UCS, sparks dying out
    // included): shots and impacts 25-28, rocket bodies 14, shells 7, losses of units and buildings 2-4, flashes up to 5.
    private const int ShotReserve = 28;
    private const int ProjectileReserve = 16;
    private const int KillReserve = 4;
    private const int FlashReserve = 8;
    private const int BeamReserve = 4;
    /// <summary>Two UCS sites with both passes of the effect in play (they overlap, 64 ticks): up to 10 edges each.</summary>
    private const int DomeReserve = 20;

    private static readonly HashSet<CombatPresenter> Live = [];
    private static readonly Dictionary<string, VisualKind> Visuals = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<Color, StandardMaterial3D> TracerMaterials = [];
    /// <summary>The shots of the UCS units' and towers' plasma weapons (MIS_SP, MIS_HP), drawn by <see cref="DrawSelfLit"/>.</summary>
    private static readonly HashSet<string> SelfLitShots = new(StringComparer.OrdinalIgnoreCase) { "NEMPLS", "NEMPLH" };
    private static readonly Dictionary<string, StandardMaterial3D> SelfLitMaterials = new(StringComparer.OrdinalIgnoreCase);
    private static CapsuleMesh? _tracerMesh;

    private readonly EffectPool _effects;
    private readonly KeyedPool<bool, Flash> _flashes = new(EffectPool.CapPerKey);
    private readonly KeyedPool<int, Beam> _plainBeams = new(EffectPool.CapPerKey);
    private readonly KeyedPool<string, ProjectileVisual> _visuals = new(EffectPool.CapPerKey, StringComparer.OrdinalIgnoreCase);
    private readonly Action<Flash> _recycleFlash;
    private readonly Action<Beam> _recycleBeam;
    // Projectile visuals, flashes and plain beams shown below the ground while the level loads, until a frame with them has
    // been drawn (the flashes and beams with the lease they were shown under).
    private readonly List<ProjectileVisual> _warmVisuals = [];
    private readonly List<(Flash Flash, int Lease)> _warmFlashes = [];
    private readonly List<(Beam Beam, int Lease)> _warmBeams = [];
    private int _warmFrame;

    public CombatPresenter()
    {
        _effects = new EffectPool(this);
        _recycleFlash = ReturnFlash;
        _recycleBeam = ReturnBeam;
    }

    public override void _EnterTree() => Live.Add(this);

    public override void _ExitTree() => Live.Remove(this);

    /// <summary>Plays an effect mesh here: from the pool, or built and freed when done with <c>--no-effect-pool</c>.</summary>
    private EffectInstance? SpawnMesh(string mesh, Vector3 at, float speedScale = 1f, Vector3? target = null)
    {
        var started = Stopwatch.GetTimestamp();
        var effect = EffectPool.Enabled
            ? _effects.Spawn(mesh, at, speedScale, target)
            : EffectFactory.Spawn(this, mesh, at, new EffectOptions { SpeedScale = speedScale, Target = target });
        AddTiming(started);
        return effect;
    }

    /// <summary>A stand-in flash here (see <see cref="Flash"/>).</summary>
    private void SpawnFlash(Vector3 at, Color color, float size, float life, float light, bool additive = true)
    {
        var started = Stopwatch.GetTimestamp();
        if (!EffectPool.Enabled)
        {
            Flash.Spawn(this, at, color, size, life, light, additive);
        }
        else
        {
            if (!_flashes.TryTake(additive, out var flash))
                flash = BuildFlash(additive);
            flash.Play(at, color, size, life, light);
        }

        AddTiming(started);
    }

    /// <summary>A stand-in beam here (see <see cref="Beam"/>).</summary>
    private Beam SpawnPlainBeam(Vector3 from, Vector3 to, Color color)
    {
        var started = Stopwatch.GetTimestamp();
        Beam beam;
        if (!EffectPool.Enabled)
        {
            beam = Beam.Spawn(this, from, to, color);
        }
        else
        {
            if (!_plainBeams.TryTake(0, out var free))
                free = BuildPlainBeam();
            beam = free;
            beam.Play(from, to, color);
        }

        AddTiming(started);
        return beam;
    }

    private Flash BuildFlash(bool additive)
    {
        var flash = Flash.Build(additive);
        flash.Recycle = _recycleFlash;
        AddChild(flash);
        _flashes.NoteBuilt();
        return flash;
    }

    private Beam BuildPlainBeam()
    {
        var beam = Beam.Build();
        beam.Recycle = _recycleBeam;
        AddChild(beam);
        _plainBeams.NoteBuilt();
        return beam;
    }

    private void ReturnFlash(Flash flash)
    {
        if (!flash.InUse)
            return;
        flash.Park();
        if (!_flashes.Return(flash.Additive, flash))
            flash.QueueFree();
    }

    private void ReturnBeam(Beam beam)
    {
        if (!beam.InUse)
            return;
        beam.Park();
        if (!_plainBeams.Return(0, beam))
            beam.QueueFree();
    }

    /// <summary>
    /// What a weapon's projectile visual is built from: its missile's mesh ("" for a tracer), the exhaust and smoke trail
    /// puff of the missile's Smoke entity (CombatPresenter.Trails), and the tracer colour. <see cref="Key"/> is the pool key.
    /// </summary>
    private readonly record struct VisualKind(string Key, string Mesh, MissileSmoke Smoke, Color Color);

    /// <summary>The projectile visual of a weapon's shots (<see cref="VisualKind"/>).</summary>
    private static VisualKind VisualOf(string weaponId)
    {
        if (!Visuals.TryGetValue(weaponId, out var visual))
        {
            var missile = (Rules.Find(weaponId)?.Model as Weapon)?.AmmoId;
            var mesh = (string.IsNullOrEmpty(missile) ? null : Rules.Find(missile)?.Mesh) ?? "";
            var smoke = mesh.Length > 0 ? SmokeOf(missile) : default;
            // Missiles may share a model and differ in their smoke (NEMMR: the medium rockets, and the chain guns' bullets;
            // NEMSR: the rockets, and the faster anti-rocket with a denser trail).
            var key = smoke.Flame == null && smoke.TrailKey == null ? mesh : $"{mesh}+{smoke.Flame}+{smoke.TrailKey}";
            Visuals[weaponId] = visual = new VisualKind(key, mesh, smoke, WeaponColor(weaponId));
        }

        return visual;
    }

    private static StandardMaterial3D TracerMaterial(Color color)
    {
        if (!TracerMaterials.TryGetValue(color, out var material))
            TracerMaterials[color] = material = Flash.Emissive(color, additive: true);
        return material;
    }

    /// <summary>A missile's static model as its shots show it, or null if its mesh is missing or an effect.</summary>
    private static Node3D? MissileModel(string mesh)
    {
        var model = Core.GameAssets.InstantiateMesh($"meshes\\{mesh}.msh");
        // A replacement model brings its own materials.
        if (model != null && SelfLitShots.Contains(mesh) && !ModelOverrides.Has(mesh))
            DrawSelfLit(model, mesh);
        return model;
    }

    /// <summary>
    /// Draws a plasma shot as the original does (issue #102; addresses of the three renderers in the order Glide, D3D,
    /// OpenGL). Its texture has TEX flag 0x400 (TexFlags.Special), which becomes draw bit 0x40 (0x5ED3D0): the vertices are
    /// white instead of lit by ambient, sun and local light (0x5DF0D0, 0x5B9EF0, 0x5F24D0), at any time of day. The surface
    /// is blended with ordinary alpha, not added (0x5DB750, 0x5B7DB0, 0x5F0EA0). The frame (0x5D7010) draws the list of
    /// blended surfaces (0x5E3DB0, 0x5BB850, 0x5F3B20) after the objects, with the depth write off (0x5DF050, 0x5BB7D0,
    /// 0x5F2420). Back faces are culled (0x5DB160, 0x5B78D0, 0x5F0B00): the upright quad has a face for each side, which
    /// would otherwise be blended twice. The missiles' ShadowType is none, the meshes carry no light, and the flight handler
    /// (0x4A1710) adds neither light nor trail. The original darkens the shot with the cell's fog of war (0x60A630); here a
    /// shot out of sight is not shown at all. The mesh material itself is shared, so it stays as it is.
    /// </summary>
    private static void DrawSelfLit(Node3D model, string mesh)
    {
        foreach (var node in model.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false))
        {
            if (node is not MeshInstance3D instance || instance.Mesh?.SurfaceGetMaterial(0) is not StandardMaterial3D { AlbedoTexture: { } texture })
                continue;
            if (!SelfLitMaterials.TryGetValue(mesh, out var material))
            {
                SelfLitMaterials[mesh] = material = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                    CullMode = BaseMaterial3D.CullModeEnum.Back,
                    TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
                };
            }

            material.AlbedoTexture = texture; // the current one: a texture switch (GameAssets.ApplyTextureSwap) replaces it
            instance.MaterialOverride = material; // both shots are one surface
            instance.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        }
    }

    /// <summary>
    /// A projectile visual of <paramref name="kind"/> (<see cref="VisualOf"/>): the missile's original model (rockets; models
    /// face +X, the holder looks along -Z) with its exhaust at the tail, or its sprite effect, else a glowing tracer. A
    /// missile whose effect is a beam (the LC electro cannons' lightning, the hero's laser) is drawn as a bolt from the shot
    /// in flight back to the muzzle instead of a beam of the effect's default length; the bolt belongs to the visual for
    /// its whole life.
    /// </summary>
    private ProjectileVisual BuildVisual(VisualKind kind)
    {
        var holder = new Node3D();
        Node3D? body = null;
        EffectInstance? bolt = null, bodyEffect = null, flame = null;
        MeshInstance3D? tracer = null;
        var tail = Vector3.Zero;
        if (kind.Mesh.Length > 0)
        {
            if (MissileModel(kind.Mesh) is { } model)
            {
                model.RotationDegrees = new Vector3(0, 90, 0);
                body = model;
                tail = TailOf(model);
                if (kind.Smoke.Flame != null && EffectFactory.Create(kind.Smoke.Flame, new EffectOptions { Loop = true, Lights = false, Sparks = false }) is { } exhaust)
                {
                    exhaust.LoopDelay = 0f; // a steady flicker while the rocket flies
                    exhaust.Position = tail;
                    holder.AddChild(exhaust);
                    flame = exhaust;
                }
            }
            else if (EffectFactory.Create(kind.Mesh, new EffectOptions { Loop = true, Lights = false, Sparks = false }) is { } effect)
            {
                if (DrawsBeam(effect))
                    bolt = effect;
                else
                    body = bodyEffect = effect;
            }
        }

        if (bolt != null)
        {
            bolt.LoopDelay = 0f; // a steady bolt while the shot flies
            AddChild(bolt);
            bolt.Target = Vector3.Zero;
            body = new Node3D(); // the bolt is the shot; the holder only carries its position
        }

        if (body == null)
        {
            body = tracer = new MeshInstance3D
            {
                Mesh = _tracerMesh ??= new CapsuleMesh { Radius = 0.03f, Height = 0.32f, RadialSegments = 6, Rings = 1 },
                RotationDegrees = new Vector3(90, 0, 0),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                MaterialOverride = TracerMaterial(kind.Color),
            };
        }

        holder.AddChild(body);
        AddChild(holder);
        return new ProjectileVisual(holder)
        {
            Key = kind.Key, Bolt = bolt, BodyEffect = bodyEffect, Tracer = tracer, Flame = flame, Smoke = kind.Smoke, Tail = tail,
        };
    }

    /// <summary>A projectile visual for a weapon: a free one of its key, else a new one.</summary>
    private ProjectileVisual RentVisual(string weaponId)
    {
        var kind = VisualOf(weaponId);
        if (!EffectPool.Enabled)
            return BuildVisual(kind);
        if (!_visuals.TryTake(kind.Key, out var visual))
        {
            _visuals.NoteBuilt();
            return BuildVisual(kind);
        }

        visual.InUse = true;
        visual.Node.Basis = Basis.Identity; // the previous shot's heading
        visual.Node.Visible = true;
        if (visual.Tracer != null)
            visual.Tracer.MaterialOverride = TracerMaterial(kind.Color);
        if (visual.BodyEffect is { } body)
        {
            body.Rearm(null, 1f, body.Target, loop: true);
            body.Play();
        }

        if (visual.Flame is { } flame)
        {
            flame.Rearm(null, 1f, flame.Target, loop: true); // Rearm resets its place: back to the tail
            flame.Position = visual.Tail;
            flame.LoopDelay = 0f;
            flame.Play();
        }

        if (visual.Bolt is { } bolt)
        {
            bolt.Rearm(null, 1f, Vector3.Zero, loop: true);
            bolt.LoopDelay = 0f;
            bolt.Play();
        }

        return visual;
    }

    /// <summary>A projectile visual whose shot is gone: back to the pool (or freed with <c>--no-effect-pool</c>).</summary>
    private void ReleaseVisual(ProjectileVisual visual)
    {
        // Once only: a visual in the pool twice would be lent to two shots at once.
        if (!visual.InUse)
            return;
        visual.InUse = false;
        EndTrail(visual);
        if (EffectPool.Enabled)
        {
            visual.Node.Visible = false;
            visual.BodyEffect?.Park();
            visual.Flame?.Park();
            visual.Bolt?.Park();
            if (_visuals.Return(visual.Key, visual))
                return;
        }

        visual.Node.QueueFree();
        if (visual.Bolt is { } bolt && IsInstanceValid(bolt))
            bolt.QueueFree();
    }

    /// <summary>
    /// While a level loads (a game, or the menu's background battle): builds the reserves of every effect the factions'
    /// weapons, losses and scaffolds can show (muzzle flashes, beams, impacts, explosions, the domes' edges), of the plain flash and beam, and of each
    /// missile body, out of sight at <paramref name="hidden"/> (a point below the ground in the middle of the first view).
    /// One of each effect and missile body is shown until a frame has been drawn, which builds their particles, meshes and
    /// materials and compiles their shaders (all the reserved flashes and beams are played there and given back with them,
    /// see <see cref="ReleaseWarm"/>); otherwise the first shots of each weapon stall (up to 55 ms in one tick) and the
    /// first rocket of each type in flight (up to 25 ms).
    /// Returns the number of effects.
    /// </summary>
    public int WarmUp(IReadOnlyCollection<Formats.Par.ParFaction> factions, Vector3 hidden)
    {
        var weapons = Rules.OfKind(Formats.Par.ParEntityKind.Weapon).Where(w => factions.Contains(w.Faction)).Select(w => w.Name).ToList();
        var types = Rules.Entities.Where(e => factions.Contains(e.Faction) && e.Category is Formats.Par.ParCategory.Unit or Formats.Par.ParCategory.Building)
            .Select(e => e.Name).ToList();
        if (!EffectPool.Enabled)
            return WarmUpUnpooled(this, weapons, types, hidden);

        var reserves = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Want(string? entity, int count)
        {
            if (EffectMeshOf(entity) is { } mesh)
                reserves[mesh] = Math.Max(reserves.GetValueOrDefault(mesh), count);
        }

        var bodies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in weapons)
        {
            var weapon = Rules.Find(id)?.Model as Weapon;
            var missile = Rules.Find(weapon?.AmmoId ?? "")?.Model as Missile;
            Want(weapon?.BarrelExplosionId, ShotReserve);
            // The hit: every part of the explosion (ExplosionPlayer) and its smoke.
            foreach (var part in ExplosionParts.Of(missile?.ExplosionId))
            {
                if (part.Mesh != null)
                    reserves[part.Mesh] = Math.Max(reserves.GetValueOrDefault(part.Mesh), ShotReserve);
                ReserveSmoke(part.Smoke);
            }

            if (missile == null || missile.Speed <= 0)
                Want(weapon?.AmmoId, ShotReserve); // instant hit: the missile's effect is the beam (SpawnBeams)
            else if (missile.Type is not (EarthTool.PAR.Enums.MissileType.AntiRocket or EarthTool.PAR.Enums.MissileType.SdiLaser))
                bodies.Add(id); // anti-missile weapons fly no shot: they intercept (SimWorld.SuperWeapons)
        }

        foreach (var type in types)
        {
            var entity = Rules.Find(type);
            Want((entity?.Model as EarthTool.PAR.Models.Abstracts.InteractableEntity)?.KillExplosionId, KillReserve);
            Want(Formats.Par.ParScaffold.ShowOf(Rules, entity)?.Effect, DomeReserve);
        }

        var count = 0;
        foreach (var (mesh, reserve) in reserves)
        {
            if (_effects.Reserve(mesh, reserve, hidden))
                count++;
        }

        foreach (var additive in (ReadOnlySpan<bool>)[true, false])
        {
            for (var i = _flashes.IdleOf(additive); i < FlashReserve; i++)
            {
                var flash = BuildFlash(additive);
                flash.Play(hidden, new Color(1f, 0.6f, 0.3f), size: 0.3f, life: 0.3f, light: 0f);
                _warmFlashes.Add((flash, flash.Lease));
            }
        }

        for (var i = _plainBeams.IdleOf(0); i < BeamReserve; i++)
        {
            var beam = BuildPlainBeam();
            beam.Play(hidden, hidden + Vector3.Right, new Color(1f, 0.3f, 0.2f));
            _warmBeams.Add((beam, beam.Lease));
        }

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in bodies)
        {
            var kind = VisualOf(id);
            if (!keys.Add(kind.Key))
                continue;
            ReserveTrails(kind.Smoke);
            for (var i = _visuals.IdleOf(kind.Key); i < ProjectileReserve; i++)
            {
                var visual = BuildVisual(kind);
                _visuals.NoteBuilt();
                visual.Node.GlobalPosition = hidden;
                if (visual.Bolt is { } bolt)
                    bolt.GlobalPosition = hidden;
                if (i == 0)
                {
                    StartTrail(visual); // its puffs' shader compiles with the body's
                    _warmVisuals.Add(visual); // shown until a frame has been drawn
                }
                else
                {
                    ReleaseVisual(visual);
                }
            }
        }

        _warmFrame = Engine.GetFramesDrawn();
        return count;
    }

    /// <summary>
    /// <see cref="WarmUp"/> for the factions of the players on <paramref name="world"/>, out of sight 8 m below the ground
    /// at <paramref name="lookAt"/> (the first view); <paramref name="sampleHeight"/> is the world's terrain height. Each
    /// presenter has its own pools, so the campaign's home base warms its presenter too. Skipped headless: no frame is drawn.
    /// </summary>
    public void WarmUpWorld(SimWorld world, Vector3 lookAt, Func<float, float, float> sampleHeight)
    {
        if (EffectPool.Headless)
            return;
        var factions = world.Units.Where(u => u.Owner != SimWorld.NeutralOwner).Select(u => Rendering.UnitComposer.FactionOf(u.TypeId))
            .Where(f => f != Formats.Par.ParFaction.Neutral).ToHashSet();
        if (factions.Count == 0)
            return;
        var started = Stopwatch.GetTimestamp();
        var hidden = new Vector3(lookAt.X, sampleHeight(lookAt.X, lookAt.Z) - 8f, lookAt.Z);
        var count = WarmUp(factions, hidden);
        GD.Print($"Effects warmed: {count} for {string.Join(", ", factions.Order())} in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms ({GetParent()?.Name})");
    }

    /// <summary>
    /// Gives the shown warm-up instances back once a frame with them has been drawn: every frame, and before a tick's
    /// shots (in the menu the presenter is disabled until its battle is shown, and the first ticks may come first then).
    /// </summary>
    private void ReleaseWarm()
    {
        _effects.ReleaseWarm();
        if (_warmVisuals.Count + _warmFlashes.Count + _warmBeams.Count == 0 || (Engine.GetFramesDrawn() <= _warmFrame && !EffectPool.Headless))
            return;
        foreach (var visual in _warmVisuals)
            ReleaseVisual(visual);
        _warmVisuals.Clear();
        // Flashes and beams still fading from the warm-up (or already back and lent again, then not theirs to return).
        foreach (var (flash, lease) in _warmFlashes)
        {
            if (IsInstanceValid(flash) && flash.Lease == lease)
                ReturnFlash(flash);
        }

        _warmFlashes.Clear();
        foreach (var (beam, lease) in _warmBeams)
        {
            if (IsInstanceValid(beam) && beam.Lease == lease)
                ReturnBeam(beam);
        }

        _warmBeams.Clear();
    }

    /// <summary><see cref="WarmUp"/> with <c>--no-effect-pool</c>: every effect spawned once, freed after a second.</summary>
    private static int WarmUpUnpooled(Node parent, List<string> weapons, List<string> types, Vector3 hidden)
    {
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

        // Missile bodies (rockets): the mesh read and its materials, as BuildVisual builds them.
        var bodies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var weapon in weapons)
        {
            var ammo = (Rules.Find(weapon)?.Model as Weapon)?.AmmoId;
            // Anti-missile weapons draw no shot (their interception is the super-weapon presenter's beam), as in WarmUp.
            if (string.IsNullOrEmpty(ammo) || Rules.Find(ammo) is not { Mesh: { Length: > 0 } mesh } ammoEntity ||
                ammoEntity.Model is Missile { Type: EarthTool.PAR.Enums.MissileType.AntiRocket or EarthTool.PAR.Enums.MissileType.SdiLaser } ||
                !bodies.Add(VisualOf(weapon).Key))
                continue;
            var body = MissileModel(mesh);
            body ??= EffectFactory.Create(mesh, new EffectOptions { Loop = true, Lights = false, Sparks = false });
            if (body == null)
                continue;
            root.AddChild(body);
            body.Position = Vector3.Zero;
            // Rockets: their exhaust and smoke trail (CombatPresenter.Trails).
            var smoke = SmokeOf(ammo);
            if (smoke.Flame != null)
                EffectFactory.Spawn(root, smoke.Flame, hidden, new EffectOptions { Lights = false, Sparks = false });
            if (smoke.Puff != null)
                EffectFactory.Spawn(root, smoke.Puff, hidden,
                    new EffectOptions { Emitter = true, EmitterRate = smoke.Rate, EmitterLifetime = smoke.Lifetime, EmitterRise = smoke.Rise, Lights = false, Sparks = false });
        }

        // The impacts' standing smoke (SMOKE_GROUND after EXP_FIRE_BIG1), one emitter of each, as the pooled warm-up reserves them.
        var standing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var weapon in weapons)
        {
            var ammo = (Rules.Find(weapon)?.Model as Weapon)?.AmmoId ?? "";
            foreach (var part in ExplosionParts.Of((Rules.Find(ammo)?.Model as Missile)?.ExplosionId))
            {
                if (part.Smoke is { Puff: { } puff, StandingKey: { } key, Limited: true } smoke && standing.Add(key))
                {
                    EffectFactory.Spawn(root, puff, hidden, new EffectOptions
                    {
                        Emitter = true, EmitterRate = smoke.StandingRate, EmitterLifetime = smoke.ParticleSeconds, EmitterRise = smoke.RiseUnitsPerSecond,
                        Lights = false, Sparks = false,
                    });
                }
            }
        }

        // Shown for a moment (shaders compile on the first frame), then gone; one-shot effects free themselves earlier.
        parent.GetTree().CreateTimer(1.0).Timeout += () =>
        {
            if (IsInstanceValid(root))
                root.QueueFree();
        };
        return count;
    }

    /// <summary>Whether an effect draws a beam (laser, electro, lightning): such a missile is shown as a bolt to the muzzle.</summary>
    private static bool DrawsBeam(EffectInstance effect) =>
        effect.Root?.All().Any(r => r.Type is DynamicEffectType.Laser or DynamicEffectType.LaserWall or DynamicEffectType.ElectricalCannon or
            DynamicEffectType.Lightning) == true;

    // Spawn timing per frame over all presenters (main thread only), for the EFFECT POOL line.
    private static ulong _timingFrame;
    private static long _frameTicks;
    private static double _windowMaxMs;
    private static int _windowFrames, _windowOver5;
    private static long _windowSpawns;

    private static void AddTiming(long started)
    {
        var now = Stopwatch.GetTimestamp();
        var frame = Engine.GetProcessFrames();
        if (frame != _timingFrame)
        {
            CloseTimingFrame();
            _timingFrame = frame;
        }

        _frameTicks += now - started;
        _windowSpawns++;
    }

    private static void CloseTimingFrame()
    {
        if (_frameTicks == 0)
            return;
        var ms = _frameTicks * 1000.0 / Stopwatch.Frequency;
        _windowMaxMs = Math.Max(_windowMaxMs, ms);
        _windowFrames++;
        if (ms > 5)
            _windowOver5++;
        _frameTicks = 0;
    }

    /// <summary>
    /// The spawns since the last report (frames with spawns, the worst frame's spawn time, frames over 5 ms) and the pools'
    /// counts (built, taken again, free); null when nothing was spawned and no presenter lives. For <c>--frame-probe</c>.
    /// </summary>
    public static string? PoolReport()
    {
        CloseTimingFrame();
        if (_windowSpawns == 0 && Live.Count == 0)
            return null;
        long built = 0, reused = 0;
        var idle = 0;
        foreach (var presenter in Live)
        {
            built += presenter._effects.Free.Built + presenter._flashes.Built + presenter._plainBeams.Built + presenter._visuals.Built + presenter._trails.Built;
            reused += presenter._effects.Free.Reused + presenter._flashes.Reused + presenter._plainBeams.Reused + presenter._visuals.Reused +
                      presenter._trails.Reused;
            idle += presenter._effects.Free.Idle + presenter._flashes.Idle + presenter._plainBeams.Idle + presenter._visuals.Idle + presenter._trails.Idle;
        }

        var report = string.Create(CultureInfo.InvariantCulture,
            $"EFFECT POOL {(EffectPool.Enabled ? "on" : "off")}: spawns {_windowSpawns} in {_windowFrames} frames, worst frame {_windowMaxMs:0.0} ms, over 5 ms {_windowOver5} " +
            $"| built {built}, taken again {reused}, free {idle}");
        _windowSpawns = 0;
        _windowFrames = _windowOver5 = 0;
        _windowMaxMs = 0;
        return report;
    }
}
