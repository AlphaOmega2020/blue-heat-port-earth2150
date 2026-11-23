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

        var mobile = _selected.Count > 0 ? MobileSelection() : [];
        if (mobile.Count > 0 && UnitAt(screen, enemies: true) is { } enemy)
        {
            // Repair units over a disabled enemy they can take over: the repair cursor (SelectionController.Support.CaptureOrder).
            return mobile.Any(id => world.Find(id) is { Stats.Repair: not null } u && world.CanCapture(u, enemy.Unit)) ? CursorKind.Repair : CursorKind.Attack;
        }

        var own = UnitAt(screen);
        var point = _selected.Count > 0 ? GroundPicker(screen) : null;
        if (mobile.Count > 0)
        {
            var target = own?.Unit ?? (point is { } p ? OwnStructureAt(Mathf.FloorToInt(p.X), Mathf.FloorToInt(p.Z)) : null);
            if (target is { IsAlive: true } && OrderCursor(world, target, mobile) is { } order)
                return order;
        }

        if (own != null)
        {
            // The campaign transporter takes the other selected units aboard; a teleporter takes selected teleporters as
            // their destination and vehicles onto its pad (OrderMove, SelectionController.Teleport.cs). In the original
            // mouse scheme the left click follows this cursor, so these must not read as "select".
            if (world.Transporters.Count > 0 && world.IsTransporterUnit(own.Unit.Id) && mobile.Any(id => id != own.Unit.Id))
                return CursorKind.Load;
            if (TeleportCursor(world, own.Unit, mobile))
                return CursorKind.Move;
            return CursorKind.Select;
        }
        // Mobile units move there; selected factories set their rally point.
        return point != null && (mobile.Count > 0 || _selected.Any(id => world.Find(id) is { IsStructure: true, UnderConstruction: false, Stats.Structure.Role: StructureRole.Factory }))
            ? CursorKind.Move
            : null;
    }

    /// <summary>The support or works order a right click on an own <paramref name="target"/> gives, as a cursor.</summary>
    private CursorKind? OrderCursor(SimWorld world, Unit target, List<int> mobile)
    {
        var units = mobile.Select(world.Find).OfType<Unit>().ToList();
        if (!target.UnderConstruction)
        {
            if (world.RepairNeeded(target) && units.Any(u => u.Stats.Repair != null && world.CanRepair(u, target)))
                return CursorKind.Repair;
            if (world.IsSupplyCenterFor(target, Player) &&
                units.Any(u => (u.Stats.Supply != null && u.Id != target.Id) || (u.Stats.Supply == null && SimWorld.NeedsAmmo(u))))
                return CursorKind.Load;
            if (SimWorld.NeedsAmmo(target) && target.Stats.Supply == null && units.Any(u => u.Stats.Supply != null && u.Id != target.Id))
                return CursorKind.Supply;
        }

        if (!target.IsStructure)
            return null;
        if (target.UnderConstruction && units.Any(u => u.Stats.CanBuild))
            return CursorKind.Build;
        if (units.Any(u => u.Stats.Harvest != null))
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
