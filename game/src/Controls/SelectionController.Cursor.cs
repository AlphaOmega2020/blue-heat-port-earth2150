using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Godot;

namespace Earth2150.Controls;

/// <summary>
/// The original cursor's context outside HUD modes (UI.GameCursor, polled through GameHud.Cursor.cs): what an order click
/// at the mouse would do with the current selection, following <see cref="OrderMove"/> and <see cref="SupportOrder"/>. In
/// the original mouse scheme it also decides whether a left click orders or selects (SelectionController.Mouse.cs).
/// </summary>
public partial class SelectionController
{
    /// <summary>
    /// Attack over an enemy, repair / supply / load / unload / build over an own target the selection would serve,
    /// select over any other own unit, move over the ground; null (plain arrow) without a selection or while dragging.
    /// </summary>
    public CursorKind? CursorAt(Vector2 screen)
    {
        if (_dragging || View?.World is not { } world)
            return null;

        // The reused buffer (a polled path): the selected units that can move; the order does not matter for a cursor.
        var mobile = _cursorMobile;
        mobile.Clear();
        foreach (var id in _selected)
        {
            if (world.Find(id) is { IsStructure: false })
                mobile.Add(id);
        }

        if (mobile.Count > 0 && UnitAt(screen, enemies: true) is { } enemy)
        {
            // Repair units over a disabled enemy they can take over: the repair cursor (SelectionController.Support.CaptureOrder).
            foreach (var id in mobile)
            {
                if (world.Find(id) is { Stats.Repair: not null } u && CanCapture(u, enemy))
                    return CursorKind.Repair;
            }

            return CursorKind.Attack;
        }

        var own = UnitAt(screen);
        var point = _selected.Count > 0 ? GroundPicker(screen) : null;
        // The campaign transporter takes the other selected units aboard, before any repair or supply (OrderMove): in the
        // original mouse scheme the left click follows this cursor, so it must not read as "select" or "repair".
        if (own != null && world.Transporters.Count > 0 && world.IsTransporterUnit(own.Unit.Id) && HasOtherThan(mobile, own.Unit.Id))
            return CursorKind.Load;
        // Like OrderMove, which gives no order without a ground point (a model seen beyond the map's edge).
        if (mobile.Count > 0 && point is { } p)
        {
            var target = own?.Unit ?? OwnStructureAt(Mathf.FloorToInt(p.X), Mathf.FloorToInt(p.Z));
            if (target is { IsAlive: true } && OrderCursor(world, target, mobile) is { } order)
                return order;
        }

        // A teleporter takes selected teleporters as their destination and vehicles onto its pad (SelectionController.Teleport.cs):
        // the own or allied one at the cursor, or on its cell when no own unit is picked (a unit there stays selectable).
        // The lookup runs only when a teleporter can matter, and reuses the picks above (the enemy one when units are selected).
        if (point is { } ground && (own == null || TeleporterFits(world, own.Unit)) && TeleportMatters(world, mobile) &&
            TeleporterAt(world, own?.Unit, screen, mobile.Count > 0, Mathf.FloorToInt(ground.X), Mathf.FloorToInt(ground.Z)) is { } teleporter &&
            TeleportCursor(world, teleporter, mobile))
            return CursorKind.Move;
        if (own != null)
            return CursorKind.Select;
        // Mobile units move there; selected factories, supply centres, teleporters and tunnel entrances set their rally point.
        return point != null && (mobile.Count > 0 || CanSetAnyRallyPoint(world)) ? CursorKind.Move : null;
    }

    /// <summary>Whether a selected unit is a building that takes a rally point (a loop: the cursor is polled).</summary>
    private bool CanSetAnyRallyPoint(SimWorld world)
    {
        foreach (var id in _selected)
        {
            if (world.Find(id) is { } unit && CanSetRallyPoint(unit))
                return true;
        }

        return false;
    }

    /// <summary>Whether <paramref name="ids"/> hold an id other than <paramref name="id"/> (a loop: the cursor is polled).</summary>
    private static bool HasOtherThan(List<int> ids, int id)
    {
        foreach (var other in ids)
        {
            if (other != id)
                return true;
        }

        return false;
    }

    /// <summary>
    /// The support or works order that an order click on an own <paramref name="target"/> gives, as a cursor. A polled path:
    /// one loop over the ids collects what the selection can do, no LINQ or lambdas; the cases keep their order below.
    /// </summary>
    private CursorKind? OrderCursor(SimWorld world, Unit target, List<int> mobile)
    {
        var finished = !target.UnderConstruction;
        var repairable = finished && world.RepairNeeded(target);
        var supplyCenter = finished && world.IsSupplyCenterFor(target, Player);
        var needsSupply = finished && SimWorld.NeedsAmmo(target) && target.Stats.Supply == null;
        bool canRepair = false, canLoad = false, canSupply = false, canBuild = false, canHarvest = false;
        foreach (var id in mobile)
        {
            if (world.Find(id) is not { } u)
                continue;
            var supplies = u.Stats.Supply != null && u.Id != target.Id;
            canRepair |= repairable && u.Stats.Repair != null && world.CanRepair(u, target);
            canLoad |= supplyCenter && (supplies || (u.Stats.Supply == null && SimWorld.NeedsAmmo(u)));
            canSupply |= needsSupply && supplies;
            canBuild |= u.Stats.CanBuild;
            canHarvest |= u.Stats.Harvest != null;
        }

        if (canRepair)
            return CursorKind.Repair;
        if (canLoad)
            return CursorKind.Load;
        if (canSupply)
            return CursorKind.Supply;

        if (!target.IsStructure)
            return null;
        if (canBuild && SimWorld.TakesHelp(target))
            return CursorKind.Build;
        if (canHarvest)
        {
            return target.Stats.Structure?.Role switch
            {
                StructureRole.Mine or StructureRole.MiningRefinery => CursorKind.Load,
                StructureRole.Refinery => CursorKind.Unload,
                _ => null,
            };
        }

        return null;
    }
}
