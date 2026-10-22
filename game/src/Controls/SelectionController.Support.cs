using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.Controls;

/// <summary>
/// Right-click repair and supply orders (Simulation SimWorld.Support), like the original's context cursor:
/// selected repair units repair a damaged own unit or building under the cursor; supply transporters bring
/// ammunition to an own unit that is short of it, or load up at an own supply centre (which also becomes their depot);
/// units with ammunition weapons drive to a clicked supply centre and reload there.
/// </summary>
public partial class SelectionController
{
    /// <summary>
    /// Issues the repair / supply part of a right click on (<paramref name="x"/>, <paramref name="y"/>) and removes the
    /// units it used from <paramref name="mobile"/>. True when no unit is left for a move order.
    /// </summary>
    private bool SupportOrder(Vector2 screen, Vector3 point, int x, int y, ref List<int> mobile)
    {
        if (mobile.Count == 0)
            return false;
        var world = View.World;
        var target = UnitAt(screen)?.Unit ?? OwnStructureAt(x, y);
        if (target is not { IsAlive: true } || target.UnderConstruction)
            return false;

        var units = mobile.Select(world.Find).OfType<Unit>().ToList();
        var centre = world.IsSupplyCenterFor(target, Player);
        var repairers = SimWorld.NeedsRepair(target)
            ? units.Where(u => u.Stats.Repair != null && world.CanRepair(u, target)).Select(u => u.Id).ToList()
            : [];
        var suppliers = centre || (SimWorld.NeedsAmmo(target) && target.Stats.Supply == null)
            ? units.Where(u => u.Stats.Supply != null && u.Id != target.Id).Select(u => u.Id).ToList()
            : [];
        var reloaders = centre
            ? units.Where(u => u.Stats.Supply == null && SimWorld.NeedsAmmo(u)).Select(u => u.Id).ToList()
            : [];
        if (repairers.Count + suppliers.Count + reloaders.Count == 0)
            return false;

        if (repairers.Count > 0)
            IssueOrder(new RepairCommand(Player, repairers, target.Id));
        if (suppliers.Count + reloaders.Count > 0)
            IssueOrder(new SupplyCommand(Player, suppliers.Concat(reloaders).ToList(), target.Id));
        MoveMarker.Spawn(View, point, new Color(0.45f, 0.95f, 0.55f));
        mobile = mobile.Except(repairers).Except(suppliers).Except(reloaders).ToList();
        return mobile.Count == 0;
    }
}
