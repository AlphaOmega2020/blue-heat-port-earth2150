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

    /// <summary>The <see cref="WeaponState.AimedAt"/> key of a ground point (negative, apart from units' ids).</summary>
    public static int PointKey(int x, int y) => ~((x & 0x7FFF) | (y & 0xFFFF) << 15);

    /// <summary>
    /// The delay the rules give a weapon after its held beam (the raw ShootDelay; the port's <see cref="WeaponStats.ShootDelay"/>
    /// keeps max(ShootDelay, TimeOfShoot, 5) for what rates weapons).
    /// </summary>
    public static int RulesDelay(WeaponStats weapon) => weapon.BaseShootDelay >= 0 ? weapon.BaseShootDelay : weapon.ShootDelay;

    /// <summary>
    /// A held beam's tick (state 5, 0x4501F2): counts down, and when it has lasted <see cref="WeaponStats.BeamTicks"/>
    /// ticks, starts the delay <paramref name="delay"/> (0x4502A6) and the wait for the next look. A beam broken off because
    /// its target is gone (<paramref name="targetGone"/>) counts as held to the end: the delay less the ticks it still had
    /// (0x4509FB, at least 0), and the weapon aims anew. Returns whether the weapon is busy with its beam this tick.
    /// </summary>
    internal static bool StepBeam(WeaponState weapon, int delay, bool targetGone)
    {
        if (weapon.BeamHold <= 0)
            return false;
        weapon.BeamHold--;
        if (weapon.BeamHold == 0)
        {
            weapon.Cooldown = delay;
            Sleep(weapon);
            return true;
        }

        if (!targetGone)
            return true;
        weapon.Cooldown = System.Math.Max(delay - (weapon.BeamHold - 1), 0);
        weapon.BeamHold = 0;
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

    /// <summary>After a shot (0x450B40 → 0x450D41): wait for the next look, and hold the beam of a beam weapon (0x451302).</summary>
    internal static void Fired(WeaponState weapon)
    {
        Sleep(weapon);
        if (weapon.Stats.HoldsBeam)
            weapon.BeamHold = System.Math.Max(weapon.Stats.BeamTicks, 0) + 1;
    }

    /// <summary>The weapon faces its target (state 4 → 3, 0x450160): it looks on the next tick (with the original's pace).</summary>
    public static void Aim(WeaponState weapon, int key, FixVec2 from, FixVec2 to, Fix toHeight)
    {
        weapon.Aimed = true;
        weapon.AimedAt = key;
        weapon.AimFrom = from;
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
    /// Whether the shooter or the target has moved a quarter cell since the weapon aimed (0x44F850-0x44FA61); the new
    /// positions become the reference either way (0x44FACA), as the original stores them before it decides to turn.
    /// </summary>
    public static bool Moved(WeaponState weapon, FixVec2 from, FixVec2 to, Fix toHeight)
    {
        var moved = Far(from.X - weapon.AimFrom.X, true) || Far(from.Y - weapon.AimFrom.Y, false) ||
                    Far(to.X - weapon.AimTo.X, true) || Far(to.Y - weapon.AimTo.Y, false) || Far(toHeight - weapon.AimToHeight, true);
        if (!moved)
            return false;
        weapon.AimFrom = from;
        weapon.AimTo = to;
        weapon.AimToHeight = toHeight;
        return true;
    }

    private static bool Far(Fix delta, bool atTolerance)
    {
        var d = Fix.FromRaw(System.Math.Abs(delta.Raw));
        return atTolerance ? d >= MoveTolerance : d > MoveTolerance;
    }

    private static void Sleep(WeaponState weapon) => weapon.Wake = System.Math.Max(weapon.Stats.RecheckTicks - 1, 0);
}
