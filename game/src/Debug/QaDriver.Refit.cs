using Earth2150.Camera;
using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "refit" (Simulation SimWorld.Refit), played like a player: an own ion tank disables an enemy tank; an
/// UPG1 repair unit takes it over with Shift+F2 and a click (the enemy changes owner after ConvertTankTime) and repaints
/// an own power plant (Shift+F6 and a click; <see cref="RepaintStep"/>); the repair
/// unit upgrades an own tank after its better weapon is researched (Shift+F4 and a click); a tower gets its better
/// weapon with "Waffenupgrade" (Ctrl+F4) under an upgrade copula, the "Waffenwechsel" popup (Shift+F7) lists the
/// weapons for its hard point, and a weapon of another line is fitted through it. Screenshots: refit_disabled,
/// refit_capture, refit_repaint_before, refit_repaint, refit_repaint_far, refit_upgrade, refit_copula, refit_tower.
/// Start with --level=_Skirmish8 --ai=off.
/// </summary>
public partial class QaDriver
{
    private async Task RefitScenario()
    {
        if (!await RequireGame())
            return;
        _world.SetMoney(_player, 500000);
        var anchor = _world.Units.Where(u => u.Owner == _player && u.IsAlive && !u.IsStructure).OrderBy(u => u.Id).FirstOrDefault()
                     ?? _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive);
        if (anchor == null)
        {
            Check("own units", false);
            return;
        }

        var enemyPlayer = _player == 1 ? 2 : 1;
        var designs = new[] { ParFaction.ED, ParFaction.UCS, ParFaction.LC }.SelectMany(f => HudCatalog.Designs(f)).ToList();
        var ionDesign = designs.FirstOrDefault(d => d.Group == DesignGroup.Land && d.Stats.Weapons.Any(w => w.Effect == WeaponEffect.Disable));
        // An ED/UCS tank: their electronics stay broken at the cap until a repair unit fixes them (LC recovers).
        var victimDesign = HudCatalog.Designs(ParFaction.ED).FirstOrDefault(d => d.Group == DesignGroup.Land && d.Stats.Weapons.Count > 0 && !d.Stats.ElectronicsRecover);
        if (ionDesign == null || victimDesign == null)
        {
            Check("an ion tank and an ED tank design", false, $"{ionDesign?.Blueprint} {victimDesign?.Blueprint}");
            return;
        }

        // ---- an ion tank knocks out an enemy tank
        var (ix, iy) = FreeCellNear(anchor.Position.Cell, 6);
        var ion = _world.SpawnUnit(ionDesign.Blueprint, _player, FixVec2.CellCenter(ix, iy), 0, ionDesign.Stats);
        var (vx, vy) = FreeCellNear((ix + 4, iy), 3);
        var victim = _world.SpawnUnit(victimDesign.Blueprint, enemyPlayer, FixVec2.CellCenter(vx, vy), 0, victimDesign.Stats);
        _world.Issue(new StopCommand(enemyPlayer, [victim.Id]));
        _world.Issue(new AttackCommand(_player, [ion.Id], victim.Id));
        var knocked = await FastForward(() => victim.ElectronicsDestroyed, 60, 4);
        Check("an ion tank disables an enemy tank (electronics at the cap)", knocked, $"electronics {victim.Electronics}, hp {victim.Hp}");
        _world.Issue(new StopCommand(_player, [ion.Id]));
        _world.Issue(new MoveCommand(_player, [ion.Id], ix - 6, iy - 6));
        Look(victim, 12);
        await Shot("disabled");

