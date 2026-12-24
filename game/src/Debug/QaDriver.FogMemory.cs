using Earth2150.Menu;
using Earth2150.Persistence;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "fog", part two: what each player remembers as seen under the fog of war (<see cref="SimulationView"/>): looking through
/// another player's eyes or without fog teaches the own player no building, and which buildings were seen stays remembered meanwhile
/// (their look follows the world while the views are live, without fog).
/// </summary>
public partial class QaDriver
{
    /// <summary>Whether the player ever had a cell of the building in sight.</summary>
    private bool EverSeen(int player, Unit building)
    {
        var vision = _world.VisionFor(building.Layer);
        var (x, y) = building.Position.Cell;
        return vision.IsExplored(player, x, y) || building.Footprint.Any(c => vision.IsExplored(player, c.X, c.Y));
    }

    /// <summary>Whether a building is on screen although the own player does not see it and never saw the place.</summary>
    private bool ShownUnseen(Unit u) =>
        u.IsStructure && u.IsAlive && _view.IsShownOnItsLayer(u.Id) && !_world.IsVisibleTo(_player, u) && !EverSeen(_player, u);

    /// <summary>
    /// Fog: the option "Nebel des Krieges: Aus" is switched on and off, then another player is watched, then everything (a replay's
    /// "Sicht: Spieler N" and "Sicht: alles"): afterwards no building the own player never saw is on screen. To be called before any
    /// scout went out.
    /// </summary>
    private async Task NothingLearnedFromOtherViews(int other)
    {
        if (GameSession.Current is not { } session)
        {
            Check("the game session is there", false);
            return;
        }

        async Task LookAndReturn(string how, Action look, Action back)
        {
            await Frames(3);
            var before = _world.Units.Count(ShownUnseen);
            look();
            await Frames(3);
            var during = _world.Units.Count(ShownUnseen);
            back();
            await Frames(3);
            var after = _world.Units.Count(ShownUnseen);
            Check($"nothing learned from {how}", before == 0 && during > 0 && after == 0, $"buildings never seen on screen: {before} before, {during} meanwhile, {after} afterwards");
        }

        await LookAndReturn("the option without fog", () => SetFogOption(off: true), () => SetFogOption(off: false));
        await LookAndReturn("another player's view", () => session.ViewAs(other), () => session.ViewAs(_player));
        await LookAndReturn("the view of everything", () => session.ViewAs(null), () => session.ViewAs(_player));
    }

    /// <summary>The option "Nebel des Krieges": off, off but for the minimap ("Nur Minikarte"), or on.</summary>
    private static void SetFogOption(bool off, bool keepMinimap = false)
    {
        GameSettings.FogOfWarOff = off;
        GameSettings.FogOfWarKeepMinimap = keepMinimap;
        GameSettings.ApplyWorld();
    }

