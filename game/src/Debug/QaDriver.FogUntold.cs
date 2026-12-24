using Earth2150.Controls;
using Earth2150.Effects;
using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "fog", part three: a remembered building tells nothing of what happens to it out of sight. Its laser heat and the sparks of
/// its disabled electronics, its dot on the minimap, what the pointer finds, the shape and the site's progress of a wall and the change of
/// its owner by a script stay as last seen until it is seen again.
/// </summary>
public partial class QaDriver
{
    private async Task NothingToldOutOfSight(Unit near)
    {
        var owner = near.Owner;
        var rival = Enumerable.Range(0, Simulation.Vision.VisionGrid.MaxPlayers)
            .FirstOrDefault(p => p != _player && p != owner && _world.AreHostile(p, owner) && !_world.SharesVision(p, _player), -1);
        var designs = new[] { ParFaction.ED, ParFaction.UCS, ParFaction.LC }.SelectMany(f => HudCatalog.Designs(f)).Where(d => d.Group == DesignGroup.Land).ToList();
        var spawned = new List<int>();
        if (rival < 0)
        {
            Check("a third player hostile to the building's owner", false);
            return;
        }

        try
        {
            if (Remote(near, owner, spawned) is { } disabled)
                await ElectronicsAndCaptureUntold(disabled, rival, designs, spawned);
            else
                Check("a place for a tower never seen (electronics)", false);
            if (Remote(near, owner, spawned) is { } heated)
                await HeatAndDestructionUntold(heated, rival, designs, spawned);
            else
                Check("a place for a tower never seen (heat)", false);
            await SiteTakeOverUntold(near, rival, designs, spawned);
            await SiteDomeUntold(near, spawned);
            if (Remote(near, owner, spawned) is { } unshown)
                await DisabledWhileNotShown(unshown, rival, designs, spawned);
            else
                Check("a place for a tower never seen (not shown)", false);
            if (Remote(near, _player, spawned) is { } ownTower)
                await OwnLostWhileNotShown(ownTower, rival, designs, spawned);
            else
                Check("a place for an own tower out of sight", false);
            await WallUntold(near, spawned);
            for (var phase = 0; phase < 4; phase++)
            {
                await ScriptTransferShowsOne(near, rival, phase, spawned);
                await LateAllyShowsOne(near, rival, phase, spawned);
            }
        }
        finally
        {
            _selection.Select([]);
            foreach (var id in spawned)
            {
                if (_world.Find(id) != null)
                    _world.ScriptRemoveUnit(id);
            }
        }
    }

    /// <summary>An enemy tower at a place nobody of the own side sees, away from the others of these checks; closer to them once the level has no such place left.</summary>
    private Unit? Remote(Unit near, int owner, List<int> spawned, Func<(int X, int Y), bool>? fits = null) =>
        Remote(near, owner, spawned, 12, fits) ?? Remote(near, owner, spawned, 9, fits);

    private Unit? Remote(Unit near, int owner, List<int> spawned, int apart, Func<(int X, int Y), bool>? fits)
    {
        foreach (var cell in FreeCells(near.Position.Cell, 6000, 10))
        {
            if (_world.IsCellVisible(_player, cell.X, cell.Y) ||
                spawned.Select(_world.Find).OfType<Unit>().Any(u => Math.Max(Math.Abs(u.Position.Cell.X - cell.X), Math.Abs(u.Position.Cell.Y - cell.Y)) < apart))
                continue;
            if (fits?.Invoke(cell) == false || SpawnFinishedAt("EDBST", cell, owner) is not { } tower)
                continue;
            spawned.Add(tower.Id);
            return tower;
        }

        return null;
    }

    /// <summary>Puts a place into or out of the own player's sight and waits until the views show it.</summary>
    private async Task Sight((int X, int Y) cell, bool sees, int radius = 1)
    {
        if (sees)
            _world.ScriptShowArea(1 << _player, cell.X, cell.Y, radius);
        else
            _world.ScriptHideArea(1 << _player, cell.X, cell.Y);
        await FastForward(() => _world.IsCellVisible(_player, cell.X, cell.Y) == sees, 5);
        await Frames(3);
    }

    private static bool Glows(Node? node) => node != null && (node is GeometryInstance3D { MaterialOverlay: not null } || node.GetChildren().Any(Glows));

    private static bool Sparks(Node? node) => node != null && node.GetChildren().Any(c => c is EffectInstance || Sparks(c));

    /// <summary>The screen position of a view's foot, with the camera over it.</summary>
    private async Task<Vector2> PointerOn(Unit unit)
    {
        Look(unit, 18);
        await Frames(30);
        return _view.GetViewport().GetCamera3D().UnprojectPosition((_view.ViewOf(unit.Id)?.GlobalPosition ?? _view.ToWorld(unit.Position)) + Vector3.Up * 0.3f);
    }

