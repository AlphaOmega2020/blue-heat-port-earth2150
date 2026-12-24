using Earth2150.Camera;
using Earth2150.Menu;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "stealth" (Simulation SimWorld.Teleport and SimWorld.Stealth; start with a skirmish level and
/// <c>--ai=off</c>): two teleporters (UCSBTE) with a power plant beside each are connected by a right click with the
/// first one selected; a tank sent onto the first one's pad with a right click comes out at the second one's door. Then
/// a UCS shadow generator (objdef's "UCSUML1 # UCSWSH1") stands next to an armed enemy tank that holds its position: it is
/// hidden from the enemy, not shot at and drawn see-through for its owner, until an enemy screamer (objdef's
/// "EDUOH1 # EDSCREAMER1", radar and jammer) is placed beside it: then it is seen, shot at and jammed. The vehicles drawn
/// see-through follow the player watched, as in a replay (QaDriver.WatchedPlayer.cs). Zoomed out far while it is hidden, its far
/// model is see-through too, and opaque once the screamer has revealed it. Screenshots: stealth_linked, stealth_teleported,
/// stealth_hidden, stealth_hidden_far, stealth_detected.
/// </summary>
public partial class QaDriver
{
    private async Task StealthScenario()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 500000);
        var anchor = _world.Units.Where(u => u.Owner == _player && u.IsAlive && !u.IsStructure).OrderBy(u => u.Id).FirstOrDefault()
                     ?? _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive);
        var enemy = _world.Units.Where(u => u.IsAlive && _world.AreHostile(_player, u.Owner)).Select(u => u.Owner).OrderBy(p => p).FirstOrDefault(-1);
        if (anchor == null || enemy < 0)
        {
            Check("own units and an enemy player", false, $"anchor {anchor?.Id}, enemy {enemy}");
            return;
        }

        // ---- teleporters: placed with a power plant beside each, connected by a right click
        var teleporterBlueprint = RulesAdapter.BuildingBlueprint("UCSBTE", []);
        var teleporterStats = RulesAdapter.ForBlueprint(teleporterBlueprint);
        Check("UCSBTE is a teleporter with a pad and a door", teleporterStats.Structure is { Role: StructureRole.Teleporter, Entry: not null, Exit: not null },
            $"{teleporterStats.Structure?.Role} pad {teleporterStats.Structure?.Entry} door {teleporterStats.Structure?.Exit}");
        var home = anchor.Position.Cell;
        var a = PlaceTeleporter((home.X + 10, home.Y), teleporterBlueprint, teleporterStats);
        var b = PlaceTeleporter((home.X + 10, home.Y + 26), teleporterBlueprint, teleporterStats);
        if (a == null || b == null)
        {
            Check("room for two teleporters", false);
            return;
        }

        await FastForward(() => _world.IsTeleporterWorking(a) && _world.IsTeleporterWorking(b), SimWorld.PowerRetryTicks / (double)SimWorld.TicksPerSecond + 6);
        Check("both teleporters are powered", _world.IsTeleporterWorking(a) && _world.IsTeleporterWorking(b), $"{a.HasPower} {b.HasPower}");
        _selection.Select([a.Id]);
        Look(b, 26);
        await Frames(6);
        // On the pad's cell, not the middle of the model: from a flatter view the ray passes through the model there and meets the
        // ground behind it.
        var padB = _world.TeleporterPad(b);
        await Click(CellScreen(padB.X, padB.Y), MouseButton.Right);
        await FastForward(() => a.TeleportDestinationId == b.Id, 2);
        Check("a right click on another teleporter connects the selected one", a.TeleportDestinationId == b.Id && b.TeleportDestinationId == 0,
            $"a → {a.TeleportDestinationId}, b → {b.TeleportDestinationId}");
        Look(a, 20);
        _selection.Select([a.Id]);
        await Frames(10);
        await Shot("linked");

        var design = HudCatalog.Designs(_hud.Faction).FirstOrDefault(d => d.Group == DesignGroup.Land && d.Stats.Movement == Simulation.Navigation.MovementClass.Ground)
                     ?? HudCatalog.Designs(_hud.Faction).First(d => d.Group == DesignGroup.Land);
        var start = FreeCellNear((a.Position.Cell.X + 6, a.Position.Cell.Y + 4), 4);
        var tank = _world.SpawnUnit(design.Blueprint, _player, FixVec2.CellCenter(start.X, start.Y), 0, design.Stats);
        var jumps = new List<UnitTeleported>();
        void Jumps(IReadOnlyList<SimEvent> events) => jumps.AddRange(events.OfType<UnitTeleported>());
        _view.TickEvents += Jumps;
        _selection.Select([tank.Id]);
        await Frames(4);
        _orders.Clear();
        var padA = _world.TeleporterPad(a);
        await Click(CellScreen(padA.X, padA.Y), MouseButton.Right);
        await FastForward(() => jumps.Any(j => j.UnitId == tank.Id), 30);
        _view.TickEvents -= Jumps;
        var door = _world.ExitCell(b);
        Check("a tank sent onto the pad comes out at the other teleporter", jumps.Any(j => j.UnitId == tank.Id && j.ToId == b.Id) &&
            Math.Abs(tank.Position.Cell.X - door.X) <= 2 && Math.Abs(tank.Position.Cell.Y - door.Y) <= 2,
            $"tank at {tank.Position.Cell}, door {door}, {jumps.Count} jumps, pad {padA}, " +
            (_orders.OfType<MoveCommand>().FirstOrDefault() is { } move ? $"sent to ({move.TargetX}, {move.TargetY})" : OrderNames()));
        Look(b, 18);
        _selection.Select([tank.Id]);
        await Frames(12);
        await Shot("teleported");

        // ---- stealth: a shadow generator beside an armed enemy, then an enemy screamer
        var shadowStats = RulesAdapter.ForBlueprint("UCSUML1 # UCSWSH1");
        Check("UCSWSH1 is a shadow generator", shadowStats.Sensor is { ShadowRange: 1 }, $"{shadowStats.Sensor}");
        // Open ground east of it for the guard below, with nothing else in the guard's reach.
        var spots = FreeCells((home.X - 12, home.Y + 12), 3000, 6);
        bool Alone((int X, int Y) c) => _world.Units.All(u => u.Layer != SimWorld.SurfaceLayer || Math.Max(Math.Abs(u.Position.Cell.X - c.X - 4), Math.Abs(u.Position.Cell.Y - c.Y)) > 10);
        var spot = spots.FirstOrDefault(c => Alone(c) && Enumerable.Range(1, 5).All(dx => LandWay(c, (c.X + dx, c.Y))), spots.FirstOrDefault(home));
        var hidden = _world.SpawnUnit("UCSUML1 # UCSWSH1", _player, FixVec2.CellCenter(spot.X, spot.Y), 0, shadowStats);
        // The generator looks around every 21 ticks: the guard comes once it has.
        await FastForward(() => hidden.HiddenFrom != 0, 3);
        var guardBlueprint = _world.Units.Any(u => u.Owner == enemy && u.TypeId.StartsWith("UCS", StringComparison.Ordinal)) ? "UCSUSL1 # UCSWTCH1" : "EDUST1 # EDWCA1";
        var guard = SpawnTankReaching(guardBlueprint, RulesAdapter.ForBlueprint(guardBlueprint), enemy, hidden);
        if (guard == null)
        {
            Check("a cell east of the generator from which an armed enemy tank reaches it and nothing else", false, $"generator at {spot}");
            return;
        }

        var guardSpot = guard.Position.Cell;
        // It holds its position: an idle tank goes after the nearest enemy in its sight, and the player's base is in sight in some
        // start slots. It would be busy there, out of range of the generator, by the time that is revealed. A tank on hold keeps the
        // target it has (SimWorld.IdleEngage), so it was also placed where the generator is the only one it reaches.
        _world.Issue(new HoldPositionCommand(enemy, [guard.Id]));
        await FastForward(() => false, 3);
        Check("the shadowed unit is hidden from the enemy", !_world.IsVisibleTo(enemy, hidden) && _world.IsHiddenFrom(enemy, hidden) &&
                                                            _world.IsCellVisible(enemy, spot.X, spot.Y), $"hidden from {hidden.HiddenFrom:X}");
        // As the game fires (SimWorld.CanEngage): in range, as it measures it, and with a clear line of fire.
        var reach = TargetsInReach(guard);
        Check("an armed enemy tank stands in range of it, with a clear line of fire", guard.Position.Cell == guardSpot && reach.Contains(hidden.Id),
            $"tank at {guard.Position.Cell}, unit at {hidden.Position.Cell}, reaches {string.Join(", ", reach)} (the unit is {hidden.Id})");
        Check("and nothing else is within its reach", reach.Count == 1 && guard.Behaviour.FireTarget == 0, $"reaches {string.Join(", ", reach)}, aims at {guard.Behaviour.FireTarget}");
        Check("and the enemy does not shoot at it", hidden.Hp == hidden.MaxHp, $"{hidden.Hp}/{hidden.MaxHp}");
        var presenter = _view.GetNodeOrNull<StealthPresenter>("Stealth");
        await Frames(4);
        Check("its owner sees it drawn see-through", presenter is { CloakedShown: >= 1 }, $"{presenter?.CloakedShown}");
        if (presenter != null)
            await WithFog(() => HiddenVehiclesOfThePlayerWatched(enemy, hidden, presenter));
        _selection.Select([hidden.Id]);
        Look(hidden, 16);
        await Frames(10);
        await Shot("hidden");

        var screamerStats = RulesAdapter.ForBlueprint("EDUOH1 # EDSCREAMER1");
        Check("EDSCREAMER1 detects and jams", screamerStats.Sensor is { DetectRange: 1, JamRange: 1 }, $"{screamerStats.Sensor}");
        // West of the generator, the guard stands east of it: the line of fire stops at its target (SimWorld.LineOfFire.cs,
        // FirstInLine), so the screamer behind the target does not hold the tank's shots. Straight west, as the reach of one block
        // of 4 × 4 cells leaves out the diagonal blocks: no free cell there fails the check. The screamer stays where it is put, so
        // the cell need only be open ground for it and free.
        var occupied = _world.Units.Where(u => u.Layer == SimWorld.SurfaceLayer).SelectMany(u => u.Footprint.Count > 0 ? u.Footprint : [u.Position.Cell]).ToHashSet();
        (int X, int Y)? screamerSpot = null;
        foreach (var dx in new[] { -2, -3, -1 })
        {
            var cell = (X: spot.X + dx, Y: spot.Y);
            if (_world.Nav.IsPassable(cell.X, cell.Y, screamerStats.Movement) && !occupied.Contains(cell))
            {
                screamerSpot = cell;
                break;
            }
        }

        if (screamerSpot is not { } screamerCell)
        {
            Check("a free cell straight west of the generator for the screamer", false, $"generator at {spot}");
            return;
        }

        await SeeThroughFromAfar(hidden, async () =>
        {
            _world.SpawnUnit("EDUOH1 # EDSCREAMER1", enemy, FixVec2.CellCenter(screamerCell.X, screamerCell.Y), 0, screamerStats);
            await FastForward(() => _world.IsVisibleTo(enemy, hidden), 4);
        });
        Check("an enemy screamer reveals it", _world.IsVisibleTo(enemy, hidden) && !_world.IsHiddenFrom(enemy, hidden));
        Check("and jams it", hidden.IsJammed);
        await FastForward(() => hidden.Hp < hidden.MaxHp, 15);
        Check("then it is shot at", hidden.Hp < hidden.MaxHp, $"{hidden.Hp}/{hidden.MaxHp}, the tank at {guard.Position.Cell} aims at {guard.TargetId} (the unit is {hidden.Id})");
        await Frames(10);
        await Shot("detected");
        Check("the guard stands", guard.IsAlive);
    }

    /// <summary>
    /// The units hostile to <paramref name="tank"/> that one of its weapons fires at from where it stands: in range as the game
    /// measures it and with a clear line of fire (what SimWorld.CanEngage asks, without the fall-back for weapons that cannot hit
    /// the target at all, and leaving out the weapons that never fire at units, as the weapons phase does).
    /// </summary>
    private List<int> TargetsInReach(Unit tank) =>
        _world.Units.Where(u => u.IsAlive && u.Id != tank.Id && u.Layer == tank.Layer && _world.AreHostile(tank.Owner, u.Owner) &&
                                tank.Weapons.Any(w => !w.Stats.NoUnitTargets && (!u.IsAirborne || w.Stats.CanTargetAir) &&
                                                      _world.InWeaponRange(tank, w.Stats, u) && _world.HasLineOfFire(tank, w.Stats, u)))
            .Select(u => u.Id).ToList();

    /// <summary>
    /// Spawns an armed unit of <paramref name="owner"/> on the free cell east of <paramref name="target"/> nearest to 4 cells east of
    /// it (up to 6 rings out) from which it reaches the target and no other unit (<see cref="TargetsInReach"/>), or null. The range
    /// and the line of fire are the unit's own, so every candidate is spawned to be measured and removed again when it fails (no
    /// tick runs in between).
    /// </summary>
    private Unit? SpawnTankReaching(string blueprint, UnitStats stats, int owner, Unit target)
    {
        var cell = target.Position.Cell;
        var occupied = _world.Units.Where(u => u.Layer == SimWorld.SurfaceLayer).SelectMany(u => u.Footprint.Count > 0 ? u.Footprint : [u.Position.Cell]).ToHashSet();
        for (var r = 0; r <= 6; r++)
        {
            foreach (var (x, y) in Ring((cell.X + 4, cell.Y), r))
            {
                if (x <= cell.X || !_world.Nav.IsPassable(x, y, stats.Movement) || !_world.IsOpenCell(x, y, stats.Movement) || occupied.Contains((x, y)))
                    continue;
                var tank = _world.SpawnUnit(blueprint, owner, FixVec2.CellCenter(x, y), 32768, stats);
                var reach = TargetsInReach(tank);
                if (reach.Count == 1 && reach[0] == target.Id)
                    return tank;
                _world.ScriptRemoveUnit(tank.Id);
            }
        }

        return null;
    }

    /// <summary>
    /// Zooms out until a hidden vehicle, drawn in full and see-through so far, shows its far model, which is made only then
    /// (<see cref="UnitView.SetFarModel"/>): it is as see-through as the full one, and the same far model is opaque after
    /// <paramref name="reveal"/>. Without far models (<c>--no-far-models</c>) it only reveals the vehicle.
    /// </summary>
    private async Task SeeThroughFromAfar(Unit hidden, Func<Task> reveal)
    {
        if (!FarModels.Enabled)
        {
            GD.Print($"QA NOTE {_scenario}: a hidden vehicle is see-through from afar: not checked, far models are off");
            await reveal();
            return;
        }

        MeshInstance3D? Far() => _view.ViewOf(hidden.Id) is { ShowsFarModel: true } view ? Find<MeshInstance3D>(view, m => m.Name == "FarModel") : null;
        // The player's own zoom limit may keep the camera below the height the far models start at.
        var maxDistance = GameSettings.CameraMaxDistance;
        try
        {
            GameSettings.CameraMaxDistance = RtsCamera.FarthestZoom;
            GameSettings.Apply(display: false);
            var full = Far() == null && _view.ViewOf(hidden.Id) is { CloakTransparency: > 0f };
            Look(hidden, SimulationView.FarModelHeight * 1.4f);
            await Until(() => Far() != null, 120);
            await Frames(4);
            var far = Far();
            var wanted = _view.ViewOf(hidden.Id)?.CloakTransparency ?? 0f;
            Check("a hidden vehicle is see-through from afar", full && far != null && wanted > 0f && far.Transparency == wanted,
                $"see-through and in full before {full}, far model {(far == null ? "none" : $"{far.Transparency:0.00}")}, wanted {wanted:0.00}");
            await Shot("hidden_far");
            await reveal();
            await Frames(2);
            Check("revealed, the same far model is opaque", far != null && far == Far() && far.Transparency == 0f,
                far == null || far != Far() ? "the far model is another one or none" : $"{far.Transparency:0.00}");
        }
        finally
        {
            GameSettings.CameraMaxDistance = maxDistance;
            GameSettings.Apply(display: false);
            Look(hidden, 16);
        }
    }

    /// <summary>An own teleporter on open ground near <paramref name="near"/> with a UCS power plant beside it.</summary>
    private Unit? PlaceTeleporter((int X, int Y) near, string blueprint, UnitStats stats)
    {
        var plantBlueprint = RulesAdapter.BuildingBlueprint("UCSBPP", []);
        foreach (var site in FreeCells(near, 200, 0))
        {
            var cells = LevelLoader.FootprintCells(blueprint, site.X, site.Y, 128);
            var plant = (X: site.X - 4, Y: site.Y);
            var plantCells = LevelLoader.FootprintCells(plantBlueprint, plant.X, plant.Y, 128);
            var heading = LevelLoader.SimHeading(128);
            var door = SimWorld.ExitCellOf(stats, site, heading, cells);
            if (!cells.Concat(plantCells).Append(door).All(c => _world.Nav.IsPassable(c.X, c.Y)) || cells.Intersect(plantCells).Any() ||
                plantCells.Contains(door))
                continue;
            _world.SpawnStructure(plantBlueprint, _player, plant, heading, RulesAdapter.ForBlueprint(plantBlueprint), plantCells);
            return _world.SpawnStructure(blueprint, _player, site, heading, stats, cells);
        }

        return null;
    }
}
