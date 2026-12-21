using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.Controls;

/// <summary>
/// Order clicks on teleporters (Simulation SimWorld.Teleport): selected teleporters take the clicked own or allied one as
/// their destination ("Klicken Sie erst auf den einen Teleport und dann auf den anderen", briefing of !122); selected
/// vehicles drive onto the clicked teleporter's pad and come out at its destination.
/// </summary>
public partial class SelectionController
{
    /// <summary>A living teleporter on the layer in view that the player shares vision with (own or allied).</summary>
    private bool TeleporterFits(SimWorld world, Unit? u) =>
        u is { IsAlive: true } && u.Stats.Structure?.Role == StructureRole.Teleporter && u.Layer == LayerView.ActiveLayer && world.SharesVision(u.Owner, Player);

    /// <summary>
    /// The teleporter an order click on (<paramref name="x"/>, <paramref name="y"/>) means: the own or allied one picked
    /// at the cursor, else the one whose footprint or pad covers the cell. Shared by <see cref="TeleportOrder"/> and the
    /// cursor, so the left click of the original scheme agrees with what it shows. <paramref name="own"/> is the own unit
    /// already picked at <paramref name="screen"/>; <paramref name="enemyChecked"/> says that the caller has picked there for
    /// an enemy already and found none (the cursor and the order click do it while units are selected), so the pick is not
    /// repeated. A polled path: no LINQ or lambdas.
    /// </summary>
    private Unit? TeleporterAt(SimWorld world, Unit? own, Vector2 screen, bool enemyChecked, int x, int y)
    {
        if (TeleporterFits(world, own))
            return own;
        if (!enemyChecked && UnitAt(screen, enemies: true)?.Unit is { } other && TeleporterFits(world, other))
            return other;
        var units = world.Units;
        for (var i = 0; i < units.Count; i++)
        {
            var u = units[i];
            if (TeleporterFits(world, u) && (u.Position.Cell == (x, y) || u.Footprint.Contains((x, y)) || world.TeleporterPad(u) == (x, y)))
                return u;
        }

        return null;
    }

    /// <summary>
    /// Whether a teleporter at the cursor can matter at all: a finished teleporter is selected (it connects) or the selection
    /// has a vehicle (it drives onto a pad). The cheap guard before <see cref="TeleporterAt"/>, shared by the cursor and
    /// <see cref="TeleportOrder"/>.
    /// </summary>
    private bool TeleportMatters(SimWorld world, List<int> mobile)
    {
        foreach (var id in _selected)
        {
            if (world.Find(id) is { IsStructure: true, UnderConstruction: false } t && t.Stats.Structure?.Role == StructureRole.Teleporter)
                return true;
        }

        return HasGroundVehicle(world, mobile);
    }

    /// <summary>Whether <paramref name="ids"/> hold a unit that drives onto a teleporter pad (anything but air units).</summary>
    private static bool HasGroundVehicle(SimWorld world, List<int> ids)
    {
        foreach (var id in ids)
        {
            if (world.Find(id) is { } u && u.Stats.Movement != Simulation.Navigation.MovementClass.Air)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Issues the teleporter part of an order click on (<paramref name="x"/>, <paramref name="y"/>) and removes the units it
    /// used from <paramref name="mobile"/>. True when nothing is left for a move order or a rally point.
    /// </summary>
    private bool TeleportOrder(Vector2 screen, Vector3 point, int x, int y, ref List<int> mobile)
    {
        var world = View.World;
        if (!TeleportMatters(world, mobile))
            return false;
        // Units left in mobile mean the enemy pick of OrderMove found nothing (it attacks otherwise), as in the cursor.
        var target = TeleporterAt(world, UnitAt(screen)?.Unit, screen, mobile.Count > 0, x, y);
        if (target == null)
            return false;

        var teleporters = _selected.Where(id => id != target.Id && world.Find(id) is { IsStructure: true, UnderConstruction: false } t &&
                                               t.Stats.Structure?.Role == StructureRole.Teleporter).OrderBy(id => id).ToList();
        foreach (var id in teleporters)
            world.Issue(new SetTeleportDestinationCommand(Player, id, target.Id));
        // Vehicles drive onto the pad of a finished teleporter only; builders at an unfinished one stay in mobile (an
        // order to help where the site takes it, SimWorld.TakesHelp, else a move like any other).
        var drivers = target.UnderConstruction
            ? []
            : mobile.Where(id => world.Find(id) is { } u && u.Stats.Movement != Simulation.Navigation.MovementClass.Air).ToList();
        if (drivers.Count > 0)
        {
            var pad = world.TeleporterPad(target);
            IssueOrder(new MoveCommand(Player, drivers, pad.X, pad.Y, target.Layer));
        }

        if (teleporters.Count + drivers.Count == 0)
            return false;
        MoveMarker.Spawn(View, point, new Color(0.45f, 0.75f, 1f));
        mobile = mobile.Except(drivers).ToList();
        return mobile.Count == 0;
    }

    /// <summary>
    /// Whether an order click on the own or allied <paramref name="target"/> uses it as a teleporter (<see cref="TeleportOrder"/>):
    /// selected teleporters connect to it, or the selection's vehicles drive onto its finished pad. A polled path: no LINQ.
    /// </summary>
    private bool TeleportCursor(SimWorld world, Unit target, List<int> mobile)
    {
        if (!TeleporterFits(world, target))
            return false;
        foreach (var id in _selected)
        {
            if (id != target.Id && world.Find(id) is { IsStructure: true, UnderConstruction: false } t && t.Stats.Structure?.Role == StructureRole.Teleporter)
                return true;
        }

        return !target.UnderConstruction && HasGroundVehicle(world, mobile);
    }
}
