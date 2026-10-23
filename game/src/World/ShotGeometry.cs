using Godot;

namespace Earth2150.World;

/// <summary>
/// Where shots are drawn (pure geometry, see <see cref="CombatPresenter"/>): beams and projectiles run from the weapon's
/// muzzle on the turret to the target's aim point on its model, both in world space.
/// </summary>
public static class ShotGeometry
{
    /// <summary>
    /// A beam's endpoint in the local space of an effect node at <paramref name="origin"/> (world) whose parent has the
    /// world basis <paramref name="parentBasis"/> and which is not rotated itself: the effects take their endpoint
    /// locally, so a world position must be made relative to the effect first (a world position passed as is runs the
    /// beam that far past its target).
    /// </summary>
    public static Vector3 LocalTarget(Basis parentBasis, Vector3 origin, Vector3 end) => parentBasis.Inverse() * (end - origin);

    /// <summary>
    /// The muzzle of barrel <paramref name="barrel"/> in world space: the weapon model's muzzle markers (MI1..MI4 in its
    /// own space), cycling through them; without markers the weapon's origin on the turret.
    /// </summary>
    public static Vector3 Muzzle(Transform3D weapon, IReadOnlyList<Vector3> markers, int barrel) =>
        weapon * (markers.Count == 0 ? Vector3.Zero : markers[((barrel % markers.Count) + markers.Count) % markers.Count]);

    /// <summary>A point <paramref name="height"/> above a model's origin, following its pose (tilt, altitude): a unit's aim point.</summary>
    public static Vector3 OnModel(Transform3D model, float height) => model * new Vector3(0, height, 0);

    /// <summary>
    /// Fraction of its way a shot has flown: the distance from where it started (<paramref name="start"/>, ground plane)
    /// over that plus the distance still to go to its aim point (a homing shot's aim moves); 0..1, and 1 once it has
    /// flown as far as from its start to the aim point.
    /// </summary>
    public static float Progress(Vector2 start, Vector2 position, Vector2 aim)
    {
        var travelled = start.DistanceTo(position);
        var remaining = position.DistanceTo(aim);
        var total = travelled + remaining;
        if (total < 1e-5f || travelled >= start.DistanceTo(aim))
            return 1f;
        return Mathf.Clamp(travelled / total, 0f, 1f);
    }

    /// <summary>
    /// A projectile on the straight line from the muzzle to the aim point, as far along as the simulation's shot has flown;
    /// at least <paramref name="clearance"/> above the ground (shots that need no clear line of fire, rockets and
    /// artillery, fly over hills instead of through them).
    /// </summary>
    public static Vector3 Along(Vector3 muzzle, Vector3 end, float progress, float ground, float clearance)
    {
        var p = muzzle.Lerp(end, Mathf.Clamp(progress, 0f, 1f));
        return p.Y < ground + clearance ? new Vector3(p.X, ground + clearance, p.Z) : p;
    }
}
