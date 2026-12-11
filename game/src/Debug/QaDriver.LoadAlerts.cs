using Earth2150.Audio;
using Earth2150.Campaigns;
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
/// headless too): the player's vehicles drive to the nearest enemy's factory, which reports the enemy and the main base.
/// A save made back out of sight and loaded must not report the base again when they return, and an enemy unit only after
/// a minute out of sight; one made with both in sight must not report them again either, while an enemy that comes into
/// sight right after loading is. Until the second save everything goes through the player's commands: a save replays
/// those, not what a driver puts into the world.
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
        var savedTick = _world.Tick;
        var save = session.Snapshot("").ToJson();
        if (Seen(session) is not { Units.Count: > 0, MainBases.Count: > 0 } seen)
        {
            Check("the save has what was seen", false);
            return;
        }

        // Loaded once to return after a minute out of sight, and again to return at once.
        const int minute = 60 * SimWorld.TicksPerSecond;
        if (await LoadSave(save, log, "QA load alerts 1") is not { } late)
            return;
        (log, session) = late;
        // All of it, so also how long ago the units were seen: they are reported again after a minute out of sight (and not
        // kept longer, hence the same limit for both).
        var limit = _world.Tick - minute;
        var known = Seen(session);
        Check("what was seen before the save is known after loading", known?.ToJson(_player, limit) == seen.ToJson(_player, limit), $"{seen.ToJson(_player, limit)}, now {known?.ToJson(_player, limit)}");
        var lastSeen = seen.Units.Values.Max();
        await ForGameTime(() => _world.Tick > lastSeen + minute, 90, 16);
        await Return();
        var again = ReportedAgain(log, seen, savedTick);
        Check("after a minute out of sight an enemy unit is reported again, the main base is not", factories > 0 && again.Any(r => r.Away > minute) && MainBases(log) == bases,
            $"in sight {units} units, {factories} factories; reported (unit, ticks away) {string.Join(", ", again)}; {MainBases(log)} reports of a base, {bases} saved");

        if (await LoadSave(save, log, "QA load alerts 1 again") is not { } early)
            return;
        (log, session) = early;
        await Return();
        again = ReportedAgain(log, seen, savedTick);
        var back = Seen(session)?.Units.Count(u => u.Value > savedTick && seen.Units.TryGetValue(u.Key, out var tick) && _world.Tick - tick <= minute) ?? 0;
        Check("within a minute neither is reported again", factories > 0 && back > 0 && again.All(r => r.Away > minute) && MainBases(log) == bases,
            $"in sight {units} units, {back} of them seen before, {factories} factories; reported (unit, ticks away) {string.Join(", ", again)}; {MainBases(log)} reports of a base, {bases} saved");

        // The player's vehicles stand still for the rest (the level's vehicles are unarmed, and without computer players the
        // enemy's stay near their base).
        _world.Issue(new StopCommand(_player, scouts));
        await ForGameTime(() => false, 2, 1);
        var before = Sightings(log);
        save = session.Snapshot("").ToJson();
        var inSight = _world.Units.Where(u => u.IsAlive && !u.IsStructure && _world.AreHostile(u.Owner, _player) && _world.IsVisibleTo(_player, u)).Select(u => u.Id).ToHashSet();

        // As a save from before it was kept what had been seen. A unit that was out of sight may be reported then; those in
        // sight would be at once (later the units have moved, and a report's place no longer tells which it was).
        if (await LoadSave(save, log, "QA load alerts 2, older", s => s.Seen = null) is not { Log: var older })
            return;
        (_, factories) = EnemiesInSight();
        await ForGameTime(() => false, 1, 1);
        var added = older.History.NewestFirst.Where(IsUnitReport).Take(Sightings(older).Count - MainBases(older) - (before.Count - bases)).Select(EnemyReported).ToList();
        Check("a save that does not say what was seen: those in sight are not reported again", inSight.Count > 0 && factories > 0 && MainBases(older) == bases && !added.Any(u => u == null || inSight.Contains(u.Id)),
            $"in sight {string.Join(", ", inSight)} and {factories} factories, reported {string.Join(", ", added.Select(u => u?.Id))}; {MainBases(older)} reports of a base, {bases} saved");

        if (await LoadSave(save, older, "QA load alerts 2") is not { Log: var reloaded })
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
                reloaded.History.NewestFirst.FirstOrDefault(e => e.Kind == HistoryKind.Alert) is { } newest && EnemyReported(newest) == newcomer,
            $"{intruder?.TypeId} next to {spotter?.TypeId}, {_world.Tick - from} ticks after loading: {string.Join(" | ", Sightings(reloaded))}");

        // Longer than the five seconds in which a new game reports nothing: the main base's report must not just come later.
        // (Another unit's could not: the report above starts the pause between two of them.)
        await ForGameTime(() => false, 6, 1);
        Check("and no other enemy or main base after it", Sightings(reloaded).SequenceEqual(expected) && _world.Tick - from >= 7 * SimWorld.TicksPerSecond,
            $"{_world.Tick - from} ticks after loading: {string.Join(" | ", Sightings(reloaded))}");

        // The vehicles drive to the factory again, until it and an enemy unit are in sight, and a second longer.
        async Task Return()
        {
            _world.Issue(new MoveCommand(_player, scouts, x, y));
            await ForGameTime(() => EnemiesInSight().Units > 0 && EnemiesInSight().Factories > 0, 600, 16);
            await ForGameTime(() => false, 1, 1);
            (units, factories) = EnemiesInSight();
        }
    }

    /// <summary>
    /// The enemy units of <paramref name="seen"/> that were reported after tick <paramref name="since"/>, and how many ticks
    /// after they were last seen.
    /// </summary>
    private List<(int Unit, long Away)> ReportedAgain(HudMessageLog log, SightingMemory seen, int since)
    {
        List<(int, long)> reported = [];
        foreach (var entry in log.History.NewestFirst)
        {
            if (IsUnitReport(entry) && entry.GameTicks > since && EnemyReported(entry) is { } unit && seen.Units.TryGetValue(unit.Id, out var tick))
                reported.Add((unit.Id, entry.GameTicks - tick));
        }

        return reported;
    }

    /// <summary>
    /// QA scenario "loadalerts-campaign" (start as the scenario "campaign", with <c>--menu-autostart=40 --base-autostart=5</c>;
    /// headless too): the first mission next to the home base, with an artefact in sight in each world from the mission's
    /// start, and one in the mission that is in sight for the first three seconds only (put there again by every load,
    /// before its first tick, so the saves replay). The base's is reported when the base is shown, also in a loaded game;
    /// once reported it is not again, unless the save does not say what was seen or replays differently. So it is with the
    /// mission's second one when it comes into sight again. The mission's first is always in sight and never reported.
    /// </summary>
    private async Task LoadAlertsCampaign()
    {
        const int GlimpsedX = 4;
        (int Mission, int Glimpsed, int Base) placed = default;
        GetTree().NodeAdded += Place;
        try
        {
            // By real time: the base runs for five seconds first, any number of frames in a headless run.
            var giveUp = Time.GetTicksMsec() + 120_000;
            var started = false;
            while (!started && Time.GetTicksMsec() < giveUp)
                started = await UntilSkippingVideos(() => GetTree().CurrentScene?.GetNodeOrNull<CampaignWorlds>("CampaignWorlds") is { HasMission: true }, 60);
            started = started && await WaitForGame(600);
            Check("the mission runs next to the home base, with the artefacts", started && placed is { Mission: > 0, Glimpsed: > 0, Base: > 0 }, $"{placed}");
            if (!started)
                return;
            if (HudMessageLog.Current is not { } log || GameSession.Current is not { } session)
            {
                Check("message history and game session", false);
                return;
            }

            // Past the first five seconds, in which nothing is reported. The base has not been shown yet.
            await ForGameTime(() => false, 8, 4);
            Check("nothing reported before the base is shown", Artefacts(log) == 0 && InSight(glimpsed: false), $"{Artefacts(log)} reports");
            if (await LoadSave(session.Snapshot("").ToJson(), log, "QA load alerts, base not shown") is not { } unseen)
                return;
            (log, session) = unseen;
            await CheckReports("a base not shown before the save", log, 0, inMission: null, atBase: 1);
            var save = session.Snapshot("").ToJson();
            Check("the save has the artefacts of both worlds", Has(session.Snapshot("").Seen, placed.Mission) && Has(session.Snapshot("").Seen, placed.Glimpsed) && Has(session.Snapshot("").SeenHomeBase, placed.Base),
                $"{session.Snapshot("").Seen}, home base {session.Snapshot("").SeenHomeBase}");

            if (await LoadSave(save, log, "QA load alerts, both seen") is not { } both)
                return;
            await CheckReports("both worlds seen before the save", both.Log, 1, inMission: 0, atBase: 0);
            if (await LoadSave(save, both.Log, "QA load alerts, older", s => s.Seen = s.SeenHomeBase = null) is not { } older)
                return;
            await CheckReports("a save that does not say what was seen", older.Log, 1, inMission: 1, atBase: 1);
            if (await LoadSave(save, older.Log, "QA load alerts, deviating", s => s.StartHash ^= 1, deviates: true) is not { } deviating)
                return;
            await CheckReports("a save that replays differently", deviating.Log, 1, inMission: 1, atBase: 1);
        }
        finally
        {
            GetTree().NodeAdded -= Place;
        }

        // The session is added when both worlds are set up, before their first tick and before a load replays it.
        void Place(Node node)
        {
            if (node is GameSession && node.GetParent()?.GetNodeOrNull<CampaignWorlds>("CampaignWorlds") is { HasMission: true, MissionWorld: { } mission } worlds)
                placed = (PlaceIn(mission, worlds.LocalPlayer, 0, 60), PlaceIn(mission, worlds.LocalPlayer, GlimpsedX, 3), PlaceIn(worlds.BaseWorld, worlds.LocalPlayer, 0, 60));
        }

        // In a corner the player is shown: in a campaign's first mission they have no unit yet.
        static int PlaceIn(SimWorld world, int player, int x, int seconds)
        {
            world.ScriptShowArea(1 << player, x, 0, 0, ticks: seconds * SimWorld.TicksPerSecond);
            return world.PlaceArtefact("NEASPECIAL1", x, 0).Id;
        }

        bool InSight(bool glimpsed) => GetTree().CurrentScene?.GetNodeOrNull<CampaignWorlds>("CampaignWorlds") is { MissionWorld: { } mission } worlds &&
                                       Visible(mission, placed.Mission, worlds.LocalPlayer) && Visible(worlds.BaseWorld, placed.Base, worlds.LocalPlayer) &&
                                       Visible(mission, placed.Glimpsed, worlds.LocalPlayer) == glimpsed;

        static bool Visible(SimWorld world, int id, int player) => world.FindArtefact(id) is { } a && world.IsCellVisible(player, a.X, a.Y, a.Layer);

        bool Has(string? json, int artefact)
        {
            var memory = new SightingMemory();
            return memory.Restore(json, _player, int.MaxValue) && memory.Artefacts.Contains(artefact);
        }

        // A second with the mission shown, then one with the base shown, and the reports each brings. The mission's second
        // artefact comes into sight again after the first of them, unless a save follows (inMission null): a save replays
        // the player's commands, not what a driver shows.
        async Task CheckReports(string save, HudMessageLog log, int saved, int? inMission, int atBase)
        {
            var worlds = GetTree().CurrentScene.GetNode<CampaignWorlds>("CampaignWorlds");
            await ForGameTime(() => false, 1, 1);
            var atOnce = Artefacts(log) - saved;
            if (inMission != null)
            {
                _world.ScriptShowArea(1 << worlds.LocalPlayer, GlimpsedX, 0, 0, ticks: 60 * SimWorld.TicksPerSecond);
                await ForGameTime(() => false, 1, 1);
            }

            var again = Artefacts(log) - saved - atOnce;
            worlds.SwitchNow(true);
            await ForGameTime(() => false, 1, 1);
            var shown = Artefacts(log) - saved - atOnce - again;
            var inSight = InSight(glimpsed: inMission != null);
            Check($"{save}: reported {inMission ?? 0} in the mission, {atBase} at the base", inSight && worlds.BaseShown && atOnce == 0 && again == (inMission ?? 0) && shown == atBase,
                $"in sight {inSight}; {atOnce} reports at once, {again} when the second came into sight, {shown} at the base");
        }

        static int Artefacts(HudMessageLog log) => log.History.NewestFirst.Count(e => e.Line.StartsWith(UiText.F("Artefakt entdeckt: {0}", ""), StringComparison.Ordinal));
    }

    /// <summary>
    /// Loads a save (as JSON) under a name, after <paramref name="change"/> to it (read from the changed JSON, in which a
    /// field set to null is missing, as in an older save): the new scene's message history and session
    /// (null: it did not load). <paramref name="deviates"/>: it is to be reported as replaying differently.
    /// </summary>
    private async Task<(HudMessageLog Log, GameSession Session)?> LoadSave(string json, HudMessageLog log, string name, Action<SaveGame>? change = null, bool deviates = false)
    {
        var saved = _world;
        var save = SaveGame.FromJson(json);
        save.Name = name;
        if (change != null)
        {
            change(save);
            save = SaveGame.FromJson(save.ToJson());
        }

        if (!GameSession.Load(GetTree(), save, watch: false, out var problem))
        {
            Check($"save loads ({name})", false, problem ?? "");
            return null;
        }

        var loaded = await Until(() => HudMessageLog.Current is { } next && next != log && GetTree().CurrentScene is Main && !GameSession.FastForwarding &&
                                       GameSession.LastLoad?.Name == name, 3600);
        var ready = loaded && await WaitForGame(600) && _world != saved;
        Check($"save loads ({name})", ready && GameSession.LastLoad is { } load && load.Desync != null == deviates, GameSession.LastLoad?.Desync?.ToString() ?? "");
        return ready && HudMessageLog.Current is { } newLog && GameSession.Current is { } newSession ? (newLog, newSession) : null;
    }

    private static bool IsUnitReport(HistoryEntry entry) =>
        entry.Kind == HistoryKind.Alert && entry.Line.StartsWith(UiText.F("Feind gesichtet: {0}", ""), StringComparison.Ordinal);

    /// <summary>What a save made now would keep of what the player has seen.</summary>
    private SightingMemory? Seen(GameSession session)
    {
        var memory = new SightingMemory();
        return memory.Restore(session.Snapshot("").Seen, _player, _world.Tick) ? memory : null;
    }

    /// <summary>The enemy units and factories the player sees now.</summary>
    private (int Units, int Factories) EnemiesInSight()
    {
        var seen = _world.Units.Where(u => u.IsAlive && _world.AreHostile(u.Owner, _player) && _world.IsVisibleTo(_player, u)).ToList();
        return (seen.Count(u => !u.IsStructure), seen.Count(u => u.Stats.Structure?.Role == StructureRole.Factory));
    }

    /// <summary>The enemy vehicle a report of the message history is about: of the type it names, the nearest to its place.</summary>
    private Unit? EnemyReported(HistoryEntry entry) => entry.At is not { } at ? null
        : _world.Units.Where(u => u.IsAlive && !u.IsStructure && _world.AreHostile(u.Owner, _player) &&
                                  entry.Line == UiText.F("Feind gesichtet: {0}", HudCatalog.DisplayName(u.TypeId)))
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
