using Earth2150.Formats;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Earth2150.Mission.Campaigns;
using Earth2150.Simulation;
using Earth2150.Simulation.Replay;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The two-world campaign (docs/ROADMAP.md, "Two-world campaign") headless with the original scripts: the home base
/// world runs its base script next to a mission on the same ticks, deterministically; the base goes on in the next
/// mission from a snapshot; units (the LC hero) fly between the worlds and the scripts follow them (IsInWorld); a
/// recorded game with commands to both worlds replays to the same state.
/// </summary>
public class CampaignWorldTests(ITestOutputHelper output)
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

    private bool TryGame(out Install game)
    {
        game = Game.Value!;
        if (game != null)
            return true;
        output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
        return false;
    }

    /// <summary>A campaign mission as the game starts it: mission world and script, home base world and link.</summary>
    private sealed record Game2(SimWorld Mission, MissionRuntime MissionRuntime, SimWorld Base, CampaignWorldLink Link, CampaignRuntime Campaign)
    {
        public void Step()
        {
            Mission.Step();
            MissionRuntime.Tick();
            Link.ShareClockNow();
            Base.Step();
            Link.BaseRuntime.Tick();
            Link.Tick();
        }
    }

    private Game2 Start(Install game, CampaignRuntime campaign, int missionNumber, int flightDistance = 10, TransportMode mode = TransportMode.Auto)
    {
        var launch = campaign.StartMission(missionNumber);
        var level = launch.Mission.Level;
        var (world, mis) = HeadlessLevel.Load(game.Fs, game.Rules, level);
        var rt = MissionRuntime.Create(world, game.Fs, mis, level, new MissionContext
        {
            Catalog = game.Catalog, Language = game.Language, Rules = game.Rules, CarryOver = launch.CarryOver, Campaign = campaign.State.Campaign,
            LocalPlayer = campaign.State.LocalPlayer, HomeBaseDelivery = false,
        });
        var home = campaign.State.HomeBase!;
        var (baseWorld, baseMis) = HeadlessLevel.Load(game.Fs, game.Rules, home.Level);
        var link = CampaignWorldLink.Create(new CampaignWorldSetup
        {
            Mission = world, MissionRuntime = rt, Base = baseWorld, BaseMission = baseMis, BaseLevel = home.Level,
            BaseWorldNumber = campaign.State.ActiveWorld, Files = game.Fs, Catalog = game.Catalog, Rules = game.Rules, Language = game.Language,
            Campaign = campaign.State.Campaign, LocalPlayer = campaign.State.LocalPlayer, CarryOver = launch.CarryOver,
            State = campaign.State.BaseWorld, FlightDistance = flightDistance, Log = output.WriteLine, TransportMode = mode,
        });
        return new Game2(world, rt, baseWorld, link, campaign);
    }

    /// <summary>Steps until <paramref name="done"/> (at most <paramref name="ticks"/>); whether it happened.</summary>
    private static bool StepUntil(Game2 g, int ticks, Func<bool> done, CommandRecorder? record = null)
    {
        for (var t = 0; t < ticks; t++)
        {
            if (done())
                return true;
            record?.BeginTick(g.Mission);
            g.Step();
        }

        return done();
    }

    [Fact]
    public void The_campaigns_clock_is_set_by_Create_and_a_mission_scripts_first_SetTime_survives_the_first_link_tick()
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine);
        Assert.Equal(100, campaign.State.StartTime);
        var g = Start(game, campaign, 0);

        // A fresh base started at 12:00, then the campaign script's SetTime(100) set its time of day to 09:22 (the original: of
        // the next day); the mission world took the base's clock.
        Assert.Equal(100, g.Base.ClockStep);
        Assert.Equal(g.Base.ClockStep, g.Mission.ClockStep);
        Assert.True(g.Base.ClockSets >= 1);

        // The sets Create already made are shared: a mission script's SetTime on the first tick (its Initialize runs lazily in
        // the runtime's first Tick) moves the base's clock, instead of the base's StartClock overwriting the mission's.
        g.Mission.Step();
        g.Mission.ScriptSetTime(10);
        g.Base.Step();
        g.Link.Tick();
        Assert.Equal(10, g.Mission.ClockStep);
        Assert.Equal(10, g.Base.ClockStep);
    }

    [Fact]
    public void A_mission_scripts_SetTime_reaches_the_base_before_the_base_steps_its_tick()
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine);
        var g = Start(game, campaign, 0);
        g.Step();

        // The mission world's step with its script's SetTime; the game shares the clock before the base world's step
        // (CampaignWorlds.OnMissionStepped), so the base does not step one more tick on the old clock.
        g.Mission.Step();
        g.Mission.ScriptSetTime(200);
        Assert.NotEqual(g.Mission.ClockStep, g.Base.ClockStep);
        g.Link.ShareClockNow();
        Assert.Equal(200, g.Mission.ClockStep);
        // The base still has this tick's step to run: one tick behind the mission's clock, the last tick before step 200
        // (SetTime puts the clock on a step's first tick).
        Assert.Equal(g.Mission.ClockTick - 1, g.Base.ClockTick);
        Assert.Equal(199, g.Base.ClockStep);

        // After its step both worlds read the same clock; the link's tick shares again and changes nothing: no set since.
        g.Base.Step();
        g.Link.Tick();
        Assert.Equal(g.Mission.ClockTick, g.Base.ClockTick);
        Assert.Equal(200, g.Base.ClockStep);
        Assert.Equal(g.Mission.ClockStep, g.Base.ClockStep);

        for (var i = 0; i < 5; i++)
            g.Step();
        Assert.Equal(g.Mission.ClockTick, g.Base.ClockTick);
        Assert.Equal(g.Mission.ClockStep, g.Base.ClockStep);
    }

    [Fact]
    public void Lc_hero_flies_with_the_original_transporter_and_the_scripts_follow_him()
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignLC", log: output.WriteLine);
        var number = campaign.State.Missions.First(m => m.Level.Equals("!312", StringComparison.OrdinalIgnoreCase)).Number;
        var g = Start(game, campaign, number, flightDistance: 10, mode: TransportMode.Original);
        Assert.NotNull(g.Link.Routes);
        // The one transporter (the landing zone's LCUTA1) waits over the base's landing zone, open; none in the mission.
        var craft = g.Base.TransporterOf(3)!;
        Assert.Equal(TransporterPhase.Docked, craft.Phase);
        Assert.Equal("LCUTA1", g.Base.Find(craft.UnitId)!.TypeId);
        Assert.Null(g.Mission.TransporterOf(3));
        var hero = g.Base.Scripting.Player(3).GetScriptUnit(0);
        var handle = g.Mission.Scripting.Player(3).GetScriptUnit(0);
        Assert.Equal("LCUHERO # LCWHERO", g.Base.Find(hero)!.TypeId);
        g.Step();

        // He boards; between the worlds now for both scripts (alive, in no world).
        g.Base.Issue(new TravelCommand(3, [hero], 0));
        Assert.True(StepUntil(g, 3000, () => craft.Cargo.Count == 1), "the hero boarded");
        Assert.Null(g.Base.Find(hero));
        Assert.True(g.Link.Locate(0, handle)!.InFlight);

        // "Zur Mission": it flies, comes down over the mission's landing zone; "Entladen" sets him down there.
        g.Base.Issue(new TransporterMoveCommand(3, craft.UnitId, 0));
        Assert.True(StepUntil(g, SimWorld.TransporterLeaveTicks + g.Link.FlightTicks + SimWorld.TransporterArriveTicks + 20,
            () => g.Mission.TransporterOf(3) is { Phase: TransporterPhase.Docked }), "the transporter landed in the mission");
        var there = g.Mission.TransporterOf(3)!;
        Assert.Single(there.Cargo);
        g.Mission.Issue(new TransporterUnloadCommand(3, there.UnitId));
        Assert.True(StepUntil(g, 200, () => g.Link.Locate(0, handle) is { World: 0 }), "the hero came down in the mission");
        var unit = g.Link.Locate(0, handle)!.Unit!;
        Assert.Equal(unit, g.MissionRuntime.ResolveUnit(handle));
        Assert.Equal(0, g.Link.Locate(3, hero)!.World); // the base script still finds him alive
        StepUntil(g, 700, () => false);
        Assert.DoesNotContain(6, g.Link.BaseCodes);

        // Back: he boards in the mission, "Zur Basis", "Entladen" at the base.
        g.Mission.Issue(new TravelCommand(3, [unit.Id], 3));
        Assert.True(StepUntil(g, 3000, () => there.Cargo.Count == 1), "the hero boarded in the mission");
        g.Mission.Issue(new TransporterMoveCommand(3, there.UnitId, 3));
        Assert.True(StepUntil(g, SimWorld.TransporterLeaveTicks + g.Link.FlightTicks + SimWorld.TransporterArriveTicks + 20,
            () => g.Base.TransporterOf(3) is { Phase: TransporterPhase.Docked }), "the transporter is back at the base");
        g.Base.Issue(new TransporterUnloadCommand(3, g.Base.TransporterOf(3)!.UnitId));
        Assert.True(StepUntil(g, 200, () => g.Link.Locate(0, handle) is { World: 3 }), "the hero is back in the base");
        Assert.True(g.Link.UnitsTransported >= 2);
        StepUntil(g, 700, () => false);
        Assert.DoesNotContain(6, g.Link.BaseCodes);
    }

    [Fact]
    public void The_original_transporter_goes_on_with_the_base_and_replays_the_same()
    {
        if (!TryGame(out var game))
            return;
        var json = CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine).State.ToJson();
        const int player = 2;

        // ED 211 with its base in the original model; the mission gets a landing zone next to an ED unit (as if built).
        Game2 New()
        {
            var g = Start(game, CampaignRuntime.Load(game.Fs, CampaignState.FromJson(json)), 0, flightDistance: 10, mode: TransportMode.Original);
            var unit = g.Mission.Units.Where(u => u.Owner == player && !u.IsStructure).OrderBy(u => u.Id).First();
            g.Mission.SpawnStructure("EDBLZ", player, unit.Position.Cell, 0, g.Mission.StatsResolver!("EDBLZ"), []);
            g.Base.SetMoney(player, 20000);
            return g;
        }

        var live = New();
        var recorder = new CommandRecorder();
        recorder.Attach(live.Mission);
        recorder.AttachLinked(live.Base, 1, live.Mission);
        StepUntil(live, 5, () => false, recorder);
        var craft = live.Base.TransporterOf(player)!;
        Assert.Equal("EDUTA1", live.Base.Find(craft.UnitId)!.TypeId);
        Assert.Equal(1500, live.Base.Find(craft.UnitId)!.Hp);

        // Two units of the base and 5000 credits on board, then "Zur Mission".
        var units = live.Base.Units.Where(u => u.Owner == player && !u.IsStructure && !live.Base.IsTransporterUnit(u.Id)).OrderBy(u => u.Id).Take(2).Select(u => u.Id).ToList();
        live.Base.Issue(new TravelCommand(player, units, 0));
        live.Base.Issue(new TransporterMoneyCommand(player, craft.UnitId, Load: true));
        Assert.True(StepUntil(live, 3000, () => craft.Cargo.Count == 2, recorder), "two units boarded");
        Assert.Equal(5000, craft.Credits);
        Assert.Equal(15000, live.Base.Player(player).Money);
        live.Base.Issue(new TransporterMoveCommand(player, craft.UnitId, 0));
        Assert.True(StepUntil(live, SimWorld.TransporterLeaveTicks + live.Link.FlightTicks + SimWorld.TransporterArriveTicks + 20,
            () => live.Mission.TransporterOf(player) is { Phase: TransporterPhase.Docked }, recorder), "landed in the mission");
        var there = live.Mission.TransporterOf(player)!;
        Assert.Equal(5000, there.Credits);
        Assert.Equal(5000, live.Link.CreditsCarried);

        // The mission ends with it there, units and credits on board: it waits over the base's landing zone next time.
        var carried = live.Link.CaptureBase();
        Assert.NotNull(carried.Transporter);
        Assert.Equal(2, carried.Transporter!.Cargo.Count);
        Assert.Equal(5000, carried.Transporter.Credits);
        Assert.DoesNotContain(carried.World!.Entities, e => e.Type == "EDUTA1");
        var stateJson = System.Text.Json.JsonSerializer.Serialize(carried);
        var back = System.Text.Json.JsonSerializer.Deserialize<CampaignBaseWorldState>(stateJson)!;
        var resumed = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(json));
        resumed.State.BaseWorld = back;
        var next = Start(game, resumed, 0, flightDistance: 10, mode: TransportMode.Original);
        var waiting = next.Base.TransporterOf(player)!;
        Assert.Equal(TransporterPhase.Docked, waiting.Phase);
        Assert.Equal(2, waiting.Cargo.Count);
        Assert.Equal(5000, waiting.Credits);
        // In a game with a transporter per flight the same base gets them down at once, the credits on board.
        var autoCampaign = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(json));
        autoCampaign.State.BaseWorld = System.Text.Json.JsonSerializer.Deserialize<CampaignBaseWorldState>(stateJson)!;
        var auto = Start(game, autoCampaign, 0, flightDistance: 10);
        Assert.Null(auto.Base.TransporterOf(player));
        Assert.Null(auto.Link.Routes);
        Assert.Equal(5000, auto.Base.TransporterCredits(player));

        // The same commands from the log (after a JSON round trip, as in a save) give the same game.
        var log = CommandLog.FromJson(recorder.Snapshot(live.Mission).ToJson());
        Assert.Contains(log.Entries, e => e.World == 1 && e.Command is TransporterMoveCommand);
        var replay = New();
        var cursor = new ReplayCursor(log) { LinkedWorld = w => w == 1 ? replay.Base : null };
        Assert.Null(cursor.PlayTo(replay.Mission, log.EndTick, () =>
        {
            replay.MissionRuntime.Tick();
            replay.Link.ShareClockNow();
            replay.Base.Step();
            replay.Link.BaseRuntime.Tick();
            replay.Link.Tick();
        }));
        Assert.Equal(live.Mission.StateHash(), replay.Mission.StateHash());
    }

    [Fact]
    public void The_original_transporter_on_its_way_when_the_mission_ends_goes_on_with_the_base()
    {
        if (!TryGame(out var game))
            return;
        var json = CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine).State.ToJson();
        const int player = 2;
        Game2 New(CampaignBaseWorldState? baseWorld = null)
        {
            var campaign = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(json));
            campaign.State.BaseWorld = baseWorld;
            var g = Start(game, campaign, 0, flightDistance: 10, mode: TransportMode.Original);
            var unit = g.Mission.Units.Where(u => u.Owner == player && !u.IsStructure).OrderBy(u => u.Id).First();
            g.Mission.SpawnStructure("EDBLZ", player, unit.Position.Cell, 0, g.Mission.StatsResolver!("EDBLZ"), []);
            return g;
        }

        CampaignBaseWorldState Carry(CampaignBaseWorldState state) =>
            System.Text.Json.JsonSerializer.Deserialize<CampaignBaseWorldState>(System.Text.Json.JsonSerializer.Serialize(state))!;

        // 1. Flown to the mission with a unit on board and sent back ("Zur Basis"): the mission ends while it is in the air.
        var live = New();
        StepUntil(live, 5, () => false);
        var craft = live.Base.TransporterOf(player)!;
        var unitId = live.Base.Units.Where(u => u.Owner == player && !u.IsStructure && !live.Base.IsTransporterUnit(u.Id)).OrderBy(u => u.Id).First().Id;
        live.Base.Issue(new TravelCommand(player, [unitId], 0));
        Assert.True(StepUntil(live, 3000, () => craft.Cargo.Count == 1), "the unit boarded");
        live.Base.Issue(new TransporterMoveCommand(player, craft.UnitId, 0));
        Assert.True(StepUntil(live, SimWorld.TransporterLeaveTicks + live.Link.FlightTicks + SimWorld.TransporterArriveTicks + 20,
            () => live.Mission.TransporterOf(player) is { Phase: TransporterPhase.Docked }), "landed in the mission");
        var there = live.Mission.TransporterOf(player)!;
        live.Mission.Issue(new TransporterMoveCommand(player, there.UnitId, live.Link.BaseWorldNumber));
        Assert.True(StepUntil(live, SimWorld.TransporterLeaveTicks + 40, () => live.Link.Routes!.TransitOf(player) != null), "took off for the base");
        StepUntil(live, 30, () => false);
        var flight = live.Link.Routes!.TransitOf(player)!;
        var left = flight.Arrives - live.Link.Ticks;
        var carried = live.Link.CaptureBase();
        Assert.Equal(left, carried.Transporter!.ArrivesIn);

        // It flies on in the next game and comes down over the base's landing zone when it is due, the unit on board.
        var next = New(Carry(carried));
        Assert.Null(next.Base.TransporterOf(player));
        Assert.NotNull(next.Link.Routes!.TransitOf(player));
        Assert.False(StepUntil(next, left - 1, () => next.Base.TransporterOf(player) != null), "not before it is due");
        Assert.True(StepUntil(next, 3, () => next.Base.TransporterOf(player) != null), "down when it is due");
        Assert.Equal((TransporterPhase.Arriving, 1), (next.Base.TransporterOf(player)!.Phase, next.Base.TransporterOf(player)!.Cargo.Count));

        // 2. Rising over the base to fly to the mission when it ends: it comes back down in the next game, as far into the
        // descent as it had risen.
        var second = New();
        StepUntil(second, 5, () => false);
        var home = second.Base.TransporterOf(player)!;
        second.Base.Issue(new TravelCommand(player, [unitId], 0));
        Assert.True(StepUntil(second, 3000, () => home.Cargo.Count == 1), "the unit boarded");
        second.Base.Issue(new TransporterMoveCommand(player, home.UnitId, 0));
        StepUntil(second, 21, () => false);
        Assert.Equal(TransporterPhase.Leaving, home.Phase);
        var risen = second.Base.Tick - home.PhaseTick;
        var leaving = second.Link.CaptureBase();
        Assert.Null(leaving.Transporter); // it is in the base's snapshot
        var after = New(Carry(leaving));
        var back = after.Base.TransporterOf(player)!;
        Assert.Equal((home.UnitId, TransporterPhase.Arriving, -1, 1), (back.UnitId, back.Phase, back.Destination, back.Cargo.Count));
        Assert.True(StepUntil(after, risen + 1, () => back.Phase == TransporterPhase.Docked), "down again as far as it had risen");
        Assert.False(StepUntil(after, 120, () => after.Base.TransporterOf(player) == null), "it stays at the base");
    }

    [Fact]
    public void Home_base_runs_alongside_deterministically_and_carries_to_the_next_mission()
    {
        if (!TryGame(out var game))
            return;
        ulong Play(out Game2 g, int ticks)
        {
            g = Start(game, CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine), 0);
            for (var t = 0; t < ticks; t++)
                g.Step();
            return g.Mission.StateHash();
        }

        var hash = Play(out var first, 1500);
        Assert.Equal(hash, Play(out _, 1500)); // same game twice, both worlds in the hash
        Assert.Equal(first.Mission.Tick, first.Base.Tick);
        Assert.Equal(2, first.Link.BaseWorldNumber);
        Assert.Equal(2, first.Link.BaseRuntime.WorldNumber);
        // The base script runs in its world: the evacuation goal, its money, its space port.
        Assert.Contains(first.Link.BaseRuntime.Goals, g => g.TextId == "translateGoalSendMoneyToSpace");
        Assert.Contains(first.Base.Units, u => u.Stats.Structure?.Role == Simulation.Units.StructureRole.SpacePort);
        Assert.Empty(first.Link.BaseCodes);
        Assert.Equal(first.Link.Ticks + 1, first.Link.BaseRuntime.MissionTime); // the set-up tick before the mission

        // Something happens in the base: money spent, a tank produced, research.
        first.Base.SetMoney(2, 4321);
        first.Base.ScriptGrantResearch(2, "RES_ED_UST2");
        var baseUnits = first.Base.Units.Count;
        first.Step();

        // The mission ends; the campaign keeps the base.
        first.MissionRuntime.ForceEnd(won: true);
        var outcome = CampaignMissionOutcome.From(first.MissionRuntime, null);
        Assert.NotNull(outcome.BaseWorld);
        first.Campaign.CompleteMission(outcome);
        var state = first.Campaign.State.BaseWorld!;
        Assert.Equal("!baseED", state.Level, ignoreCase: true);
        Assert.Equal(1, state.Missions);
        Assert.Equal(baseUnits, state.World!.Entities.Count);
        output.WriteLine($"base after mission 1: {state.World.Entities.Count} entities, script time {state.Script!.MissionTime}, {System.Text.Json.JsonSerializer.Serialize(state).Length} bytes of JSON");

        // Next mission: the base goes on (not re-seeded from its level); the research done there counts in the mission.
        var json = first.Campaign.State.ToJson();
        var resumed = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(json), output.WriteLine);
        var next = resumed.State.AvailableMissions.First().Number;
        var second = Start(game, resumed, next);
        Assert.True(second.Link.Continued);
        // Restored exactly: captured again before it steps, the base is the snapshot it came from.
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(state.World), System.Text.Json.JsonSerializer.Serialize(second.Base.CaptureSnapshot()));
        Assert.Equal(4321, second.Base.Player(2).Money);
        Assert.Equal(baseUnits, second.Base.Units.Count);
        Assert.Equal(state.Script!.MissionTime, second.Link.BaseRuntime.MissionTime);
        second.Step();
        Assert.True(second.Mission.Player(2).Research.Has(second.Mission.ResearchIdOf("RES_ED_UST2")!.Value));
        Assert.Equal(state.Script.MissionTime + 1, second.Link.BaseRuntime.MissionTime);
    }

    /// <summary>
    /// A topic the base script's set-up forbids and an earlier mission enabled stays enabled when the base is continued: in
    /// the base and in the next mission (the base script's own recorded decisions are replayed on a continued base, which
    /// would forbid it again).
    /// </summary>
    [Fact]
    public void A_continued_base_keeps_the_research_an_earlier_mission_enabled()
    {
        if (!TryGame(out var game))
            return;
        const int player = 2;
        var first = Start(game, CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine), 0);
        var forbidden = first.Link.BaseRuntime.ResearchPermissionsOf(player).Where(p => !p.Value).Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(forbidden.Count >= 2, "the base script's set-up forbids topics");
        var enabled = forbidden[0];
        var stillForbidden = forbidden[1];
        Assert.True(first.Base.IsResearchDisabled(player, first.Base.ResearchIdOf(enabled)!.Value));

        // An earlier mission enabled it: shared by both worlds, and carried by the campaign.
        first.Mission.ScriptSetResearchEnabled(player, enabled, true);
        first.Step();
        first.MissionRuntime.ForceEnd(won: true);
        first.Campaign.CompleteMission(CampaignMissionOutcome.From(first.MissionRuntime, null));
        first.Campaign.State.Player(player).ResearchPermissions[enabled] = true;
        var resumed = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(first.Campaign.State.ToJson()), output.WriteLine);
        var second = Start(game, resumed, resumed.State.AvailableMissions.First().Number);

        Assert.True(second.Link.Continued);
        foreach (var world in new[] { second.Base, second.Mission })
        {
            Assert.False(world.IsResearchDisabled(player, world.ResearchIdOf(enabled)!.Value), $"{enabled} stays enabled");
            Assert.True(world.IsResearchDisabled(player, world.ResearchIdOf(stillForbidden)!.Value), $"{stillForbidden} stays forbidden");
        }

        second.Step();
        Assert.False(second.Base.IsResearchDisabled(player, second.Base.ResearchIdOf(enabled)!.Value));
    }

    /// <summary>
    /// Runs "GetPlayer(player).EnableResearch(topic, enabled)" through the real script host of a runtime (the natives'
    /// handler, MissionRuntime.EnableResearch), as a script of that world would on a tick: a hand-assembled one-state script
    /// on the runtime's own host.
    /// </summary>
    private static void ScriptEnableResearch(MissionRuntime runtime, int player, string topic, bool enabled)
    {
        var asm = new EcoAssembler { DataSize = 16, Commands = new (int, int)[10], Events = new int[22] };
        asm.States.Add(asm.Position);
        asm.Prologue()
            .MovEax(player).PushEax().PushEbx().CallNative(894).MovMemberEax(8)                          // m_08 = GetPlayer(player)
            .MovEax(enabled ? 1 : 0).PushEax().MovEaxString(topic).PushEax().MovEaxMember(8).PushEax().CallNative(429) // EnableResearch(topic, enabled)
            .MovEax(1).MovMemberEax(0).MovEax(20).Epilogue();
        asm.States.Add(asm.Position);
        asm.Prologue().MovEax(1).MovMemberEax(0).MovEax(20).Epilogue();
        var script = Earth2150.Scripting.ScriptInstance.Create(asm.Parse("enable-research.eco", 14), runtime.Instance!.Host, MissionHandles.Mission);
        script.Tick();
        Assert.Empty(runtime.Faults);
    }

    /// <summary>
    /// The shared research permissions through the real step order (mission step and script, base step and script, link):
    /// what a mission script sets on its first tick is there in the base world after that tick, and a later EnableResearch
    /// through either world's script runtime is seen in the other world.
    /// </summary>
    [Fact]
    public void Research_permissions_set_by_either_worlds_script_are_seen_in_both()
    {
        if (!TryGame(out var game))
            return;
        const int player = 2;
        var first = Start(game, CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine), 0);
        var forbidden = first.Link.BaseRuntime.ResearchPermissionsOf(player).Where(p => !p.Value).Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(forbidden.Count >= 3, "the base script's set-up forbids topics");
        Assert.Empty(first.MissionRuntime.ResearchPermissionsOf(player));

        // The mission script's first tick (the same tick the base script's set-up already ran in the link) decides some.
        first.Step();
        var decided = first.MissionRuntime.ResearchPermissionsOf(player);
        output.WriteLine($"mission script's first tick: {decided.Count} research permissions for player {player}");
        // CampaignED's first mission enables RES_ED_UST2 on that tick, which the base script's set-up forbade: a decision
        // that differs from what the base world had, so the propagation (and not a reset to the base's set-up) is tested.
        Assert.NotEmpty(decided);
        var differing = 0;
        foreach (var (topic, enabled) in decided)
        {
            if (forbidden.Contains(topic) == enabled)
                differing++;
            Assert.Equal(!enabled, first.Mission.IsResearchDisabled(player, first.Mission.ResearchIdOf(topic)!.Value));
            Assert.Equal(!enabled, first.Base.IsResearchDisabled(player, first.Base.ResearchIdOf(topic)!.Value));
        }
        Assert.True(differing > 0, "the mission script's first tick decides something the base's set-up had the other way");

        for (var t = 0; t < 40; t++)
            first.Step();

        // Later, from the base script's world and then from the mission's.
        var fromBase = forbidden[0];
        var fromMission = forbidden[1];
        var forbiddenAgain = forbidden[2];
        Assert.True(first.Mission.IsResearchDisabled(player, first.Mission.ResearchIdOf(fromBase)!.Value));
        ScriptEnableResearch(first.Link.BaseRuntime, player, fromBase, true);
        Assert.False(first.Mission.IsResearchDisabled(player, first.Mission.ResearchIdOf(fromBase)!.Value));
        Assert.False(first.Base.IsResearchDisabled(player, first.Base.ResearchIdOf(fromBase)!.Value));
        first.Step();
        Assert.False(first.Mission.IsResearchDisabled(player, first.Mission.ResearchIdOf(fromBase)!.Value));

        Assert.True(first.Base.IsResearchDisabled(player, first.Base.ResearchIdOf(fromMission)!.Value));
        ScriptEnableResearch(first.MissionRuntime, player, fromMission, true);
        Assert.False(first.Base.IsResearchDisabled(player, first.Base.ResearchIdOf(fromMission)!.Value));
        Assert.False(first.Mission.IsResearchDisabled(player, first.Mission.ResearchIdOf(fromMission)!.Value));
        first.Step();
        Assert.False(first.Base.IsResearchDisabled(player, first.Base.ResearchIdOf(fromMission)!.Value));

        // And back: a later forbid from the mission is seen in the base.
        ScriptEnableResearch(first.MissionRuntime, player, fromBase, false);
        first.Step();
        Assert.True(first.Base.IsResearchDisabled(player, first.Base.ResearchIdOf(fromBase)!.Value));
        Assert.True(first.Base.IsResearchDisabled(player, first.Base.ResearchIdOf(forbiddenAgain)!.Value)); // the others untouched
    }

    /// <summary>
    /// A base snapshot from before version 6 has no list of forbidden topics: the permissions the carry-over holds for the
    /// local player are applied after the base script's replay (which forbids the topic again) instead.
    /// </summary>
    [Fact]
    public void A_continued_base_from_an_older_snapshot_takes_the_research_permissions_of_the_carry_over()
    {
        if (!TryGame(out var game))
            return;
        const int player = 2;
        var first = Start(game, CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine), 0);
        var forbidden = first.Link.BaseRuntime.ResearchPermissionsOf(player).Where(p => !p.Value).Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(forbidden.Count >= 2, "the base script's set-up forbids topics");
        var enabled = forbidden[0];
        var stillForbidden = forbidden[1];

        first.Mission.ScriptSetResearchEnabled(player, enabled, true);
        first.Step();
        first.MissionRuntime.ForceEnd(won: true);
        first.Campaign.CompleteMission(CampaignMissionOutcome.From(first.MissionRuntime, null));
        first.Campaign.State.Player(player).ResearchPermissions[enabled] = true;
        // As an older snapshot has it: no list of forbidden topics for the player.
        var baseSnapshot = first.Campaign.State.BaseWorld!.World!;
        var local = baseSnapshot.Players.First(p => p.Id == player);
        Assert.NotNull(local.ResearchDisabled);
        local.ResearchDisabled = null;
        var resumed = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(first.Campaign.State.ToJson()), output.WriteLine);
        var second = Start(game, resumed, resumed.State.AvailableMissions.First().Number);

        Assert.True(second.Link.Continued);
        foreach (var world in new[] { second.Base, second.Mission })
        {
            Assert.False(world.IsResearchDisabled(player, world.ResearchIdOf(enabled)!.Value), $"{enabled} stays enabled");
            Assert.True(world.IsResearchDisabled(player, world.ResearchIdOf(stillForbidden)!.Value), $"{stillForbidden} stays forbidden");
        }
    }

    /// <summary>The home base on its own between missions, continued from the campaign's state.</summary>
    private CampaignWorldLink StartHome(Install game, CampaignRuntime campaign)
    {
        var home = campaign.State.HomeBase!; // every campaign of the original has one
        var (world, mis) = HeadlessLevel.Load(game.Fs, game.Rules, home.Level);
        return CampaignWorldLink.Create(new CampaignWorldSetup
        {
            Base = world, BaseMission = mis, BaseLevel = home.Level, BaseWorldNumber = campaign.State.ActiveWorld, Files = game.Fs,
            Catalog = game.Catalog, Rules = game.Rules, Language = game.Language, Campaign = campaign.State.Campaign,
            LocalPlayer = campaign.State.LocalPlayer, CarryOver = campaign.CarryOver(null), State = campaign.State.BaseWorld, Log = output.WriteLine,
        });
    }

    /// <summary>The player's EnableBuilding decisions in a world, "+" allowed and "-" forbidden.</summary>
    private static string[] Buildings(SimWorld world, int player) =>
        world.Scripting.Player(player).BuildingPermissions.Select(p => (p.Value ? "+" : "-") + p.Key).ToArray();

    /// <summary>The campaign after the mission was won, saved and loaded.</summary>
    private CampaignRuntime WinAndReload(Install game, Game2 g)
    {
        g.MissionRuntime.ForceEnd(won: true);
        g.Campaign.CompleteMission(CampaignMissionOutcome.From(g.MissionRuntime, null));
        return CampaignRuntime.Load(game.Fs, CampaignState.FromJson(g.Campaign.State.ToJson()), output.WriteLine);
    }

    /// <summary>
    /// Building permissions are each world's own, as the original keeps them (0x4733D0 → 0x52D750 writes the calling
    /// script's world only; a world that is added starts with nothing forbidden, 0x5289B0): the base keeps what its script
    /// forbids through missions, saves and the time between missions, and a mission forbids only what its own script does.
    /// </summary>
    [Theory]
    [InlineData("CampaignUCS", "!111", "-UCSBEN1 -UCSBTE")]
    [InlineData("CampaignED", "!211", "-EDBTC")]
    [InlineData("CampaignLC", "!311", "-LCBSR -LCLASERWALL")]
    public void Building_permissions_stay_in_the_world_whose_script_set_them(string name, string level, string baseBans)
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, name, log: output.WriteLine);
        var player = campaign.State.LocalPlayer;
        var expected = baseBans.Split(' ');
        for (var round = 0; round < 3; round++)
        {
            var mission = round == 0 ? campaign.State.Missions.First(m => m.Level.Equals(level, StringComparison.OrdinalIgnoreCase)) : campaign.State.AvailableMissions.First();
            var g = Start(game, campaign, mission.Number);
            Assert.Equal(round > 0, g.Link.Continued);
            Assert.Equal(expected, Buildings(g.Base, player));
            Assert.Empty(Buildings(g.Mission, player)); // before its script's first tick

            for (var t = 0; t < 100; t++)
                g.Step();
            output.WriteLine($"{mission.Level}: {string.Join(' ', Buildings(g.Mission, player))}");
            if (round == 0)
                Assert.Contains(Buildings(g.Mission, player), b => b[0] == '-' && !expected.Contains(b)); // the mission forbids more than the base
            Assert.Equal(expected, Buildings(g.Base, player));
            campaign = WinAndReload(game, g);

            // Between missions, left for the menu and entered again.
            for (var visit = 0; visit < 2; visit++)
            {
                var home = StartHome(game, campaign);
                Assert.True(home.Continued);
                Assert.Equal(expected, Buildings(home.Base, player));
                home.Base.Step();
                home.BaseRuntime.Tick();
                home.Tick();
                campaign.ContinueBase(home.CaptureBase(), home.Ticks, []);
                campaign = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(campaign.State.ToJson()), output.WriteLine);
            }
        }
    }

    /// <summary>What was decided in the base is carried, not the base script's set-up again.</summary>
    [Fact]
    public void A_continued_base_keeps_a_building_permission_changed_since_its_set_up()
    {
        if (!TryGame(out var game))
            return;
        const int player = 2;
        var first = Start(game, CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine), 0);
        first.Base.Scripting.Player(player).SetBuildingEnabled("EDBTC", true);
        first.Base.Scripting.Player(player).SetBuildingEnabled("EDBRA", false);
        var resumed = WinAndReload(game, first);
        var second = Start(game, resumed, resumed.State.AvailableMissions.First().Number);

        Assert.True(second.Link.Continued);
        Assert.Equal(["-EDBRA", "+EDBTC"], Buildings(second.Base, player));
        Assert.Empty(Buildings(second.Mission, player));
    }

    /// <summary>
    /// A campaign saved while building permissions still went from world to world: its players have a list with the last
    /// mission's bans in it and its base none. The list is ignored and the base takes its script's own decisions again.
    /// </summary>
    [Fact]
    public void A_campaign_saved_with_carried_building_permissions_gets_the_bases_own_back()
    {
        if (!TryGame(out var game))
            return;
        const int player = 2;
        var campaign = WinAndReload(game, Start(game, CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine), 0));
        // "!" below: the state was just written with its base, script and players.
        var json = System.Text.Json.Nodes.JsonNode.Parse(campaign.State.ToJson())!;
        Assert.True(json["BaseWorld"]!["Script"]!.AsObject().Remove("BuildingPermissions"));
        foreach (var p in json["Players"]!.AsArray())
            p!["BuildingPermissions"] = new System.Text.Json.Nodes.JsonObject { ["EDBHQ"] = false, ["EDBTC"] = true };
        var resumed = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(json.ToJsonString()), output.WriteLine);
        Assert.Null(resumed.State.BaseWorld!.Script!.BuildingPermissions);
        var second = Start(game, resumed, resumed.State.AvailableMissions.First().Number);

        Assert.True(second.Link.Continued);
        Assert.Equal(["-EDBTC"], Buildings(second.Base, player));
        Assert.Empty(Buildings(second.Mission, player));
        Assert.NotNull(second.Link.CaptureBase().Script!.BuildingPermissions); // kept from here on
    }

    /// <summary>
    /// A damaged base state does not stop the campaign: a script state of the wrong size is not continued and the base
    /// takes its script's set-up again, a missing one leaves the base its script's bans from the start; a player's
    /// permission map that is null in the file reads as no decisions.
    /// </summary>
    [Fact]
    public void A_damaged_base_script_state_or_permission_map_is_survived()
    {
        if (!TryGame(out var game))
            return;
        const int player = 2;
        var saved = WinAndReload(game, Start(game, CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine), 0)).State.ToJson();

        // "!" below: the state was just written with its base and script.
        var wrongSize = System.Text.Json.Nodes.JsonNode.Parse(saved)!;
        wrongSize["BaseWorld"]!["Script"]!["Script"] = Convert.ToBase64String([1, 2, 3]);
        var resumed = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(wrongSize.ToJsonString()), output.WriteLine);
        var second = Start(game, resumed, resumed.State.AvailableMissions.First().Number);
        Assert.False(second.Link.Continued);
        Assert.Equal(["-EDBTC"], Buildings(second.Base, player));

        var noScript = System.Text.Json.Nodes.JsonNode.Parse(saved)!;
        Assert.True(noScript["BaseWorld"]!.AsObject().Remove("Script"));
        resumed = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(noScript.ToJsonString()), output.WriteLine);
        second = Start(game, resumed, resumed.State.AvailableMissions.First().Number);
        Assert.Equal(["-EDBTC"], Buildings(second.Base, player)); // before the base's first step

        var nullMap = System.Text.Json.Nodes.JsonNode.Parse(saved)!;
        nullMap["BaseWorld"]!["Script"]!["BuildingPermissions"] = new System.Text.Json.Nodes.JsonObject { [player.ToString()] = null };
        resumed = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(nullMap.ToJsonString()), output.WriteLine);
        second = Start(game, resumed, resumed.State.AvailableMissions.First().Number);
        Assert.True(second.Link.Continued);
        Assert.Empty(Buildings(second.Base, player));
    }

    [Fact]
    public void Lc_hero_flies_from_the_base_to_the_mission_and_back_and_the_scripts_follow_him()
    {
        if (!TryGame(out var game))
            return;
        var campaign = CampaignRuntime.New(game.Fs, "CampaignLC", log: output.WriteLine);
        var number = campaign.State.Missions.First(m => m.Level.Equals("!312", StringComparison.OrdinalIgnoreCase)).Number;
        var g = Start(game, campaign, number, flightDistance: 10);
        var hero = g.Base.Scripting.Player(3).GetScriptUnit(0);
        Assert.NotEqual(0, hero);
        Assert.Equal("LCUHERO # LCWHERO", g.Base.Find(hero)!.TypeId);
        // The mission knows him as a unit of the base world (script unit 0 of the shared player).
        var handle = g.Mission.Scripting.Player(3).GetScriptUnit(0);
        Assert.True(MissionHandles.IsForeign(handle));
        Assert.Equal(3, g.Link.Locate(0, handle)!.World);
        g.Step();

        // Fly him to the mission's landing zone.
        g.Base.Issue(new TravelCommand(3, [hero], 0));
        var landed = false;
        for (var t = 0; t < 6000 && !landed; t++)
        {
            g.Step();
            landed = g.Link.Locate(0, handle) is { World: 0 };
        }

        Assert.True(landed, "the hero reached the mission");
        var there = g.Link.Locate(0, handle)!.Unit!;
        Assert.Equal(there, g.MissionRuntime.ResolveUnit(handle)); // the mission script resolves him in its world now
        Assert.Null(g.Base.Find(hero));
        Assert.Equal(0, g.Link.Locate(3, hero)!.World); // the base script still finds him alive (not "hero killed")
        for (var t = 0; t < 700; t++)
            g.Step();
        Assert.DoesNotContain(6, g.Link.BaseCodes);

        // And back to the base (the goal "Fang muß zurück zur Hauptbasis").
        g.Mission.Issue(new TravelCommand(3, [there.Id], 3));
        var home = false;
        for (var t = 0; t < 6000 && !home; t++)
        {
            g.Step();
            home = g.Link.Locate(0, handle) is { World: 3 };
        }

        Assert.True(home, "the hero flew back to the base");
        Assert.True(g.Link.UnitsTransported >= 2);
        for (var t = 0; t < 700; t++)
            g.Step();
        Assert.DoesNotContain(6, g.Link.BaseCodes);
        output.WriteLine($"hero: base id {hero}, mission handle {handle:X}, flights {g.Link.UnitsTransported}");
    }

    [Fact]
    public void Transporters_carry_credits_on_board_between_the_worlds_and_replay_the_same()
    {
        if (!TryGame(out var game))
            return;
        var json = CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine).State.ToJson();
        const int player = 2;

        // ED 211 with its base; the mission gets a landing zone next to an ED unit (as if built).
        Game2 New(out int missionZone, out int baseZone, out int traveller)
        {
            var g = Start(game, CampaignRuntime.Load(game.Fs, CampaignState.FromJson(json)), 0, flightDistance: 10);
            var unit = g.Mission.Units.Where(u => u.Owner == player && !u.IsStructure).OrderBy(u => u.Id).First();
            missionZone = g.Mission.SpawnStructure("EDBLZ", player, unit.Position.Cell, 0, g.Mission.StatsResolver!("EDBLZ"), []).Id;
            baseZone = g.Base.Units.First(u => u.Owner == player && u.Stats.Structure?.Role == Simulation.Units.StructureRole.LandingZone).Id;
            traveller = unit.Id;
            g.Base.SetMoney(player, 20000); // the base script starts it with 5000
            return g;
        }

        var live = New(out var missionZone, out var baseZone, out var traveller);
        var recorder = new CommandRecorder();
        recorder.Attach(live.Mission);
        recorder.AttachLinked(live.Base, 1, live.Mission);
        void Run(Game2 g, int ticks, CommandRecorder? record = null)
        {
            for (var t = 0; t < ticks; t++)
            {
                record?.BeginTick(g.Mission);
                g.Step();
            }
        }

        Run(live, 5, recorder);
        var baseMoney = live.Base.Player(player).Money;
        live.Base.Issue(new TransporterCreditsCommand(player, baseZone, 5000)); // "5000 ein" twice, "5000 aus" once
        live.Base.Issue(new TransporterCreditsCommand(player, baseZone, 5000));
        live.Base.Issue(new TransporterCreditsCommand(player, baseZone, -5000));
        Run(live, 1, recorder);
        Assert.Equal(baseMoney - 5000, live.Base.Player(player).Money);
        Assert.Equal(5000, live.Base.TransporterCredits(player));
        live.Base.Issue(new TransporterCreditsCommand(player, baseZone, -10000)); // more than on board: refused
        Run(live, 1, recorder);
        Assert.Contains(live.Base.Events, e => e is CommandRejected { Reason: "transporter empty" });

        // The transporter flies alone with the credits ("Zur Mission") and they arrive on board in the mission area.
        live.Base.Issue(new LaunchTransporterCommand(player, baseZone, 0));
        Run(live, 1, recorder);
        var flight = Assert.Single(live.Link.Flights);
        Assert.True(flight.Airborne);
        Assert.Equal(5000, flight.CreditsOnBoard);
        Assert.Equal(0, live.Base.TransporterCredits(player));
        Run(live, live.Link.FlightTicks + 2, recorder);
        Assert.Empty(live.Link.Flights);
        Assert.Equal(5000, live.Mission.TransporterCredits(player));
        var missionMoney = live.Mission.Player(player).Money;
        live.Mission.Issue(new TransporterCreditsCommand(player, missionZone, -5000)); // paid out in the mission
        Run(live, 1, recorder);
        Assert.Equal(missionMoney + 5000, live.Mission.Player(player).Money);
        Assert.Equal(0, live.Mission.TransporterCredits(player));

        // Back with a unit: credits stored in the mission fly with the unit transporter when it takes off.
        live.Mission.Issue(new TransporterCreditsCommand(player, missionZone, 5000));
        live.Mission.Issue(new TravelCommand(player, [traveller], 2));
        Run(live, 1, recorder);
        Run(live, CampaignWorldLink.LoadTicks + live.Link.FlightTicks + 40, recorder);
        Assert.Equal(5000, live.Base.TransporterCredits(player));
        Assert.Equal(10000, live.Link.CreditsCarried);
        Assert.True(live.Link.UnitsTransported >= 1);

        // Credits in the air when the mission ends come back to the base in the next mission.
        live.Base.Issue(new LaunchTransporterCommand(player, baseZone, 0));
        Run(live, 3, recorder);
        Assert.Equal(5000, Assert.Single(live.Link.Flights).CreditsOnBoard);
        var carried = live.Link.CaptureBase();
        Assert.Equal(5000, carried.TransporterCredits);

        // The same commands from the log (after a JSON round trip, as in a save) give the same game.
        var log = CommandLog.FromJson(recorder.Snapshot(live.Mission).ToJson());
        Assert.Contains(log.Entries, e => e.World == 1 && e.Command is TransporterCreditsCommand);
        var replay = New(out _, out _, out _);
        var cursor = new ReplayCursor(log) { LinkedWorld = w => w == 1 ? replay.Base : null };
        Assert.Null(cursor.PlayTo(replay.Mission, log.EndTick, () =>
        {
            replay.MissionRuntime.Tick();
            replay.Link.ShareClockNow();
            replay.Base.Step();
            replay.Link.BaseRuntime.Tick();
            replay.Link.Tick();
        }));
        Assert.Equal(live.Mission.StateHash(), replay.Mission.StateHash());
        Assert.Equal(live.Link.CreditsCarried, replay.Link.CreditsCarried);
    }

    [Fact]
    public void A_load_queued_in_the_tick_the_mission_ends_is_in_the_carried_base_once()
    {
        if (!TryGame(out var game))
            return;
        const int player = 2;
        var g = Start(game, CampaignRuntime.New(game.Fs, "CampaignED", log: output.WriteLine), 0);
        var unit = g.Mission.Units.Where(u => u.Owner == player && !u.IsStructure).OrderBy(u => u.Id).First();
        var station = g.Mission.SpawnStructure("EDTRB", player, unit.Position.Cell, 0, new Simulation.Units.UnitStats
        {
            MaxHp = 1000, Speed = Simulation.Math.Fix.Zero,
            Structure = new Simulation.Units.StructureStats { Role = Simulation.Units.StructureRole.Refinery, ShipsResources = true, ShipmentSize = 2000 },
        }, []);
        g.Mission.SetMoney(player, 5000);
        var before = g.Link.CaptureBase().SpacePortStore;

        // The "2000 ein" load is queued by the mission's step and has no flight until the link's tick: the mission script
        // already counted it as sent, so a mission ending now carries it to the base, and only once when the flight exists.
        g.Mission.Issue(new ShipCreditsCommand(player, station.Id, 2000));
        g.Mission.Step();
        Assert.Equal(2000, Assert.Single(g.Mission.PendingShipments).Amount);
        Assert.Equal(before + 2000, g.Link.CaptureBase().SpacePortStore);
        Assert.Single(g.Mission.PendingShipments); // reading does not take it

        g.Link.Tick();
        Assert.Empty(g.Mission.PendingShipments);
        Assert.Equal(2000, Assert.Single(g.Link.Flights).Credits);
        Assert.Equal(before + 2000, g.Link.CaptureBase().SpacePortStore);
    }

    [Fact]
    public void A_recorded_two_world_mission_replays_to_the_same_state()
    {
        if (!TryGame(out var game))
            return;
        var state = CampaignRuntime.New(game.Fs, "CampaignUCS", log: output.WriteLine).State;
        var json = state.ToJson();
        Game2 New() => Start(game, CampaignRuntime.Load(game.Fs, CampaignState.FromJson(json)), 0);

        // Record: the player's commands to both worlds go into one log (world tag 1 for the base).
        var live = New();
        var recorder = new CommandRecorder();
        recorder.Attach(live.Mission);
        recorder.AttachLinked(live.Base, 1, live.Mission);
        var random = new Random(7);
        for (var t = 0; t < 1600; t++)
        {
            if (t % 60 == 30)
            {
                var world = random.Next(2) == 0 ? live.Mission : live.Base;
                var own = world.Units.Where(u => u.Owner == 1 && !u.IsStructure).Select(u => u.Id).ToList();
                if (own.Count > 0)
                    world.Issue(new MoveCommand(1, own, random.Next(4, world.Nav.Width - 4), random.Next(4, world.Nav.Height - 4)));
            }

            recorder.BeginTick(live.Mission);
            live.Step();
        }

        var log = CommandLog.FromJson(recorder.Snapshot(live.Mission).ToJson());
        Assert.Contains(log.Entries, e => e.World == 1);

        var replay = New();
        var cursor = new ReplayCursor(log) { LinkedWorld = w => w == 1 ? replay.Base : null };
        var desync = cursor.PlayTo(replay.Mission, log.EndTick, () =>
        {
            replay.MissionRuntime.Tick();
            replay.Link.ShareClockNow();
            replay.Base.Step();
            replay.Link.BaseRuntime.Tick();
            replay.Link.Tick();
        });
        Assert.Null(desync);
        Assert.Equal(live.Mission.StateHash(), replay.Mission.StateHash());
        Assert.Equal(live.Base.StateHash(), replay.Base.StateHash());
    }
}
