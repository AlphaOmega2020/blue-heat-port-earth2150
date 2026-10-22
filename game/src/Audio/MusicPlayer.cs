using Earth2150.Formats.Audio;
using Godot;

namespace Earth2150.Audio;

/// <summary>
/// Plays the original soundtrack by faction and mood with crossfades on the Music bus. It needs the Ogg copies made
/// by <see cref="MediaConverter"/> (Godot cannot decode the original MP2). Until they exist it stays silent and logs
/// once. When a track ends (or is about to), another track of the same faction and mood follows. It avoids repeating
/// the same track when there is a choice. Keeps playing while the game is paused.
/// </summary>
public partial class MusicPlayer : Node
{
    public static MusicPlayer? Instance { get; private set; }

    [Export] public float CrossfadeSeconds { get; set; } = 2.5f;

    /// <summary>Faction of the current playlist (ED, LC, UCS or null for the generic menu theme).</summary>
    public string? Faction { get; private set; }

    public MusicMood? Mood { get; private set; }
    public MusicTrack? CurrentTrack { get; private set; }

    private readonly AudioStreamPlayer[] _decks = new AudioStreamPlayer[2];
    private readonly float[] _gain = new float[2];
    private readonly float[] _target = new float[2];
    private readonly Random _random = new();
    private int _active;
    private bool _advanceQueued;
    private bool _warnedMissing;

    public override void _EnterTree()
    {
        Instance = this;
        AudioBuses.Ensure();
    }

    public override void _ExitTree()
    {
        if (Instance == this)
            Instance = null;
        foreach (var deck in _decks)
        {
            if (deck == null)
                continue;
            deck.Stop();
            deck.Stream = null;
        }
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        for (var i = 0; i < _decks.Length; i++)
        {
            var deck = i;
            _decks[i] = new AudioStreamPlayer { Name = $"Deck{i}", Bus = AudioBuses.Music, VolumeDb = -80f };
            _decks[i].Finished += () => OnDeckFinished(deck);
            AddChild(_decks[i]);
        }
    }

    /// <summary>
    /// Switches to the playlist for <paramref name="faction"/> + <paramref name="mood"/> (no-op if it is already playing,
    /// unless <paramref name="restart"/>). Falls back to the generic menu theme or to another faction when needed.
    /// </summary>
    public void Play(string? faction, MusicMood mood, bool restart = false)
    {
        if (!restart && CurrentTrack != null && Mood == mood && string.Equals(Faction, faction, StringComparison.OrdinalIgnoreCase))
            return;
        Faction = faction;
        Mood = mood;
        PlayNext();
    }

    /// <summary>Crossfades to a specific track. Returns false if it is not converted yet.</summary>
    public bool PlayTrack(MusicTrack track)
    {
        Faction = track.Faction;
        Mood = track.Mood;
        return StartTrack(track);
    }

    /// <summary>Fades out and stops (default fade: <see cref="CrossfadeSeconds"/>).</summary>
    public void Stop()
    {
        Mood = null;
        CurrentTrack = null;
        _target[0] = _target[1] = 0f;
    }

    /// <summary>Tracks matching faction + mood, with fallbacks; regardless of conversion state.</summary>
    public static IReadOnlyList<MusicTrack> Candidates(string? faction, MusicMood mood)
    {
        var tracks = MediaCache.MusicTracks;
        var exact = tracks.Where(t => t.Mood == mood && string.Equals(t.Faction, faction, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count > 0)
            return exact;
        if (mood == MusicMood.Menu)
        {
            var generic = tracks.Where(t => t.Mood == MusicMood.Menu && t.Faction == null).ToList();
            if (generic.Count > 0)
                return generic;
        }

        return tracks.Where(t => t.Mood == mood).ToList();
    }

    public override void _Process(double delta)
    {
        var step = CrossfadeSeconds <= 0f ? 1f : (float)delta / CrossfadeSeconds;
        for (var i = 0; i < _decks.Length; i++)
        {
            _gain[i] = Mathf.MoveToward(_gain[i], _target[i], step);
            _decks[i].VolumeDb = Mathf.LinearToDb(Mathf.Max(_gain[i], 0.0001f));
            if (_gain[i] <= 0f && _target[i] <= 0f && _decks[i].Playing)
                _decks[i].Stop();
        }

        // Start the next track early so it crossfades with the end of the current one.
        var active = _decks[_active];
        if (Mood != null && CurrentTrack != null && active.Playing && !_advanceQueued && active.Stream != null)
        {
            var remaining = active.Stream.GetLength() - active.GetPlaybackPosition();
            if (remaining < CrossfadeSeconds)
            {
                _advanceQueued = true;
                PlayNext();
            }
        }
    }

    private void OnDeckFinished(int deck)
    {
        if (deck == _active && Mood != null && !_advanceQueued)
            PlayNext();
    }

    private void PlayNext()
    {
        if (Mood is not { } mood)
            return;

        var candidates = Candidates(Faction, mood).Where(MediaCache.HasMusic).ToList();
        if (candidates.Count == 0)
        {
            if (!_warnedMissing)
            {
                _warnedMissing = true;
                GD.Print($"Music: no converted tracks in {MediaCache.MusicDirectory}; music stays silent until MediaConverter.StartConversion() has run.");
            }

            CurrentTrack = null;
            _target[0] = _target[1] = 0f;
            return;
        }

        if (candidates.Count > 1 && CurrentTrack != null)
            candidates.Remove(CurrentTrack);
        StartTrack(candidates[_random.Next(candidates.Count)]);
    }

    private bool StartTrack(MusicTrack track)
    {
        if (!MediaCache.HasMusic(track))
            return false;
        var stream = AudioStreamOggVorbis.LoadFromFile(MediaCache.MusicPath(track));
        if (stream == null)
        {
            GD.PushWarning($"Music: cannot load {MediaCache.MusicPath(track)}");
            return false;
        }

        stream.Loop = false;
        var next = 1 - _active;
        _decks[next].Stop();
        _decks[next].Stream = stream;
        _gain[next] = 0f;
        _target[next] = 1f;
        _decks[next].VolumeDb = -80f;
        _decks[next].Play();
        _target[_active] = 0f;
        _active = next;
        _advanceQueued = false;
        CurrentTrack = track;
        return true;
    }
}
