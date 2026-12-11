using Earth2150.Menu;
using Earth2150.Persistence;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "fog", part two: what each player remembers as seen under the fog of war (<see cref="SimulationView"/>): looking through
/// another player's eyes or without fog teaches the own player nothing, and what was seen stays remembered meanwhile.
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
            return;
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

        // Each player's own memory: seen by the own player only.
        await ShowTo(_player, seen);
        await ShowTo(_player, both);
        bool own = await ShownTo(_player, seen), others = await ShownTo(third, seen), owners = await ShownTo(owner, seen), again = await ShownTo(_player, seen);
        Check("a building seen is remembered by who saw it", own && !others && owners && again && !_world.IsVisibleTo(_player, seen),
            $"shown to the own player {own}, to player {third} who never saw it {others}, to its owner {owners}, to the own player again {again}");

        // A replay keeps the memory of the players not watched too: the third one sees a tower and its refit while the own player is
        // watched, loses sight of it, and finds it at its place as seen last, after another refit out of their sight.
        var rememberFor = _view.RememberFor;
        try
        {
            _view.RememberFor = 1 << third;
            var built = _view.ViewOf(never.Id);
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
        }
        finally
        {
            _view.RememberFor = rememberFor;
            session.ViewAs(_player);
        }

        // Destroyed while another player is watched: the own player keeps its ghost, nobody else gets one.
        session.ViewAs(third);
        await Frames(3);
        _world.ScriptKillUnit(seen.Id);
        await FastForward(() => _world.Find(seen.Id) == null, 5);
        await Frames(3);
        bool ghostOthers = await ShownTo(third, seen), ghostOwn = await ShownTo(_player, seen), ghostOwner = await ShownTo(owner, seen),
            ghostAll = await ShownTo(null, seen), ghostAgain = await ShownTo(_player, seen);
        Check("the ghost of a building destroyed meanwhile belongs to who saw it", _world.Find(seen.Id) == null && !ghostOthers && ghostOwn && !ghostOwner && !ghostAll && ghostAgain &&
            _view.ViewOf(seen.Id) is { Ghost: true }, $"shown to player {third} {ghostOthers}, to the own player {ghostOwn}, to its owner {ghostOwner}, without fog {ghostAll}, to the own player again {ghostAgain}");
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
        }
        finally
        {
            SetFogOption(off: false);
        }

        await Frames(3);
        Check("what was seen with the minimap's fog alone is remembered with the fog on", _view.ViewOf(onMinimap.Id) is { Visible: true } && _view.ViewOf(never.Id) is { Visible: false },
            $"seen {_view.ViewOf(onMinimap.Id)?.Visible}, never seen {_view.ViewOf(never.Id)?.Visible}");
    }
}
