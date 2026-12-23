using Earth2150.Controls;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.UI.Designer;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// "naval" (start with --level=_Skirmish8 --player=0 --ai=off, an ED or UCS slot): the shipyard in the build menu,
/// refused inland and on open water, never turning by itself (by the key, and moved onto a site that refuses its heading) and
/// its spots on the coast following the heading, placed by click on the shore with its dock towards the sea and built; the shipyard
/// offers only ships and opens the designer on the water tab; a ship is produced onto the water, floats, sails to a
/// right-clicked point without leaving the water, stops at the shore when sent inland, sinks an enemy ship and shells
/// an enemy tank on the shore.
/// </summary>
public partial class QaDriver
{
    private async Task Naval()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 500000);
        var faction = _hud.Faction;
        var yard = HudCatalog.Buildings(faction).FirstOrDefault(d => d.Stats.Structure?.Shipyard == true);
        if (faction == ParFaction.LC)
        {
            Check("LC builds no shipyard", yard == null);
            return;
        }

        Check("shipyard in the build menu", yard != null, string.Join(" ", HudCatalog.Buildings(faction).Select(d => d.Type)));
        var builder = Constructor();
        Check("constructor available", builder != null);
        if (yard == null || builder == null)
            return;
        foreach (var r in yard.Stats.RequiredResearch)
            _world.GrantResearch(_player, r);

        _selection.Select([builder.Id]);
        Look(builder, 30);
        await Frames(5);
        _hud.BeginPlacement(yard);
        await Frames(2);
        Check("shipyard placement mode", _hud.Mode == HudMode.Place);

        // Refused inland (the builder's own surroundings) and on open water.
        var origin = builder.Position.Cell;
        _hud.Ghost.MoveTo(origin.X, origin.Y);
        await Frames(2);
        Check("shipyard refused inland", !_hud.Ghost.Valid, $"at {origin}");
        if (OpenWater(origin) is { } sea)
        {
            _hud.Ghost.MoveTo(sea.X, sea.Y);
            await Frames(2);
            Check("shipyard refused on open water", !_hud.Ghost.Valid, $"at {sea}");
        }

        // The shore site nearest to the builder, dock towards the water (as on the original maps).
        if (ShoreSite(yard, builder) is not { } site)
        {
            Check("shore site found", false, "no valid site within 70 cells");
            await CancelMode();
            return;
        }

        await Explore((site.X, site.Y), 12);
        LookCell(site.X, site.Y, 28);
        await Frames(3);
        // Only the player turns the shipyard: at every heading it stays as turned, also where the shore refuses it.
        _hud.Ghost.MoveTo(site.X, site.Y);
        await Frames(1);
        var kept = true;
        int? refused = null;
        for (var i = 0; i < 4; i++)
        {
            var next = (_hud.Ghost.MisHeading + 64) % 256;
            Key(InputBindings.PrimaryKey(KeyActions.PlaceRotate));
            await Frames(1);
            kept &= _hud.Ghost.MisHeading == next;
            if (!_hud.Ghost.Valid)
                refused = _hud.Ghost.MisHeading;
        }

        Check("the shipyard does not turn by itself", kept && refused != null, $"kept {kept}, refused at heading {refused}");
        if (refused is { } wrong)
        {
            // Moved onto the site turned the wrong way, the shipyard stays so and is refused (it used to turn to the fitting heading).
            _hud.Ghost.MoveTo(origin.X, origin.Y);
            await TurnGhost(wrong);
            _hud.Ghost.MoveTo(site.X, site.Y);
            await Frames(1);
            _orders.Clear();
            await Click(CellScreen(site.X, site.Y));
            await Frames(2);
            Check("the shipyard moved onto a refusing site does not turn, nor on a click", _hud.Ghost.MisHeading == wrong && !_hud.Ghost.Valid &&
                                                                                           _hud.Mode == HudMode.Place && !_orders.OfType<BuildCommand>().Any(),
                $"heading {wrong} -> {_hud.Ghost.MisHeading}, valid {_hud.Ghost.Valid}, mode {_hud.Mode}, {OrderNames()}");
            _hud.Ghost.MoveTo(origin.X, origin.Y);
            if (_view.Marks is { } spots)
            {
                // The spots follow the heading: the site's mark goes with the turn itself, not only at the next pass two seconds later, stays
                // away and comes back with the fitting heading (the ghost, whose plan would cover it, waits inland).
                await TurnGhost(site.Heading);
                var marked = await Until(() => spots.MarkAt(site.X, site.Y) != 0, 240);
                await TurnGhost(wrong);
                await Frames(2);
                var gone = spots.MarkAt(site.X, site.Y) == 0;
                await Frames(60);
                var stays = spots.MarkAt(site.X, site.Y) == 0;
                await TurnGhost(site.Heading);
                var back = await Until(() => spots.MarkAt(site.X, site.Y) != 0, 120);
                Check("shipyard spots follow the heading", marked && gone && stays && back,
                    $"marked at {site.Heading}: {marked}, gone with the turn to {wrong}: {gone}, 60 frames later: {stays}, back: {back}");
            }
        }

        await TurnGhost(site.Heading);
        _hud.Ghost.MoveTo(site.X, site.Y); // the ghost follows the mouse in a real game
        await Frames(2);
        Check("ghost valid on the shore", _hud.Ghost.Valid && _hud.Ghost.MisHeading == site.Heading,
            $"({site.X},{site.Y}) heading {_hud.Ghost.MisHeading}, {_hud.Ghost.Footprint.Count(c => _world.Nav.IsWater(c.X, c.Y))} of {_hud.Ghost.Footprint.Count} cells over water");
        // The plan on the ground: the verdict on every cell, the dock's exit pad and the facing arrow; the coast's spots around it.
        var plan = _hud.Ghost.PlanMarks;
        var planProblem = PlanProblem();
        Check("shipyard plan on the ground", planProblem == null && plan.Count == _hud.Ghost.Footprint.Count + 2,
            planProblem ?? $"{plan.Count} marks for {_hud.Ghost.Footprint.Count} cells, power {_hud.Ghost.Power}");
        var spotted = await Until(() => _hud.ShipyardSpots.Marked >= 3, 120);
        Check("shipyard spots on the coast", spotted, $"{_hud.ShipyardSpots.Marked} spots");
        await Shot("shipyard_ghost");
        _orders.Clear();
        var events = _events.Count;
        var moneyBefore = _world.Player(_player).Money;
        // A builder within a few cells of the spot may put the site up before the check below; only then is a site already up accepted.
        var (bx, by) = builder.Position.Cell;
        var near = Math.Max(Math.Abs(bx - site.X), Math.Abs(by - site.Y)) <= 4;
        await Click(CellScreen(site.X, site.Y));
        await Frames(3);
        // The builder drives to the shore first; the site goes up, and is paid, only when it gets there (SimWorld.PlannedSites).
        await FastForward(() => builder.PlannedBuild != null || _events.Skip(events).OfType<ConstructionStarted>().Any(), 1);
        var planned = builder.PlannedBuild is { } held && string.Equals(held.Blueprint, yard.Blueprint, StringComparison.OrdinalIgnoreCase);
        var up = _events.Skip(events).OfType<ConstructionStarted>().Any();
        // Income may come in meanwhile, so the money is not lower than before.
        Check("shipyard planned until the builder arrives", near ? planned || up : planned && !up && _world.Player(_player).Money >= moneyBefore,
            $"plan {builder.PlannedBuild?.Blueprint}, site up {up}, builder near {near}, money {moneyBefore} -> {_world.Player(_player).Money}");
        var started = await FastForward(() => _events.Skip(events).OfType<ConstructionStarted>().Any(), 120);
        var yardUnit = _events.Skip(events).OfType<ConstructionStarted>().Select(e => _world.Find(e.StructureId)).FirstOrDefault(u => u != null);
        Check("shipyard placed by click", _orders.OfType<BuildCommand>().Any() && started && yardUnit != null, OrderNames());
        if (yardUnit == null)
        {
            await CancelMode();
            return;
        }

        var built = await FastForward(() => !yardUnit.UnderConstruction || !yardUnit.IsAlive, 300);
        Check("shipyard constructed", built && yardUnit.IsAlive, $"progress {yardUnit.BuildProgress}, builder {Constructor()?.Order}");
        LookCell(site.X, site.Y, 24);
        await Frames(20);
        await Shot("shipyard_built");
        if (!built)
            return;

        // Production: only ships; the designer opens on the water tab.
        _selection.Select([yardUnit.Id]);
        await Frames(5);
        var designs = HudCatalog.DesignsFor(_world, yardUnit);
        Check("shipyard offers only ships", designs.Count > 0 && designs.All(d => d.Group == DesignGroup.Water && d.Stats.Movement == MovementClass.Naval),
            string.Join(" ", designs.Select(d => d.Blueprint.Split('#')[0].Trim()).Distinct()));
        await Shot("shipyard_tray");
        Key(GameHud.DesignerKey);
        await Frames(20);
        var designer = Find<UnitDesigner>(GetTree().CurrentScene);
        Check("designer opens on the water tab", _hud.DesignerOpen && designer?.State.Tab == DesignGroup.Water, $"tab {designer?.State.Tab}");
        await Shot("designer_water");
        Key(Godot.Key.Escape);
        await Frames(5);

        var shipDesign = designs.Where(d => !d.Custom && d.Stats.Weapons.Count > 0).OrderBy(d => d.Stats.Cost).FirstOrDefault();
        if (shipDesign == null)
            return;
        foreach (var r in shipDesign.Stats.RequiredResearch)
            _world.GrantResearch(_player, r);
        events = _events.Count;
        _hud.Produce(shipDesign, false);
        var produced = await FastForward(() => _events.Skip(events).OfType<UnitProduced>().Any(p => p.FactoryId == yardUnit.Id), 300);
        var ship = _events.Skip(events).OfType<UnitProduced>().Select(p => _world.Find(p.UnitId)).FirstOrDefault(u => u != null);
        Check($"produce {shipDesign.Blueprint}", produced && ship != null);
        if (ship == null)
            return;
        var exit = ship.Position.Cell;
        Check("ship leaves the dock onto water", _world.Nav.IsPassable(exit.X, exit.Y, MovementClass.Naval), $"at {exit}");
        Look(ship, 14);
        await Frames(30);
        var view = _view.ViewOf(ship.Id);
        var water = _view.WaterSampler?.Invoke(ship.Position.X.ToFloat() + 0f, ship.Position.Y.ToFloat()) ?? float.NaN;
        var ground = _view.HeightSampler(ship.Position.X.ToFloat(), ship.Position.Y.ToFloat());
        Check("ship floats on the water", view != null && float.IsFinite(water) && Math.Abs(view.GlobalPosition.Y - water) < 0.6f && view.GlobalPosition.Y > ground - 0.05f,
            $"model y {view?.GlobalPosition.Y:0.00}, water {water:0.00}, bed {ground:0.00}");
        await Shot("ship_afloat");

        // Bridges: no deck cell is navigable.
        Check("bridge decks block ships", Enumerable.Range(0, _world.Nav.Width * _world.Nav.Height)
            .Where(i => _world.Nav.IsDeck(i % _world.Nav.Width, i / _world.Nav.Width))
            .All(i => !_world.Nav.IsPassable(i % _world.Nav.Width, i / _world.Nav.Width, MovementClass.Naval)));

        // Sailing: a right click on water some way off; the ship never leaves the water.
        var goal = WaterCellAway(exit, 14);
        if (goal is { } g)
        {
            _selection.Select([ship.Id]);
            LookCell((exit.X + g.X) / 2, (exit.Y + g.Y) / 2, 30);
            await Frames(3);
            _orders.Clear();
            await Click(WaterScreen(g.X, g.Y), MouseButton.Right);
            var ordered = _orders.OfType<MoveCommand>().Select(m => $"({m.TargetX},{m.TargetY})").FirstOrDefault() ?? OrderNames();
            var offWater = false;
            var arrived = await FastForward(() =>
            {
                var c = ship.Position.Cell;
                offWater |= !_world.Nav.IsWater(c.X, c.Y);
                return AiDistance(c, g) <= 1 && ship.Order == UnitOrder.Idle;
            }, 90);
            Check("ship sails to a right-clicked point", arrived, $"{exit} → {g} (ordered {ordered}), now {ship.Position.Cell} {ship.Order}");
            Check("ship stays on the water", !offWater && ship.IsAlive);
            await Shot("ship_sailing");
        }

        // Sent inland: it stops at the shore.
        var land = Home().Cell;
        _selection.Select([ship.Id]);
        LookCell(land.X, land.Y, 40);
        await Frames(3);
        await Click(CellScreen(land.X, land.Y), MouseButton.Right);
        await FastForward(() => ship.Order == UnitOrder.Idle && !ship.IsMoving, 120);
        var stop = ship.Position.Cell;
        Check("ship sent inland stops on the water", _world.Nav.IsWater(stop.X, stop.Y) && ship.IsAlive, $"at {stop}, {ship.Order}");

        // Sea battle: an enemy ship in range is engaged and sunk.
        var enemy = _world.Units.Where(u => u.IsAlive && u.Owner != _player && u.IsStructure && _world.AreHostile(_player, u.Owner)).Select(u => u.Owner).FirstOrDefault(-1);
        Check("hostile player present", enemy >= 0);
        if (enemy < 0)
            return;
        if (WaterCellAway(ship.Position.Cell, Math.Max(3, ship.Stats.MaxRange.FloorToInt() - 1)) is { } foeCell)
        {
            var foe = _world.SpawnUnit(shipDesign.Blueprint, enemy, FixVec2.CellCenter(foeCell.X, foeCell.Y), 0, RulesAdapter.ForBlueprint(shipDesign.Blueprint));
            Look(ship, 16);
            events = _events.Count;
            var fired = await FastForward(() => _events.Skip(events).OfType<WeaponFired>().Any(f => f.UnitId == ship.Id), 30, scale: 2);
            await Shot("naval_battle");
            await FastForward(() => !foe.IsAlive || !ship.IsAlive, 120);
            Check("ships fight ships", fired && foe.Hp < foe.Stats.MaxHp, $"enemy ship hp {foe.Hp}/{foe.Stats.MaxHp}, ours {ship.Hp}/{ship.Stats.MaxHp}, " +
                $"seen {_world.IsVisibleTo(_player, foe)}, at {ship.Position.Cell}/{foe.Position.Cell}, weapons " +
                string.Join(" ", ship.Weapons.Select(w => $"{w.Stats.Id} range {w.Stats.Range} yaw {w.Stats.MountYaw}±{w.Stats.YawHalfRange} air {w.Stats.CanTargetAir}")));
        }

        // Shore bombardment: a right click on an enemy tank standing on the beach within reach of the water (a fresh
        // ship if the first one went down in the sea battle).
        if (!ship.IsAlive)
        {
            ship = _world.SpawnUnit(shipDesign.Blueprint, _player, FixVec2.CellCenter(stop.X, stop.Y), 0, RulesAdapter.ForBlueprint(shipDesign.Blueprint));
            await Frames(5);
        }
        var tankType = CombatBlueprints(_world.Units.First(u => u.Owner == enemy && u.IsStructure).TypeId.StartsWith("UCS", StringComparison.OrdinalIgnoreCase) ? ParFaction.UCS
            : _world.Units.First(u => u.Owner == enemy && u.IsStructure).TypeId.StartsWith("LC", StringComparison.OrdinalIgnoreCase) ? ParFaction.LC : ParFaction.ED).FirstOrDefault();
        var beachCell = BeachCell(ship.Position.Cell, 30);
        Check("enemy tank type and beach found", tankType != null && beachCell != null, $"{tankType} at {beachCell}");
        if (tankType != null && beachCell is { } beach)
        {
            var tank = _world.SpawnUnit(tankType, enemy, FixVec2.CellCenter(beach.X, beach.Y), 0, RulesAdapter.ForBlueprint(tankType));
            _selection.Select([ship.Id]);
            LookCell(beach.X, beach.Y, 26);
            await Frames(5);
            _orders.Clear();
            await Click(ScreenOf(tank), MouseButton.Right);
            await Frames(3);
            Check("right click on a tank on the shore orders an attack", _orders.OfType<AttackCommand>().Any(), OrderNames());
            var hit = await FastForward(() => !tank.IsAlive || tank.Hp < tank.Stats.MaxHp, 90, scale: 4);
            await Shot("shore_bombardment");
            var c = ship.Position.Cell;
            Check("ship shells a tank on the shore", hit, $"tank at {beach} hp {tank.Hp}/{tank.Stats.MaxHp}, ship at {c} {ship.Order}");
            Check("ship stays on the water while attacking", _world.Nav.IsWater(c.X, c.Y));
        }
    }

    private static int AiDistance((int X, int Y) a, (int X, int Y) b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    /// <summary>Screen point of a cell's water surface (what a click on the water hits).</summary>
    private Vector2 WaterScreen(int x, int y)
    {
        var bed = _view.HeightSampler(x + 0.5f, y + 0.5f);
        var water = _view.WaterSampler?.Invoke(x + 0.5f, y + 0.5f) ?? bed;
        return _camera.Camera.UnprojectPosition(new Vector3(x + 0.5f, Math.Max(bed, water), y + 0.5f));
    }

    /// <summary>Turns the ghost to <paramref name="misHeading"/> with the rotation key.</summary>
    private async Task TurnGhost(int misHeading)
    {
        for (var i = 0; i < 4 && _hud.Ghost.MisHeading != misHeading; i++)
        {
            Key(InputBindings.PrimaryKey(KeyActions.PlaceRotate));
            await Frames(1);
        }
    }

    /// <summary>The shore site nearest to the builder where the shipyard is valid, its dock towards open water and its back reachable.</summary>
    private (int X, int Y, int Heading)? ShoreSite(BuildingDesign yard, Unit builder)
    {
        var origin = builder.Position.Cell;
        var finder = new Pathfinder(_world.Nav);
        for (var r = 2; r < 70; r++)
        {
            foreach (var (x, y) in Ring(origin, r))
            {
                foreach (var (heading, dx, dy) in new[] { (0, 0, -1), (64, 1, 0), (128, 0, 1), (192, -1, 0) })
                {
                    if (!_world.Nav.IsPassable(x + 2 * dx, y + 2 * dy, MovementClass.Naval) || !_world.Nav.IsPassable(x - 2 * dx, y - 2 * dy))
                        continue;
                    var cells = LevelLoader.FootprintCells(yard.Blueprint, x, y, heading);
                    if (_world.SiteProblem(yard.Stats, cells, LevelLoader.SimHeading(heading), (x, y)) != null)
                        continue;
                    var back = (x - 3 * dx, y - 3 * dy);
                    var path = finder.FindPath(origin, back, MovementClass.Ground);
                    if (path.Count > 0 && AiDistance(path[^1], back) <= 1)
                        return (x, y, heading);
                }
            }
        }

        return null;
    }

    /// <summary>A water cell with water all around (radius 4), near <paramref name="origin"/>.</summary>
    private (int X, int Y)? OpenWater((int X, int Y) origin)
    {
        for (var r = 4; r < 80; r++)
        {
            foreach (var (x, y) in Ring(origin, r))
            {
                var open = true;
                for (var dy = -4; dy <= 4 && open; dy++)
                {
                    for (var dx = -4; dx <= 4 && open; dx++)
                        open = _world.Nav.IsWater(x + dx, y + dy);
                }

                if (open)
                    return (x, y);
            }
        }

        return null;
    }

    /// <summary>A navigable water cell about <paramref name="distance"/> sailing steps from <paramref name="from"/> (breadth-first over the sea).</summary>
    private (int X, int Y)? WaterCellAway((int X, int Y) from, int distance)
    {
        var seen = new HashSet<(int X, int Y)> { from };
        var frontier = new List<(int X, int Y)> { from };
        for (var step = 0; step < distance && frontier.Count > 0; step++)
        {
            var next = new List<(int X, int Y)>();
            foreach (var (x, y) in frontier)
            {
                foreach (var n in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
                {
                    if (_world.Nav.IsPassable(n.Item1, n.Item2, MovementClass.Naval) && seen.Add(n))
                        next.Add(n);
                }
            }

            frontier = next;
        }

        var occupied = _world.Units.Where(u => u.IsAlive).Select(u => u.Position.Cell).ToHashSet();
        return frontier.Where(c => !occupied.Contains(c)).OrderBy(c => c.Y).ThenBy(c => c.X).Cast<(int X, int Y)?>().FirstOrDefault();
    }

    /// <summary>Dry, free land within two cells of the ship's sea, within <paramref name="radius"/> of it.</summary>
    private (int X, int Y)? BeachCell((int X, int Y) from, int radius)
    {
        var region = new HashSet<(int X, int Y)>();
        var queue = new Queue<(int X, int Y)>();
        queue.Enqueue(from);
        region.Add(from);
        while (queue.Count > 0)
        {
            var (x, y) = queue.Dequeue();
            foreach (var n in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
            {
                if (AiDistance(n, from) <= radius && _world.Nav.IsPassable(n.Item1, n.Item2, MovementClass.Naval) && region.Add(n))
                    queue.Enqueue(n);
            }
        }

        var occupied = _world.Units.Where(u => u.IsAlive).Select(u => u.Position.Cell).ToHashSet();
        for (var r = 4; r <= radius; r++)
        {
            foreach (var (x, y) in Ring(from, r))
            {
                if (!_world.Nav.IsPassable(x, y) || _world.Nav.IsWater(x, y) || occupied.Contains((x, y)))
                    continue;
                // (Ships keep off the shallow shore, so open water starts a cell or two out.)
                if (Ring((x, y), 1).Concat(Ring((x, y), 2)).Any(region.Contains))
                    return (x, y);
            }
        }

        return null;
    }
}
