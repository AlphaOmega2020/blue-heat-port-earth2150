using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The buildings' share of the units' commands, as the original's building buttons have them (Earth2150.exe 0x434B30; its
/// command handler 0x424100): "Angreifen" for armed towers (command 8, a target unit; the original hands it to each cannon),
/// "Munition anfordern" (0x1A), "Licht" (0x2C), the destination of factories, supply centres, teleporters and tunnel
/// entrances (0xFB with cell and layer) and "Zielort zeigen" (the interface's 0x90, 0x485A20: the first selected building's
/// point). The predicates run every frame for the command card: indexed loops over the selection, no lists.
/// </summary>
public partial class GameHud
{
    /// <summary>
    /// Whether the selection holds an own finished building with a weapon that picks units (ReachWeapon: not the silo's
    /// manually fired missile, not the anti-missile guns): it can be ordered to attack a unit. Walls, bridges and works sites have none.
    /// </summary>
    public static bool HasArmedBuilding(HudSelection s)
    {
        var units = s.Units;
        for (var i = 0; i < units.Count; i++)
        {
            if (IsArmedBuilding(units[i]))
                return true;
        }

        return false;
    }

    internal static bool IsArmedBuilding(Unit u) => u is { IsStructure: true, UnderConstruction: false } && u.Stats.Works == WorksKind.None && u.Stats.ReachWeapon != null;

    /// <summary>Whether the selection holds an own finished building with an ammunition weapon (its supply request, SimWorld.Support).</summary>
    public static bool HasAmmoBuilding(HudSelection s)
    {
        var units = s.Units;
        for (var i = 0; i < units.Count; i++)
        {
            if (IsAmmoBuilding(units[i]))
                return true;
        }

        return false;
    }

    private static bool IsAmmoBuilding(Unit u) => u is { IsStructure: true, UnderConstruction: false } && SimWorld.AmmoOf(u).Max > 0;

    /// <summary>A finished teleporter or tunnel entrance: units that come out of it drive on to its point (SimWorld.Teleport).</summary>
    public static bool IsPassage(Unit u) =>
        u is { IsStructure: true, UnderConstruction: false } && u.Stats.Structure?.Role is StructureRole.Teleporter or StructureRole.TunnelEntrance;

    /// <summary>Whether the selection holds a finished teleporter or tunnel entrance.</summary>
    public static bool HasPassage(HudSelection s)
    {
        var units = s.Units;
        for (var i = 0; i < units.Count; i++)
        {
            if (IsPassage(units[i]))
                return true;
        }

        return false;
    }

