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

    /// <summary>1 BASIC 1000 CR, 100 ticks; 2 ODD 1000 CR, 120 ticks.</summary>
    private static SimWorld World(int money = 10000)
    {
        var world = new SimWorld(new NavGrid(32, 32), seed: 9)
        {
            ResearchCatalog = new Dictionary<int, ResearchDef>
            {
                [1] = new(1, "BASIC", 1000, 100, []),
                [2] = new(2, "ODD", 1000, 120, []),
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
        return (mission, home, shared);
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
}
