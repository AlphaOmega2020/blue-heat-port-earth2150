using Earth2150.Simulation.Units;

namespace Earth2150.UI;

/// <summary>
/// Power on the building panel (Simulation.SimWorld.Power): a building without power says so with the original's
/// "Keine Energie" (translateBuildingNoPower), one switched off "Strom: aus" (translateBuildingPowerOffShort); a building
/// in a network shows "Netzwerk: %d/%d" (the original's translateBuildingPowerPlantNetworkLong, which its 2.8.7 code no
/// longer shows): what the network uses of what it has.
/// </summary>
public partial class HudSelectionPanel
{
    /// <summary>"   ·   Keine Energie" or "   ·   Strom: aus" for a building that needs power and has none; else "".</summary>
    private static string PowerNote(Unit u)
    {
        if (u.Stats.Structure is not { PowerNeeded: > 0 } || u.HasPower)
            return "";
        return "   ·   " + (u.PowerOff
            ? Menu.MenuText.T("translateBuildingPowerOffShort", "Strom: aus")
            : Menu.MenuText.T("translateBuildingNoPower", "Keine Energie"));
    }

    /// <summary>"   ·   Netzwerk: 350/600" for a building in a power network; else "".</summary>
    private string NetworkNote(Unit u) =>
        u.PowerNetwork != 0 && Hud.World.PowerBalance(u.PowerNetwork) is { } net
            ? "   ·   " + Original("translateBuildingPowerPlantNetworkLong", "Netzwerk: %d/%d", net.Consumption + net.Charge, net.Production + net.Discharge)
            : "";
}
