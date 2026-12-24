using Earth2150.Campaigns;
using Earth2150.Persistence;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.Simulation.Vision;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// Checks shared by the scenarios "mines", "stealth", "artefacts", "superweapons", "fog" and "campaign": what only one side knows (its mines,
/// its hidden vehicles, the artefacts it has seen or a script gave it, its super weapons' missiles and launches, its units near the map's edge,
/// its transporter) follows the player watched in a replay (<see cref="GameSession.ViewAs"/>), and "Sicht: alles" shows everybody's.
/// </summary>
public partial class QaDriver
{
    /// <summary>
    /// Runs a check with the fog of war on, whatever the player's options or <c>--fog</c> say, and puts both back. The memory of buildings
    /// needs nothing: each player has their own (<see cref="UnitView.SeenBy"/>), and watching another one teaches the own player none.
    /// </summary>
    private async Task WithFog(Func<Task> check)
    {
        var option = FogOfWar.HiddenByOption;
        FogOfWar.HiddenByOption = false; // first: Enabled reads it
        var fog = FogOfWar.Enabled;
        FogOfWar.Enabled = true;
        try
        {
            await check();
        }
        finally
        {
            await Frames(2); // the views are shown or hidden for the own player again
            FogOfWar.Enabled = fog;
            FogOfWar.HiddenByOption = option;
        }
    }

    /// <summary>A mine like <paramref name="stats"/> that does no damage: no call takes a check's mine away, only a vehicle (<see cref="SetOff"/>).</summary>
    private static MineStats Blank(MineStats stats) => new(stats.Id, 0, Mesh: stats.Mesh);

    /// <summary>
    /// What <paramref name="shown"/> reads while the world stands still, as in a paused replay: for the own player, with
    /// <paramref name="other"/> watched, with the whole map shown, with <paramref name="other"/> watched again (the whole map must teach the
    /// player watched last nothing either), and for the own player again. Each on the first frame after the change, or <paramref name="frames"/> later.
    /// </summary>
    private async Task<(T Own, T Other, T All, T Again, T Back)> AsWatched<T>(int other, Func<T> shown, int frames = 1)
    {
        if (GameSession.Current is not { } session)
            throw new InvalidOperationException("no game session");
        var stopAt = _view.StopAtTick;
        try
        {
            _view.StopAtTick = _world.Tick;
            await Frames(2);
            var own = shown();
            session.ViewAs(other);
            await Frames(frames);
            var watched = shown();
            session.ViewAs(null);
            await Frames(frames);
            var all = shown();
            session.ViewAs(other);
            await Frames(frames);
            var again = shown();
            session.ViewAs(_player);
            await Frames(frames);
            return (own, watched, all, again, shown());
        }
        finally
        {
            session.ViewAs(_player);
            _view.StopAtTick = stopAt;
        }
    }

    /// <summary>Mines: each side's own are shown while it is watched, everybody's with the whole map, none of those with the warning ring.</summary>
    private async Task MinesOfThePlayerWatched(int enemy, Mine own, MinePresenter presenter)
    {
        if (_world.PlaceMine(Blank(own.Stats), enemy, 0, 0) is not { } theirs)
        {
            Check("an enemy mine on the map's corner", false);
            return;
        }

        var seen = await AsWatched(enemy, () => (Own: presenter.ShownAs(own.Id), Theirs: presenter.ShownAs(theirs.Id)));
        (bool, bool) plain = (true, false), hidden = (false, false);
        Check("mines are shown as the player watched knows them", seen.Own == (plain, hidden) && seen.Other == (hidden, plain) &&
                                                                  seen.All == (plain, plain) && seen.Again == seen.Other && seen.Back == (plain, hidden),
            $"(shown, ringed) of the own mine and of player {enemy}'s: own view {seen.Own}, player {enemy} watched {seen.Other}, " +
            $"the whole map {seen.All}, player {enemy} again {seen.Again}, back {seen.Back}");
        // The option that takes the fog away in a game is not a replay's whole map: it gives no mines away.
        var option = FogOfWar.HiddenByOption;
        FogOfWar.HiddenByOption = true;
        await Frames(2);
        var (ownMine, enemyMine) = (presenter.ShownAs(own.Id), presenter.ShownAs(theirs.Id));
        FogOfWar.HiddenByOption = option;
        Check("a game's fog option shows no enemy mines", ownMine == plain && enemyMine == hidden, $"own {ownMine}, player {enemy}'s {enemyMine}");
        Check("the check's mine is gone again", await SetOff(_world, theirs, _player));
    }

