using Earth2150.Audio;
using Earth2150.Core;
using Earth2150.Persistence;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "loadalerts" (start with <c>--level=_Skirmish8 --player=N --ai=off</c>; it needs no pictures and runs
/// headless too): the player's vehicles drive to the nearest enemy's factory, which reports the enemy and the main base;
/// a save made with both in sight and loaded again must not report them a second time (they are part of the loaded
/// state, as what is in sight at a game's start), while an enemy that comes into sight later is still reported. Until
/// the save everything goes through the player's commands: a save replays those, not what a driver puts into the world.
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
        if (target == null || scouts.Count == 0 || HudMessageLog.Current is not { } log || GameSession.Current is not { } session)
            return;

        var (x, y) = target.Position.Cell;
        _world.Issue(new MoveCommand(_player, scouts, x, y));
        await FastForward(() => Sightings(log).Count >= 2 && EnemiesInSight().Units > 0 && EnemiesInSight().Factories > 0, 600);
        var (units, factories) = EnemiesInSight();
        Check("enemy and main base reported on the way", Sightings(log).Count >= 2 && units > 0 && factories > 0,
            $"{string.Join(" | ", Sightings(log))}; in sight {units} units, {factories} factories");

        // Standing still, they see the same enemies before and after loading.
        _world.Issue(new StopCommand(_player, scouts));
        await PlayTicks(() => false, 2 * SimWorld.TicksPerSecond);
        var before = Sightings(log);
        var save = SaveGame.FromJson(session.Snapshot("QA load alerts").ToJson());
        if (!GameSession.Load(GetTree(), save, watch: false, out var problem))
        {
            Check("save loads", false, problem ?? "");
            return;
        }

        var loaded = await Until(() => HudMessageLog.Current is { } next && next != log && GetTree().CurrentScene is Main && !GameSession.FastForwarding &&
                                       GameSession.LastLoad?.Name == "QA load alerts", 3600);
        Check("save loads", loaded && GameSession.LastLoad is { Desync: null } && await WaitForGame(600), GameSession.LastLoad?.Desync?.ToString() ?? "");
        if (!loaded || HudMessageLog.Current is not { } reloaded)
            return;
        (units, factories) = EnemiesInSight();
        Check("the enemy is still in sight after loading", units > 0 && factories > 0, $"tick {_world.Tick}, {units} units, {factories} factories");

        // Longer than the voices' warm-up (5 s): the reports must not just come later.
        var from = _world.Tick;
        await PlayTicks(() => false, 7 * SimWorld.TicksPerSecond);
        var after = Sightings(reloaded);
        Check("enemies in sight are not reported again after loading", after.SequenceEqual(before) && _world.Tick - from >= 7 * SimWorld.TicksPerSecond,
            $"{before.Count} reports saved, {_world.Tick - from} ticks later {string.Join(" | ", after)}");

        // Nothing is saved any more: the driver may put a new enemy next to a vehicle that has a line for it.
        var intruder = _world.Units.FirstOrDefault(u => u.IsAlive && u.Owner == target.Owner && !u.IsStructure);
        var spotter = scouts.Select(_world.Find).FirstOrDefault(u => u is { IsAlive: true } && VoiceCatalog.Default.VoiceOf(u.TypeId)?.Enemy != null);
        if (intruder != null && spotter != null)
        {
            var (cx, cy) = FreeCellNear(spotter.Position.Cell, 2);
            _world.SpawnUnit(intruder.TypeId, intruder.Owner, FixVec2.CellCenter(cx, cy), 0, RulesAdapter.ForBlueprint(intruder.TypeId));
        }

        await PlayTicks(() => Sightings(reloaded).Count > after.Count, 5 * SimWorld.TicksPerSecond);
        Check("an enemy that comes into sight later is reported", Sightings(reloaded).Count == after.Count + 1,
            $"{intruder?.TypeId} next to {spotter?.TypeId}: {string.Join(" | ", Sightings(reloaded))}");
    }

    /// <summary>
    /// Plays at the normal speed until <paramref name="done"/> or for <paramref name="ticks"/>, up to a minute of real time. Headless,
    /// frames are not held to a rate, so <see cref="FastForward"/>'s cap on frames would end these waits after fewer ticks.
    /// </summary>
    private async Task PlayTicks(Func<bool> done, int ticks)
    {
        var end = _world.Tick + ticks;
        var limit = Time.GetTicksMsec() + 60_000;
        while (!done() && _world.Tick < end && Time.GetTicksMsec() < limit)
            await Frames(1);
    }

    /// <summary>The enemy units and factories the player sees now.</summary>
    private (int Units, int Factories) EnemiesInSight()
    {
        var seen = _world.Units.Where(u => u.IsAlive && _world.AreHostile(u.Owner, _player) && _world.IsVisibleTo(_player, u)).ToList();
        return (seen.Count(u => !u.IsStructure), seen.Count(u => u.Stats.Structure?.Role == StructureRole.Factory));
    }

    /// <summary>The history's reports of an enemy unit or main base in sight, newest first.</summary>
    private static List<string> Sightings(HudMessageLog log)
    {
        var unit = UiText.F("Feind gesichtet: {0}", "");
        var mainBase = UiText.L("Feindliche Hauptbasis entdeckt");
        return log.History.NewestFirst.Where(e => e.Kind == HistoryKind.Alert && (e.Line.StartsWith(unit, StringComparison.Ordinal) || e.Line == mainBase))
            .Select(e => e.Line).ToList();
    }

    private static int CellDistance((int X, int Y) a, (int X, int Y) b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
}
