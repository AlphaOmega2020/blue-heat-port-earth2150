using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Net;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Lockstep multiplayer (Net/LockstepScheduler): turn batches, input delay, canonical order, stalls on missing batches,
/// leaving players, desync detection, the wire format, and two simulated peers over a lossy-latency link staying in
/// sync.
/// </summary>
public class LockstepTests
{
    private static MoveCommand Move(int player, int x) => new(player, [1], x, 5);

    [Fact]
    public void Turn_commands_run_in_player_then_batch_order()
    {
        var s = new LockstepScheduler([1, 2, 3], localPlayer: 2);
        s.Submit(Move(2, 20));
        s.Submit(Move(2, 21));
        Assert.Equal(2, s.Flush(0, 1).Count); // turns 0 and 1; the outbox goes into turn 1
        // Peers' batches arrive out of order.
        Assert.True(s.Receive(new TurnBatch(3, 1, [Move(3, 30)])));
        Assert.True(s.Receive(new TurnBatch(3, 0, [])));
        Assert.True(s.Receive(new TurnBatch(1, 1, [Move(1, 10), Move(1, 11)])));
        Assert.True(s.Receive(new TurnBatch(1, 0, [])));
        Assert.Empty(s.TakeTurn(0));
        var order = s.TakeTurn(1).Cast<MoveCommand>().Select(c => c.TargetX).ToArray();
        Assert.Equal([10, 11, 20, 21, 30], order);
        Assert.Equal(5, s.Executed);
    }

    [Fact]
    public void Local_commands_are_delayed_and_empty_turns_are_sent()
    {
        var s = new LockstepScheduler([0, 1], localPlayer: 0);
        s.Submit(Move(0, 7));
        var sent = s.Flush(currentTurn: 0, delay: 2);
        Assert.Equal([0, 1, 2], sent.Select(b => b.Turn));
        Assert.Empty(sent[0].Commands);
        Assert.Empty(sent[1].Commands);
        Assert.Single(sent[2].Commands);
        Assert.Equal(2, s.LastSentTurn);

        // Nothing new to send within the same turn: the next command waits for the next turn's batch.
        s.Submit(Move(0, 8));
        Assert.Empty(s.Flush(0, 2));
        Assert.Equal(1, s.Outbox);
        var next = s.Flush(1, 2);
        Assert.Equal(3, Assert.Single(next).Turn);
        Assert.Equal(8, ((MoveCommand)next[0].Commands[0]).TargetX);
    }

    [Fact]
    public void Delay_changes_keep_the_batch_stream_contiguous()
    {
        var s = new LockstepScheduler([0, 1], localPlayer: 0);
        Assert.Equal([0, 1], s.Flush(0, 1).Select(b => b.Turn));
        // Longer delay: the gap is filled at once.
        Assert.Equal([2, 3, 4], s.Flush(1, 3).Select(b => b.Turn));
        // Shorter delay: nothing until the turn catches up with what was sent.
        s.Submit(Move(0, 1));
        Assert.Empty(s.Flush(2, 1));
        Assert.Empty(s.Flush(3, 1));
        var batch = Assert.Single(s.Flush(4, 1));
        Assert.Equal(5, batch.Turn);
        Assert.Single(batch.Commands);
    }

    [Fact]
    public void Missing_batches_stall_until_they_arrive()
    {
        const int turnTicks = 2;
        var s = new LockstepScheduler([0, 1, 2], localPlayer: 0, turnTicks);
        s.Flush(0, 2); // own batches for turns 0..2
        Assert.Equal(0, s.StepLimit(0)); // nothing from the others: stalled at tick 0
        Assert.Equal([1, 2], s.Missing(0));

        s.Receive(new TurnBatch(1, 0, []));
        s.Receive(new TurnBatch(1, 1, []));
        s.Receive(new TurnBatch(2, 0, []));
        Assert.Equal(1 * turnTicks, s.StepLimit(0)); // turn 0 complete, turn 1 waits for player 2
        Assert.Equal([2], s.Missing(1));
        Assert.Throws<InvalidOperationException>(() =>
        {
            s.TakeTurn(0);
            s.TakeTurn(1);
        });

        s.Receive(new TurnBatch(2, 1, [Move(2, 3)]));
        Assert.Equal(2 * turnTicks, s.StepLimit(1)); // turn 2 waits for both
        Assert.Single(s.TakeTurn(1));
        // Duplicates, old turns and commands for other players are ignored.
        Assert.False(s.Receive(new TurnBatch(2, 1, [])));
        Assert.False(s.Receive(new TurnBatch(2, 0, [])));
        Assert.True(s.Receive(new TurnBatch(2, 2, [Move(2, 1), Move(1, 9)])));
        s.Receive(new TurnBatch(1, 2, []));
        var turn2 = s.TakeTurn(2);
        Assert.All(turn2, c => Assert.Equal(2, c.Player));
    }