    /// <summary>
    /// Fog: a building the own player saw stays remembered while others are watched, also when it is destroyed meanwhile (its ghost is
    /// shown to the own player only, until the place is seen again); with "Nur Minikarte" the buildings once seen stay on the minimap
    /// when their models are built anew out of sight.
    /// </summary>
    private async Task RememberedPerPlayer(Unit near)
    {
        if (GameSession.Current is not { } session)
        {
            Check("the game session is there", false);
            return;
        }

        var owner = near.Owner;
        // Enemy towers out of everybody's sight but their owner's.
        var towers = new List<Unit>();
        foreach (var cell in FreeCells(near.Position.Cell, 4000, 8))
        {
            if (towers.Count == 4)
                break;
            if (_world.IsExplored(_player, cell.X, cell.Y) || towers.Any(t => Math.Max(Math.Abs(t.Position.Cell.X - cell.X), Math.Abs(t.Position.Cell.Y - cell.Y)) < 5))
                continue;
            if (SpawnFinishedAt("EDBST", cell, owner) is { } tower)
                towers.Add(tower);
        }

        Check("four enemy towers never seen", towers.Count == 4 && !towers.Any(t => EverSeen(_player, t)), string.Join(", ", towers.Select(t => t.Position.Cell)));
        if (towers.Count < 4)
        {
            foreach (var tower in towers)
                _world.ScriptRemoveUnit(tower.Id);
            return;
        }

        var (seen, never, both, onMinimap) = (towers[0], towers[1], towers[2], towers[3]);
        var third = Enumerable.Range(0, Simulation.Vision.VisionGrid.MaxPlayers).Last(p => p != _player && !_world.SharesVision(owner, p) && !towers.Any(t => _world.IsVisibleTo(p, t)));

        async Task ShowTo(int player, Unit tower)
        {
            var (x, y) = tower.Position.Cell;
            _world.ScriptShowArea(1 << player, x, y, 1);
            await FastForward(() => _world.IsVisibleTo(player, tower), 5);
            await Frames(3);
            _world.ScriptHideArea(1 << player, x, y);
            await FastForward(() => !_world.IsVisibleTo(player, tower), 5);
            await Frames(3);
        }

        async Task<bool> ShownTo(int? player, Unit tower)
        {
            session.ViewAs(player);
            await Frames(3);
            return _view.ViewOf(tower.Id) is { Visible: true };
        }

        // Seen by the third player within one frame only, as happens at a replay's higher speeds; before anybody who sees the tower is watched,
        // so its view has not been placed yet.
        var withinOneFrame = await GlimpsedWithinOneFrame(third, onMinimap);
        var notPlacedYet = _view.ViewOf(onMinimap.Id) is { Placed: false };
        var glimpseToThird = await ShownTo(third, onMinimap);
        var glimpsePlace = _view.ViewOf(onMinimap.Id)?.Position ?? default;
        var glimpseAt = _view.ToWorld(onMinimap.Position);
        var glimpseToOwn = await ShownTo(_player, onMinimap);
        Check("a building seen only between two frames is remembered at its place", withinOneFrame && notPlacedYet && !glimpseToOwn && glimpseToThird &&
            Math.Abs(glimpsePlace.X - glimpseAt.X) < 0.1f && Math.Abs(glimpsePlace.Z - glimpseAt.Z) < 0.1f,
            $"in sight within one frame {withinOneFrame}, not placed before {notPlacedYet}, shown to player {third} {glimpseToThird} at {glimpsePlace} ({onMinimap.Position.Cell}), to the own player {glimpseToOwn}");

        // Each player's own memory: seen by the own player only.
        await ShowTo(_player, seen);
        await ShowTo(_player, both);
        bool own = await ShownTo(_player, seen), others = await ShownTo(third, seen), owners = await ShownTo(owner, seen), again = await ShownTo(_player, seen);
        Check("a building seen is remembered by who saw it", own && !others && owners && again && !_world.IsVisibleTo(_player, seen),
            $"shown to the own player {own}, to player {third} who never saw it {others}, to its owner {owners}, to the own player again {again}");

        // A replay keeps the memory of the players not watched too: the third one sees a tower and its refit while the own player is
        // watched, loses sight of it, and finds it at its place as seen last, after another refit out of their sight.
        var rememberFor = _view.RememberFor;
        var money = _world.Player(owner).Money;
        try
        {
            _view.RememberFor = 1 << _player | 1 << third | 1 << owner; // the owner too, as in a replay: always seeing it, they must not keep it up to date
            var built = _view.ViewOf(never.Id);
            var weapon = BlueprintParts.Parse(never.TypeId).At(0).ToList(); // to be fitted again below
            var (nx, ny) = never.Position.Cell;
            _world.ScriptShowArea(1 << third, nx, ny, 1);
            await FastForward(() => _world.IsVisibleTo(third, never), 5);
            _world.Issue(new ChangeWeaponCommand(never.Owner, never.Id, 0, "")); // taken off at once
            await FastForward(() => _view.ViewOf(never.Id) != built, 5);
            var refitted = _view.ViewOf(never.Id);
            _world.ScriptHideArea(1 << third, nx, ny);
            await FastForward(() => !_world.IsVisibleTo(third, never), 5);
            bool toOwn = await ShownTo(_player, never), toThird = await ShownTo(third, never);
            var place = _view.ViewOf(never.Id)?.Position ?? default;
            var expected = _view.ToWorld(never.Position);
            var placed = Math.Abs(place.X - expected.X) < 0.1f && Math.Abs(place.Z - expected.Z) < 0.1f;
            var toOwnAgain = await ShownTo(_player, never);
            Check("a replay's player not watched remembers what they saw", refitted != built && !toOwn && toThird && placed && !toOwnAgain && !_world.IsVisibleTo(third, never),
                $"view built anew in player {third}'s sight {refitted != built}, shown to them {toThird} at {place} ({never.Position.Cell}), to the own player {toOwn}, {toOwnAgain}");

            // Fitted with its weapon again, out of everybody's sight but its owner's: it is the third player's view still, as they saw it.
            var typeSeen = refitted?.BuiltType;
            _world.SetMoney(owner, money + 100000); // the refit is paid for
            foreach (var part in weapon)
            {
                foreach (var id in RulesAdapter.PartOf(part)?.RequiredResearch ?? [])
                    _world.GrantResearch(owner, id);
            }

            _world.Issue(new ChangeWeaponCommand(owner, never.Id, 0, string.Join('@', weapon)));
            var refitAgain = await FastForward(() => !never.IsRefitting && never.TypeId != typeSeen, 90, 8);
            var kept = _view.ViewOf(never.Id) == refitted;
            var shownAgain = await ShownTo(third, never);
            var keptAfter = _view.ViewOf(never.Id) == refitted;
            Check("a building refitted again out of sight stays as the player not watched saw it", refitAgain && never.TypeId != typeSeen && kept && shownAgain && keptAfter &&
                !_world.IsVisibleTo(third, never) && !_world.IsVisibleTo(_player, never),
                $"{typeSeen} → {never.TypeId} in the simulation {refitAgain}, view kept {kept}, shown to player {third} {shownAgain}, view kept then {keptAfter}");
        }
        finally
        {
            _view.RememberFor = rememberFor;
            _world.SetMoney(owner, money);
            session.ViewAs(_player);
        }

        // Destroyed while another player is watched: the own player keeps its ghost, nobody else gets one.
        _world.ScriptSetHp(seen.Id, seen.MaxHp / 2);
        await Frames(3);
        _view.ViewOf(seen.Id)?.SetHovered(true, enemy: true);
        var barDamaged = _view.ViewOf(seen.Id)?.HealthBarShown;
        _view.ViewOf(seen.Id)?.SetHovered(false);
        Check("the pointer over a remembered building does not tell that it is damaged now", barDamaged == false && seen.Hp < seen.MaxHp && !_world.IsVisibleTo(_player, seen),
            $"health bar {barDamaged}, hit points {seen.Hp}/{seen.MaxHp}, in sight {_world.IsVisibleTo(_player, seen)}");
        _world.ScriptSetHp(seen.Id, seen.MaxHp);
        // A health bar only for the pointer, which came over the building in sight and stays: the bar stays as long, also with the ghost.
        var (seenX, seenY) = seen.Position.Cell;
        _world.ScriptShowArea(1 << _player, seenX, seenY, 1);
        await FastForward(() => _world.IsVisibleTo(_player, seen), 5);
        await Frames(3);
        _view.ViewOf(seen.Id)?.SetHovered(true, enemy: true);
        _world.ScriptHideArea(1 << _player, seenX, seenY);
        await FastForward(() => !_world.IsVisibleTo(_player, seen), 5);
        session.ViewAs(third);
        await Frames(3);
        var barBefore = _view.ViewOf(seen.Id)?.HealthBarShown;
        _world.ScriptKillUnit(seen.Id);
        await FastForward(() => _world.Find(seen.Id) == null, 5);
        await Frames(3);
        bool ghostOthers = await ShownTo(third, seen), ghostOwn = await ShownTo(_player, seen), ghostOwner = await ShownTo(owner, seen),
            ghostAll = await ShownTo(null, seen), ghostAgain = await ShownTo(_player, seen);
        Check("the ghost of a building destroyed meanwhile belongs to who saw it", _world.Find(seen.Id) == null && !ghostOthers && ghostOwn && !ghostOwner && !ghostAll && ghostAgain &&
            _view.ViewOf(seen.Id) is { Ghost: true }, $"shown to player {third} {ghostOthers}, to the own player {ghostOwn}, to its owner {ghostOwner}, without fog {ghostAll}, to the own player again {ghostAgain}");
        var barAfter = _view.ViewOf(seen.Id)?.HealthBarShown;
        _view.ViewOf(seen.Id)?.SetHovered(false);
        _selection.Deselect([]); // a change of the selection, and the pointer over it, must not draw the destroyed building's hit points
        _view.ViewOf(seen.Id)?.SetHovered(true, enemy: true);
        var barHovered = _view.ViewOf(seen.Id)?.HealthBarShown;
        _view.ViewOf(seen.Id)?.SetHovered(false);
        Check("the ghost of an undamaged building shows no health bar but the one under a resting pointer", barBefore == true && barAfter == true && barHovered == false && _view.ViewOf(seen.Id) is { Ghost: true, Visible: true, HealthBarShown: false },
            $"health bar under the pointer before {barBefore}, as a ghost {barAfter}, under the pointer again {barHovered}, then {_view.ViewOf(seen.Id)?.HealthBarShown}");
        SetFogOption(off: true);
        await Frames(3);
        var ghostOff = _view.ViewOf(seen.Id) is { Visible: true };
        SetFogOption(off: false);
        await Frames(3);
        var ghostOn = _view.ViewOf(seen.Id) is { Visible: true };
        _world.ScriptShowArea(1 << _player, seen.Position.Cell.X, seen.Position.Cell.Y, 1);
        await FastForward(() => _view.ViewOf(seen.Id) == null, 5);
        Check("a ghost outlasts the option without fog and goes when its place is seen", !ghostOff && ghostOn && _view.ViewOf(seen.Id) == null,
            $"shown without fog {ghostOff}, with fog again {ghostOn}, view left {_view.ViewOf(seen.Id) != null}");
        _world.ScriptHideArea(1 << _player, seen.Position.Cell.X, seen.Position.Cell.Y);

        // "Nur Minikarte": a building seen with the fog on, and one seen since, refitted out of sight, so that their views are built anew.
        try
        {
            SetFogOption(off: true, keepMinimap: true);
            await Frames(3);
            var kept = _view.IsShownOnMinimap(both);
            await ShowTo(_player, onMinimap);
            var since = _view.IsShownOnMinimap(onMinimap);
            var unseen = _view.IsShownOnMinimap(never);
            Check("the minimap alone keeps the buildings once seen", kept && since && !unseen, $"seen with the fog on {kept}, seen since {since}, never seen {unseen}");
            var (oldBoth, oldSince) = (_view.ViewOf(both.Id), _view.ViewOf(onMinimap.Id));
            bool Rebuilt() => _view.ViewOf(both.Id) != oldBoth && _view.ViewOf(onMinimap.Id) != oldSince;
            foreach (var tower in new[] { both, onMinimap })
                _world.Issue(new ChangeWeaponCommand(tower.Owner, tower.Id, 0, "")); // taken off at once
            await FastForward(Rebuilt, 5);
            bool keptRebuilt = _view.IsShownOnMinimap(both), sinceRebuilt = _view.IsShownOnMinimap(onMinimap);
            Check("a building refitted out of sight stays on the minimap", Rebuilt() && !_world.IsVisibleTo(_player, both) && !_world.IsVisibleTo(_player, onMinimap) && keptRebuilt && sinceRebuilt,
                $"views built anew {Rebuilt()}, seen with the fog on {keptRebuilt}, seen since {sinceRebuilt}");

            // A tower only the third player saw, destroyed out of their sight: its ghost is a dot of the third player's minimap alone, not of its
            // owner's nor of the own player's, whom the fog's friendly and in-sight answers (the empty place seen) would give one.
            Unit? doomed = null;
            foreach (var cell in FreeCells(near.Position.Cell, 4000, 8))
            {
                if (_world.IsExplored(_player, cell.X, cell.Y) || towers.Any(t => Math.Max(Math.Abs(t.Position.Cell.X - cell.X), Math.Abs(t.Position.Cell.Y - cell.Y)) < 5))
                    continue;
                if (SpawnFinishedAt("EDBST", cell, owner) is { } extra)
                {
                    doomed = extra;
                    break;
                }
            }

            if (doomed == null || EverSeen(_player, doomed))
            {
                Check("a tower never seen for the ghost on the minimap", false, doomed == null ? "no free cell" : $"seen by the own player at {doomed.Position.Cell}");
                if (doomed != null)
                    _world.ScriptRemoveUnit(doomed.Id);
            }
            else
            {
                var (doomedX, doomedY) = doomed.Position.Cell;
                var remembered = _view.RememberFor;
                try
                {
                    _view.RememberFor = 1 << third;
                    await ShowTo(third, doomed);
                    _world.ScriptKillUnit(doomed.Id);
                    await FastForward(() => _world.Find(doomed.Id) == null, 5);
                    _world.ScriptShowArea(1 << _player, doomedX, doomedY, 1);
                    await FastForward(() => _world.IsCellVisible(_player, doomedX, doomedY), 5);
                    await Frames(3);
                    var isGhost = _view.ViewOf(doomed.Id) is { Ghost: true };
                    session.ViewAs(third);
                    await Frames(3);
                    var dotThird = _view.IsShownOnMinimap(doomed);
                    session.ViewAs(owner);
                    await Frames(3);
                    var dotOwner = _view.IsShownOnMinimap(doomed);
                    session.ViewAs(_player);
                    await Frames(3);
                    var dotOwn = _view.IsShownOnMinimap(doomed);
                    Check("the minimap alone shows a destroyed tower's ghost to who remembers it only",
                        isGhost && dotThird && !dotOwner && !dotOwn && _world.IsCellVisible(_player, doomedX, doomedY),
                        $"ghost {isGhost}, dot for player {third} {dotThird}, for its owner {dotOwner}, for the own player seeing the empty place {dotOwn}");
                }
                finally
                {
                    _view.RememberFor = remembered;
                    session.ViewAs(_player);
                    _world.ScriptHideArea(1 << _player, doomedX, doomedY);
                }

                // The ghost goes when its place is seen again by the player who remembers it.
                _world.ScriptShowArea(1 << third, doomedX, doomedY, 1);
                await FastForward(() => _view.ViewOf(doomed.Id) == null, 5);
                _world.ScriptHideArea(1 << third, doomedX, doomedY);
            }
        }
        finally
        {
            SetFogOption(off: false);
        }

        await Frames(3);
        Check("what was seen with the minimap's fog alone is remembered with the fog on", _view.ViewOf(onMinimap.Id) is { Visible: true } && _view.ViewOf(never.Id) is { Visible: false },
            $"seen {_view.ViewOf(onMinimap.Id)?.Visible}, never seen {_view.ViewOf(never.Id)?.Visible}");

        // Out of the way for the scenarios after this, in everybody's sight, so that no ghost is left.
        var towersLeft = new[] { never, both, onMinimap };
        foreach (var tower in towersLeft)
            _world.ScriptShowArea(0xFFFF, tower.Position.Cell.X, tower.Position.Cell.Y, 1);
        await FastForward(() => towersLeft.All(t => _world.IsVisibleTo(_player, t) && _world.IsVisibleTo(third, t)), 5);
        foreach (var tower in towersLeft)
            _world.ScriptRemoveUnit(tower.Id);
        await FastForward(() => towersLeft.All(t => _view.ViewOf(t.Id) == null), 5);
        foreach (var tower in towersLeft)
            _world.ScriptHideArea(0xFFFF, tower.Position.Cell.X, tower.Position.Cell.Y);
    }

