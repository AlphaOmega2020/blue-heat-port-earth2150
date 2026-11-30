using Earth2150.Effects;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using EarthTool.MSH.Assets;
using EarthTool.PAR.Models;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Where shots are drawn (presentation only). A shot leaves its weapon's muzzle (the weapon model's MI markers on the
/// turret as shown, one per barrel fired) and ends at the target's aim point as the simulation chose it: a unit's
/// hit-target height on its model as shown (following its tilt and altitude), a building's hit-target marker nearest
/// to the shooter. The simulation only fires direct-fire weapons when that line clears the ground (SimWorld.LineOfFire),
/// so beams never run through hills. Beams (lasers) stay attached to the muzzle and the target for their whole
/// duration; electro bolts reach from the muzzle to the bolt in flight; projectiles fly the straight line from the
/// muzzle to the aim point as far as the simulated shot has flown. Without a model (fog of war, far zoom) the ends fall
/// back to the simulation's positions at barrel and aim height.
/// </summary>
public partial class CombatPresenter
{
    /// <summary>Shots in flight by projectile id, from their WeaponFired event until the projectile's visual exists.</summary>
    private readonly Dictionary<int, ShotStart> _shots = new();
    private readonly List<int> _staleShots = [];
    private readonly List<TrackedBeam> _beams = [];
    // Next barrel per unit and weapon (single-fire weapons alternate their barrels).
    private readonly Dictionary<long, int> _barrels = new();
    private static readonly Dictionary<string, Vector3[]> MuzzleCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where a projectile started, for its visual (see <see cref="CreateProjectile"/>).</summary>
    private readonly record struct ShotStart(int Tick, int ShooterId, int WeaponIndex, int Barrel, Vector3 Muzzle, Vector2 From);

    private sealed class TrackedBeam
    {
        public required Node3D Node { get; init; }
        /// <summary>The pooled node's <see cref="IPooledNode.Lease"/> when the beam got it: a different one means it is gone.</summary>
        public int Lease { get; init; }
        public int ShooterId { get; init; }
        public int WeaponIndex { get; init; }
        public int Barrel { get; init; }
        /// <summary>The simulation's shot (a beam ends with it, BeamEnded).</summary>
        public int ProjectileId { get; init; }
        public int TargetId { get; init; }
        public FixVec2 To { get; init; }
        public Fix Height { get; init; }
        public int Layer { get; init; }
        public Vector3 Muzzle { get; set; }
        public Vector3 End { get; set; }
    }

    /// <summary>Barrel indices of one shot of <paramref name="weapon"/> (FireType: one alternating, or all/half at once).</summary>
    private int[] TakeBarrels(int unitId, int weaponIndex, WeaponStats? weapon)
    {
        var count = Math.Clamp(weapon?.Projectiles ?? 1, 1, 4);
        var key = ((long)unitId << 3) | (uint)weaponIndex;
        var next = _barrels.GetValueOrDefault(key);
        var barrels = new int[count];
        for (var i = 0; i < count; i++)
            barrels[i] = next + i;
        _barrels[key] = next + count;
        return barrels;
    }

    /// <summary>The weapon model's muzzle markers MI1..MI4 in its own space (cached per weapon).</summary>
    private static Vector3[] MuzzleMarkers(string weaponId)
    {
        if (MuzzleCache.TryGetValue(weaponId, out var markers))
            return markers;
        var info = Core.GameAssets.GetMeshInfo($"meshes\\{Rules.Find(weaponId)?.Mesh ?? weaponId}.msh");
        var list = new List<Vector3>();
        for (var i = 0; i < 4; i++)
        {
            if (info?.Attachments[MeshInfo.FirstMarker + i] is { } marker)
                list.Add(marker.Position);
        }

        MuzzleCache[weaponId] = markers = list.ToArray();
        return markers;
    }

    /// <summary>
    /// The muzzle of a weapon as shown now: its model on the unit's turret and the barrel's marker; null when the unit is
    /// not shown with its model (gone, hidden by fog of war, a construction site).
    /// </summary>
    private Vector3? ShownMuzzle(int unitId, int weaponIndex, int barrel)
    {
        if (_view.ViewOf(unitId) is not { } view || !view.Visible || !view.IsInsideTree() || view.Model is not { } model ||
            view.Unit.Weapons.ElementAtOrDefault(weaponIndex)?.Stats is not { } weapon)
            return null;
        var turret = model.GetNodeOrNull<Node3D>($"Turret{weapon.Slot + 1}");
        var node = turret?.FindChild(weapon.Id, recursive: true, owned: false) as Node3D ?? turret;
        return node == null ? null : ShotGeometry.Muzzle(node.GlobalTransform, MuzzleMarkers(weapon.Id), barrel);
    }