    /// <summary>Whether the selection holds an own finished building of the role.</summary>
    public static bool HasRole(HudSelection s, StructureRole role)
    {
        var units = s.Units;
        for (var i = 0; i < units.Count; i++)
        {
            if (units[i] is { IsStructure: true, UnderConstruction: false } u && u.Stats.Structure?.Role == role)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the selection holds a refinery or an LC mining refinery (recycler): the original shows "Credits an Verbündete" on them
    /// (its interface's 0x8F, 0x4858A0, opens the dialog whatever is selected).
    /// </summary>
    public static bool HasRefinery(HudSelection s) => HasRole(s, StructureRole.Refinery) || HasRole(s, StructureRole.MiningRefinery);

    /// <summary>Whether the selection holds a building with a destination ("Zielort"): a factory, supply centre, teleporter or tunnel entrance.</summary>
    public static bool HasDestination(HudSelection s) => s.Factories.Count > 0 || s.SupplyCentres.Count > 0 || HasPassage(s);

    /// <summary>
    /// The first building with a destination in the selection, in its order, as the original's "Zielort zeigen" takes the first
    /// selected building of those types (0x485A20).
    /// </summary>
    private static Unit? FirstDestinationBuilding(HudSelection s)
    {
        var units = s.Units;
        for (var i = 0; i < units.Count; i++)
        {
            var u = units[i];
            if (HudCatalog.IsFactory(u) || IsPassage(u) || IsSupplyCentre(u))
                return u;
        }

        return null;
    }

    private static bool IsSupplyCentre(Unit u) => u is { UnderConstruction: false } && u.Stats.Structure?.Role == StructureRole.SupplyCenter;

    /// <summary>
    /// Whether "Zielort zeigen" goes to a supply centre's place: the card's "Zeigen" (the supply transporters' place) shows only then,
    /// so its caption names the building the command acts on.
    /// </summary>
    public static bool ShowsSupplyCentre(HudSelection s) => FirstDestinationBuilding(s) is { } building && IsSupplyCentre(building);

    /// <summary>
    /// "Zielort zeigen" (translateShortcutShowAssemblyPoint): the camera to the first selected building's destination. A supply
    /// centre always has one (SimWorld.SupplyAssemblyOf); a factory, teleporter or tunnel entrance only once it was set: the
    /// original's default point (0x41B520) is not kept [port].
    /// </summary>
    public void ShowAssemblyPoint()
    {
        if (FirstDestinationBuilding(Current) is not { } building)
            return;
        if (IsSupplyCentre(building))
        {
            var (sx, sy) = World.SupplyAssemblyOf(building);
            ShowPoint(sx, sy, building.Layer);
            return;
        }

        if (building.RallyPoint is not { } point)
        {
            Toast(UiText.L("Kein Zielort festgelegt"), HudStyle.TextDim);
            return;
        }

        ShowPoint(point.X, point.Y, building.RallyLayer);
    }

    private void ShowPoint(int x, int y, int layer)
    {
        if (layer != LayerView.ActiveLayer)
            LayerView.Active?.RequestLayer(layer);
        Camera.LookAtPoint(View.ToWorld(FixVec2.CellCenter(x, y), layer, 0f), instant: false);
        PlayClick();
    }

    /// <summary>The add-on building type the card offers for the selection ("Solarzelle", "Atomreaktor", "Silo hinzu", "Kanone hinzu"), or null.</summary>
    public string? OfferedAddOn(HudSelection s)
    {
        foreach (var type in AddOnTypes)
        {
            if (AddOnMaster(s, type) != null)
                return type;
        }

        return null;
    }

    /// <summary>The add-on building types in the card's order of slot 2.</summary>
    private static readonly string[] AddOnTypes = ["SolarBattery", "Generator", "Silos", "PlasmaCannon"];

    /// <summary>"Anbau" (the original's B, translateShortcutUpgrade): places the add-on the card offers.</summary>
    public void BeginOfferedAddOn()
    {
        if (OfferedAddOn(Current) is { } type)
            BeginAddOn(type);
    }

    /// <summary>"Munition anfordern" for buildings (GameHud.Support.RequestSupply): every selected own building whose ammunition weapons are not full.</summary>
    private void AddAmmoBuildings(List<int> ids)
    {
        foreach (var u in Current.Units)
        {
            if (IsAmmoBuilding(u) && SimWorld.NeedsAmmo(u))
                ids.Add(u.Id);
        }
    }

    /// <summary>The building keys: the add-on (Shift+B), the super weapon's shot (Ctrl+X), show destination (Shift+V).</summary>
    private bool HandleBuildingKey(InputEventKey key)
    {
        if (InputBindings.Is(KeyActions.AddOn, key) && OfferedAddOn(Current) != null)
            BeginOfferedAddOn();
        else if (InputBindings.Is(KeyActions.SuperAttack, key) && SuperShooters(Current).Any())
            BeginSuperFire();
        else if (InputBindings.Is(KeyActions.ShowAssemblyPoint, key) && HasDestination(Current))
            ShowAssemblyPoint();
        else
            return false;
        return true;
    }

    /// <summary>
    /// The unit whose lights the "Licht" button shows: the first selected vehicle that has them, else the first selected building
    /// (SimWorld.HasLights). Indexed loops: it runs every frame.
    /// </summary>
    public Unit? LightsUnit(HudSelection s)
    {
        var mobile = s.Mobile;
        for (var i = 0; i < mobile.Count; i++)
        {
            if (World.Offers(mobile[i], StanceKind.Lights, (int)PlatoonLights.Off))
                return mobile[i];
        }

        var units = s.Units;
        for (var i = 0; i < units.Count; i++)
        {
            if (units[i].IsStructure && World.Offers(units[i], StanceKind.Lights, (int)PlatoonLights.Off))
                return units[i];
        }

        return null;
    }

    /// <summary>What the lights order goes to: the selected vehicles (not the campaign's transporter) and buildings.</summary>
    private List<Unit> LightsPool()
    {
        var pool = new List<Unit>(Current.Mobile);
        foreach (var u in Current.Units)
        {
            if (u.IsStructure)
                pool.Add(u);
        }

        return pool;
    }
}
