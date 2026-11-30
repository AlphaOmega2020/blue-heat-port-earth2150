using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation.Combat;

/// <summary>
/// When a weapon looks for its shot, as the original's weapon object decides it (Earth2150.exe: state byte +0x70, jump
/// table 0x450B1C, per-tick update 0x44F560; docs/formats/PAR.md "Weapon pace"). Every tick the delay counts down and the
/// battery recharges; then the weapon either aims (state 4: it turns to its target every tick, and once it faces it,
/// looks on the next tick, 0x450160), looks for its shot (state 3: only every <see cref="WeaponStats.RecheckTicks"/>
/// ticks, 0x44F6E4/0x44F6FF), or holds a beam (state 5, <see cref="WeaponStats.HoldsBeam"/>). A shot needs the delay run
/// out and charges or rounds for the whole salvo (0x44FD3D); after it the weapon waits for its next look (0x450D41).
/// A repeated attack order on the same target does not wake it (0x44E9DD). Weapons without these rules (hand-made,
/// <see cref="WeaponStats.RecheckTicks"/> 0) look every tick, as the port's weapons did before.
/// </summary>
public static class WeaponPace
{
    /// <summary>Ticks between two looks of an aimed weapon in the original: the wake counter is set to 10 and runs out on the 11th tick.</summary>
    public const int OriginalRecheckTicks = 11;

    /// <summary>
    /// How far the shooter or its target may move after the weapon aimed before it turns again: 64 position units, a
    /// quarter cell (0x44F8BC, 0x44F9B6: along X and the height at 64 or more, along Y above 64).
    /// </summary>
    public static readonly Fix MoveTolerance = Fix.FromRatio(1, 4);

    /// <summary>
    /// <see cref="WeaponState.BeamTargetId"/> mark (the port's own bookkeeping, not read from the executable): the held beam was cut
    /// after the weapon's update of its tick (in the projectile phase), so the weapon notices it a tick late and subtracts the
    /// full remaining hold to make up for it.
    /// </summary>
    public const int BeamCutLate = -1;

    /// <summary>
    /// <see cref="WeaponState.BeamTargetId"/> mark (the port's own bookkeeping, not read from the executable): the held beam was cut
    /// before the weapon's update of its tick (by a command or a transfer), so the weapon notices it in its own tick and
    /// subtracts one tick less.
    /// </summary>
    public const int BeamCutEarly = -2;

    /// <summary>
    /// The <see cref="WeaponState.AimedAt"/> key of a ground point (negative, apart from units' ids): X and Y (15 bits each, the
    /// map's cells) and the layer (0 surface, 1 tunnel), so the same coordinates on the other layer are another point.
    /// </summary>
    public static int PointKey(int x, int y, int layer) => ~((x & 0x7FFF) | (y & 0x7FFF) << 15 | (layer & 1) << 30);

    /// <summary>
    /// The delay the rules give a weapon after its held beam (the raw ShootDelay; the port's <see cref="WeaponStats.ShootDelay"/>
    /// keeps max(ShootDelay, TimeOfShoot, 5) for what rates weapons).
    /// </summary>
    public static int RulesDelay(WeaponStats weapon) => weapon.BaseShootDelay >= 0 ? weapon.BaseShootDelay : weapon.ShootDelay;

    /// <summary>
    /// Ticks between two shots of a weapon at a target standing still: the wait of its delay rounded up to its looks (the
    /// charge is taken on the next look), and a held beam on top of it. Without the original's pace, its shoot delay.
    /// </summary>
    public static int IntervalAtStillTarget(WeaponStats weapon)
    {
        // The port's anti-missile loop fires by its cooldown alone until #84 brings the original's look and beam to it.
        if (weapon.RecheckTicks <= 1 || weapon.AntiMissile)
            return weapon.ShootDelay;
        // A beam weapon starts its delay at the hold's end from the rules' value (RulesDelay); the others are fired by the port's
        // ShootDelay = max(ShootDelay, TimeOfShoot, 5). No shipped weapon without a beam has TimeOfShoot > 0, so the two agree there.
        var delay = weapon.HoldsBeam ? RulesDelay(weapon) : weapon.ShootDelay;
        var looks = System.Math.Max(1, (delay + weapon.RecheckTicks - 1) / weapon.RecheckTicks);
        return weapon.RecheckTicks * looks + (weapon.HoldsBeam ? System.Math.Max(weapon.BeamTicks, 0) + 1 : 0);
    }