    /// <summary>
    /// Shows a building to a player whose memory is kept and takes the sight away a tick later, within a single frame. Returns whether that
    /// worked: what is remembered afterwards was seen between two frames.
    /// </summary>
    private async Task<bool> GlimpsedWithinOneFrame(int player, Unit building)
    {
        ulong? seen = null, lost = null;
        var (x, y) = building.Position.Cell;
        void Watch(IReadOnlyList<SimEvent> events)
        {
            var visible = _world.IsVisibleTo(player, building);
            if (seen == null && visible)
            {
                seen = Engine.GetProcessFrames();
                _world.ScriptHideArea(1 << player, x, y);
            }
            else if (seen != null && lost == null && !visible)
            {
                lost = Engine.GetProcessFrames();
            }
        }

        var (speed, rememberFor) = (_view.TimeScale, _view.RememberFor);
        _view.TickEvents += Watch;
        try
        {
            _view.RememberFor = 1 << player;
            _view.TimeScale = 8;
            OS.DelayMsec(200); // the next frame has to make up for it: it takes many ticks
            await Frames(1);
            _world.ScriptShowArea(1 << player, x, y, 0);
            await Frames(2);
        }
        finally
        {
            _view.TickEvents -= Watch;
            (_view.TimeScale, _view.RememberFor) = (speed, rememberFor);
        }

        return seen != null && seen == lost;
    }

