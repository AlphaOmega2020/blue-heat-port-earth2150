using Earth2150.Simulation.Units;

namespace Earth2150.Simulation.Combat;

/// <summary>
/// Pure helpers that follow the simulation's weapon rules, for AI design valuation and balance reports (no state).
/// </summary>
public static class CombatMath
{
    /// <summary>
    /// Raw damage one weapon deals in <paramref name="ticks"/> ticks of uninterrupted fire at a target always in range
    /// that stands still, the weapon aimed from the start (every projectile hits; armour, shields and the target's
    /// resistances ignored). Mirrors <see cref="SimWorld"/>'s cooldown, magazine, battery and pace rules (the look every
    /// <see cref="WeaponStats.RecheckTicks"/> ticks, whole salvos, a held beam: <see cref="WeaponPace"/>), starting with a
    /// full magazine or battery. Experience is left out. An ammunition weapon counts as refilled after its
    /// <see cref="WeaponStats.ReloadDelay"/> (the port's RulesAdapter.AmmoResupplyTicks, a typical resupply cycle for
    /// valuations), unlike the simulation, where only supply refills it.
    /// </summary>
    public static long DamageOverTicks(WeaponStats weapon, int ticks)
    {
        var state = new WeaponState(weapon) { Aimed = true };
        var beamDelay = WeaponPace.RulesDelay(weapon);
        long damage = 0;
        for (var tick = 0; tick < ticks; tick++)
        {
            if (state.Cooldown > 0)
                state.Cooldown--;
            SimWorld.RechargeWeapon(state);
            if (state.BeamHold > 0 && WeaponPace.StepBeam(state, beamDelay, false))
                continue;
            if (!WeaponPace.Looks(state) || !SimWorld.IsReady(state))
                continue;
            damage += (long)weapon.Damage * SimWorld.ConsumeShot(state);
            WeaponPace.Fired(state, 0);
        }

        return damage;
    }

    /// <summary>Damage per second over the first <paramref name="seconds"/> of uninterrupted fire.</summary>
    public static double DamagePerSecond(WeaponStats weapon, int seconds) =>
        DamageOverTicks(weapon, seconds * SimWorld.TicksPerSecond) / (double)System.Math.Max(seconds, 1);

    /// <summary>
    /// The damage the original shows for a weapon (designer "Schaden", unit info "SCHAD"): damage per projectile times
    /// the projectiles of a shot, per second (× 20 ticks / (ShootDelay + the missile's TimeOfShoot)), except for
    /// single-round ammunition weapons (artillery), which show one shot. Armour, shields and batteries are left out, as
    /// in the original. <paramref name="damagePerProjectile"/> is the owner's current ammunition (SimWorld.AmmoFor).
    /// </summary>
    public static int RatedDamage(WeaponStats weapon, int damagePerProjectile)
    {
        var shot = (long)damagePerProjectile * System.Math.Max(weapon.Projectiles, 1);
        if (weapon.NeedsSupply && weapon.MagazineSize == 1)
            return (int)shot;
        var cycle = weapon.RatedCycle > 0 ? weapon.RatedCycle : weapon.ShootDelay;
        return cycle > 0 ? (int)(shot * SimWorld.TicksPerSecond / cycle) : (int)shot;
    }
}