    /// <summary>The muzzle as the simulation knows it: the weapon's barrel height above the unit's position.</summary>
    private Vector3 SimMuzzle(FixVec2 from, int layer, WeaponStats? weapon) => _view.ToWorld(from, layer, (weapon?.MountHeight ?? Fix.Zero).ToFloat());

    /// <summary>
    /// The aim point as shown now: on a unit's model at its hit-target height, on a building at the marker the simulation
    /// aimed at; null when the target is not shown with its model.
    /// </summary>
    private Vector3? ShownAim(int targetId, FixVec2 to, Fix height)
    {
        if (targetId == 0 || _view.ViewOf(targetId) is not { } view || !view.Visible || !view.IsInsideTree() || view.Model is not { } model)
            return null;
        if (view.Unit.IsStructure)
            return new Vector3(to.X.ToFloat(), view.GlobalPosition.Y + height.ToFloat(), to.Y.ToFloat());
        return ShotGeometry.OnModel(model.GlobalTransform, height.ToFloat());
    }

    /// <summary>The aim point as the simulation knows it: its height above the ground there.</summary>
    private Vector3 SimAim(FixVec2 to, int layer, Fix height) => _view.ToWorld(to, layer, height.ToFloat());

    /// <summary>Instant-hit weapons: one beam per barrel fired, kept on the muzzle and the target while it lasts.</summary>
    private void SpawnBeams(WeaponFired fired, WeaponStats? weapon, Weapon? weaponRules, Color color)
    {
        var end = ShownAim(fired.TargetId, fired.To, fired.ToHeight) ?? SimAim(fired.To, fired.Layer, fired.ToHeight);
        foreach (var barrel in TakeBarrels(fired.UnitId, fired.WeaponIndex, weapon))
        {
            var muzzle = ShownMuzzle(fired.UnitId, fired.WeaponIndex, barrel) ?? SimMuzzle(fired.From, fired.Layer, weapon);
            if (!SpawnEffect(weaponRules?.BarrelExplosionId, muzzle))
                SpawnFlash(muzzle, color, size: 0.18f, life: 0.08f, light: 1.5f);
            // The endpoint is local to the effect (see ShotGeometry.LocalTarget).
            Node3D? node = EffectMeshOf(weaponRules?.AmmoId) is { } mesh
                ? SpawnMesh(mesh, muzzle, (float)Math.Max(ClockScale, MinEffectSpeed), ShotGeometry.LocalTarget(GlobalBasis, muzzle, end))
                : null;
            node ??= SpawnPlainBeam(muzzle, end, color);
            _beams.Add(new TrackedBeam
            {
                Node = node, Lease = (node as IPooledNode)?.Lease ?? 0, ShooterId = fired.UnitId, WeaponIndex = fired.WeaponIndex, ProjectileId = fired.ProjectileId,
                Barrel = barrel, TargetId = fired.TargetId, To = fired.To, Height = fired.ToHeight, Layer = fired.Layer, Muzzle = muzzle, End = end,
            });
        }
    }

    /// <summary>Projectiles: the muzzle flash per barrel, and where the shot starts for its visual.</summary>
    private void StartProjectile(WeaponFired fired, WeaponStats? weapon, Weapon? weaponRules, Color color)
    {
        var barrels = TakeBarrels(fired.UnitId, fired.WeaponIndex, weapon);
        Vector3? first = null;
        foreach (var barrel in barrels)
        {
            var muzzle = ShownMuzzle(fired.UnitId, fired.WeaponIndex, barrel) ?? SimMuzzle(fired.From, fired.Layer, weapon);
            first ??= muzzle;
            if (!SpawnEffect(weaponRules?.BarrelExplosionId, muzzle))
                SpawnFlash(muzzle, color, size: 0.18f, life: 0.08f, light: 1.5f);
        }

        // Bullets and shells hit in the tick they are fired and never get a visual: the flash and the hit show them.
        if (weapon?.Flight == ShotFlight.Instant)
            return;
        // first! is set: TakeBarrels returns at least one barrel (its count is clamped to 1..4), so the loop above ran at least once.
        _shots[fired.ProjectileId] = new ShotStart(fired.Tick, fired.UnitId, fired.WeaponIndex, barrels[0], first!.Value,
            new Vector2(fired.From.X.ToFloat(), fired.From.Y.ToFloat()));
        if (_shots.Count > 256)
        {
            // Shots that never got a visual (a legacy shot that hit at once): forget them after a few seconds.
            _staleShots.Clear();
            foreach (var shot in _shots)
            {
                if (shot.Value.Tick < fired.Tick - 100)
                    _staleShots.Add(shot.Key);
            }

            foreach (var id in _staleShots)
                _shots.Remove(id);
        }
    }

