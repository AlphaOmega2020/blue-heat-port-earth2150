using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Godot;

namespace Earth2150.Persistence;

/// <summary>
/// <c>--replay-selftest[=SECONDS]</c> (default 180), a headless end-to-end check of saving, loading and replays on
/// whatever level the run starts (<c>--level</c>, <c>--skirmish</c>; computer players and mission scripts as usual):
/// <list type="number">
/// <item>plays SECONDS of game time fast (the normal frame loop at 40×) while a scripted "player" issues commands
/// between ticks (moves, attack-moves, production, research, harvesting), once pauses the game (World.GameClock) for 30
/// frames while giving two orders, then saves;</item>
/// <item>loads that save through the real path (scene change, rebuilt level, fast-forward with checkpoint checks),
/// reports the load speed, plays 30 s more with new input and saves again;</item>
/// <item>watches the second save as a replay at 40× from the start and checks every checkpoint again.</item>
/// </list>
/// Prints <c>SELFTEST ...</c> lines and <c>REPLAY SELFTEST PASS|FAIL</c>, then quits (exit code 1 on failure). Saves go
/// to <c>--save-dir</c> (required with <c>--no-save</c>).
/// </summary>
public partial class GameSession
{
    private const double SelfTestSpeed = 40;
    private const int SelfTestContinueTicks = 30 * SimWorld.TicksPerSecond;

    private sealed class SelfTestState
    {
        public int Ticks;
        public int Phase = 1;
        public int ContinueUntil;
        public int NextInput = 2 * SimWorld.TicksPerSecond;
        public ulong SavedHash;
        public bool Failed;
        public readonly Random Random = new(2150);
        public readonly List<string> Lines = [];
        public DateTime Started = DateTime.UtcNow;
        // The pause in which orders can be given (World.GameClock), once in phase 1.
        public int PauseAt = -1;
        public int PausedTick = -1;
        public int PauseFrames;
        public int InputsBeforePause;
        // Diplomacy (Simulation SimWorld.Diplomacy): the offer to a computer opponent, made once.
        public bool OfferedAlliance;
    }

    private static SelfTestState? _test;

    private void ReadySelfTest()
    {
        var arg = OS.GetCmdlineUserArgs().FirstOrDefault(a => a == "--replay-selftest" || a.StartsWith("--replay-selftest=", StringComparison.Ordinal));
        if (arg == null)
            return;
        // The campaign's base on its own that starts a mission by itself (--base-autostart): the test runs in that mission.
        if (_test == null && _worlds is { HasMission: false } && OS.GetCmdlineUserArgs().Any(a => a.StartsWith("--base-autostart", StringComparison.Ordinal)))
            return;
        if (_test == null)
        {
            var seconds = arg.Contains('=') && int.TryParse(arg[(arg.IndexOf('=') + 1)..], out var s) ? s : 180;
            // From the world's tick now (a carried home base goes on counting from where it was left).
            _test = new SelfTestState
            {
                Ticks = _world.Tick + seconds * SimWorld.TicksPerSecond, NextInput = _world.Tick + 2 * SimWorld.TicksPerSecond,
                PauseAt = _world.Tick + Math.Min(seconds / 2, 60) * SimWorld.TicksPerSecond,
            };
            GD.Print($"SELFTEST start {_launch.LevelId} ({_levelName}): recording {seconds} s from tick {_world.Tick}, player {_launch.LocalPlayer}, ai {_launch.AiLevel}" +
                     $"{(_mission != null ? ", mission script" : "")}{(_launch.Skirmish != null ? $", skirmish {_launch.Skirmish}" : "")}");
            if (!SaveStore.IsWritable)
            {
                Fail("saves are not writable (use --save-dir with --no-save)");
                return;
            }
        }

        if (_test.Phase is 1)
            _view.TimeScale = SelfTestSpeed;
    }