    /// <summary>
    /// Fog: a bridge's deck lies while its pieces exist or their ghosts are shown to the player watched. A bridge a third player (a replay's
    /// memory) has seen is destroyed out of their sight: its ghosts lay no deck for the own player watched, but for the third player
    /// watched; a new bridge on the same cells keeps its deck when that player sees the place again and the ghosts go.
    /// </summary>
    private async Task BridgeGhostDeck()
    {
        if (GameSession.Current is not { } session || GetTree().CurrentScene?.GetNodeOrNull<TerrainRenderer>("Terrain") is not { } terrain)
        {
            Check("the game session and the terrain are there", false);
            return;
        }

        var builder = _world.Units.FirstOrDefault(u => u.Owner == _player && u.IsAlive && !u.UnderConstruction && u.Layer == SimWorld.SurfaceLayer && u.Stats.Builder?.Bridge != null);
        var set = builder?.Stats.Builder?.Bridge;
        if (builder == null || set == null)
        {
            GD.Print($"QA NOTE {_scenario}: bridge ghost deck: not checked, the player has no builder of bridges");
            return;
        }

        foreach (var piece in new[] { set.NarrowEnd, set.NarrowSpan })
        {
            foreach (var research in RulesAdapter.ForBlueprint(piece).RequiredResearch)
                _world.GrantResearch(_player, research);
        }

        var money = _world.Player(_player).Money;
        var rememberFor = _view.RememberFor;
        List<(int X, int Y)> cells = [];
        try
        {
            _world.SetMoney(_player, money + 1000000);
            if (FindLine(builder.Position.Cell, 0, (a, b) => LandWay(builder.Position.Cell, a) && _world.PlanBridge(_player, a, b, set, false).CanBuild, maxRadius: 60, water: true) is not { } crossing)
            {
                Check("a crossing for a bridge", false, "no crossing within 60 cells");
                return;
            }

            cells = _world.PlanBridge(_player, crossing.A, crossing.B, set, false).Pieces.Select(p => (p.X, p.Y)).ToList();
            var third = Enumerable.Range(0, Simulation.Vision.VisionGrid.MaxPlayers).Last(p => p != _player && !_world.SharesVision(_player, p) && !cells.Any(c => _world.IsCellVisible(p, c.X, c.Y)));
            var testCell = cells[cells.Count / 2];
            _view.RememberFor = 1 << third;

            async Task<bool> Build(Func<Task>? meanwhile = null)
            {
                _world.Issue(new BuildBridgeCommand(_player, [builder.Id], crossing.A, crossing.B, Wide: false));
                if (meanwhile != null)
                    await meanwhile();
                var done = await FastForward(() => cells.All(c => _world.WorksAt(c.X, c.Y) is { IsAlive: true, UnderConstruction: false }), 400);
                await Frames(3);
                return done;
            }

            // A bridge that collapses takes the units on it along: the builder stands off it.
            async Task StandOff()
            {
                var (x, y) = FreeCellNear(crossing.A, 4);
                _world.Issue(new MoveCommand(_player, [builder.Id], x, y));
                await FastForward(() => !builder.IsAlive || !cells.Contains(builder.Position.Cell), 60);
            }

            async Task ThirdSees(bool sees)
            {
                foreach (var (x, y) in cells)
                {
                    if (sees)
                        _world.ScriptShowArea(1 << third, x, y, 0);
                    else
                        _world.ScriptHideArea(1 << third, x, y);
                }

                await FastForward(() => cells.All(c => _world.IsCellVisible(third, c.X, c.Y) == sees), 5);
                await Frames(3);
            }

            bool Deck((int X, int Y) cell) => !float.IsNaN(terrain.DeckAt(cell.X, cell.Y));
            bool DecksEverywhere() => cells.All(Deck);
            bool NoDeck() => cells.All(c => !Deck(c));

            // The third player is watched and loses sight of the bridge while a piece is being built.
            async Task SiteOutOfSight()
            {
                Unit? Work() => _world.Find(builder.BuildSiteId) is { UnderConstruction: true, Stats.Works: WorksKind.Bridge } s && s.BuildProgress > Simulation.Math.Fix.Zero &&
                                s.BuildProgress < Simulation.Math.Fix.FromInt(s.Stats.BuildTicks / 3) ? s : null;
                await FastForward(() => cells.All(c => _world.WorksAt(c.X, c.Y) != null), 10, 1);
                await ThirdSees(true);
                session.ViewAs(third);
                // The way there fast, the work at the game's own pace: FastForward counts frames too, and a piece starts within a few ticks.
                await FastForward(() => cells.Any(c => Math.Abs(c.X - builder.Position.Cell.X) <= 3 && Math.Abs(c.Y - builder.Position.Cell.Y) <= 3), 120);
                Unit? site = null;
                await FastForward(() => (site ??= Work()) != null, 60, 1);
                // The script's reveal lasts 10 s and the wait for a site at work may take longer: renewed, so that the site is seen at work.
                if (site != null)
                    await ThirdSees(true);
                foreach (var (x, y) in cells)
                    _world.ScriptHideArea(1 << third, x, y);
                var frame = site == null ? -1f : await LastFrameSeen(site, third);
                var progress = site?.BuildProgress ?? default;
                await FastForward(() => site is not { UnderConstruction: true } || site.BuildProgress > progress + Simulation.Math.Fix.FromInt(site.Stats.BuildTicks / 3), 30, 1);
                Check("a bridge's site keeps the progress seen last", site != null && frame > 0 && Mathf.IsEqualApprox(SiteFrame(site), frame) &&
                    (!site.UnderConstruction || site.BuildProgress > progress) && !_world.IsVisibleTo(third, site),
                    site == null ? "no piece under construction" : $"frame {frame} → {SiteFrame(site)}, progress {progress.ToFloat():0} → {site.BuildProgress.ToFloat():0} of {site.Stats.BuildTicks}");
                session.ViewAs(_player);
                await Frames(3);
            }

            var built = await Build(SiteOutOfSight);
            var pieces = cells.Select(c => _world.WorksAt(c.X, c.Y)).ToList();
            Check("a bridge is built and lays its decks", built && DecksEverywhere() && pieces.All(p => p != null), $"{cells.Count} cells from {crossing.A} to {crossing.B}, built {built}, decks {cells.Count(Deck)}");
            if (!built || pieces.Any(p => p == null))
            {
                foreach (var piece in pieces)
                {
                    if (piece != null)
                        _world.ScriptRemoveUnit(piece.Id);
                }

                return;
            }

            var oldIds = pieces.Select(p => p!.Id).ToList(); // none is null: checked above
            var oldTest = oldIds[cells.IndexOf(testCell)];

            // Seen by the third player, then destroyed out of their sight: their ghosts, not the own player's.
            await ThirdSees(true);
            await ThirdSees(false);
            await StandOff();
            foreach (var id in oldIds)
                _world.ScriptKillUnit(id);
            await FastForward(() => oldIds.All(id => _world.Find(id) == null), 5);
            await Frames(5);
            var ghost = _view.ViewOf(oldTest) is { Ghost: true };
            bool toOwn = _view.IsShownOnItsLayer(oldTest), noDeck = NoDeck();
            session.ViewAs(third);
            await Frames(5);
            bool toThird = _view.IsShownOnItsLayer(oldTest), deckThird = DecksEverywhere();
            session.ViewAs(_player);
            await Frames(5);
            var noDeckAgain = NoDeck();
            Check("the ghost of a bridge piece not shown to the player watched lays no deck", ghost && !toOwn && noDeck && toThird && deckThird && noDeckAgain,
                $"ghost {ghost}, shown to the own player {toOwn}, decks then {cells.Count(Deck)}/{cells.Count} (none expected), to player {third} {toThird}, decks then {deckThird}, own again {noDeckAgain}");

            // A new bridge on the same cells while the ghosts are shown (the third player watched): they go when the place is seen again,
            // and the decks stay with the new pieces.
            session.ViewAs(third);
            var rebuilt = await Build();
            var newIds = cells.Select(c => _world.WorksAt(c.X, c.Y)?.Id ?? 0).ToList();
            // One new deck gets a height of its own, as another bridge's may have: the ghosts, hidden and shown again, must not lay theirs over it.
            session.ViewAs(_player);
            await Frames(5);
            var height = terrain.DeckAt(testCell.X, testCell.Y) + 1;
            terrain.SetDeck(testCell.X, testCell.Y, height);
            session.ViewAs(third);
            await Frames(5);
            bool ghostAgain = _view.IsShownOnItsLayer(oldTest), heightKept = terrain.DeckAt(testCell.X, testCell.Y) == height;
            // Another cell's deck is laid by the ghost itself (none lies there), then the new piece's over it: the ghost leaves that one when it goes.
            var ownCell = cells.First(c => c != testCell);
            terrain.SetDeck(ownCell.X, ownCell.Y, null);
            await Frames(3);
            var ghostLaid = Deck(ownCell);
            terrain.SetDeck(ownCell.X, ownCell.Y, height);
            var before = ghostLaid && DecksEverywhere();
            var ghostsBefore = oldIds.Count(id => _view.ViewOf(id) != null);
            await ThirdSees(true);
            await FastForward(() => oldIds.All(id => _view.ViewOf(id) == null), 5);
            await Frames(3);
            var ghostsLeft = oldIds.Count(id => _view.ViewOf(id) != null);
            var after = DecksEverywhere();
            session.ViewAs(_player);
            await Frames(3);
            Check("the ghost of a bridge piece shown again keeps the height of the new deck", ghostAgain && heightKept && terrain.DeckAt(testCell.X, testCell.Y) == height,
                $"ghost shown again {ghostAgain}, height kept then {heightKept}, once the ghost is gone {terrain.DeckAt(testCell.X, testCell.Y)} of {height}");
            Check("the ghost of a bridge piece goes and leaves the deck of the new piece on its cell", rebuilt && newIds.All(id => id != 0 && !oldIds.Contains(id)) && before && ghostsBefore > 0 && ghostsLeft == 0 && after && DecksEverywhere() && terrain.DeckAt(ownCell.X, ownCell.Y) == height,
                $"rebuilt {rebuilt}, ghosts {ghostsBefore} → {ghostsLeft}, decks before {before}, after {after} ({cells.Count(Deck)}/{cells.Count} with the own player watched)");

            // Out of the way: the new bridge goes too, in the third player's sight, so that no ghost of it is left.
            await StandOff();
            await ThirdSees(true);
            foreach (var id in newIds.Where(id => id != 0))
                _world.ScriptKillUnit(id);
            await FastForward(() => newIds.All(id => _world.Find(id) == null), 5);
            await Frames(5);
        }
        finally
        {
            foreach (var (x, y) in cells)
                _world.ScriptHideArea(_view.RememberFor, x, y);
            _view.RememberFor = rememberFor;
            _world.SetMoney(_player, money);
            session.ViewAs(_player);
        }
    }
}
