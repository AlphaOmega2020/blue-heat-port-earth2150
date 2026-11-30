namespace Earth2150.Simulation.Units;

/// <summary>
/// How a weapon's shot flies and hits, after the original's missile types (Earth2150.exe 0x49BDA0 picks a missile's
/// tick by its Type; docs/formats/PAR.md "Projectile flight"). The rules adapter maps the Type to it.
/// </summary>
public enum ShotFlight : byte
{
    /// <summary>The port's earlier flight: straight to the aim point at <see cref="WeaponStats.ProjectileSpeed"/>, a hit within half a cell (hand-made weapons, snapshots before version 9).</summary>
    Legacy,
    /// <summary>Bullets and shells (types 4, 5): the traced line hits in the firing tick.</summary>
    Instant,
    /// <summary>Lasers, electro bolts (types 1, 3): a beam that deals its damage in parts while it lasts.</summary>
    Beam,
    /// <summary>Rockets (type 6): leave along the barrel, turn towards the aim, guided ones re-aim every few ticks.</summary>
    Rocket,
    /// <summary>Grenades (type 10): a high arc to the aim point.</summary>
    Grenade,
    /// <summary>Ion and plasma balls (types 12, 13): a straight line in space at constant speed.</summary>
    Straight,
    /// <summary>Artillery shells and the plasma blast (types 7, 14): climb, wait hidden, dive.</summary>
    Ballistic,
    /// <summary>Bombs (type 11): fall straight down.</summary>
    Bomb,
    /// <summary>Sonic waves (type 8): an area hit around the barrel.</summary>
    Sonic,
}
