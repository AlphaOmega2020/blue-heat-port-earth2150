using Earth2150.Persistence;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.Simulation.Vision;
using Earth2150.World;

namespace Earth2150.Debug;

/// <summary>
/// Checks shared by the scenarios "mines", "stealth", "artefacts" and "campaign": what only one side knows (its mines, its hidden vehicles,
/// the artefacts it has seen or a script gave it) follows the player watched in a replay (<see cref="GameSession.ViewAs"/>), and "Sicht:
/// alles" shows everybody's.
/// </summary>
public partial class QaDriver
{
    /// <summary>
    /// What <paramref name="shown"/> reads while the world stands still, as in a paused replay: for the own player, with
    /// <paramref name="other"/> watched, with the whole map shown, and for the own player again.
    /// </summary>
    private async Task<(T Own, T Other, T All, T Back)> AsWatched<T>(int other, Func<T> shown)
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
            await Frames(2);
            var watched = shown();
            session.ViewAs(null);
            await Frames(2);
            var all = shown();
            session.ViewAs(_player);
            await Frames(2);
            return (own, watched, all, shown());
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
        // On the map's corner, which no vehicle reaches: a mine cannot be taken away again.
        if (_world.PlaceMine(own.Stats, enemy, 0, 0) is not { } theirs)
        {
            Check("an enemy mine on the map's corner", false);
            return;
        }

