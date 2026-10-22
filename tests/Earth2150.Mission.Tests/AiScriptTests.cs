using Earth2150.AI;
using Earth2150.Formats;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Scripting;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The original computer-player configuration scripts (<c>Scripts\AIPlayers\*.eco</c>) run through the interpreter
/// (<see cref="AiPlayerScript"/>) and configure the native AI (<see cref="AiDirectives"/>, read through
/// game/src/AI/AiPlatoons.cs, linked): which script a skirmish level uses, platoons, Hard's attack frequency loop, Easy's feature
/// bits, the multiplayer scripts' money top-up and unit limit, Expert's research, LoadScript order in missions, and the
/// computer players' seed. Needs the original installation (skipped without it).
/// </summary>
public class AiScriptTests(ITestOutputHelper output)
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

    private Install? Require()
    {
        if (Game.Value == null)
            output.WriteLine("SKIPPED: no Earth 2150 installation found (set EARTH2150_DIR).");
        return Game.Value;
    }

    /// <summary>A bare world with one player (no level needed for the configuration scripts).</summary>
    private static SimWorld EmptyWorld(int money)
    {
        var world = new SimWorld(new NavGrid(32, 32), seed: 2150);
        world.SetMoney(0, money);
        return world;
    }

    /// <summary>Starts a skirmish script for player 0 and steps it <paramref name="ticks"/> world ticks.</summary>
    private static (SimWorld World, AiPlayerScript Script) Run(GameFileSystem fs, string name, int ticks, int money = 20000, int race = 2)
    {
        var world = EmptyWorld(money);
        var script = AiPlayerScript.StartSkirmish(fs, world, 0, race, name) ?? throw new InvalidOperationException($"no script {name}");
        for (var t = 0; t < ticks; t++)
            script.Tick();
        Assert.Null(script.Fault);
        return (world, script);
    }

    private static AiDirectives Ai(SimWorld world, int player = 0) => world.Scripting.Player(player).Ai;

    [Fact]
    public void Skirmish_levels_run_the_lobby_scripts()
    {
        Assert.Equal("Easy", AiProfile.SkirmishScript(AiDifficulty.Easy));
        Assert.Equal("medium", AiProfile.SkirmishScript(AiDifficulty.Normal));
        Assert.Equal("hard", AiProfile.SkirmishScript(AiDifficulty.Hard));
        Assert.Equal("Expert", AiProfile.SkirmishScript(AiDifficulty.Expert));
        foreach (var level in Enum.GetValues<AiDifficulty>())
            Assert.Equal(level, AiProfile.ForScript(AiProfile.SkirmishScript(level)));
        Assert.Equal("Scripts\\AIPlayers\\hard.eco", AiPlayerScript.PathOf("hard"));
        Assert.Equal("Scripts\\AIPlayers\\single\\singleEasy.eco", AiPlayerScript.PathOf("single\\singleEasy"));

        if (Require() is not { } game)
            return;
        // The original's setup lists AIPlayers\*.eco (not recursive): the four player-class scripts at the top level.
        var top = game.Fs.List(AiPlayerScript.Folder, ".eco")
            .Where(e => !e.Name[AiPlayerScript.Folder.Length..].Contains('\\'))
            .ToList();
        output.WriteLine(string.Join(", ", top.Select(e => $"{e.Name} ({e.TranslationId}, type {e.ResourceType})")));
        Assert.Equal(new[] { "easy", "expert", "hard", "medium" },
            top.Select(e => Path.GetFileNameWithoutExtension(e.Name).ToLowerInvariant()).Order(StringComparer.Ordinal));
        Assert.All(top, e => Assert.Equal(13, e.ResourceType)); // script class "player"
        foreach (var level in Enum.GetValues<AiDifficulty>())
            Assert.Contains(top, e => string.Equals(e.Name, AiPlayerScript.PathOf(AiProfile.SkirmishScript(level)), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Easy_turns_off_rush_and_cannon_upgrades_but_keeps_research()
    {
        if (Require() is not { } game)
            return;
        foreach (var name in new[] { "Easy", "single\\singleEasy" })
        {
            var (world, _) = Run(game.Fs, name, 0);
            var ai = Ai(world);
            Assert.True(ai.Enabled);
            Assert.Equal(name, ai.Script);
            Assert.False(ai.Has(AiFeatures.Rush), name);
            Assert.False(ai.Has(AiFeatures.UpgradeCannons), name);
            Assert.True(ai.Has(AiFeatures.ControlResearches), name);
            Assert.True(ai.Has(AiFeatures.BuildResearchBuildings), name);
            Assert.True(ai.Has(AiFeatures.Enabled | AiFeatures.ControlOffense | AiFeatures.ControlDefense), name);
        }

        // The multiplayer Easy and Medium also leave out the mass-destruction weapon; Hard rushes, Medium does not.
        Assert.False(Ai(Run(game.Fs, "Easy", 0).World).Has(AiFeatures.BuildSuperAttack));
        Assert.False(Ai(Run(game.Fs, "medium", 0).World).Has(AiFeatures.Rush));
        Assert.True(Ai(Run(game.Fs, "hard", 0).World).Has(AiFeatures.Rush | AiFeatures.UpgradeCannons));
        Assert.True(Ai(Run(game.Fs, "single\\singleHard", 0).World).Has(AiFeatures.Rush | AiFeatures.UpgradeCannons));
    }

    [Theory]
    // script, tank size x offensive + defensive, helicopter, ships, first attack frequency
    [InlineData("Easy", 3, 1, 3, 3, 1, 1, 3, 1, 0, 400)]
    [InlineData("medium", 4, 5, 2, 4, 2, 1, 4, 2, 0, 400)]
    [InlineData("hard", 6, 5, 2, 6, 2, 1, 6, 2, 0, 400)]
    [InlineData("single\\singleEasy", 3, 1, 3, 3, 1, 1, 3, 1, 0, 800)]
    [InlineData("single\\singleMedium", 4, 3, 4, 4, 2, 2, 4, 2, 0, 400)]
    [InlineData("single\\singleHard", 6, 4, 4, 6, 4, 3, 6, 4, 0, 400)]
    public void Scripts_set_the_platoons(string name, int tank, int tankOff, int tankDef, int air, int airOff, int airDef, int ship, int shipOff, int shipDef, int frequency)
    {
        if (Require() is not { } game)
            return;
        var ai = Ai(Run(game.Fs, name, 0).World);
        Assert.Equal((tank, tankOff, tankDef), (ai.MaxTankPlatoonSize, ai.OffensiveTankPlatoons, ai.DefensiveTankPlatoons));
        Assert.Equal((air, airOff, airDef), (ai.MaxHelicopterPlatoonSize, ai.OffensiveHelicopterPlatoons, ai.DefensiveHelicopterPlatoons));
        Assert.Equal((ship, shipOff, shipDef), (ai.MaxShipPlatoonSize, ai.OffensiveShipPlatoons, ai.DefensiveShipPlatoons));
        Assert.Equal(frequency, ai.MaxAttackFrequency);

        // As the AI reads them: an attack is one platoon at least and every offensive platoon at most, the defensive
        // platoons stay home, the navy is every ship platoon.
        var plan = AiPlatoons.From(ai)!.Value;
        Assert.True(plan.Offence);
        Assert.Equal(tank, plan.MinWave());
        Assert.Equal(tank / 2, plan.MinWave(rush: true)); // the rush bit: a half-full first platoon attacks
        Assert.Equal(tank * tankOff + air * airOff, plan.MaxWave);
        Assert.Equal(tank * tankDef, plan.GroundGuard);
        Assert.Equal(air * airDef, plan.AirGuard);
        // The army the AI builds at most: every platoon full (skirmish Easy 12 + 6, Normal 28 + 12, Hard 42 + 18).
        Assert.Equal(tank * (tankOff + tankDef), plan.GroundLimit);
        Assert.Equal(air * (airOff + airDef), plan.AirLimit);
        var fleet = AiFleet.From(ai)!.Value;
        Assert.Equal(ship * (shipOff + shipDef), fleet.Ships);
        Assert.Equal(ship, fleet.Group);
        Assert.Equal(shipOff > 0, fleet.Strikes);
    }

    [Fact]
    public void Platoons_without_offence_mean_no_attacks()
    {
        var d = new AiDirectives();
        Assert.Null(AiPlatoons.From(d));
        Assert.Null(AiFleet.From(d));
        d.SetPlatoonSizes(tank: 3, ship: 4);
        d.SetOffensivePlatoons(tank: 0, ship: 0, helicopter: 0);
        d.SetDefensivePlatoons(tank: 3, ship: 0, helicopter: 0);
        var plan = AiPlatoons.From(d)!.Value;
        Assert.False(plan.Offence);
        Assert.Equal(9, plan.GroundGuard);
        var fleet = AiFleet.From(d)!.Value;
        Assert.Equal(0, fleet.Ships);
        Assert.False(fleet.Strikes);
    }

    [Fact]
    public void Home_guard_grows_with_the_army()
    {
        // Skirmish Hard: 5 offensive and 2 defensive tank platoons of 6, 2 + 1 helicopter platoons of 6. A new unit joins
        // the emptier of the open offensive and defensive platoon (the defensive one on a tie), one platoon at a time.
        var hard = new AiPlatoons(6, 5, 2, 6, 2, 1);
        Assert.Equal(0, hard.Guard(0, air: false));
        Assert.Equal(1, hard.Guard(1, air: false));
        Assert.Equal(4, hard.Guard(7, air: false));
        Assert.Equal(7, hard.Guard(12, air: false)); // the second defensive platoon starts empty: it beats the offensive one
        Assert.Equal(12, hard.Guard(17, air: false));
        Assert.Equal(12, hard.Guard(24, air: false));
        Assert.Equal(12, hard.Guard(30, air: false));
        Assert.Equal(12, hard.Guard(100, air: false)); // at most the two defensive platoons
        Assert.Equal(3, hard.Guard(6, air: true));
        Assert.Equal(6, hard.Guard(30, air: true));
        // Skirmish Easy: one offensive and three defensive platoons of 3.
        var easy = new AiPlatoons(3, 1, 3, 3, 1, 1);
        Assert.Equal(2, easy.Guard(4, air: false));
        Assert.Equal(4, easy.Guard(6, air: false));
        Assert.Equal(9, easy.Guard(11, air: false));
        Assert.Equal(9, easy.Guard(12, air: false));
        // Skirmish Normal: 5 offensive and 2 defensive platoons of 4.
        Assert.Equal(8, new AiPlatoons(4, 5, 2, 4, 2, 1).Guard(11, air: false));
        Assert.Equal(9, easy.Guard(40, air: false));
        Assert.Equal(0, new AiPlatoons(4, 2, 0, 0, 0, 0).Guard(20, air: false));
    }

    /// <summary>Ticks at which the attack frequency changes, with the new value.</summary>
    private static List<(int Tick, int Frequency)> FrequencyChanges(GameFileSystem fs, string name, int ticks)
    {
        var world = EmptyWorld(20000);
        var script = AiPlayerScript.StartSkirmish(fs, world, 0, 2, name)!;
        var changes = new List<(int, int)> { (0, Ai(world).MaxAttackFrequency) };
        for (var t = 1; t <= ticks; t++)
        {
            script.Tick();
            var f = Ai(world).MaxAttackFrequency;
            if (f != changes[^1].Item2)
                changes.Add((t, f));
        }

        Assert.Null(script.Fault);
        return changes;
    }

    [Fact]
    public void Hard_switches_its_attack_frequency()
    {
        if (Require() is not { } game)
            return;
        // Campaign Hard: 400 for the first 5 minutes, then 10 s at 20 every ~5 minutes, 800 (40 s apart) in between. The
        // original checks for an attack at tick % frequency == 50, so the 20 (and the skirmish script's 5) mean no attack
        // check at all for that time. Times are scheduler ticks (20 per second; a state returning d runs again after d+1).
        var single = FrequencyChanges(game.Fs, "single\\singleHard", 13000);
        output.WriteLine("singleHard: " + string.Join(" ", single.Select(c => $"{c.Tick}:{c.Frequency}")));
        Assert.Equal(new (int, int)[] { (0, 400), (6001, 20), (6202, 800), (12203, 20), (12404, 800) }, single);

        // Skirmish Hard: the first state 10 ticks, the top-up 6000, then 30 s at 5 every ~5.5 minutes.
        var skirmish = FrequencyChanges(game.Fs, "hard", 14000);
        output.WriteLine("hard: " + string.Join(" ", skirmish.Select(c => $"{c.Tick}:{c.Frequency}")));
        Assert.Equal(new (int, int)[] { (0, 400), (6012, 5), (6613, 800), (12614, 5), (13215, 800) }, skirmish);

        // Easy and Medium keep one frequency.
        Assert.Single(FrequencyChanges(game.Fs, "Easy", 13000));
        Assert.Single(FrequencyChanges(game.Fs, "single\\singleMedium", 13000));
    }

    [Theory]
    [InlineData("Easy")]
    [InlineData("medium")]
    [InlineData("hard")]
    [InlineData("Expert")]
    public void Skirmish_scripts_top_up_once_and_lift_the_unit_limit(string name)
    {
        if (Require() is not { } game)
            return;
        var world = EmptyWorld(10000);
        world.Scripting.Player(0).MilitaryUnitsLimit = 20000;
        var script = AiPlayerScript.StartSkirmish(game.Fs, world, 0, 2, name)!;
        Assert.Equal(10000, world.Player(0).Money);
        for (var t = 0; t < 11; t++)
            script.Tick();
        Assert.Equal(20000, world.Player(0).Money); // topped up to 20 000 after its first state (10 ticks)
        Assert.False(world.Scripting.Player(0).MilitaryUnitsLimitEnabled);
        world.SetMoney(0, 300);
        for (var t = 0; t < 20000; t++)
            script.Tick();
        Assert.Equal(300, world.Player(0).Money); // once only

        // More than 20 000 is left alone.
        var rich = EmptyWorld(25000);
        var again = AiPlayerScript.StartSkirmish(game.Fs, rich, 0, 2, name)!;
        for (var t = 0; t < 20; t++)
            again.Tick();
        Assert.Equal(25000, rich.Player(0).Money);
    }

    [Fact]
    public void Campaign_scripts_give_nothing()
    {
        if (Require() is not { } game)
            return;
        foreach (var name in new[] { "single\\singleEasy", "single\\singleMedium", "single\\singleHard" })
        {
            var (world, _) = Run(game.Fs, name, 13000, money: 5000);
            Assert.Equal(5000, world.Player(0).Money);
            Assert.True(world.Scripting.Player(0).MilitaryUnitsLimitEnabled);
        }
    }

    [Fact]
    public void Expert_plays_hard_with_its_own_script()
    {
        // The fourth level: Hard's profile tuned up (the remake's own), the original's Expert script (its platoons,
        // frequency loop, research).
        var hard = AiProfile.For(AiDifficulty.Hard);
        var expert = AiProfile.For(AiDifficulty.Expert);
        Assert.Equal(hard with { ThinkInterval = expert.ThinkInterval, MaxCommandsPerThink = expert.MaxCommandsPerThink, MaxHarvesters = expert.MaxHarvesters,
            MaxFactories = expert.MaxFactories, MaxOreSites = expert.MaxOreSites, FactoryMoneyStep = expert.FactoryMoneyStep, ExpandLeadMinutes = expert.ExpandLeadMinutes,
            MaxResearchCenters = expert.MaxResearchCenters, ResearchMinMoney = expert.ResearchMinMoney, MaxResearchGoalCost = expert.MaxResearchGoalCost,
            QueuePerFactory = expert.QueuePerFactory }, expert);
        Assert.True(expert.ThinkInterval < hard.ThinkInterval && expert.MaxFactories > hard.MaxFactories);
        Assert.Equal(AiDifficulty.Expert, AiProfile.ForScript("aiplayers\\Expert.eco"));
        if (Require() is not { } game)
            return;
        var (world, _) = HeadlessLevel.Load(game.Fs, game.Rules, "_Skirmish8");
        var before = world.Player(0).Research.Completed.Count;
        var script = AiPlayerScript.StartSkirmish(game.Fs, world, 0, 2, AiProfile.SkirmishScript(AiDifficulty.Expert))!;
        var ai = Ai(world);
        Assert.Equal("Expert", ai.Script);
        Assert.Equal(AiDifficulty.Expert, AiProfile.ForScript(ai.Script));
        Assert.Equal(26, world.Player(0).Research.Completed.Count - before); // ED: 9 + 17 free topics at once
        // Player 0 is side number 0: no per-side variant; 6 x 4 + 1 tank platoons, 6 x 4 + 1 helicopter platoons.
        Assert.Equal((6, 4, 1), (ai.MaxTankPlatoonSize, ai.OffensiveTankPlatoons, ai.DefensiveTankPlatoons));
        Assert.Equal((6, 4, 1), (ai.MaxHelicopterPlatoonSize, ai.OffensiveHelicopterPlatoons, ai.DefensiveHelicopterPlatoons));
        Assert.True(ai.Has(AiFeatures.Rush | AiFeatures.UpgradeCannons | AiFeatures.BuildSuperAttack));
        for (var t = 0; t < 12000; t++)
            script.Tick();
        Assert.Null(script.Fault);
    }

    [Fact]
    public void Setup_text_carries_expert_slots_and_the_seed()
    {
        // Saves, replays and the network start message carry the skirmish setup as text (SkirmishSettings.Serialize).
        Assert.True(Menu.SkirmishSettings.TryParse("_Skirmish8;money=20000;local=1;p0=expert/LC/0/0;p1=human/UCS/1/0;p2=hard/ED/2/0;p3=open;seed=4242", out var setup));
        Assert.Equal(AiDifficulty.Expert, setup.Slot(0)!.Difficulty);
        Assert.True(setup.Slot(0)!.IsComputer);
        Assert.Equal(AiDifficulty.Hard, setup.Slot(2)!.Difficulty);
        Assert.Equal(4242UL, setup.Seed);
        var text = setup.Serialize();
        Assert.Contains("p0=expert/LC/0/0", text);
        Assert.True(Menu.SkirmishSettings.TryParse(text, out var again));
        Assert.Equal(text, again.Serialize());
        Assert.Equal(AiDifficulty.Expert, again.Slot(0)!.Difficulty);
        Assert.Equal(4242UL, again.Seed);
    }

    [Theory]
    [InlineData(1, 21)] // UCS: 9 ammunition topics for all + 12
    [InlineData(2, 26)] // ED: 9 + 17
    [InlineData(3, 14)] // LC: 9 + 5
    public void Expert_starts_with_research(int race, int topics)
    {
        if (Require() is not { } game)
            return;
        var (world, _) = HeadlessLevel.Load(game.Fs, game.Rules, "_Skirmish8");
        var before = world.Player(0).Research.Completed.Count;
        var script = AiPlayerScript.StartSkirmish(game.Fs, world, 0, race, "Expert")!;
        Assert.Null(script.Fault);
        var granted = world.Player(0).Research.Completed.Count - before;
        output.WriteLine($"race {race}: {granted} topics granted");
        Assert.Equal(topics, granted);
        Assert.True(world.Player(0).Research.Has(world.ResearchIdOf("RES_MCH2")!.Value));
        // The other levels grant nothing.
        var (other, _) = HeadlessLevel.Load(game.Fs, game.Rules, "_Skirmish8");
        var count = other.Player(0).Research.Completed.Count;
        AiPlayerScript.StartSkirmish(game.Fs, other, 0, race, "hard");
        Assert.Equal(count, other.Player(0).Research.Completed.Count);
    }

    [Fact]
    public void Mission_LoadScript_runs_the_script_before_the_missions_own_ai_calls()
    {
        if (Require() is not { } game)
            return;
        // Mission222 (ED): one slot loads single\singleEasy at every difficulty, then sets its own platoons (a tank-only
        // guard with ship platoons of 4 and no offensive platoons). The script's first state runs inside LoadScript,
        // so the mission's values win and the script's other values stay.
        var entry = game.Catalog.Entries.First(e => e.ScriptPath?.EndsWith("Mission222.eco", StringComparison.OrdinalIgnoreCase) == true);
        var (world, mission) = HeadlessLevel.Load(game.Fs, game.Rules, entry.LevelId);
        var runtime = MissionRuntime.Create(world, game.Fs, mission, entry.LevelId, new MissionContext
        {
            Catalog = game.Catalog, Language = game.Language, Rules = game.Rules, Difficulty = 2,
        });
        world.Step();
        runtime.Tick();
        output.WriteLine(runtime.Report());
        var slots = world.Scripting.Players.Where(p => p.Ai.Script != null).ToList();
        Assert.Contains(slots, p => p.Ai.Script == "single\\singleHard");
        var guard = slots.Single(p => p.Ai.Script == "single\\singleEasy").Ai;
        Assert.Equal((3, 0, 3), (guard.MaxTankPlatoonSize, guard.OffensiveTankPlatoons, guard.DefensiveTankPlatoons)); // the mission's
        Assert.Equal((4, 0, 0), (guard.MaxShipPlatoonSize, guard.OffensiveShipPlatoons, guard.DefensiveShipPlatoons)); // the mission's
        Assert.Equal(3, guard.MaxHelicopterPlatoonSize); // the script's
        Assert.Equal(800, guard.MaxAttackFrequency); // the script's
        Assert.False(guard.Has(AiFeatures.Rush)); // the script's
        Assert.False(AiPlatoons.From(guard)!.Value.Offence);
        Assert.Equal(0, AiFleet.From(guard)!.Value.Ships);
        Assert.Equal(slots.Count, runtime.AiScripts.Count);
        Assert.All(runtime.AiScripts.Values, s => Assert.Null(s.Fault));
    }

    [Fact]
    public void Computer_players_seed_from_the_game_seed()
    {
        var a = AiProfile.SeedFor(2150, 1, AiDifficulty.Hard);
        Assert.Equal(a, AiProfile.SeedFor(2150, 1, AiDifficulty.Hard));
        Assert.NotEqual(a, AiProfile.SeedFor(7, 1, AiDifficulty.Hard));
        Assert.NotEqual(a, AiProfile.SeedFor(2150, 2, AiDifficulty.Hard));
        Assert.NotEqual(a, AiProfile.SeedFor(2150, 1, AiDifficulty.Normal));
        var seeds = Enumerable.Range(0, 200).Select(s => AiProfile.SeedFor((ulong)s, 0, AiDifficulty.Normal)).ToList();
        Assert.All(seeds, s => Assert.True(s > 0));
        Assert.True(seeds.Distinct().Count() >= 199);
        Assert.Equal(2150UL, new SimWorld(new NavGrid(8, 8), seed: 2150).Seed);
    }
}
