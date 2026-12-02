using Earth2150.Formats;
using Earth2150.Formats.Mis;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Earth2150.Menu;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The original's game types (Scripts\Gametypes, Update001.wd): the setup options generated from their Combo commands,
/// the RemoveUnits/RemoveResources answers, and each game type's win condition played on a headless skirmish level
/// with the original scripts (Victory/Defeat per player through SimWorld.DeclareOutcome). Needs the installation.
/// </summary>
public class GameTypeTests(ITestOutputHelper output)
{
    private sealed record Install(GameFileSystem Fs, ParDatabase Rules, LanguageFile Language);

    private static readonly Lazy<Install?> Game = new(() =>
    {
        var dir = GameInstall.Find();
        if (dir == null)
            return null;
        var fs = GameFileSystem.Mount(dir);
        return new Install(fs, ParDatabase.Load(fs), LanguageFile.Load(fs));
    });

    private bool TryGame(out Install game)
    {
        game = Game.Value!;
        if (game != null)
            return true;
        output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
        return false;
    }

    private sealed class Session(SimWorld world, MisFile mission, MissionRuntime runtime, int a, int b)
    {
        public SimWorld World { get; } = world;
        public MisFile Mission { get; } = mission;
        public MissionRuntime Runtime { get; } = runtime;
        public int A { get; } = a;
        public int B { get; } = b;
        public List<SimEvent> Events { get; } = [];

        public void Step(int ticks = 1)
        {
            for (var t = 0; t < ticks; t++)
            {
                World.Step();
                Events.AddRange(World.Events);
                Runtime.Tick();
            }
        }

        public bool StepUntil(Func<bool> done, int maxTicks)
        {
            for (var t = 0; t < maxTicks && !done(); t++)
                Step();
            return done();
        }

        public bool Won(int player) => Events.Any(e => e is PlayerWon w && w.Player == player);
        public bool Lost(int player) => Events.Any(e => e is PlayerDefeated d && d.Player == player);
        public List<Unit> Of(int player) => World.Units.Where(u => u.IsAlive && u.Owner == player).OrderBy(u => u.Id).ToList();
    }

    /// <summary>
    /// A game type on a skirmish map for its first two start positions (ED against UCS unless <paramref name="races"/>
    /// says otherwise), after its first tick unless <paramref name="firstTick"/> is false.
    /// </summary>
    private Session Start(Install game, string type, int[]? options = null, string level = "_Skirmish27", (int A, int B)? races = null,
        bool firstTick = true)
    {
        var (world, mission) = HeadlessLevel.Load(game.Fs, game.Rules, level);
        var players = mission.Players.Where(p => p.Active).Select(p => p.Index).Take(2).ToList();
        foreach (var other in mission.Players.Where(p => p.Active && !players.Contains(p.Index)))
        {
            foreach (var u in world.Units.Where(u => u.Owner == other.Index).Select(u => u.Id).ToList())
                world.ScriptRemoveUnit(u);
        }

        var runtime = MissionRuntime.Create(world, game.Fs, mission, level, new MissionContext
        {
            Rules = game.Rules, Language = game.Language, LocalPlayer = players[0], GameType = type, GameTypeOptions = options,
            Players = players, PlayerRaces = new Dictionary<int, int> { [players[0]] = races?.A ?? 2, [players[1]] = races?.B ?? 1 },
            Log = output.WriteLine,
        });
        Assert.True(runtime.IsGameType, $"{type} not found");
        var session = new Session(world, mission, runtime, players[0], players[1]);
        if (firstTick)
            session.Step();
        return session;
    }

    [Fact]
    public void Catalog_lists_the_single_player_and_multiplayer_game_types()
    {
        if (!TryGame(out var game))
            return;
        Assert.Equal(["Single\\DestroyEnemyStructures", "Single\\HarvestAndKill", "Single\\UncleSam"],
            GameTypeCatalog.Skirmish(game.Fs).Select(t => t.Name).ToArray());
        Assert.Equal(["Arena", "CaptureTheFlag", "DestroyEnemyStructures", "EarnMoney", "HarvestAndKill", "UncleSam"],
            GameTypeCatalog.Multiplayer(game.Fs).Select(t => t.Name).ToArray());
        var kill = GameTypeCatalog.Find(game.Fs, GameTypeCatalog.DefaultSkirmish)!;
        Assert.Equal("translateGameTypeHarvestAndKill", kill.NameId);
        Assert.True(kill.IsSingle);
        Assert.Same(kill, GameTypeCatalog.Find(game.Fs, "single/harvestandkill"));
    }

