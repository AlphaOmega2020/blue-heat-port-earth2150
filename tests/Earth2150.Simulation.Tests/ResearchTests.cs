using System.Text.Json;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

public class ResearchTests
{
    private static readonly UnitStats Lab = new()
    {
        MaxHp = 1000, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.ResearchCenter, PowerNeeded = 0 },
    };

    private static readonly UnitStats Factory = new()
    {
        MaxHp = 1000, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.Factory },
    };

    private static readonly UnitStats AdvancedTank = new() { MaxHp = 300, Cost = 100, BuildTicks = 10, RequiredResearch = [2] };

    /// <summary>
    /// 1 BASIC ← 2 ADVANCED ← 4 SUPERIOR (and 5 LINKED, which also needs 6 SIDE); 3 is a gate, 7 needs the gate; 8 stands
    /// alone.
    /// </summary>
    private static SimWorld World()
    {
        var world = new SimWorld(new NavGrid(32, 32), seed: 9)
        {
            ResearchCatalog = new Dictionary<int, ResearchDef>
            {
                [1] = new(1, "BASIC", 1000, 100, []),
                [2] = new(2, "ADVANCED", 2000, 200, [1]),
                [3] = new(3, "CAMPAIGN_ONLY", 0, 1, [3], Gate: true),
                [4] = new(4, "SUPERIOR", 3000, 300, [2]),
                [5] = new(5, "LINKED", 500, 50, [2, 6]),
                [6] = new(6, "SIDE", 400, 40, []),
                [7] = new(7, "GATED", 100, 10, [1, 3]),
                [8] = new(8, "ALONE", 700, 70, []),
            },
            StatsResolver = bp => bp switch
            {
                "ADV" => AdvancedTank,
                "LAB" => Lab, // a snapshot restores its entities through the resolver
                "FACTORY" => Factory,
                _ => new UnitStats { MaxHp = 100 },
            },
        };
        world.SetMoney(1, 5000);
        return world;
    }

    private static List<(int X, int Y)> Square(int x, int y) => [(x, y), (x + 1, y), (x, y + 1), (x + 1, y + 1)];

    private static void Labs(SimWorld world, int count)
    {
        for (var i = 0; i < count; i++)
            world.SpawnStructure("LAB", 1, (4 + i * 4, 10), 0, Lab, Square(4 + i * 4, 10));
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    /// <summary>Steps until <paramref name="done"/>; returns the steps taken (or -1 after <paramref name="limit"/>).</summary>
    private static int StepsUntil(SimWorld world, Func<bool> done, int limit = 2000)
    {
        for (var i = 1; i <= limit; i++)
        {
            world.Step();
            if (done())
                return i;
        }

        return -1;
    }

    [Fact]
    public void Research_chain_completes_with_a_lab_and_costs_money()
    {
        var world = World();
        Labs(world, 1);
        world.Issue(new ResearchCommand(1, 1));
        world.Issue(new ResearchCommand(1, 2)); // allowed: prerequisite is queued before it
        Run(world, 320);

        var research = world.Player(1).Research;
        Assert.True(research.Has(1));
        Assert.True(research.Has(2));
        Assert.Equal(2000, world.Player(1).Money);
    }

    /// <summary>
    /// The original's factor table (Earth2150.exe 0x7455A4): 1 centre 100 % of the time, 2 85 %, 3 and more 70 %; a topic
    /// is done when its time left goes below zero, a tick after it reaches it (0x46F200).
    /// </summary>
    [Theory]
    [InlineData(1, 101)]
    [InlineData(2, 86)]
    [InlineData(3, 71)]
    [InlineData(4, 71)]
    public void More_research_centres_research_faster_up_to_three(int labs, int ticks)
    {
        var world = World();
        Labs(world, labs);
        world.Step(); // the centres are counted before the topic is queued (it is queued at their speed)
        world.Issue(new ResearchCommand(1, 1));
        Assert.Equal(ticks, StepsUntil(world, () => world.Player(1).Research.Has(1)));
        Assert.Equal(labs >= 3 ? 70 : labs == 2 ? 85 : 100, SimWorld.ResearchTimePercent(labs));
    }

    [Fact]
    public void A_second_centre_rescales_the_time_left_and_keeps_what_is_done()
    {
        var world = World();
        Labs(world, 1);
        world.Issue(new ResearchCommand(1, 1));
        Run(world, 50); // half of the 100 ticks
        world.SpawnStructure("LAB", 1, (20, 10), 0, Lab, Square(20, 10));
        // The other half at 85 %: 42.5 ticks truncated to 42, so 43 more steps (to below zero).
        Assert.Equal(43, StepsUntil(world, () => world.Player(1).Research.Has(1)));
    }

    [Fact]
    public void Gates_and_missing_prerequisites_are_rejected()
    {
        var world = World();
        Labs(world, 1);
        world.Issue(new ResearchCommand(1, 3));
        world.Issue(new ResearchCommand(1, 2));
        world.Step();
        Assert.Equal(2, world.Events.OfType<CommandRejected>().Count());
        Assert.Empty(world.Player(1).Research.Queue);
    }

    [Fact]
    public void Chain_resolution_lists_the_missing_prerequisites_first()
    {
        var world = World();
        Assert.Equal([1, 2, 4], world.ResearchChain(1, 4));
        Assert.Equal([1, 2, 6, 5], world.ResearchChain(1, 5)); // depth first, in the order of the prerequisite list
        Assert.Equal([8], world.ResearchChain(1, 8));
        Assert.Null(world.ResearchChain(1, 7)); // a gate in the chain
        Assert.Null(world.ResearchChain(1, 3));
        Assert.Null(world.ResearchChain(1, 99));

        world.GrantResearch(1, 1);
        Assert.Equal([2, 4], world.ResearchChain(1, 4));
        world.Issue(new ResearchCommand(1, 2));
        world.Step();
        Assert.Equal([4], world.ResearchChain(1, 4)); // a queued prerequisite counts as there
        Assert.Empty(world.ResearchChain(1, 2)!); // queued itself: nothing to add
        world.GrantResearch(1, 4);
        Assert.Empty(world.ResearchChain(1, 4)!);

        // A topic a mission forbids breaks the chain.
        var other = World();
        other.SetResearchEnabled(1, 2, false);
        Assert.Null(other.ResearchChain(1, 4));
    }

    [Fact]
    public void Chain_totals_add_up_price_and_time_with_the_dividers_and_centres()
    {
        var world = World();
        var chain = world.ResearchChain(1, 4)!;
        Assert.Equal((6000, 600), world.ResearchChainTotals(1, chain)); // no centre: one centre's time
        Labs(world, 2);
        Assert.Equal((6000, 510), world.ResearchChainTotals(1, chain)); // 85 %
        world.SpawnStructure("LAB", 1, (20, 20), 0, Lab, Square(20, 20));
        Assert.Equal((6000, 420), world.ResearchChainTotals(1, chain)); // 3 centres: 70 %

        // SetPriceDivider / SetTimeDivider (SimWorld.GameRules) divide each topic, as the original does.
        world.SetResearchPriceDivider(2);
        world.SetResearchTimeDivider(4);
        Assert.Equal((3000, 25 * 70 / 100 + 50 * 70 / 100 + 75 * 70 / 100), world.ResearchChainTotals(1, chain));
    }

    [Fact]
    public void Chain_command_queues_the_chain_and_researches_it_in_order()
    {
        var world = World();
        world.SetMoney(1, 10000);
        Labs(world, 1);
        world.Issue(new ResearchCommand(1, 4, Chain: true));
        world.Step();
        var research = world.Player(1).Research;
        Assert.Equal([1, 2, 4], research.Queue);
        Assert.Equal(1, research.Current);
        Assert.True(research.Started);

        Run(world, 620);
        Assert.True(research.Has(1) && research.Has(2) && research.Has(4));
        Assert.Empty(research.Queue);
        Assert.Equal(4000, world.Player(1).Money);

        // A gated chain is refused as a whole.
        world.Issue(new ResearchCommand(1, 7, Chain: true));
        world.Step();
        Assert.Contains(world.Events, e => e is CommandRejected { Reason: "research not available" });
        Assert.Empty(research.Queue);
    }

    [Fact]
    public void Cancelling_a_topic_cancels_what_needs_it_and_refunds_what_was_paid()
    {
        var world = World();
        world.SetMoney(1, 10000);
        Labs(world, 1);
        world.Issue(new ResearchCommand(1, 4, Chain: true));
        world.Issue(new ResearchCommand(1, 8, Chain: true));
        Run(world, 10);
        var research = world.Player(1).Research;
        Assert.Equal([1, 2, 4, 8], research.Queue);
        Assert.Equal(9800, world.Player(1).Money); // BASIC's first part: 1000 over 100 ticks in 20-tick steps

        // Cancelling ADVANCED takes SUPERIOR with it; BASIC and ALONE stay.
        world.Issue(new CancelResearchCommand(1, 2));
        world.Step();
        Assert.Equal([1, 8], research.Queue);
        Assert.Equal(9800, world.Player(1).Money);

        // Cancelling BASIC (being researched) refunds what it paid.
        world.Issue(new CancelResearchCommand(1, 1));
        world.Step();
        Assert.Equal([8], research.Queue);
        Assert.Equal(8, research.Current);
        Assert.Equal(10000 - 233, world.Player(1).Money); // ALONE's first part in that step: 700 / (70 / 20)
        Assert.Equal(233, world.StatisticsOf(1).ResearchCost);

        // Without a topic: the last one (the first research tray's right click).
        world.Issue(new CancelResearchCommand(1));
        world.Step();
        Assert.Empty(research.Queue);
        Assert.Equal(10000, world.Player(1).Money);
        Assert.Equal(-1, research.Current);
    }

    [Fact]
    public void A_paused_topic_keeps_its_progress_and_lets_the_next_one_go_first()
    {
        var world = World();
        world.SetMoney(1, 10000);
        Labs(world, 1);
        world.Issue(new ResearchCommand(1, 1, Chain: true));
        world.Issue(new ResearchCommand(1, 8, Chain: true));
        Run(world, 40);
        var research = world.Player(1).Research;
        Assert.Equal(1, research.Current);
        Assert.Equal(60, research.EntryOf(1)!.TimeLeft);
        Assert.Equal(10000 - 2 * 200, world.Player(1).Money); // parts on the 1st and the 22nd tick

        world.Issue(new PauseResearchCommand(1, 1, true));
        Run(world, 20);
        Assert.True(research.IsPaused(1));
        Assert.Equal(8, research.Current); // ALONE goes first
        Assert.Equal(60, research.EntryOf(1)!.TimeLeft);
        Assert.Equal(50, research.EntryOf(8)!.TimeLeft);
        Assert.Equal(10000 - 400 - 233, world.Player(1).Money);

        // Paused topics and their dependants wait; resuming puts BASIC first again, where it stopped, and its payment
        // starts over: the rest (600) over the time left (60) in 20-tick steps, at once.
        world.Issue(new ResearchCommand(1, 2, Chain: true));
        world.Issue(new PauseResearchCommand(1, 1, false));
        world.Step();
        Assert.Equal(1, research.Current);
        Assert.Equal(59, research.EntryOf(1)!.TimeLeft);
        Assert.Equal(10000 - 600 - 233, world.Player(1).Money);
        Assert.Equal(60, StepsUntil(world, () => research.Has(1)));
        Assert.Equal(8, research.Current); // ALONE before ADVANCED: it is queued first
        Assert.True(research.IsStarted(8));
        Assert.Equal(10000 - 1000 - 233, world.Player(1).Money); // BASIC in full; ALONE keeps its first part
    }

    [Fact]
    public void Pause_and_progress_survive_a_snapshot()
    {
        SimWorld Make()
        {
            var w = World();
            w.SetMoney(1, 10000);
            Labs(w, 2);
            return w;
        }

        var live = Make();
        live.Issue(new ResearchCommand(1, 4, Chain: true));
        live.Issue(new ResearchCommand(1, 8, Chain: true));
        Run(live, 30);
        live.Issue(new PauseResearchCommand(1, 1, true));
        Run(live, 15);
        var json = JsonSerializer.Serialize(live.CaptureSnapshot());
        Assert.Contains("ResearchPaused", json);

        var restored = Make();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(json, JsonSerializer.Serialize(restored.CaptureSnapshot()));
        var a = live.Player(1).Research;
        var b = restored.Player(1).Research;
        Assert.Equal(a.Queue, b.Queue);
        Assert.Equal(a.Current, b.Current);
        Assert.Equal(a.EntryOf(1)!.TimeLeft, b.EntryOf(1)!.TimeLeft);
        Assert.Equal(a.EntryOf(1)!.Paid, b.EntryOf(1)!.Paid);
        Assert.True(b.IsPaused(1));
        for (var i = 0; i < 200; i++)
        {
            live.Step();
            restored.Step();
            Assert.Equal(live.StateHash(), restored.StateHash());
        }

        // Without a pause there is no list of paused topics; the version 5 fields are no longer written.
        var plain = Make();
        plain.Issue(new ResearchCommand(1, 1));
        Run(plain, 10);
        var plainJson = JsonSerializer.Serialize(plain.CaptureSnapshot());
        Assert.Contains("ResearchEntries", plainJson);
        Assert.DoesNotContain("ResearchStarted", plainJson);
        Assert.DoesNotContain("ResearchProgress", plainJson);
        Assert.DoesNotContain("ResearchPaused", plainJson);
    }

    [Fact]
    public void Preview_shows_what_waiting_commands_will_do_without_touching_the_world()
    {
        var world = World();
        Labs(world, 1);
        world.Issue(new ResearchCommand(1, 8));
        world.Step();
        var hash = world.StateHash();
        Command[] pending = [new ResearchCommand(1, 4, Chain: true), new PauseResearchCommand(1, 8, true), new CancelResearchCommand(1, 2)];

        var preview = world.PreviewResearch(1, pending);
        Assert.Equal([8, 1], preview.Queue); // ADVANCED and SUPERIOR cancelled again
        Assert.True(preview.IsPaused(8));
        Assert.Equal(1, preview.Current);
        Assert.Equal(hash, world.StateHash());
        Assert.Equal([8], world.Player(1).Research.Queue);
        Assert.Equal([1, 2, 4], world.ResearchDependants(world.PreviewResearch(1, pending[..1]), 1));

        // Applied for real, the world arrives where the preview was.
        foreach (var command in pending)
            world.Issue(command);
        world.Step();
        Assert.Equal(preview.Queue, world.Player(1).Research.Queue);
        Assert.Equal(preview.Current, world.Player(1).Research.Current);
    }

    [Fact]
    public void Research_commands_round_trip_with_their_new_fields()
    {
        foreach (var command in new Command[]
                 {
                     new ResearchCommand(1, 4, Chain: true), new CancelResearchCommand(1, 2), new PauseResearchCommand(1, 3, true),
                 })
            Assert.Equal(command, CommandCodec.FromJson(CommandCodec.ToJson(command)));

        // Logs from before: no chain, the last topic.
        Assert.Equal(new ResearchCommand(1, 42), CommandCodec.FromJson("""{"type":"ResearchCommand","Player":1,"ResearchId":42}"""));
        Assert.Equal(new CancelResearchCommand(1), CommandCodec.FromJson("""{"type":"CancelResearchCommand","Player":1}"""));
    }

    [Fact]
    public void Production_requires_research()
    {
        var world = World();
        var factory = world.SpawnStructure("FACTORY", 1, (20, 20), 0, Factory, Square(20, 20));
        world.Issue(new ProduceCommand(1, factory.Id, "ADV"));
        world.Step();
        Assert.Contains(world.Events, e => e is CommandRejected);

        world.GrantResearch(1, 1);
        world.GrantResearch(1, 2);
        world.Issue(new ProduceCommand(1, factory.Id, "ADV"));
        Run(world, 20);
        Assert.Contains(world.Units, u => u.TypeId == "ADV");
    }

    [Fact]
    public void No_lab_no_progress()
    {
        var world = World();
        world.Issue(new ResearchCommand(1, 1));
        Run(world, 300);
        Assert.False(world.Player(1).Research.Has(1));
        Assert.Equal(5000, world.Player(1).Money); // not charged without a lab
    }
}