    /// <summary>Mines: one an enemy minelayer uncovered has the warning ring for that enemy only.</summary>
    private async Task UncoveredMineOfThePlayerWatched(int enemy, Mine uncovered, MinePresenter presenter)
    {
        var seen = await AsWatched(enemy, () => presenter.ShownAs(uncovered.Id));
        Check("an uncovered mine is ringed for the enemy watched only", seen is { Own: (true, false), Other: (true, true), All: (true, false), Again: (true, true), Back: (true, false) },
            $"(shown, ringed): own view {seen.Own}, player {enemy} watched {seen.Other}, the whole map {seen.All}, player {enemy} again {seen.Again}, back {seen.Back}");
    }

    /// <summary>Stealth: the hidden vehicles of the side watched are drawn see-through, those of every side with the whole map.</summary>
    private async Task HiddenVehiclesOfThePlayerWatched(int enemy, Unit own, StealthPresenter presenter)
    {
        var spot = FreeCellNear((own.Position.Cell.X - 14, own.Position.Cell.Y + 4), 4); // out of the other units' way
        var theirs = _world.SpawnUnit(own.TypeId, enemy, FixVec2.CellCenter(spot.X, spot.Y), 0, own.Stats);
        await FastForward(() => _world.IsCloaked(theirs) && _world.IsCloaked(own), 4);
        Check("a hidden shadow generator on either side", _world.IsCloaked(theirs) && _world.IsCloaked(own),
            $"own {_world.IsCloaked(own)}, player {enemy}'s {_world.IsCloaked(theirs)}");
        (bool Drawn, bool SeeThrough) Shown(Unit unit) => (_view.IsShownOnItsLayer(unit.Id), presenter.ShowsCloaked(unit.Id));
        var seen = await AsWatched(enemy, () => (Own: Shown(own), Theirs: Shown(theirs)));
        (bool, bool) seeThrough = (true, true), hidden = (false, false);
        Check("hidden vehicles are drawn see-through for the player watched",
            seen.Own == (seeThrough, hidden) && seen.Other == (hidden, seeThrough) && seen.All == (seeThrough, seeThrough) && seen.Again == seen.Other && seen.Back == seen.Own,
            $"(drawn, see-through) the own one and player {enemy}'s: own view {seen.Own}, player {enemy} watched {seen.Other}, the whole map {seen.All}, " +
            $"player {enemy} again {seen.Again}, back {seen.Back}");
        _world.ScriptRemoveUnit(theirs.Id);
    }

    /// <summary>
    /// Artefacts: one a script gave a player is shown while that player is watched, and one a player has seen stays shown to that player,
    /// also when they saw it while another was watched; the whole map shows all, also one nobody has seen, and teaches nobody.
    /// </summary>
    private async Task ArtefactsOfThePlayerWatched(string type, ArtefactPresenter presenter)
    {
        var other = Enumerable.Range(0, VisionGrid.MaxPlayers).Where(p => p != _player && !_world.SharesVision(p, _player)).FirstOrDefault(-1);
        // Four cells neither of the two has in sight.
        var cells = FreeCells((_world.Nav.Width / 2, _world.Nav.Height / 2), 2000, 1)
            .Where(c => !_world.IsCellVisible(_player, c.X, c.Y) && !_world.IsCellVisible(other, c.X, c.Y)).Take(4).ToList();
        if (other < 0 || cells.Count < 4)
        {
            Check("a player to watch and four cells out of sight", false, $"player {other}, {cells.Count} cells");
            return;
        }

        var own = _world.PlaceArtefact(type, cells[0].X, cells[0].Y, player: _player);
        var theirs = _world.PlaceArtefact(type, cells[1].X, cells[1].Y, player: other);
        var (found, glimpsed) = await Glimpse(other, type, cells[2].X, cells[2].Y);
        if (found == null)
        {
            Check("a cell shown to the player to watch", false, $"player {other}, {cells[2]}");
            _world.RemoveArtefact(own.Id);
            _world.RemoveArtefact(theirs.Id);
            return;
        }

        var unseen = _world.PlaceArtefact(type, cells[3].X, cells[3].Y);
        var seen = await AsWatched(other, () => (Own: presenter.IsShown(own.Id), Theirs: presenter.IsShown(theirs.Id), Found: presenter.IsShown(found.Id),
            Unseen: presenter.IsShown(unseen.Id)));
        Check("artefacts are shown as the player watched knows them",
            glimpsed && seen is { Own: (true, false, false, false), Other: (false, true, true, false), All: (true, true, true, true),
                Again: (false, true, true, false), Back: (true, false, false, false) },
            $"given to the own player, given to player {other}, seen by player {other} within one frame ({glimpsed}), seen by nobody: own view {seen.Own}, " +
            $"player {other} watched {seen.Other}, the whole map {seen.All}, player {other} again {seen.Again}, back {seen.Back}");
        foreach (var artefact in new[] { own, theirs, found, unseen })
            _world.RemoveArtefact(artefact.Id);
    }

