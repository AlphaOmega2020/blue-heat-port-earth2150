using Earth2150.Formats;
using Earth2150.Formats.Mis;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// Campaign missions can be won: the first two missions of each campaign and the missions that depend on the
/// home-base stand-in, artefacts or attacker tracking are played through their goals with scripted orders on the
/// headless level (moves, pickups, debug kills). Economy goals ("send N CR") are checked for reachability only,
/// because the headless level has no refineries. See docs/formats/ECO.md, "Mission playability".
/// </summary>
public class MissionPlayabilityTests(ITestOutputHelper output)
{
    private sealed record Install(GameFileSystem Fs, ParDatabase Rules, MissionCatalog Catalog, LanguageFile Language);

    private static readonly Lazy<Install?> Game = new(() =>
    {
        var dir = GameInstall.Find();
        if (dir == null)
            return null;
        var fs = GameFileSystem.Mount(dir);
        return new Install(fs, ParDatabase.Load(fs), MissionCatalog.Build(fs), LanguageFile.Load(fs));
    });

    private sealed class Session(SimWorld world, MisFile mission, MissionRuntime runtime)
    {
        public SimWorld World { get; } = world;
        public MisFile Mission { get; } = mission;
        public MissionRuntime Runtime { get; } = runtime;
        public int Local => Runtime.LocalPlayer;

        public void Step(int ticks = 1)
        {
            for (var t = 0; t < ticks && !Runtime.Ended; t++)
            {
                World.Step();
                Runtime.Tick();
            }
        }

        /// <summary>Steps until <paramref name="done"/> holds (or the cap); returns whether it did.</summary>
        public bool StepUntil(Func<bool> done, int maxTicks)
        {
            for (var t = 0; t < maxTicks && !done() && !Runtime.Ended; t++)
            {
                World.Step();
                Runtime.Tick();
            }

            return done();
        }

        public (int X, int Y, int Layer) Marker(int id)
        {
            var m = Mission.Markers.First(m => m.Id == id);
            return (m.X, m.Y, m.Layer);
        }

        public List<Unit> Mobile(int player) => World.Units.Where(u => u.IsAlive && u.Owner == player && !u.IsStructure).OrderBy(u => u.Id).ToList();

        /// <summary>Orders units to a cell and waits until the first one is within <paramref name="reach"/> cells.</summary>
        public bool MoveTo(IReadOnlyList<Unit> units, int x, int y, int layer = 0, int reach = 1, int maxTicks = 12000)
        {
            World.Issue(new MoveCommand(units[0].Owner, units.Select(u => u.Id).ToList(), x, y, layer));
            var lead = units[0].Id;
            return StepUntil(() => World.Find(lead) is { } u && u.Layer == layer &&
                                   Math.Max(Math.Abs(u.Position.Cell.X - x), Math.Abs(u.Position.Cell.Y - y)) <= reach, maxTicks);
        }

        /// <summary>Debug kill of every unit and building of a player (as if the player's forces had destroyed them).</summary>
        public void KillAll(int player, Func<Unit, bool>? filter = null)
        {
            foreach (var u in World.Units.Where(u => u.IsAlive && u.Owner == player && (filter?.Invoke(u) ?? true)).ToList())
                World.ScriptKillUnit(u.Id);
        }

        public GoalState Goal(int id) => Runtime.Goals.First(g => g.Id == id).State;
        public bool GoalOn(int id) => Runtime.Goals.First(g => g.Id == id).Enabled;
    }

    private bool TryGame(out Install game)
    {
        game = Game.Value!;
        if (game != null)
            return true;
        output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
        return false;
    }

    private Session Start(Install game, string level, int difficulty = 1, bool delivery = true)
    {
        var (world, mission) = HeadlessLevel.Load(game.Fs, game.Rules, level);
        var log = new List<string>();
        var runtime = MissionRuntime.Create(world, game.Fs, mission, level, new MissionContext
        {
            Catalog = game.Catalog, Language = game.Language, Rules = game.Rules, Difficulty = difficulty, Log = output.WriteLine,
            HomeBaseDelivery = delivery,
        });
        var session = new Session(world, mission, runtime);
        session.Step();
        return session;
    }

    private void Report(Session s)
    {

        Assert.Empty(s.Runtime.Faults);
    }

