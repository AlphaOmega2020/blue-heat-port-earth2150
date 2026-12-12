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
        IssueCapture(enemy, capturers);
        MoveMarker.Spawn(View, enemy.GlobalPosition, new Color(0.45f, 0.95f, 0.55f));
        mobile = mobile.Except(capturers).ToList();
    }

    /// <summary>
    /// Whether a repair unit can take the picked entity over, as far as the player can know. In sight as the simulation says. Out of sight
    /// (<see cref="UnitView.FogFrozen"/>, or a <see cref="UnitView.Ghost"/>) by what was seen last, never by what became of the building
    /// since: it was disabled, belonged to another player, was no site, and the repair unit takes such buildings over (SimWorld.CanCapture).
    /// </summary>
    internal bool CanCapture(Unit repairer, UnitView target)
    {
        if (!target.FogFrozen && !target.Ghost)
            return View.World.CanCapture(repairer, target.Unit);
        var seen = target.Unit;
        return target.SeenDisabled && target.SeenOwner != Player && target.SeenOwner != SimWorld.NeutralOwner &&
               View.World.RelationTowards(Player, target.SeenOwner) != Simulation.Scripting.Relation.Ally && !target.SeenUnderConstruction &&
               seen.Stats.Works == WorksKind.None && !seen.IsAircraft && seen.Stats.TransportCapacity <= 0 &&
               repairer.Stats.Repair is { } repair && (repair.CapturesUnits || (seen.IsStructure && repair.CapturesBuildings));
    }

    /// <summary>
    /// The take-over order of a click on a building, without its mark. Units the simulation accepts it for now get the order; for a
    /// building out of sight that may be gone, no longer disabled or an ally's by now (<see cref="CanCapture"/> offered it by what was
    /// seen), the others drive to its place as they would to any target out of sight (as <see cref="IssueAttack"/> does), so the order
    /// tells nothing. Voices and the like are told the take-over either way. The move names the repair units alone, so it sets them apart
    /// from a platoon they are in, as a take-over does not (SimWorld.NotePlatoonOrder): to send the whole platoon would be worse.
    /// </summary>
    internal void IssueCapture(UnitView target, List<int> ids)
    {
        var world = View.World;
        var capture = new CaptureCommand(Player, ids, target.Unit.Id);
        var now = !target.Ghost && world.Find(target.Unit.Id) is { IsAlive: true } living ? living : null;
        var accepted = now == null ? [] : ids.Where(id => world.Find(id) is { } u && world.CanCapture(u, now)).ToList();
        if (accepted.Count == ids.Count)
        {
            IssueOrder(capture);
            return;
        }

        if (accepted.Count > 0)
            world.Issue(new CaptureCommand(Player, accepted, target.Unit.Id));
        var (x, y) = target.Unit.Position.Cell;
        MoveEach(world, ids.Except(accepted).ToList(), x, y, target.Unit.Layer);
        OrderIssued?.Invoke(capture);
    }
}
