using Earth2150.Core;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "routes" (Simulation SimWorld.Routes, issue #6), played like a player: a right click with a container transporter
/// on a mine makes it the transporter's mine, and the nearest refinery it then unloads at is kept; its route shows as a line on
/// the ground; the "Entladeort" button and a click on another refinery change its refinery; a right click with a digging harvester
/// on ore sets its harvest point, where it digs, and the "Abbauort" button and a click on ore move it. Screenshots: routes_mine,
/// routes_point. Best with --ai=off.
/// </summary>
public partial class QaDriver
{
    private async Task RoutesScenario()
    {
        if (!await RequireGame())
            return;
        if (RichestOre() is not { } field)
        {
            Check("ore for the route checks", false);
            return;
        }

        var mine = SpawnFinished("EDBMI", field);
        SpawnFinished("EDBPP", (field.X + 8, field.Y));
        var refinery = SpawnFinished("EDBRE", (field.X - 10, field.Y));
        if (mine == null || refinery == null)
        {
            Check("a mine and a refinery", false, $"{mine?.TypeId} {refinery?.TypeId}");
            return;
        }

        foreach (var unit in _world.Units.Where(u => u.Owner == _player && u.TypeId == TransporterBlueprint).ToList())
            _world.ScriptKillUnit(unit.Id);
        var cell = FreeCellNear((field.X, field.Y - 8), 3);
        var carrier = _world.SpawnUnit(TransporterBlueprint, _player, FixVec2.CellCenter(cell.X, cell.Y), 0, RulesAdapter.ForBlueprint(TransporterBlueprint));
        _selection.Select([carrier.Id]);
        LookCell(field.X, field.Y, 22);
        await Frames(4);
        _orders.Clear();
        await Click(ScreenOf(mine), MouseButton.Right);
        await Frames(3);
        Check("a right click on a mine makes it the transporter's mine",
            _orders.OfType<SetContainerSourceCommand>().Any(c => c.BuildingId == mine.Id) && carrier.RouteSource == mine.Id && carrier.RouteSet,
            $"{OrderNames()}, source {carrier.RouteSource} vs {mine.Id}");
        var money = _world.Player(_player).Money;
        var delivered = await FastForward(() => _world.Player(_player).Money >= money + SimWorld.CreditsPerContainer, 120, 8);
        Look(carrier, 14);
        await Shot("mine");
        // The refinery: the nearest of the switched-on ones (the level's may come first), kept for the next trip.
        var kept = carrier.RouteDestination;
        Check("it delivers to the refinery it found", delivered && kept != 0, $"money {money} -> {_world.Player(_player).Money}, destination {kept}");
        money = _world.Player(_player).Money;
        var again = await FastForward(() => _world.Player(_player).Money >= money + SimWorld.CreditsPerContainer, 120, 8);
        Check("and keeps it for the next trip", again && carrier.RouteDestination == kept && carrier.RouteSource == mine.Id,
            $"destination {carrier.RouteDestination} vs {kept}, source {carrier.RouteSource}");
        _selection.Select([carrier.Id]);
        await Frames(3);
        Check("the selected transporter's route shows as a line on the ground", _hud.RouteLineCount == 1, $"{_hud.RouteLineCount} lines");
        if (kept != refinery.Id)
        {
            _orders.Clear();
            _hud.BeginRouteDestination();
            LookCell(refinery.Position.Cell.X, refinery.Position.Cell.Y, 22);
            await Frames(4);
            await Click(ScreenOf(refinery));
            await Frames(3);
            Check("the Entladeort button and a click on a refinery set the transporter's refinery",
                _orders.OfType<SetContainerDestinationCommand>().Any(c => c.BuildingId == refinery.Id) && carrier.RouteDestination == refinery.Id && _hud.Mode == UI.HudMode.None,
                $"{OrderNames()}, destination {carrier.RouteDestination} vs {refinery.Id}, mode {_hud.Mode}");
        }

        // A digging harvester (UCS) sent to a cell of ore.
        var diggerType = GameAssets.Loadouts.Select(UnitComposer.Blueprint).Distinct()
            .FirstOrDefault(b => RulesAdapter.ForBlueprint(b).Harvest is { Mode: HarvestMode.Dig });
        var ore = Ring(field, 3).Concat(Ring(field, 4)).FirstOrDefault(c => _world.Resources[c.X, c.Y] > 0 && _world.Nav.IsPassable(c.X, c.Y));
        if (diggerType == null || ore == default)
        {
            Check("a digging harvester and an ore cell", false, $"{diggerType} {ore}");
            return;
        }

        var start = FreeCellNear((field.X + 6, field.Y + 8), 3);
        var digger = _world.SpawnUnit(diggerType, _player, FixVec2.CellCenter(start.X, start.Y), 0, RulesAdapter.ForBlueprint(diggerType));
        _world.Issue(new StopCommand(_player, [digger.Id]));
        _selection.Select([digger.Id]);
        LookCell(ore.X, ore.Y, 18);
        await Frames(4);
        _orders.Clear();
        await Click(CellScreen(ore.X, ore.Y), MouseButton.Right);
        await Frames(3);
        Check("a right click on ore sets the harvester's point", _orders.OfType<SetHarvestPointCommand>().Any() && digger.HarvestPointSet,
            $"{OrderNames()}, point set {digger.HarvestPointSet}");
        var digging = await FastForward(() => digger.Harvest == HarvestState.Loading, 60, 4);
        Look(digger, 12);
        await Shot("point");
        Check("it digs at its point", digging && Math.Max(Math.Abs(digger.Position.Cell.X - ore.X), Math.Abs(digger.Position.Cell.Y - ore.Y)) <= 2,
            $"{digger.Harvest} at {digger.Position.Cell}, point {ore}");
        var other = Ring(field, 2).Concat(Ring(field, 5)).FirstOrDefault(c => c != ore && _world.Resources[c.X, c.Y] > 0 && _world.Nav.IsPassable(c.X, c.Y));
        if (other != default)
        {
            _orders.Clear();
            _hud.BeginRouteSource();
            LookCell(other.X, other.Y, 18);
            await Frames(4);
            await Click(CellScreen(other.X, other.Y));
            await Frames(3);
            Check("the Abbauort button and a click on ore move the harvester's point",
                _orders.OfType<SetHarvestPointCommand>().Any(c => (c.X, c.Y) == other) && digger.HarvestPoint == other,
                $"{OrderNames()}, point {digger.HarvestPoint} vs {other}");
        }
        _world.ScriptKillUnit(digger.Id);
        _world.ScriptKillUnit(carrier.Id);
    }
}
