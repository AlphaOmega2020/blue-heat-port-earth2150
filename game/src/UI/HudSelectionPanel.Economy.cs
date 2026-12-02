using System.Text.RegularExpressions;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using EarthTool.PAR.Models;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Building information as the original's panel shows it (texts from the install's language.lan via MenuText.T): the
/// self-destruction countdown, the military unit limit left in weapons factories ("CR für Einheiten"), the resources
/// left around mines ("%d Rohstoffe", "Mine erschöpft"), what refineries still hold ("Container übrig",
/// "Verbleibende Rohstoffe"), power plants with their solar cells or reactors, add-ons and batteries.
/// </summary>
public partial class HudSelectionPanel
{
    private static readonly Regex Markup = new("<[^>]*>", RegexOptions.Compiled);

    /// <summary>An original text with one %d filled in (format codes and the .lan colour tags removed).</summary>
    private static string Original(string id, string fallback, int value) =>
        Markup.Replace(Menu.MenuText.T(id, fallback, raw: true), "").Replace("%%", "%").Replace("%d", HudStyle.Number(value)).Trim();

    private static string Original(string id, string fallback, int a, int b)
    {
        var text = Markup.Replace(Menu.MenuText.T(id, fallback, raw: true), "").Replace("%%", "%");
        var first = text.IndexOf("%d", StringComparison.Ordinal);
        if (first >= 0)
            text = text[..first] + a + text[(first + 2)..];
        return text.Replace("%d", b.ToString()).Trim();
    }

    /// <summary>"Selbstzerstörung: 7s" while a building counts down.</summary>
    private static string SelfDestructText(Unit u) =>
        Menu.MenuText.T("translateCommandAutodestructionDescription", "Selbstzerstörung") + ": " +
        Original("translateBuildingAutodestructionProgress", "%ds", (u.SelfDestructTicks + SimWorld.TicksPerSecond - 1) / SimWorld.TicksPerSecond);

    /// <summary>
    /// "   ·   CR für Einheiten: 12.000" for weapons factories while the original's unit limit applies (the original shows it
    /// in factories, shipyards and the LC base, not in the ED/UCS base that builds civilian vehicles), else "".
    /// </summary>
    private string LimitNote(Unit factory) =>
        Hud.World.MilitaryLimitLeft(factory.Owner) is { } left && HudCatalog.BuildingType(factory.TypeId) != "Base"
            ? "   ·   " + Original("translateBuildingUnitsLimitLeftLong", "CR für Einheiten: %d", left)
            : "";

    /// <summary>The original's notice when a factory waits for the unit limit ("Einheitenlimit erreicht!").</summary>
    private static string LimitReachedText => Markup.Replace(Menu.MenuText.T("translateUnitLimitReached", "Einheitenlimit erreicht", raw: true), "").Trim();

    /// <summary>
    /// Credits the ore around a mine or LC mining refinery still makes ("%d Rohstoffe"), or "Mine erschöpft". The original
    /// (Earth2150.exe 0x423620) sums the ore of the 7 × 7 cells around the building and counts whole containers, the last
    /// one rounded up, at the container's price; the same for mines, recyclers and mining refineries.
    /// </summary>
    private string OreLeftText(Unit building)
    {
        var (x, y) = building.Position.Cell;
        var world = Hud.World;
        var resources = world.Resources;
        var ore = MineCatchment.Ore((cx, cy) => resources[cx, cy], x, y, resources.Width, resources.Height);
        var perContainer = Math.Max(world.OreTakenPerContainer, 1);
        var credits = ore <= 0 ? 0 : (int)Math.Min(int.MaxValue, ((long)ore + perContainer - 1) / perContainer * SimWorld.CreditsPerContainer);
        return credits > 0
            ? Original("translateBuildingMineMoneyLeftLong", "%d Rohstoffe", credits)
            : Menu.MenuText.T("translateBuildingMineExploitedLong", "Mine erschöpft");
    }

    /// <summary>
    /// What a refinery still holds: containers to smelt where they are delivered as containers (ED, "Container übrig"),
    /// otherwise the credits they will make (UCS harvesters pour ore in, "Verbleibende Rohstoffe").
    /// </summary>
    private static string RefineryText(Unit refinery) =>
        TakesContainers(refinery.TypeId)
            ? Original("translateBuildingRafineryContainersLong", "Container übrig: %d", refinery.Containers)
            : Original("translateBuildingRafineryResourcesLong", "Verbleibende Rohstoffe: %d", refinery.Containers * SimWorld.CreditsPerContainer);

