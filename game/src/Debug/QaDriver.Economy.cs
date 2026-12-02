using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "economy" (start with <c>--level=_Skirmish8 --player=N --ai=off</c>): the add-on of the slot's power
/// plant (LC: a solar cell, UCS: a reactor; ED has none to test) through the HUD's placement — a site away from the plant
/// refused, one touching it placed, attached and adding its power when finished; the production loop repeating the
/// queue; self-destruction started, stopped and run out; a construction site cancelled by it with the unbuilt part
/// refunded. Shots: economy_addon_ghost, economy_addon_built, economy_countdown.
/// </summary>
public partial class QaDriver
{
    private async Task EconomyScenario()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 50000);

        // ---- add-ons (LC solar cells, UCS reactors)
        var plant = _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive && !u.UnderConstruction && u.Stats.Structure?.AddOn != null &&
                                                     _world.AddOnRoom(u) > 0);
        if (plant == null)
        {
            GD.Print($"QA NOTE economy: no building with room for add-ons for player {_player} ({_hud.Faction})");
        }
        else
        {
            var addOnType = HudCatalog.BuildingType(plant.Stats.Structure!.AddOn!);
            var before = _world.PlantOutput(plant);
            var attached = _world.AddOnsOf(plant).Count();
            _selection.Select([plant.Id]);
            Look(plant, 24);
            await Frames(3);
            Check("command card offers the add-on", _hud.AddOnMaster(_hud.Current, addOnType) == plant, $"{plant.TypeId}: {addOnType}");
            _hud.BeginAddOn(addOnType);
            await Frames(1);
            Check("add-on placement mode", _hud.Mode == HudMode.Place && _hud.Ghost.AddOnMaster == plant, _hud.Mode.ToString());
            var (px, py) = plant.Position.Cell;
            _hud.Ghost.MoveTo(px + 9, py + 9);
            await Frames(2);
            Check("a site away from the plant is refused", !_hud.Ghost.Valid);
            (int X, int Y)? site = null;
            for (var r = 1; r <= 6 && site == null; r++)
            {
                for (var dy = -r; dy <= r && site == null; dy++)
                {
                    for (var dx = -r; dx <= r && site == null; dx++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                            continue;
                        _hud.Ghost.MoveTo(px + dx, py + dy);
                        if (_hud.Ghost.Valid)
                            site = (px + dx, py + dy);
                    }
                }
            }

            Check("a touching site fits", site != null);
            if (site is { } s)
            {
                LookCell(s.X, s.Y, 22);
                await Frames(3);
                _hud.Ghost.MoveTo(s.X, s.Y);
                await Shot("addon_ghost");
                _orders.Clear();
                var events = _events.Count;
                await Click(CellScreen(s.X, s.Y));
                await Frames(3);
                // While LC's solar cell waits in the delivery queue its plan lies on the ground, placeable (UI.PlannedBuildings).
                if (_world.Player(_player).Deliveries.Any(d => d.Parent == plant.Id) && _view.Marks is { } marks)
                {
                    var cells = World.LevelLoader.FootprintCells(_hud.Ghost.Design?.Blueprint ?? plant.Stats.Structure!.AddOn!, s.X, s.Y, _hud.Ghost.MisHeading);
                    var placeable = cells.Count(c => marks.MarkAt(c.X, c.Y) is var m && m != 0 && (m & World.PlacementMarks.BlockingBit) == 0 &&
                                                     m - 1 != World.PlacementMarks.BlockedFrame);
                    Check("add-on on order planned on the ground", _hud.PlannedBuildings.Count >= 1 && placeable == cells.Count,
                        $"planned {_hud.PlannedBuildings.Count}, placeable marks {placeable} of {cells.Count}");
                    await Shot("addon_planned");
                }

                // LC's solar cell starts on the delivery queue's next look (21 ticks) and joins the plant when it touches down.
                var started = await Until(() => _events.Skip(events).OfType<ConstructionStarted>().Any(), 90);
                var addOn = _events.Skip(events).OfType<ConstructionStarted>().Select(e => _world.Find(e.StructureId)).FirstOrDefault(u => u != null);
                Check("add-on placed", _orders.OfType<AddOnCommand>().Any() && started && addOn != null, $"{OrderNames()}, add-on {addOn?.TypeId}");
                // With its built-in equipment, as a level places it (LC's solar cell: its panel LCCSB, RulesAdapter.AddOnOf).
                Check("add-on with its built-in equipment", addOn?.TypeId == World.RulesAdapter.BuildingBlueprint(HudCatalog.ChassisOf(plant.Stats.Structure!.AddOn!), []),
                    $"{addOn?.TypeId}");
                if (addOn != null)
                {
                    await FastForward(() => !addOn.UnderConstruction || !addOn.IsAlive, 120);
                    Check("attached, the plant gives more power", addOn.AddOnOf == plant.Id && _world.PlantOutput(plant) > before && _world.AddOnsOf(plant).Count() == attached + 1,
                        $"of {addOn.AddOnOf} (plant {plant.Id}, alive {addOn.IsAlive}), {before} → {_world.PlantOutput(plant)}, add-ons {attached} → {_world.AddOnsOf(plant).Count()}");
                    Look(plant, 22);
                    await Frames(5);
                    await Shot("addon_built");
                }
            }

            await CancelMode();
        }

        // ---- production loop
        var factory = _world.Units.Where(u => u.Owner == _player && u.IsAlive && !u.UnderConstruction && u.Stats.Structure?.Role == StructureRole.Factory &&
                                              !u.Stats.Structure.Shipyard && u.ProductionQueue.Count == 0).OrderBy(u => u.Id).FirstOrDefault();
        Check("a factory for the loop", factory != null);
        if (factory != null && HudCatalog.DesignsFor(_world, factory).FirstOrDefault(d => d.Group == DesignGroup.Land && !d.Custom) is { } design)
        {
            foreach (var r in design.Stats.RequiredResearch)
                _world.GrantResearch(_player, r);
            _selection.Select([factory.Id]);
            await Frames(3);
            _hud.ToggleProductionLoop();
            _hud.Produce(design, false);
            await Frames(3);
            var produced = 0;
            var loopEvents = _events.Count;
            await FastForward(() => (produced = _events.Skip(loopEvents).OfType<UnitProduced>().Count(p => p.FactoryId == factory.Id)) >= 2, 400);
            Check("the loop repeats the queue", factory.ProductionLoop && produced >= 2 && factory.ProductionQueue.Count == 1,
                $"loop {factory.ProductionLoop}, produced {produced}, queue {factory.ProductionQueue.Count}");
            _hud.ToggleProductionLoop();
            await Frames(3);
            Check("the loop switches off", !factory.ProductionLoop);
        }

        // ---- self-destruction: started, stopped, run out
        var victim = _world.Units.Where(u => u.Owner == _player && u.IsAlive && !u.UnderConstruction && u.IsStructure && u.Stats.Works == WorksKind.None &&
                                             u.Stats.Structure?.Role is not (StructureRole.Factory or StructureRole.PowerPlant))
            .OrderBy(u => u.Stats.Cost).FirstOrDefault();
        Check("a building to destroy", victim != null);
        if (victim != null)
        {
            _selection.Select([victim.Id]);
            Look(victim, 22);
            await Frames(3);
            _hud.ToggleSelfDestruct();
            await Until(() => victim.SelfDestructTicks > 0, 10);
            Check("self-destruction counts down", victim.SelfDestructTicks is > 0 and <= SimWorld.SelfDestructTicks, $"{victim.SelfDestructTicks}");
            await Frames(10);
            await Shot("countdown");
            _hud.ToggleSelfDestruct();
            await Until(() => victim.SelfDestructTicks == 0, 10);
            Check("pressed again it stops", victim.SelfDestructTicks == 0 && victim.IsAlive);
            _hud.ToggleSelfDestruct();
            await Until(() => victim.SelfDestructTicks > 0, 10);
            await FastForward(() => !victim.IsAlive || _world.Find(victim.Id) == null, 15);
            Check("destroyed after 10 seconds", _world.Find(victim.Id) == null || !victim.IsAlive);
        }

        // ---- a construction site cancelled: the unbuilt part comes back (LC has no sites: an order taken back from the queue)
        var power = HudCatalog.Buildings(_hud.Faction).FirstOrDefault(b => b.Stats.Structure?.Role == StructureRole.PowerPlant);
        var origin = Home().Cell;
        if (power is { Stats.Structure.DeliveredBy: not null } && BuildingSite(power, origin) is { } order)
        {
            // Without the money it waits in the queue, unpaid, for as long as it takes.
            var money = _world.Player(_player).Money;
            _world.SetMoney(_player, 0);
            var events = _events.Count;
            _world.Issue(new BuildCommand(_player, [], power.Blueprint, order.X, order.Y, World.LevelLoader.SimHeading(128)));
            await Until(() => _hud.WaitingDeliveries(power.Type) > 0, 30);
            Check("an order in the queue", _hud.WaitingDeliveries(power.Type) == 1, $"{_hud.WaitingDeliveries(power.Type)} waiting");
            _hud.CancelDelivery(power); // the tile's right-click
            await Frames(60);
            Check("taken back before it starts", _hud.WaitingDeliveries(power.Type) == 0 && !_events.Skip(events).OfType<ConstructionStarted>().Any() &&
                                                 _world.Player(_player).Money == 0, $"money {_world.Player(_player).Money}");
            _world.SetMoney(_player, money);
        }
        else if (power != null && BuildingSite(power, origin) is { } spot)
        {
            var money = _world.Player(_player).Money;
            var events = _events.Count;
            _world.Issue(new BuildCommand(_player, [], power.Blueprint, spot.X, spot.Y, World.LevelLoader.SimHeading(128)));
            var started = await Until(() => _events.Skip(events).OfType<ConstructionStarted>().Any(), 30);
            var siteUnit = _events.Skip(events).OfType<ConstructionStarted>().Select(e => _world.Find(e.StructureId)).FirstOrDefault(u => u != null);
            Check("a site to cancel", started && siteUnit != null);
            if (siteUnit != null)
            {
                _selection.Select([siteUnit.Id]);
                await Frames(3);
                _hud.ToggleSelfDestruct();
                var cancelEvents = _events.Count;
                await FastForward(() => _events.Skip(cancelEvents).OfType<ConstructionCancelled>().Any(), 15);
                var refund = _events.Skip(cancelEvents).OfType<ConstructionCancelled>().Sum(e => e.Refund);
                Check("the unbuilt part is refunded", refund > 0 && refund < power.Stats.Cost && _world.Find(siteUnit.Id) == null,
                    $"paid {power.Stats.Cost}, refund {refund}, money {money} → {_world.Player(_player).Money}");
            }
        }
    }

    /// <summary>The nearest anchor around <paramref name="origin"/> where the simulation lets the building stand (heading 128).</summary>
    private (int X, int Y, List<(int X, int Y)> Cells)? BuildingSite(BuildingDesign design, (int X, int Y) origin)
    {
        for (var r = 3; r <= 30; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                        continue;
                    var cells = World.LevelLoader.FootprintCells(design.Blueprint, origin.X + dx, origin.Y + dy, 128);
                    if (_world.SiteProblem(design.Stats, cells, World.LevelLoader.SimHeading(128), (origin.X + dx, origin.Y + dy)) == null)
                        return (origin.X + dx, origin.Y + dy, cells);
                }
            }
        }

        return null;
    }
}