    /// <summary>
    /// Places an artefact in the sight of <paramref name="player"/>, as a mission script does within a tick, and takes the sight away on the
    /// next one, within a single frame, as can happen at a replay's higher speeds. Returns the artefact and whether that worked: what
    /// shows it afterwards is the memory.
    /// </summary>
    private async Task<(Artefact? Found, bool WithinOneFrame)> Glimpse(int player, string type, int x, int y)
    {
        Artefact? found = null;
        ulong? seen = null, lost = null;
        void Watch(IReadOnlyList<SimEvent> events)
        {
            var visible = _world.IsCellVisible(player, x, y);
            if (seen == null && visible)
            {
                seen = Engine.GetProcessFrames();
                found = _world.PlaceArtefact(type, x, y);
                _world.ScriptHideArea(1 << player, x, y);
            }
            else if (seen != null && lost == null && !visible)
            {
                lost = Engine.GetProcessFrames();
            }
        }

        var speed = _view.TimeScale;
        _view.TickEvents += Watch;
        try
        {
            _view.TimeScale = 8;
            OS.DelayMsec(200); // the next frame, in which the cell is shown, has to make up for it: it takes many ticks
            await Frames(1);
            _world.ScriptShowArea(1 << player, x, y, 0);
            await Frames(2);
        }
        finally
        {
            _view.TickEvents -= Watch;
            _view.TimeScale = speed;
        }

        return (found, seen != null && seen == lost);
    }