    /// <summary>The rules' ResourceInputOutput has a container input or output (Earth2150.exe 0x4DC4E1: flags 0x1 | 0x10).</summary>
    private static bool TakesContainers(string type) =>
        GameAssets.Rules.Find(type.Split('#')[0].Trim())?.Model is not Building b || b.ResourceInputOutput.ToString().Contains("Container", StringComparison.Ordinal);

    /// <summary>
    /// Power plants as the original's panel shows them (0x4DEC97-0x4DF54C): their output with their add-ons ("Energie:
    /// %d"), the add-on count ("Solarz.: 3/10", "Reaktoren: 2/4") and their network's "Verfügbar: %d" (production and
    /// battery output) and "Verbrauch: %d" (consumption and battery charging).
    /// </summary>
    private (string Text, Color Color) PlantStatus(Unit plant, StructureStats s)
    {
        var text = Original("translateBuildingPowerPlantPowerShort", "Energie: %d", Hud.World.PlantOutput(plant));
        if (Hud.World.PowerBalance(plant.PowerNetwork) is { } net)
        {
            text += "   ·   " + Original("translateBuildingPowerPlantAvailableLong", "Verfügbar: %d", net.Production + net.Discharge) +
                    "   ·   " + Original("translateBuildingPowerPlantNeededLong", "Verbrauch: %d", net.Consumption + net.Charge);
        }
        if (s.AddOn is { } addOn && s.MaxAddOns > 0)
        {
            var count = Hud.World.AddOnsOf(plant).Count();
            var addOns = HudCatalog.BuildingType(addOn) == "SolarBattery"
                ? Original("translateBuildingSolarBatteryLong", "Solarzellen: %d/%d", count, s.MaxAddOns)
                : Original("translateBuildingPowerPlantGeneratorLong", "Reaktoren: %d/%d", count, s.MaxAddOns);
            text += "   ·   " + addOns;
        }

        return (text, HudStyle.Power);
    }

    // The add-on's "Strom: %d", formatted once per power value: the status runs on every HUD update (all night long for a solar
    // cell at 0), and the format is a Regex replace and string building. A language change rebuilds the panels (GameHud.OnBindingsChanged
    // on UiText.Changed), so a panel never outlives the language its text is in.
    private int _addOnPowerValue = int.MinValue;
    private string _addOnPowerText = "";

    private string AddOnPowerText(int power)
    {
        if (power != _addOnPowerValue)
        {
            _addOnPowerText = Original("translateBuildingGeneratorPowerLong", "Strom: %d", power);
            _addOnPowerValue = power;
        }

        return _addOnPowerText;
    }

    /// <summary>Add-ons (solar cells, reactors) and batteries; null for other buildings.</summary>
    private (string Text, Color Color)? AddOnStatus(Unit u, StructureStats s)
    {
        if (s.BatteryCapacity > 0)
        {
            var percent = (int)((long)u.StoredEnergy * 100 / Math.Max(Hud.World.BatteryCapacityOf(s), 1)); // the capacity at the set length of day
            var text = Original("translateBuildingAccumulatorEnergyLong", "%d%% aufgeladen", percent);
            if (u.BatteryFlow > 0)
                text += "   ·   " + Menu.MenuText.T("translateBuildingAccumulatorChargingLong", "Status: lade auf...");
            else if (u.BatteryFlow < 0)
                text += "   ·   " + Menu.MenuText.T("translateBuildingAccumulatorDischargingLong", "Status: entladen...");
            return (text, HudStyle.Power);
        }

        if (!s.IsAddOn)
            return null;
        // A solar cell on its finished plant shows its power at night too (0 by the solar clock, SimWorld.SolarDaylight).
        if (Hud.World.PowerOutput(u) is var power && (power > 0 ||
                                                      (s.Solar && u.AddOnOf != 0 && Hud.World.Find(u.AddOnOf) is { IsAlive: true, UnderConstruction: false })))
            return (AddOnPowerText(power), HudStyle.Power);
        return (u.AddOnOf == 0 || Hud.World.Find(u.AddOnOf) is not { IsAlive: true } ? UiText.L("Ohne Kraftwerk – liefert keinen Strom") : UiText.L("Bereit"), HudStyle.TextDim);
    }
}
