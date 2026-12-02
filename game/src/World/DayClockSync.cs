using Earth2150.Atmosphere;
using Earth2150.Persistence;
using Earth2150.Simulation;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Hands the options' length of day to the game's clock (SimWorld.DayLengthTicks): "Tageslänge" and "Tag-und-Nacht-Wechsel"
/// (or <c>--day-length</c>, <c>--daynight=off</c>, see <see cref="EnvironmentController.WantedDayLengthTicks"/>), at the
/// start and whenever they change during the game, with <c>--time</c> once at the start. The clock decides the solar power
/// and night sight, so it is game state: the length goes in as a <see cref="SetDayClockCommand"/> of the local player,
/// recorded in replays and run on every peer. Only a single player or the network host sends it (a guest's options do not
/// change the host's game), never while a replay plays or a save is fast-forwarded. A campaign's home base and mission
/// area get it both (they share the clock). Created by Main.StartLevel after the game session and the lockstep.
/// </summary>
public partial class DayClockSync : Node
{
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
            _worlds = host.GetNodeOrNull<Campaigns.CampaignWorlds>("CampaignWorlds"),
        };
        host.AddChild(sync);
        return sync;
    }

    /// <summary>Whether this game may set the clock now (see the class comment).</summary>
    private static bool MaySend =>
        (Net.NetGame.Current is not { } net || net.IsHost) && GameSession.Current is not ({ IsReplay: true } or { IsLoading: true });

    public override void _Process(double delta)
    {
        if (EnvironmentController.Instance is not { } environment || _view.World == null || !MaySend)
            return;
        var wanted = environment.WantedDayLengthTicks;
        int? time = _timeSent ? null : environment.WantedStartTimeOfDay;
        _targets.Clear();
        _targets.Add(_view.World);
        if (_worlds != null && IsInstanceValid(_worlds))
        {
            if (!_targets.Contains(_worlds.BaseWorld))
                _targets.Add(_worlds.BaseWorld);
            if (_worlds.MissionWorld is { } mission && !_targets.Contains(mission))
                _targets.Add(mission);
        }

        foreach (var world in _targets)
        {
            // Sent once per wish: the command runs with the next tick (later in a network game), until then the world keeps its length.
            if (world.DayLengthTicks == wanted)
            {
                _sent.Remove(world);
                if (time == null)
                    continue;
            }
            else if (time == null && _sent.TryGetValue(world, out var sent) && sent == wanted)
            {
                continue;
            }

            world.Issue(new SetDayClockCommand(_player, wanted, time ?? -1));
            _sent[world] = wanted;
        }

        _timeSent = true;
    }
}
