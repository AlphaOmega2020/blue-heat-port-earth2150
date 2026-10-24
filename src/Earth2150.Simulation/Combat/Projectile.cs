using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation.Combat;

/// <summary>A shot in flight towards an impact point (only homing shots follow their target; units can dodge the others by moving).</summary>
public sealed class Projectile
{
    public required int Id { get; init; }
    public required int Owner { get; init; }
    /// <summary>Unit that fired the shot (for GetAttacker / last-attacker tracking).</summary>
    public int ShooterId { get; init; }
    public required int TargetUnitId { get; init; }
    public required WeaponStats Weapon { get; init; }
    /// <summary>Aim point; homing shots (<see cref="WeaponStats.Homing"/>) follow their target.</summary>
    public FixVec2 Target { get; internal set; }
    public FixVec2 Position { get; internal set; }
    /// <summary>Layer the shot flies on (0 surface, 1 underground); it only hits units on that layer.</summary>
    public int Layer { get; init; }
    /// <summary>Barrels fired together in this shot (<see cref="WeaponStats.Projectiles"/>): the hit deals this many times the damage.</summary>
    public int Count { get; init; } = 1;
    /// <summary>Damage per projectile (the weapon's, or that of the best ammunition its owner has researched).</summary>
    public int Damage { get; init; }
    /// <summary>Follows its target (electro bolts, guided rockets).</summary>
    public bool Homing { get; init; }
    /// <summary>Height of the aim point above the ground (the target's hit-target marker; presentation of the hit only).</summary>
    public Fix AimHeight { get; init; }
}
