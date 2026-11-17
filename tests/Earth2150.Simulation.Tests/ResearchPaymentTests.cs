using System.Text.Json;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Research paid in parts and shared between a campaign's worlds (issue #12; Earth2150.exe 0x46E880, 0x46EF20, 0x46F0F0,
/// 0x46F200, 0x46F5C0, 0x46EA90; see SimWorld.ResearchPayment). The expected figures are worked out by hand from those
/// rules.
/// </summary>
public class ResearchPaymentTests
{
    private static readonly UnitStats Lab = new()
    {
        MaxHp = 1000, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.ResearchCenter, PowerNeeded = 0 },
    };

    /// <summary>
    /// 1 BASIC 1000 CR, 100 ticks; 2 ODD 1000 CR, 120 ticks; 3 HUGE 1,000,000 CR, 25 ticks; 4 CHAIN 600 CR, 60 ticks after
    /// BASIC; 5 TINY 4 CR, 10 ticks.
    /// </summary>
    private static SimWorld World(int money = 10000)
    {
        var world = new SimWorld(new NavGrid(32, 32), seed: 9)
        {
            ResearchCatalog = new Dictionary<int, ResearchDef>
            {
                [1] = new(1, "BASIC", 1000, 100, []),
                [2] = new(2, "ODD", 1000, 120, []),
                [3] = new(3, "HUGE", 1_000_000, 25, []),
                [4] = new(4, "CHAIN", 600, 60, [1]),
                [5] = new(5, "TINY", 4, 10, []),
            },
            StatsResolver = bp => bp == "LAB" ? Lab : new UnitStats { MaxHp = 100 },
        };
        world.SetMoney(1, money);
        return world;
    }

    private static void Labs(SimWorld world, int count)
    {
        for (var i = 0; i < count; i++)
            world.SpawnStructure("LAB", 1, (4 + i * 4, 10), 0, Lab, [(4 + i * 4, 10), (5 + i * 4, 10), (4 + i * 4, 11), (5 + i * 4, 11)]);
    }

    /// <summary>A research centre at the place <see cref="Labs"/> gives its <paramref name="index"/>th one.</summary>
    private static Unit AddLab(SimWorld world, int index) =>
        world.SpawnStructure("LAB", 1, (4 + index * 4, 10), 0, Lab, [(4 + index * 4, 10), (5 + index * 4, 10), (4 + index * 4, 11), (5 + index * 4, 11)]);

    private static List<Unit> LabsOf(SimWorld world) => world.Units.Where(u => u.Stats.Structure?.Role == StructureRole.ResearchCenter).OrderBy(u => u.Id).ToList();

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    /// <summary>The factors at 0x7455A4 as the original's floats: 1, 1, 0.85, 0.7.</summary>
    private static readonly float[] Factors = [1f, 1f, 0.85f, 0.7f];

    /// <summary>
    /// The integer rescaling is the original's float arithmetic in single precision (the factors' ratio, its product with
    /// the time, truncated) for every change in the number of centres and every time a topic can have.
    /// </summary>
    [Fact]
    public void Rescaling_matches_single_precision_floats()
    {
        for (var from = 0; from < Factors.Length; from++)
        {
            for (var to = 0; to < Factors.Length; to++)
            {
                var ratio = Factors[to] / Factors[from];
                for (var ticks = 0; ticks <= 200_000; ticks++)
                {
                    var expected = (int)(ticks * ratio);
                    var actual = SimWorld.ScaleResearchTime(ticks, from, to);
                    if (actual != expected)
                        Assert.Fail($"{ticks} ticks from {from} to {to} centres: {actual}, the float gives {expected}");
                }
            }
        }

        // Single precision keeps 100 × 0.7 at 70, where double precision would give 69.
        Assert.Equal(70, SimWorld.ScaleResearchTime(100, 1, 3));
        Assert.Equal(7, SimWorld.ScaleResearchTime(10, 1, 3));
    }

    /// <summary>One centre: the first part at once, then every 21st tick; 1000 over 100 ticks in 20-tick steps is 200.</summary>
    [Fact]
    public void The_price_is_paid_in_parts_every_21_ticks()
    {
        var world = World();
        Labs(world, 1);
        world.Issue(new ResearchCommand(1, 1));
        var research = world.Player(1).Research;
        var payments = new List<(int Tick, int Amount)>();
        var money = world.Player(1).Money;
        for (var tick = 1; tick <= 101; tick++)
        {
            world.Step();
            if (world.Player(1).Money != money)
                payments.Add((tick, money - world.Player(1).Money));
            money = world.Player(1).Money;
        }

        Assert.Equal([(1, 200), (22, 200), (43, 200), (64, 200), (85, 200)], payments);
        Assert.True(research.Has(1)); // the 101st tick: its time left went below zero
        Assert.Equal(1000, world.StatisticsOf(1).ResearchCost);
    }

    /// <summary>
    /// Three centres: ODD takes 84 ticks; 1000 / (84 / 20) = 250 is not a multiple of 3, so the original's part is
    /// 250 / 3 + 3 = 86. With less than 19 ticks left after a part, the rest goes with it.
    /// </summary>
    [Fact]
    public void The_part_rounds_as_the_original_and_the_rest_is_paid_before_the_end()
    {
        var world = World();
        Labs(world, 3);
        world.Issue(new ResearchCommand(1, 2));
        var research = world.Player(1).Research;
        var payments = new List<(int Tick, int Amount)>();
        var money = world.Player(1).Money;
        var done = -1;
        for (var tick = 1; tick <= 100 && done < 0; tick++)
        {
            // The payment about to be made: the part early, the whole rest once less than 19 ticks are left.
            if (tick == 64)
                Assert.Equal(86, research.NextPayment);
            if (tick == 65) // 20 ticks left, the next payment in 20: none left then
                Assert.Equal(86 + 570, research.NextPayment);
            if (tick == 85)
                Assert.Equal(86 + 570, research.NextPayment);
            world.Step();
            if (world.Player(1).Money != money)
                payments.Add((tick, money - world.Player(1).Money));
            money = world.Player(1).Money;
            if (research.Has(2))
                done = tick;
        }

        Assert.Equal([(1, 86), (22, 86), (43, 86), (64, 86), (85, 86 + 570)], payments);
        Assert.Equal(85, done);
    }

    /// <summary>A payment that falls short keeps what it got and holds the research until the next payment.</summary>
    [Fact]
    public void Research_waits_for_credits_and_goes_on_with_them()
    {
        var world = World(money: 300);
        Labs(world, 1);
        world.Issue(new ResearchCommand(1, 1));
        var research = world.Player(1).Research;
        for (var i = 0; i < 22; i++)
            world.Step();
        Assert.Equal(0, world.Player(1).Money); // 200, then the 100 left of the next 200
        Assert.Equal(300, research.EntryOf(1)!.Paid);
        Assert.True(research.WaitingForCredits);
        Assert.Equal(79, research.EntryOf(1)!.TimeLeft);

        world.SetMoney(1, 1000);
        for (var i = 0; i < 20; i++)
            world.Step();
        Assert.Equal(79, research.EntryOf(1)!.TimeLeft); // held until the next payment, the 43rd tick
        Assert.Equal(1000, world.Player(1).Money);
        world.Step();
        Assert.False(research.WaitingForCredits);
        Assert.Equal(78, research.EntryOf(1)!.TimeLeft);
        Assert.Equal(800, world.Player(1).Money);
    }

    /// <summary>The home base (slot 2, two centres) and the mission area (slot 0, one centre) of a campaign.</summary>
    private static (SimWorld Mission, SimWorld Base, SharedResearch Shared) Campaign(int missionMoney = 10000)
    {
        var mission = World(missionMoney);
        var home = World();
        Labs(mission, 1);
        Labs(home, 2);
        var shared = new SharedResearch(1, [(2, home), (0, mission)]);
        var game = (mission, home, shared);
        Step(game); // the centres are counted before a topic is queued (it is queued at their speed)
        return game;
    }

    private static void Step((SimWorld Mission, SimWorld Base, SharedResearch Shared) game)
    {
        game.Mission.Step();
        game.Base.Step();
        game.Shared.Tick();
    }

    /// <summary>
    /// Both worlds pay by their centres (1 : 2): BASIC at three centres takes 70 ticks, its part is 1000 / 3 = 333; the
    /// mission area pays 111, the base 222. The topic is done in both worlds, which hear of it with their next step.
    /// </summary>
    [Fact]
    public void A_campaign_researches_one_queue_paid_by_both_worlds()
    {
        var game = Campaign();
        Assert.Same(game.Mission.Player(1).Research, game.Base.Player(1).Research);
        Assert.Equal(20000, game.Mission.ResearchCreditsEverywhere(1)); // what the HUD compares a payment with
        Assert.Equal(10000, World().ResearchCreditsEverywhere(1));
        game.Mission.Issue(new ResearchCommand(1, 1));
        Step(game);
        Assert.Equal(10000 - 111, game.Mission.Player(1).Money);
        Assert.Equal(10000 - 222, game.Base.Player(1).Money);
        Assert.Equal(111, game.Mission.StatisticsOf(1).ResearchCost);
        Assert.Equal(222, game.Base.StatisticsOf(1).ResearchCost);
        Assert.Equal(1, game.Base.Player(1).Research.Current);
        Assert.Equal(3, game.Mission.ResearchCentresEverywhere(1));
        Assert.Equal(69, game.Base.Player(1).Research.EntryOf(1)!.TimeLeft); // 70 at three centres, one tick done

        for (var tick = 2; tick <= 71; tick++)
            Step(game);
        var research = game.Shared.State;
        Assert.True(research.Has(1));
        Assert.Equal(1000, 20000 - game.Mission.Player(1).Money - game.Base.Player(1).Money);
        Assert.DoesNotContain(game.Mission.Events, e => e is ResearchCompleted);
        Step(game);
        Assert.Contains(game.Mission.Events, e => e is ResearchCompleted { Player: 1, ResearchId: 1 });
        Assert.Contains(game.Base.Events, e => e is ResearchCompleted { Player: 1, ResearchId: 1 });
    }

    /// <summary>
    /// The mission area has 50 credits: it pays them, the base pays its 222, and what is still due is shared again round
    /// by round (61, 21, 7, 3, 1) until the base has paid it all.
    /// </summary>
    [Fact]
    public void A_world_short_of_credits_leaves_the_rest_to_the_other()
    {
        var game = Campaign(missionMoney: 50);
        game.Mission.Issue(new ResearchCommand(1, 1));
        Step(game);
        Assert.Equal(0, game.Mission.Player(1).Money);
        Assert.Equal(10000 - 283, game.Base.Player(1).Money);
        var entry = game.Shared.State.EntryOf(1)!;
        Assert.Equal(333, entry.Paid);
        Assert.Equal(50, entry.PaidByWorld(0));
        Assert.Equal(283, entry.PaidByWorld(2));
        Assert.False(game.Shared.State.WaitingForCredits);
    }

    /// <summary>A cancel in the mission area gives each world back what it paid, on the same tick.</summary>
    [Fact]
    public void A_cancel_refunds_each_world_its_share()
    {
        var game = Campaign();
        game.Mission.Issue(new ResearchCommand(1, 1));
        Step(game);
        game.Mission.Issue(new CancelResearchCommand(1, 1));
        Step(game);
        Assert.Empty(game.Shared.State.Queue);
        Assert.Equal(10000, game.Mission.Player(1).Money);
        Assert.Equal(10000, game.Base.Player(1).Money);
        Assert.Equal(0, game.Mission.StatisticsOf(1).ResearchCost);
        Assert.Equal(0, game.Base.StatisticsOf(1).ResearchCost);
    }

    /// <summary>
    /// A topic that has just become current is paid on the next research tick (SharedResearch.Tick, after both worlds
    /// stepped); until then <see cref="ResearchState.NextPayment"/> already gives the first part that tick will pay.
    /// </summary>
    [Fact]
    public void The_next_payment_of_a_topic_not_started_is_its_first_part()
    {
        var game = Campaign();
        game.Mission.Issue(new ResearchCommand(1, 1));
        game.Mission.Step();
        game.Base.Step();
        var research = game.Shared.State;
        Assert.Equal(1, research.Current);
        var money = game.Mission.Player(1).Money + game.Base.Player(1).Money;
        Assert.Equal(20000, money); // nothing paid yet: the research tick has not run
        var expected = research.NextPayment;
        Assert.Equal(333, expected); // 1000 over 70 ticks at three centres
        game.Shared.Tick();
        Assert.Equal(expected, money - game.Mission.Player(1).Money - game.Base.Player(1).Money);
        Assert.Equal(333, SimWorld.ResearchFirstPayment(1000, 0, 70, 3)); // what the HUD asks of a topic not queued
    }

    /// <summary>
    /// A topic queued in the home base that the mission area has already completed is done when the research is shared: it
    /// leaves the queue, the base gets back what it had paid, and nothing is paid or announced again.
    /// </summary>
    [Fact]
    public void A_queued_topic_the_other_world_completed_leaves_the_queue_with_its_payments_refunded()
    {
        var home = World();
        home.ResearchSlot = 2;
        Labs(home, 2);
        home.Issue(new ResearchCommand(1, 1));
        home.Issue(new ResearchCommand(1, 4)); // needs BASIC, queued behind it
        Run(home, 25); // two parts of 250 (ticks 1 and 22)
        Assert.Equal(500, home.Player(1).Research.EntryOf(1)!.Paid);
        Assert.Equal(10000 - 500, home.Player(1).Money);

        var mission = World();
        Labs(mission, 1);
        mission.GrantResearch(1, 1);
        var shared = new SharedResearch(1, [(2, home), (0, mission)]);
        var research = shared.State;
        Assert.True(research.Has(1));
        Assert.DoesNotContain(1, research.Queue);
        Assert.Null(research.EntryOf(1));
        Assert.Equal([4], research.Queue); // what needed it stays
        Assert.Equal(4, research.Current);
        Assert.Equal(10000, home.Player(1).Money);
        Assert.Equal(0, home.StatisticsOf(1).ResearchCost);

        var money = home.Player(1).Money + mission.Player(1).Money;
        var completed = new List<int>();
        for (var tick = 0; tick < 100; tick++)
        {
            mission.Step();
            home.Step();
            shared.Tick();
            completed.AddRange(home.Events.OfType<ResearchCompleted>().Select(e => e.ResearchId));
        }

        Assert.DoesNotContain(1, completed); // BASIC is not announced again
        Assert.Contains(4, completed);
        Assert.Equal(600, money - home.Player(1).Money - mission.Player(1).Money); // CHAIN's price, nothing for BASIC
    }

    /// <summary>A queued topic a script grants is not researched (and paid) again: the topic researched is the next one.</summary>
    [Fact]
    public void A_granted_queued_topic_is_not_made_current()
    {
        var world = World();
        Labs(world, 1);
        world.Issue(new ResearchCommand(1, 1));
        world.Issue(new ResearchCommand(1, 2));
        world.Step();
        Assert.Equal(1, world.Player(1).Research.Current);
        world.GrantResearch(1, 1);
        var completed = new List<int>();
        for (var i = 0; i < 30; i++)
        {
            world.Step();
            completed.AddRange(world.Events.OfType<ResearchCompleted>().Select(e => e.ResearchId));
        }

        Assert.Equal(2, world.Player(1).Research.Current);
        Assert.DoesNotContain(1, completed);
        Assert.Equal(2, world.PreviewResearch(1, []).Current);
    }

    /// <summary>
    /// A queued topic a script grants leaves the queue with what it paid given back, so it does not hold a queue slot for good
    /// (an AI player queues research only while its queue is empty); the next queued topic is made current and paid.
    /// </summary>
    [Fact]
    public void A_granted_queued_topic_leaves_the_queue_and_is_refunded()
    {
        var world = World();
        Labs(world, 1);
        world.Issue(new ResearchCommand(1, 1));
        world.Step();
        var paid = world.Player(1).Research.EntryOf(1)!.Paid;
        Assert.True(paid > 0);
        Assert.Equal(10000 - paid, world.Player(1).Money);
        world.GrantResearch(1, 1);
        var completed = new List<int>();
        world.Step();
        completed.AddRange(world.Events.OfType<ResearchCompleted>().Select(e => e.ResearchId));

        var research = world.Player(1).Research;
        Assert.Empty(research.Queue);
        Assert.Null(research.EntryOf(1));
        Assert.Equal(-1, research.Current);
        Assert.Equal(10000, world.Player(1).Money);
        Assert.Equal(0, world.StatisticsOf(1).ResearchCost);
        Assert.Empty(completed);

        // With a second topic queued behind it, that one takes over and is paid.
        var other = World();
        Labs(other, 1);
        other.Issue(new ResearchCommand(1, 1));
        other.Issue(new ResearchCommand(1, 2));
        other.Step();
        other.GrantResearch(1, 1);
        other.Step();
        completed.AddRange(other.Events.OfType<ResearchCompleted>().Select(e => e.ResearchId));
        var second = other.Player(1).Research;
        Assert.Equal([2], second.Queue);
        Assert.Equal(2, second.Current);
        Assert.Null(second.EntryOf(1));
        var secondPaid = second.EntryOf(2)!.Paid;
        Assert.True(secondPaid > 0);
        Assert.Equal(10000 - secondPaid, other.Player(1).Money);
        Assert.Equal(secondPaid, other.StatisticsOf(1).ResearchCost);
        Assert.Empty(completed);
    }

    /// <summary>Research permissions are the shared player's: a script in either world changes them for both (0x473380).</summary>
    [Fact]
    public void Research_permissions_are_shared()
    {
        var game = Campaign();
        game.Base.ScriptSetResearchEnabled(1, "BASIC", false);
        Assert.False(game.Mission.CanResearch(1, 1));
        game.Mission.ScriptSetResearchEnabled(1, "BASIC", true);
        Assert.True(game.Base.CanResearch(1, 1));
    }

    /// <summary>
    /// A base captured before research was paid in parts (snapshot version 5): the topic begun was paid in full by the base,
    /// and it goes on from its progress.
    /// </summary>
    [Fact]
    public void A_version_5_snapshot_restores_a_topic_begun_as_paid()
    {
        var live = World();
        Labs(live, 1);
        live.Issue(new ResearchCommand(1, 1));
        for (var i = 0; i < 10; i++)
            live.Step();
        var snapshot = live.CaptureSnapshot();
        snapshot.Version = 5;
        var player = snapshot.Players.Single(p => p.Id == 1);
        player.ResearchEntries = null;
        player.ResearchPayment = null;
        player.ResearchRunning = null;
        player.ResearchPaid = true;
        player.ResearchProgress = Fix.FromInt(30).Raw;

        var restored = World();
        restored.ResearchSlot = 2;
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!);
        var entry = restored.Player(1).Research.EntryOf(1)!;
        Assert.Equal(1000, entry.Paid);
        Assert.Equal(1000, entry.PaidByWorld(2));
        Assert.Equal(70, entry.TimeLeft);
        var money = restored.Player(1).Money;
        for (var i = 0; i < 71; i++)
            restored.Step();
        Assert.True(restored.Player(1).Research.Has(1));
        Assert.Equal(money, restored.Player(1).Money); // nothing paid twice
    }

    /// <summary>
    /// A version 5 snapshot of every paid queued topic ("NAME:progress", written when a topic besides the current one was paid or
    /// one was paused): BASIC paused with 30 ticks done, ODD researched with 50 done. Both are paid in full by this world and
    /// go on from there; the topic not paused finishes and nothing is paid twice.
    /// </summary>
    [Fact]
    public void A_version_5_snapshot_restores_every_paid_topic_with_its_progress()
    {
        var live = World();
        Labs(live, 1);
        live.Step();
        live.Issue(new ResearchCommand(1, 1));
        live.Issue(new ResearchCommand(1, 2));
        live.Issue(new PauseResearchCommand(1, 1, true));
        live.Step();
        var snapshot = live.CaptureSnapshot();
        snapshot.Version = 5;
        var player = snapshot.Players.Single(p => p.Id == 1);
        player.ResearchEntries = null;
        player.ResearchPayment = null;
        player.ResearchRunning = null;
        player.ResearchPaid = false;
        player.ResearchProgress = 0;
        player.ResearchStarted = [$"BASIC:{Fix.FromInt(30).Raw}", $"ODD:{Fix.FromInt(50).Raw}"];

        var restored = World();
        restored.ResearchSlot = 2;
        restored.ApplySnapshot(RoundTrip(snapshot));
        var research = restored.Player(1).Research;
        Assert.True(research.IsPaused(1));
        var basic = research.EntryOf(1)!;
        var odd = research.EntryOf(2)!;
        Assert.Equal((1000, 1000, 70), (basic.Price, basic.Paid, basic.TimeLeft));
        Assert.Equal(1000, basic.PaidByWorld(2));
        Assert.Equal((1000, 1000, 70), (odd.Price, odd.Paid, odd.TimeLeft));
        Assert.Equal(1000, odd.PaidByWorld(2));

        var money = restored.Player(1).Money;
        Run(restored, 71);
        Assert.True(research.Has(2)); // the topic not paused went on from its progress
        Assert.False(research.Has(1));
        Assert.Equal(70, research.EntryOf(1)!.TimeLeft); // the paused one stands
        Assert.Equal(money, restored.Player(1).Money); // nothing paid twice
    }

    /// <summary>
    /// A version 5 snapshot whose current topic, BASIC with 30 ticks done and paid, was granted by a script while queued: the
    /// port then kept it queued and current. Its payment and progress stay with BASIC, not with ODD behind it; on the next
    /// tick BASIC leaves the queue with its 1000 credits given back and ODD starts with nothing paid.
    /// </summary>
    [Fact]
    public void A_version_5_snapshot_keeps_the_payment_with_a_granted_current_topic()
    {
        var live = World();
        Labs(live, 1);
        live.Issue(new ResearchCommand(1, 1));
        live.Issue(new ResearchCommand(1, 2));
        Run(live, 2);
        var snapshot = live.CaptureSnapshot();
        snapshot.Version = 5;
        var player = snapshot.Players.Single(p => p.Id == 1);
        Assert.Equal(["BASIC", "ODD"], player.ResearchQueue);
        player.Research = [.. player.Research, "BASIC"];
        player.ResearchEntries = null;
        player.ResearchPayment = null;
        player.ResearchRunning = null;
        player.ResearchStarted = null;
        player.ResearchPaid = true;
        player.ResearchProgress = Fix.FromInt(30).Raw;

        var restored = World();
        restored.ApplySnapshot(RoundTrip(snapshot));
        var research = restored.Player(1).Research;
        Assert.Equal((1000, 70), (research.EntryOf(1)!.Paid, research.EntryOf(1)!.TimeLeft));
        Assert.Equal((0, 120), (research.EntryOf(2)!.Paid, research.EntryOf(2)!.TimeLeft));

        var money = restored.Player(1).Money;
        restored.Step();
        Assert.False(research.IsQueued(1));
        Assert.Equal(2, research.Current);
        var odd = research.EntryOf(2)!;
        Assert.True(odd.Paid > 0);
        Assert.Equal(money + 1000 - odd.Paid, restored.Player(1).Money);
    }

    /// <summary>
    /// A mission whose campaign base could not be started after the research was shared runs its own research again:
    /// <see cref="SimWorld.UnshareResearch"/> gives back the state it had (its completed topics) and its own steps pay and
    /// finish what it queues. A world whose research is not shared is left alone.
    /// </summary>
    [Fact]
    public void An_unshared_mission_runs_its_own_research_again()
    {
        var mission = World();
        var home = World();
        Labs(mission, 1);
        Labs(home, 1);
        var own = mission.Player(1).Research;
        mission.GrantResearch(1, 2);
        _ = new SharedResearch(1, [(2, home), (0, mission)]);
        Assert.Same(home.Player(1).Research, mission.Player(1).Research);

        mission.UnshareResearch(1);
        mission.UnshareResearch(1); // a second time: nothing to undo
        home.UnshareResearch(3); // a player never shared
        Assert.Same(own, mission.Player(1).Research);
        Assert.True(own.Has(2));

        mission.Step();
        mission.Issue(new ResearchCommand(1, 1));
        Run(mission, 102);
        Assert.True(own.Has(1));
        Assert.Equal(9000, mission.Player(1).Money);
        Assert.Equal(10000, home.Player(1).Money);
    }

    /// <summary>
    /// Three worlds by their centres 1 : 1 : 6 pay TINY's 4 credits at once (less than 19 ticks: the whole price), the small
    /// worlds first: 1 and 1 (each share rounded up to a credit), and the big one only the 2 still due, not its 3 (4 × 6 / 8).
    /// The topic is paid exactly and goes on without waiting for credits.
    /// </summary>
    [Fact]
    public void Shares_of_three_worlds_never_add_up_to_more_than_is_due()
    {
        var first = World();
        var second = World();
        var third = World();
        Labs(first, 1);
        Labs(second, 1);
        Labs(third, 6);
        var shared = new SharedResearch(1, [(2, third), (0, first), (1, second)]);
        void Step()
        {
            first.Step();
            second.Step();
            third.Step();
            shared.Tick();
        }

        Step();
        first.Issue(new ResearchCommand(1, 5));
        Step();
        Assert.Equal(9999, first.Player(1).Money);
        Assert.Equal(9999, second.Player(1).Money);
        Assert.Equal(9998, third.Player(1).Money);
        Assert.Equal(4, shared.State.EntryOf(5)!.Paid);
        Assert.False(shared.State.WaitingForCredits);
    }

    private static WorldSnapshot RoundTrip(WorldSnapshot snapshot) =>
        JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!;

    /// <summary>
    /// A snapshot carries the topics a script forbids (an empty list when none), a restore sets them exactly, and
    /// <see cref="SimWorld.RestoreResearchPermissions"/> sets them again after a script replayed its own decisions; a snapshot
    /// without the list (older) leaves them alone.
    /// </summary>
    [Fact]
    public void A_snapshot_keeps_the_forbidden_topics()
    {
        Assert.Empty(World().CaptureSnapshot().Players.Single(p => p.Id == 1).ResearchDisabled!);

        var live = World();
        live.SetResearchEnabled(1, 2, false);
        var snapshot = RoundTrip(live.CaptureSnapshot());
        Assert.Equal(["ODD"], snapshot.Players.Single(p => p.Id == 1).ResearchDisabled);

        var restored = World();
        restored.SetResearchEnabled(1, 1, false); // not forbidden in the snapshot: allowed again
        restored.ApplySnapshot(snapshot);
        Assert.False(restored.IsResearchDisabled(1, 1));
        Assert.True(restored.IsResearchDisabled(1, 2));

        // What a script decides after the snapshot is applied (the base script's replayed permissions) is overruled.
        restored.SetResearchEnabled(1, 2, true);
        restored.SetResearchEnabled(1, 1, false);
        restored.RestoreResearchPermissions(snapshot);
        Assert.False(restored.IsResearchDisabled(1, 1));
        Assert.True(restored.IsResearchDisabled(1, 2));

        snapshot.Players.Single(p => p.Id == 1).ResearchDisabled = null; // a snapshot before version 6
        restored.SetResearchEnabled(1, 2, true);
        restored.RestoreResearchPermissions(snapshot);
        Assert.False(restored.IsResearchDisabled(1, 2));
    }

    /// <summary>
    /// Three centres, all gone in one tick, with 69 ticks left: the original rescales once per centre, truncating each time
    /// (69 to 83 at two centres, to 97 at one, 97 at none); in one step from three to none it would be 98.
    /// </summary>
    [Fact]
    public void Losing_several_centres_in_one_tick_rescales_one_centre_at_a_time()
    {
        var world = World();
        Labs(world, 3);
        world.Step(); // the centres are counted
        world.Issue(new ResearchCommand(1, 1)); // 70 ticks at three centres
        world.Step(); // the first part paid, one tick done
        var entry = world.Player(1).Research.EntryOf(1)!;
        Assert.Equal(69, entry.TimeLeft);
        Assert.Equal(98, SimWorld.ScaleResearchTime(69, 3, 0));

        foreach (var lab in LabsOf(world))
            world.ScriptRemoveUnit(lab.Id);
        world.Step();
        Assert.Equal(97, entry.TimeLeft);
        Assert.Equal(SimWorld.ScaleResearchTime(SimWorld.ScaleResearchTime(SimWorld.ScaleResearchTime(70, 3, 2), 2, 1), 1, 0), entry.TimeTotal);
    }

    /// <summary>
    /// The topic researched is cancelled and queued again before the next step: it is a new entry, so it starts and pays its
    /// first part (1000 over 100 ticks in 20-tick steps is 200) on that step instead of inheriting the old countdown.
    /// </summary>
    [Fact]
    public void A_cancelled_and_queued_again_topic_starts_over()
    {
        var world = World();
        Labs(world, 1);
        world.Step();
        world.Issue(new ResearchCommand(1, 1));
        Run(world, 5);
        var research = world.Player(1).Research;
        Assert.Equal(200, research.EntryOf(1)!.Paid);
        Assert.Equal(9800, world.Player(1).Money);

        world.Issue(new CancelResearchCommand(1, 1)); // the 200 come back
        world.Issue(new ResearchCommand(1, 1));
        world.Step();
        var entry = research.EntryOf(1)!;
        Assert.Equal(200, entry.Paid); // the new entry's first part, paid at once
        Assert.Equal(99, entry.TimeLeft);
        Assert.Equal(9800, world.Player(1).Money);
        Assert.Equal(200, world.StatisticsOf(1).ResearchCost);
    }

    /// <summary>
    /// The topic researched is paused and resumed before the next step: the original's pause moves on to the next topic and
    /// the resume makes it current again (0x46F0F0), which zeroes the countdown, so it pays its start part at once (the 800
    /// left over the 90 ticks left in 20-tick steps is 200) instead of keeping the old countdown.
    /// </summary>
    [Fact]
    public void A_paused_and_resumed_topic_starts_its_payment_over()
    {
        var world = World();
        Labs(world, 1);
        world.Step();
        world.Issue(new ResearchCommand(1, 1));
        Run(world, 10);
        var entry = world.Player(1).Research.EntryOf(1)!;
        Assert.Equal((200, 90, 9800), (entry.Paid, entry.TimeLeft, world.Player(1).Money));

        world.Issue(new PauseResearchCommand(1, 1, true));
        world.Issue(new PauseResearchCommand(1, 1, false));
        world.Step();
        Assert.Equal((400, 89, 9600), (entry.Paid, entry.TimeLeft, world.Player(1).Money));
    }

    /// <summary>
    /// A topic queued before the one researched is resumed and paused again before the next step: the current topic changes
    /// to it and back, the original reselects the researched one through 0x46F0F0 and its payment starts over (not only when
    /// the researched topic itself is paused). ODD, 1000 CR over 120 ticks: 166 a part; after 10 steps 166 paid, 110 ticks
    /// left; the restart pays 834 / (110 / 20) = 166 at once.
    /// </summary>
    [Fact]
    public void A_topic_made_current_and_displaced_again_restarts_the_payment_of_the_one_researched()
    {
        var world = World();
        Labs(world, 1);
        world.Step();
        world.Issue(new ResearchCommand(1, 1));
        world.Issue(new PauseResearchCommand(1, 1, true)); // BASIC waits, paused, ahead of ODD in the queue
        world.Issue(new ResearchCommand(1, 2));
        Run(world, 10);
        var entry = world.Player(1).Research.EntryOf(2)!;
        Assert.Equal((166, 110, 9834), (entry.Paid, entry.TimeLeft, world.Player(1).Money));

        world.Issue(new PauseResearchCommand(1, 1, false)); // BASIC is current for a moment
        world.Issue(new PauseResearchCommand(1, 1, true)); // and ODD is current again
        world.Step();
        Assert.Equal((332, 109, 9668), (entry.Paid, entry.TimeLeft, world.Player(1).Money));
    }

    /// <summary>A command that leaves the topic researched alone (another topic queued behind it) keeps its payment going.</summary>
    [Fact]
    public void Queueing_behind_the_topic_researched_keeps_its_payment()
    {
        var world = World();
        Labs(world, 1);
        world.Step();
        world.Issue(new ResearchCommand(1, 1));
        Run(world, 10);
        var entry = world.Player(1).Research.EntryOf(1)!;
        Assert.Equal((200, 90, 9800), (entry.Paid, entry.TimeLeft, world.Player(1).Money));

        world.Issue(new ResearchCommand(1, 2));
        world.Step();
        Assert.Equal((200, 89, 9800), (entry.Paid, entry.TimeLeft, world.Player(1).Money));
    }

    /// <summary>A world in debt pays nothing for research (credits are never created, what was paid never goes down).</summary>
    [Fact]
    public void A_world_in_debt_pays_nothing()
    {
        var world = World(money: -100);
        Labs(world, 1);
        world.Step();
        world.Issue(new ResearchCommand(1, 1));
        var research = world.Player(1).Research;
        var paid = 0;
        for (var i = 0; i < 50; i++)
        {
            world.Step();
            Assert.Equal(-100, world.Player(1).Money);
            Assert.True(research.EntryOf(1)!.Paid >= paid);
            paid = research.EntryOf(1)!.Paid;
        }

        Assert.Equal(0, paid);
        Assert.True(research.WaitingForCredits);
        Assert.Equal(0, world.StatisticsOf(1).ResearchCost);
    }

    /// <summary>A chain's totals count the research centres of every world, as the research window does.</summary>
    [Fact]
    public void Chain_totals_count_the_centres_of_every_world()
    {
        var game = Campaign(); // three centres: one in the mission area, two in the base
        var chain = game.Mission.ResearchChain(1, 4)!;
        Assert.Equal([1, 4], chain);
        // BASIC 100 and CHAIN 60 ticks at three centres (70 %): 70 + 42.
        Assert.Equal((1600, 112), game.Mission.ResearchChainTotals(1, chain));
        Assert.Equal((1600, 112), game.Base.ResearchChainTotals(1, chain));
    }

    /// <summary>Centres only in the mission area: it pays the whole part, the base has no share and pays nothing.</summary>
    [Fact]
    public void A_world_without_centres_pays_nothing()
    {
        var mission = World();
        var home = World();
        Labs(mission, 1);
        var game = (mission, home, new SharedResearch(1, [(2, home), (0, mission)]));
        Step(game);
        mission.Issue(new ResearchCommand(1, 1));
        Step(game);
        var entry = game.Item3.State.EntryOf(1)!;
        Assert.Equal((200, 0), (entry.PaidByWorld(0), entry.PaidByWorld(2))); // 1000 over 100 ticks in 20-tick steps
        for (var i = 0; i < 100; i++)
            Step(game);
        Assert.True(game.Item3.State.Has(1));
        Assert.Equal(9000, mission.Player(1).Money);
        Assert.Equal(10000, home.Player(1).Money);
        Assert.Equal(1000, mission.StatisticsOf(1).ResearchCost);
        Assert.Equal(0, home.StatisticsOf(1).ResearchCost);
    }

    /// <summary>
    /// All centres lost in the middle of a topic: nothing is paid and the time stands still; when one comes back the topic
    /// starts again, its first payment due at once (the rest, 800, over 90 ticks in 20-tick steps is 200).
    /// </summary>
    [Fact]
    public void Research_stops_without_centres_and_starts_again_when_one_returns()
    {
        var world = World();
        Labs(world, 1);
        world.Step();
        world.Issue(new ResearchCommand(1, 1));
        Run(world, 10);
        var entry = world.Player(1).Research.EntryOf(1)!;
        Assert.Equal((200, 90, 9800), (entry.Paid, entry.TimeLeft, world.Player(1).Money));

        world.ScriptRemoveUnit(LabsOf(world).Single().Id);
        Run(world, 6);
        Assert.Equal((200, 90, 9800), (entry.Paid, entry.TimeLeft, world.Player(1).Money)); // the payment countdown (11 left) does not run

        AddLab(world, 0);
        world.Step();
        Assert.Equal((400, 89, 9600), (entry.Paid, entry.TimeLeft, world.Player(1).Money));
    }

    /// <summary>
    /// A cancel after the mission ended: the base alone holds an entry that slot 0 (the mission area, gone) paid for in part.
    /// The base gets its 222 back, the mission's 111 is dropped.
    /// </summary>
    [Fact]
    public void A_cancel_after_the_mission_ended_refunds_the_base_and_drops_the_missions_share()
    {
        var game = Campaign();
        game.Mission.Issue(new ResearchCommand(1, 1));
        Step(game); // 333 in all: the mission area pays 111, the base 222
        var snapshot = RoundTrip(game.Base.CaptureSnapshot());

        var home = World();
        home.ResearchSlot = 2;
        home.ApplySnapshot(snapshot);
        var shared = new SharedResearch(1, [(2, home)]);
        var entry = shared.State.EntryOf(1)!;
        Assert.Equal((111, 222), (entry.PaidByWorld(0), entry.PaidByWorld(2)));
        Assert.Equal(10000 - 222, home.Player(1).Money);

        home.Issue(new CancelResearchCommand(1, 1));
        home.Step();
        shared.Tick();
        Assert.Empty(shared.State.Queue);
        Assert.Equal(10000, home.Player(1).Money);
        for (var i = 0; i < 30; i++)
        {
            home.Step();
            shared.Tick();
        }

        Assert.Equal(10000, home.Player(1).Money); // the mission's share did not come to the base
    }

    /// <summary>
    /// The time is up but the price is not paid: ODD at three centres takes 84 ticks and pays 86 four times, the rest comes
    /// with the fifth payment (tick 85, no time left). With 100 credits left it pays its part (86) and 14 of the rest
    /// (570), then waits at no time left: the next payment is at tick 106, and it is done with that.
    /// </summary>
    [Fact]
    public void A_topic_whose_time_is_up_waits_for_the_rest_of_its_price()
    {
        var world = World();
        Labs(world, 3);
        world.Step();
        world.Issue(new ResearchCommand(1, 2));
        Run(world, 84); // 86 paid at ticks 1, 22, 43 and 64
        var research = world.Player(1).Research;
        var entry = research.EntryOf(2)!;
        Assert.Equal((344, 0, 10000 - 344), (entry.Paid, entry.TimeLeft, world.Player(1).Money));

        world.SetMoney(1, 100);
        world.Step(); // tick 85: the part 86, then 14 of the 570
        Assert.Equal((444, 0, 0), (entry.Paid, entry.TimeLeft, world.Player(1).Money));
        Assert.True(research.WaitingForCredits);

        world.SetMoney(1, 10000);
        Run(world, 20); // ticks 86 to 105: held until the next payment
        Assert.False(research.Has(2));
        Assert.Equal((444, 0, 10000), (entry.Paid, entry.TimeLeft, world.Player(1).Money));

        world.Step(); // tick 106: the part 86 and the 470 left
        Assert.True(research.Has(2));
        Assert.Equal(10000 - 86 - 470, world.Player(1).Money);
    }

    /// <summary>
    /// A payment is shared in at most ten rounds (0x46F5C0). One centre in each of two worlds, the mission area without credits:
    /// HUGE (25 ticks, 21 at two centres) is paid whole at once, 1,000,000. The rich base pays half in the first round, a
    /// quarter in the second (its share of what is still due) and so on; the ten rounds leave 977 due (15,625 after six
    /// rounds, then 7,813, 3,907, 1,954, 977), so the payment counts as short though the base could pay it.
    /// </summary>
    [Fact]
    public void A_payment_is_shared_in_ten_rounds_at_most()
    {
        var mission = World(money: 0);
        var home = World(money: 5_000_000);
        Labs(mission, 1);
        Labs(home, 1);
        var game = (mission, home, new SharedResearch(1, [(2, home), (0, mission)]));
        Step(game);
        mission.Issue(new ResearchCommand(1, 3));
        Step(game);
        var research = game.Item3.State;
        var entry = research.EntryOf(3)!;
        Assert.Equal(21, entry.TimeTotal);
        Assert.Equal(999_023, entry.Paid);
        Assert.Equal((0, 999_023), (entry.PaidByWorld(0), entry.PaidByWorld(2)));
        Assert.Equal(5_000_000 - 999_023, home.Player(1).Money);
        Assert.True(research.WaitingForCredits);
        Assert.Equal(21, entry.TimeLeft); // held: no time done
    }

    /// <summary>
    /// A completion the shared tick made after the base's step is announced with the base's next step; a capture in between
    /// carries it, so the restored base still counts it (research statistics, score, notice).
    /// </summary>
    [Fact]
    public void A_base_captured_between_the_shared_tick_and_its_step_still_announces_the_completion()
    {
        var game = Campaign();
        game.Mission.Issue(new ResearchCommand(1, 1));
        for (var tick = 1; tick <= 71; tick++)
            Step(game);
        Assert.True(game.Shared.State.Has(1));
        Assert.DoesNotContain(game.Base.Events, e => e is ResearchCompleted); // not announced yet
        var snapshot = RoundTrip(game.Base.CaptureSnapshot());
        Assert.Equal(["BASIC"], snapshot.Players.Single(p => p.Id == 1).ResearchAnnounced);

        var home = World();
        home.ResearchSlot = 2;
        home.ApplySnapshot(snapshot);
        Assert.Equal(["BASIC"], home.CaptureSnapshot().Players.Single(p => p.Id == 1).ResearchAnnounced); // captured again before stepping
        Assert.Equal(0, home.StatisticsOf(1).Researches);
        home.Step();
        Assert.Contains(home.Events, e => e is ResearchCompleted { Player: 1, ResearchId: 1 });
        Assert.Equal(1, home.StatisticsOf(1).Researches);
        Assert.Null(home.CaptureSnapshot().Players.Single(p => p.Id == 1).ResearchAnnounced); // announced once
    }

    /// <summary>Which topics are completed, which are forbidden and the worlds' payment order are in the state hash.</summary>
    [Fact]
    public void The_hash_covers_completed_and_forbidden_topics_and_the_payment_order()
    {
        // Completed topics: the same number, not the same ones.
        var first = World();
        var second = World();
        first.GrantResearch(1, 1);
        second.GrantResearch(1, 2);
        Assert.NotEqual(first.StateHash(), second.StateHash());
        second = World();
        second.GrantResearch(1, 1);
        Assert.Equal(first.StateHash(), second.StateHash());

        // A forbidden topic.
        var allowed = World();
        var forbidden = World();
        forbidden.SetResearchEnabled(1, 1, false);
        Assert.NotEqual(allowed.StateHash(), forbidden.StateHash());
        forbidden.SetResearchEnabled(1, 1, true);
        Assert.Equal(allowed.StateHash(), forbidden.StateHash());

        // The payment order (which way round the worlds pay first) flips with every payment and stays when the topic is cancelled:
        // one payment before the cancel against two (the countdown to the next one is the same).
        var odd = Cancelled(10);
        var even = Cancelled(30);
        Assert.Equal(odd.Player(1).Money, even.Player(1).Money);
        Assert.Empty(odd.Player(1).Research.Queue);
        Assert.Empty(even.Player(1).Research.Queue);
        Assert.Equal(odd.Tick, even.Tick);
        Assert.NotEqual(odd.StateHash(), even.StateHash());
    }

    /// <summary>
    /// ODD (1000 CR, 120 ticks) done in six payments on one centre leaves the worlds' order at "descending"; with the centre
    /// then lost the payment fields (countdown, part) must not outlive the topic: the snapshot restored onto a fresh world
    /// hashes as the original and captures again the same.
    /// </summary>
    [Fact]
    public void A_snapshot_after_a_topic_and_its_centre_are_gone_restores_to_the_same_hash()
    {
        var live = World();
        Labs(live, 1);
        live.Issue(new ResearchCommand(1, 2));
        Run(live, 130);
        Assert.True(live.Player(1).Research.Has(2));
        live.ScriptRemoveUnit(LabsOf(live)[0].Id);
        Run(live, 3);
        Assert.Empty(live.Player(1).Research.Queue);

        var snapshot = RoundTrip(live.CaptureSnapshot());
        var payment = snapshot.Players.Single(p => p.Id == 1).ResearchPayment;
        Assert.True(payment == null || payment.Take(3).All(v => v == 0), "the countdown, the part and the wait are cleared with the topic");
        var restored = World();
        restored.ApplySnapshot(snapshot);
        Assert.Equal(live.StateHash(), restored.StateHash());
        Assert.Equal(JsonSerializer.Serialize(snapshot), JsonSerializer.Serialize(restored.CaptureSnapshot()));
    }

    /// <summary>A payment field that is not at its default is written to a snapshot even with nothing queued or counted.</summary>
    [Fact]
    public void A_snapshot_keeps_any_payment_field_that_is_not_at_its_default()
    {
        var source = World();
        source.GrantResearch(1, 1);
        var snapshot = RoundTrip(source.CaptureSnapshot());
        Assert.Null(snapshot.Players.Single(p => p.Id == 1).ResearchPayment); // nothing to keep yet
        snapshot.Players.Single(p => p.Id == 1).ResearchPayment = [5, 166, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

        var restored = World();
        restored.ApplySnapshot(snapshot);
        var again = RoundTrip(restored.CaptureSnapshot());
        Assert.Equal([5, 166, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], again.Players.Single(p => p.Id == 1).ResearchPayment);
        Assert.NotEqual(source.StateHash(), restored.StateHash());
    }

    /// <summary>
    /// The research centres as last counted decide the time of the next topic queued, so they are in the hash even when the
    /// player has nothing queued, completed or forbidden (a negative control: only the stored count differs).
    /// </summary>
    [Fact]
    public void The_hash_covers_the_stored_centre_count_of_an_idle_player()
    {
        ulong HashWith(int[]? centres)
        {
            var snapshot = RoundTrip(World().CaptureSnapshot());
            snapshot.Players.Single(p => p.Id == 1).ResearchPayment = centres == null ? null : [0, 0, 0, 0, .. centres, 0, 0, 0, 0];
            var world = World();
            world.ApplySnapshot(snapshot);
            return world.StateHash();
        }

        var none = HashWith(null);
        var one = HashWith([1, 0, 0, 0]);
        var two = HashWith([2, 0, 0, 0]);
        var oneInAnotherWorld = HashWith([0, 1, 0, 0]);
        Assert.Equal(none, HashWith([0, 0, 0, 0]));
        Assert.NotEqual(none, one);
        Assert.NotEqual(one, two);
        Assert.NotEqual(one, oneInAnotherWorld);
    }

    /// <summary>BASIC researched for <paramref name="ticks"/>, then cancelled; the world goes on to tick 61.</summary>
    private static SimWorld Cancelled(int ticks)
    {
        var world = World();
        Labs(world, 1);
        world.Step();
        world.Issue(new ResearchCommand(1, 1));
        Run(world, ticks);
        world.Issue(new CancelResearchCommand(1, 1));
        Run(world, 61 - world.Tick);
        return world;
    }

    /// <summary>The scripted two-world game of the determinism tests, by the mission world's tick before the step.</summary>
    private static void Script(SimWorld mission, SimWorld home, int tick)
    {
        switch (tick)
        {
            case 1: home.Issue(new ResearchCommand(1, 4, Chain: true)); break; // BASIC, then CHAIN
            case 10: mission.Issue(new ResearchCommand(1, 2)); break;
            case 30: home.Issue(new PauseResearchCommand(1, 1, true)); break; // ODD goes first
            case 60: AddLab(mission, 1); break;
            case 80: mission.Issue(new PauseResearchCommand(1, 1, false)); break;
            case 120: mission.Issue(new CancelResearchCommand(1, 2)); break;
            case 150: home.ScriptRemoveUnit(LabsOf(home)[0].Id); break;
            case 190: mission.SetMoney(1, 100); break; // short of credits
            case 230: mission.SetMoney(1, 10000); break;
        }
    }

    private static List<(int Tick, ulong Mission, ulong Base)> Play((SimWorld Mission, SimWorld Base, SharedResearch Shared) game, int until, Action<(SimWorld Mission, SimWorld Base, SharedResearch Shared)>? after = null)
    {
        var hashes = new List<(int, ulong, ulong)>();
        while (game.Mission.Tick < until)
        {
            Script(game.Mission, game.Base, game.Mission.Tick);
            Step(game);
            hashes.Add((game.Mission.Tick, game.Mission.StateHash(), game.Base.StateHash()));
            after?.Invoke(game);
        }

        return hashes;
    }

    /// <summary>
    /// The same scripted two-world game (queue chains, pauses, a cancel, a centre coming and going, short credits, payments)
    /// twice gives the same state hash in both worlds on every tick; and the home base captured in the middle of it, restored
    /// onto a fresh base world next to a fresh mission world, goes on with the same hashes.
    /// </summary>
    [Fact]
    public void Two_worlds_play_deterministically_and_a_restored_base_goes_on_the_same()
    {
        const int end = 400, captured = 100;
        WorldSnapshot? snapshot = null;
        var missionMoney = 0;
        var live = Campaign();
        var first = Play(live, end, game =>
        {
            if (game.Mission.Tick != captured)
                return;
            snapshot = RoundTrip(game.Base.CaptureSnapshot());
            missionMoney = game.Mission.Player(1).Money;
        });
        var second = Play(Campaign(), end);
        Assert.Equal(first, second);
        Assert.Equal(end - 1, first.Count);
        Assert.True(live.Shared.State.Has(1) && live.Shared.State.Has(4)); // the script's research really ran
        Assert.False(live.Shared.State.IsQueued(2)); // ODD was cancelled

        var mission = World();
        Labs(mission, 1);
        AddLab(mission, 1);
        Run(mission, captured);
        mission.SetMoney(1, missionMoney);
        var home = World();
        home.ResearchSlot = 2;
        home.ApplySnapshot(snapshot!);
        var again = Play((mission, home, new SharedResearch(1, [(2, home), (0, mission)])), end);
        Assert.Equal(first.Where(h => h.Tick > captured).ToList(), again);
    }
}
