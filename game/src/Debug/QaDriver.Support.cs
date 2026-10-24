using Earth2150.Controls;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "support" (Simulation SimWorld.Support), played like a player: F3 switches a repair unit's automatic
/// repair off; a right click on a damaged own tank orders the repair and the tank is repaired to full health; F2 and a
/// click on a damaged own building repair it; a supply centre and a supply transporter refill a tank with empty
/// magazines on their own; F4 asks for ammunition; a right click with the empty tank on the supply centre reloads it
/// there. Screenshots: support_repair, support_building, support_supply, support_depot. LC has no repair unit: the
/// scenario borrows the ED one.
/// </summary>
public partial class QaDriver
{
    private async Task Support()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 500000);
        var faction = _hud.Faction;
        var anchor = _world.Units.Where(u => u.Owner == _player && u.IsAlive && !u.IsStructure).OrderBy(u => u.Id).FirstOrDefault()
                     ?? _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive);
        if (anchor == null)
        {
            Check("own units", false);
            return;
        }

        // ---- repair: right click on a damaged tank
        var repairBlueprint = faction == ParFaction.UCS ? "UCSUSL1 # UCSREPAIR1" : "EDUOH1 # EDREPAIR1";
        var (rx, ry) = FreeCellNear(anchor.Position.Cell, 5);
        var repairer = _world.SpawnUnit(repairBlueprint, _player, FixVec2.CellCenter(rx, ry), 0, RulesAdapter.ForBlueprint(repairBlueprint));
        var tankDesign = HudCatalog.Designs(faction).FirstOrDefault(d => d.Group == DesignGroup.Land && d.Stats.Weapons.Any(w => w.NeedsSupply))
                         ?? HudCatalog.Designs(faction).First(d => d.Group == DesignGroup.Land);
        var (tx, ty) = FreeCellNear((rx + 4, ry + 1), 3);
        var tank = _world.SpawnUnit(tankDesign.Blueprint, _player, FixVec2.CellCenter(tx, ty), 0, tankDesign.Stats);
        Look(repairer, 16);
        await Frames(3);
        _selection.Select([repairer.Id]);
        await Frames(3);
        _orders.Clear();
        Key(InputBindings.PrimaryKey(KeyActions.AutoRepair));
        await FastForward(() => !repairer.AutoRepair, 2);
        Check("F3 switches automatic repair off", _orders.OfType<SetAutoRepairCommand>().Any(c => !c.On) && !repairer.AutoRepair, OrderNames());

        var damagedHp = Math.Max(tank.Stats.MaxHp / 4, 1);
        _world.ScriptSetHp(tank.Id, damagedHp);
        await FastForward(() => false, 1);
        // LC units regenerate 1 HP per second on their own.
        Check("a damaged tank is left alone with automatic repair off", tank.Hp <= damagedHp + 2 * tank.Stats.HpRegeneration && repairer.Order == UnitOrder.Idle,
            $"hp {tank.Hp} from {damagedHp}, repairer {repairer.Order}");
        Look(tank, 14);
        await Frames(4);
        _orders.Clear();
        await Click(ScreenOf(tank), MouseButton.Right);
        await Frames(3);
        Check("right click on a damaged own unit orders the repair", _orders.OfType<RepairCommand>().Any(c => c.TargetUnitId == tank.Id), OrderNames());
        await FastForward(() => tank.Hp * 10 >= tank.Stats.MaxHp * 6, 60, 4);
        Look(repairer, 10);
        await Shot("repair");
        var repaired = await FastForward(() => tank.Hp >= tank.Stats.MaxHp, 60, 4);
        Check("the tank is repaired to full health at the data rate", repaired, $"hp {tank.Hp}/{tank.Stats.MaxHp}, repairer {repairer.Order}");

        // ---- repair: F2 and a click on a damaged building
        if (_world.Units.Where(u => u.Owner == _player && u.IsAlive && u.IsStructure && !u.UnderConstruction && u.Stats.Works == WorksKind.None)
                .OrderBy(u => (u.Position - repairer.Position).LengthSquared).FirstOrDefault() is { } building)
        {
            _world.ScriptSetHp(building.Id, building.Stats.MaxHp * 3 / 4);
            _selection.Select([repairer.Id]);
            var cell = building.Footprint.Count > 0 ? building.Footprint[building.Footprint.Count / 2] : building.Position.Cell;
            LookCell(cell.X, cell.Y, 22);
            await Frames(4);
            _orders.Clear();
            Key(InputBindings.PrimaryKey(KeyActions.Repair));
            await Frames(3);
            var mode = _hud.Mode;
            await Click(ScreenOf(building));
            await Frames(3);
            Check("F2 and a click on a damaged building order its repair", mode == HudMode.Repair && _orders.OfType<RepairCommand>().Any(c => c.TargetUnitId == building.Id),
                $"mode {mode}, {OrderNames()}");
            var fixedUp = await FastForward(() => building.Hp >= building.Stats.MaxHp, 120, 8);
            Check("the building is repaired", fixedUp, $"hp {building.Hp}/{building.Stats.MaxHp}");
            await Shot("building");
        }

        // ---- supply: a transporter refills an empty tank on its own
        var depotDesign = HudCatalog.Buildings(faction).FirstOrDefault(b => b.Stats.Structure?.Role == StructureRole.SupplyCenter);
        if (depotDesign == null || SimWorld.AmmoOf(tank).Max == 0)
        {
            Check("supply centre and an ammunition tank", false, $"{depotDesign?.Blueprint} {tankDesign.Blueprint}");
            return;
        }

        var depotSite = FreeCells((tx - 8, ty - 6), 120, 0).FirstOrDefault(c =>
            LevelLoader.FootprintCells(depotDesign.Blueprint, c.X, c.Y, 128).All(f => _world.Nav.IsPassable(f.X, f.Y) && Math.Abs(f.X - tx) + Math.Abs(f.Y - ty) > 4));
        var depot = _world.SpawnStructure(depotDesign.Blueprint, _player, depotSite, LevelLoader.SimHeading(128), depotDesign.Stats,
            LevelLoader.FootprintCells(depotDesign.Blueprint, depotSite.X, depotSite.Y, 128));
        var transporterType = faction switch { ParFaction.UCS => "UCSUAS1", ParFaction.LC => "LCUAS1", _ => "EDUAS1" };
        var (sx, sy) = FreeCellNear(depotSite, 4);
        var transporter = _world.SpawnUnit(transporterType, _player, FixVec2.CellCenter(sx, sy), 0, RulesAdapter.ForBlueprint(transporterType));
        // Far enough from the depot that only the transporter can refill it.
        var (fx, fy) = FreeCellNear((depotSite.X + 14, depotSite.Y + 10), 4);
        var empty = _world.SpawnUnit(tankDesign.Blueprint, _player, FixVec2.CellCenter(fx, fy), 0, tankDesign.Stats);
        _world.ScriptSetAmmo(empty.Id, 0);
        _selection.Select([transporter.Id]);
        await FastForward(() => transporter.SupplyPhase == SupplyPhase.Unloading, 60, 4);
        Look(transporter, 12);
        await Frames(6);
        await Shot("supply");
        var supplied = await FastForward(() => !SimWorld.NeedsAmmo(empty), 60, 4);
        Check("a supply transporter refills a unit with empty magazines on its own", supplied && transporter.SupplyStock < transporter.Stats.Supply!.Capacity,
            $"ammo {SimWorld.AmmoOf(empty)}, transporter {transporter.SupplyPhase} stock {transporter.SupplyStock}");
        var reloaded = await FastForward(() => transporter.SupplyStock == transporter.Stats.Supply!.Capacity, 90, 8);
        Check("the transporter reloads at its supply centre", reloaded && transporter.SupplyCenterId == depot.Id,
            $"stock {transporter.SupplyStock}, centre {transporter.SupplyCenterId} vs {depot.Id}");

        // ---- F4 asks for ammunition; a right click on the depot reloads there
        _orders.Clear();
        _world.ScriptSetAmmo(empty.Id, 80);
        _selection.Select([empty.Id]);
        await Frames(3);
        Key(InputBindings.PrimaryKey(KeyActions.SupplyRequest));
        await Frames(3);
        Check("F4 asks for ammunition", _orders.OfType<RequestSupplyCommand>().Any(c => c.UnitIds.Contains(empty.Id)), OrderNames());
        _orders.Clear();
        _selection.Select([transporter.Id]);
        Key(InputBindings.PrimaryKey(KeyActions.HoldPosition)); // keep the transporter out of the next check
        await Frames(3);
        _world.Issue(new MoveCommand(_player, [transporter.Id], fx + 12, fy + 12));
        _world.ScriptSetAmmo(empty.Id, 0);
        _selection.Select([empty.Id]);
        var depotCell = depot.Footprint.Count > 0 ? depot.Footprint[depot.Footprint.Count / 2] : depot.Position.Cell;
        LookCell(depotCell.X, depotCell.Y, 26);
        await Frames(4);
        _orders.Clear();
        await Click(ScreenOf(depot), MouseButton.Right);
        await Frames(3);
        Check("right click on the supply centre sends the unit to reload", _orders.OfType<SupplyCommand>().Any(c => c.TargetUnitId == depot.Id), OrderNames());
        var full = await FastForward(() => !SimWorld.NeedsAmmo(empty), 90, 8);
        Check("the unit reloads at the supply centre", full, $"ammo {SimWorld.AmmoOf(empty)}, order {empty.Order}, at {empty.Position.Cell}");
        Look(empty, 14);
        await Shot("depot");
    }
}