    private async Task ElectronicsAndCaptureUntold(Unit tower, int rival, List<UnitDesign> designs, List<int> spawned)
    {
        var cell = tower.Position.Cell;
        await Sight(cell, true);
        await Sight(cell, false);
        var design = designs.First(d => d.Stats.Weapons.Any(w => w.Effect == WeaponEffect.Disable));
        var (x, y) = FreeCellNear((cell.X + 3, cell.Y), 3);
        var gun = _world.SpawnUnit(design.Blueprint, rival, FixVec2.CellCenter(x, y), 0, design.Stats);
        spawned.Add(gun.Id);
        _world.Issue(new AttackCommand(rival, [gun.Id], tower.Id));
        var knocked = await FastForward(() => tower.ElectronicsDestroyed, 90, 4);
        _world.ScriptRemoveUnit(gun.Id);
        await Frames(5);
        var unseen = Sparks(_view.ViewOf(tower.Id));

        // A repair unit that takes disabled buildings over: the cursor offers it only for a building seen disabled.
        const string RepairBlueprint = "EDUOH1 # EDREPAIR2";
        var home = FreeCellNear(Home().Cell, 4);
        var repairer = _world.SpawnUnit(RepairBlueprint, _player, FixVec2.CellCenter(home.X, home.Y), 0, RulesAdapter.ForBlueprint(RepairBlueprint));
        spawned.Add(repairer.Id);
        await Frames(3);
        _selection.Select([repairer.Id]);
        var at = await PointerOn(tower);
        var cursorUnseen = _selection.CursorAt(at);
        await Sight(cell, true);
        var (seen, cursorSeen) = (Sparks(_view.ViewOf(tower.Id)), _selection.CursorAt(at));
        Check("electronics knocked out out of sight do not show until the building is seen", knocked && !unseen && seen && tower.IsDisabled,
            $"disabled {knocked}, sparks out of sight {unseen}, in sight {seen}");
        Check("the take-over cursor does not tell that a building out of sight is disabled", cursorUnseen == CursorKind.Attack && cursorSeen == CursorKind.Repair,
            $"out of sight {cursorUnseen}, in sight {cursorSeen}");

        await Sight(cell, false);
        var before = _view.OwnerOnMinimap(tower);
        var cursorRemembered = _selection.CursorAt(at); // seen disabled, out of sight now
        // It is disabled still: the order is a take-over in the simulation too.
        await Click(at, MouseButton.Right);
        await FastForward(() => repairer.CurrentPath.Count > 0, 3, 1);
        var accepted = repairer.RepairOperation == RepairOperation.Capture && repairer.RepairTargetId == tower.Id;
        var endAccepted = repairer.CurrentPath.LastOrDefault();
        await Halt(repairer);
        _world.Capture(tower, rival); // its electronics work again
        await Frames(10);
        var (owner, sparks) = (_view.OwnerOnMinimap(tower), Sparks(_view.ViewOf(tower.Id)));
        var cursorTaken = _selection.CursorAt(at);
        // The order click goes by what was seen too: the repair unit drives to the building, which it cannot take over any more.
        _orders.Clear();
        await Click(at, MouseButton.Right);
        await FastForward(() => repairer.CurrentPath.Count > 0, 3, 1);
        var end = repairer.CurrentPath.LastOrDefault();
        var driving = _orders.OfType<CaptureCommand>().Any(c => c.TargetUnitId == tower.Id) && repairer.CurrentPath.Count > 0 &&
                      Math.Abs(end.X - endAccepted.X) <= 3 && Math.Abs(end.Y - endAccepted.Y) <= 3;
        await Halt(repairer);

        // An attack goes by the owner seen last: at peace with the one who has it now the tank drives there all the same, at peace with the
        // one it was seen with it stays, although an enemy has it now.
        var tankDesign = designs.First(d => d.Stats.Weapons.Any(w => w.Effect == WeaponEffect.Heat));
        var tank = _world.SpawnUnit(tankDesign.Blueprint, _player, FixVec2.CellCenter(home.X, home.Y), 0, tankDesign.Stats);
        spawned.Add(tank.Id);
        var (newAtPeace, oldAtPeace) = (await DrivesAtPeaceWith(rival), await DrivesAtPeaceWith(before));
        Check("an attack order on a building taken over out of sight goes by the owner seen last", newAtPeace && !oldAtPeace,
            $"at peace with its new owner the tank drives there {newAtPeace}, at peace with the old one {oldAtPeace}");
        _selection.Select([repairer.Id]);

        async Task<bool> DrivesAtPeaceWith(int other)
        {
            _world.Issue(new DeclareRelationCommand(_player, other, Relation.Neutral));
            await FastForward(() => !_world.AreHostile(_player, other), 3, 1);
            if (_view.ViewOf(tower.Id) is { } target)
                _selection.IssueAttack(target, [tank.Id], OrderQueue.Now);
            await FastForward(() => tank.CurrentPath.Count > 0, 2, 1);
            var drives = tank.CurrentPath.Count > 0;
            await Halt(tank);
            _world.Issue(new DeclareRelationCommand(_player, other, Relation.Enemy));
            await FastForward(() => _world.AreHostile(_player, other), 3, 1);
            return drives;
        }

        await Sight(cell, true);
        var (ownerSeen, sparksSeen, cursorAgain) = (_view.OwnerOnMinimap(tower), Sparks(_view.ViewOf(tower.Id)), _selection.CursorAt(at));
        Check("a building taken over out of sight keeps its dot's colour and its sparks until it is seen",
            before != rival && owner == before && sparks && ownerSeen == rival && !sparksSeen && !tower.IsDisabled,
            $"minimap owner {before}, taken over by {rival}: {owner}, seen {ownerSeen}; sparks {sparks}, seen {sparksSeen}");
        Check("the take-over is offered out of sight by what was seen last, and in sight by what the simulation says",
            cursorRemembered == CursorKind.Repair && accepted && cursorTaken == CursorKind.Repair && driving && cursorAgain == CursorKind.Attack,
            $"seen disabled, out of sight {cursorRemembered}, right click takes it over {accepted}, taken over meanwhile {cursorTaken}, right click answered as a take-over with the same way {driving}, in sight again {cursorAgain}");
        await Sight(cell, false);

        // "Nur Minikarte": the world shows who owns it now, the minimap who owned it when its place was in sight.
        try
        {
            SetFogOption(off: true, keepMinimap: true);
            await Frames(3);
            var view = _view.ViewOf(tower.Id);
            _world.Capture(tower, before);
            await FastForward(() => _view.ViewOf(tower.Id) != view, 5);
            await Frames(3);
            var (hidden, shown) = (_view.OwnerOnMinimap(tower), _view.IsShownOnMinimap(tower));
            await Sight(cell, true);
            var inSight = _view.OwnerOnMinimap(tower);
            await Sight(cell, false);
            Check("with the minimap's fog alone a building taken over out of sight keeps its dot's colour", view != _view.ViewOf(tower.Id) && shown && hidden == rival && inSight == before,
                $"dot {shown}, minimap owner {rival}, taken over by {before}: {hidden}, seen {inSight}");
        }
        finally
        {
            SetFogOption(off: false);
        }

        await Frames(3);
    }