    [Fact]
    public void A_player_who_left_is_not_waited_for()
    {
        var s = new LockstepScheduler([0, 1, 2], localPlayer: 0);
        s.Flush(0, 3);
        s.Receive(new TurnBatch(1, 0, []));
        s.Receive(new TurnBatch(1, 1, [Move(1, 4)]));
        s.Receive(new TurnBatch(1, 2, []));
        s.Receive(new TurnBatch(2, 0, []));
        s.Receive(new TurnBatch(2, 1, []));
        Assert.Equal(1, s.ReceivedThrough(2));
        // Player 1 leaves; the host cut-off is after their last contiguous batch... here: from turn 2 on.
        s.MarkLeft(1, 2);
        Assert.False(s.Receive(new TurnBatch(1, 3, [Move(1, 5)])));
        s.TakeTurn(0);
        Assert.Single(s.TakeTurn(1)); // turn 1 still has player 1's command
        Assert.Equal([2], s.Missing(2));
        s.Receive(new TurnBatch(2, 2, []));
        Assert.Empty(s.TakeTurn(2)); // player 1's batch for turn 2 was dropped
    }

    [Fact]
    public void Hash_ledger_reports_the_deviating_player()
    {
        var ledger = new HashLedger([0, 1, 2]);
        Assert.Null(ledger.Record(0, 20, 5));
        Assert.Null(ledger.Record(1, 20, 5));
        Assert.Null(ledger.Record(2, 20, 5));
        Assert.Equal(1, ledger.Matched);
        ledger.Record(0, 40, 7);
        ledger.Record(2, 40, 7);
        var mismatch = ledger.Record(1, 40, 8);
        Assert.NotNull(mismatch);
        Assert.Equal(40, mismatch!.Tick);
        Assert.Equal([1], mismatch.Deviating);
        Assert.Contains("tick 40", mismatch.ToString());
        // A player who left completes pending ticks without them.
        ledger.Record(0, 60, 9);
        ledger.Record(1, 60, 9);
        Assert.Null(ledger.Remove(2));
        Assert.Equal(2, ledger.Matched);
    }

    [Fact]
    public void Messages_round_trip()
    {
        NetMessage[] messages =
        [
            new HelloMessage("Spieler", "build-1", NetProtocol.Version),
            new RefuseMessage("Spiel läuft schon"),
            new LobbyMessage("_Skirmish8;money=20000;p0=human/ED/0/1", new Dictionary<int, int> { [0] = 1, [1] = 77 }, new Dictionary<int, string> { [1] = "Host", [77] = "Gast" }),
            new PickSlotMessage(2, "UCS", 3, 1),
            new StartMessage("_Skirmish8;money=20000", 2150, 2, 1, new Dictionary<int, int> { [0] = 1 }),
            new BatchMessage(new TurnBatch(1, 12, [Move(1, 3), new ProduceCommand(1, 44, "UCSU1 # UCSWSR1"), new BuildCommand(1, [2, 3], "EDBPP", 4, 5, 64)])),
            new HashMessage(1, 400, 0xfedcba9876543210),
            new ChatMessage(0, "Host", "gl hf \"ü\""),
            new LeftMessage(3, 120),
        ];
        foreach (var message in messages)
        {
            var decoded = NetProtocol.Decode(NetProtocol.Encode(message));
            Assert.NotNull(decoded);
            Assert.Equal(NetProtocol.Describe(NetProtocol.Encode(message)), NetProtocol.Describe(NetProtocol.Encode(decoded!)));
        }

        Assert.Null(NetProtocol.Decode("not json"u8));
        Assert.Null(NetProtocol.Decode("{\"k\":\"nope\"}"u8));

        // A damaged command inside a batch (a cell with three coordinates) is no message, not an index error out of Decode.
        var wallBatch = System.Text.Encoding.UTF8.GetString(NetProtocol.Encode(
            new BatchMessage(new TurnBatch(1, 12, [new BuildWallCommand(1, [4], (1, 2), (9, 2))]))));
        Assert.Contains("[1,2]", wallBatch);
        Assert.Null(NetProtocol.Decode(System.Text.Encoding.UTF8.GetBytes(wallBatch.Replace("[1,2]", "[1,2,3]"))));
    }

