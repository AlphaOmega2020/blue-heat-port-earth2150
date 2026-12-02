using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Building commands of the original's command panel: self-destruction ("Zerstörung", which also cancels a construction
/// site and returns its unused credits), the production loop ("Wiederholen") and add-ons ("Solarzelle", "Atomreaktor",
/// "Silo hinzu", "Kanone hinzu": placed next to their building like a building, see Simulation.SimWorld.AddOns).
/// </summary>
public partial class GameHud
{
    /// <summary>
    /// Own buildings in the selection that can destroy themselves (not walls or bridge pieces, nor an LC building still on
    /// its way down, Simulation.SimWorld.LcDelivery).
    /// </summary>
    public static IEnumerable<Unit> SelfDestructible(HudSelection s) =>
        s.Units.Where(u => u is { IsStructure: true, IsAlive: true, InDelivery: false } && u.Stats.Works is WorksKind.None or WorksKind.LaserWall);

    /// <summary>
    /// Starts the self-destruction countdown of the selected buildings, or stops it when they all count down already
    /// (the original's button toggles: "Linksklick um Selbstzerstörung abzubrechen").
    /// </summary>
    public void ToggleSelfDestruct()
    {
        var buildings = SelfDestructible(Current).ToList();
        if (buildings.Count == 0)
            return;
        var on = !buildings.All(b => b.SelfDestructTicks > 0);
        foreach (var building in buildings)
            Selection.IssueOrder(new SelfDestructCommand(Player, building.Id, on));
        PlayClick();
    }

    /// <summary>Switches the production loop of the selected factories (on unless all of them loop already).</summary>
    public void ToggleProductionLoop()
    {
        if (Current.Factories.Count == 0)
            return;
        var on = !Current.Factories.All(f => f.ProductionLoop);
        foreach (var factory in Current.Factories)
            World.Issue(new SetProductionLoopCommand(Player, factory.Id, on));
        PlayClick();
    }

    /// <summary>
    /// The first selected own building whose add-on is of this building type (SolarBattery: solar cells, Generator:
    /// reactors, Silos, PlasmaCannon) and that has room for one more.
    /// </summary>
    public Unit? AddOnMaster(HudSelection s, string addOnBuildingType) =>
        s.Units.FirstOrDefault(u => u.Stats.Structure?.AddOn is { } type && HudCatalog.BuildingType(type) == addOnBuildingType && World.AddOnRoom(u) > 0);

    /// <summary>Whether an add-on is being placed for a building that is still selected.</summary>
    private bool AddOnMasterSelected() =>
        _ghost.AddOnMaster is { } master && Current.Units.Any(u => u.Id == master.Id) && World.AddOnRoom(master) > 0;

    /// <summary>Starts placing an add-on (building type <paramref name="addOnBuildingType"/>) next to the selected building that takes it.</summary>
    public void BeginAddOn(string addOnBuildingType)
    {
        if (!OnSurfaceView() || AddOnMaster(Current, addOnBuildingType) is not { } master || master.Stats.Structure?.AddOn is not { } addOnType)
            return;
        var blueprint = RulesAdapter.BuildingBlueprint(addOnType, []);
        var design = new BuildingDesign(HudCatalog.ChassisOf(addOnType), blueprint, HudCatalog.DisplayName(blueprint), BuildingGroup.Production, RulesAdapter.ForBlueprint(blueprint));
        EnterMode(HudMode.Place);
        _ghost.Begin(design, Player);
        _ghost.AddOnMaster = master;
        UpdateHint();
        UpdateGhostFromMouse();
        PlayClick();
    }

    /// <summary>Issues the AddOnCommand for the ghost's site; false (with a toast) when it can't be placed.</summary>
    private bool PlaceAddOn(Unit master, BuildingDesign design)
    {
        if (!_ghost.Valid)
        {
            Toast(RejectionText(World.AddOnSiteProblem(master, design.Stats, _ghost.Footprint, LevelLoader.SimHeading(_ghost.MisHeading), _ghost.Anchor) ??
                                "site blocked"), HudStyle.Bad);
            return false;
        }

        // LC's solar cells are ordered unpaid like its other buildings (Simulation.SimWorld.LcDelivery).
        if (design.Stats.Structure?.DeliveredBy == null && World.Player(Player).Money < design.Stats.Cost)
        {
            Toast(UiText.L("Nicht genug Credits"), HudStyle.Bad);
            return false;
        }

        Selection.IssueOrder(new AddOnCommand(Player, master.Id, _ghost.Anchor.X, _ghost.Anchor.Y, LevelLoader.SimHeading(_ghost.MisHeading)));
        MoveMarker.Spawn(View, new Vector3(_ghost.Anchor.X + 0.5f, View.HeightSampler(_ghost.Anchor.X + 0.5f, _ghost.Anchor.Y + 0.5f), _ghost.Anchor.Y + 0.5f), HudStyle.Accent);
        PlayClick();
        return true;
    }

    // ------------------------------------------------------------------ LC deliveries

    /// <summary>The side's orders of a building type still waiting in the delivery queue (paid or not; per frame, no allocation).</summary>
    public int WaitingDeliveries(string type)
    {
        var orders = World.Player(Player).Deliveries;
        var count = 0;
        for (var i = 0; i < orders.Count; i++)
        {
            var blueprint = orders[i].Blueprint;
            var hash = blueprint.IndexOf('#');
            var chassis = (hash < 0 ? blueprint.AsSpan() : blueprint.AsSpan(0, hash)).Trim();
            count += chassis.Equals(type.AsSpan().Trim(), StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        }

        return count;
    }

    /// <summary>Takes the newest waiting order of the building's type back, refunded if it was paid (the tile's right-click).</summary>
    public void CancelDelivery(BuildingDesign building)
    {
        if (WaitingDeliveries(building.Type) == 0)
            return;
        World.Issue(new CancelDeliveryCommand(Player, building.Blueprint));
        PlayClick();
    }
}
