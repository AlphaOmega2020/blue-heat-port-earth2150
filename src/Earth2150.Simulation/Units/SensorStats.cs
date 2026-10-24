namespace Earth2150.Simulation.Units;

/// <summary>
/// The look-around equipment an entity carries besides banners, regenerators and shield chargers (the original's
/// OmnidirectionalEquipment with LookRoundTypeMask bit 2, 4 or 8; see SimWorld.Stealth). Each reach is the
/// equipment's LookRoundRange in blocks of 4 × 4 cells (<see cref="SimWorld.InBlockDisc"/>); 0 = not carried.
/// </summary>
/// <param name="DetectRange">
/// Bit 2 "radar": radars (EDRADAR1-3 on the ED radar EDBRA, 3/4/5), the UCS radar UCSRADAR1 (1), the LC detector
/// LCSOB1/2 (1/2) and the ED screamer (1/2/3). Every other player's entity in reach counts as seen by the carrier's
/// owner and allies, hidden or not.
/// </param>
/// <param name="JamRange">
/// Bit 4 "screamer": the ED screamer EDSCREAMER1-3 (Geräuschgenerator). Enemy vehicles in reach take no orders.
/// </param>
/// <param name="ShadowRange">
/// Bit 8 "shadow": the UCS shadow generators UCSSHADOW1-3 (on the ShadowTower UCSBSH) and UCSWSH1-3 (on units). The
/// carrier's own and allied vehicles in reach are hidden from everybody else.
/// </param>
public sealed record SensorStats(int DetectRange, int JamRange, int ShadowRange)
{
    /// <summary>The original's LookRoundTypeMask bits.</summary>
    public const int DetectBit = 2, JamBit = 4, ShadowBit = 8;

    /// <summary>The roles of one piece of equipment (its mask and range), or null when it has none of them.</summary>
    public static SensorStats? Of(int lookRoundTypeMask, int lookRoundRange)
    {
        var range = System.Math.Max(lookRoundRange, 0);
        if (range == 0 || (lookRoundTypeMask & (DetectBit | JamBit | ShadowBit)) == 0)
            return null;
        return new SensorStats((lookRoundTypeMask & DetectBit) != 0 ? range : 0, (lookRoundTypeMask & JamBit) != 0 ? range : 0,
            (lookRoundTypeMask & ShadowBit) != 0 ? range : 0);
    }

    /// <summary>Two sets of equipment on one entity: the longer reach of each role.</summary>
    public static SensorStats? Combine(SensorStats? a, SensorStats? b) =>
        a == null ? b : b == null ? a
            : new SensorStats(System.Math.Max(a.DetectRange, b.DetectRange), System.Math.Max(a.JamRange, b.JamRange),
                System.Math.Max(a.ShadowRange, b.ShadowRange));
}