    [Fact]
    public void Options_are_generated_from_the_combo_labels_with_the_scripts_defaults()
    {
        if (!TryGame(out var game))
            return;
        var kill = GameTypeCatalog.Find(game.Fs, "Single\\HarvestAndKill")!;
        Assert.Equal(["translateGameMenuStartingMoney", "translateGameMenuTimeLimit", "translateGameMenuResources", "translateGameMenuStartingUnits",
            "translateGameMenuUnitsLimit", "translateGameMenuAlliedVictory"], kill.Options.Select(o => o.TitleId).ToArray());
        Assert.Equal([4, 6, 4, 2, 5, 2], kill.Options.Select(o => o.Count).ToArray());
        Assert.Equal("translateScript20000CR", kill.Options[0].ItemIds[0]);
        Assert.Equal("translateGameMenuStartingUnitsBuilderOnly", kill.Options[3].ItemIds[1]);
        // command Initialize: 20000 CR, normal resources, builder only, 20000 CR unit limit, allied victory.
        Assert.Equal([0, 0, 1, 1, 2, 1], kill.Defaults.ToArray());

        var destroy = GameTypeCatalog.Find(game.Fs, "Single\\DestroyEnemyStructures")!;
        Assert.Equal(["translateScriptGainingMoney", "translateScriptVictoryCondition", "translateScriptResearchTime", "translateScriptAvailableResearches",
            "translateGameMenuUnitsLimit", "translateGameMenuAlliedVictory"], destroy.Options.Select(o => o.TitleId).ToArray());
        Assert.Equal([0, 0, 0, 0, 2, 1], destroy.Defaults.ToArray());

        // Uncle Sam has no Uninitialize; its Initialize sets the cash rate to 5000 CR every minute.
        var sam = GameTypeCatalog.Find(game.Fs, "Single\\UncleSam")!;
        Assert.Equal([0, 2, 0, 1, 2, 1], sam.Defaults.ToArray());

        // Arena's three combos (tech level, 1-3 starting units, time limit).
        var arena = GameTypeCatalog.Find(game.Fs, "Arena")!;
        Assert.Equal([1, 2, 3], arena.Options.Select(o => o.Number).ToArray());
        Assert.Equal(["translateGameMenuTechLevel", "translateGameMenuStartingUnits", "translateGameMenuTimeLimit"], arena.Options.Select(o => o.TitleId).ToArray());
        Assert.Equal([0, 1, 0], arena.Defaults.ToArray());
    }

    [Fact]
    public void Choices_are_read_back_from_the_script_so_linked_combos_follow()
    {
        if (!TryGame(out var game))
            return;
        // MoneyMoneyMoney: the credits to win never drop below the start credits (Combo1/Combo2 adjust each other).
        var money = GameTypeCatalog.Find(game.Fs, "EarnMoney")!;
        Assert.Equal("translateGameMenuMoneyToGain", money.Options[1].TitleId);
        var start = money.With(null, 1, 2);           // 40,000 CR to start ...
        Assert.Equal(2, start[0]);
        Assert.True(start[1] >= 2, $"to win {start[1]}"); // ... and at least 50,000 to win (index 2)
        var lower = money.With(start, 2, 0);           // 25,000 to win ...
        Assert.Equal([0, 0], lower.Take(2).ToArray()); // ... takes the start credits down to 20,000
        Assert.Equal(lower, money.Normalize(lower));
        // Out of range values are clamped.
        Assert.Equal(money.Options.Select(o => o.Count - 1).ToArray(), money.Normalize(Enumerable.Repeat(99, 6).ToArray()));
    }

    [Fact]
    public void Remove_units_and_resources_answers_follow_the_scripts()
    {
        if (!TryGame(out var game))
            return;
        GameType Type(string name) => GameTypeCatalog.Find(game.Fs, name)!;
        Assert.Equal((true, false), Type("Single\\HarvestAndKill").Removals(null));          // builder only (default)
        Assert.Equal((false, false), Type("Single\\HarvestAndKill").Removals([0, 0, 1, 0, 2, 1])); // the map's units
        Assert.Equal((true, false), Type("Single\\DestroyEnemyStructures").Removals(null));    // mine for money
        Assert.Equal((true, true), Type("Single\\DestroyEnemyStructures").Removals([2, 0, 0, 0, 2, 1])); // 5000 CR/min
        Assert.Equal((true, true), Type("Single\\UncleSam").Removals(null));
        Assert.Equal((true, true), Type("Arena").Removals(null));
    }

