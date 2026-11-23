using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.Controls;

/// <summary>
/// Right clicks on teleporters (Simulation SimWorld.Teleport): selected teleporters take the clicked own or allied one as
/// their destination ("Klicken Sie erst auf den einen Teleport und dann auf den anderen", briefing of !122); selected
/// vehicles drive onto the clicked teleporter's pad and come out at its destination.
/// </summary>
public partial class SelectionController
{
    /// <summary>
    /// Issues the teleporter part of a right click on (<paramref name="x"/>, <paramref name="y"/>) and removes the units it
    /// used from <paramref name="mobile"/>. True when nothing is left for a move order or a rally point.
    /// </summary>
    private bool TeleportOrder(Vector2 screen, Vector3 point, int x, int y, ref List<int> mobile)
    {
        var world = View.World;
        bool Fits(Unit? u) => u is { IsAlive: true } && u.Stats.Structure?.Role == StructureRole.Teleporter && u.Layer == LayerView.ActiveLayer &&
                              world.SharesVision(u.Owner, Player);
        var target = UnitAt(screen)?.Unit is var own && Fits(own) ? own
            : UnitAt(screen, enemies: true)?.Unit is var other && Fits(other) ? other
            : world.Units.FirstOrDefault(u => Fits(u) && (u.Position.Cell == (x, y) || u.Footprint.Contains((x, y)) || world.TeleporterPad(u) == (x, y)));
        if (target == null)
            return false;

        var teleporters = _selected.Where(id => id != target.Id && world.Find(id) is { IsStructure: true, UnderConstruction: false } t &&
                                               t.Stats.Structure?.Role == StructureRole.Teleporter).OrderBy(id => id).ToList();
        foreach (var id in teleporters)
            world.Issue(new SetTeleportDestinationCommand(Player, id, target.Id));
        var pad = world.TeleporterPad(target);
        var drivers = mobile.Where(id => world.Find(id) is { } u && u.Stats.Movement != Simulation.Navigation.MovementClass.Air).ToList();
        if (drivers.Count > 0 && !target.UnderConstruction)
            IssueOrder(new MoveCommand(Player, drivers, pad.X, pad.Y, target.Layer));
        if (teleporters.Count + drivers.Count == 0)
            return false;
        MoveMarker.Spawn(View, point, new Color(0.45f, 0.75f, 1f));
        mobile = mobile.Except(drivers).ToList();
        return mobile.Count == 0;
    }

    /// <summary>
    /// Whether an order click on the own <paramref name="target"/> uses it as a teleporter (<see cref="TeleportOrder"/>):
    /// selected teleporters connect to it, or the selection's vehicles drive onto its finished pad.
    /// </summary>
    private bool TeleportCursor(SimWorld world, Unit target, List<int> mobile)
    {
        if (target is not { IsAlive: true } || target.Stats.Structure?.Role != StructureRole.Teleporter || target.Layer != LayerView.ActiveLayer)
            return false;
        foreach (var id in _selected)
        {
            if (id != target.Id && world.Find(id) is { IsStructure: true, UnderConstruction: false } t && t.Stats.Structure?.Role == StructureRole.Teleporter)
                return true;
        }

        return !target.UnderConstruction && mobile.Any(id => world.Find(id) is { } u && u.Stats.Movement != Simulation.Navigation.MovementClass.Air);
    }
}