    /// <summary>
    /// Super weapons: the launches and the missiles in flight of the player watched are shown under the fog, the other side's not, and the
    /// whole map shows both. An enemy silo out of the player's sight and the player's own out of the enemy's fire one missile each for every
    /// view: nothing of a launch is left to look at when the view changes afterwards.
    /// </summary>
    private async Task MissilesOfThePlayerWatched(Unit own)
    {
        var presenter = GetTree().CurrentScene?.GetNodeOrNull<SuperWeaponPresenter>("SuperWeapons");
        if (presenter == null || GameSession.Current is not { } session || EnemySilo() is not { } theirs)
        {
            Check("an enemy silo out of sight", false, $"presenter {presenter != null}");
            return;
        }

        await Frames(2);
        bool Sees(int player, Unit silo) => _world.IsCellVisible(player, silo.Position.Cell.X, silo.Position.Cell.Y);
        Check("neither side sees the other's silo", !Sees(_player, theirs) && !Sees(QaEnemy, own), $"own at {own.Position.Cell}, player {QaEnemy}'s at {theirs.Position.Cell}");
        try
        {
            var ownView = await Volley(_player);
            SuperMissile? Flying(Unit silo) => _world.SuperMissiles.LastOrDefault(m => m.ShooterId == silo.Id);
            if (Flying(own) is { } ours && Flying(theirs) is { } enemys)
            {
                // Over its silo each is in its owner's sight, in its dive over a place neither side sees.
                await Follow(ours, inSight: true);
                await Follow(enemys, inSight: true);
                foreach (var missile in new[] { ours, enemys }.OrderBy(m => m.Path is { } path ? path.ClimbTicks + path.WaitTicks - m.Elapsed : 0))
                {
                    await DiveOf(missile, 40);
                    await Follow(missile, inSight: false);
                }
            }
            else
            {
                Check("both missiles fly", false, $"own {Flying(own)?.Elapsed}, player {QaEnemy}'s {Flying(theirs)?.Elapsed}");
            }

            var (enemyView, all) = (await Volley(QaEnemy), await Volley(null));
            Check("launches are shown for the player watched", ownView == (1, 0) && enemyView == (0, 1) && all == (1, 1),
                $"(own, player {QaEnemy}'s): own view {ownView}, player {QaEnemy} watched {enemyView}, the whole map {all}");
        }
        finally
        {
            session.ViewAs(_player);
            await ForGameTime(() => _world.SuperMissiles.Count == 0, 60, 8);
            _world.ScriptRemoveUnit(theirs.Id);
            _world.ScriptRemoveUnit(theirs.AddOnOf);
        }

        async Task Follow(SuperMissile missile, bool inSight)
        {
            var other = missile.Owner == _player ? QaEnemy : _player;
            bool SeesMissile(int player) => _world.IsCellVisible(player, missile.Position.Cell.X, missile.Position.Cell.Y);
            var placed = !missile.IsHidden && _world.SuperMissiles.Contains(missile) && SeesMissile(missile.Owner) == inSight && !SeesMissile(other);
            var seen = await AsWatched(QaEnemy, () => presenter.ShownAs(missile.Id));
            (bool, bool) shown = (true, true), hidden = (false, false);
            var (forOwnView, forEnemyView) = missile.Owner == _player ? (shown, hidden) : (hidden, shown);
            Check($"player {missile.Owner}'s missile {(inSight ? "climbing in" : "diving out of")} its owner's sight is shown for the player watched",
                placed && seen == (forOwnView, forEnemyView, shown, forEnemyView, forOwnView),
                $"in flight and in sight as meant {placed}; (missile, smoke): own view {seen.Own}, player {QaEnemy} watched {seen.Other}, the whole map {seen.All}, " +
                $"player {QaEnemy} again {seen.Again}, back {seen.Back}");
        }

        // Loads both silos and fires one after the other with a player watched: how many launches of each were shown (-1: none took place).
        async Task<(int Own, int Theirs)> Volley(int? watched)
        {
            // A silo is taken up by its first tick, which empties it (SimWorld.SuperWeapons StateFor): load it only after that,
            // or the missile set here is gone before it is ready. A count of frames does not promise a tick.
            await ForGameTime(() => _world.SuperStateOf(own) != null && _world.SuperStateOf(theirs) != null, 5, 1);
            foreach (var silo in new[] { own, theirs })
                _world.ScriptSetAmmo(silo.Id, 100); // the driver plays the supply transporter
            await ForGameTime(() => _world.IsSuperReady(own) && _world.IsSuperReady(theirs), 60, 4);
            session.ViewAs(watched);
            await Frames(2);
            return (await Fire(own), await Fire(theirs));
        }

        async Task<int> Fire(Unit silo)
        {
            var (shown, events) = (presenter.LaunchesShown, _events.Count);
            if (EmptyTarget(silo) is { } target)
                _world.Issue(new SuperWeaponFireCommand(silo.Owner, silo.Id, target.X, target.Y));
            var launched = await ForGameTime(() => _events.Skip(events).OfType<SuperWeaponLaunched>().Any(l => l.BuildingId == silo.Id), 10, 1);
            return launched ? presenter.LaunchesShown - shown : -1;
        }
    }

    /// <summary>A missile control centre with one silo of <see cref="QaEnemy"/>'s where the player sees nothing, or null without room.</summary>
    private Unit? EnemySilo()
    {
        var centreType = RulesAdapter.BuildingBlueprint("EDBBC", []);
        var centreStats = RulesAdapter.ForBlueprint(centreType);
        if (centreStats.Structure?.AddOn is not { } siloName)
            return null;
        var siloType = RulesAdapter.BuildingBlueprint(siloName, []);
        var siloStats = RulesAdapter.ForBlueprint(siloType);
        var heading = LevelLoader.SimHeading(128);
        foreach (var site in FreeCells((_world.Nav.Width / 2, _world.Nav.Height / 2), 4000, 0))
        {
            var footprint = LevelLoader.FootprintCells(centreType, site.X, site.Y, 128);
            if (Ring(site, 6).Concat(Ring(site, 3)).Any(c => _world.IsCellVisible(_player, c.X, c.Y)) || _world.SiteProblem(centreStats, footprint, heading, site) != null)
                continue;
            var centre = _world.SpawnStructure(centreType, QaEnemy, site, heading, centreStats, footprint);
            for (var r = 1; r <= 6; r++)
            {
                foreach (var cell in Ring(site, r))
                {
                    var cells = LevelLoader.FootprintCells(siloType, cell.X, cell.Y, 128);
                    if (_world.AddOnSiteProblem(centre, siloStats, cells, heading, cell) != null)
                        continue;
                    var silo = _world.SpawnStructure(siloType, QaEnemy, cell, heading, siloStats, cells);
                    if (_world.AttachAddOn(silo.Id, centre.Id))
                        return silo;
                    _world.ScriptRemoveUnit(silo.Id);
                }
            }

            _world.ScriptRemoveUnit(centre.Id);
        }

        return null;
    }