    private async Task Halt(Unit own)
    {
        _world.Issue(new StopCommand(_player, [own.Id]));
        await FastForward(() => own.Order == UnitOrder.Idle && own.CurrentPath.Count == 0, 5, 1);
    }

    /// <summary>A building in sight disabled in ticks nobody was shown (a game loading, a world of the campaign not shown) has its sparks afterwards.</summary>
    private async Task DisabledWhileNotShown(Unit tower, int rival, List<UnitDesign> designs, List<int> spawned)
    {
        var cell = tower.Position.Cell;
        var owner = tower.Owner;
        await Sight(cell, true);
        var design = designs.First(d => d.Stats.Weapons.Any(w => w.Effect == WeaponEffect.Disable));
        var (x, y) = FreeCells((cell.X + 3, cell.Y), 60, 0).FirstOrDefault(c => Ring(cell, 2).Any(beside => LandWay(c, beside)), (cell.X + 3, cell.Y)); // a way to the tower
        var gun = _world.SpawnUnit(design.Blueprint, rival, FixVec2.CellCenter(x, y), 0, design.Stats);
        spawned.Add(gun.Id);
        await Frames(3); // its view is made now, not afterwards
        _view.Hold = true;
        try
        {
            _world.Issue(new AttackCommand(rival, [gun.Id], tower.Id));
            for (var i = 0; i < 3000 && !tower.ElectronicsDestroyed; i++)
                _view.StepHeadless(SimulationView.IsSimulationSide);
            _world.ScriptRemoveUnit(gun.Id);
            _view.CatchUp();
        }
        finally
        {
            _view.Hold = false;
        }

        await Sight(cell, true);
        await Frames(10);
        var sparks = Sparks(_view.ViewOf(tower.Id));
        Check("a building disabled while its world was not shown has its sparks afterwards", tower.IsDisabled && sparks, $"disabled {tower.IsDisabled}, sparks {sparks}");
        await Sight(cell, false);

        // It works again out of sight while the other layer is shown: back on the surface it has the sparks seen last.
        if (LayerView.Active is { } layers)
        {
            layers.SetUnderground(true, instant: true);
            await Frames(5);
            _world.Capture(tower, rival); // its electronics work again
            await Frames(20);
            layers.SetUnderground(false, instant: true);
            await Frames(5);
            var kept = Sparks(_view.ViewOf(tower.Id));
            Check("a remembered building that works again while the other layer is shown keeps its sparks", !tower.IsDisabled && kept,
                $"disabled {tower.IsDisabled}, sparks {kept}");
        }

        // A vehicle seen disabled that works again out of sight: hidden, nobody remembers it, so its sparks go.
        var victimDesign = designs.OrderBy(d => d.Stats.Weapons.Count).First(d => d.Group == DesignGroup.Land && !d.Stats.ElectronicsRecover); // one that does not shoot back
        var (vx, vy) = FreeCellNear((cell.X - 4, cell.Y), 3);
        var vehicle = _world.SpawnUnit(victimDesign.Blueprint, owner, FixVec2.CellCenter(vx, vy), 0, victimDesign.Stats);
        spawned.Add(vehicle.Id);
        _world.Issue(new StopCommand(owner, [vehicle.Id]));
        await Sight((vx, vy), true, 3);
        var ion = _world.SpawnUnit(design.Blueprint, rival, FixVec2.CellCenter(vx + 3, vy), 0, design.Stats);
        spawned.Add(ion.Id);
        _world.Issue(new AttackCommand(rival, [ion.Id], vehicle.Id));
        // Disabled below the cap, not for good: its electronics recover by themselves (SimWorld.Combat).
        var knocked = await FastForward(() => vehicle.IsDisabled, 60, 1);
        var ticks = vehicle.DisabledTicks;
        _world.ScriptRemoveUnit(ion.Id);
        await Frames(3);
        var seen = Sparks(_view.ViewOf(vehicle.Id));
        await Sight((vx, vy), false);
        await FastForward(() => !vehicle.IsDisabled, 60, 4);
        await Frames(10);
        var left = Sparks(_view.ViewOf(vehicle.Id));
        Check("a vehicle that works again out of sight loses its sparks", knocked && ticks < int.MaxValue && seen && !vehicle.IsDisabled && _view.ViewOf(vehicle.Id) is { Visible: false } && !left,
            $"disabled {knocked} for {ticks} ticks, sparks in sight {seen}, hidden {_view.ViewOf(vehicle.Id) is { Visible: false }}, sparks afterwards {left}");
        _world.ScriptRemoveUnit(vehicle.Id);
    }

    /// <summary>An own building taken by an enemy while its world was not shown, out of sight now: an attack order on it is carried out.</summary>
    private async Task OwnLostWhileNotShown(Unit tower, int rival, List<UnitDesign> designs, List<int> spawned)
    {
        await Frames(5);
        _view.Hold = true;
        try
        {
            _world.Capture(tower, rival);
            for (var i = 0; i < 8; i++)
                _view.StepHeadless(SimulationView.IsSimulationSide);
            _view.CatchUp();
        }
        finally
        {
            _view.Hold = false;
        }

        await Frames(5);
        var frozen = _view.ViewOf(tower.Id) is { FogFrozen: true, SeenOwner: var seen } && seen == _player && !_world.IsVisibleTo(_player, tower);
        var design = designs.First(d => d.Stats.Weapons.Any(w => w.Effect == WeaponEffect.Heat));
        var home = FreeCellNear(Home().Cell, 4);
        var tank = _world.SpawnUnit(design.Blueprint, _player, FixVec2.CellCenter(home.X, home.Y), 0, design.Stats);
        spawned.Add(tank.Id);
        await Frames(3);
        if (_view.ViewOf(tower.Id) is { } target)
            _selection.IssueAttack(target, [tank.Id], OrderQueue.Now);
        await FastForward(() => tank.CurrentPath.Count > 0, 2, 1);
        var drives = tank.CurrentPath.Count > 0 && tank.Order == UnitOrder.Attack;
        _world.Issue(new StopCommand(_player, [tank.Id]));
        Check("an own building lost to an enemy while its world was not shown is attacked as seen", frozen && drives,
            $"kept as the own one out of sight {frozen}, the tank goes to attack it {drives} ({tank.Order})");
    }

