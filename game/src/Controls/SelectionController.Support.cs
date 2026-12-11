using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.Controls;

/// <summary>
/// Order-click repair and supply orders (Simulation SimWorld.Support), like the original's context cursor:
/// selected repair units repair a damaged own unit or building under the cursor; supply transporters bring
/// ammunition to an own unit that is short of it, or load up at an own supply centre (which also becomes their depot);
/// units with ammunition weapons drive to a clicked supply centre and reload there.
/// </summary>
public partial class SelectionController
{
    /// <summary>
    /// Issues the repair / supply part of an order click on (<paramref name="x"/>, <paramref name="y"/>) and removes the
    /// units it used from <paramref name="mobile"/>. True when no unit is left for a move order. <paramref name="queue"/>:
    /// Shift puts the orders at the end of the units' lists.
    /// </summary>
    private bool SupportOrder(Vector2 screen, Vector3 point, int x, int y, ref List<int> mobile, OrderQueue queue = OrderQueue.Now)
    {
        if (mobile.Count == 0)
            return false;
        var world = View.World;
        var target = UnitAt(screen)?.Unit ?? OwnStructureAt(x, y);
        if (target is not { IsAlive: true } || target.UnderConstruction)
            return false;

        var units = mobile.Select(world.Find).OfType<Unit>().ToList();
        var centre = world.IsSupplyCenterFor(target, Player);
        var repairers = world.RepairNeeded(target)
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
            IssueOrder(new RepairCommand(Player, repairers, target.Id, queue));
        if (suppliers.Count + reloaders.Count > 0)
            IssueOrder(new SupplyCommand(Player, suppliers.Concat(reloaders).ToList(), target.Id, queue));
        MoveMarker.Spawn(View, point, QueueColor(queue) ?? new Color(0.45f, 0.95f, 0.55f));
        mobile = mobile.Except(repairers).Except(suppliers).Except(reloaders).ToList();
        return mobile.Count == 0;
    }

    /// <summary>
    /// Order click on an enemy: selected repair units that can take it over (it is disabled, Simulation SimWorld.Refit)
    /// go and take it over (the original's Convert, given by the cursor); they leave <paramref name="mobile"/>, the rest
    /// attack as usual.
    /// </summary>
    private void CaptureOrder(UnitView enemy, ref List<int> mobile)
    {
        var world = View.World;
        var capturers = mobile.Select(world.Find).OfType<Unit>().Where(u => u.Stats.Repair != null && CanCapture(u, enemy)).Select(u => u.Id).ToList();
        if (capturers.Count == 0)
            return;
        IssueOrder(new CaptureCommand(Player, capturers, enemy.Unit.Id));
        MoveMarker.Spawn(View, enemy.GlobalPosition, new Color(0.45f, 0.95f, 0.55f));
        mobile = mobile.Except(capturers).ToList();
    }

    /// <summary>
    /// Whether a repair unit can take the picked entity over, as far as the player can know: never a remembered building out of sight
    /// (<see cref="UnitView.FogFrozen"/>), or the offer would tell that it is disabled now, or that it still exists.
    /// </summary>
    internal bool CanCapture(Unit repairer, UnitView target) => !target.FogFrozen && View.World.CanCapture(repairer, target.Unit);
}