    /// <summary>A cell in a silo's reach with nobody within 12 cells, out of the player's and of <see cref="QaEnemy"/>'s sight, or null.</summary>
    private (int X, int Y)? EmptyTarget(Unit silo)
    {
        var taken = _world.Units.Where(u => u.IsAlive).Select(u => u.Position.Cell).ToList();
        for (var y = 2; y < _world.Nav.Height; y += 4)
        {
            for (var x = 2; x < _world.Nav.Width; x += 4)
            {
                if (_world.SuperFireProblem(silo, x, y) == null && !_world.IsCellVisible(_player, x, y) && !_world.IsCellVisible(QaEnemy, x, y) && taken.All(c => Math.Max(Math.Abs(c.X - x), Math.Abs(c.Y - y)) > 12))
                    return (x, y);
            }
        }

        return null;
    }

    /// <summary>The map's barrier brightens near the units of the player watched, with the whole map near everybody's.</summary>
    private async Task BarrierOfThePlayerWatched(int other)
    {
        if (Find<MapBoundary>(GetTree().CurrentScene) is not { } barrier || !MapBoundary.Enabled)
        {
            GD.Print($"QA NOTE {_scenario}: no barrier at the map's edge (an option), its check is left out");
            return;
        }

        // Two columns of the first rows inside the line with nobody near, for a vehicle each that cannot drive (as in SetOff).
        var row = barrier.FirstRow + 1;
        bool Empty(int x) => _world.Units.All(u => !u.IsAlive || u.IsStructure || u.Position.Cell.Y > row + 10 || Math.Abs(u.Position.Cell.X - x) > 24);
        var columns = Enumerable.Range(0, _world.Nav.Width / 8).Select(i => i * 8 + 4).Where(x => !_world.InBorder(x, row) && Empty(x)).ToList();
        if (columns.Count == 0 || columns[^1] - columns[0] < 48)
        {
            Check("two empty places at the map's edge", false, $"{columns.Count} columns");
            return;
        }

        Unit Place(int player, int x) =>
            _world.SpawnUnit("EDUMI1", player, FixVec2.CellCenter(x, row), 0, new UnitStats { MaxHp = 100, Speed = Fix.Zero, SightRadius = 0 });
        var (own, theirs) = (Place(_player, columns[0]), Place(other, columns[^1]));
        await Until(() => _view.ViewOf(own.Id) != null && _view.ViewOf(theirs.Id) != null, 60);
        // The barrier reads the profile as drawn, which eases in for the own view (the first reading); a change of the view must show at once.
        await Until(() => barrier.ClosenessAtTop(columns[0]) > 0.5f, 120);
        try
        {
            // Two frames, so that the barrier's own frame has come after each change whichever frame the check wakes in.
            var seen = await AsWatched(other, () => (Own: barrier.ClosenessAtTop(columns[0]) > 0.5f, Theirs: barrier.ClosenessAtTop(columns[^1]) > 0.5f), frames: 2);
            Check("the map's barrier marks the units of the player watched", seen is { Own: (true, false), Other: (false, true), All: (true, true), Again: (false, true), Back: (true, false) },
                $"(near the own unit, near player {other}'s): own view {seen.Own}, player {other} watched {seen.Other}, the whole map {seen.All}, " +
                $"player {other} again {seen.Again}, back {seen.Back}");
        }
        finally
        {
            _world.ScriptRemoveUnit(own.Id);
            _world.ScriptRemoveUnit(theirs.Id);
        }
    }