    /// <summary>
    /// A construction site seen disabled and unfinished is offered for a take-over out of sight as little as in sight.
    /// </summary>
    private async Task SiteTakeOverUntold(Unit near, int rival, List<UnitDesign> designs, List<int> spawned)
    {
        if (await RemoteSite(near, spawned) is not { } site)
            return;
        var cell = site.Position.Cell;
        var design = designs.First(d => d.Stats.Weapons.Any(w => w.Effect == WeaponEffect.Disable));
        var (x, y) = FreeCellNear((cell.X + 4, cell.Y), 4);
        var gun = _world.SpawnUnit(design.Blueprint, rival, FixVec2.CellCenter(x, y), 0, design.Stats);
        spawned.Add(gun.Id);
        _world.Issue(new AttackCommand(rival, [gun.Id], site.Id));
        var knocked = await FastForward(() => site.ElectronicsDestroyed, 90, 4);
        _world.ScriptRemoveUnit(gun.Id);
        const string RepairBlueprint = "EDUOH1 # EDREPAIR2";
        var home = FreeCellNear(Home().Cell, 4);
        var repairer = _world.SpawnUnit(RepairBlueprint, _player, FixVec2.CellCenter(home.X, home.Y), 0, RulesAdapter.ForBlueprint(RepairBlueprint));
        spawned.Add(repairer.Id);
        await Sight(cell, true);
        _selection.Select([repairer.Id]);
        var at = await PointerOn(site);
        var inSight = _selection.CursorAt(at);
        await Sight(cell, false);
        var view = _view.ViewOf(site.Id);
        var outOfSight = _selection.CursorAt(at);
        Check("a disabled construction site is not offered for a take-over out of sight either",
            knocked && view is { FogFrozen: true, IsConstructionSite: true, SeenDisabled: true } && inSight == CursorKind.Attack && outOfSight == CursorKind.Attack,
            $"disabled {knocked}, under construction {site.UnderConstruction}, in sight {inSight}, out of sight {outOfSight}");
        _selection.Select([]);

        // Handed over by a script it is a new unit that nobody has hit: disabled all the same, and its new owner sees it.
        var copy = _world.ScriptTransferUnit(site.Id, _player);
        if (copy != null)
            spawned.Add(copy.Id);
        await Frames(10);
        var sparks = copy != null && Sparks(_view.ViewOf(copy.Id));
        Check("a disabled building handed over by a script keeps its sparks", copy is { IsDisabled: true } && sparks, $"disabled {copy?.IsDisabled}, sparks {sparks}");
    }

    /// <summary>A UCS power plant's construction site at a place nobody of the own side sees; it builds itself.</summary>
    private async Task<Unit?> RemoteSite(Unit near, List<int> spawned)
    {
        var owner = near.Owner;
        var blueprint = RulesAdapter.BuildingBlueprint("UCSBPP", []);
        var stats = RulesAdapter.ForBlueprint(blueprint);
        var heading = LevelLoader.SimHeading(128);
        // Its place: one marked by a tower that is taken away again, with room for the larger building.
        if (Remote(near, owner, spawned, c => _world.SiteProblem(stats, SimWorld.FootprintOf(stats, c, heading), heading, c) == null) is not { } mark)
        {
            Check("a place for a site never seen", false);
            return null;
        }

        var cell = mark.Position.Cell;
        _world.ScriptRemoveUnit(mark.Id);
        var money = _world.Player(owner).Money;
        foreach (var research in stats.RequiredResearch)
            _world.GrantResearch(owner, research);
        _world.SetMoney(owner, money + 100000);
        var known = _world.Units.Select(u => u.Id).ToHashSet();
        _world.Issue(new BuildCommand(owner, [], blueprint, cell.X, cell.Y, heading));
        Unit? site = null;
        await FastForward(() => (site = _world.Units.FirstOrDefault(u => !known.Contains(u.Id) && u.Owner == owner && u.UnderConstruction && u.TypeId == blueprint)) != null, 5, 1);
        _world.SetMoney(owner, money);
        if (site == null)
            Check("a UCS construction site", false, $"at {cell}");
        else
            spawned.Add(site.Id);
        return site;
    }

    /// <summary>
    /// A UCS site lost from sight just before its work is done stays as it was seen, the building hidden under its closed dome, until it is
    /// seen again, while the dome opens; lost again and finished out of sight it stays a site until the next look.
    /// </summary>
    private async Task SiteDomeUntold(Unit near, List<int> spawned)
    {
        using var domes = WatchDomes();
        if (await RemoteSite(near, spawned) is not { } site)
            return;
        var cell = site.Position.Cell;
        var work = site.Stats.WorkTicks;
        await DomeSilentOutOfSight(domes, site, (int)_world.Tick);
        float Progress() => site.BuildProgress.ToFloat();
        (float Frame, bool Building)? Shown() => (_view.ViewOf(site.Id)?.Model as ScaffoldModel)?.Shown;
        await FastForward(() => Progress() >= work - 60, 60, 4);
        await Sight(cell, true);
        var closed = Shown();
        await Sight(cell, false);
        var lost = Progress();
        await FastForward(() => Progress() >= work + 10, 10, 1);
        var unseen = Shown();
        var opened = Progress();
        await Sight(cell, true);
        var seen = Shown();
        var opening = site.UnderConstruction;
        // At its first look, mid-work, the dome is already on the frame it closes to (the rules', not the stats under test).
        var closingFrame = DomeClosingFrame(site);
        Check("a dome that opens out of sight stays closed over its building until it is seen again",
            lost < work && opened > work && opening && closed is { Building: false } && closed.Value.Frame == closingFrame && unseen == closed && seen is { Building: true } && seen.Value.Frame > closed.Value.Frame,
            $"work {work}: seen {closed}, closed frame {closingFrame}, lost at {lost:0}, out of sight at {opened:0} {unseen}, in sight at {Progress():0} {seen}, under construction {opening}");

        Check("the last sound of a dome that opened out of sight is not made up, and its loop has ended", domes.StartsOf(site) == 0 && !domes.Hears(site),
            $"{domes.StartsOf(site)} sounds and effects, loop heard {domes.Hears(site)}");

        await Sight(cell, false);
        var before = site.UnderConstruction;
        await FastForward(() => !site.UnderConstruction, 10, 1);
        await Frames(3);
        var kept = _view.ViewOf(site.Id) is { IsConstructionSite: true };
        await Sight(cell, true);
        Check("a UCS building finished out of sight stays a site until it is seen again",
            before && !site.UnderConstruction && kept && _view.ViewOf(site.Id) is { IsConstructionSite: false },
            $"unfinished as sight ends {before}, finished {!site.UnderConstruction}, site kept {kept}, now a site {_view.ViewOf(site.Id)?.IsConstructionSite}");
        await Sight(cell, false);
    }

