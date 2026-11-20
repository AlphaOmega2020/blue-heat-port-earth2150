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
