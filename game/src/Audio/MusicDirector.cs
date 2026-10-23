using Earth2150.Formats.Audio;
using Earth2150.Simulation;
using Earth2150.World;
using Godot;

namespace Earth2150.Audio;

/// <summary>
/// Picks the in-game music like the original (<see cref="MusicRules"/>): day or night by the clock of the world shown
/// (Atmosphere.EnvironmentController), war when the player's units or buildings are hit, checked every 60 ticks; the
/// tracks of each mood follow the faction's playlists (<see cref="MusicPack"/>, ambient tracks inside day and night).
/// A mood a screen asked for (<see cref="MusicPlayer.RequestMood"/>, e.g. statistics) is left alone. Created by
/// Main.SetupGameplay for the local player.
/// </summary>
public partial class MusicDirector : Node
{
    /// <summary>The main view: its ticks are the clock of the checks.</summary>
    public SimulationView View { get; set; } = null!;
    public int Player { get; set; }
    /// <summary>The player's faction (ED, UCS, LC), or null for the generic music.</summary>
    public string? Faction { get; set; }

    private readonly Dictionary<SimulationView, Action<IReadOnlyList<SimEvent>>> _views = new();
    private bool _hit;
    private double? _sinceHit;
    private int _ticks;
    private MusicPlayer? _player;

    /// <summary>The running game's director, or null.</summary>
    public static MusicDirector? Current { get; private set; }

    /// <summary>The mood the rules pick now (QA, tests): what the next track would be.</summary>
    public MusicMood Situation => MusicRules.Choose(Hour(), _sinceHit);

    /// <summary>Real seconds since the last hit on the player (null: none yet; QA).</summary>
    public double? SecondsSinceHit => _sinceHit;

    public override void _Ready()
    {
        Current = this;
        MusicPlayer.ReleaseMood(); // a new game: a screen's request (statistics) is over
        Watch(View);
        _player = MusicPlayer.Instance;
        // The first check (after 60 ticks, as in the original) picks the first track: by then a mission script has set its
        // time of day. The menu's music plays on until then.
        if (_player != null)
            _player.Situation = NextMood;
    }

    public override void _ExitTree()
    {
        foreach (var (view, handler) in _views)
        {
            if (IsInstanceValid(view))
                view.TickEvents -= handler;
        }

        _views.Clear();
        if (_player != null && IsInstanceValid(_player))
            _player.Situation = null;
        if (Current == this)
            Current = null;
    }

    private void Watch(SimulationView view)
    {
        if (_views.ContainsKey(view))
            return;
        Action<IReadOnlyList<SimEvent>> handler = events => OnTickEvents(view, events);
        _views[view] = handler;
        view.TickEvents += handler;
    }

    private MusicMood? NextMood() => Situation;

    private static float Hour() => Atmosphere.EnvironmentController.Instance?.Hour ?? 12f;

    public override void _Process(double delta)
    {
        // A campaign mission's home base runs as a world of its own (Campaigns.CampaignWorlds): hits there count too while shown.
        if (GetParent()?.GetNodeOrNull<Campaigns.CampaignWorlds>("CampaignWorlds") is { } worlds && IsInstanceValid(worlds) && worlds.BaseView is { } baseView &&
            IsInstanceValid(baseView))
            Watch(baseView);
        // Seconds since the last hit run with the game (the original counts ticks at the running speed: real seconds).
        if (_sinceHit != null && View.TimeScale > 0 && !GetTree().Paused)
            _sinceHit += delta;
    }

    private void OnTickEvents(SimulationView view, IReadOnlyList<SimEvent> events)
    {
        if (Persistence.GameSession.FastForwarding)
            return; // a save being loaded replays its ticks: no music for those
        // A hit on the player's unit or building in the world shown (the original's 0x40D880 → 0x4B89B0).
        if (view.Presenting)
        {
            foreach (var e in events)
            {
                var hit = e switch
                {
                    UnitDamaged { Amount: > 0, WeaponId: not null } damaged => view.World.Find(damaged.UnitId)?.Owner == Player,
                    UnitDestroyed { KillerId: not 0 } destroyed => destroyed.Owner == Player,
                    _ => false,
                };
                if (hit)
                {
                    _hit = true;
                    _sinceHit = 0;
                }
            }
        }

        if (view == View && ++_ticks % MusicRules.CheckTicks == 0)
            Check();
    }

    /// <summary>The original's check every 60 ticks: a hit since the last one switches to war at once.</summary>
    private void Check()
    {
        var hit = _hit;
        _hit = false;
        if (_player == null || !IsInstanceValid(_player) || MusicPlayer.RequestedMood != null)
            return;
        if (_player.CurrentTrack == null || _player.Mood is not (MusicMood.Day or MusicMood.Night or MusicMood.War) ||
            !string.Equals(_player.Faction, Faction, StringComparison.OrdinalIgnoreCase))
        {
            // The game's first check, a screen's mood just released, or nothing playing (not converted yet): the situation.
            _player.Play(Faction, Situation);
            return;
        }

        if (MusicRules.Interrupt(hit, _player.Mood) is { } mood)
        {
            GD.Print($"Music: {mood} (hit on player {Player} at tick {View.World.Tick})");
            _player.Play(Faction, mood);
        }
    }
}
