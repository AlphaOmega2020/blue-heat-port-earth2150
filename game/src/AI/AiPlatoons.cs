using Earth2150.Simulation.Scripting;

namespace Earth2150.AI;

/// <summary>
/// The platoon settings of a computer player's script (SetMaxTankPlatoonSize, SetNumberOfOffensiveTankPlatoons, ... and
/// the helicopter and ship versions) as the native AI uses them. The SDK describes offensive platoons as the ones the AI
/// sends against the enemy base, defensive platoons as the ones that guard the base, and the attack frequency as a
/// limit (an AI short of units holds its attack back). Read from the executable (ECO.md, "Attack routine"): an attack
/// needs the first offensive platoon full, half full with the rush bit, and takes every offensive platoon, with the rush
/// bit the defensive ones too; without offensive platoons no such attack goes out (scripted Attack orders still do).
/// The defensive platoons fill alongside the offensive ones (<see cref="Guard"/>) and otherwise stay home, and
/// production stops when every platoon is full (<see cref="GroundLimit"/>). Since issue #10 the platoons are real
/// simulation platoons (<see cref="AiPlatoonRoster"/> fills them by the rule <see cref="Guard"/> counts, the AI orders
/// them as wholes); the counts here still decide how many units an attack needs and the production limit. Godot-free
/// (linked into the tests).
/// </summary>
public readonly record struct AiPlatoons(int TankSize, int TankOffensive, int TankDefensive, int AirSize, int AirOffensive, int AirDefensive)
{
    /// <summary>The settings of <paramref name="d"/>, or null when it sizes neither tank nor helicopter platoons.</summary>
    public static AiPlatoons? From(AiDirectives? d) =>
        d is { } x && (x.MaxTankPlatoonSize > 0 || x.MaxHelicopterPlatoonSize > 0)
            ? new AiPlatoons(Math.Max(0, x.MaxTankPlatoonSize), Math.Max(0, x.OffensiveTankPlatoons), Math.Max(0, x.DefensiveTankPlatoons),
                Math.Max(0, x.MaxHelicopterPlatoonSize), Math.Max(0, x.OffensiveHelicopterPlatoons), Math.Max(0, x.DefensiveHelicopterPlatoons))
            : null;

    /// <summary>
    /// Units an attack needs at least: the first offensive platoon full (a tank platoon, else a helicopter platoon), half
    /// full with the rush bit, as the original's attack routine checks.
    /// </summary>
    public int MinWave(bool rush = false)
    {
        var size = TankOffensive > 0 && TankSize > 0 ? TankSize : AirOffensive > 0 ? AirSize : 0;
        return rush ? Math.Max(Math.Min(size, 1), size / 2) : size;
    }

    /// <summary>Units an attack takes at most: every offensive platoon. Reached, the attack goes whatever the defence.</summary>
    public int MaxWave => TankSize * TankOffensive + AirSize * AirOffensive;

    /// <summary>Whether the platoons allow attack waves (raids and naval strikes have their own conditions).</summary>
    public bool Offence => MaxWave > 0 && MinWave() > 0;

    /// <summary>Ground and hover units kept home (the defensive tank platoons).</summary>
    public int GroundGuard => TankSize * TankDefensive;

    /// <summary>Aircraft kept home (the defensive helicopter platoons).</summary>
    public int AirGuard => AirSize * AirDefensive;

    /// <summary>
    /// Ground and hover units the AI builds at most: every tank platoon full. The original's production queues units
    /// only to fill its platoons (its production routine sums the free places of the offensive and defensive platoons),
    /// so a full set of platoons means no more units, whatever the money.
    /// </summary>
    public int GroundLimit => TankSize * (TankOffensive + TankDefensive);

    /// <summary>Aircraft the AI builds at most: every helicopter platoon full.</summary>
    public int AirLimit => AirSize * (AirOffensive + AirDefensive);

    /// <summary>
    /// Units of one kind (ground or air) out of <paramref name="units"/> that sit in defensive platoons and stay home.
    /// As the original assigns a new unit (its platoon routine in the executable): platoons fill one at a time, and the
    /// unit joins whichever of the open offensive and defensive platoon has fewer members, the defensive one on a tie.
    /// A newly started defensive platoon is empty, so it wins against a partly filled offensive one: the defensive platoons
    /// fill first more often than not (skirmish Hard: 12 of the first 17 units, Normal 8 of 11, Easy 9 of 11).
    /// </summary>
    public int Guard(int units, bool air)
    {
        var (size, offensive, defensive) = air ? (AirSize, AirOffensive, AirDefensive) : (TankSize, TankOffensive, TankDefensive);
        if (size <= 0 || defensive <= 0 || units <= 0)
            return 0;
        int off = 0, offFill = 0, def = 0, defFill = 0, guard = 0;
        for (var i = 0; i < units; i++)
        {
            var offOpen = off < offensive;
            var defOpen = def < defensive;
            if (!offOpen && !defOpen)
                break; // every platoon full: the rest belongs to none (the original builds no more)
            if (defOpen && (!offOpen || offFill >= defFill))
            {
                guard++;
                if (++defFill == size)
                    (def, defFill) = (def + 1, 0);
            }
            else if (++offFill == size)
            {
                (off, offFill) = (off + 1, 0);
            }
        }

        return guard;
    }
}

/// <summary>The ship platoon settings: the navy's size, the ready ships that start a strike and whether it attacks at all.</summary>
public readonly record struct AiFleet(int Size, int Offensive, int Defensive)
{
    /// <summary>The ship settings of <paramref name="d"/>, or null when it does not size ship platoons.</summary>
    public static AiFleet? From(AiDirectives? d) =>
        d is { MaxShipPlatoonSize: > 0 } x ? new AiFleet(x.MaxShipPlatoonSize, Math.Max(0, x.OffensiveShipPlatoons), Math.Max(0, x.DefensiveShipPlatoons)) : null;

    /// <summary>Ships to keep: every platoon full.</summary>
    public int Ships => Size * (Offensive + Defensive);

    /// <summary>Ships a strike needs: one platoon.</summary>
    public int Group => Size;

    public bool Strikes => Offensive > 0;
}