    private async Task HeatAndDestructionUntold(Unit tower, int rival, List<UnitDesign> designs, List<int> spawned)
    {
        var cell = tower.Position.Cell;
        await Sight(cell, true);
        await Sight(cell, false);
        var design = designs.First(d => d.Stats.Weapons.Any(w => w.Effect == WeaponEffect.Heat));
        var (x, y) = FreeCellNear((cell.X + 3, cell.Y), 3);
        var gun = _world.SpawnUnit(design.Blueprint, rival, FixVec2.CellCenter(x, y), 0, design.Stats);
        spawned.Add(gun.Id);
        _world.Issue(new AttackCommand(rival, [gun.Id], tower.Id));
        var heated = await FastForward(() => _world.IsHeated(tower), 60, 2);
        await FastForward(() => !tower.IsAlive || Glows(_view.ViewOf(tower.Id)), 5, 2); // a few more hits
        heated &= _world.IsHeated(tower);
        var unseen = Glows(_view.ViewOf(tower.Id));
        _world.ScriptSetHp(tower.Id, tower.MaxHp);
        await Sight(cell, true);
        await FastForward(() => Glows(_view.ViewOf(tower.Id)), 20, 2);
        var seen = Glows(_view.ViewOf(tower.Id));
        Check("laser heat does not show until the building is seen", heated && !unseen && seen, $"heated {heated}, glow out of sight {unseen}, in sight {seen}");

        // Out of sight again while it glows; it cools down there.
        await Sight(cell, false);
        _world.ScriptRemoveUnit(gun.Id);
        var left = Glows(_view.ViewOf(tower.Id));
        var cooled = await FastForward(() => !_world.IsHeated(tower), 120);
        await Frames(5);
        var kept = Glows(_view.ViewOf(tower.Id));

        // The pointer, the cursor, the attack order and the minimap before and after its destruction.
        var tank = designs.First(d => d.Stats.Weapons.Any(w => w.Effect == WeaponEffect.Heat));
        var home = FreeCellNear(Home().Cell, 4);
        var own = _world.SpawnUnit(tank.Blueprint, _player, FixVec2.CellCenter(home.X, home.Y), 0, tank.Stats);
        spawned.Add(own.Id);
        await Frames(3);
        _selection.Select([own.Id]);
        var at = await PointerOn(tower);
        var dot = _view.OwnerOnMinimap(tower);
        var alive = (Hit: _selection.HoverAt(at)?.Unit.Id, Cursor: _selection.CursorAt(at), Dot: _view.IsShownOnMinimap(tower));
        var ownerAlive = HitAs(tower.Owner);
        var (headingAlive, endAlive) = await AttackClick(at, tower, own);
        var unarmed = _world.SpawnUnit("EDUBU1", _player, FixVec2.CellCenter(home.X, home.Y), 0, RulesAdapter.ForBlueprint("EDUBU1"));
        spawned.Add(unarmed.Id);
        var listsAlive = await OrderLists(tower, unarmed);
        var peaceAlive = await AtPeace();
        _world.ScriptKillUnit(tower.Id);
        await FastForward(() => _world.Find(tower.Id) == null, 5);
        await Frames(3);
        var gone = (Hit: _selection.HoverAt(at)?.Unit.Id, Cursor: _selection.CursorAt(at), Dot: _view.IsShownOnMinimap(tower));
        var ownerGone = HitAs(tower.Owner);
        var listed = _view.Ghosts.Any(g => g.Unit.Id == tower.Id);
        Check("a glow seen last stays when the building cools down and is destroyed out of sight", left && cooled && kept && Glows(_view.ViewOf(tower.Id)),
            $"glow as sight ends {left}, cooled down {cooled}, then {kept}, destroyed {Glows(_view.ViewOf(tower.Id))}");
        Check("the pointer finds a building destroyed out of sight as before", alive.Hit == tower.Id && alive.Cursor == CursorKind.Attack && gone.Hit == alive.Hit && gone.Cursor == alive.Cursor,
            $"alive {alive}, destroyed {gone}");
        Check("the minimap keeps the dot of a building destroyed out of sight", alive.Dot && gone.Dot && listed && _view.OwnerOnMinimap(tower) == dot,
            $"shown {gone.Dot}, among the ghosts {listed}, owner {_view.OwnerOnMinimap(tower)} of {dot}");

        // The place may be out of reach: the way then ends as near as it gets, beside the building while it stands.
        var (headingGone, endGone) = await AttackClick(at, tower, own);
        // In a replay the player whose controls they are may own a building the player watched remembers.
        Check("the pointer and the cursor find a building destroyed out of sight as before, also for the player whose controls they are",
            ownerAlive.Hit == tower.Id && ownerGone == ownerAlive, $"alive {ownerAlive}, destroyed {ownerGone}");
        Check("an attack order on a building destroyed out of sight sends the units to its place",
            headingAlive && headingGone && Math.Abs(endAlive.X - endGone.X) <= 3 && Math.Abs(endAlive.Y - endGone.Y) <= 3,
            $"answered as an attack: alive {headingAlive}, destroyed {headingGone}; way to {endAlive}, then to {endGone}, building at {cell}");

        var listsGone = await OrderLists(tower, unarmed);
        var peaceGone = await AtPeace();
        Check("an attack order on a building destroyed out of sight goes into the list of an unarmed unit as before", listsAlive == (1, 0) && listsGone == listsAlive,
            $"orders listed with Shift, then after one given at once: alive {listsAlive}, destroyed {listsGone}");
        Check("an attack order on a building of a player at peace destroyed out of sight leaves an armed unit alone as before", peaceAlive == (0, 0) && peaceGone == peaceAlive,
            $"orders listed with Shift, then after one given at once: alive {peaceAlive}, destroyed {peaceGone}");

        (int? Hit, CursorKind? Cursor) HitAs(int player)
        {
            var controls = _selection.Player;
            _selection.Player = player;
            var answer = (_selection.HoverAt(at)?.Unit.Id, _selection.CursorAt(at));
            _selection.Player = controls;
            return answer;
        }

        async Task<(int Shift, int Now)> AtPeace()
        {
            _world.Issue(new DeclareRelationCommand(_player, tower.Owner, Relation.Neutral));
            var peace = await FastForward(() => !_world.AreHostile(_player, tower.Owner), 3, 1);
            var lists = await OrderLists(tower, own);
            _world.Issue(new DeclareRelationCommand(_player, tower.Owner, Relation.Enemy));
            await FastForward(() => _world.AreHostile(_player, tower.Owner), 3, 1);
            return peace ? lists : (-1, -1);
        }

        await Sight(cell, true);
        Check("the place in sight ends what was remembered", _view.ViewOf(tower.Id) == null && _view.Ghosts.All(g => g.Unit.Id != tower.Id) && _selection.HoverAt(at)?.Unit.Id != tower.Id,
            $"view left {_view.ViewOf(tower.Id) != null}, under the pointer {_selection.HoverAt(at)?.Unit.Id}");
        await Sight(cell, false);
    }