    /// <summary>A beam broke off or ended in the simulation: its visuals go (hidden; the pool takes them back when their time is up).</summary>
    private void EndBeams(int projectileId)
    {
        for (var i = _beams.Count - 1; i >= 0; i--)
        {
            if (_beams[i].ProjectileId != projectileId)
                continue;
            // Only a node that is still this beam's: one back in the pool may be lent to another shot already (as in UpdateBeams).
            var beam = _beams[i];
            if (IsInstanceValid(beam.Node) && !(beam.Node is IPooledNode pooled && (!pooled.InUse || pooled.Lease != beam.Lease)))
                beam.Node.Visible = false;
            _beams.RemoveAt(i);
        }
    }

    /// <summary>Keeps every live beam on its muzzle and its target (both may move while the beam lasts).</summary>
    private void UpdateBeams()
    {
        for (var i = _beams.Count - 1; i >= 0; i--)
        {
            var beam = _beams[i];
            // Gone: freed (without the pool), or back in the pool, perhaps already lent to another shot.
            if (!IsInstanceValid(beam.Node) || beam.Node.IsQueuedForDeletion() ||
                beam.Node is IPooledNode pooled && (!pooled.InUse || pooled.Lease != beam.Lease))
            {
                _beams.RemoveAt(i);
                continue;
            }

            beam.Muzzle = ShownMuzzle(beam.ShooterId, beam.WeaponIndex, beam.Barrel) ?? beam.Muzzle;
            beam.End = ShownAim(beam.TargetId, beam.To, beam.Height) ?? beam.End;
            switch (beam.Node)
            {
                case EffectInstance effect:
                    effect.GlobalPosition = beam.Muzzle;
                    effect.Target = ShotGeometry.LocalTarget(GlobalBasis, beam.Muzzle, beam.End);
                    break;
                case Beam plain:
                    plain.SetEnds(beam.Muzzle, beam.End);
                    break;
            }
        }
    }

    /// <summary>
    /// A projectile's position on the straight line from its muzzle to its aim point, as far along as the simulation's
    /// shot has flown (homing shots aim at their target as it moves).
    /// </summary>
    private Vector3 ShotPoint(Simulation.Combat.Projectile projectile, ProjectileVisual visual)
    {
        // The original's flights have their own height (SimWorld.Projectiles): drawn where the simulation has them.
        if (projectile.Flight != ShotFlight.Legacy)
        {
            var above = projectile.Height - _view.World.SurfaceHeight(projectile.Position, projectile.Layer);
            var point = _view.ToWorld(projectile.Position, projectile.Layer, above.ToFloat());
            // An aircraft's model is drawn higher than the simulation holds it (about a cell): the shot rises onto the model as it
            // flies from the muzzle (0) to the aim (1).
            if (projectile.TargetUnitId != 0 && _view.World.Find(projectile.TargetUnitId) is { IsAirborne: true } target &&
                ShownAim(target.Id, projectile.Target, projectile.AimHeight) is { } shown)
            {
                var simulated = _view.ToWorld(projectile.Target, projectile.Layer, (projectile.TargetHeight - _view.World.SurfaceHeight(projectile.Target, projectile.Layer)).ToFloat());
                var aim2D = new Vector2(projectile.Target.X.ToFloat(), projectile.Target.Y.ToFloat());
                var flown = ShotGeometry.Progress(visual.Start2D, new Vector2(projectile.Position.X.ToFloat(), projectile.Position.Y.ToFloat()), aim2D);
                point.Y += (shown.Y - simulated.Y) * flown;
            }

            return point;
        }

        var position = new Vector2(projectile.Position.X.ToFloat(), projectile.Position.Y.ToFloat());
        var aim = new Vector2(projectile.Target.X.ToFloat(), projectile.Target.Y.ToFloat());
        var end = (projectile.Homing ? ShownAim(projectile.TargetUnitId, projectile.Target, projectile.AimHeight) : null) ??
                  SimAim(projectile.Target, projectile.Layer, projectile.AimHeight);
        var progress = ShotGeometry.Progress(visual.Start2D, position, aim);
        var ground = _view.ToWorld(projectile.Position, projectile.Layer, 0f).Y;
        return ShotGeometry.Along(visual.Muzzle, end, progress, ground, projectile.Weapon.LineOfFire ? 0f : 0.15f);
    }

    /// <summary>Where a shot ended: on the unit it hit (as shown), else on the ground.</summary>
    private Vector3 ImpactPoint(ProjectileImpact impact) =>
        ShownAim(impact.TargetId, impact.At, impact.Height) ??
        (impact.TargetId != 0 ? SimAim(impact.At, impact.Layer, impact.Height) : _view.ToWorld(impact.At, impact.Layer, 0.1f));
}
