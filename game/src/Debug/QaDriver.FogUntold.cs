using Earth2150.Controls;
using Earth2150.Effects;
using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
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
            await WallUntold(near, spawned);
            for (var phase = 0; phase < 4; phase++)
                await ScriptTransferShowsOne(near, rival, phase, spawned);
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

    /// <summary>An enemy tower at a place nobody of the own side sees, away from the others of these checks.</summary>
    private Unit? Remote(Unit near, int owner, List<int> spawned)
    {
        foreach (var cell in FreeCells(near.Position.Cell, 6000, 10))
        {
            if (_world.IsCellVisible(_player, cell.X, cell.Y) ||
                spawned.Select(_world.Find).OfType<Unit>().Any(u => Math.Max(Math.Abs(u.Position.Cell.X - cell.X), Math.Abs(u.Position.Cell.Y - cell.Y)) < 12))
                continue;
            if (SpawnFinishedAt("EDBST", cell, owner) is not { } tower)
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

        // A repair unit that takes disabled buildings over: the cursor offers it only where the building is in sight.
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
        _world.Capture(tower, rival); // its electronics work again
        await Frames(10);
        var (owner, sparks) = (_view.OwnerOnMinimap(tower), Sparks(_view.ViewOf(tower.Id)));
        await Sight(cell, true);
        var (ownerSeen, sparksSeen) = (_view.OwnerOnMinimap(tower), Sparks(_view.ViewOf(tower.Id)));
        Check("a building taken over out of sight keeps its dot's colour and its sparks until it is seen",
            before != rival && owner == before && sparks && ownerSeen == rival && !sparksSeen && !tower.IsDisabled,
            $"minimap owner {before}, taken over by {rival}: {owner}, seen {ownerSeen}; sparks {sparks}, seen {sparksSeen}");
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
        var (headingAlive, endAlive) = await AttackClick(at, tower, own);
        _world.ScriptKillUnit(tower.Id);
        await FastForward(() => _world.Find(tower.Id) == null, 5);
        await Frames(3);
        var gone = (Hit: _selection.HoverAt(at)?.Unit.Id, Cursor: _selection.CursorAt(at), Dot: _view.IsShownOnMinimap(tower));
        var listed = _view.Ghosts.Any(g => g.Unit.Id == tower.Id);
        Check("a glow seen last stays when the building cools down and is destroyed out of sight", left && cooled && kept && Glows(_view.ViewOf(tower.Id)),
            $"glow as sight ends {left}, cooled down {cooled}, then {kept}, destroyed {Glows(_view.ViewOf(tower.Id))}");
        Check("the pointer finds a building destroyed out of sight as before", alive.Hit == tower.Id && alive.Cursor == CursorKind.Attack && gone.Hit == alive.Hit && gone.Cursor == alive.Cursor,
            $"alive {alive}, destroyed {gone}");
        Check("the minimap keeps the dot of a building destroyed out of sight", alive.Dot && gone.Dot && listed && _view.OwnerOnMinimap(tower) == dot,
            $"shown {gone.Dot}, among the ghosts {listed}, owner {_view.OwnerOnMinimap(tower)} of {dot}");

        // The place may be out of reach: the way then ends as near as it gets, beside the building while it stands.
        var (headingGone, endGone) = await AttackClick(at, tower, own);
        Check("an attack order on a building destroyed out of sight sends the units to its place",
            headingAlive && headingGone && Math.Abs(endAlive.X - endGone.X) <= 3 && Math.Abs(endAlive.Y - endGone.Y) <= 3,
            $"answered as an attack: alive {headingAlive}, destroyed {headingGone}; way to {endAlive}, then to {endGone}, building at {cell}");

        await Sight(cell, true);
        Check("the place in sight ends what was remembered", _view.ViewOf(tower.Id) == null && _view.Ghosts.All(g => g.Unit.Id != tower.Id) && _selection.HoverAt(at)?.Unit.Id != tower.Id,
            $"view left {_view.ViewOf(tower.Id) != null}, under the pointer {_selection.HoverAt(at)?.Unit.Id}");
        await Sight(cell, false);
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

    /// <summary>An ED wall: the site under work keeps the progress seen last, a segment keeps its shape when its neighbour is destroyed.</summary>
    private async Task WallUntold(Unit near, List<int> spawned)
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
        await Sight(middle, true, 5);

        // Sight ends while a segment is being built.
        Unit? Work() => _world.Find(builder.BuildSiteId) is { UnderConstruction: true } s && s.BuildProgress > Fix.Zero && s.BuildProgress < Fix.FromInt(s.Stats.BuildTicks / 3) ? s : null;
        await FastForward(() => Work() != null, 60, 1);
        var site = Work();
        _world.ScriptHideArea(1 << _player, middle.X, middle.Y);
        await FastForward(() => site == null || !_world.IsVisibleTo(_player, site), 5, 1);
        if (site == null)
        {
            Check("an enemy wall under construction", false, $"{sites.Count} sites, builder {builder.Order}");
            return;
        }

        var (frame, progress) = (SiteFrame(site), site.BuildProgress);
        await FastForward(() => !site.UnderConstruction || site.BuildProgress > progress + Fix.FromInt(site.Stats.BuildTicks / 3), 20, 1);
        Check("a wall's site keeps the progress seen last", frame >= 0 && Mathf.IsEqualApprox(SiteFrame(site), frame) && (!site.UnderConstruction || site.BuildProgress > progress),
            $"frame {frame} → {SiteFrame(site)}, progress {progress.ToFloat():0} → {site.BuildProgress.ToFloat():0} of {site.Stats.BuildTicks}");

        var built = await FastForward(() => sites.All(s => !s.UnderConstruction), 120);
        await Sight(middle, true, 5);
        await Frames(30);
        var (gap, neighbour) = (sites[sites.Count / 2], sites[sites.Count / 2 - 1]);
        await Sight(middle, false);
        var mesh = WorksMesh(_view.ViewOf(neighbour.Id));
        _world.ScriptKillUnit(gap.Id);
        await FastForward(() => _world.Find(gap.Id) == null, 5);
        await Frames(60); // the segments look at their neighbours four times a second
        var kept = mesh != null && WorksMesh(_view.ViewOf(neighbour.Id)) == mesh && _view.ViewOf(gap.Id) is { Ghost: true, Visible: true };
        await Sight(middle, true, 5);
        await Frames(10);
        var after = WorksMesh(_view.ViewOf(neighbour.Id));
        Check("a wall keeps its shape when a segment is destroyed out of sight", built && kept && after != null && after != mesh && _view.ViewOf(gap.Id) == null,
            $"built {built} ({sites.Count(s => !s.UnderConstruction)} of {sites.Count} from {line.A} to {line.B}, {sites.Count(s => !s.IsAlive)} destroyed, builder {builder.Order} at {builder.Position.Cell}), shape kept {kept}, new shape in sight {after != null && after != mesh}, ghost left {_view.ViewOf(gap.Id) != null}");
        await Sight(middle, false);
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
