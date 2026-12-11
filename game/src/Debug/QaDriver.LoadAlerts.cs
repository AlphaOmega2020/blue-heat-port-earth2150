using Earth2150.Audio;
using Earth2150.Core;
using Earth2150.Persistence;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "loadalerts" (start with <c>--level=_Skirmish8 --player=N --ai=off</c>; it needs no pictures and runs
/// headless too): the player's vehicles drive to the nearest enemy's factory, which reports the enemy and the main base.
/// A save made back out of sight and loaded must not report the base again when they return; one made with both in sight
/// must not report them again either, while an enemy that comes into sight right after loading is. Until the second save
/// everything goes through the player's commands: a save replays those, not what a driver puts into the world.
/// </summary>
public partial class QaDriver
{
    private async Task LoadAlertsScenario()
    {
        if (!await RequireGame())
            return;
        var home = Home();
        var target = _world.Units.Where(u => u.IsAlive && u.IsStructure && _world.AreHostile(u.Owner, _player) && u.Stats.Structure?.Role == StructureRole.Factory)
            .MinBy(u => CellDistance(u.Position.Cell, home.Cell));
        var scouts = _world.Units.Where(u => u.Owner == _player && u.IsAlive && !u.IsStructure && u.Layer == SimWorld.SurfaceLayer).Select(u => u.Id).ToList();
        Check("vehicles and an enemy factory", target != null && scouts.Count > 0, $"{scouts.Count} units, target {target?.TypeId} of player {target?.Owner}");
        if (target == null || scouts.Count == 0)
            return;
        if (HudMessageLog.Current is not { } log || GameSession.Current is not { } session)
        {
            Check("message history and game session", false);
            return;
        }

        var (x, y) = target.Position.Cell;
        _world.Issue(new MoveCommand(_player, scouts, x, y));
        await ForGameTime(() => BothReported(log) && EnemiesInSight().Units > 0 && EnemiesInSight().Factories > 0, 600, 16);
        var (units, factories) = EnemiesInSight();
        Check("enemy and main base reported on the way", BothReported(log) && units > 0 && factories > 0,
            $"{string.Join(" | ", Sightings(log))}; in sight {units} units, {factories} factories");

        // Found, and out of sight when the game is saved.
        _world.Issue(new MoveCommand(_player, scouts, home.Cell.X, home.Cell.Y));
        await ForGameTime(() => EnemiesInSight() is (0, 0), 600, 16);
        (units, factories) = EnemiesInSight();
        Check("the enemy is out of sight for the first save", units == 0 && factories == 0, $"{units} units, {factories} factories");
        var bases = MainBases(log);
        var seen = Seen(session);
        if (await Reload(session, log, "QA load alerts 1") is not { } away)
            return;
        (log, session) = away;
        // All of it, so also how long ago the units were seen: they are reported again after a minute out of sight (and not
        // kept longer, hence the same limit for both).
        var limit = _world.Tick - 60 * SimWorld.TicksPerSecond;
        var known = Seen(session);
        Check("what was seen before the save is known after loading", seen is { Units.Count: > 0, MainBases.Count: > 0 } && known?.ToJson(limit) == seen.ToJson(limit),
            $"{seen?.ToJson(limit)}, now {known?.ToJson(limit)}");
        _world.Issue(new MoveCommand(_player, scouts, x, y));
        await ForGameTime(() => EnemiesInSight().Units > 0 && EnemiesInSight().Factories > 0, 600, 16);
        await ForGameTime(() => false, 1, 1);
        (units, factories) = EnemiesInSight();
        Check("a main base found before the save is not reported again", factories > 0 && MainBases(log) == bases,
            $"in sight {units} units, {factories} factories, {bases} reports of a base saved, now {string.Join(" | ", Sightings(log))}");

        // The player's vehicles stand still for the rest (the level's vehicles are unarmed, and without computer players the
        // enemy's stay near their base).
        _world.Issue(new StopCommand(_player, scouts));
        await ForGameTime(() => false, 2, 1);
        var before = Sightings(log);
        if (await Reload(session, log, "QA load alerts 2") is not { Log: var reloaded })
            return;
        (units, factories) = EnemiesInSight();
        Check("the enemy is still in sight after loading", units > 0 && factories > 0, $"tick {_world.Tick}, {units} units, {factories} factories");

        var from = _world.Tick;
        await ForGameTime(() => false, 1, 1);
        Check("enemies in sight are not reported again after loading", Sightings(reloaded).SequenceEqual(before) && _world.Tick - from >= SimWorld.TicksPerSecond,
            $"{before.Count} reports saved, {_world.Tick - from} ticks later {string.Join(" | ", Sightings(reloaded))}");

        // Nothing is saved any more: the driver may put a new enemy next to a vehicle that has a line for it.
        var intruder = _world.Units.FirstOrDefault(u => u.IsAlive && u.Owner == target.Owner && !u.IsStructure);
        var spotter = scouts.Select(_world.Find).FirstOrDefault(u => u is { IsAlive: true } && VoiceCatalog.Default.VoiceOf(u.TypeId)?.Enemy is { } pack &&
                                                                                VoicePresenter.Instance?.HasWaves(pack) == true);
        Unit? newcomer = null;
        if (intruder != null && spotter != null)
        {
            var (cx, cy) = FreeCellNear(spotter.Position.Cell, 2);
            newcomer = _world.SpawnUnit(intruder.TypeId, intruder.Owner, FixVec2.CellCenter(cx, cy), 0, RulesAdapter.ForBlueprint(intruder.TypeId));
        }

        await ForGameTime(() => Sightings(reloaded).Count > before.Count, 2, 1);
        var expected = before.Prepend(UiText.F("Feind gesichtet: {0}", intruder == null ? "" : HudCatalog.DisplayName(intruder.TypeId))).ToList();
        Check("an enemy that comes into sight a second after loading is reported", newcomer != null && Sightings(reloaded).SequenceEqual(expected) &&
                reloaded.History.NewestFirst.FirstOrDefault(e => e.Kind == HistoryKind.Alert)?.At is { } at && EnemyNearest(at) == newcomer,
            $"{intruder?.TypeId} next to {spotter?.TypeId}, {_world.Tick - from} ticks after loading: {string.Join(" | ", Sightings(reloaded))}");

        // Longer than the five seconds in which a new game reports nothing: the main base's report must not just come later.
        // (Another unit's could not: the report above starts the pause between two of them.)
        await ForGameTime(() => false, 6, 1);
        Check("and nothing else after it", Sightings(reloaded).SequenceEqual(expected) && _world.Tick - from >= 7 * SimWorld.TicksPerSecond,
            $"{_world.Tick - from} ticks after loading: {string.Join(" | ", Sightings(reloaded))}");
    }

    /// <summary>Saves the game and loads it again: the new scene's message history and session (null: it did not load).</summary>
    private async Task<(HudMessageLog Log, GameSession Session)?> Reload(GameSession session, HudMessageLog log, string name)
    {
        var saved = _world;
        var save = SaveGame.FromJson(session.Snapshot(name).ToJson());
        if (!GameSession.Load(GetTree(), save, watch: false, out var problem))
        {
            Check($"save loads ({name})", false, problem ?? "");
            return null;
        }

        var loaded = await Until(() => HudMessageLog.Current is { } next && next != log && GetTree().CurrentScene is Main && !GameSession.FastForwarding &&
                                       GameSession.LastLoad?.Name == name, 3600);
        var ready = loaded && await WaitForGame(600) && _world != saved;
        Check($"save loads ({name})", ready && GameSession.LastLoad is { Desync: null }, GameSession.LastLoad?.Desync?.ToString() ?? "");
        return ready && HudMessageLog.Current is { } newLog && GameSession.Current is { } newSession ? (newLog, newSession) : null;
    }

    /// <summary>What a save made now would keep of what the player has seen.</summary>
    private static SightingMemory? Seen(GameSession session)
    {
        var memory = new SightingMemory();
        return memory.Restore(session.Snapshot("").Seen) ? memory : null;
    }

    /// <summary>The enemy units and factories the player sees now.</summary>
    private (int Units, int Factories) EnemiesInSight()
    {
        var seen = _world.Units.Where(u => u.IsAlive && _world.AreHostile(u.Owner, _player) && _world.IsVisibleTo(_player, u)).ToList();
        return (seen.Count(u => !u.IsStructure), seen.Count(u => u.Stats.Structure?.Role == StructureRole.Factory));
    }

    /// <summary>The enemy vehicle nearest to a place of the message history.</summary>
    private Unit? EnemyNearest(Godot.Vector3 at) =>
        _world.Units.Where(u => u.IsAlive && !u.IsStructure && _world.AreHostile(u.Owner, _player))
            .MinBy(u => _view.ToWorld(u.Position, u.Layer, 0f).DistanceSquaredTo(at));

    /// <summary>The history's reports of an enemy unit or main base in sight, newest first.</summary>
    private static List<string> Sightings(HudMessageLog log)
    {
        var unit = UiText.F("Feind gesichtet: {0}", "");
        var mainBase = UiText.L("Feindliche Hauptbasis entdeckt");
        return log.History.NewestFirst.Where(e => e.Kind == HistoryKind.Alert && (e.Line.StartsWith(unit, StringComparison.Ordinal) || e.Line == mainBase))
            .Select(e => e.Line).ToList();
    }

    /// <summary>Whether the history has a report of an enemy unit and one of a main base.</summary>
    private static bool BothReported(HudMessageLog log) => MainBases(log) is > 0 and var bases && Sightings(log).Count > bases;

    private static int MainBases(HudMessageLog log) => Sightings(log).Count(l => l == UiText.L("Feindliche Hauptbasis entdeckt"));

    private static int CellDistance((int X, int Y) a, (int X, int Y) b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
}