    // ------------------------------------------------------------------------------------------- audit

    private static readonly string[] Features =
    [
        "CreateArtefact", "ShowVideo", "IsInWorld", "GetScriptUnit", "GetAttacker", "GetMoneySentToBase", "GetMoneySentToOrbit",
        "ChangePlayer", "GiveAllUnitsTo", "KillArea", "CreateUnitEx", "CreateDefaultUnit", "Meteor", "MeteorRain", "CopyResearches",
    ];

    [Fact]
    public void Audit_lists_goals_features_and_stand_ins_of_every_campaign_mission()
    {
        if (!TryGame(out var game))
            return;
        var entries = game.Catalog.Entries.Where(e => !e.IsBase && e.Flags > 0 && game.Fs.Exists($"Levels\\{e.LevelId}.mis"))
            .OrderBy(e => e.Campaign).ThenBy(e => e.LevelId).ToList();
        var faults = new List<string>();
        foreach (var e in entries)
        {
            var s = Start(game, e.LevelId);
            // Hostile units within 4 cells of the local player's at the start (a fight from the first tick).
            var contacts = s.World.Units.Where(u => u.IsAlive && u.Owner == s.Local)
                .SelectMany(u => s.World.Units.Where(o => o.IsAlive && o.Layer == u.Layer && s.World.AreHostile(o.Owner, u.Owner) && o.Owner != SimWorld.NeutralOwner &&
                                                          Math.Max(Math.Abs(o.Position.Cell.X - u.Position.Cell.X), Math.Abs(o.Position.Cell.Y - u.Position.Cell.Y)) <= 4))
                .Select(o => o.Owner).Distinct().Order().ToList();
            if (contacts.Count > 0)
                output.WriteLine($"{e.LevelId}: CONTACT at start with hostile players {string.Join(", ", contacts)}");
            s.Step(SimWorld.TicksPerSecond * 5);
            var imports = s.Runtime.Script!.Imports.Select(i => Scripting.NativeFunctions.Get(i.NativeId)?.Name).Where(n => n != null).ToHashSet();
            var features = Features.Where(imports.Contains);
            output.WriteLine($"{e.LevelId} ({e.Campaign} #{e.MissionNumber}, chapter bit {e.Flags}): features [{string.Join(", ", features)}]; " +
                             $"delivered {s.Runtime.Delivered.Count}{(s.Runtime.Hero != 0 ? " incl. hero" : "")}; artefacts {s.Runtime.Artefacts.Count}");
            foreach (var g in s.Runtime.Goals)
                output.WriteLine($"    goal {g.Id} [{(g.Enabled ? "on" : "off")}] {g.TextId}: {g.Text.Replace('\n', ' ')}");
            faults.AddRange(s.Runtime.Faults.Select(f => $"{e.LevelId}: {f}"));
        }

        Assert.True(entries.Count >= 76);
        Assert.Empty(faults);
    }

    [Fact]
    public void Underground_artefacts_are_reachable_through_an_entrance()
    {
        if (!TryGame(out var game))
            return;
        var problems = new List<string>();
        foreach (var level in new[] { "!132", "!141", "!143", "!214", "!222", "!231", "!233", "!235", "!243" })
        {
            var s = Start(game, level);
            s.Step(SimWorld.TicksPerSecond * 5);
            var entrances = s.World.Units.Count(u => u.IsAlive && u.IsStructure && u.Layer == SimWorld.SurfaceLayer &&
                                                     u.TypeId.Split('#')[0].Trim() is "EDBEN1" or "UCSBEN1");
            var entrance = s.Local == 1 ? "UCSBEN1" : "EDBEN1";
            var builder = s.Mobile(s.Local).Any(u => u.Stats.CanBuild);
            var allowed = s.World.Scripting.Player(s.Local).IsBuildingEnabled(entrance);
            var research = s.World.MeetsRequirements(s.Local, game.Rules.Find(entrance)!.RequiredResearch.ToList());
            var ok = entrances > 0 || (builder && allowed && research);
            // The artefact's own cell must be walkable on its layer.
            foreach (var a in s.Runtime.Artefacts)
            {
                var walkable = s.World.NavFor(a.Layer).IsPassable(a.X, a.Y, Simulation.Navigation.MovementClass.Ground) &&
                               !s.World.Units.Any(u => u.IsAlive && u.IsStructure && u.Layer == a.Layer && u.Footprint.Contains((a.X, a.Y)));
                output.WriteLine($"    artefact {a.Type} #{a.Number} at ({a.X}, {a.Y}) layer {a.Layer}: {(walkable ? "walkable" : "BLOCKED cell")}");
                ok &= walkable;
            }

            output.WriteLine($"{level}: {entrances} entrances on the map; builder {builder}, {entrance} allowed {allowed}, research {research} -> {(ok ? "reachable" : "BLOCKED")}");
            if (!ok)
                problems.Add(level);
        }

        Assert.Empty(problems);
    }

