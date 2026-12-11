using Earth2150.Formats;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Earth2150.Mission.Campaigns;
using Earth2150.Simulation;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

public class CampaignTests(ITestOutputHelper output)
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

    // ------------------------------------------------------------------------------------------- state model (no install)

    private static CampaignState SampleState()
    {
        var state = new CampaignState { Campaign = "CampaignUCS", ScriptPath = @"Scripts\campaigns\Ucs\CampaignUCS.eco", Race = 1, LocalPlayer = 1 };
        state.Missions.Add(new CampaignMissionState { Number = 0, Level = "!111", Flags = 1, Enabled = true, Active = true, Next = [1, 2] });
        state.Missions.Add(new CampaignMissionState { Number = 1, Level = "!112", Flags = 1, Enabled = true, Active = true, State = CampaignMissionResult.Accomplished });
        state.Missions.Add(new CampaignMissionState { Number = 2, Level = "!113", Flags = 1, State = CampaignMissionResult.Failed });
        state.Missions.Add(new CampaignMissionState { Number = 3, Level = "!121", Flags = 2, Enabled = true });
        state.Missions.Add(new CampaignMissionState { Number = 4, Level = "!122", Flags = 2 });
        state.Missions.Add(new CampaignMissionState { Number = 22, Level = "!baseUCS", Flags = 255, Active = true });
        return state;
    }

    [Fact]
    public void Mission_status_follows_enabled_active_and_result()
    {
        var state = SampleState();
        Assert.Equal(CampaignMissionStatus.Available, state.StatusOf(state.Mission(0)!));
        Assert.Equal(CampaignMissionStatus.Completed, state.StatusOf(state.Mission(1)!));
        Assert.Equal(CampaignMissionStatus.Failed, state.StatusOf(state.Mission(2)!));
        Assert.Equal(CampaignMissionStatus.Upcoming, state.StatusOf(state.Mission(3)!));
        Assert.Equal(CampaignMissionStatus.Locked, state.StatusOf(state.Mission(4)!));
        Assert.Equal([0], state.AvailableMissions.Select(m => m.Number));
        Assert.DoesNotContain(state.PlayableMissions, m => m.IsBase);
        Assert.Equal(1, state.CurrentChapter);

        Assert.Equal(1, state.Mission(0)!.Chapter);
        Assert.Equal(2, state.Mission(3)!.Chapter);
        Assert.Equal(0, state.Mission(22)!.Chapter);
        Assert.Equal(7, new CampaignMissionState { Flags = 64 }.Chapter);

        state.Ending = CampaignEnding.Won;
        Assert.Equal(CampaignMissionStatus.Locked, state.StatusOf(state.Mission(0)!)); // nothing to start after the end
        Assert.Equal(CampaignMissionStatus.Completed, state.StatusOf(state.Mission(1)!));
    }

    [Fact]
    public void State_round_trips_through_json()
    {
        var state = SampleState();
        state.ScriptState = Convert.ToBase64String([1, 2, 3, 4]);
        state.CampaignTicks = 123456;
        state.MoneySentToOrbit = 42000;
        state.Player(1).Research.Add("RES_UCS_USL2");
        state.Player(1).ResearchPermissions["RES_UCS_WCH2"] = false;
        state.Player(1).ScriptData[0] = 1_000_000;
        state.HomeBase = new CampaignHomeBase { Level = "!baseUCS", EvacuationTarget = 1_000_000, ReportInterval = 150_000 };
        state.History.Add(new CampaignMissionRecord { Mission = 0, Level = "!111", Won = true, Unlocked = [1, 2] });
        state.Ending = CampaignEnding.Lost;
        state.EndVideo = "OutroLost";
        var script = new MissionRuntimeState { BuildingPermissions = new() { [1] = new() { ["UCSBTE"] = false } } };
        state.BaseWorld = new CampaignBaseWorldState { Level = "!baseUCS", Script = script };

        var json = state.ToJson();
        var back = CampaignState.FromJson(json);
        Assert.Equal(json, back.ToJson());
        Assert.Equal(1_000_000, back.Player(1).ScriptData[0]);
        Assert.False(back.Player(1).ResearchPermissions["RES_UCS_WCH2"]);
        Assert.Equal(CampaignMissionResult.Failed, back.Mission(2)!.State);
        Assert.Equal(3_000_000, back.HomeBase!.DeadlineTicks);
        Assert.Contains("\"Ending\": \"Lost\"", json);
        // The base's building permissions: what was forbidden, nothing forbidden, and (null) a state from before they were kept.
        Assert.False(back.BaseWorld?.Script?.BuildingPermissions?[1]["UCSBTE"]);
        script.BuildingPermissions.Clear();
        var empty = CampaignState.FromJson(state.ToJson()).BaseWorld?.Script?.BuildingPermissions;
        Assert.NotNull(empty);
        Assert.Empty(empty);
        script.BuildingPermissions = null;
        var older = CampaignState.FromJson(state.ToJson()).BaseWorld?.Script;
        Assert.NotNull(older);
        Assert.Null(older.BuildingPermissions);

        var clone = state.Clone();
        clone.Mission(0)!.Enabled = false;
        Assert.True(state.Mission(0)!.Enabled);
    }

    [Fact]
    public void Bad_or_newer_json_is_rejected()
    {
        Assert.ThrowsAny<Exception>(() => CampaignState.FromJson("{}"));
        Assert.ThrowsAny<Exception>(() => CampaignState.FromJson("not json"));
        var newer = SampleState();
        newer.Version = CampaignState.CurrentVersion + 1;
        Assert.Throws<InvalidDataException>(() => CampaignState.FromJson(newer.ToJson()));
    }

    // ------------------------------------------------------------------------------------------- campaign scripts (install)

    [Theory]
    [InlineData("CampaignUCS", 1, 22, "!baseUCS", 1_000_000, "CS114")]
    [InlineData("CampaignED", 2, 30, "!baseED", 1_000_000, "CS214")]
    [InlineData("CampaignLC", 3, 24, "!baseLC", 500_000, "CS314")]
    public void New_campaign_registers_missions_and_records_the_home_base(string campaign, int local, int missions, string home, int target, string firstVideo)
    {
        if (!TryGame(out var game))
            return;
        var log = new List<string>();
        var rt = CampaignRuntime.New(game.Fs, campaign, log: log.Add);
        var s = rt.State;
        foreach (var line in log)
            output.WriteLine(line);
        Assert.Empty(rt.Faults);
        Assert.Equal(local, s.LocalPlayer);
        Assert.Equal(local, s.Race);
        Assert.Equal(missions, s.PlayableMissions.Count());
        Assert.Equal(3, s.Bases.Count);
        Assert.True(s.ChooseMissionEnabled);
        Assert.Equal(home, rt.HomeBaseMission!.Level, ignoreCase: true);
        Assert.Equal(target, s.HomeBase!.EvacuationTarget);
        Assert.Equal(150_000, s.HomeBase.ReportInterval);
        Assert.Equal(target, s.Player(local).ScriptData[0]);
        Assert.NotEmpty(s.HomeBase.Briefings);
        Assert.Equal(6, s.HomeBase.Goals.Count);
        output.WriteLine($"{campaign}: available {string.Join(", ", s.AvailableMissions.Select(m => m.Level))}; " +
                         $"{s.Player(local).ResearchPermissions.Count} research permissions; " +
                         $"briefings {string.Join(", ", s.HomeBase.Briefings.Select(b => b.TextId))}");

        var first = s.AvailableMissions.First();
        Assert.Equal(1, first.Chapter);
        var launch = rt.StartMission(first.Number);
        Assert.Equal([firstVideo], launch.Videos);
        Assert.Equal(local, launch.CarryOver.LocalPlayer);
        Assert.Equal(target, launch.CarryOver.Players.Single(p => p.Number == local).ScriptData[0]);
        Assert.Equal(CampaignMissionStatus.Locked, s.StatusOf(first)); // started missions are disabled
        Assert.False(s.ChooseMissionEnabled);
    }

    [Fact]
    public void Won_mission_unlocks_its_next_missions_and_the_state_resumes_after_saving()
    {
        if (!TryGame(out var game))
            return;
        var rt = CampaignRuntime.New(game.Fs, "CampaignUCS");
        rt.StartMission(0); // !111
        var report = rt.CompleteMission(new CampaignMissionOutcome
        {
            Won = true, Ticks = 36_000, NextMissionCalls = [(0, 1), (1, 1)], MoneySentToBase = 21_000,
            Players = [new CampaignPlayerState { Number = 1, Race = 1, Research = ["RES_UCS_USL2"], ScriptData = new() { [0] = 1_000_000 } }],
        });
        Assert.Equal(["!112", "!113"], report.Unlocked.Select(m => m.Level));
        Assert.Equal(CampaignEnding.None, report.Ending);
        Assert.Empty(report.Videos);
        var s = rt.State;
        Assert.Equal(CampaignMissionStatus.Completed, s.StatusOf(s.Mission(0)!));
        Assert.Equal(36_000, s.CampaignTicks);
        Assert.Equal(21_000, s.MoneySentToOrbit);
        Assert.Equal(["RES_UCS_USL2"], s.Player(1).Research);
        Assert.Single(s.History);
        Assert.Equal([1, 2], s.History[0].Unlocked);
        Assert.True(s.ChooseMissionEnabled);

        // Save and load: the script resumes from its memory (chapter 1, its video already shown).
        var loaded = CampaignRuntime.Load(game.Fs, CampaignState.FromJson(s.ToJson()));
        Assert.Equal(s.ToJson(), loaded.State.ToJson());
        var second = loaded.StartMission(1); // !112
        Assert.Empty(second.Videos);
        Assert.Equal(21_000, second.CarryOver.MoneySentToOrbit);
        Assert.Equal(["RES_UCS_USL2"], second.CarryOver.Players.Single(p => p.Number == 1).Research);
        // 112 unlocks 114 (chapter 1) and 121 (chapter 2: unlocked, shown once chapter 2 begins).
        loaded.CompleteMission(new CampaignMissionOutcome { Won = true, NextMissionCalls = [(0, 1), (1, 1)] });
        Assert.Equal(CampaignMissionStatus.Upcoming, loaded.State.StatusOf(loaded.State.MissionForLevel("!121")!));
        Assert.Equal(["!113", "!114"], loaded.State.AvailableMissions.Select(m => m.Level));
        Assert.Throws<InvalidOperationException>(() => loaded.StartMission(loaded.State.MissionForLevel("!121")!.Number));
    }

    [Fact]
    public void Next_mission_calls_are_replayed_in_order()
    {
        if (!TryGame(out var game))
            return;
        // Mission 142 unlocks 141 at its start and, on success, locks it again and unlocks 143 and 144.
        var rt = CampaignRuntime.New(game.Fs, "CampaignUCS");
        var m142 = rt.State.MissionForLevel("!142")!;
        foreach (var m in rt.State.PlayableMissions)
            m.Enabled = m.Active = false;
        m142.Enabled = m142.Active = true;
        rt.StartMission(m142.Number);
        rt.CompleteMission(new CampaignMissionOutcome { Won = true, NextMissionCalls = [(0, 1), (0, 0), (1, 1), (2, 1)] });
        var s = rt.State;
        Assert.Equal(CampaignMissionStatus.Locked, s.StatusOf(s.MissionForLevel("!141")!));
        Assert.True(s.MissionForLevel("!143")!.Enabled);
        Assert.True(s.MissionForLevel("!144")!.Enabled);
    }

    [Fact]
    public void Lost_first_mission_ends_the_campaign_with_the_lost_outro()
    {
        if (!TryGame(out var game))
            return;
        var rt = CampaignRuntime.New(game.Fs, "CampaignED");
        rt.StartMission(0); // !211, lost before it unlocked anything
        var report = rt.CompleteMission(new CampaignMissionOutcome { Won = false });
        Assert.Equal(CampaignEnding.Lost, report.Ending);
        Assert.Equal("OutroLost", report.EndVideo);
        Assert.Equal(CampaignMissionStatus.Failed, rt.State.StatusOf(rt.State.Mission(0)!));
        Assert.Empty(rt.State.AvailableMissions);
    }

    [Theory]
    [InlineData("CampaignUCS", "OutroUCS")]
    [InlineData("CampaignED", "OutroED")]
    [InlineData("CampaignLC", "OutroLC")]
    public void Winning_every_mission_reaches_every_chapter_and_the_victory_outro(string campaign, string outro)
    {
        if (!TryGame(out var game))
            return;
        var rt = CampaignRuntime.New(game.Fs, campaign);
        var s = rt.State;
        var played = new List<string>();
        var videos = new List<string>();
        var chapters = new SortedSet<int>();
        for (var guard = 0; guard < 100 && !s.HasEnded; guard++)
        {
            var next = s.AvailableMissions.FirstOrDefault();
            if (next == null)
                output.WriteLine($"stuck after {string.Join(" ", played)}: " + string.Join(" ", s.PlayableMissions.Select(m => $"{m.Level}[{m.Flags}:{(m.Enabled ? "E" : "")}{(m.Active ? "A" : "")}{m.State}]")) + $" choose={s.ChooseMissionEnabled}");
            Assert.NotNull(next);
            if (next!.Chapter > 0)
                chapters.Add(next.Chapter);
            var launch = rt.StartMission(next.Number);
            videos.AddRange(launch.Videos);
            var calls = Enumerable.Range(0, next.Next.Count).Select(i => (i, 1)).ToList();
            var report = rt.CompleteMission(new CampaignMissionOutcome { Won = true, Ticks = 30_000, NextMissionCalls = calls });
            videos.AddRange(report.Videos);
            played.Add(next.Level);
            Assert.Empty(rt.Faults);
        }

        output.WriteLine($"{campaign}: {played.Count} missions: {string.Join(" ", played)}");
        output.WriteLine($"videos: {string.Join(" ", videos)}; chapters {string.Join(",", chapters)}; end {s.Ending} {s.EndVideo} ({s.EndReason})");
        Assert.Equal(CampaignEnding.Won, s.Ending);
        Assert.Equal(outro, s.EndVideo);
        Assert.Equal(Enumerable.Range(1, 7), chapters);
        Assert.Equal(played.Count, played.Distinct().Count());
        // ED's mission 233 opens the UCS main base as a mission; the chapter only advances once it was played.
        Assert.Equal(campaign == "CampaignED", played.Contains("!baseUCS", StringComparer.OrdinalIgnoreCase));
        // Chapter videos: chapters 1, 3, 5 and 6 (flags 1, 4, 16, 32).
        Assert.Equal(4, videos.Count);
    }

    [Fact]
    public void Research_videos_and_campaign_texts_come_from_the_data()
    {
        if (!TryGame(out var game))
            return;
        // Engine-played news clips: each research topic's video (PAR) and the campaign start briefings (language.lan).
        var videos = game.Rules.Research.Where(r => r.Video.Length > 0).OrderBy(r => r.Video).ToList();
        foreach (var r in videos)
            output.WriteLine($"{r.Video,-8} {r.Name,-22} {r.Faction}");
        Assert.Contains(videos, r => r.Video.Equals("CS106", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(videos, r => r.Video.Equals("CS206", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(videos, r => r.Video.Equals("CS307", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("CR", game.Language.Get("translateBuildingSpaceStationFromMissionsShort"));
        Assert.False(string.IsNullOrWhiteSpace(game.Language.Get("translateRestartMissionMessage")));
    }

    // ------------------------------------------------------------------------------------------- missions (install)

    [Fact]
    public void Carry_over_reaches_the_mission_script_and_comes_back_in_the_outcome()
    {
        if (!TryGame(out var game))
            return;
        // Final UCS mission: asks for min(target − money sent to orbit, 100000) credits.
        var carry = new CampaignCarryOver
        {
            Campaign = "CampaignUCS", MissionNumber = 20, LocalPlayer = 1, MoneySentToOrbit = 960_000,
            Players =
            [
                new CampaignPlayerState
                {
                    Number = 1, Race = 1, Research = ["RES_UCS_USL2"], ScriptData = new() { [0] = 1_000_000, [5] = 12 },
                    ResearchPermissions = new(StringComparer.OrdinalIgnoreCase) { ["RES_UCS_BOMBER31"] = false },
                },
            ],
        };
        var (world, mission) = HeadlessLevel.Load(game.Fs, game.Rules, "!171");
        var rt = MissionRuntime.Create(world, game.Fs, mission, "!171", new MissionContext
        {
            Catalog = game.Catalog, Language = game.Language, Rules = game.Rules, CarryOver = carry, Campaign = "CampaignUCS",
        });
        var stats = new MissionStatistics(world, 1);
        for (var t = 0; t < 40 * SimWorld.TicksPerSecond && !rt.Ended; t++)
        {
            world.Step();
            stats.Observe();
            rt.Tick();
        }

        var goal = rt.Goals.Single(g => g.Id == 0);
        output.WriteLine(goal.Text);
        Assert.Contains("40000", goal.Text.Replace(".", "").Replace(",", "")); // 1,000,000 − 960,000
        Assert.Equal(12, world.Scripting.Player(1).GetScriptData(5));
        // Nothing is forbidden: !171's script forbids no building, and the base's own bans stay in the base.
        Assert.Empty(world.Scripting.Player(1).BuildingPermissions);
        Assert.True(world.Player(1).Research.Has(world.ResearchIdOf("RES_UCS_USL2")!.Value));

        rt.ForceEnd(won: true);
        Assert.True(rt.Outcome!.Won);
        var outcome = CampaignMissionOutcome.From(rt, stats);
        Assert.True(outcome.Won);
        Assert.Equal(rt.MissionTime, outcome.Ticks);
        var local = outcome.Players.Single(p => p.Number == 1);
        Assert.Contains("RES_UCS_USL2", local.Research);
        Assert.Equal(1_000_000, local.ScriptData[0]);
        Assert.False(local.ResearchPermissions["RES_UCS_BOMBER31"]);
        Assert.DoesNotContain(local.Research, r => r.EndsWith("_ONLY", StringComparison.Ordinal)); // mode gates are not carried
        Assert.All(rt.Goals.Where(g => g.Enabled), g => Assert.Equal(GoalState.Achieved, g.State));
    }

    [Fact]
    public void Forced_win_unlocks_the_registered_next_missions()
    {
        if (!TryGame(out var game))
            return;
        var (world, mission) = HeadlessLevel.Load(game.Fs, game.Rules, "!111");
        var rt = MissionRuntime.Create(world, game.Fs, mission, "!111", new MissionContext { Catalog = game.Catalog, Language = game.Language, Rules = game.Rules });
        for (var t = 0; t < 5 * SimWorld.TicksPerSecond; t++)
        {
            world.Step();
            rt.Tick();
        }

        rt.ForceEnd(won: true);
        Assert.Equal([(0, 1), (1, 1)], rt.NextMissionCalls);
        rt.ForceEnd(won: false); // already ended: no change
        Assert.True(rt.Outcome!.Won);
    }
}