    private void ProcessSelfTest()
    {
        if (_test == null || _test.Failed)
            return;
        switch (_test.Phase)
        {
            case 1 when _mode == Mode.Live:
                if (SelfTestPause())
                    break;
                TestInput();
                if (_world.Tick >= _test.Ticks)
                    SaveAndLoad("selftest-1", watch: false, nextPhase: 2);
                break;
            case 2 when _mode == Mode.Live && _test.ContinueUntil > 0:
                TestInput();
                if (_world.Tick >= _test.ContinueUntil)
                    SaveAndLoad("selftest-2", watch: true, nextPhase: 3);
                break;
            case 3 when _mode == Mode.Replay:
                if (_view.TimeScale > 0 && _view.TimeScale < SelfTestSpeed && !_cursor!.AtEnd(_world))
                    _view.TimeScale = SelfTestSpeed;
                CheckReplayMemory(_view);
                if (_worlds is { BaseView: { } baseView })
                    CheckReplayMemory(baseView);
                break;
        }
    }

    /// <summary>
    /// A replay is set to keep the memory of the buildings seen for every player it can be watched as (<see cref="SimulationView.RememberFor"/>).
    /// That what they see is then remembered, the QA scenario "fog" checks.
    /// </summary>
    private void CheckReplayMemory(Earth2150.World.SimulationView view)
    {
        if (_bar == null)
            return;
        for (var i = 0; i < _bar.Views.Count; i++)
        {
            if (_bar.Views[i] is { } player && Simulation.Vision.VisionGrid.IsPlayer(player) && (view.RememberFor & (1 << player)) == 0)
            {
                Fail($"the replay does not keep the memory of player {player} (remembered: {view.RememberFor:X})");
                return;
            }
        }
    }

    /// <summary>
    /// The pause in which orders can still be given (World.GameClock, the pause key's path): once, halfway through phase
    /// 1, the game pauses for 30 frames while two orders are given. No tick may run meanwhile, and the orders must be
    /// recorded at the paused tick; the load and the replay then check that they play back exactly. True while pausing.
    /// </summary>
    private bool SelfTestPause()
    {
        var test = _test!;
        if (test.PausedTick < 0)
        {
            if (test.PauseAt < 0 || _world.Tick < test.PauseAt || _view.InTick || Earth2150.World.GameClock.Current is not { Available: true } clock)
                return false;
            clock.TogglePause();
            test.PausedTick = _world.Tick;
            test.PauseFrames = 30;
            test.InputsBeforePause = _recorder.Log.Entries.Count;
            return true;
        }

        if (test.PauseFrames <= 0)
            return false;
        if (_world.Tick != test.PausedTick)
        {
            Fail($"ticks ran while paused ({test.PausedTick} → {_world.Tick})");
            return true;
        }

        test.PauseFrames--;
        if (test.PauseFrames is 20 or 10)
        {
            test.NextInput = _world.Tick;
            TestInput();
        }

        if (test.PauseFrames > 0)
            return true;
        var given = _recorder.Log.Entries.Skip(test.InputsBeforePause).ToList();
        Earth2150.World.GameClock.Current?.TogglePause();
        _view.TimeScale = SelfTestSpeed;
        Line($"SELFTEST paused at tick {test.PausedTick} for 30 frames: {given.Count} orders given meanwhile, recorded at tick " +
             (given.Count > 0 ? string.Join(",", given.Select(e => e.Tick).Distinct()) : "-"));
        if (given.Any(e => e.Tick != test.PausedTick))
            Fail("orders given while paused were not recorded at the paused tick");
        return true;
    }

    private void SaveAndLoad(string name, bool watch, int nextPhase)
    {
        var path = Save(name, SaveStore.PathForName(name));
        var save = path != null ? SaveStore.Read(path) : null;
        if (save == null)
        {
            Fail($"could not write or read back {name}");
            return;
        }

        _test!.SavedHash = save.Log.EndHash;
        if (save.Log.EndHash != _world.StateHash())
        {
            Fail("save end hash differs from the world");
            return;
        }

        var baseInputs = save.Log.Entries.Count(e => e.World != 0);
        Line($"SELFTEST saved {name}: tick {save.Ticks} ({SaveGame.FormatTime(save.Ticks)}), {save.Log.Entries.Count} inputs" +
             (_worlds is { HasMission: true } ? $" ({baseInputs} in the home base world)" : _worlds != null ? " (the home base on its own)" : "") +
             $", {save.Log.Checkpoints.Count} checkpoints, " +
             $"{new FileInfo(path!).Length / 1024.0:0.0} KiB, hash {Simulation.Replay.CommandLog.Hex(save.Log.EndHash)}; " +
             $"{_recorder.NotRecorded} commands from scripts and computer players this session (not recorded)");
        _test.Phase = nextPhase;
        if (!Load(GetTree(), save, watch, out var problem))
            Fail($"load failed: {problem}");
    }

