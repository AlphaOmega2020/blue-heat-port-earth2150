using Earth2150.Simulation;
using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Units;

namespace Earth2150.UI;

/// <summary>
/// Weapon damage the way the original shows it (designer "Schaden: %d", unit info "SCHAD: %d"): per second, all barrels
/// of a shot together, with the best ammunition the player has researched; artillery with one round shows one shot
/// (<see cref="CombatMath.RatedDamage"/>). Armour and shields are left out, as in the original.
/// </summary>
public static class WeaponRating
{
    /// <summary>Rated damage of one weapon for <paramref name="player"/>.</summary>
    public static int Damage(SimWorld world, int player, WeaponStats weapon) =>
        CombatMath.RatedDamage(weapon, world.AmmoFor(player, weapon).Damage);

    /// <summary>Sum over a design's weapons (the original adds up every mounted weapon).</summary>
    public static int Total(SimWorld world, int player, IEnumerable<WeaponStats> weapons) => weapons.Sum(w => Damage(world, player, w));
}