    [Fact]
    public void Kill_em_all_ends_when_one_side_is_left()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "Single\\HarvestAndKill");
        // Builder only: the level's units are gone, each player has its default unit and the script's money.
        Assert.Equal("EDUBU1", Assert.Single(s.Of(s.A)).TypeId);
        Assert.Equal("UCSUBU1", Assert.Single(s.Of(s.B)).TypeId);
        Assert.Equal(20000, s.World.Player(s.A).Money);
        Assert.Equal(SimWorld.DefaultResourcesPerContainer, s.World.ResourcesPerContainer);

        foreach (var u in s.Of(s.B))
            s.World.ScriptKillUnit(u.Id);
        // Nobody is checked during the first minute (Timer1 at 1200 ticks turns the check on, Timer0 every 100).
        s.Step(1000);
        Assert.False(s.Lost(s.B));
        Assert.True(s.StepUntil(() => s.Won(s.A), 400));
        Assert.True(s.Lost(s.B));
        Assert.Equal([s.A], s.World.Winners);
        Assert.False(s.Runtime.Ended); // the script goes on (network games: for everyone)
    }

    [Fact]
    public void Builder_only_start_gives_an_LC_player_its_probe_on_the_first_tick()
    {
        if (!TryGame(out var game))
            return;
        // LC against ED. While the game is set up (and the interface is built) the players own nothing; the game type's
        // script gives each its default unit on the first tick, LC its probe with a detector (Earth2150.exe 0x5895B0).
        var s = Start(game, "Single\\HarvestAndKill", races: (3, 2), firstTick: false);
        Assert.Empty(s.Of(s.A));
        Assert.Empty(s.Of(s.B));
        s.Step();
        Assert.Equal("LCUOB1 # LCSOB1", Assert.Single(s.Of(s.A)).TypeId);
        Assert.Equal("EDUBU1", Assert.Single(s.Of(s.B)).TypeId);
    }

    [Fact]
    public void Kill_em_all_time_limit_defeats_everybody_and_resources_set_the_ore_per_container()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "Single\\HarvestAndKill", [0, 1, 0, 1, 0, 1]); // 15 minutes, "wenig" resources
        Assert.Equal(16, s.World.ResourcesPerContainer);
        Assert.Equal(2 * SimWorld.OrePerContainer, s.World.OreTakenPerContainer);
        Assert.True(s.StepUntil(() => s.Lost(s.A) && s.Lost(s.B), 15 * 60 * 20 + 1300));
        Assert.Empty(s.World.Winners);
        Assert.Empty(s.Of(s.A)); // KillArea over the whole map
    }

    [Fact]
    public void Destroy_enemy_structures_power_plants_research_time_and_money_by_the_minute()
    {
        if (!TryGame(out var game))
            return;
        // 5000 CR/min, power plants, research 4x faster, all research.
        var s = Start(game, "Single\\DestroyEnemyStructures", [2, 2, 2, 0, 2, 1]);
        Assert.Equal(4, s.World.ResearchTimeDivider);
        Assert.Equal(2, s.World.ResourcesPerContainer);
        Assert.Equal(0, s.World.Resources.Total); // RemoveResources: money comes by the minute
        Assert.Equal(25000, s.World.Player(s.A).Money);
        Assert.False(s.World.Scripting.Player(s.A).IsBuildingEnabled("EDBMI"));

        Unit Plant(int player, int x, int y)
        {
            var type = player == s.A ? "EDBPP" : "UCSBPP";
            return s.World.SpawnStructure(type, player, (x, y), 0, s.World.StatsResolver!(type), [(x, y)]);
        }

        var (ax, ay) = s.Of(s.A)[0].Position.Cell;
        var (bx, by) = s.Of(s.B)[0].Position.Cell;
        Plant(s.A, ax + 3, ay);
        var plant = Plant(s.B, bx + 3, by);
        s.Step(250); // Timer0 (every 100) marks both as having had a power plant
        Assert.False(s.Lost(s.B));
        s.World.ScriptKillUnit(plant.Id);
        Assert.True(s.StepUntil(() => s.Won(s.A), 150));
        Assert.True(s.Lost(s.B));
        Assert.Empty(s.Of(s.B)); // its builder too (KillArea)
        // Timer2 (every minute) pays 5000 CR to the players still in the game.
        var money = s.World.Player(s.A).Money;
        s.Step(1200);
        Assert.Equal(money + 5000, s.World.Player(s.A).Money);
    }

    [Fact]
    public void Uncle_sam_pays_every_minute_and_ends_like_kill_em_all()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "Single\\UncleSam");
        Assert.Equal(10000, s.World.Player(s.A).Money);
        Assert.Equal(0, s.World.Resources.Total);
        s.Step(1200);
        Assert.Equal(15000, s.World.Player(s.A).Money);
        foreach (var u in s.Of(s.A))
            s.World.ScriptKillUnit(u.Id);
        Assert.True(s.StepUntil(() => s.Won(s.B), 300));
        Assert.True(s.Lost(s.A));
    }

    [Fact]
    public void Money_money_money_is_won_with_the_credits_to_win()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "EarnMoney");
        Assert.Equal(20000, s.World.Player(s.B).Money);
        s.World.SetMoney(s.B, 25000);
        Assert.True(s.StepUntil(() => s.Won(s.B), 150));
        Assert.True(s.Lost(s.A));
        Assert.Empty(s.Of(s.A));
    }

    /// <summary>
    /// Gifts to allies (Simulation SimWorld.Diplomacy): Arena calls SetAllowGiveUnits(0) for every player and
    /// MoneyMoneyMoney SetAllowGiveMoney(0); the other game types leave both allowed (the engine's default).
    /// </summary>
    [Fact]
    public void Arena_forbids_giving_units_money_money_money_giving_credits_the_others_neither()
    {
        if (!TryGame(out var game))
            return;
        foreach (var (type, units, money) in new[] { ("Arena", false, true), ("EarnMoney", true, false), ("HarvestAndKill", true, true), ("Single\\UncleSam", true, true) })
        {
            var s = Start(game, type, type == "Arena" ? [0, 0, 1] : null);
            foreach (var player in new[] { s.A, s.B })
            {
                Assert.Equal(units, s.World.AllowsGivingUnits(player));
                Assert.Equal(money, s.World.AllowsGivingMoney(player));
            }

            // Allied, the gift goes through only where the game type allows it.
            s.World.Issue(new RequestAllianceCommand(s.A, s.B));
            s.Step();
            s.World.Issue(new AnswerAllianceCommand(s.B, s.A, Accept: true));
            s.Step();
            Assert.True(s.World.AreAllied(s.A, s.B), type);
            s.World.SetMoney(s.A, 3000);
            var before = s.World.Player(s.B).Money;
            var unit = s.Of(s.A).First(u => s.World.IsGiftable(u));
            s.World.Issue(new GiveMoneyCommand(s.A, s.B, 1000));
            s.World.Issue(new GiveUnitsCommand(s.A, s.B, [unit.Id]));
            s.Step();
            Assert.Equal(money ? before + 1000 : before, s.World.Player(s.B).Money);
            Assert.Equal(units ? s.B : s.A, unit.Owner);
        }
    }

    [Fact]
    public void Arena_respawns_units_keeps_the_players_in_and_the_time_limit_crowns_the_best_score()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "Arena", [0, 0, 1]); // low tech, one unit, 15 minutes
        Assert.Equal(0, s.World.Player(s.A).Money);
        Assert.Single(s.Of(s.A));
        // Ten artefacts around each start point: ammunition, energy, repair (three each) and the surface map.
        var startA = s.Mission.Players.First(p => p.Index == s.A);
        Assert.Equal(10, s.World.Artefacts.Count(a => Math.Abs(a.X - startA.StartX) <= 1 && a.Y - startA.StartY is >= -1 and <= 2));
        Assert.Contains(s.World.Artefacts, a => a.Type == "NEAAMMO" && (a.Stats.Effects & ArtefactEffects.RegenerateExternalAmmo) != 0 && a.Stats.RespawnTime == 6000);

        // All of B's units gone: B stays in the game and gets new ones (IsAlive is the player's flag, not its units).
        foreach (var u in s.Of(s.B))
            s.World.ScriptKillUnit(u.Id);
        Assert.True(s.StepUntil(() => s.Of(s.B).Count > 0, 100));
        Assert.False(s.Lost(s.B));

        s.World.Scripting.Player(s.A).SetScriptData(0, 3); // three kills
        Assert.True(s.StepUntil(() => s.Won(s.A), 15 * 60 * 20 + 1300));
        Assert.True(s.Lost(s.B));
    }

    [Fact]
    public void Capture_the_flag_a_unit_on_the_enemy_flag_defeats_its_owner()
    {
        if (!TryGame(out var game))
            return;
        var s = Start(game, "CaptureTheFlag");
        var flagA = s.World.Artefacts.Single(a => a.Number == s.A);
        Assert.Equal("NEABANNERED", flagA.Type);
        Assert.Equal(s.A, flagA.Player);
        Assert.True((flagA.Stats.Effects & ArtefactEffects.Special) != 0);
        var raider = s.Of(s.B)[0];
        s.World.Issue(new MoveCommand(s.B, [raider.Id], flagA.X, flagA.Y));
        Assert.True(s.StepUntil(() => s.Lost(s.A), 20000), "the raider reaches the flag");
        Assert.True(s.StepUntil(() => s.Won(s.B), 400));
    }

    [Fact]
    public void Setup_text_carries_the_game_type_and_its_choices()
    {
        var settings = new SkirmishSettings("_Skirmish8", 1, [new SkirmishSlot(1, SlotController.Human, ParFaction.ED, 1, 0, AI.AiDifficulty.Normal)], 20000)
        {
            GameType = "Single\\HarvestAndKill", GameOptions = [1, 2, 3, 0, 4, 1],
        };
        var text = settings.Serialize();
        Assert.Contains("type=Single/HarvestAndKill", text);
        Assert.Contains("opts=1,2,3,0,4,1", text);
        Assert.True(SkirmishSettings.TryParse(text, out var parsed));
        Assert.Equal("Single\\HarvestAndKill", parsed.GameType);
        Assert.Equal([1, 2, 3, 0, 4, 1], parsed.GameOptions);
        Assert.True(SkirmishSettings.TryParse("_Skirmish8;money=20000;p1=human/ED/1/0", out var legacy));
        Assert.Null(legacy.GameType);
    }

    [Fact]
    public void Setup_text_carries_a_network_games_length_of_day()
    {
        var settings = new SkirmishSettings("_Skirmish8", 1, [new SkirmishSlot(1, SlotController.Human, ParFaction.ED, 1, 0, AI.AiDifficulty.Normal)], 20000)
        {
            DayLengthTicks = 28800,
        };
        var text = settings.Serialize();
        Assert.Contains("daylength=28800", text);
        Assert.True(SkirmishSettings.TryParse(text, out var parsed));
        Assert.Equal(28800, parsed.DayLengthTicks);
        // The day/night cycle off: a stopped clock.
        Assert.True(SkirmishSettings.TryParse("_Skirmish8;money=20000;p1=human/ED/1/0;daylength=0", out var stopped));
        Assert.Equal(0, stopped.DayLengthTicks);
        Assert.True(SkirmishSettings.TryParse("_Skirmish8;money=20000;p1=human/ED/1/0", out var legacy));
        Assert.Null(legacy.DayLengthTicks);
        Assert.False(SkirmishSettings.TryParse("_Skirmish8;money=20000;p1=human/ED/1/0;daylength=-1", out _));
        Assert.False(SkirmishSettings.TryParse("_Skirmish8;money=20000;p1=human/ED/1/0;daylength=x", out _));
        // Only a length the world plays (SimWorld.SetDayLength clamps the rest): 0, or one minute to four hours.
        Assert.True(SkirmishSettings.TryParse("_Skirmish8;money=20000;p1=human/ED/1/0;daylength=1200", out var shortest));
        Assert.Equal(SimWorld.MinDayLengthTicks, shortest.DayLengthTicks);
        Assert.True(SkirmishSettings.TryParse("_Skirmish8;money=20000;p1=human/ED/1/0;daylength=288000", out var longest));
        Assert.Equal(SimWorld.MaxDayLengthTicks, longest.DayLengthTicks);
        Assert.False(SkirmishSettings.TryParse("_Skirmish8;money=20000;p1=human/ED/1/0;daylength=1199", out _));
        Assert.False(SkirmishSettings.TryParse("_Skirmish8;money=20000;p1=human/ED/1/0;daylength=1", out _));
        Assert.False(SkirmishSettings.TryParse("_Skirmish8;money=20000;p1=human/ED/1/0;daylength=288001", out _));
    }
}