        // ---- take-over: Shift+F2 and a click on it
        var repairBlueprint = "EDUOH1 # EDREPAIR2";
        var (rx, ry) = FreeCellNear((vx - 3, vy + 3), 3);
        var repairer = _world.SpawnUnit(repairBlueprint, _player, FixVec2.CellCenter(rx, ry), 0, RulesAdapter.ForBlueprint(repairBlueprint));
        Check("the UPG1 repair unit has all six capabilities", repairer.Stats.Repair is { CapturesUnits: true, CapturesBuildings: true, Repaints: true, Upgrades: true },
            $"{repairer.Stats.Repair?.CaptureTicks}/{repairer.Stats.Repair?.RepaintTicks}/{repairer.Stats.Repair?.UpgradeTicks}");
        Look(victim, 14);
        await Frames(3);
        _selection.Select([repairer.Id]);
        await Frames(3);
        _orders.Clear();
        Key(InputBindings.PrimaryKey(KeyActions.AutoCapture), shift: true); // so it waits for the order
        await Frames(3);
        Check("Shift+F3 switches the automatic take-over off", !repairer.AutoCapture && _orders.OfType<SetAutoCaptureCommand>().Any(c => !c.On), OrderNames());
        _orders.Clear();
        var key = InputBindings.PrimaryKey(KeyActions.Capture);
        Key(key, shift: true);
        await Frames(3);
        var mode = _hud.Mode;
        await Click(ScreenOf(victim));
        await Frames(3);
        Check("Shift+F2 and a click on the disabled enemy order the take-over", mode == HudMode.Capture && _orders.OfType<CaptureCommand>().Any(c => c.TargetUnitId == victim.Id),
            $"mode {mode}, {OrderNames()}");
        var started = _world.Tick;
        var captured = await FastForward(() => victim.Owner == _player, 30, 4);
        Check("the enemy tank changes owner and works again", captured && !victim.IsDisabled && victim.Electronics == 0,
            $"owner {victim.Owner}, electronics {victim.Electronics}, {(_world.Tick - started)} ticks (ConvertTankTime {repairer.Stats.Repair?.CaptureTicks})");
        Check("the take-over shows in the statistics", _world.StatisticsOf(_player).UnitsReceived >= 1, $"received {_world.StatisticsOf(_player).UnitsReceived}");
        await Frames(6);
        Look(victim, 10);
        await Shot("capture");

        await RepaintStep(repairer);

        // ---- upgrade: research the better weapon, Shift+F4 and a click on an own tank
        var tank = await UpgradableTank();
        if (tank == null)
        {
            Check("an own tank with an upgradable weapon", false);
            return;
        }

        var before = tank.TypeId;
        var steps = _world.UpgradeSteps(tank, UpgradeParts.All);
        _selection.Select([repairer.Id]);
        Look(tank, 14);
        await Frames(4);
        _orders.Clear();
        Key(InputBindings.PrimaryKey(KeyActions.RepairerUpgrade), shift: true);
        await Frames(3);
        mode = _hud.Mode;
        await Click(ScreenOf(tank));
        await Frames(3);
        Check("Shift+F4 and a click on an own tank order the upgrade", mode == HudMode.Upgrade && _orders.OfType<UpgradeUnitCommand>().Any(c => c.TargetUnitId == tank.Id),
            $"mode {mode}, {OrderNames()}");
        var events = _events.Count;
        var upgraded = await FastForward(() => tank.TypeId != before, 40, 4);
        var paid = _events.Skip(events).OfType<UnitUpgraded>().Where(e => e.TargetId == tank.Id).Sum(e => e.Cost);
        Check("the tank gets the researched parts and its owner pays for them", upgraded && paid == steps.Sum(s => s.Cost),
            $"{before} → {tank.TypeId}, paid {paid} of {steps.Sum(s => s.Cost)} ({string.Join(", ", steps.Select(s => $"{s.Part} {s.From}→{s.To} {s.Cost}"))})");
        await Frames(6);
        Look(tank, 9);
        await Shot("upgrade");

        // ---- a tower: "Waffenupgrade" (Ctrl+F4), the "Waffenwechsel" popup (Shift+F7), another weapon
        var tower = TowerWithUpgrade(anchor.Position.Cell, _player);
        if (tower == null)
        {
            Check("a tower with an upgradable weapon", false);
            return;
        }

        var towerType = tower.TypeId;
        _selection.Select([tower.Id]);
        LookCell(tower.Position.Cell.X, tower.Position.Cell.Y, 16);
        await Frames(4);
        _orders.Clear();
        Key(InputBindings.PrimaryKey(KeyActions.UpgradeAllWeapons), ctrl: true);
        await Frames(3);
        Check("Ctrl+F4 orders the building's weapon upgrade", _orders.OfType<UpgradeAllWeaponsCommand>().Any(c => c.StructureId == tower.Id), OrderNames());
        await FastForward(() => tower.IsRefitting, 2, 1);
        Check("the hard point is under an upgrade copula meanwhile", tower.IsRefitting && tower.Weapons.Count == 0, $"{tower.TypeId}, refit {tower.RefitTicks}");
        await Frames(6);
        await Shot("copula");
        var refitted = await FastForward(() => !tower.IsRefitting, 90, 8);
        Check("the tower gets the better weapon of its line", refitted && tower.TypeId != towerType && tower.Weapons.Count > 0, $"{towerType} → {tower.TypeId}");

