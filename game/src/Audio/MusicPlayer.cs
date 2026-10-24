using Earth2150.Formats.Audio;
using Godot;

namespace Earth2150.Audio;

/// <summary>
/// Plays the original soundtrack by faction and mood with crossfades on the Music bus. It needs the Ogg copies made
/// by <see cref="MediaConverter"/> (Godot cannot decode the original MP2). Until they exist it stays silent and logs
/// once. When a track ends (or is about to), the next one follows: in a game the <see cref="Situation"/> (World's
/// <see cref="MusicDirector"/>, the original's rule) picks day, night or war, and those play the original's playlists in
/// order (<see cref="MusicPack"/>, ambient tracks included); other moods pick a track at random, avoiding a repeat.
/// Screens ask for a mood with <see cref="RequestMood"/> (statistics). Keeps playing while the game is paused.
/// </summary>
public partial class MusicPlayer : Node
{
    public static MusicPlayer? Instance { get; private set; }

    [Export] public float CrossfadeSeconds { get; set; } = 2.5f;

    /// <summary>Faction of the current playlist (ED, LC, UCS or null for the generic menu theme).</summary>
    public string? Faction { get; private set; }

    public MusicMood? Mood { get; private set; }
    public MusicTrack? CurrentTrack { get; private set; }

    /// <summary>
    /// Picks the mood of the next track when one ends (in a game: <see cref="MusicDirector"/>); null keeps the mood. Not
    /// asked while a <see cref="RequestedMood"/> holds.
    /// </summary>
    public Func<MusicMood?>? Situation { get; set; }

    /// <summary>A mood a screen asked for (<see cref="RequestMood"/>), which the in-game rules leave alone until released.</summary>
    public static MusicMood? RequestedMood { get; private set; }

    /// <summary>
    /// For screens: play <paramref name="mood"/> now (e.g. <see cref="MusicMood.Statistics"/> on the statistics screen) for
    /// the current faction, or for <paramref name="faction"/> (ED, UCS, LC; null: the current one). It holds until
    /// <see cref="ReleaseMood"/> or another request; the in-game rules (day, night, war) do not override it meanwhile.
    /// </summary>
    public static void RequestMood(MusicMood mood, string? faction = null)
    {
        RequestedMood = mood;
        Instance?.Play(faction ?? Instance.Faction, mood);
    }

    /// <summary>Ends a <see cref="RequestMood"/>: the next track follows the in-game rules again (the menu sets its own mood).</summary>
    public static void ReleaseMood() => RequestedMood = null;

    private readonly Dictionary<(string Faction, MusicMood Mood), int> _playlistIndex = new();
    private static readonly Dictionary<string, MusicPack?> Packs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The original's music pack of a faction (rules entry MUSIC_PACK_ED|UCS|LC), or null without one.</summary>
    public static MusicPack? PackOf(string? faction)
    {
        if (faction == null || Core.GameAssets.Files == null)
            return null;
        if (Packs.TryGetValue(faction, out var cached))
            return cached;
        MusicPack? pack = null;
        try
        {
            if (Core.GameAssets.Rules.Find("MUSIC_PACK_" + faction) is { } entry)
                pack = MusicPack.FromFields(entry.Fields.Where(f => f.IsString).Select(f => f.String).ToList());
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or InvalidDataException)
        {
            GD.PushWarning($"Music: no music pack for {faction}: {e.Message}");
        }

        Packs[faction] = pack;
        return pack;
    }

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

    /// <summary>Goes on to the next track as if the current one had ended (the situation picks its mood; QA, debugging).</summary>
    public void Advance() => PlayNext(ended: true);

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
                PlayNext(ended: true);
            }
        }
    }

    private void OnDeckFinished(int deck)
    {
        if (deck == _active && Mood != null && !_advanceQueued)
            PlayNext(ended: true);
    }

    /// <summary>Starts the next track of the mood; at the end of a track (<paramref name="ended"/>) the situation picks the mood first.</summary>
    private void PlayNext(bool ended = false)
    {
        if (ended && RequestedMood == null && Mood is not null && Situation?.Invoke() is { } situation)
            Mood = situation;
        if (Mood is not { } mood)
            return;

        if (PlaylistTrack(mood) is { } listed)
        {
            StartTrack(listed);
            return;
        }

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

    /// <summary>
    /// The next track of the original's playlist for an in-game mood (day, night, war), in order and starting over,
    /// skipping tracks not converted yet; null without a pack (the random choice of <see cref="Candidates"/> then).
    /// </summary>
    private MusicTrack? PlaylistTrack(MusicMood mood)
    {
        if (Faction == null || PackOf(Faction)?.Playlist(mood) is not { Count: > 0 } list)
            return null;
        var key = (Faction.ToUpperInvariant(), mood);
        var index = _playlistIndex.GetValueOrDefault(key, -1);
        for (var step = 1; step <= list.Count; step++)
        {
            var i = (index + step) % list.Count;
            if (TrackNamed(list[i]) is { } track && MediaCache.HasMusic(track))
            {
                _playlistIndex[key] = i;
                return track;
            }
        }

        return null;
    }

    /// <summary>The track whose file is called <paramref name="name"/> (the pack's names: "EDday_1", "Edamb", "Main").</summary>
    private static MusicTrack? TrackNamed(string name) =>
        MediaCache.MusicTracks.FirstOrDefault(t => string.Equals(System.IO.Path.GetFileNameWithoutExtension(t.FilePath), name, StringComparison.OrdinalIgnoreCase));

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