    /// <summary>Neither aiming at anything nor holding a beam: what is saved and hashed of the pace then is nothing at all.</summary>
    internal static bool AtRest(WeaponState weapon) =>
        weapon is { Wake: 0, Aimed: false, AimedAt: 0, BeamHold: 0, BeamTargetId: 0 } && weapon.AimFromHeight.Raw == 0;

    /// <summary>
    /// A held beam's tick (state 5, 0x4501F2): counts down, and when it has lasted <see cref="WeaponStats.BeamTicks"/> + 1
    /// ticks, starts the delay <paramref name="delay"/> (0x4502A6) and the wait for the next look. A beam broken off
    /// (<paramref name="targetGone"/>: its target is gone, it is out of range or the turret is off its aim, which the original
    /// checks every tick, 0x4505B9-0x4505CB and 0x450609 → 0x45086A) counts as held to the end: the delay less the ticks it
    /// still had (0x4509FB, at least 0), and the weapon aims anew. The executable shows that rule; which tick it reads the counter
    /// on relative to the break, and its object order, are not read. The port's beam projectile finds a break of range, aim or
    /// shooter in the projectile phase, after the weapons, and marks the weapon (<see cref="BeamCutLate"/>), so the weapon notices
    /// it a tick late. A beam cut by a command (a refit, a transfer; <see cref="BeamCutEarly"/>) or a target found dead in the
    /// weapon's own tick is noticed in that tick. The port subtracts one tick less for the latter and the full remaining count
    /// for the former, its own bookkeeping so that both write the same delay (a cut found in the projectile phase writes it a tick later,
    /// so the weapon is free a tick later on the shared tick line: the port's own lag). Returns whether the weapon is busy with its beam this tick.
    /// </summary>
    internal static bool StepBeam(WeaponState weapon, int delay, bool targetGone)
    {
        if (weapon.BeamHold <= 0)
            return false;
        weapon.BeamHold--;
        if (weapon.BeamHold == 0)
        {
            // Set, not raised: the original sets the delay at the hold's end (0x4502A6), as it does on the break-off below. What
            // is pending now is the port's own delay from the shot (max(ShootDelay, TimeOfShoot, 5), possibly before an
            // experience bonus gained during the hold). Under the balance option EnergyAmmoModel "magazine" (no original
            // counterpart) a magazine reload pending from the shot is cut to this delay too.
            weapon.Cooldown = delay;
            weapon.BeamTargetId = 0;
            Sleep(weapon);
            return true;
        }

        if (!targetGone)
            return true;
        // Overwritten as at the hold's end: the delay pending now is the port's own one from the shot, which the original's
        // 0x4509FB replaces with the delay less the ticks the beam still had (the executable shows that much, not which tick it
        // reads the counter on). The two subtractions below are the port's own bookkeeping, not read from the executable. A beam
        // cut in the projectile phase (the mark BeamCutLate) broke one tick before the weapon notices it, so it subtracts the
        // counter after this tick's decrement, BeamHold, in full. A beam found gone in the weapon's own tick (its target dead, or
        // the mark BeamCutEarly of a command that ran before the weapons) subtracts one less, BeamHold - 1: both ways write the same
        // delay for the same break (the late one written a tick later). So every death of the target subtracts the same (one less), whichever unit or projectile
        // killed it; the tick the weapon finds the target dead can differ with the order (an instant shot from a unit earlier in
        // the list kills it in the weapons phase, noticed that tick; the others a tick later); the original's own object order is
        // not read.
        var cut = weapon.BeamTargetId == BeamCutLate;
        weapon.Cooldown = System.Math.Max(delay - (cut ? weapon.BeamHold : weapon.BeamHold - 1), 0);
        weapon.BeamHold = 0;
        weapon.BeamTargetId = 0;
        Unaim(weapon);
        weapon.Wake = 0;
        return true;
    }

