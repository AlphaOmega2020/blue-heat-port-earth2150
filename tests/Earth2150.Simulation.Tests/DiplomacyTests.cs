using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Net;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Diplomacy during a game (SimWorld.Diplomacy), with the rules read from Earth2150.exe (docs/ROADMAP.md "Diplomacy"):
/// offers and answers, one-sided enemy and neutral, breaking alliances, computer players' answers (RejectAlliance),
/// what relations do to combat and vision, gifts of credits and units with the scripts' prohibitions and the unit limit,
/// the statistics, allied victory, snapshots, the state hash, the command codec and the chat recipients.
/// </summary>
public class DiplomacyTests
{
    private static WeaponStats Cannon() => new() { Id = "TESTGUN", Range = Fix.FromInt(6), Damage = 50, ShootDelay = 10, ProjectileSpeed = Fix.FromRatio(1, 2) };

    private static UnitStats Tank(bool armed = false, int sight = 8) =>
        new() { MaxHp = 400, SightRadius = sight, Speed = Fix.FromInt(2), Cost = 500, Military = armed, Weapons = armed ? [Cannon()] : [] };

    /// <summary>Players 1, 2 and 3 with 2000 credits each (an account makes a player slot known).</summary>
    private static SimWorld World()
    {
        var world = new SimWorld(new NavGrid(40, 40), seed: 21) { StatsResolver = _ => Tank() };
        foreach (var player in new[] { 1, 2, 3 })
            world.SetMoney(player, 2000);
        return world;
    }

    private static List<SimEvent> Run(SimWorld world, int ticks = 1)
    {
        var log = new List<SimEvent>();
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            log.AddRange(world.Events);
        }