        Key(InputBindings.PrimaryKey(KeyActions.ChangeWeapon), shift: true);
        await Frames(4);
        // "Waffenwechsel" opens the building upgrade window (the original's "Zentrum für Gebäude-Upgrades", GameHud.Power.cs).
        var choices = _hud.BuildingDialog?.ChoiceCount(0) ?? 0;
        Check("Shift+F7 opens the building upgrade window with the hard point's weapons", _hud.BuildingDialogOpen && choices > 1, $"{choices} choices");
        await Shot("tower");
        var hardPoint = _world.HardPointsOf(tower)[0];
        var current = BlueprintParts.Parse(tower.TypeId).At(0).FirstOrDefault() ?? "";
        var other = GameAssets.Rules.Entities.FirstOrDefault(e => e.Faction == HudCatalog.FactionOf(tower.TypeId) && e.PlugType is { } plug &&
                                                                   SimWorld.Fits(plug, hardPoint) && (e.Cost ?? 0) > 0 && e.Name != current &&
                                                                   RulesAdapter.PartOf(current)?.Line.Contains(e.Name) != true &&
                                                                   _world.MeetsRequirements(_player, e.RequiredResearch));
        if (other != null)
        {
            var cost = _world.WeaponChangeCost(tower, 0, [other.Name]);
            events = _events.Count;
            if (_hud.BuildingDialog is { } dialog)
            {
                dialog.ChooseWeapon(0, other.Name); // the card of that line, then "Update"
                dialog.Apply();
            }
            else
            {
                _selection.IssueOrder(new ChangeWeaponCommand(_player, tower.Id, 0, other.Name));
            }
            var changed = await FastForward(() => !tower.IsRefitting && BlueprintParts.Parse(tower.TypeId).At(0).FirstOrDefault() == other.Name, 90, 8);
            var charged = _events.Skip(events).OfType<WeaponChangeStarted>().Where(e => e.StructureId == tower.Id).Sum(e => e.Cost) +
                          _events.Skip(events).OfType<UnitUpgraded>().Where(e => e.TargetId == tower.Id).Sum(e => e.Cost);
            Check("a weapon of another line costs its full price", changed && charged == cost && cost == (other.Cost ?? 0),
                $"{tower.TypeId}, paid {charged}, price {other.Cost}");
        }
    }

    /// <summary>
    /// Shift+F6 and a click repaint an own power plant (painted, without equipment) in another player's colour. The colour
    /// is set beforehand: the repair unit's own choice is the next slot's, which after the last one is slot 0, the colour a
    /// model wears unpainted.
    /// </summary>
    private async Task RepaintStep(Unit repairer)
    {
        var color = -1;
        for (var slot = 0; slot <= _world.MaxSideColor() && color < 0; slot++)
        {
            if (SetupFrame(slot) != 0 && SetupFrame(slot) != SetupFrame(_player))
                color = slot;
        }

        if (color < 0)
        {
            GD.Print($"QA NOTE {_scenario}: no player's colour to repaint in");
            return;
        }

        // On ground the repair unit can drive to: a free cell can also lie on a shelf of a slope no vehicle gets onto.
        var finder = new Pathfinder(_world.Nav);
        var (cx, cy) = repairer.Position.Cell;
        var area = finder.Region(cx, cy, repairer.Stats.Movement, out _);
        var plant = FreeCells((cx, cy), 400, 3).Where(c => finder.Region(c.X, c.Y, repairer.Stats.Movement, out _) == area)
            .Select(c => SpawnFinishedAt("EDBPP", c)).FirstOrDefault(b => b != null);
        if (plant == null)
        {
            Check("a power plant to repaint", false);
            return;
        }

        _world.Issue(new SetRepaintColorCommand(_player, [repairer.Id], color));
        _selection.Select([repairer.Id]);
        Look(plant, 18);
        await FastForward(() => repairer.RepaintColor == color, 2, 1);
        await Frames(4);
        CheckColour("the power plant wears its owner's colour", plant);
        await Shot("repaint_before");
        _orders.Clear();
        Key(InputBindings.PrimaryKey(KeyActions.Repaint), shift: true);
        await Frames(3);
        var mode = _hud.Mode;
        var events = _events.Count;
        await Click(ScreenOf(plant));
        await Frames(3);
        Check("Shift+F6 and a click on an own building order the repaint", mode == HudMode.Repaint && _orders.OfType<RepaintCommand>().Any(c => c.TargetUnitId == plant.Id),
            $"mode {mode}, {OrderNames()}");
        var repainted = await FastForward(() => plant.ColorOwner == color, 60, 4);
        Check("the power plant changes its colour and not its owner", repainted && plant.Owner == _player &&
                                                                     _events.Skip(events).OfType<UnitRepainted>().Any(e => e.TargetId == plant.Id && e.Color == color),
            $"owner {plant.Owner}, colour of player {plant.ColorOwner}, wanted {color}");
        if (!repainted)
            return; // the checks below read the unit's colour, which is still the old one
        await Frames(6);
        CheckColour("the repainted power plant wears the new colour", plant);
        await Shot("repaint");
        if (!FarModels.Enabled)
        {
            GD.Print($"QA NOTE {_scenario}: the repainted power plant wears the new colour from afar: not checked, far models are off");
            return;
        }

        // The player's own zoom limit may keep the camera below the height the far models start at.
        var maxDistance = GameSettings.CameraMaxDistance;
        try
        {
            GameSettings.CameraMaxDistance = RtsCamera.FarthestZoom;
            GameSettings.Apply(display: false);
            Look(plant, SimulationView.FarModelHeight * 1.4f); // the far model, merged from the repainted one
            await Until(() => _view.ViewOf(plant.Id) is { ShowsFarModel: true }, 120);
            await Frames(20);
            var far = _view.ViewOf(plant.Id) is { ShowsFarModel: true }; // still the far model after the frames the colour needs to settle
            if (far)
                CheckColour("the repainted power plant wears the new colour from afar", plant);
            else
                Check("the repainted power plant wears the new colour from afar", false, "no far model is shown");
            await Shot("repaint_far");
        }
        finally
        {
            GameSettings.CameraMaxDistance = maxDistance;
            GameSettings.Apply(display: false);
        }
    }

    /// <summary>An own tank whose weapon line has a better member, with that research granted (a fresh one if needed).</summary>
    private async Task<Unit?> UpgradableTank()
    {
        foreach (var design in HudCatalog.Designs(ParFaction.ED).Where(d => d.Group == DesignGroup.Land && d.Stats.Weapons.Count > 0))
        {
            var parts = BlueprintParts.Parse(design.Blueprint);
            var weapon = parts.At(0).FirstOrDefault();
            if (weapon == null || RulesAdapter.PartOf(weapon) is not { Line.Count: > 1 } info || info.Line[0] != weapon ||
                RulesAdapter.PartOf(info.Line[1]) is not { } better)
                continue;
            foreach (var id in better.RequiredResearch)
                _world.GrantResearch(_player, id);
            var (x, y) = FreeCellNear(_world.Units.First(u => u.Owner == _player && u.Stats.Repair != null).Position.Cell, 4);
            var tank = _world.SpawnUnit(design.Blueprint, _player, FixVec2.CellCenter(x, y), 0, design.Stats);
            await Frames(2);
            return tank;
        }

        return null;
    }

    /// <summary>An ED tower (small or big) of <paramref name="owner"/> with its built-in cannon, the better one of its line researched.</summary>
    private Unit? TowerWithUpgrade((int X, int Y) near, int owner)
    {
        foreach (var type in new[] { "EDBST", "EDBBT" })
        {
            var blueprint = RulesAdapter.BuildingBlueprint(type, []);
            var weapon = BlueprintParts.Parse(blueprint).At(0).FirstOrDefault();
            if (weapon == null || RulesAdapter.PartOf(weapon) is not { Line.Count: > 1 } info || RulesAdapter.PartOf(info.Line[^1]) is not { } best)
                continue;
            foreach (var id in best.RequiredResearch)
                _world.GrantResearch(owner, id);
            var site = FreeCells((near.X + 8, near.Y - 6), 120, 0).FirstOrDefault(c =>
                LevelLoader.FootprintCells(blueprint, c.X, c.Y, 128).All(f => _world.Nav.IsPassable(f.X, f.Y)));
            var stats = RulesAdapter.ForBlueprint(blueprint);
            return _world.SpawnStructure(blueprint, owner, site, LevelLoader.SimHeading(128), stats, LevelLoader.FootprintCells(blueprint, site.X, site.Y, 128));
        }

        return null;
    }
}
