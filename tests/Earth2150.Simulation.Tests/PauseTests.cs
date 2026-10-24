using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The pause in which orders can still be given (game/src/World/GameClock) and the game speed only change how many ticks
/// run per real second: while paused the world does not step, the orders given meanwhile wait in the world, are recorded
/// at the paused tick and run with the next step. So a game with a pause plays exactly as one where the same orders were
/// given at that tick without a pause, and its recording replays it tick for tick.
/// </summary>
public class PauseTests
{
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
        var world = new SimWorld(new NavGrid(48, 48), seed: 2150) { StatsResolver = blueprint => blueprint == "FACTORY" ? Factory : Tank };
        foreach (var (player, x) in new[] { (1, 6), (2, 38) })
        {
            world.SetMoney(player, 5000);
            world.SpawnStructure("FACTORY", player, (x, 22), 0, Factory, Enumerable.Range(0, 9).Select(i => (x + i % 3, 22 + i / 3)).ToList());
            for (var i = 0; i < 5; i++)
                world.SpawnUnit("TANK", player, FixVec2.CellCenter(x + 4 + i % 3, 16 + i / 3 * 2), player == 1 ? 0 : 32768, Tank);
        }

        return world;
    }

    /// <summary>The orders the player gives during the pause (several, of different kinds).</summary>
    private static void PausedOrders(SimWorld world)
    {
        var tanks = world.Units.Where(u => u.Owner == 1 && !u.IsStructure).OrderBy(u => u.Id).Select(u => u.Id).ToList();
        var factory = world.Units.First(u => u.Owner == 1 && u.IsStructure);
        world.Issue(new MoveCommand(1, tanks.Take(2).ToList(), 30, 30));
        world.Issue(new AttackMoveCommand(1, tanks.Skip(2).ToList(), 40, 20));
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        world.Issue(new SetRallyPointCommand(1, factory.Id, 14, 30));
    }

    /// <summary>
    /// Runs 600 ticks; at tick 200 the player gives <see cref="PausedOrders"/>. With <paramref name="pauseFrames"/> &gt; 0
    /// the game is paused then: frames pass without steps (the hash is checked every frame) and the orders come one per
    /// frame, as a player would give them.
    /// </summary>
    private static (CommandLog Log, ulong EndHash, List<ulong> Hashes) Play(int pauseFrames)
    {
        var world = NewWorld();
        var recorder = new CommandRecorder();
        recorder.Attach(world);
        var hashes = new List<ulong>();
        for (var tick = 0; tick < 600; tick++)
        {
            if (tick == 200)
            {
                if (pauseFrames > 0)
                {
                    var paused = world.StateHash();
                    var orders = new Queue<Action>();
                    orders.Enqueue(() => PausedOrders(world));
                    for (var frame = 0; frame < pauseFrames; frame++)
                    {
                        if (frame == pauseFrames / 2 && orders.Count > 0)
                            orders.Dequeue()();
                        // Nothing runs while paused: the state stays, the orders wait for the next step.
                        Assert.Equal(paused, world.StateHash());
                        Assert.Equal(200, world.Tick);
                    }
                }
                else
                {
                    PausedOrders(world);
                }
            }

            recorder.BeginTick(world);
            hashes.Add(world.StateHash());
            world.Step();
        }

        return (recorder.Snapshot(world), world.StateHash(), hashes);
    }

    [Fact]
    public void Orders_given_while_paused_run_on_resume_as_without_a_pause()
    {
        var paused = Play(pauseFrames: 90);
        var straight = Play(pauseFrames: 0);
        Assert.Equal(straight.Hashes, paused.Hashes);
        Assert.Equal(straight.EndHash, paused.EndHash);

        // The orders were recorded at the paused tick, in the order given.
        var entries = paused.Log.Entries.ToList();
        Assert.Equal(4, entries.Count);
        Assert.All(entries, e => Assert.Equal(200, e.Tick));
        Assert.Equal([typeof(MoveCommand), typeof(AttackMoveCommand), typeof(ProduceCommand), typeof(SetRallyPointCommand)], entries.Select(e => e.Command!.GetType()));
    }

    [Fact]
    public void A_recording_with_a_pause_replays_tick_for_tick()
    {
        var (log, endHash, hashes) = Play(pauseFrames: 60);
        var world = NewWorld();
        var cursor = new ReplayCursor(log);
        for (var tick = 0; tick < 600; tick++)
        {
            cursor.Feed(world, _ => { });
            Assert.Null(cursor.Verify(world));
            Assert.Equal(hashes[tick], world.StateHash());
            world.Step();
        }

        Assert.Equal(endHash, world.StateHash());
        Assert.Equal(log.EndHash, world.StateHash());
    }
}