    private void LoadFinishedSelfTest()
    {
        if (_test is not { Phase: 2 } || LastLoad is not { } load)
            return;
        Line($"SELFTEST loaded: {load.Ticks} ticks in {load.Seconds:0.00} s = {load.GameMinutesPerSecond:0.00} game min/s, {load.Checkpoints} checkpoints, " +
             (load.Desync == null ? "all matched" : load.Desync.ToString()));
        if (load.Desync != null)
        {
            Fail("desync while loading");
            return;
        }

        if (_world.StateHash() != _test.SavedHash)
        {
            Fail("loaded state differs from the saved state");
            return;
        }

        // Play on with new input, then save again (recording continues on the loaded log).
        _test.ContinueUntil = _world.Tick + SelfTestContinueTicks;
        _test.NextInput = _world.Tick + 20;
        _view.TimeScale = SelfTestSpeed;
    }

    private void ReplayFinishedSelfTest()
    {
        if (_test is not { Phase: 3 })
            return;
        Line($"SELFTEST replay watched to tick {_world.Tick}: " + (_desync == null ? "all checkpoints matched" : _desync.ToString()));
        if (_desync != null)
            Fail("desync in the replay");
        else if (_world.StateHash() != _test.SavedHash)
            Fail("replay end state differs from the second save");
        else
            Finish();
    }

