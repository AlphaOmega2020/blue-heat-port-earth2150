using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Save games and replays: a recorded command log played into a world rebuilt from the same start reproduces the
/// game exactly (state hash at every tick), with a computer player that is not recorded but regenerates its own
/// commands on its tick hook, as in the game.
/// </summary>
public class ReplayTests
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

    private static List<(int X, int Y)> Square(int x, int y, int size = 3) =>
        Enumerable.Range(0, size * size).Select(i => (x + i % size, y + i / size)).ToList();

    /// <summary>The level: two bases with a factory and some tanks each (rebuilt identically for every run).</summary>
    private static SimWorld NewWorld()
    {
        var nav = new NavGrid(64, 64);
        for (var y = 20; y < 44; y++)
            nav.SetTerrainCost(32, y, NavGrid.Blocked); // a wall in the middle
        var world = new SimWorld(nav, seed: 2150) { StatsResolver = blueprint => blueprint == "FACTORY" ? Factory : Tank };
        foreach (var (player, x) in new[] { (1, 8), (2, 52) })
        {
            world.SetMoney(player, 6000);
            world.SpawnStructure("FACTORY", player, (x, 30), 0, Factory, Square(x, 30));
            for (var i = 0; i < 6; i++)
                world.SpawnUnit("TANK", player, FixVec2.CellCenter(x + 4 + i % 3, 24 + i / 3 * 2), player == 1 ? 0 : 32768, Tank);
        }

        return world;
    }

    /// <summary>A computer player for player 2: decides after every step from the world and its own seeded random.</summary>
    private sealed class TestAi(SimWorld world)
    {
        private readonly Random _random = new(99);

        public void Update()
        {
            if (world.Tick % 40 != 0)
                return;
            var own = world.Units.Where(u => u.Owner == 2 && !u.IsStructure).Select(u => u.Id).ToList();
            if (own.Count > 0)
                world.Issue(new AttackMoveCommand(2, own, _random.Next(4, 60), _random.Next(4, 60)));
            if (world.Units.FirstOrDefault(u => u.Owner == 2 && u.IsStructure) is { } factory && world.Tick % 200 == 0)
                world.Issue(new ProduceCommand(2, factory.Id, "TANK"));
            if (world.Tick % 360 == 0 && own.Count > 0 && !world.Platoons.Any(p => p.Owner == 2))
                world.Issue(new CreatePlatoonCommand(2, own.Take(4).ToList())); // a computer player's platoon, regenerated on the hook like its other orders
        }
    }

    /// <summary>The "human" player 1: commands between steps at irregular ticks.</summary>
    private static void HumanInput(SimWorld world, Random random)
    {
        if (random.Next(25) != 0)
            return;
        var own = world.Units.Where(u => u.Owner == 1 && !u.IsStructure).Select(u => u.Id).ToList();
        switch (random.Next(8))
        {
            // Platoons (issue #10): forming, laying out, ordering as a whole and taking apart, all through the command log.
            case 4 when own.Count > 0:
                world.Issue(new CreatePlatoonCommand(1, own.Take(random.Next(1, 6)).ToList()));
                break;
            case 5 when world.Platoons.FirstOrDefault(p => p.Owner == 1) is { } platoon:
                switch (random.Next(8))
                {
                    case 0:
                        world.Issue(new SetPlatoonFormationCommand(1, platoon.Id, (PlatoonFormation)random.Next(3)));
                        break;
                    case 1:
                        world.Issue(new RotatePlatoonCommand(1, platoon.Id, random.Next(2) == 0 ? 64 : -64));
                        break;
                    case 2:
                        world.Issue(new SetPlatoonMovementModeCommand(1, platoon.Id, (PlatoonMovementMode)random.Next(2)));
                        break;
                    case 3:
                        world.Issue(new SetPlatoonTypeCommand(1, platoon.Id, random.Next(2) == 0));
                        break;
                    case 4:
                        world.Issue(new SetPlatoonWallsCommand(1, platoon.Id, random.Next(2) == 0));
                        break;
                    case 5:
                        world.Issue(new AddToPlatoonCommand(1, platoon.Id, own.Skip(random.Next(own.Count)).Take(2).ToList()));
                        break;
                    case 6:
                        world.Issue(new MoveCommand(1, platoon.Members.Select(m => m.UnitId).ToList(), random.Next(2, 62), random.Next(2, 62)));
                        break;
                    default:
                        world.Issue(random.Next(3) == 0 ? new DisposePlatoonCommand(1, platoon.Id) : new RemoveFromPlatoonCommand(1, platoon.Members.Take(1).Select(m => m.UnitId).ToList()));
                        break;
                }

                break;
            case 6 when world.Platoons.FirstOrDefault(p => p.Owner == 1) is { } firing:
                world.Issue(new FireAtPointCommand(1, firing.Members.Select(m => m.UnitId).ToList(), random.Next(2, 62), random.Next(2, 62)));
                break;
            case 0 when own.Count > 0:
                world.Issue(new MoveCommand(1, own.Take(random.Next(1, own.Count + 1)).ToList(), random.Next(2, 62), random.Next(2, 62)));
                break;
            case 1 when own.Count > 0:
                world.Issue(new AttackMoveCommand(1, own, random.Next(2, 62), random.Next(2, 62)));
                break;
            case 2 when world.Units.FirstOrDefault(u => u.Owner == 1 && u.IsStructure) is { } factory:
                world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
                world.Issue(new SetRallyPointCommand(1, factory.Id, random.Next(10, 30), random.Next(10, 50)));
                break;
            default:
                if (own.Count > 0)
                    world.Issue(new StopCommand(1, [own[0]]));
                break;
        }
    }

    /// <summary>Plays <paramref name="ticks"/> ticks with live input recorded; returns the log and the per-tick hashes.</summary>
    private static (CommandLog Log, List<ulong> Hashes, SimWorld World) Record(int ticks)
    {
        var world = NewWorld();
        var ai = new TestAi(world);
        var inAiHook = false;
        var recorder = new CommandRecorder { IsLiveInput = () => !inAiHook };
        recorder.Attach(world);
        var human = new Random(5);
        var hashes = new List<ulong>();
        for (var i = 0; i < ticks; i++)
        {
            HumanInput(world, human); // between frames
            recorder.BeginTick(world);
            hashes.Add(world.StateHash());
            world.Step();
            inAiHook = true;
            ai.Update(); // tick hook
            inAiHook = false;
        }

        return (recorder.Snapshot(world), hashes, world);
    }

    [Fact]
    public void Commands_round_trip_through_json()
    {
        Command[] commands =
        [
            new MoveCommand(1, [3, 4, 5], 10, 12, 1),
            new StopCommand(2, []),
            new AttackCommand(1, [7], 99),
            new HarvestCommand(3, [1, 2]),
            new ResearchCommand(1, 42),
            new CancelResearchCommand(1),
            new ProduceCommand(1, 8, "EDCH1 # EDWEAP1@0 EDWEAP2@1"),
            new CancelProductionCommand(1, 8),
            new CancelProductionCommand(1, 8, 2),
            new AttackMoveCommand(2, [9], 1, 2),
            new SetRallyPointCommand(1, 8, 30, 31),
            new BuildCommand(1, [4], "EDBPP", 20, 21, 16384),
            new SellCommand(1, 77),
            new AssistBuildCommand(1, [4, 5], 66),
            new BuildWallCommand(1, [4], (1, 2), (9, 2), "LCLASERWALL", true),
            new BuildWallCommand(1, [4], (1, 2), (9, 2)),
            new BuildBridgeCommand(1, [4], (3, 4), (3, 12), Wide: false),
            new DigTunnelCommand(1, [4], (5, 5), (9, 9), true),
            new FlattenCommand(1, [4], (5, 5), (8, 8)),
            new DigTrenchCommand(1, [4], (5, 5), (5, 15), true),
        ];
        foreach (var command in commands)
        {
            var json = CommandCodec.ToJson(command);
            var back = CommandCodec.FromJson(json);
            Assert.Equal(command.GetType(), back.GetType());
            Assert.Equal(json, CommandCodec.ToJson(back));
        }

        // Fields missing from older files take the parameter's default.
        var old = (MoveCommand)CommandCodec.FromJson("""{"type":"MoveCommand","Player":1,"UnitIds":[2],"TargetX":3,"TargetY":4}""");
        Assert.Equal(0, old.TargetLayer);
    }

    /// <summary>Every command type (including ones added later) can be recorded: sample values for each field round-trip.</summary>
    [Fact]
    public void Every_command_type_round_trips()
    {
        object? Sample(Type type)
        {
            if (Nullable.GetUnderlyingType(type) is { } inner)
                return Sample(inner);
            if (type == typeof(int))
                return 3;
            if (type == typeof(long))
                return 5L;
            if (type == typeof(bool))
                return true;
            if (type == typeof(string))
                return "EDCH1 # EDWEAP1@0";
            if (type.IsEnum)
                return Enum.GetValues(type).GetValue(Enum.GetValues(type).Length - 1);
            if (type == typeof((int X, int Y)))
                return (4, 7);
            if (type.IsGenericType && type.GetGenericArguments()[0] == typeof(int))
                return new List<int> { 1, 2, 9 };
            if (type.IsGenericType && type.GetGenericArguments()[0] == typeof((int X, int Y)))
                return new List<(int X, int Y)> { (1, 2), (3, 4) };
            throw new NotSupportedException($"no sample for {type}");
        }

        var types = typeof(Command).Assembly.GetTypes().Where(t => !t.IsAbstract && typeof(Command).IsAssignableFrom(t)).ToList();
        Assert.True(types.Count >= 18, $"{types.Count} command types");
        foreach (var type in types)
        {
            var constructor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
            var command = (Command)constructor.Invoke(constructor.GetParameters().Select(p => Sample(p.ParameterType)).ToArray());
            var json = CommandCodec.ToJson(command);
            Assert.Equal(json, CommandCodec.ToJson(CommandCodec.FromJson(json)));
        }
    }

    private const string WallCommand = """{"type":"BuildWallCommand","Player":1,"BuilderIds":[4],"From":[1,2],"To":[9,2]}""";

    private static string LogJson(string checkpoints = """[[200,"00000000000000ab"]]""", string endHash = "0000000000000001", string command = WallCommand) =>
        $$"""{"interval":200,"endTick":400,"endHash":"{{endHash}}","entries":[{"t":12,"c":{{command}}}],"checkpoints":{{checkpoints}}}""";

    /// <summary>
    /// A damaged log (a hand-edited or cut-off save file) is rejected with an error the save list counts as "unreadable"
    /// (<see cref="InvalidDataException"/> or <see cref="FormatException"/>), never with an overflow or an index error:
    /// those would escape <c>SaveStore.Read</c> and one bad file would break the whole list of saves.
    /// </summary>
    [Fact]
    public void A_damaged_log_is_rejected_as_unreadable()
    {
        var log = CommandLog.FromJson(LogJson());
        Assert.Equal(0xabUL, log.Checkpoints[200]);
        Assert.Equal(ulong.MaxValue, CommandLog.ParseHex("ffffffffffffffff"));

        (string Damage, string Json)[] damaged =
        [
            ("checkpoint hash over 64 bits", LogJson(checkpoints: """[[200,"10000000000000000"]]""")),
            ("checkpoint without hash", LogJson(checkpoints: "[[200]]")),
            ("empty checkpoint", LogJson(checkpoints: "[[]]")),
            ("checkpoint that is not a pair", LogJson(checkpoints: "[200]")),
            ("checkpoint interval of zero", LogJson().Replace("\"interval\":200", "\"interval\":0")),
            ("end hash over 64 bits", LogJson(endHash: "10000000000000000")),
            ("end hash not hex", LogJson(endHash: "xyz")),
            ("cell with three coordinates", LogJson(command: WallCommand.Replace("[1,2]", "[1,2,3]"))),
            ("cell with one coordinate", LogJson(command: WallCommand.Replace("[1,2]", "[1]"))),
            ("unit id null", LogJson(command: WallCommand.Replace("[4]", "[null]"))),
            ("cell coordinate null", LogJson(command: WallCommand.Replace("[1,2]", "[null,2]"))),
            ("player null", LogJson(command: WallCommand.Replace("\"Player\":1", "\"Player\":null"))),
            ("supply reaction beyond a byte", LogJson(command: """{"type":"SetSupplyReactionCommand","Player":1,"StructureId":7,"Reaction":300}""")),
            ("supply reaction below zero", LogJson(command: """{"type":"SetSupplyReactionCommand","Player":1,"StructureId":7,"Reaction":-1}""")),
        ];
        var escaped = new List<string>();
        foreach (var (damage, json) in damaged)
        {
            var error = Xunit.Record.Exception(() => CommandLog.FromJson(json));
            if (error is not (InvalidDataException or FormatException))
                escaped.Add($"{damage}: {error?.GetType().Name ?? "no error"} {error?.Message}");
        }

        Assert.Empty(escaped);

        // The save's own start hash and the network's hashes go through the same parser.
        Assert.Throws<FormatException>(() => CommandLog.ParseHex("10000000000000000"));
    }

    [Fact]
    public void Replayed_log_reproduces_the_game_tick_for_tick()
    {
        const int ticks = 3 * 60 * SimWorld.TicksPerSecond;
        var (log, hashes, original) = Record(ticks);
        Assert.True(log.Entries.Count > 20, $"only {log.Entries.Count} inputs recorded");
        Assert.All(log.Entries, e => Assert.Equal(1, e.Command!.Player)); // the computer player's commands are not recorded
        Assert.Equal(ticks / log.CheckpointInterval - 1 + (ticks % log.CheckpointInterval == 0 ? 0 : 1), log.Checkpoints.Count);

        // Through JSON, as on disk.
        var loaded = CommandLog.FromJson(log.ToJson());
        Assert.Equal(log.ToJson(), loaded.ToJson());

        var world = NewWorld();
        var ai = new TestAi(world);
        var cursor = new ReplayCursor(loaded);
        for (var i = 0; i < ticks; i++)
        {
            cursor.Feed(world);
            Assert.Null(cursor.Verify(world));
            Assert.Equal(hashes[i], world.StateHash());
            world.Step();
            ai.Update();
        }

        cursor.Feed(world);
        Assert.Null(cursor.Verify(world));
        Assert.Equal(original.StateHash(), world.StateHash());
        Assert.Equal(0, cursor.Remaining);
    }

    [Fact]
    public void Loading_fast_forwards_and_recording_continues()
    {
        // Save after 90 s, load (fast-forward with PlayTo), play on with more input, save again, load that save.
        var (save, _, original) = Record(90 * SimWorld.TicksPerSecond);
        var world = NewWorld();
        var ai = new TestAi(world);
        var cursor = new ReplayCursor(CommandLog.FromJson(save.ToJson()));
        Assert.Null(cursor.PlayTo(world, save.EndTick, ai.Update));
        Assert.Equal(original.StateHash(), world.StateHash());

        var inAiHook = false;
        var recorder = new CommandRecorder(cursor.Log) { IsLiveInput = () => !inAiHook, Feeder = cursor };
        recorder.Attach(world);
        var human = new Random(77);
        for (var i = 0; i < 60 * SimWorld.TicksPerSecond; i++)
        {
            HumanInput(world, human);
            recorder.BeginTick(world);
            world.Step();
            inAiHook = true;
            ai.Update();
            inAiHook = false;
        }

        var second = recorder.Snapshot(world);
        Assert.True(second.Entries.Count > save.Entries.Count);
        var again = NewWorld();
        var againAi = new TestAi(again);
        Assert.Null(new ReplayCursor(CommandLog.FromJson(second.ToJson())).PlayTo(again, second.EndTick, againAi.Update));
        Assert.Equal(world.StateHash(), again.StateHash());
    }

    [Fact]
    public void A_changed_input_is_reported_at_the_first_checkpoint_after_it()
    {
        var (log, _, _) = Record(2 * 60 * SimWorld.TicksPerSecond);
        // A move that nothing overrides for a while (the platoon commands of the random input can take its units over within a tick or two).
        var move = log.Entries.First(e => e.Command is MoveCommand && e.Tick > 300 && !log.Entries.Any(o => o.Command != null && o != e && o.Tick >= e.Tick && o.Tick < e.Tick + 25));
        var json = log.ToJson();
        var original = CommandCodec.ToJson(move.Command!);
        var changed = original.Replace($"\"TargetX\":{((MoveCommand)move.Command!).TargetX}", $"\"TargetX\":{(((MoveCommand)move.Command!).TargetX + 9) % 60}");
        Assert.NotEqual(original, changed);
        var tampered = CommandLog.FromJson(json.Replace(original, changed));

        var world = NewWorld();
        var ai = new TestAi(world);
        var desync = new ReplayCursor(tampered).PlayTo(world, tampered.EndTick, ai.Update);
        Assert.NotNull(desync);
        Assert.True(desync!.Tick > move.Tick, $"desync at {desync.Tick}, change at {move.Tick}");
        Assert.True(desync.Tick <= move.Tick + 2 * log.CheckpointInterval, $"desync at {desync.Tick}, change at {move.Tick}");
    }

    [Fact]
    public void Blocked_live_input_is_dropped_while_a_replay_feeds()
    {
        var (log, _, original) = Record(30 * SimWorld.TicksPerSecond);
        var world = NewWorld();
        var ai = new TestAi(world);
        var cursor = new ReplayCursor(log);
        var recorder = new CommandRecorder(new CommandLog()) { Feeder = cursor, BlockLiveInput = true };
        recorder.Attach(world);
        var stray = new Random(1);
        Assert.Null(cursor.PlayTo(world, log.EndTick, () =>
        {
            HumanInput(world, stray); // a viewer clicking around: dropped
            recorder.Suspended = true; // the computer player's commands pass (tick hook)
            ai.Update();
            recorder.Suspended = false;
        }));
        Assert.Equal(original.StateHash(), world.StateHash());
    }
}