        return log;
    }

    private static List<SimEvent> Apply(SimWorld world, params Command[] commands)
    {
        foreach (var command in commands)
            world.Issue(command);
        return Run(world);
    }

    private static void Ally(SimWorld world, int a, int b)
    {
        Apply(world, new RequestAllianceCommand(a, b));
        Apply(world, new AnswerAllianceCommand(b, a, Accept: true));
        Assert.True(world.AreAllied(a, b));
    }

    // ---------------------------------------------------------------- offers and answers

    [Fact]
    public void An_alliance_needs_an_offer_and_the_others_consent()
    {
        var world = World();
        var log = Apply(world, new RequestAllianceCommand(1, 2));

        Assert.Contains(log, e => e is AllianceRequested { From: 1, To: 2 });
        Assert.True(world.HasAllianceRequest(1, 2));
        Assert.Equal(DiplomaticStatus.Waiting, world.StatusTowards(1, 2));
        Assert.Equal(DiplomaticStatus.Enemy, world.StatusTowards(2, 1));
        Assert.True(world.AreHostile(1, 2)); // an offer alone changes nothing
        Assert.True(world.AreHostile(2, 1));

        log = Apply(world, new AnswerAllianceCommand(2, 1, Accept: true));

        Assert.Contains(log, e => e is RelationChanged { Player: 1, Other: 2, Relation: Relation.Ally, Mutual: true });
        Assert.True(world.AreAllied(1, 2));
        Assert.False(world.HasAllianceRequest(1, 2));
        Assert.Equal(DiplomaticStatus.Ally, world.StatusTowards(1, 2));
        Assert.Equal(DiplomaticStatus.Ally, world.StatusTowards(2, 1));
        Assert.False(world.AreHostile(1, 2));
        Assert.False(world.AreHostile(2, 1));
        Assert.True(world.AreHostile(1, 3)); // a third player is not part of it
    }

    [Fact]
    public void A_rejected_offer_tells_the_requester_and_changes_nothing()
    {
        var world = World();
        Apply(world, new RequestAllianceCommand(1, 2));
        var log = Apply(world, new AnswerAllianceCommand(2, 1, Accept: false));

        Assert.Contains(log, e => e is AllianceRejected { From: 1, To: 2 });
        Assert.DoesNotContain(log, e => e is RelationChanged);
        Assert.False(world.HasAllianceRequest(1, 2));
        Assert.Equal(Relation.Enemy, world.RelationTowards(1, 2));
        Assert.Equal(Relation.Enemy, world.RelationTowards(2, 1));
    }

    [Fact]
    public void Answers_without_an_offer_and_orders_for_others_are_ignored()
    {
        var world = World();
        var log = Apply(world,
            new AnswerAllianceCommand(2, 1, Accept: true), // no offer
            new RequestAllianceCommand(1, 1), // oneself
            new RequestAllianceCommand(1, 9), // a slot that is not in the game
            new DeclareRelationCommand(1, 2, Relation.Enemy)); // already

        Assert.DoesNotContain(log, e => e is AllianceRequested or AllianceRejected or RelationChanged);
        Assert.Empty(world.AllianceRequests);
        Assert.Equal(0, world.DiplomacyActions);
        Assert.Equal(Relation.Enemy, world.RelationTowards(2, 1));
    }

    [Fact]
    public void Enemy_and_neutral_are_one_sided_but_break_an_alliance_for_both()
    {
        var world = World();
        // Neutral towards an enemy: only that player's view changes.
        var log = Apply(world, new DeclareRelationCommand(1, 3, Relation.Neutral));
        Assert.Contains(log, e => e is RelationChanged { Player: 1, Other: 3, Relation: Relation.Neutral, Mutual: false });
        Assert.Equal(Relation.Neutral, world.RelationTowards(1, 3));
        Assert.Equal(Relation.Enemy, world.RelationTowards(3, 1));
        Assert.False(world.AreHostile(1, 3));
        Assert.True(world.AreHostile(3, 1));

        // Breaking an alliance: both take the new relation (0x46FE5x: the partner's mask too).
        Ally(world, 1, 2);
        log = Apply(world, new DeclareRelationCommand(2, 1, Relation.Neutral));
        Assert.Contains(log, e => e is RelationChanged { Player: 2, Other: 1, Relation: Relation.Neutral, Mutual: true });
        Assert.Equal(Relation.Neutral, world.RelationTowards(1, 2));
        Assert.Equal(Relation.Neutral, world.RelationTowards(2, 1));

        // From neutral to enemy is one-sided again.
        Apply(world, new DeclareRelationCommand(1, 2, Relation.Enemy));
        Assert.Equal(Relation.Enemy, world.RelationTowards(1, 2));
        Assert.Equal(Relation.Neutral, world.RelationTowards(2, 1));

        // An ally broken by declaring it an enemy.
        Ally(world, 1, 3);
        Apply(world, new DeclareRelationCommand(3, 1, Relation.Enemy));
        Assert.Equal(Relation.Enemy, world.RelationTowards(1, 3));
        Assert.Equal(Relation.Enemy, world.RelationTowards(3, 1));
    }

    [Fact]
    public void Declaring_withdraws_the_own_offer_and_allying_is_only_an_offer()
    {
        var world = World();
        Apply(world, new RequestAllianceCommand(1, 2));
        Apply(world, new DeclareRelationCommand(1, 2, Relation.Enemy)); // already an enemy: the offer goes all the same
        Assert.False(world.HasAllianceRequest(1, 2));
        Assert.True(world.DiplomacyActions > 0);

        // "Ally" declared is an offer, never an alliance by itself.
        var log = Apply(world, new DeclareRelationCommand(1, 2, Relation.Ally));
        Assert.Contains(log, e => e is AllianceRequested { From: 1, To: 2 });
        Assert.Equal(Relation.Enemy, world.RelationTowards(1, 2));

        // Offers crossing each other: an accepted one clears both.
        Apply(world, new RequestAllianceCommand(2, 1));
        Assert.Equal(2, world.AllianceRequests.Count);
        Apply(world, new AnswerAllianceCommand(2, 1, Accept: true));
        Assert.True(world.AreAllied(1, 2));
        Assert.Empty(world.AllianceRequests);
    }

    // ---------------------------------------------------------------- computer players

    [Fact]
    public void Computer_players_reject_humans_by_default_and_accept_with_RejectAlliance_off()
    {
        var world = World();
        world.SetComputerPlayer(2);
        // The engine starts computer players with every feature bit, RejectAlliance (0x80000000) included.
        var log = Apply(world, new RequestAllianceCommand(1, 2));
        Assert.Contains(log, e => e is AllianceRejected { From: 1, To: 2 });
        Assert.False(world.HasAllianceRequest(1, 2)); // answered at once
        Assert.False(world.AcceptsAllianceFrom(2, 1));
        Assert.Equal(Relation.Enemy, world.RelationTowards(2, 1));

        // A script clears the bit (EnableAIFeatures(aiRejectAlliance, false)): it accepts at once.
        world.Scripting.Player(2).Ai.SetFeatures(AiFeatures.RejectAlliance, false);
        log = Apply(world, new RequestAllianceCommand(1, 2));
        Assert.Contains(log, e => e is RelationChanged { Player: 1, Other: 2, Relation: Relation.Ally, Mutual: true });
        Assert.True(world.AreAllied(1, 2));
        Assert.Empty(world.AllianceRequests);
    }

    [Fact]
    public void Computer_players_always_accept_each_other()
    {
        var world = World();
        world.SetComputerPlayer(2);
        world.SetComputerPlayer(3);
        Assert.True(world.Scripting.Player(2).Ai.Has(AiFeatures.RejectAlliance));
        Apply(world, new RequestAllianceCommand(3, 2));
        Assert.True(world.AreAllied(2, 3));
        // A human answering a computer's offer works as between humans.
        Apply(world, new RequestAllianceCommand(3, 1));
        Assert.True(world.HasAllianceRequest(3, 1));
    }

    // ---------------------------------------------------------------- what relations do

    [Fact]
    public void Allies_and_neutral_players_hold_fire_and_only_allies_share_vision()
    {
        var world = World();
        Ally(world, 1, 2); // before the units meet: no shot in flight from before
        var gun = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: Tank(armed: true));
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(13, 10), stats: Tank());
        var scout = world.SpawnUnit("C", 2, FixVec2.CellCenter(35, 35), stats: Tank(sight: 3));
        Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.Equal(target.MaxHp, target.Hp);
        Assert.True(world.IsVisibleTo(1, scout)); // the ally's units, wherever they are
        Assert.True(world.IsCellVisible(1, 35, 35)); // and what they see

        // Neutral: no shooting, but no vision either.
        Apply(world, new DeclareRelationCommand(1, 2, Relation.Neutral));
        Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.Equal(target.MaxHp, target.Hp);
        Assert.False(world.IsCellVisible(1, 35, 35));
        Assert.False(world.IsVisibleTo(1, scout));

        // Enemies again: it fires.
        Apply(world, new DeclareRelationCommand(1, 2, Relation.Enemy));
        Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.True(target.Hp < target.MaxHp);
        Assert.True(gun.IsAlive);
    }

    [Fact]
    public void Allied_victory_follows_the_alliances_of_the_moment()
    {
        var world = World();
        world.SpawnUnit("A", 1, FixVec2.CellCenter(5, 5), stats: Tank());
        world.SpawnUnit("B", 2, FixVec2.CellCenter(35, 5), stats: Tank());
        var c = world.SpawnUnit("C", 3, FixVec2.CellCenter(5, 35), stats: Tank());
        Apply(world, new DeclareRelationCommand(1, 2, Relation.Neutral), new DeclareRelationCommand(2, 1, Relation.Neutral));
        world.ScriptKillUnit(c.Id);
        var log = Run(world, 2 * SimWorld.TicksPerSecond);
        Assert.Contains(log, e => e is PlayerDefeated { Player: 3 });
        Assert.Null(world.Winner); // two neutral players left: the game goes on

        Ally(world, 1, 2);
        Run(world, 2 * SimWorld.TicksPerSecond);
        Assert.Equal([1, 2], world.Winners);
    }

    // ---------------------------------------------------------------- gifts

    [Fact]
    public void Credits_go_to_allies_only_and_at_most_what_the_giver_has()
    {
        var world = World();
        world.SetMoney(1, 1500);
        Apply(world, new GiveMoneyCommand(1, 2, 1000)); // not an ally
        Assert.Equal(1500, world.Player(1).Money);
        Assert.Equal(2000, world.Player(2).Money);

        Ally(world, 1, 2);
        var log = Apply(world, new GiveMoneyCommand(1, 2, 1000), new GiveMoneyCommand(1, 2, -50));
        Assert.Contains(log, e => e is MoneyGiven { From: 1, To: 2, Amount: 1000 });
        Assert.Equal(500, world.Player(1).Money);
        Assert.Equal(3000, world.Player(2).Money);

        log = Apply(world, new GiveMoneyCommand(1, 2, 5000)); // only what is there
        Assert.Contains(log, e => e is MoneyGiven { Amount: 500 });
        Assert.Equal(0, world.Player(1).Money);
        Assert.Equal(3500, world.Player(2).Money);

        // The statistics: "Credits gesendet" (+0x34) and spent for the giver, income category 2 for the receiver.
        Assert.Equal(1500, world.StatisticsOf(1).MoneyGiven);
        Assert.Equal(1500, world.StatisticsOf(1).MoneySpent);
        Assert.Equal(1500, world.StatisticsOf(2).MoneyReceived);
        Assert.Equal(0, world.StatisticsOf(2).MoneyGiven);
    }

    [Fact]
    public void Vehicles_change_hands_in_place_buildings_never()
    {
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank(armed: true));
        var other = world.SpawnUnit("THEIRS", 3, FixVec2.CellCenter(30, 30), stats: Tank());
        var building = world.SpawnStructure("DEPOT", 1, (20, 20), 0, new UnitStats { MaxHp = 900, Structure = new StructureStats() }, [(20, 20), (21, 20)]);
        world.ScriptDamageUnit(tank.Id, 100);
        world.Issue(new MoveCommand(1, [tank.Id], 30, 10));
        Run(world, 3);

        Apply(world, new GiveUnitsCommand(1, 2, [tank.Id])); // not an ally yet
        Assert.Equal(1, tank.Owner);

        Ally(world, 1, 2);
        var log = Apply(world, new GiveUnitsCommand(1, 2, [tank.Id, building.Id, other.Id, 999]));
        Assert.Contains(log, e => e is UnitsGiven { From: 1, To: 2 } given && given.UnitIds.SequenceEqual([tank.Id]));
        Assert.Same(tank, world.Find(tank.Id)); // the same unit, the same id
        Assert.Equal(2, tank.Owner);
        Assert.Equal(300, tank.Hp);
        Assert.Equal(UnitOrder.Idle, tank.Order); // it stops what it was doing for its old owner
        Assert.Equal(1, building.Owner);
        Assert.Equal(3, other.Owner);

        // Counted apart from the score's units received (+0x58): given away (+0x68) and received as a gift (+0x5C).
        Assert.Equal(1, world.StatisticsOf(1).UnitsGivenAway);
        Assert.Equal(1, world.StatisticsOf(2).UnitsReceivedAsGift);
        Assert.Equal(0, world.StatisticsOf(2).UnitsReceived);

        // The new owner commands it; the old one no longer does.
        Apply(world, new MoveCommand(1, [tank.Id], 5, 5));
        Assert.Equal(UnitOrder.Idle, tank.Order);
        Apply(world, new MoveCommand(2, [tank.Id], 5, 5));
        Assert.Equal(UnitOrder.Move, tank.Order);
    }

    [Fact]
    public void Scripts_forbid_gifts_for_the_giver()
    {
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank());
        Ally(world, 1, 2);
        // Arena: SetAllowGiveUnits(0) for every player; MoneyMoneyMoney: SetAllowGiveMoney(0).
        world.Scripting.Player(1).AllowGiveUnits = false;
        world.Scripting.Player(1).AllowGiveMoney = false;
        Assert.False(world.AllowsGivingUnits(1));
        Assert.False(world.AllowsGivingMoney(1));
        Assert.True(world.AllowsGivingMoney(2));
        Apply(world, new GiveUnitsCommand(1, 2, [tank.Id]), new GiveMoneyCommand(1, 2, 500));
        Assert.Equal(1, tank.Owner);
        Assert.Equal(2000, world.Player(1).Money);

        // The receiver's own prohibition does not matter (the original checks the giver, 0x4CA66E / 0x4CA768).
        world.Scripting.Player(1).AllowGiveMoney = true;
        world.Scripting.Player(2).AllowGiveMoney = false;
        Apply(world, new GiveMoneyCommand(1, 2, 500));
        Assert.Equal(1500, world.Player(1).Money);
    }

    [Fact]
    public void A_military_unit_needs_room_in_the_receivers_unit_limit()
    {
        var world = World();
        world.OriginalUnitLimit = true;
        var armed = world.SpawnUnit("ARMED", 1, FixVec2.CellCenter(10, 10), stats: Tank(armed: true));
        var civil = world.SpawnUnit("CIVIL", 1, FixVec2.CellCenter(12, 10), stats: Tank());
        Ally(world, 1, 2);
        world.Scripting.Player(2).MilitaryUnitsLimit = 400; // less than the armed one's 500 CR
        Apply(world, new GiveUnitsCommand(1, 2, [armed.Id, civil.Id]));
        Assert.Equal(1, armed.Owner);
        Assert.Equal(2, civil.Owner); // not military: no limit

        world.Scripting.Player(2).MilitaryUnitsLimit = 600;
        Apply(world, new GiveUnitsCommand(1, 2, [armed.Id]));
        Assert.Equal(2, armed.Owner);
        Assert.Equal(500, world.MilitaryLimitUsed(2)); // the receiver's limit counts it now
        Assert.Equal((int?)100, world.MilitaryLimitLeft(2));
    }

    // ---------------------------------------------------------------- determinism

    private static readonly Command[] Script =
    [
        new RequestAllianceCommand(1, 2), new RequestAllianceCommand(3, 1), new AnswerAllianceCommand(2, 1, true), new GiveMoneyCommand(1, 2, 700),
        new DeclareRelationCommand(2, 3, Relation.Neutral), new GiveUnitsCommand(2, 1, [2]), new DeclareRelationCommand(1, 2, Relation.Enemy),
    ];

    private static SimWorld Played(int upTo = int.MaxValue)
    {
        var world = World();
        world.SpawnUnit("A", 1, FixVec2.CellCenter(5, 5), stats: Tank());
        world.SpawnUnit("B", 2, FixVec2.CellCenter(8, 5), stats: Tank());
        world.SpawnUnit("C", 3, FixVec2.CellCenter(5, 35), stats: Tank());
        for (var i = 0; i < Script.Length; i++)
        {
            if (i < upTo)
                Apply(world, CommandCodec.FromJson(CommandCodec.ToJson(Script[i]))); // through the replay and network format
            else
                Run(world); // the same ticks without the order
        }

        Run(world, 10);
        return world;
    }

    [Fact]
    public void Diplomacy_commands_round_trip_and_replay_to_the_same_state()
    {
        foreach (var command in Script)
            Assert.Equal(CommandCodec.ToJson(command), CommandCodec.ToJson(CommandCodec.FromJson(CommandCodec.ToJson(command))));
        var a = Played();
        var b = Played();
        Assert.Equal(a.StateHash(), b.StateHash());
        Assert.Equal(7, a.DiplomacyActions);
        Assert.Equal(1, a.Find(2)!.Owner); // unit 2 went from player 2 to player 1
        Assert.Equal(Relation.Enemy, a.RelationTowards(2, 1)); // broken both ways
        Assert.True(a.HasAllianceRequest(3, 1));

        // Each step changes the hash: relations, offers and gifts are part of the state.
        var hashes = Enumerable.Range(0, Script.Length + 1).Select(n => Played(n).StateHash()).ToList();
        Assert.Equal(hashes.Count, hashes.Distinct().Count());
    }

    [Fact]
    public void Without_diplomacy_the_state_hash_stays_as_before()
    {
        var plain = World();
        var tried = World();
        plain.SpawnUnit("A", 1, FixVec2.CellCenter(5, 5), stats: Tank());
        tried.SpawnUnit("A", 1, FixVec2.CellCenter(5, 5), stats: Tank());
        Run(plain, 5);
        Apply(tried, new GiveMoneyCommand(1, 2, 500), new AnswerAllianceCommand(2, 1, true)); // nothing to do
        Run(tried, 4);
        Assert.Equal(plain.StateHash(), tried.StateHash());
        Assert.Null(tried.CaptureSnapshot().Diplomacy);
    }

    [Fact]
    public void Snapshots_carry_relations_offers_and_the_diplomacy_log()
    {
        var live = Played();
        var json = JsonSerializer.Serialize(live.CaptureSnapshot());
        var restored = new SimWorld(new NavGrid(40, 40), seed: 21) { StatsResolver = _ => Tank() };
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);

        Assert.Equal(live.StateHash(), restored.StateHash());
        Assert.True(restored.HasAllianceRequest(3, 1));
        Assert.Equal(Relation.Enemy, restored.RelationTowards(1, 2));
        Assert.Equal(Relation.Neutral, restored.RelationTowards(2, 3));
        Assert.Equal(live.DiplomacyActions, restored.DiplomacyActions);
        Assert.Equal(live.StatisticsOf(1).MoneyGiven, restored.StatisticsOf(1).MoneyGiven);
        Assert.Equal(live.StatisticsOf(2).UnitsGivenAway, restored.StatisticsOf(2).UnitsGivenAway);

        // Both go on alike.
        foreach (var world in new[] { live, restored })
            Apply(world, new AnswerAllianceCommand(1, 3, true), new GiveMoneyCommand(3, 1, 300));
        Assert.Equal(live.StateHash(), restored.StateHash());
        Assert.True(restored.AreAllied(1, 3));
    }

    // ---------------------------------------------------------------- chat recipients

    [Fact]
    public void Chat_lines_carry_their_readers()
    {
        var all = new ChatMessage(2, "Anna", "hi");
        var allies = new ChatMessage(2, "Anna", "psst", (1 << 1) | (1 << 4));
        Assert.True(all.IsFor(7));
        Assert.True(allies.IsFor(1) && allies.IsFor(4) && allies.IsFor(2)); // the sender sees its own line
        Assert.False(allies.IsFor(3));
        foreach (var message in new[] { all, allies })
        {
            var decoded = (ChatMessage)NetProtocol.Decode(NetProtocol.Encode(message))!;
            Assert.Equal(message, decoded);
        }

        Assert.DoesNotContain("\"to\"", NetProtocol.Describe(NetProtocol.Encode(all))); // "An alle" travels as before
    }
}