    /// <summary>Campaign: the player's transporter, or its display over a landing zone, is not shown while a hostile player (the first one found, whatever it sees) is watched.</summary>
    private Task TransporterOfThePlayerWatched(CampaignWorlds worlds, SimWorld mission, string what, Func<bool> shown) => WithFog(async () =>
    {
        var other = Enumerable.Range(0, VisionGrid.MaxPlayers).FirstOrDefault(p => mission.AreHostile(p, worlds.LocalPlayer) && worlds.BaseWorld.AreHostile(p, worlds.LocalPlayer), -1);
        if (other < 0)
        {
            Check("an enemy to watch", false);
            return;
        }

        var seen = await AsWatched(other, shown);
        Check($"{what} is hidden while an enemy is watched", seen == (true, false, true, false, true),
            $"own view {seen.Own}, player {other} watched {seen.Other}, the whole map {seen.All}, player {other} again {seen.Again}, back {seen.Back}");
    });

    /// <summary>Whether a landing zone shows "Restzeit" now.</summary>
    private bool RemainingTimeShown() => Find<Label3D>(GetTree().CurrentScene, l =>
        l.Text.Contains(TransporterText.Lan("translateBuildingLandingTimeLong", "Restzeit").TrimEnd(' ', ':')) && l.IsVisibleInTree()) != null;