        var seen = await AsWatched(enemy, () => (Own: presenter.ShownAs(own.Id), Theirs: presenter.ShownAs(theirs.Id)));
        (bool, bool) plain = (true, false), hidden = (false, false);
        Check("mines are shown as the player watched knows them", seen.Own == (plain, hidden) && seen.Other == (hidden, plain) &&
                                                                  seen.All == (plain, plain) && seen.Back == (plain, hidden),
            $"(shown, ringed) of the own mine and of player {enemy}'s: own view {seen.Own}, player {enemy} watched {seen.Other}, the whole map {seen.All}, back {seen.Back}");
        // The option that takes the fog away in a game is not a replay's whole map: it gives no mines away.
        var option = FogOfWar.HiddenByOption;
        FogOfWar.HiddenByOption = true;
        await Frames(2);
        var (ownMine, enemyMine) = (presenter.ShownAs(own.Id), presenter.ShownAs(theirs.Id));
        FogOfWar.HiddenByOption = option;
        Check("a game's fog option shows no enemy mines", ownMine == plain && enemyMine == hidden, $"own {ownMine}, player {enemy}'s {enemyMine}");
    }

    /// <summary>Mines: one an enemy minelayer uncovered has the warning ring for that enemy only.</summary>
    private async Task UncoveredMineOfThePlayerWatched(int enemy, Mine uncovered, MinePresenter presenter)
    {
        var seen = await AsWatched(enemy, () => presenter.ShownAs(uncovered.Id));
        Check("an uncovered mine is ringed for the enemy watched only", seen is { Own: (true, false), Other: (true, true), All: (true, false), Back: (true, false) },
            $"(shown, ringed): own view {seen.Own}, player {enemy} watched {seen.Other}, the whole map {seen.All}, back {seen.Back}");
    }

    /// <summary>Stealth: the hidden vehicles of the side watched are drawn see-through, those of every side with the whole map.</summary>
    private async Task HiddenVehiclesOfThePlayerWatched(int enemy, Unit own, StealthPresenter presenter)
    {
        var spot = FreeCellNear((own.Position.Cell.X - 14, own.Position.Cell.Y + 4), 4); // out of the other units' way
        var theirs = _world.SpawnUnit(own.TypeId, enemy, FixVec2.CellCenter(spot.X, spot.Y), 0, own.Stats);
        await FastForward(() => _world.IsCloaked(theirs) && _world.IsCloaked(own), 4);
        Check("a hidden shadow generator on either side", _world.IsCloaked(theirs) && _world.IsCloaked(own),
            $"own {_world.IsCloaked(own)}, player {enemy}'s {_world.IsCloaked(theirs)}");
        var seen = await AsWatched(enemy, () => (Own: presenter.ShowsCloaked(own.Id), Theirs: presenter.ShowsCloaked(theirs.Id)));
        Check("hidden vehicles are drawn see-through for the player watched",
            seen is { Own: (true, false), Other: (false, true), All: (true, true), Back: (true, false) },
            $"see-through the own one and player {enemy}'s: own view {seen.Own}, player {enemy} watched {seen.Other}, the whole map {seen.All}, back {seen.Back}");
        _world.ScriptRemoveUnit(theirs.Id);
    }

    /// <summary>
    /// Artefacts: one a script gave a player is shown while that player is watched, and one a player has seen stays shown to that player,
    /// also when they saw it while another was watched; the whole map shows all and teaches nobody.
    /// </summary>
    private async Task ArtefactsOfThePlayerWatched(string type, ArtefactPresenter presenter)
    {
        var other = Enumerable.Range(0, VisionGrid.MaxPlayers).Where(p => p != _player && !_world.SharesVision(p, _player)).FirstOrDefault(-1);
        // Three cells neither of the two has in sight.
        var cells = FreeCells((_world.Nav.Width / 2, _world.Nav.Height / 2), 2000, 1)
            .Where(c => !_world.IsCellVisible(_player, c.X, c.Y) && !_world.IsCellVisible(other, c.X, c.Y)).Take(3).ToList();
        if (other < 0 || cells.Count < 3)
        {
            Check("a player to watch and three cells out of sight", false, $"player {other}, {cells.Count} cells");
            return;
        }

        var own = _world.PlaceArtefact(type, cells[0].X, cells[0].Y, player: _player);
        var theirs = _world.PlaceArtefact(type, cells[1].X, cells[1].Y, player: other);
        var found = _world.PlaceArtefact(type, cells[2].X, cells[2].Y);
        _world.ScriptShowArea(1 << other, found.X, found.Y, 0);
        await FastForward(() => _world.IsCellVisible(other, found.X, found.Y), 5);
        await Frames(3);
        _world.ScriptHideArea(1 << other, found.X, found.Y);
        await FastForward(() => !_world.IsCellVisible(other, found.X, found.Y), 5);
        var seen = await AsWatched(other, () => (Own: presenter.IsShown(own.Id), Theirs: presenter.IsShown(theirs.Id), Found: presenter.IsShown(found.Id)));
        Check("artefacts are shown as the player watched knows them",
            seen is { Own: (true, false, false), Other: (false, true, true), All: (true, true, true), Back: (true, false, false) },
            $"given to the own player, given to player {other}, seen by player {other}: own view {seen.Own}, player {other} watched {seen.Other}, " +
            $"the whole map {seen.All}, back {seen.Back}");
        foreach (var artefact in new[] { own, theirs, found })
            _world.RemoveArtefact(artefact.Id);
    }

    /// <summary>
    /// Campaign: whether a mine and an artefact of <paramref name="other"/>'s in <paramref name="view"/>'s world are shown in the own view
    /// and with that player watched. The presenters are asked without a frame in between, so nothing else is shown or remembered for that
    /// player.
    /// </summary>
    private static ((bool Mine, bool Artefact) Own, (bool Mine, bool Artefact) Other) KnownInWorld(GameSession session, SimulationView view, int player, int other)
    {
        if (view.GetNodeOrNull<MinePresenter>("Mines") is not { } mines || view.GetNodeOrNull<ArtefactPresenter>("Artefacts") is not { } artefacts ||
            RulesAdapter.ForBlueprint("EDUMI1").Sapper is not { } sapper || view.World.PlaceMine(sapper.Mine, other, 0, 0) is not { } mine)
            return default;
        var artefact = view.World.PlaceArtefact("NEASPECIAL1", 0, 0, player: other);
        (bool, bool) Shown()
        {
            mines._Process(0);
            artefacts._Process(0);
            return (mines.ShownAs(mine.Id).Visible, artefacts.IsShown(artefact.Id));
        }

        var own = Shown();
        session.ViewAs(other);
        var watched = Shown();
        session.ViewAs(player);
        view.World.RemoveArtefact(artefact.Id);
        return (own, watched);
    }
}