    // ------------------------------------------------------------------ two peers over a simulated link

    private static readonly WeaponStats Gun = new()
    {
        Id = "TESTGUN", Range = Fix.FromInt(6), Damage = 30, ShootDelay = 12, ProjectileSpeed = Fix.FromRatio(1, 2),
    };

    private static readonly UnitStats Tank = new() { MaxHp = 300, Cost = 400, BuildTicks = 80, Weapons = [Gun] };

    private static readonly UnitStats Factory = new()
    {
        MaxHp = 3000, Cost = 1000, BuildTicks = 200, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.Factory },
    };

    private static SimWorld NewWorld()
    {
        var nav = new NavGrid(64, 64);
        for (var y = 20; y < 44; y++)
            nav.SetTerrainCost(32, y, NavGrid.Blocked);
        var world = new SimWorld(nav, seed: 2150) { StatsResolver = blueprint => blueprint == "FACTORY" ? Factory : Tank };
        foreach (var (player, x) in new[] { (1, 8), (2, 52), (3, 30) })
        {
            world.SetMoney(player, 6000);
            var footprint = Enumerable.Range(0, 9).Select(i => (x + i % 3, 8 + i / 3)).ToList();
            world.SpawnStructure("FACTORY", player, (x, 8), 0, Factory, footprint);
            for (var i = 0; i < 5; i++)
                world.SpawnUnit("TANK", player, FixVec2.CellCenter(x + i % 3, 24 + i / 3 * 2), 0, Tank);
        }

        return world;
    }

    /// <summary>A peer: its world, scheduler and a computer player for player 3 that runs on every peer.</summary>
    private sealed class Peer
    {
        public required SimWorld World;
        public required LockstepScheduler Lockstep;
        public required HashLedger Hashes;
        public required Random Input;
        public readonly Random Pace = new();
        public readonly Random Ai = new(99);
        public int Stalls;

        public void AiUpdate()
        {
            if (World.Tick % 40 != 0)
                return;
            var own = World.Units.Where(u => u.Owner == 3 && !u.IsStructure).Select(u => u.Id).ToList();
            if (own.Count > 0)
                World.Issue(new AttackMoveCommand(3, own, Ai.Next(4, 60), Ai.Next(4, 60)));
            if (World.Units.FirstOrDefault(u => u.Owner == 3 && u.IsStructure) is { } factory && World.Tick % 200 == 0)
                World.Issue(new ProduceCommand(3, factory.Id, "TANK"));
        }

        /// <summary>The local human between frames: random orders (not deterministic: they travel to the other peer).</summary>
        public void HumanInput()
        {
            if (Input.Next(6) != 0)
                return;
            var me = Lockstep.LocalPlayer;
            var own = World.Units.Where(u => u.Owner == me && !u.IsStructure).Select(u => u.Id).ToList();
            if (Input.Next(5) == 0 && World.Units.FirstOrDefault(u => u.Owner == me && u.IsStructure) is { } factory)
                Lockstep.Submit(new ProduceCommand(me, factory.Id, "TANK"));
            else if (own.Count > 0 && Input.Next(4) == 0)
            {
                // Platoons (issue #10) through the same wire: forming, ordering as a whole, laying out, taking apart.
                if (World.Platoons.FirstOrDefault(p => p.Owner == me) is not { } platoon)
                    Lockstep.Submit(new CreatePlatoonCommand(me, own.Take(Input.Next(1, 6)).ToList()));
                else
                {
                    var members = platoon.Members.Select(m => m.UnitId).ToList();
                    Lockstep.Submit(Input.Next(5) switch
                    {
                        0 => new SetPlatoonFormationCommand(me, platoon.Id, (Units.PlatoonFormation)Input.Next(3)),
                        1 => new RotatePlatoonCommand(me, platoon.Id, 64),
                        2 => new MoveCommand(me, members, Input.Next(2, 62), Input.Next(2, 62)),
                        3 => new AttackMoveCommand(me, members, Input.Next(2, 62), Input.Next(2, 62)),
                        _ => new DisposePlatoonCommand(me, platoon.Id),
                    });
                }
            }
            else if (own.Count > 0)
                Lockstep.Submit(new AttackMoveCommand(me, own.Where(_ => Input.Next(2) == 0).DefaultIfEmpty(own[0]).ToList(), Input.Next(2, 62), Input.Next(2, 62)));
        }
    }

    [Fact]
    public void Two_peers_with_latency_stay_in_sync()
    {
        const int endTick = 1600, hashInterval = 20;
        var seed = Environment.TickCount;
        var link = new Random(seed);
        var peers = new[] { 1, 2 }.Select(me => new Peer
        {
            World = NewWorld(), Lockstep = new LockstepScheduler([1, 2], me), Hashes = new HashLedger([1, 2]), Input = new Random(seed + me),
        }).ToArray();
        // In-flight messages: (deliver at frame, to peer, message) — latency 0-6 frames, in order per direction.
        var inFlight = new List<(int At, int To, NetMessage Message)>();
        var lastAt = new int[2];
        var frame = 0;
        void Send(int from, NetMessage message)
        {
            var to = 1 - from;
            var at = System.Math.Max(lastAt[to], frame + link.Next(0, 7));
            lastAt[to] = at;
            inFlight.Add((at, to, NetProtocol.Decode(NetProtocol.Encode(message))!)); // through the wire format
        }

        while (peers.Any(p => p.World.Tick < endTick) && frame < 100_000)
        {
            frame++;
            foreach (var (at, to, message) in inFlight.Where(m => m.At <= frame).ToList())
            {
                var peer = peers[to];
                if (message is BatchMessage batch)
                    peer.Lockstep.Receive(batch.Batch);
                else if (message is HashMessage hash)
                    Assert.Null(peer.Hashes.Record(hash.Player, hash.Tick, hash.Hash));
            }

            inFlight.RemoveAll(m => m.At <= frame);
            for (var i = 0; i < peers.Length; i++)
            {
                var peer = peers[i];
                var world = peer.World;
                peer.HumanInput();
                foreach (var batch in peer.Lockstep.Flush(peer.Lockstep.TurnOf(world.Tick), delay: 1 + frame / 200 % 3))
                    Send(i, new BatchMessage(batch));
                // Each peer runs 0-3 ticks per frame (uneven frame rates), never past its step limit.
                var steps = peer.Pace.Next(0, 4);
                var limit = System.Math.Min(peer.Lockstep.StepLimit(world.Tick), endTick);
                if (world.Tick >= limit && world.Tick < endTick)
                    peer.Stalls++;
                for (var s = 0; s < steps && world.Tick < limit; s++)
                {
                    if (peer.Lockstep.IsTurnStart(world.Tick))
                    {
                        foreach (var command in peer.Lockstep.TakeTurn(peer.Lockstep.TurnOf(world.Tick)))
                            world.Issue(command);
                    }

                    if (world.Tick % hashInterval == 0)
                    {
                        var hash = world.StateHash();
                        Assert.Null(peer.Hashes.Record(peer.Lockstep.LocalPlayer, world.Tick, hash));
                        Send(i, new HashMessage(peer.Lockstep.LocalPlayer, world.Tick, hash));
                    }

                    world.Step();
                    peer.AiUpdate();
                }
            }
        }

        Assert.All(peers, p => Assert.Equal(endTick, p.World.Tick));
        Assert.Equal(peers[0].World.StateHash(), peers[1].World.StateHash());
        Assert.True(peers[0].Lockstep.Executed > 50, $"only {peers[0].Lockstep.Executed} human commands executed");
        Assert.Equal(peers[0].Lockstep.Executed, peers[1].Lockstep.Executed);
        Assert.True(peers.Min(p => p.Hashes.Matched) >= endTick / hashInterval - 4, $"hash checks: {string.Join(", ", peers.Select(p => p.Hashes.Matched))}");
        Assert.Contains(peers, p => p.Stalls > 0); // the link's latency made someone wait
    }
}