    /// <summary>How many attacks on the target a unit under way lists after one given with Shift, and then after one given at once.</summary>
    private async Task<(int Shift, int Now)> OrderLists(Unit target, Unit unit)
    {
        if (_view.ViewOf(target.Id) is not { } view)
            return (-1, -1);
        var (x, y) = FreeCellNear((unit.Position.Cell.X + 8, unit.Position.Cell.Y), 6);
        _world.Issue(new MoveCommand(_player, [unit.Id], x, y));
        await FastForward(() => unit.CurrentPath.Count > 0, 3, 1);
        _selection.IssueAttack(view, [unit.Id], OrderQueue.Append);
        await Frames(10);
        var shift = Attacks();
        _selection.IssueAttack(view, [unit.Id], OrderQueue.Now);
        await Frames(10);
        var now = Attacks();
        _world.Issue(new StopCommand(_player, [unit.Id]));
        await FastForward(() => unit.Order == UnitOrder.Idle && unit.CurrentPath.Count == 0, 5, 1);
        return (shift, now);

        int Attacks() => unit.Behaviour.QueuedOrders.Count(c => c is AttackCommand a && a.TargetUnitId == target.Id);
    }

    /// <summary>Right-clicks an attack on a building: whether the unit answers to an attack and drives off, and where its way ends. It is stopped then.</summary>
    private async Task<(bool Heading, (int X, int Y) End)> AttackClick(Vector2 at, Unit target, Unit own)
    {
        _orders.Clear();
        await Click(at, MouseButton.Right);
        await FastForward(() => own.CurrentPath.Count > 0, 3, 1);
        var answer = (_orders.OfType<AttackCommand>().Any(a => a.TargetUnitId == target.Id) && own.CurrentPath.Count > 0, own.CurrentPath.LastOrDefault());
        _world.Issue(new StopCommand(_player, [own.Id]));
        await FastForward(() => own.Order == UnitOrder.Idle && own.CurrentPath.Count == 0, 5, 1);
        return answer;
    }

    /// <summary>The mesh a wall segment or bridge piece shows now.</summary>
    private static Node3D? WorksMesh(UnitView? view) =>
        view?.GetChildren().FirstOrDefault(m => m is WallModel or BridgePieceModel)?.GetChildren().OfType<Node3D>().LastOrDefault(m => !m.IsQueuedForDeletion());

    /// <summary>The frame of its construction animation that a wall or bridge site shows, -1 without one.</summary>
    private float SiteFrame(Unit site) => WorksMesh(_view.ViewOf(site.Id)) is { } mesh && MeshAnimation.Of(mesh) is { } animation ? animation.GetFrame(2) : -1;

    /// <summary>Waits until sight of a site ends: the frame of its construction animation shown last while the player saw it.</summary>
    private async Task<float> LastFrameSeen(Unit site, int player)
    {
        var frame = SiteFrame(site);
        for (var i = 0; i < 600 && _world.IsVisibleTo(player, site); i++)
        {
            frame = SiteFrame(site);
            await Frames(1);
        }

        return frame;
    }

    /// <summary>An ED wall: the site under work keeps the progress seen last, a segment keeps its shape when its neighbour is destroyed, and one at the edge of sight goes on to a neighbour never seen.</summary>
    private async Task WallUntold(Unit near, List<int> spawned)
    {
        var money = _world.Player(near.Owner).Money; // the wall is paid for by its owner: given back
        try
        {
            await WallUntoldChecks(near, spawned);
        }
        finally
        {
            _world.SetMoney(near.Owner, money);
        }
    }

