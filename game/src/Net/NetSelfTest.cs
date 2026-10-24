using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Persistence;
using Earth2150.Simulation;
using Earth2150.Simulation.Net;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Godot;

namespace Earth2150.Net;

/// <summary>
/// <c>--net-selftest=host|join</c>: a headless two-process lockstep check on loopback. Start one process with
/// <c>host</c> and one with <c>join</c> (same <c>--net-port</c>). The host opens a lobby with
/// <c>--net-spec</c> (default Summer Bay: host ED, the joining player UCS, two computer players), the client joins and
/// takes the first computer slot, the host starts. Both then play <c>--net-minutes</c> of game time (default 3) at
/// <c>--net-speed</c> (default 8×) while a scripted player on each side gives random orders between ticks (moves,
/// attack-moves, production, research, harvesting; the random seed differs per process, so only the network can keep
/// the peers equal). Diplomacy goes along (Simulation SimWorld.Diplomacy): from tick 400 the host offers the guest an
/// alliance and a computer player one (which rejects it), the guest accepts, then each gives the other credits and a unit
/// and sends a chat line to its allies; at three quarters of the game the host turns neutral (the alliance ends for
/// both). Hashes are exchanged every second; at the end both report the final hash of the end tick.
/// Prints <c>NET SELFTEST PASS|FAIL role: ...</c> with both hashes, then saves the game (<c>--save-dir</c>) as
/// <c>net-selftest-ROLE</c> so <c>--load=FILE</c> can check that the recording replays alone, and quits (exit code 1 on
/// failure). Other options: <c>--net-addr=127.0.0.1</c>, <c>--net-timeout=SECONDS</c> (default: game time / speed + 120).
/// </summary>
public static class NetSelfTest
{
    private const string DefaultSpec = "_Skirmish8;money=20000;p0=human/ED/0/1;p1=normal/UCS/1/2;p2=normal/LC/2/1;p3=easy/ED/3/2";

    private sealed class State
    {
        public required string Role;
        public int Port;
        public int EndTick;
        public double Speed;
        public double Timeout;
        public readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        public Random Random = null!;
        public int Seed;
        public int NextInput = 40;
        public bool Started;
        public bool Finished;
        public bool Failed;
        public double QuitAt = -1;
        public int Orders;
        /// <summary>--net-leave-at=TICK: this peer leaves the game at that tick (the other one plays on).</summary>
        public int LeaveAt = -1;
        /// <summary>--net-players=N: the host starts once N humans are in the lobby (default 2).</summary>
        public int Players = 2;
        /// <summary>--net-desync-at=TICK: this peer changes its world behind the lockstep's back (detection test).</summary>
        public int DesyncAt = -1;
        /// <summary>How far the diplomacy script got: 1 offered / accepted, 2 gifts and the allies' chat line, 3 neutral.</summary>
        public int Diplomacy;
    }

    private static State? _state;
    private static Godot.Timer? _watchdog;

    public static bool Running => _state != null;