    /// <summary>The scripted player: a command between ticks every 2-5 s of game time.</summary>
    private void TestInput()
    {
        var test = _test!;
        if (_world.Tick < test.NextInput)
            return;
        var random = test.Random;
        test.NextInput = _world.Tick + random.Next(40, 100);
        var player = _launch.LocalPlayer;
        // A campaign mission with its home base: every third input goes to the base world (recorded with its world tag).
        var world = _worlds != null && random.Next(3) == 0 ? _worlds.BaseWorld : _world;
        var own = world.Units.Where(u => u.Owner == player && u.IsAlive).OrderBy(u => u.Id).ToList();
        var mobile = own.Where(u => !u.IsStructure).ToList();
        (int X, int Y) RandomCell() => (random.Next(2, world.Nav.Width - 2), random.Next(2, world.Nav.Height - 2));
        List<int> Some(List<Unit> units) => units.Where(_ => random.Next(3) > 0).Select(u => u.Id).DefaultIfEmpty(units.Count > 0 ? units[0].Id : 0).ToList();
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
            case 4 when Enum.TryParse<Formats.Par.ParFaction>(_faction, out var faction):
            {
                // Research as the research window gives it (UI.GameHud.Panels): a topic with its chain, a pause or a resume,
                // a cancel with what builds on it.
                var research = world.Player(player).Research;
                var roll = random.Next(4);
                if (roll == 0 && research.Queue.Count > 0)
                {
                    var queued = research.Queue[random.Next(research.Queue.Count)];
                    world.Issue(new PauseResearchCommand(player, queued, !research.IsPaused(queued)));
                }
                else if (roll == 1 && research.Queue.Count > 2)
                {
                    world.Issue(new CancelResearchCommand(player, research.Queue[random.Next(research.Queue.Count)]));
                }
                else
                {
                    var open = HudCatalog.ResearchTopics(world, faction).Where(t => world.ResearchChain(player, t.Id) is { Count: > 0 }).ToList();
                    if (open.Count > 0)
                        world.Issue(new ResearchCommand(player, open[random.Next(open.Count)].Id, Chain: true));
                }

                break;
            }
            case 5 when mobile.Any(u => u.Stats.Harvest != null):
                world.Issue(new HarvestCommand(player, mobile.Where(u => u.Stats.Harvest != null).Select(u => u.Id).ToList()));
                break;
            case 6 when _worlds is { Link.Routes: not null } && own.FirstOrDefault(u => u is { UnderConstruction: false, Stats.Structure.Role: Simulation.Units.StructureRole.LandingZone }) is { } callZone:
            {
                // The original's transporter: boarding, "Zur Mission / Zur Basis", "Entladen", "5000 ein / aus", "Transporter rufen".
                var other = world == _worlds.BaseWorld ? Mission.Campaigns.CampaignWorldLink.MissionWorldNumber : _worlds.Link.BaseWorldNumber;
                var craft = world.TransporterOf(player);
                world.Issue(random.Next(6) switch
                {
                    0 or 1 when craft != null => new TransporterMoveCommand(player, craft.UnitId, other),
                    2 when craft != null => new TransporterUnloadCommand(player, craft.UnitId),
                    3 when craft != null => new TransporterMoneyCommand(player, craft.UnitId, random.Next(2) == 0),
                    4 when mobile.Count > 0 => new TravelCommand(player, Some(mobile), other),
                    _ => new CallTransporterCommand(player, callZone.Id),
                });
                break;
            }

            case 6 when _worlds != null && own.FirstOrDefault(u => u is { UnderConstruction: false, Stats.Structure.Role: Simulation.Units.StructureRole.LandingZone }) is { } zone:
                // The landing zone's transporter: "5000 ein", "5000 aus" and now and then "Zur Mission / Zur Basis".
                world.Issue(random.Next(3) switch
                {
                    0 => new TransporterCreditsCommand(player, zone.Id, -5000),
                    1 => new LaunchTransporterCommand(player, zone.Id, world == _worlds.BaseWorld ? Mission.Campaigns.CampaignWorldLink.MissionWorldNumber : _worlds.Link.BaseWorldNumber),
                    _ => new TransporterCreditsCommand(player, zone.Id, 5000),
                });
                break;
            default:
                if (mobile.Count > 0)
                    world.Issue(new StopCommand(player, [mobile[random.Next(mobile.Count)].Id]));
                // Refitting (Simulation SimWorld.Refit) without further random draws: a building's weapon upgrade under its
                // copula, and the repair units' automatic take-over switched, so their state goes through save and replay.
                if (own.FirstOrDefault(u => u.IsStructure && !u.IsRefitting && world.UpgradeSteps(u, Simulation.Units.UpgradeParts.Weapons).Count > 0) is { } armed)
                    world.Issue(new UpgradeAllWeaponsCommand(player, armed.Id));
                if (mobile.Where(u => u.Stats.Repair != null).Select(u => u.Id).ToList() is { Count: > 0 } repairers)
                    world.Issue(new SetAutoCaptureCommand(player, repairers, world.Tick / 600 % 2 == 0));
                // Diplomacy without further random draws: credits to an ally, and once an offer to a computer opponent,
                // which it answers in the step by its feature bits (Simulation SimWorld.Diplomacy).
                if (_worlds == null)
                {
                    var players = world.Units.Where(u => u.IsAlive && u.Owner >= 0 && u.Owner != player).Select(u => u.Owner).Distinct().Order().ToList();
                    if (players.FirstOrDefault(p => world.RelationTowards(player, p) == Simulation.Scripting.Relation.Ally, -1) is var ally and >= 0 &&
                        (world.Players.FirstOrDefault(p => p.Id == player)?.Money ?? 0) >= 1000)
                        world.Issue(new GiveMoneyCommand(player, ally, 250));
                    if (!test.OfferedAlliance && players.FirstOrDefault(p => world.IsComputerPlayer(p) && !world.AreAllied(player, p), -1) is var rival and >= 0)
                    {
                        world.Issue(new RequestAllianceCommand(player, rival));
                        test.OfferedAlliance = true;
                    }
                }

                break;
        }
    }

    private static void Line(string text)
    {
        GD.Print(text);
        _test?.Lines.Add(text);
    }

    private void Fail(string reason)
    {
        if (_test == null || _test.Failed)
            return;
        _test.Failed = true;
        Line($"SELFTEST FAIL: {reason}");
        Finish();
    }

    private void Finish()
    {
        var test = _test!;
        GD.Print($"REPLAY SELFTEST {(test.Failed ? "FAIL" : "PASS")} {_launch.LevelId}: {(DateTime.UtcNow - test.Started).TotalSeconds:0} s real time");
        GetTree().Quit(test.Failed ? 1 : 0);
    }
}