    private async Task WallUntoldChecks(Unit near, List<int> spawned)
    {
        var owner = near.Owner;
        const string BuilderBlueprint = "EDUBU1";
        var stats = RulesAdapter.ForBlueprint(BuilderBlueprint);
        if (stats.Builder?.Wall is not { } wall || WorksVisuals.WallVariants(wall).Count < 2 || Remote(near, owner, spawned) is not { } mark)
        {
            Check("a builder of ED walls and a place for one", false);
            return;
        }

        foreach (var research in RulesAdapter.ForBlueprint(wall).RequiredResearch)
            _world.GrantResearch(owner, research);
        _world.SetMoney(owner, _world.Player(owner).Money + 100000);
        var (bx, by) = FreeCellNear((mark.Position.Cell.X + 2, mark.Position.Cell.Y), 2);
        var builder = _world.SpawnUnit(BuilderBlueprint, owner, FixVec2.CellCenter(bx, by), 0, stats);
        spawned.Add(builder.Id);
        // Open ground around it: the builder has to get past the finished segments.
        bool Open((int X, int Y) c) => Enumerable.Range(-2, 5).All(dx => Enumerable.Range(-2, 5).All(dy => _world.Nav.IsPassable(c.X + dx, c.Y + dy)));
        if (FindLine((bx, by), 4, (a, b) => _world.PlanWall(owner, a, b, wall) is { CanBuild: true } plan && plan.Pieces.Count >= 5 && plan.Pieces.All(p => p.Valid && Open((p.X, p.Y))),
                minRadius: 3) is not { } line)
        {
            Check("a line for an enemy wall", false);
            return;
        }

        var cells = _world.PlanWall(owner, line.A, line.B, wall).Pieces.Select(p => (p.X, p.Y)).ToList();
        var middle = cells[cells.Count / 2];
        _world.Issue(new BuildWallCommand(owner, [builder.Id], line.A, line.B));
        await FastForward(() => cells.All(c => _world.WorksAt(c.X, c.Y) != null), 10, 1);
        var sites = cells.Select(c => _world.WorksAt(c.X, c.Y)).OfType<Unit>().ToList();
        spawned.AddRange(sites.Select(s => s.Id));

        // The last segment but one in sight alone, its neighbours never seen: the wall goes on, also at the edge of sight.
        if (sites.Count >= 5)
        {
            var edge = sites[^2];
            await Sight(edge.Position.Cell, true, 0);
            await Frames(30);
            var edgeMesh = WorksMesh(_view.ViewOf(edge.Id));
            var unseen = new[] { sites[^1], sites[^3] }.All(s => _view.ViewOf(s.Id) is { Visible: false, Seen: false });
            await Sight(middle, true, 5);
            await Frames(30);
            Check("a wall segment at the edge of sight joins a neighbour never seen", unseen && edgeMesh != null && WorksMesh(_view.ViewOf(edge.Id)) == edgeMesh,
                $"neighbours never seen {unseen}, the same shape with them in sight {WorksMesh(_view.ViewOf(edge.Id)) == edgeMesh}");
            await Sight(edge.Position.Cell, false, 0);
        }

        await Sight(middle, true, 5);

        // Sight ends while a segment is being built.
        Unit? Work() => _world.Find(builder.BuildSiteId) is { UnderConstruction: true } s && s.BuildProgress > Fix.Zero && s.BuildProgress < Fix.FromInt(s.Stats.BuildTicks / 3) ? s : null;
        Unit? site = null;
        await FastForward(() => (site ??= Work()) != null, 60, 1); // kept once found: the wait asks again two frames later
        // The script's reveal lasts 10 s and the wait for a site at work may take longer: renewed, so that the site is seen at work.
        if (site != null)
            await Sight(middle, true, 5);
        _world.ScriptHideArea(1 << _player, middle.X, middle.Y);
        if (site == null)
        {
            Check("an enemy wall under construction", false, $"{sites.Count} sites from {line.A} to {line.B}, builder {builder.Order} at {builder.Position.Cell}, way {builder.CurrentPath.Count}, tick {_world.Tick}, at {_world.Find(builder.BuildSiteId)?.Position.Cell}, built {string.Join(' ', sites.Select(s => $"{s.BuildProgress.ToFloat():0}/{s.Stats.BuildTicks}{(s.UnderConstruction ? "" : "!")}"))}");
            return;
        }

        var (frame, progress) = (await LastFrameSeen(site, _player), site.BuildProgress);
        await FastForward(() => !site.UnderConstruction || site.BuildProgress > progress + Fix.FromInt(site.Stats.BuildTicks / 3), 20, 1);
        Check("a wall's site keeps the progress seen last", frame > 0 && Mathf.IsEqualApprox(SiteFrame(site), frame) && (!site.UnderConstruction || site.BuildProgress > progress),
            $"frame {frame} → {SiteFrame(site)}, progress {progress.ToFloat():0} → {site.BuildProgress.ToFloat():0} of {site.Stats.BuildTicks}");

        var built = await FastForward(() => sites.All(s => !s.UnderConstruction), 120);
        await Sight(middle, true, 5);
        await Frames(30);

        // One segment in sight, its neighbour destroyed out of sight: the one seen keeps the shape that goes with the remembered one.
        var (last, beside) = (sites[^1], sites[^2]);
        var besideMesh = WorksMesh(_view.ViewOf(beside.Id));
        await Sight(middle, false);
        _world.ScriptKillUnit(last.Id);
        await FastForward(() => _world.Find(last.Id) == null, 5);
        await Sight(beside.Position.Cell, true, 0);
        await Frames(60);
        var alone = _view.ViewOf(beside.Id) is { FogFrozen: false } && _view.ViewOf(last.Id) is { Ghost: true, Visible: true };
        var besideKept = besideMesh != null && WorksMesh(_view.ViewOf(beside.Id)) == besideMesh;
        await Sight(middle, true, 5);
        await Frames(30);
        var besideAfter = WorksMesh(_view.ViewOf(beside.Id));
        Check("a wall segment in sight does not tell that its neighbour out of sight was destroyed", alone && besideKept && besideAfter != null && besideAfter != besideMesh,
            $"only the one in sight {alone}, its shape kept {besideKept}, new shape with both in sight {besideAfter != null && besideAfter != besideMesh}");
        await Sight(beside.Position.Cell, false, 0);

        var (gap, neighbour) = (sites[sites.Count / 2], sites[sites.Count / 2 - 1]);
        await Sight(middle, false);
        var mesh = WorksMesh(_view.ViewOf(neighbour.Id));
        _world.ScriptKillUnit(gap.Id);
        await FastForward(() => _world.Find(gap.Id) == null, 5);
        await Frames(60); // the segments look at their neighbours four times a second
        var kept = mesh != null && WorksMesh(_view.ViewOf(neighbour.Id)) == mesh && _view.ViewOf(gap.Id) is { Ghost: true, Visible: true };
        // An earlier segment destroyed later: the minimap still draws their dots in the order of their ids.
        // A standing segment before the gap, not the neighbour looked at below (the wall has five at least, FindLine above).
        if (sites.FirstOrDefault(s => s.IsAlive && s != neighbour && s.Id < gap.Id) is not { } first)
        {
            Check("ghosts keep their place among the minimap's dots", false, $"no segment before {gap.Id} but its neighbour");
            return;
        }

        _world.ScriptKillUnit(first.Id);
        await FastForward(() => _world.Find(first.Id) == null, 5);
        await Frames(3);
        var ghostIds = _view.Ghosts.Select(v => v.Unit.Id).ToList();
        Check("ghosts keep their place among the minimap's dots", ghostIds.Contains(first.Id) && ghostIds.Contains(gap.Id) && ghostIds.SequenceEqual(ghostIds.Order()),
            $"ghosts {string.Join(' ', ghostIds)}, destroyed {gap.Id} before {first.Id}");
        await Sight(middle, true, 5);
        await Frames(10);
        var after = WorksMesh(_view.ViewOf(neighbour.Id));
        Check("a wall keeps its shape when a segment is destroyed out of sight", built && kept && after != null && after != mesh && _view.ViewOf(gap.Id) == null,
            $"built {built} ({sites.Count(s => !s.UnderConstruction)} of {sites.Count} from {line.A} to {line.B}, {sites.Count(s => !s.IsAlive)} destroyed, builder {builder.Order} at {builder.Position.Cell}), shape kept {kept}, new shape in sight {after != null && after != mesh}, ghost left {_view.ViewOf(gap.Id) != null}");
        await Sight(middle, false);
    }