    /// <summary>
    /// Main._Ready on the first boot: with <c>--net-selftest</c>, opens the session instead of a level and returns true
    /// (Main stays idle until the host starts the game, which comes back to Main with a pending launch).
    /// </summary>
    public static bool Intercept(Node main, IReadOnlyDictionary<string, string> args)
    {
        if (_state != null || !args.TryGetValue("net-selftest", out var role) || GameLaunch.Booted)
            return false;
        role = role.ToLowerInvariant() is "join" or "client" ? "join" : "host";
        var minutes = double.TryParse(args.GetValueOrDefault("net-minutes", "3"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var m) ? m : 3;
        var speed = double.TryParse(args.GetValueOrDefault("net-speed", "8"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 8;
        var seed = System.Environment.TickCount ^ (role == "host" ? 0x5A5A : 0x3C3C);
        var endTick = (int)(minutes * 60 * SimWorld.TicksPerSecond) / NetGame.HashInterval * NetGame.HashInterval;
        _state = new State
        {
            Role = role, Port = int.TryParse(args.GetValueOrDefault("net-port", "21507"), out var p) ? p : 21507, EndTick = endTick,
            Speed = Math.Max(speed, 0.25), Seed = seed, Random = new Random(seed),
            Timeout = double.TryParse(args.GetValueOrDefault("net-timeout", ""), out var t) ? t : endTick / (double)SimWorld.TicksPerSecond / Math.Max(speed, 0.25) + 120,
        };
        if (int.TryParse(args.GetValueOrDefault("net-players", ""), out var players))
            _state.Players = Math.Clamp(players, 2, 8);
        if (int.TryParse(args.GetValueOrDefault("net-desync-at", ""), out var desyncAt))
            _state.DesyncAt = desyncAt;
        if (int.TryParse(args.GetValueOrDefault("net-leave-at", ""), out var leaveAt))
            _state.LeaveAt = leaveAt;
        main.SetProcess(false);
        main.SetPhysicsProcess(false);
        Line($"start: {role} on 127.0.0.1:{_state.Port}, {minutes:0.##} game minutes ({endTick} ticks) at {speed:0.##}x, input seed {seed}");

        var tree = main.GetTree();
        // A watchdog on the root: fails the run if it hangs anywhere (connection, loading, a stall).
        _watchdog = new Godot.Timer { Name = "NetSelfTestWatchdog", WaitTime = 0.5, Autostart = true, ProcessMode = Node.ProcessModeEnum.Always };
        _watchdog.Timeout += () => Watch(tree);
        tree.Root.CallDeferred(Node.MethodName.AddChild, _watchdog);

        NetSession? session;
        string? error;
        if (role == "host")
        {
            session = NetSession.Host(tree, _state.Port, lan: false, "Host", out error);
            if (session != null)
            {
                var spec = args.GetValueOrDefault("net-spec") is { Length: > 0 } custom ? custom : DefaultSpec;
                if (!SkirmishSettings.TryParse(spec, out var settings))
                {
                    Fail(tree, $"unreadable --net-spec '{spec}'");
                    return true;
                }

                session.SetSettings(settings);
                if (settings.Slots.FirstOrDefault(slot => slot.IsHuman) is { } first)
                    session.RequestSlot(first.Player);
                session.Changed += () => OnLobby(session);
            }
        }
        else
        {
            session = NetSession.Join(tree, args.GetValueOrDefault("net-addr", "127.0.0.1"), _state.Port, "Gast", out error);
        }

        if (session == null)
            Fail(tree, error ?? "no session");
        return true;
    }

    /// <summary>Host: start as soon as a second player is in the lobby.</summary>
    private static void OnLobby(NetSession session)
    {
        if (_state is not { Started: false } || session.InGame || session.Owners.Count < _state.Players || session.CanStart() != null)
            return;
        _state.Started = true;
        Line($"lobby: {session.Settings!.Serialize()}; owners {string.Join(", ", session.Owners.Select(o => $"P{o.Key}=peer {o.Value}"))}");
        Callable.From(() => session.StartGame()).CallDeferred();
    }

    /// <summary>Called by Main after the level is set up: drives the game.</summary>
    public static void AttachGame(NetGame game)
    {
        if (_state == null)
            return;
        _state.Started = true;
        game.BaseSpeed = _state.Speed;
        game.StopAt = _state.EndTick;
        game.FrameHook = Frame;
        Line($"game: player {game.LocalPlayer}, humans {string.Join(", ", game.Lockstep.Players)}, end tick {_state.EndTick}");
    }

    private static void Frame(NetGame game)
    {
        var state = _state!;
        if (state.QuitAt >= 0)
        {
            if (state.Clock.Elapsed.TotalSeconds >= state.QuitAt)
                game.GetTree().Quit(state.Failed ? 1 : 0);
            return;
        }

        if (game.Desync is { } desync)
        {
            Finish(game, $"desync: {desync}", failed: true);
            return;
        }

        var world = game.World;
        if (state.LeaveAt >= 0 && world.Tick >= state.LeaveAt)
        {
            // Simulates a player leaving mid-game: disconnect and quit without a result of our own.
            state.Finished = true;
            GD.Print($"NET SELFTEST LEFT {state.Role} at tick {world.Tick} (hash {CommandLog.Hex(world.StateHash())}, {game.Hashes.Matched} hash checks matched)");
            game.Session.Close();
            state.QuitAt = state.Clock.Elapsed.TotalSeconds + 0.5;
            return;
        }

        if (state.DesyncAt >= 0 && world.Tick >= state.DesyncAt)
        {
            // A local change outside the command stream: the next hash exchange must catch it.
            state.DesyncAt = -1;
            world.SetMoney(game.LocalPlayer, world.Player(game.LocalPlayer).Money + 1);
            Line($"{state.Role}: changed player {game.LocalPlayer}'s credits locally at tick {world.Tick} (desync test)");
        }

        if (world.Tick < state.EndTick)
        {
            ScriptedDiplomacy(game);
            ScriptedInput(game);
            return;
        }

        // At the end tick: wait for the other peer's hash of it.
        var local = game.Hashes.Reported(game.LocalPlayer, state.EndTick);
        if (game.Hashes.LastCompared < state.EndTick)
        {
            if (!game.Session.IsOpen)
                Finish(game, $"the other peer left before its final hash ({game.Session.Problem})", failed: true);
            return;
        }

        var hash = world.StateHash();
        // A game long enough for the diplomacy script must have run it through the gifts.
        if (state.EndTick >= 1600 && state.Diplomacy < 2 && game.Lockstep.Players.Count(p => !game.Lockstep.HasLeft(p)) >= 2)
        {
            Finish(game, $"diplomacy stopped at step {state.Diplomacy} (final hash {CommandLog.Hex(hash)})", failed: true);
            return;
        }

        Finish(game, $"tick {world.Tick}, final hash {CommandLog.Hex(hash)} on every peer still playing", failed: false);
    }

    private static void Finish(NetGame game, string result, bool failed)
    {
        var state = _state!;
        if (state.Finished)
            return;
        state.Finished = true;
        state.Failed = failed;
        var world = game.World;
        Line($"{state.Role}: world tick {world.Tick}, hash {CommandLog.Hex(world.StateHash())}; {game.Hashes.Matched} hash checks matched (last tick {game.Hashes.LastCompared}); " +
             $"orders given {state.Orders}, commands sent {game.CommandsSent}, human commands executed {game.Lockstep.Executed}; batches sent {game.BatchesSent}, received {game.BatchesReceived}; " +
             $"stalls {game.Stalls} ({game.StalledSeconds:0.00} s), catching up {game.CatchUpSeconds:0.00} s, delay {game.Delay} turns, ping {game.Session.RoundTripMs()} ms; " +
             $"packets {game.Session.PacketsSent} out / {game.Session.PacketsReceived} in; {state.Clock.Elapsed.TotalSeconds:0.0} s real time; " +
             DiplomacySummary(game) +
             string.Concat(game.Lockstep.Players.Where(game.Lockstep.HasLeft).Select(p => $"; player {p} left from turn {game.Lockstep.LeftFrom(p)} (tick {game.Lockstep.LeftFrom(p) * game.Lockstep.TurnTicks})")));
        if (GameSession.Current is { } session)
        {
            var path = session.Save($"net-selftest-{state.Role}", SaveStore.PathForName($"net-selftest-{state.Role}"));
            Line(path != null ? $"saved {path} ({session.RecordedInputs} recorded inputs)" : "not saved (use --save-dir with --no-save)");
        }

        GD.Print($"NET SELFTEST {(failed ? "FAIL" : "PASS")} {state.Role}: {result}");
        state.QuitAt = state.Clock.Elapsed.TotalSeconds + 1.5; // keep polling a moment: the last hash reaches the other peer
    }

    /// <summary>
    /// The diplomacy script (between ticks, so its orders go through the lockstep like any other): the host offers the guest
    /// an alliance and a computer opponent one, the guest accepts; once allied each sends the other 750 credits and a
    /// vehicle (a combat unit if it has one) and a chat line to its allies; at three quarters of the game the host turns neutral.
    /// </summary>
    private static void ScriptedDiplomacy(NetGame game)
    {
        var state = _state!;
        var world = game.World;
        var me = game.LocalPlayer;
        var other = game.Lockstep.Players.Where(p => p != me && !game.Lockstep.HasLeft(p)).DefaultIfEmpty(-1).Min();
        if (other < 0 || world.Tick < 400 || world.Tick >= state.EndTick - 2 * SimWorld.TicksPerSecond)
            return;
        switch (state.Diplomacy)
        {
            case 0 when state.Role == "host":
            {
                world.Issue(new RequestAllianceCommand(me, other));
                var computer = world.Units.Where(u => u.IsAlive && u.Owner >= 0 && u.Owner != me && world.IsComputerPlayer(u.Owner) && !world.AreAllied(me, u.Owner))
                    .Select(u => u.Owner).DefaultIfEmpty(-1).Min();
                if (computer >= 0)
                    world.Issue(new RequestAllianceCommand(me, computer));
                state.Diplomacy = 1;
                Line($"{state.Role}: tick {world.Tick} offered player {other} an alliance (and computer player {computer})");
                break;
            }

            case 0 when state.Role == "join" && world.HasAllianceRequest(other, me):
                world.Issue(new AnswerAllianceCommand(me, other, Accept: true));
                state.Diplomacy = 1;
                Line($"{state.Role}: tick {world.Tick} accepted player {other}'s offer");
                break;
            case 1 when world.AreAllied(me, other):
            {
                world.Issue(new GiveMoneyCommand(me, other, 750));
                var unit = world.Units.Where(u => u.Owner == me && world.IsGiftable(u)).OrderBy(u => u.Stats.Harvest == null && !u.Stats.CanBuild ? 0 : 1).ThenBy(u => u.Id).FirstOrDefault();
                if (unit != null)
                    world.Issue(new GiveUnitsCommand(me, other, [unit.Id]));
                var allies = game.ChatTargets().FindIndex(target => target.Mask != ChatMessage.Everyone && target.Mask != 0 && (target.Mask & (1 << other)) != 0);
                if (allies > 0)
                    game.Say($"{state.Role}: to my allies at tick {world.Tick}", allies);
                state.Diplomacy = 2;
                Line($"{state.Role}: tick {world.Tick} allied with player {other}: gave 750 credits and unit {unit?.Id}, chat target {allies}");
                break;
            }

            case 2 when state.Role == "host" && world.Tick >= state.EndTick * 3 / 4:
                world.Issue(new DeclareRelationCommand(me, other, Simulation.Scripting.Relation.Neutral));
                state.Diplomacy = 3;
                Line($"{state.Role}: tick {world.Tick} turned neutral towards player {other}");
                break;
        }
    }

    private static string DiplomacySummary(NetGame game)
    {
        var world = game.World;
        var me = game.LocalPlayer;
        var other = game.Lockstep.Players.Where(p => p != me).DefaultIfEmpty(-1).Min();
        if (other < 0)
            return "no diplomacy";
        var stats = world.StatisticsOf(me);
        return $"diplomacy step {_state!.Diplomacy}: P{me}→P{other} {world.StatusTowards(me, other)}, P{other}→P{me} {world.StatusTowards(other, me)}, " +
               $"{world.DiplomacyActions} actions, credits given {stats.MoneyGiven} received {stats.MoneyReceived}, units given {stats.UnitsGivenAway} " +
               $"received {stats.UnitsReceivedAsGift}, chat lines shown {game.ChatLinesShown}";
    }

    /// <summary>A random order between ticks every 2-5 s of game time, as GameSession's replay self-test.</summary>
    private static void ScriptedInput(NetGame game)
    {
        var state = _state!;
        var world = game.World;
        if (world.Tick < state.NextInput)
            return;
        var random = state.Random;
        state.NextInput = world.Tick + random.Next(40, 100);
        var player = game.LocalPlayer;
        var own = world.Units.Where(u => u.Owner == player && u.IsAlive).OrderBy(u => u.Id).ToList();
        var mobile = own.Where(u => !u.IsStructure).ToList();
        (int X, int Y) RandomCell() => (random.Next(2, world.Nav.Width - 2), random.Next(2, world.Nav.Height - 2));
        List<int> Some(List<Unit> units) => units.Where(_ => random.Next(3) > 0).Select(u => u.Id).DefaultIfEmpty(units.Count > 0 ? units[0].Id : 0).ToList();
        state.Orders++;
        switch (random.Next(7))
        {
            case 0 or 1 when mobile.Count > 0:
            {
                var (x, y) = RandomCell();
                world.Issue(new MoveCommand(player, Some(mobile.Where(u => u.Stats.Harvest == null && !u.Stats.CanBuild).ToList()), x, y));
                break;
            }

            case 2 when mobile.Count > 0:
            {
                var (x, y) = RandomCell();
                world.Issue(new AttackMoveCommand(player, Some(mobile), x, y));
                break;
            }

            case 3:
                foreach (var factory in own.Where(HudCatalog.IsFactory))
                {
                    var designs = HudCatalog.DesignsFor(world, factory).Where(d => world.MeetsRequirements(player, d.Stats.RequiredResearch)).ToList();
                    if (designs.Count > 0)
                        world.Issue(new ProduceCommand(player, factory.Id, designs[random.Next(designs.Count)].Blueprint));
                }

                break;
            case 4 when AI.SkirmishAI.FactionOf(world, player) is { } faction:
                if (HudCatalog.ResearchTopics(world, faction).FirstOrDefault(t => world.CanResearch(player, t.Id)) is { } topic)
                    world.Issue(new ResearchCommand(player, topic.Id));
                break;
            case 5 when mobile.Any(u => u.Stats.Harvest != null):
                world.Issue(new HarvestCommand(player, mobile.Where(u => u.Stats.Harvest != null).Select(u => u.Id).ToList()));
                break;
            default:
                if (mobile.Count > 0)
                    world.Issue(new StopCommand(player, [mobile[random.Next(mobile.Count)].Id]));
                break;
        }

        // A chat line now and then (travels like any message, not part of the simulation).
        if (state.Orders % 25 == 1)
            game.Session.Say($"{state.Role} order {state.Orders} at tick {world.Tick}", player);
    }

    private static void Watch(SceneTree tree)
    {
        var state = _state;
        if (state == null || state.QuitAt >= 0)
            return;
        if (NetSession.Current == null && !state.Finished && NetGame.Current == null)
        {
            Fail(tree, "the session closed before the game ran");
            return;
        }

        if (state.Clock.Elapsed.TotalSeconds > state.Timeout)
        {
            var game = NetGame.Current;
            Fail(tree, $"timeout after {state.Timeout:0} s" + (game != null
                ? $" at tick {game.World.Tick} (waiting for {string.Join(", ", game.WaitingFor)}; step limit {game.View.StopAtTick})"
                : " before the game started"));
        }
    }

    private static void Fail(SceneTree tree, string reason)
    {
        var state = _state!;
        if (state.Finished)
            return;
        state.Finished = true;
        state.Failed = true;
        GD.Print($"NET SELFTEST FAIL {state.Role}: {reason}");
        NetSession.Current?.Close();
        tree.Quit(1);
    }

    private static void Line(string text) => GD.Print($"NET SELFTEST {text}");
}