    /// <summary>
    /// Campaign: a mine and an artefact of another player's in both worlds, and one that player saw at the home base while the mission was
    /// shown, are on screen while that player is watched, also after a switch of the world, and not in the own view; an artefact of the own
    /// player's at the base the other way round; the whole map shows all. The worlds stand still meanwhile, as in a paused replay.
    /// </summary>
    private async Task KnownInBothWorlds(CampaignWorlds worlds, SimWorld missionWorld)
    {
        var home = worlds.BaseWorld;
        var other = Enumerable.Range(0, VisionGrid.MaxPlayers).FirstOrDefault(p => missionWorld.AreHostile(p, worlds.LocalPlayer) && home.AreHostile(p, worlds.LocalPlayer), -1); // SetOff needs an enemy
        if (other < 0 || GameSession.Current is not { } session || RulesAdapter.ForBlueprint("EDUMI1").Sapper is not { } sapper ||
            missionWorld.PlaceMine(Blank(sapper.Mine), other, 0, 0) is not { } missionMine)
        {
            Check("another player's mine in both worlds", false, $"player {other}");
            return;
        }

        if (home.PlaceMine(Blank(sapper.Mine), other, 0, 0) is not { } homeMine)
        {
            Check("another player's mine in both worlds", false, $"player {other}, none at the base");
            await SetOff(missionWorld, missionMine, worlds.LocalPlayer);
            return;
        }

        const string type = "NEASPECIAL1";
        var missionGiven = missionWorld.PlaceArtefact(type, 0, 0, player: other);
        var homeGiven = home.PlaceArtefact(type, 0, 0, player: other);
        var homeFound = home.PlaceArtefact(type, 1, 0);
        var homeOwn = home.PlaceArtefact(type, 2, 0, player: worlds.LocalPlayer);
        // Buildings of the own player's, which the other one sees only while the mission is shown: one while their memory is kept as in a
        // replay, one while they are the player watched, as in a game.
        var homeBuildings = home.Units.Where(u => u.Owner == worlds.LocalPlayer && u.IsStructure && !u.UnderConstruction && !home.IsVisibleTo(other, u)).OrderBy(u => u.Id).Take(2).ToArray();
        var rememberFor = worlds.BaseView.RememberFor;
        async Task<bool> Glimpse(Unit building)
        {
            var (x, y) = building.Position.Cell;
            home.ScriptShowArea(1 << other, x, y, 0);
            var shown = await Until(() => home.IsVisibleTo(other, building), 120);
            home.ScriptHideArea(1 << other, x, y);
            return shown && await Until(() => !home.IsVisibleTo(other, building), 120);
        }

        (bool Mine, bool Given) InMission() => (worlds.MissionView.GetNode<MinePresenter>("Mines").ShownAs(missionMine.Id).Visible,
            worlds.MissionView.GetNode<ArtefactPresenter>("Artefacts").IsShown(missionGiven.Id));
        (bool Mine, bool Given, bool Found, bool Own, bool Buildings) AtHome()
        {
            var artefacts = worlds.BaseView.GetNode<ArtefactPresenter>("Artefacts");
            return (worlds.BaseView.GetNode<MinePresenter>("Mines").ShownAs(homeMine.Id).Visible, artefacts.IsShown(homeGiven.Id), artefacts.IsShown(homeFound.Id),
                artefacts.IsShown(homeOwn.Id), homeBuildings.All(b => worlds.BaseView.IsShownOnItsLayer(b.Id)));
        }

        var stopAt = worlds.MissionView.StopAtTick;

        try
        {
            worlds.SwitchNow(false);
            home.ScriptShowArea(1 << other, homeFound.X, homeFound.Y, 0);
            var seen = await Until(() => home.IsCellVisible(other, homeFound.X, homeFound.Y), 120);
            home.ScriptHideArea(1 << other, homeFound.X, homeFound.Y);
            seen &= await Until(() => !home.IsCellVisible(other, homeFound.X, homeFound.Y), 120);
            worlds.BaseView.RememberFor = 1 << other;
            seen &= homeBuildings.Length == 2 && await Glimpse(homeBuildings[0]);
            worlds.BaseView.RememberFor = 0;
            session.ViewAs(other);
            seen &= homeBuildings.Length == 2 && await Glimpse(homeBuildings[1]);
            session.ViewAs(worlds.LocalPlayer);
            worlds.MissionView.StopAtTick = missionWorld.Tick; // the clock of both worlds
            await Frames(2);
            var ownMission = InMission();
            session.ViewAs(other);
            await Frames(1);
            var otherMission = InMission();
            worlds.SwitchNow(true);
            await Frames(1);
            var otherHome = AtHome();
            session.ViewAs(null);
            await Frames(1);
            var allHome = AtHome();
            session.ViewAs(other);
            await Frames(1);
            var againHome = AtHome();
            session.ViewAs(worlds.LocalPlayer);
            await Frames(1);
            var ownHome = AtHome();
            worlds.SwitchNow(false);
            await Frames(1);
            var backMission = InMission();
            Check("the mines, artefacts and buildings shown follow the player watched in both worlds",
                seen && ownMission == (false, false) && otherMission == (true, true) && otherHome == (true, true, true, false, true) &&
                allHome == (true, true, true, true, true) && againHome == otherHome && ownHome == (false, false, false, true, true) && backMission == (false, false),
                $"(mine, artefact) of player {other} in the mission: own view {ownMission}, that player watched {otherMission}, back {backMission}; at the base, with an artefact " +
                $"seen while the mission was shown ({seen}), one of the own player's and two buildings of theirs seen meanwhile too: that player watched {otherHome}, the whole map {allHome}, that player again {againHome}, own view {ownHome}");
        }
        finally
        {
            worlds.MissionView.StopAtTick = stopAt;
            worlds.BaseView.RememberFor = rememberFor;
            session.ViewAs(worlds.LocalPlayer);
            worlds.SwitchNow(false);
            missionWorld.RemoveArtefact(missionGiven.Id);
            home.RemoveArtefact(homeOwn.Id);
            home.RemoveArtefact(homeGiven.Id);
            home.RemoveArtefact(homeFound.Id);
        }

        // The base goes on into the next mission: no mine is left in it.
        var (missionGone, homeGone) = (await SetOff(missionWorld, missionMine, worlds.LocalPlayer), await SetOff(home, homeMine, worlds.LocalPlayer));
        Check("the check's mines are gone again", missionGone && homeGone, $"mission {missionGone}, base {homeGone}");
        // As in a game: the base's artefacts taken while the mission is shown rise when the player is back.
        var baseArtefacts = worlds.BaseView.GetNode<ArtefactPresenter>("Artefacts");
        var before = baseArtefacts.Rising;
        worlds.SwitchNow(true);
        await Frames(1);
        var rising = baseArtefacts.Rising;
        worlds.SwitchNow(false);
        Check("artefacts taken at the base rise when it is shown again", before == 0 && rising == 3, $"{before} before, {rising} of 3 after");
    }

    /// <summary>Takes a check's mine away: a vehicle of <paramref name="player"/>'s sets it off (it does no damage) and is removed again.</summary>
    private async Task<bool> SetOff(SimWorld world, Mine mine, int player)
    {
        // One that cannot drive (a vehicle leaves a closed cell, as the map's corner may be one, before the mine looks for it) and explores no more than the cell.
        var unit = world.SpawnUnit("EDUMI1", player, FixVec2.CellCenter(mine.X, mine.Y), 0, new UnitStats { MaxHp = 100, Speed = Fix.Zero, SightRadius = 0 });
        var gone = await Until(() => !world.Mines.Contains(mine), 120);
        world.ScriptRemoveUnit(unit.Id);
        return gone;
    }
}