    /// <summary>
    /// The weapon turns again (state 4): no longer aimed, and the positions of its last aim are dropped, so that what is
    /// saved and hashed depends on nothing but what still matters.
    /// </summary>
    internal static void Unaim(WeaponState weapon)
    {
        weapon.Aimed = false;
        weapon.AimFrom = FixVec2.Zero;
        weapon.AimFromHeight = Fix.Zero;
        weapon.AimTo = FixVec2.Zero;
        weapon.AimToHeight = Fix.Zero;
    }

    /// <summary>
    /// An aimed weapon's look (state 3, 0x44F6DD): true on the tick it looks for its shot, false while its wake counter
    /// runs. Each look sets the counter again, so the next one comes <see cref="WeaponStats.RecheckTicks"/> ticks later.
    /// </summary>
    internal static bool Looks(WeaponState weapon)
    {
        if (weapon.Stats.RecheckTicks <= 1)
            return true;
        if (weapon.Wake > 0)
        {
            weapon.Wake--;
            return false;
        }

        Sleep(weapon);
        return true;
    }

    /// <summary>
    /// After a shot (0x450B40 → 0x450D41): wait for the next look, and hold the beam of a beam weapon (0x451302) on the unit
    /// the shot was fired at, <paramref name="targetId"/> (0 at a ground point; it may be an enemy in the line of fire
    /// instead of the weapon's own target).
    /// </summary>
    internal static void Fired(WeaponState weapon, int targetId)
    {
        Sleep(weapon);
        if (!weapon.Stats.HoldsBeam)
            return;
        weapon.BeamHold = (int)System.Math.Min((long)System.Math.Max(weapon.Stats.BeamTicks, 0) + 1, int.MaxValue); // no wrap on extreme rules
        weapon.BeamTargetId = targetId;
    }

    /// <summary>The weapon faces its target (state 4 → 3, 0x450160): it looks on the next tick (with the original's pace).</summary>
    public static void Aim(WeaponState weapon, int key, FixVec2 from, Fix fromHeight, FixVec2 to, Fix toHeight)
    {
        weapon.Aimed = true;
        weapon.AimedAt = key;
        weapon.AimFrom = from;
        weapon.AimFromHeight = fromHeight;
        weapon.AimTo = to;
        weapon.AimToHeight = toHeight;
        weapon.Wake = 0;
    }

    /// <summary>Nothing to fire at, or a new target: the weapon aims anew (an attack order sets state 4 with the counter at 0, 0x44CEC9).</summary>
    internal static void Retarget(WeaponState weapon, int key)
    {
        Unaim(weapon);
        weapon.AimedAt = key;
        weapon.Wake = 0;
    }

    /// <summary>
    /// Whether the shooter (its position and height) or the target has moved a quarter cell since the weapon aimed
    /// (0x44F850-0x44FA61). The new positions become the reference only when it has: the original stores them on the far
    /// branches only (0x44FACA), and a smaller move goes on to 0x44FB45 without storing, so slow drift adds up until it counts.
    /// </summary>
    public static bool Moved(WeaponState weapon, FixVec2 from, Fix fromHeight, FixVec2 to, Fix toHeight)
    {
        var moved = Far(from.X - weapon.AimFrom.X, true) || Far(from.Y - weapon.AimFrom.Y, false) || Far(fromHeight - weapon.AimFromHeight, true) ||
                    Far(to.X - weapon.AimTo.X, true) || Far(to.Y - weapon.AimTo.Y, false) || Far(toHeight - weapon.AimToHeight, true);
        if (!moved)
            return false;
        weapon.AimFrom = from;
        weapon.AimFromHeight = fromHeight;
        weapon.AimTo = to;
        weapon.AimToHeight = toHeight;
        return true;
    }

    private static bool Far(Fix delta, bool atTolerance)
    {
        // Overflow-safe: a position restored from a snapshot may lie far enough out that the difference is long.MinValue.
        var raw = delta.Raw;
        var d = Fix.FromRaw(raw == long.MinValue ? long.MaxValue : System.Math.Abs(raw));
        return atTolerance ? d >= MoveTolerance : d > MoveTolerance;
    }

    private static void Sleep(WeaponState weapon) => weapon.Wake = System.Math.Max(weapon.Stats.RecheckTicks - 1, 0);
}