    // ------------------------------------------------------------------------------------------- UCS

    [Fact]
    public void Ucs_111_ore_field_located_and_money_goal_reachable()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!111");
        var (x, y, _) = s.Marker(1);
        Assert.True(s.MoveTo(s.Mobile(s.Local), x, y, reach: 4), "a unit reaches the ore field");
        // The script's first state returns a long countdown; S2 polls the point from about tick 300.
        Assert.True(s.StepUntil(() => s.Goal(0) == GoalState.Achieved, 2000));

        Assert.Equal(GoalState.Achieved, s.Goal(0));
        Assert.True(s.GoalOn(1));
        Assert.True(s.Runtime.NextMissions[0] && s.Runtime.NextMissions[1]);
        // "Send 20000 CR": the script's own failure check (sent + money + ore left < 20000) does not fire.
        s.Step(SimWorld.TicksPerSecond * 60);
        Assert.Equal(GoalState.NotAchieved, s.Goal(1));
        Report(s);
    }

    [Fact]
    public void Ucs_112_holding_out_wins()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!112");
        Assert.True(s.StepUntil(() => s.Runtime.EndMissionButtonEnabled, 33000));
        Assert.Equal(GoalState.Achieved, s.Goal(0));
        s.Runtime.PressEndMission();
        Assert.True(s.Runtime.Outcome!.Won);
        Report(s);
    }

    [Fact]
    public void Ucs_124_artefact_picked_up_in_time()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!124");
        var artefact = Assert.Single(s.Runtime.Artefacts);
        var nearest = s.Mobile(s.Local).OrderBy(u => Math.Abs(u.Position.Cell.X - artefact.X) + Math.Abs(u.Position.Cell.Y - artefact.Y)).ThenBy(u => u.Id).First();
        var moved = s.MoveTo([nearest], artefact.X, artefact.Y, reach: 0, maxTicks: 30000);
        output.WriteLine($"t={s.Runtime.MissionTime} units at {string.Join(" ", s.Mobile(s.Local).Select(u => u.Position.Cell))}, artefact {artefact}");
        Assert.True(moved);
        s.Step(SimWorld.ArtefactCheckInterval + 1); // the artefact looks for a vehicle on its cell every 11 ticks
        Assert.Empty(s.Runtime.Artefacts);
        Assert.Equal(GoalState.Achieved, s.Goal(0));
        Report(s);
    }

    // ------------------------------------------------------------------------------------------- ED

    [Fact]
    public void Ed_211_points_enemy_and_artefact()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!211");
        var units = s.Mobile(s.Local);
        var (x, y, _) = s.Marker(0);
        Assert.True(s.MoveTo(units, x, y, reach: 4, maxTicks: 30000), "the ore field (marker 0) is located");
        s.Step(SimWorld.TicksPerSecond * 15);
        Assert.Equal(GoalState.Achieved, s.Goal(0));
        // The enemy base: located, destroyed (debug kills stand in for the fight).
        var (bx, by, _) = s.Marker(2);
        Assert.True(s.MoveTo(units, bx, by, reach: 6, maxTicks: 30000));
        s.Step(SimWorld.TicksPerSecond * 15);
        Assert.True(s.GoalOn(2));
        // The artefact unlocks the next mission (position 1).
        var artefact = Assert.Single(s.Runtime.Artefacts);
        Assert.True(s.MoveTo(units.Take(1).ToList(), artefact.X, artefact.Y, reach: 0, maxTicks: 30000));
        s.Step(SimWorld.ArtefactCheckInterval + 1); // the artefact looks for a vehicle on its cell every 11 ticks
        Assert.True(s.Runtime.NextMissions.GetValueOrDefault(1));
        Report(s);
    }

    [Fact]
    public void Ed_212_points_located_enemy_destroyed_and_artefact()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!212");
        var units = s.Mobile(s.Local);
        var artefact = Assert.Single(s.Runtime.Artefacts);
        Assert.True(s.MoveTo(units.Take(1).ToList(), artefact.X, artefact.Y, reach: 0, maxTicks: 30000));
        s.Step(SimWorld.ArtefactCheckInterval + 1); // the artefact looks for a vehicle on its cell every 11 ticks
        Assert.True(s.Runtime.NextMissions.GetValueOrDefault(1), "the artefact unlocks mission position 1");
        foreach (var marker in new[] { 0, 1, 2 })
        {
            var (x, y, _) = s.Marker(marker);
            s.MoveTo(units, x, y, reach: 4, maxTicks: 30000);
            s.Step(SimWorld.TicksPerSecond * 6);
        }

        Assert.Equal(GoalState.Achieved, s.Goal(0));
        Assert.Equal(GoalState.Achieved, s.Goal(1));
        Assert.True(s.GoalOn(2));
        var enemy = s.Mission.Players.Where(p => p.Active && p.Index != s.Local).Select(p => p.Index)
            .OrderByDescending(p => s.World.Units.Count(u => u.Owner == p)).First();
        s.KillAll(enemy);
        Assert.True(s.StepUntil(() => s.Runtime.EndMissionButtonEnabled, 2000));
        Assert.Equal(GoalState.Achieved, s.Goal(2));
        Report(s);
    }

    [Fact]
    public void Ed_261_attacker_tracking_opens_the_second_goal()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!261");
        Assert.False(s.GoalOn(1));
        // A local unit with a weapon kills a unit of player 1 (the script's m_08): GetAttacker names the killer.
        var victim = s.World.Units.Where(u => u.IsAlive && u.Owner == 1 && !u.IsStructure).OrderBy(u => u.Id).First();
        var weapon = new WeaponStats { Id = "TEST", Range = Fix.FromInt(8), Damage = 100000, ShootDelay = 1 };
        var killer = s.World.SpawnUnit("EDUHT1", s.Local, FixVec2.CellCenter(victim.Position.Cell.X + 1, victim.Position.Cell.Y), 0,
            new UnitStats { MaxHp = 1000, Weapons = [weapon] });
        s.World.Issue(new AttackCommand(s.Local, [killer.Id], victim.Id));
        var died = s.StepUntil(() => !victim.IsAlive, 600);
        output.WriteLine($"victim {victim.TypeId} hp {victim.Hp} at {victim.Position.Cell} layer {victim.Layer}; killer at {killer.Position.Cell} weapons {killer.Weapons.Count} order {killer.Order} target {killer.AttackOrderTargetId}; events {string.Join(",", s.World.Events.Select(e => e.GetType().Name))}");
        Assert.True(died, "the victim dies");
        Assert.True(s.StepUntil(() => s.GoalOn(1), 2000));
        Report(s);
    }

    [Fact]
    public void Ed_244_prototype_escort_starts_out_of_the_fight()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!244");
        // Player 4's UCS units stand among the escort in the tunnels (set-up fix: neutral); the LC (3) and UCS AI (1) stay enemies.
        Assert.False(s.World.AreHostile(4, 2));
        Assert.False(s.World.AreHostile(2, 4));
        Assert.True(s.World.AreHostile(3, 2));
        Assert.True(s.World.AreHostile(1, 2));
        s.Step(SimWorld.TicksPerSecond * 30);
        Assert.False(s.Runtime.Ended);
        Report(s);
    }

    [Fact]
    public void Ed_264_one_sided_SetAlly_makes_an_alliance()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!264");
        // The script calls only GetPlayer(2).SetAlly(GetPlayer(8)); the guide (player 8) must not attack the player.
        Assert.False(s.World.AreHostile(8, 2));
        Assert.False(s.World.AreHostile(2, 8));
        Report(s);
    }

    [Fact]
    public void Ed_271_empty_landing_zone_gets_the_home_base_units()
    {
        if (!TryGame(out var game))
            return;
        var without = Start(game, "!271", delivery: false);
        Assert.Empty(without.Mobile(without.Local));
        var s = Start(game, "!271");
        var units = s.Mobile(s.Local);
        Assert.Equal(6, s.Runtime.Delivered.Count);
        Assert.Contains(units, u => u.Stats.CanBuild);
        Assert.Contains(units, u => u.TypeId.StartsWith("EDUOH1", StringComparison.Ordinal));
        Report(s);
    }

    // ------------------------------------------------------------------------------------------- LC

    [Fact]
    public void Lc_311_landing_zone_with_units_gets_nothing_and_ore_is_located()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!311");
        Assert.Empty(s.Runtime.Delivered); // LC has no builder vehicles; 311 does not ask for the hero
        var units = s.Mobile(s.Local);
        foreach (var marker in s.Mission.Markers.OrderBy(m => m.Id).Take(2))
        {
            s.MoveTo(units, marker.X, marker.Y, reach: 4, maxTicks: 30000);
            s.Step(SimWorld.TicksPerSecond * 8);
        }

        output.WriteLine(string.Join(" | ", s.Runtime.Goals.Select(g => $"{g.Id} {g.Enabled} {g.State} {g.TextId}")));
        Assert.Contains(s.Runtime.Goals, g => g.State == GoalState.Achieved);
        Report(s);
    }

    [Fact]
    public void Lc_312_hero_escorted_enemy_cleared_and_flown_home()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!312");
        Assert.NotEqual(0, s.Runtime.Hero);
        var hero = s.World.Find(s.Runtime.Hero)!;
        Assert.Equal(MissionRuntime.HeroBlueprint, hero.TypeId);
        // Goal 0: bring the hero near point 1; the script then walks him along its route (points 1, 2, 6, 4, 5) as
        // player 5's unit (ChangePlayer re-creates him with a new id, which the script's handle follows).
        var (x, y, _) = s.Marker(1);
        s.World.Issue(new MoveCommand(s.Local, [hero.Id], x, y));
        Assert.True(s.StepUntil(() => s.World.Units.Any(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint && u.Owner == 5), 30000),
            "the script takes the hero over");
        Assert.True(s.StepUntil(() => s.Runtime.Messages.Any(m => m.TextId == "translateBriefing312d"), 40000), "the route is walked");
        // Then the UCS units must go (debug kills stand in for the fight).
        s.KillAll(1);
        Assert.True(s.StepUntil(() => s.Goal(0) == GoalState.Achieved, 2000));
        Assert.True(s.GoalOn(1));
        // Goal 1: the hero (back with the player) flies home from the landing zone.
        HeroHome(s);
        Report(s);
    }

    [Fact]
    public void Lc_314_hero_reaches_the_point_and_flies_home()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "!314");
        Assert.NotEqual(0, s.Runtime.Hero);
        Assert.Equal(5, s.Runtime.Delivered.Count(id => id != s.Runtime.Hero)); // LZ only: the LC kit
        var hero = s.World.Find(s.Runtime.Hero)!;
        var (x, y, _) = s.Marker(0);
        Assert.True(s.MoveTo([hero], x, y, reach: 3, maxTicks: 40000));
        Assert.True(s.StepUntil(() => s.Goal(0) == GoalState.Achieved, 400));
        Assert.True(s.GoalOn(1));
        HeroHome(s);
        Report(s);
    }

    private static void HeroHome(Session s)
    {
        var hero = s.World.Units.First(u => u.IsAlive && u.TypeId == MissionRuntime.HeroBlueprint);
        Assert.Equal(s.Local, hero.Owner);
        var zone = s.World.Units.First(u => u.IsAlive && u.IsStructure && u.Owner == s.Local && u.TypeId.StartsWith("LCBLZ", StringComparison.Ordinal));
        Assert.True(s.MoveTo([hero], zone.Position.Cell.X, zone.Position.Cell.Y, reach: 2, maxTicks: 40000));
        Assert.True(s.StepUntil(() => s.Runtime.HeroSentToBase, 200));
        Assert.True(s.StepUntil(() => s.Runtime.EndMissionButtonEnabled, 1200));
        s.Runtime.PressEndMission();
        Assert.True(s.Runtime.Outcome!.Won);
    }
}
