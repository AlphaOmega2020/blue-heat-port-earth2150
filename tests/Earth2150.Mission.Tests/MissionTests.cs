using Earth2150.Formats;
using Earth2150.Formats.Mis;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

public class MissionTests(ITestOutputHelper output)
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

    private (MissionRuntime Runtime, List<string> Log) Run(Install game, string level, int seconds, string? campaign = null)
    {
        var (world, mission) = HeadlessLevel.Load(game.Fs, game.Rules, level);
        var log = new List<string>();
        var runtime = MissionRuntime.Create(world, game.Fs, mission, level,
            new MissionContext { Catalog = game.Catalog, Campaign = campaign, Language = game.Language, Rules = game.Rules, Log = log.Add });
        for (var t = 0; t < seconds * SimWorld.TicksPerSecond && !runtime.Ended; t++)
        {
            world.Step();
            runtime.Tick();
        }

        return (runtime, log);
    }

    [Fact]
    public void Catalog_maps_campaign_levels_to_their_scripts()
    {
        if (!TryGame(out var game))
            return;
        foreach (var e in game.Catalog.Entries)
            output.WriteLine($"{e.LevelId,-14} {e.ScriptPath,-55} {e.Campaign,-14} mission {e.MissionNumber,2} local {e.LocalPlayer} flags {e.Flags}");
        Assert.Empty(game.Catalog.Warnings);

        var m111 = game.Catalog.Find("!111")!;
        Assert.Equal(@"Scripts\campaigns\Ucs\Missions\Mission111.eco", m111.ScriptPath, ignoreCase: true);
        Assert.Equal(1, m111.LocalPlayer);
        Assert.Equal(2, game.Catalog.Find("!211")!.LocalPlayer);
        Assert.Equal(3, game.Catalog.Find("!311")!.LocalPlayer);
        Assert.True(game.Catalog.Find("!baseUCS")!.IsBase);
        var ucsHome = game.Catalog.Find("!baseUCS", "CampaignUCS")!;
        Assert.EndsWith("UCSbaseUCSscript.eco", ucsHome.ScriptPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, ucsHome.LocalPlayer);
        Assert.Equal(3, game.Catalog.Find("!baseED", "CampaignLC")!.LocalPlayer);
        Assert.Equal(game.Catalog.Find("!111"), game.Catalog.Find("!111", "CampaignLC"));
        Assert.NotNull(game.Catalog.Find("!TutorialED"));
        Assert.Null(game.Catalog.Find("_Skirmish8"));
    }

    [Theory]
    [InlineData("!111")]
    [InlineData("!121")]
    [InlineData("!211")]
    [InlineData("!311")]
    [InlineData("!TutorialUCS")]
    [InlineData("!TutorialED")]
    [InlineData("!TutorialLC")]
    public void Campaign_mission_runs_ten_minutes_without_faults(string level)
    {
        if (!TryGame(out var game))
            return;
        var (runtime, log) = Run(game, level, 600);
        output.WriteLine(runtime.Report());
        foreach (var line in log)
            output.WriteLine("LOG " + line);

        Assert.True(runtime.HasScript);
        Assert.Empty(runtime.Faults);
        Assert.NotEmpty(runtime.Goals);
        Assert.Contains(runtime.Messages, m => m.Kind == MessageKind.Briefing && m.Text != m.TextId);
        // unknown natives are reported once each, with counts
        Assert.Equal(runtime.UnimplementedNatives.Count, log.Count(l => l.StartsWith("Mission native not implemented", StringComparison.Ordinal) || l.StartsWith("Mission: unknown", StringComparison.Ordinal)));
    }

    [Fact]
    public void Every_registered_campaign_level_runs_three_minutes_without_faults()
    {
        if (!TryGame(out var game))
            return;
        // Every registration, so the base worlds run once per campaign with that campaign's own script.
        var runs = game.Catalog.Registrations.Where(e => game.Fs.Exists($"Levels\\{e.LevelId}.mis"))
            .DistinctBy(e => e.ScriptPath, StringComparer.OrdinalIgnoreCase).ToList();
        var levels = runs.Select(e => e.LevelId).Distinct().ToList();
        var faults = new List<string>();
        var missing = new SortedDictionary<string, int>();
        foreach (var run in runs)
        {
            var (runtime, _) = Run(game, run.LevelId, 180, run.Campaign);
            Assert.Equal(run.ScriptPath, runtime.Script!.Name, ignoreCase: true);
            faults.AddRange(runtime.Faults.Select(f => $"{run.LevelId} ({run.Campaign}): {f}"));
            foreach (var (name, count) in runtime.UnimplementedNatives)
                missing[name] = missing.GetValueOrDefault(name) + count;
            output.WriteLine($"{run.LevelId,-14} {Path.GetFileName(run.ScriptPath),-22} goals {runtime.Goals.Count,2} ({runtime.Goals.Count(g => g.Enabled)} on)  messages {runtime.Messages.Count,3}  natives {runtime.NativeCalls.Count,3}  ended {runtime.Outcome?.ToString() ?? "-"}");
        }

        output.WriteLine($"{runs.Count} scripts on {levels.Count} levels; unimplemented across all: {string.Join(", ", missing.Select(kv => $"{kv.Key}×{kv.Value}"))}");
        foreach (var f in faults)
            output.WriteLine("FAULT " + f);
        Assert.True(levels.Count >= 80);
        Assert.Empty(faults);
    }

    [Fact]
    public void Host_covers_the_natives_imported_by_mission_scripts()
    {
        if (!TryGame(out var game))
            return;
        var registered = game.Catalog.Entries.Select(e => e.ScriptPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = Scripting.EcoLoader.List(game.Fs).Select(Scripting.EcoLoader.FromEntry).Where(f => f.Class == Scripting.ScriptClass.Mission).ToList();

        var missingInRegistered = Coverage("Registered campaign/tutorial/base scripts", all.Where(f => registered.Contains(f.Name)).ToList());
        Coverage("All mission-class scripts (incl. demos, unregistered missions, game types)", all);
        output.WriteLine("Host support table: " + string.Join(", ", MissionScriptHost.Support.GroupBy(kv => kv.Value).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}")));
        Assert.Empty(missingInRegistered);
    }

    private List<string> Coverage(string title, IReadOnlyList<Scripting.EcoFile> scripts)
    {
        var sites = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var helperSites = 0;
        foreach (var import in scripts.SelectMany(f => f.Imports))
        {
            var function = Scripting.NativeFunctions.Get(import.NativeId);
            if (function?.Form == Scripting.NativeForm.Helper)
            {
                helperSites++; // reference counting and serialization are handled by the VM itself
                continue;
            }

            var name = function?.Name ?? $"native{import.NativeId}";
            sites[name] = sites.GetValueOrDefault(name) + 1;
        }

        var groups = sites.GroupBy(kv => MissionScriptHost.SupportOf(kv.Key)).OrderBy(g => g.Key).ToList();
        output.WriteLine($"{title}: {scripts.Count} scripts import {sites.Count} distinct natives ({sites.Values.Sum()} call sites) plus {helperSites} VM helper sites");
        foreach (var g in groups)
            output.WriteLine($"  {g.Key} ({g.Count()} natives, {g.Sum(kv => kv.Value)} sites): {string.Join(", ", g.Select(kv => $"{kv.Key}×{kv.Value}"))}");
        return groups.Where(g => g.Key == NativeSupport.Missing).SelectMany(g => g.Select(kv => kv.Key)).ToList();
    }

    [Fact]
    public void Campaign_local_player_usually_owns_the_starting_forces()
    {
        if (!TryGame(out var game))
            return;
        var levels = game.Catalog.Entries.Where(e => !e.IsBase && game.Fs.Exists($"Levels\\{e.LevelId}.mis")).ToList();
        var withoutForces = new List<string>();
        foreach (var e in levels)
        {
            var mis = MisFile.Load(game.Fs, e.LevelId);
            var surface = mis.Objects.Count(o => o.Player == e.LocalPlayer && o.Layer == 0 && game.Rules.Find(o.Type)?.Category is ParCategory.Unit or ParCategory.Building);
            var underground = mis.Objects.Count(o => o.Player == e.LocalPlayer && o.Layer != 0);
            var mostUnits = mis.Players.Where(p => p.Active).OrderByDescending(p => mis.Objects.Count(o => o.Player == p.Index)).First().Index;
            output.WriteLine($"{e.LevelId,-14} local {e.LocalPlayer}: {surface} surface / {underground} underground entities; slot with most objects: {mostUnits}");
            if (surface == 0)
                withoutForces.Add($"{e.LevelId} ({underground} underground)");
        }

        output.WriteLine($"Levels where the local player has nothing on the surface: {string.Join(", ", withoutForces)}");
        Assert.True(withoutForces.Count < levels.Count / 4);
    }

    [Fact]
    public void Script_drives_goals_briefings_timers_and_the_end_of_the_mission()
    {
        var asm = new EcoAssembler { Commands = new (int, int)[10], Events = new int[22] };
        asm.States.Add(asm.Position);
        asm.Prologue()
            .MovEaxString("translateGoalTest").PushEax().MovEax(0).PushEax().PushEbx().CallNative(862) // RegisterGoal(0, ..)
            .MovEax(1).PushEax().MovEax(0).PushEax().PushEbx().CallNative(893)                          // EnableGoal(0, true)
            .MovEax(10).PushEax().MovEax(0).PushEax().PushEbx().CallNative(897)                         // SetTimer(0, 10)
            .MovEaxString("translateBriefingTest").PushEax().PushEbx().CallNative(733)                 // AddBriefing(..)
            .CallNative(399).CallNative(399)                                                            // GetCampaignTime(): not for missions
            .MovEax(1).MovMemberEax(0).MovEax(20).Epilogue();
        asm.States.Add(asm.Position);
        asm.Prologue().MovEax(1).MovMemberEax(0).MovEax(20).Epilogue();
        asm.Events[0] = asm.Position; // Timer0: SetGoalState(0, achieved); EndMission(true)
        asm.Prologue()
            .MovEax(1).PushEax().MovEax(0).PushEax().PushEbx().CallNative(892)
            .MovEax(1).PushEax().PushEbx().CallNative(896)
            .MovEax(1).Epilogue();
        var script = asm.Parse("synthetic.eco", 14);

        var world = new SimWorld(new NavGrid(16, 16), 1);
        var log = new List<string>();
        var runtime = MissionRuntime.Create(world, new MisFile(), "synthetic", script, new MissionContext { Log = log.Add });
        var goalEvents = 0;
        runtime.GoalsChanged += _ => goalEvents++;
        MissionOutcome? ended = null;
        runtime.MissionEnded += o => ended = o;
        for (var t = 0; t < 30; t++)
        {
            world.Step();
            runtime.Tick();
        }

        Assert.Empty(runtime.Faults);
        var goal = Assert.Single(runtime.Goals);
        Assert.True(goal.Enabled);
        Assert.Equal(GoalState.Achieved, goal.State);
        Assert.Equal(2, goalEvents);
        Assert.Equal("translateBriefingTest", Assert.Single(runtime.Messages).TextId);
        Assert.NotNull(ended);
        Assert.True(ended!.Won);
        Assert.Equal(10, ended.Tick);
        Assert.False(world.AutoVictory);
        Assert.Equal(2, runtime.UnimplementedNatives["GetCampaignTime"]);
        Assert.Single(log, l => l.Contains("GetCampaignTime", StringComparison.Ordinal));
    }

    [Fact]
    public void Script_spawns_units_counts_them_and_issues_orders()
    {
        // GetPlayer(2).CreateUnitEx(3, 4, 0, null, "UCSUSL1", "UCSWTCH1", null, null, null) then .GetNumberOfUnits()
        var asm = new EcoAssembler { DataSize = 16, Commands = new (int, int)[10], Events = new int[22] };
        asm.States.Add(asm.Position);
        asm.Prologue()
            .MovEax(2).PushEax().PushEbx().CallNative(894).MovMemberEax(8)                               // m_08 = GetPlayer(2)
            .MovEax(0).PushEax().PushEax().PushEax().MovEaxString("UCSWTCH1").PushEax().MovEaxString("UCSUSL1").PushEax()
            .MovEax(0).PushEax().PushEax().MovEax(4).PushEax().MovEax(3).PushEax().MovEaxMember(8).PushEax().CallNative(1136)
            .MovMemberEax(12)                                                                             // m_0C = unit
            .MovEax(9).PushEax().MovEax(9).PushEax().MovEax(9).PushEax().MovEaxMember(12).PushEax().CallNative(979) // m_0C.CommandMove(9, 9, 9)
            .MovEaxMember(8).PushEax().CallNative(461).PushEax().CallNative(7)                          // TraceD(m_08.GetNumberOfUnits())
            .MovEax(1).MovMemberEax(0).MovEax(20).Epilogue();
        asm.States.Add(asm.Position);
        asm.Prologue().MovEax(1).MovMemberEax(0).MovEax(20).Epilogue();
        var world = new SimWorld(new NavGrid(16, 16), 1);
        var log = new List<string>();
        var runtime = MissionRuntime.Create(world, new MisFile(), "synthetic", asm.Parse("spawn.eco", 14), new MissionContext { Log = log.Add });
        runtime.Tick();
        for (var t = 0; t < 200; t++)
        {
            world.Step();
            runtime.Tick();
        }

        Assert.Empty(runtime.Faults);
        var unit = Assert.Single(world.Units);
        Assert.Equal("UCSUSL1 # UCSWTCH1", unit.TypeId);
        Assert.Equal(2, unit.Owner);
        Assert.Equal((9, 9), unit.Position.Cell);
        Assert.Contains("TraceD: 1", log);
    }

    /// <summary>
    /// A script that creates a unit for player 2 at (3, 4) and gives it the orders <paramref name="orders"/> writes (each pushes its
    /// arguments, the unit from m_0C and calls the native); returns the world after 200 ticks.
    /// </summary>
    private static (SimWorld World, MissionRuntime Runtime) RunUnitOrders(Action<EcoAssembler> orders, Simulation.Units.UnitStats? stats = null)
    {
        var asm = new EcoAssembler { DataSize = 16, Commands = new (int, int)[10], Events = new int[22] };
        asm.States.Add(asm.Position);
        asm.Prologue()
            .MovEax(2).PushEax().PushEbx().CallNative(894).MovMemberEax(8)                               // m_08 = GetPlayer(2)
            .MovEax(0).PushEax().PushEax().PushEax().MovEaxString("UCSWTCH1").PushEax().MovEaxString("UCSUSL1").PushEax()
            .MovEax(0).PushEax().PushEax().MovEax(4).PushEax().MovEax(3).PushEax().MovEaxMember(8).PushEax().CallNative(1136)
            .MovMemberEax(12);                                                                            // m_0C = unit
        orders(asm);
        asm.MovEax(1).MovMemberEax(0).MovEax(20).Epilogue();
        asm.States.Add(asm.Position);
        asm.Prologue().MovEax(1).MovMemberEax(0).MovEax(20).Epilogue();
        var world = new SimWorld(new NavGrid(16, 16), 1);
        if (stats != null)
            world.StatsResolver = _ => stats; // the unit the script creates gets these stats
        var runtime = MissionRuntime.Create(world, new MisFile(), "synthetic", asm.Parse("orders.eco", 14), new MissionContext());
        runtime.Tick();
        for (var t = 0; t < 200; t++)
        {
            world.Step();
            runtime.Tick();
        }

        return (world, runtime);
    }

    /// <summary>
    /// A script that keeps player 2 in m_08 (state 0 runs <paramref name="setup"/> after that) and on every run of state 1
    /// writes what <paramref name="traces"/> traces; <paramref name="tick"/> runs before each of the <paramref name="ticks"/>
    /// world steps. Returns the runtime and the values of the last <paramref name="count"/> TraceD lines.
    /// </summary>
    private static (MissionRuntime Runtime, int[] Last) RunPlayerTraces(SimWorld world, Action<EcoAssembler> setup, Action<EcoAssembler> traces,
        int count, int ticks, Action<int>? tick = null)
    {
        var asm = new EcoAssembler { DataSize = 16, Commands = new (int, int)[10], Events = new int[22] };
        asm.States.Add(asm.Position);
        asm.Prologue().MovEax(2).PushEax().PushEbx().CallNative(894).MovMemberEax(8);                   // m_08 = GetPlayer(2)
        setup(asm);
        asm.MovEax(1).MovMemberEax(0).MovEax(20).Epilogue();
        asm.States.Add(asm.Position);
        asm.Prologue();
        traces(asm);
        asm.MovEax(1).MovMemberEax(0).MovEax(20).Epilogue();
        var log = new List<string>();
        var runtime = MissionRuntime.Create(world, new MisFile(), "synthetic", asm.Parse("player-traces.eco", 14), new MissionContext { Log = log.Add });
        runtime.Tick();
        for (var t = 0; t < ticks; t++)
        {
            tick?.Invoke(t);
            world.Step();
            runtime.Tick();
        }

        Assert.Empty(runtime.Faults);
        var values = log.Where(l => l.StartsWith("TraceD: ", StringComparison.Ordinal)).Select(l => int.Parse(l.AsSpan(8), System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.True(values.Count >= count, $"{values.Count} traces");
        return (runtime, values.Skip(values.Count - count).ToArray());
    }

    [Fact]
    public void IsPointLocated_remembers_a_block_once_explored()
    {
        // The original reads the player's explored mask of 4 x 4 blocks (Earth2150.exe 0x5880A0, word_767F70), not whether a
        // unit sees the point now: a scout of sight 2 at (20, 20) explores the block (20..23, 20..23) and is killed; the
        // block stays located, (23, 23) included though the scout never saw that cell; another block and the underground don't,
        // nor does a layer other than 0 and 1 at an explored point, nor a point off the map.
        var world = new SimWorld(new NavGrid(32, 32), 1)
        {
            StatsResolver = _ => new Simulation.Units.UnitStats { MaxHp = 100, Speed = Simulation.Math.Fix.FromInt(1), SightRadius = 2 },
        };
        var (_, last) = RunPlayerTraces(world,
            setup: asm => asm
                .MovEax(0).PushEax().PushEax().PushEax().MovEaxString("UCSWTCH1").PushEax().MovEaxString("UCSUSL1").PushEax()
                .MovEax(0).PushEax().PushEax().MovEax(20).PushEax().MovEax(20).PushEax().MovEaxMember(8).PushEax().CallNative(1136), // CreateUnitEx at (20, 20)
            traces: asm => asm
                .MovEax(0).PushEax().MovEax(23).PushEax().MovEax(23).PushEax().MovEaxMember(8).PushEax().CallNative(450).PushEax().CallNative(7)  // (23, 23, 0)
                .MovEax(0).PushEax().MovEax(28).PushEax().MovEax(28).PushEax().MovEaxMember(8).PushEax().CallNative(450).PushEax().CallNative(7)  // (28, 28, 0)
                .MovEax(1).PushEax().MovEax(20).PushEax().MovEax(20).PushEax().MovEaxMember(8).PushEax().CallNative(450).PushEax().CallNative(7)  // (20, 20, 1)
                .MovEax(2).PushEax().MovEax(20).PushEax().MovEax(20).PushEax().MovEaxMember(8).PushEax().CallNative(450).PushEax().CallNative(7)  // (20, 20, 2)
                .MovEax(0).PushEax().MovEax(200).PushEax().MovEax(200).PushEax().MovEaxMember(8).PushEax().CallNative(450).PushEax().CallNative(7), // (200, 200, 0)
            count: 5, ticks: 200,
            tick: t =>
            {
                if (t == 40)
                    Assert.True(world.ScriptKillUnit(Assert.Single(world.Units).Id));
            });

        Assert.DoesNotContain(world.Units, u => u.IsAlive);
        Assert.Equal(new[] { 1, 0, 0, 0, 0 }, last);
    }

    [Fact]
    public void IsPointLocated_reads_the_layer_a_unit_explored()
    {
        // The explored mask has a plane per layer (Earth2150.exe 0x5880A0, word_767F70): a unit underground at (20, 20)
        // locates the block there (layer 1) and leaves the same point on the surface (layer 0) unexplored.
        var world = new SimWorld(new NavGrid(32, 32), 1);
        world.SetUnderground(new NavGrid(32, 32));
        var scout = world.SpawnUnit("SCOUT", 2, Simulation.Math.FixVec2.CellCenter(20, 20), 0,
            new Simulation.Units.UnitStats { MaxHp = 100, SightRadius = 2 }, SimWorld.UndergroundLayer);
        var (_, last) = RunPlayerTraces(world,
            setup: _ => { },
            traces: asm => asm
                .MovEax(1).PushEax().MovEax(21).PushEax().MovEax(21).PushEax().MovEaxMember(8).PushEax().CallNative(450).PushEax().CallNative(7)  // (21, 21, 1)
                .MovEax(0).PushEax().MovEax(21).PushEax().MovEax(21).PushEax().MovEaxMember(8).PushEax().CallNative(450).PushEax().CallNative(7), // (21, 21, 0)
            count: 2, ticks: 200,
            tick: t =>
            {
                if (t == 40)
                    Assert.True(world.ScriptKillUnit(scout.Id)); // gone: the block stays located, as it does for an explored one
            });

        Assert.False(scout.IsAlive);
        Assert.Equal(new[] { 1, 0 }, last);
    }

    [Fact]
    public void GetMoneySentToBase_counts_shipped_credits_and_GetMoneyCollectedByNow_refined_ones()
    {
        // A world that ships to the home base (CampaignWorldLink): the LC mining refinery's credits go to its store for the
        // resource transporter, not to the player. GetMoneySentToBase is what left (Earth2150.exe 0x5869A0, player +364: the
        // refined loads and the "2000 ein" button's), GetMoneyCollectedByNow what was refined (0x586970; the original's player
        // +308 is all income, the port counts the refined credits only). A load (2000) is bigger than a container's credits,
        // so the store fills over several containers before a load leaves.
        (SimWorld World, Simulation.Units.Unit Refinery) Build()
        {
            var ore = new int[48 * 48];
            for (var y = 8; y <= 12; y++)
            {
                for (var x = 8; x <= 12; x++)
                    ore[y * 48 + x] = 100;
            }

            var built = new SimWorld(new NavGrid(48, 48), seed: 3, new Simulation.Economy.ResourceField(48, 48, ore)) { ShipsResources = true };
            built.SetMoney(2, 3000);
            var station = built.SpawnStructure("LCREF", 2, (10, 10), 0, new Simulation.Units.UnitStats
            {
                MaxHp = 1000, Speed = Simulation.Math.Fix.Zero,
                Structure = new Simulation.Units.StructureStats { Role = Simulation.Units.StructureRole.MiningRefinery, TicksPerContainer = 40, ShipsResources = true, ShipmentSize = 2000 },
            }, [(10, 10), (11, 10), (10, 11), (11, 11)]);
            return (built, station);
        }

        void Trace(EcoAssembler asm) => asm
            .MovEaxMember(8).PushEax().CallNative(441).PushEax().CallNative(7)  // TraceD(m_08.GetMoneySentToBase())
            .MovEaxMember(8).PushEax().CallNative(442).PushEax().CallNative(7); // TraceD(m_08.GetMoneyCollectedByNow())

        // While the store is below a load only the button's 2000 is sent; the refined credits are collected and wait in the store.
        var (early, earlyRefinery) = Build();
        var earlyCollected = 0;
        var (_, first) = RunPlayerTraces(early, setup: _ => { }, traces: Trace, count: 2, ticks: 150,
            tick: t =>
            {
                if (t == 1)
                    early.Issue(new ShipCreditsCommand(2, earlyRefinery.Id, 2000)); // "2000 ein"
                foreach (var e in early.Events)
                {
                    if (e is CreditsCollectedForShipment { Owner: 2 } c)
                        earlyCollected += c.Amount;
                }
            });
        Assert.InRange(earlyCollected, 1, 1999);
        Assert.Equal(earlyCollected, early.ShipStore(earlyRefinery.Id));
        Assert.Equal(new[] { 2000, earlyCollected }, first);

        // At the end the loads that left are the credits refined less what still waits in the store (read before the refinery dies).
        var (world, refinery) = Build();
        int collected = 0, store = 0;
        var (_, last) = RunPlayerTraces(world, setup: _ => { }, traces: Trace, count: 2, ticks: 900,
            tick: t =>
            {
                if (t == 1)
                    world.Issue(new ShipCreditsCommand(2, refinery.Id, 2000)); // "2000 ein"
                if (t == 700)
                {
                    store = world.ShipStore(refinery.Id);
                    world.ScriptKillUnit(refinery.Id); // the totals stand still for the last traces
                }

                foreach (var e in world.Events)
                {
                    if (e is CreditsCollectedForShipment { Owner: 2 } c)
                        collected += c.Amount;
                    else if (e is CreditsEarned { Owner: 2 })
                        Assert.Fail("a shipping refinery does not pay the player");
                }
            });

        Assert.True(collected > 2000, $"refined {collected}");
        Assert.Equal(collected, last[1]);
        Assert.Equal(2000 + collected - store, last[0]);
        Assert.Equal(0, (last[0] - 2000) % 2000);
        Assert.Equal(1000, world.Player(2).Money);
    }

    [Fact]
    public void GetMoneySentToBase_stands_in_with_the_refined_credits_in_a_world_that_does_not_ship()
    {
        // No home base alongside (a direct start): the refinery pays the player, and natives 441 and 442 both answer the refined credits.
        var ore = new int[48 * 48];
        for (var y = 8; y <= 12; y++)
        {
            for (var x = 8; x <= 12; x++)
                ore[y * 48 + x] = 100;
        }

        var world = new SimWorld(new NavGrid(48, 48), seed: 3, new Simulation.Economy.ResourceField(48, 48, ore));
        var refinery = world.SpawnStructure("LCREF", 2, (10, 10), 0, new Simulation.Units.UnitStats
        {
            MaxHp = 1000, Speed = Simulation.Math.Fix.Zero,
            Structure = new Simulation.Units.StructureStats { Role = Simulation.Units.StructureRole.MiningRefinery, TicksPerContainer = 40 },
        }, [(10, 10), (11, 10), (10, 11), (11, 11)]);
        var earned = 0;
        var (_, last) = RunPlayerTraces(world,
            setup: _ => { },
            traces: asm => asm
                .MovEaxMember(8).PushEax().CallNative(441).PushEax().CallNative(7)  // TraceD(m_08.GetMoneySentToBase())
                .MovEaxMember(8).PushEax().CallNative(442).PushEax().CallNative(7), // TraceD(m_08.GetMoneyCollectedByNow())
            count: 2, ticks: 400,
            tick: t =>
            {
                if (t == 300)
                    world.ScriptKillUnit(refinery.Id); // the totals stand still for the last traces
                foreach (var e in world.Events)
                {
                    if (e is CreditsEarned { Owner: 2 } c)
                        earned += c.Amount;
                }
            });

        Assert.True(earned > 0, $"refined {earned}");
        Assert.Equal(earned, world.Player(2).Money);
        Assert.Equal(new[] { earned, earned }, last);
    }

    [Fact]
    public void CommandSetHarvestPoint_on_a_unit_that_does_not_dig_moves_it_there()
    {
        // m_0C.CommandSetHarvestPoint(9, 9, 9): only digging harvesters take it as their point (SimWorld.Routes); others move.
        var (world, runtime) = RunUnitOrders(asm => asm.MovEax(9).PushEax().MovEax(9).PushEax().MovEax(9).PushEax().MovEaxMember(12).PushEax().CallNative(1210));
        Assert.Empty(runtime.Faults);
        Assert.Equal((9, 9), Assert.Single(world.Units).Position.Cell);
    }

    [Fact]
    public void CommandLand_on_a_unit_that_cannot_land_stops_it()
    {
        // m_0C.CommandMove(12, 12, 9) then m_0C.CommandLand(): only combat aircraft and supply transporters land (SimWorld.CanLand); others stop.
        var (world, runtime) = RunUnitOrders(asm => asm
            .MovEax(9).PushEax().MovEax(12).PushEax().MovEax(12).PushEax().MovEaxMember(12).PushEax().CallNative(979)
            .MovEaxMember(12).PushEax().CallNative(1217));
        Assert.Empty(runtime.Faults);
        var unit = Assert.Single(world.Units);
        Assert.Equal((3, 4), unit.Position.Cell);
        Assert.Equal(Simulation.Units.UnitOrder.Idle, unit.Order);
    }

    [Fact]
    public void CommandSetHarvestPoint_on_a_digging_harvester_sets_its_point()
    {
        // The same call as above on a unit with a dig harvest mode becomes its harvest point (SetHarvestPointCommand, SimWorld.Routes).
        var digger = new Simulation.Units.UnitStats
        {
            MaxHp = 100, Speed = Simulation.Math.Fix.FromInt(2), Harvest = new Simulation.Units.HarvestStats { Mode = Simulation.Units.HarvestMode.Dig },
        };
        var (world, runtime) = RunUnitOrders(asm => asm.MovEax(9).PushEax().MovEax(9).PushEax().MovEax(9).PushEax().MovEaxMember(12).PushEax().CallNative(1210), digger);
        Assert.Empty(runtime.Faults);
        var unit = Assert.Single(world.Units);
        Assert.True(unit.RouteSet);
        Assert.Equal((9, 9), unit.HarvestPoint); // a plain move would leave both unset
    }

    [Fact]
    public void CommandLand_on_a_combat_aircraft_lands_it()
    {
        // A combat aircraft takes the landing order instead of stopping (LandCommand, SimWorld.Landing).
        var heli = new Simulation.Units.UnitStats
        {
            MaxHp = 100, Speed = Simulation.Math.Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air, TurnRate = 65536, SightRadius = 10,
            Weapons = [new Simulation.Units.WeaponStats { Id = "ROCKETS", Range = Simulation.Math.Fix.FromInt(6), Damage = 10 }],
        };
        var (world, runtime) = RunUnitOrders(asm => asm.MovEaxMember(12).PushEax().CallNative(1217), heli);
        Assert.Empty(runtime.Faults);
        var unit = Assert.Single(world.Units);
        Assert.True(unit.IsGrounded, $"phase {unit.AirPhase}");
        Assert.Equal((3, 4), unit.Position.Cell);
    }
}
