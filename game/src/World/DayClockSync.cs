using Earth2150.Atmosphere;
using Earth2150.Persistence;
using Earth2150.Simulation;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Hands the options' length of day to the game's clock (SimWorld.DayLengthTicks) in a single-player game: "Tageslänge" and
/// "Tag-und-Nacht-Wechsel" (or <c>--day-length</c>, <c>--daynight=off</c>, see <see cref="EnvironmentController.WantedDayLengthTicks"/>),
/// at the start and whenever they change during the game, with <c>--time</c> once at the start of a new game. The clock
/// decides the solar power and night sight, so it is game state: the length goes in as a <see cref="SetDayClockCommand"/>
/// of the local player, recorded in replays. Nothing is sent in a network game (the host's length of day is fixed at the
/// start by the setup's <c>daylength=</c> and the clock is locked, SimWorld.DayClockLocked: a client option must not change
/// the shared rules mid-match), nor while a replay plays or a save is fast-forwarded. A campaign's home base alone gets it
/// (the link shares the length and the clock with the mission area): the mission world steps that tick on its old clock and
/// takes the new one from the link's share after the base's step, one tick later, the same order as a base script's SetTime
/// (CampaignWorldLink). A game from a save sends the length once on its first frame whatever the world shows, to run after
/// a command the save's fast-forward left queued. Created by Main.StartLevel after the game session and the lockstep, and by the sandbox.
/// </summary>
public partial class DayClockSync : Node
{
    // Set by Attach before the node is added to the tree, so _Process never runs without it.
    private SimulationView _view = null!;
    private Campaigns.CampaignWorlds? _worlds;
    private int _player;
    private bool _timeSent;
    private readonly Dictionary<SimWorld, int> _sent = new(ReferenceEqualityComparer.Instance);
    private readonly List<SimWorld> _targets = new(2);

    /// <summary>Creates the sync for a level Main just set up; null without a simulation.</summary>
    public static DayClockSync? Attach(Node host, int localPlayer)
    {
        if (host.GetNodeOrNull<SimulationView>("Simulation") is not { } view)
            return null;
        var sync = new DayClockSync
        {
            Name = "DayClockSync", _view = view, _player = localPlayer,
            // Before the simulation view's _Process (priority 0, which steps the world): the start command goes in with the first
            // frame's tick, not after a first frame that already stepped the world with the default clock. Nothing else in the
            // game uses a priority between NetGame's -100 and 0 (grep ProcessPriority).
            ProcessPriority = -10,
            _worlds = host.GetNodeOrNull<Campaigns.CampaignWorlds>("CampaignWorlds"),
        };
        host.AddChild(sync);
        return sync;
    }

    /// <summary>Whether this game may set the clock now (see the class comment).</summary>
    private static bool MaySend =>
        Net.NetGame.Current == null && GameSession.Current is not ({ IsReplay: true } or { IsLoading: true });

    public override void _Process(double delta)
    {
        if (EnvironmentController.Instance is not { } environment || _view.World == null || _view.World.DayClockLocked || !MaySend)
            return;
        var wanted = environment.WantedDayLengthTicks;
        // --time is a test argument for a new game: a game from a save or replay keeps its own time of day.
        var startedFromSave = GameSession.Current is { StartedFromSave: true };
        int? time = _timeSent || startedFromSave ? null : environment.WantedStartTimeOfDay;
        // A game from a save sends its wanted length once on the first frame even when the world already shows it: the save's
        // last tick may have left a SetDayClockCommand queued (the world still shows the old length after the fast-forward), which
        // would run with the first live tick and undo the option for a frame; the command sent now runs after it in the same tick
        // (a SetDayLength to the length the world has is a no-op).
        var fromSaveStart = startedFromSave && !_timeSent;
        _targets.Clear();
        // A campaign's home base alone gets the command (and --time): the link carries its length of day and clock to the mission
        // world (CampaignWorldLink.ShareClock; the command's time counts as a clock set, SimWorld.SetTimeOfDay). Sent to both, the length would go mission -> old -> new within one tick, and each
        // SetDayLength rescales the batteries' stored energy with truncation, so the mission's batteries would lose a few units.
        if (_worlds != null && IsInstanceValid(_worlds))
            _targets.Add(_worlds.BaseWorld);
        else
            _targets.Add(_view.World);

        foreach (var world in _targets)
        {
            // Sent once per wish: the command runs with the next tick, until then the world keeps its length. What counts is the
            // length the world will have once its queued commands have run (the one sent last, while the world has not reached it):
            // with the simulation paused, a length B chosen and then the world's current A again leaves B queued, so A must be
            // sent after it (the commands run in order) instead of being taken for "nothing to do".
            var hasPending = _sent.TryGetValue(world, out var pending);
            if (hasPending && world.DayLengthTicks == pending)
            {
                _sent.Remove(world); // reached
                hasPending = false;
            }

            var after = hasPending ? pending : world.DayLengthTicks;
            if (after == wanted && time == null && !fromSaveStart)
                continue;

            world.Issue(new SetDayClockCommand(_player, wanted, time ?? -1));
            _sent[world] = wanted;
        }

        _timeSent = true;
    }
}
