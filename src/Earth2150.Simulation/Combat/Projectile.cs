using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation.Combat;

/// <summary>
/// A shot in flight (or a beam while it lasts). How it moves and hits depends on <see cref="Flight"/>, fixed at launch
/// with the rest of its launch parameters, so that a refit of the shooter or a later research does not change a shot
/// already in the air (docs/formats/PAR.md "Projectile flight"). Legacy shots fly straight to <see cref="Target"/> and
/// hit within half a cell, as the port did before.
/// </summary>
public sealed class Projectile
{
    public required int Id { get; init; }
    public required int Owner { get; init; }
    /// <summary>Unit that fired the shot (for GetAttacker / last-attacker tracking).</summary>
    public int ShooterId { get; init; }
    /// <summary>Index of the shooter's weapon that fired it (beams check that weapon's aim; -1: none).</summary>
    public int WeaponIndex { get; init; } = -1;
    /// <summary>The unit it was fired at, or the enemy first in the line that took it over; 0 when fired at a point or when its guided target is gone.</summary>
    public int TargetUnitId { get; internal set; }
    /// <summary>The unit the turret was aimed at when it fired: <see cref="TargetUnitId"/>, except when the shot was redirected to an enemy standing first in the line (a beam breaks when its shooter takes another target).</summary>
    public int AimTargetId { get; init; }
    public required WeaponStats Weapon { get; init; }
    /// <summary>How the shot flies (the weapon's at launch; <see cref="ShotFlight.Legacy"/> for snapshots before version 9).</summary>
    public ShotFlight Flight { get; init; }
    /// <summary>Aim point on the ground; guided shots move it with their target.</summary>
    public FixVec2 Target { get; internal set; }
    /// <summary>Height of the aim point above sea level in cells (the flights in space aim at it).</summary>
    public Fix TargetHeight { get; internal set; }
    public FixVec2 Position { get; internal set; }
    /// <summary>Height above sea level in cells (not used by legacy shots).</summary>
    public Fix Height { get; internal set; }
    /// <summary>Velocity per tick in cells: on the ground plane and up.</summary>
    public FixVec2 Velocity { get; internal set; }
    public Fix VelocityUp { get; internal set; }
    /// <summary>Heading and pitch of rockets and grenades (binary angles, 65536 a turn; the original keeps 256 steps with a fraction).</summary>
    public int Yaw { get; internal set; }
    public int Pitch { get; internal set; }
    /// <summary>The pitch change per tick of an arc (binary-angle units, signed).</summary>
    public int PitchStep { get; internal set; }
    /// <summary>Ticks left before the shot explodes where it is (the original's missile lifetime, 0x45C430); beams: ticks left of the beam.</summary>
    public int TicksLeft { get; internal set; }
    /// <summary>Ticks flown or the beam has lasted.</summary>
    public int Age { get; internal set; }
    /// <summary>Phase of a multi-phase flight (rockets: turning, on the line, past the aim; ballistic: climb, hidden, dive).</summary>
    public byte Phase { get; internal set; }
    /// <summary>Ticks until a guided rocket takes its target's aim point again (0: unguided, or its target is gone and it flies on unguided).</summary>
    public int GuidanceTicks { get; internal set; }
    /// <summary>Ticks left in the current phase or until the next guidance look.</summary>
    public int PhaseTicks { get; internal set; }
    /// <summary>Layer the shot flies on (0 surface, 1 underground); it only hits units on that layer.</summary>
    public int Layer { get; init; }
    /// <summary>Barrels fired together in this shot (<see cref="WeaponStats.Projectiles"/>): the hit deals this many times the damage.</summary>
    public int Count { get; init; } = 1;
    /// <summary>Damage per projectile (the weapon's, or that of the best ammunition its owner has researched).</summary>
    public int Damage { get; init; }
    /// <summary>Damage a beam has dealt so far (per projectile).</summary>
    public int Dealt { get; internal set; }
    /// <summary>Blast radius in cells (the ammunition's HitRange; zero: a direct hit).</summary>
    public Fix AreaRadius { get; init; }
    /// <summary>Legacy flight: follows its target.</summary>
    public bool Homing { get; init; }
    /// <summary>The shooter's type at launch (the snapshot finds the weapon again by it, also after a refit or the shooter's death).</summary>
    public string ShooterType { get; init; } = "";
    /// <summary>Where a ballistic shot started (over the ground and its height); its path is a function of the ticks flown.</summary>
    public FixVec2 Origin { get; init; }
    public Fix OriginHeight { get; init; }
    /// <summary>A ballistic shot's path (built at launch and again when restored).</summary>
    public BallisticPath Path { get; internal set; }
    /// <summary>An unguided rocket on its line: ground distance left to the aim point.</summary>
    public Fix Remaining { get; internal set; }
    /// <summary>Near the ground or objects: the collision test runs every tick (the original's flag +308).</summary>
    public bool Near { get; internal set; }
    /// <summary>Height of the aim point above the ground (the target's hit-target marker; presentation of the hit only).</summary>
    public Fix AimHeight { get; init; }
    /// <summary>The units an area wave has struck (each is struck once as the wave passes it); allocated when the wave starts, null before.</summary>
    public List<int>? Struck { get; internal set; }
}