    /// <summary>
    /// A remembered building handed to somebody who becomes an ally later, in each tick of the vision's rhythm: the new one is shown from
    /// then on, the remembered one no longer.
    /// </summary>
    private async Task LateAllyShowsOne(Unit near, int rival, int phase, List<int> spawned)
    {
        if (Remote(near, near.Owner, spawned) is not { } tower)
        {
            Check("a place for a tower never seen (late ally)", false);
            return;
        }

        var cell = tower.Position.Cell;
        await Frames(2);
        await Sight(cell, true);
        await Sight(cell, false);
        if (_world.ScriptTransferUnit(tower.Id, rival) is not { } copy)
        {
            Check("a building handed over by a script", false);
            return;
        }

        spawned.Add(copy.Id);
        await Frames(20);
        var ghost = _view.ViewOf(tower.Id) is { Ghost: true, Visible: true } && _view.ViewOf(copy.Id) is { Visible: false };
        for (var i = 0; i < 300 && _world.Tick % 4 != phase; i++)
            await Frames(1);
        var from = _world.Tick % 4;
        int both = 0, none = 0;
        _world.Scripting.SetRelation(rival, _player, Relation.Ally);
        try
        {
            for (var i = 0; i < 30; i++)
            {
                await Frames(1);
                var (old, now) = (_view.ViewOf(tower.Id) is { Visible: true }, _view.ViewOf(copy.Id) is { Visible: true });
                both += old && now ? 1 : 0;
                none += old || now ? 0 : 1;
            }

            Check($"a remembered building handed to a later ally shows once (tick {from} of 4)",
                from == phase && ghost && both == 0 && none == 0 && _view.ViewOf(tower.Id) == null && _view.ViewOf(copy.Id) is { Visible: true },
                $"remembered before {ghost}, both in {both} frames, none in {none} of 30");
        }
        finally
        {
            _world.Scripting.SetRelation(rival, _player, Relation.Enemy);
        }

        await Frames(10);
    }

    /// <summary>
    /// A remembered building a script hands over, in each tick of the vision's rhythm: to the own player, where the new one replaces the
    /// remembered one at once, and to somebody else, where the remembered one stays until its place is seen. Never both, never none.
    /// </summary>
    private async Task ScriptTransferShowsOne(Unit near, int rival, int phase, List<int> spawned)
    {
        foreach (var receiver in new[] { _player, rival })
        {
            if (Remote(near, near.Owner, spawned) is not { } tower)
            {
                Check("a place for a tower never seen (hand-over)", false);
                return;
            }

            var cell = tower.Position.Cell;
            await Frames(2);
            await Sight(cell, true);
            await Sight(cell, false);
            for (var i = 0; i < 300 && _world.Tick % 4 != phase; i++)
                await Frames(1);
            var from = _world.Tick % 4;
            if (_world.ScriptTransferUnit(tower.Id, receiver) is not { } copy)
            {
                Check("a building handed over by a script", false);
                return;
            }

            spawned.Add(copy.Id);
            int both = 0, none = 0, copies = 0;
            async Task Watch(int frames)
            {
                for (var i = 0; i < frames; i++)
                {
                    await Frames(1);
                    var old = _view.ViewOf(tower.Id) is { Visible: true };
                    var now = _view.ViewOf(copy.Id) is { Visible: true };
                    both += old && now ? 1 : 0;
                    none += old || now ? 0 : 1;
                    copies += now ? 1 : 0;
                }
            }

            await Watch(40);
            var untold = receiver == _player ? copies == 40 : copies == 0 && _view.OwnerOnMinimap(tower) == near.Owner;
            _world.ScriptShowArea(1 << _player, cell.X, cell.Y, 1);
            await Watch(60);
            Check($"a remembered building handed over to {(receiver == _player ? "the own" : "another")} player shows once (tick {from} of 4)",
                from == phase && untold && both == 0 && none == 0 && _view.ViewOf(tower.Id) == null && _view.ViewOf(copy.Id) is { Visible: true },
                $"both in {both} frames, none in {none}, the new one in {copies} of 100");
            await Sight(cell, false);
        }
    }
}
