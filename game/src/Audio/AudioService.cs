using Earth2150.Core;
using Earth2150.Formats.Audio;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Godot;

namespace Earth2150.Audio;

/// <summary>
/// Plays the original sound events (WPK packs) from the mounted install. Add one instance to the scene tree;
/// it is reachable as <see cref="Instance"/>.
/// <list type="bullet">
/// <item><see cref="PlayAt"/>: positional world sounds (explosions, shots, unit voices in the world) from a pool of
/// <see cref="AudioStreamPlayer3D"/> on the Effects bus, with at most <see cref="MaxInstancesPerPack"/> copies of one event.</item>
/// <item><see cref="PlayUi"/>: non-positional UI sounds (a pack name or an <c>interface\*.wav</c> name such as <c>ButtonED</c>).</item>
/// <item><see cref="PlayVoice"/>: unit responses and advisor messages on the Voice bus, queued and never overlapping.</item>
/// <item><see cref="AttachLoop"/>: looping engine/work sounds (<c>SND_*</c>) attached to a moving node.</item>
/// </list>
/// RTS listener model (1 world unit = 1 terrain cell; the camera zooms 3–320 units): when <see cref="ListenerFocus"/> is
/// set (the camera rig's ground focus), the listener sits on the view ray at most <see cref="ListenerHeight"/> above the
/// focus, so what is in the middle of the screen is heard at every zoom. Inverse-distance attenuation with
/// <see cref="UnitSize"/> 10 and <see cref="MaxDistance"/> 120 covers a close-up view, and both grow with zoom
/// (up to <see cref="MaxZoomScale"/>) so a zoomed-out view still hears the visible area, plus up to
/// <see cref="ZoomOutAttenuationDb"/> of extra damping. Presentation only: randomness uses <see cref="System.Random"/>.
/// </summary>
public partial class AudioService : Node
{
    public static AudioService? Instance { get; private set; }

    [Export] public int PositionalVoices { get; set; } = 32;
    [Export] public int UiVoices { get; set; } = 4;
    [Export] public int MaxInstancesPerPack { get; set; } = 4;
    [Export] public int MaxQueuedVoices { get; set; } = 2;

    /// <summary>Distance (world units) within which a sound plays at full volume; gain falls as UnitSize/distance beyond.</summary>
    [Export] public float UnitSize { get; set; } = 10f;

    /// <summary>Distance beyond which positional sounds are culled (scaled by zoom).</summary>
    [Export] public float MaxDistance { get; set; } = 120f;

    /// <summary>Maximum distance of the listener from the focus point, measured along the view ray.</summary>
    [Export] public float ListenerHeight { get; set; } = 20f;

    /// <summary>Camera distance at which zoom scaling starts.</summary>
    [Export] public float ZoomReference { get; set; } = 40f;

    [Export] public float MaxZoomScale { get; set; } = 5f;
    [Export] public float FullZoomOutDistance { get; set; } = 320f;
    [Export] public float ZoomOutAttenuationDb { get; set; } = 6f;

    /// <summary>Ground focus of the camera (e.g. the RtsCamera rig node). Without it the active Camera3D is the listener.</summary>
    public Node3D? ListenerFocus { get; set; }

    private sealed class Slot(AudioStreamPlayer3D player)
    {
        public AudioStreamPlayer3D Player { get; } = player;
        public string? Pack;
        public ulong StartedMs;
        public float BaseDb;
    }

    private readonly Random _random = new();
    private readonly Dictionary<string, AudioStreamWav?> _streams = new(StringComparer.Ordinal);
    private readonly List<Slot> _positional = [];
    private readonly List<AudioStreamPlayer> _ui = [];
    private readonly Dictionary<AudioStreamPlayer3D, float> _loops = [];
    private readonly Queue<(string Pack, AudioStreamWav Stream, float Db)> _voiceQueue = new();
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);
    private AudioStreamPlayer _voice = null!;
    private AudioListener3D _listener = null!;
    private string? _currentVoicePack;
    private int _nextUi;
    private float _zoomScale = 1f, _zoomDb;
    private SoundLibrary? _library;
    private LanguageFile? _language;
    private bool _libraryFailed, _languageFailed;

    /// <summary>All sound packs of the install, loaded on first use; null if the game data is not mounted.</summary>
    public SoundLibrary? Library
    {
        get
        {
            if (_library == null && !_libraryFailed)
                _library = TryLoad(() => SoundLibrary.Load(GameAssets.RequireFiles()), "sound packs", ref _libraryFailed);
            return _library;
        }
    }

    /// <summary>The localisation table (language.lan), loaded on first use; null if unavailable.</summary>
    public LanguageFile? Language
    {
        get
        {
            if (_language == null && !_languageFailed)
                _language = TryLoad(() => LanguageFile.Load(GameAssets.RequireFiles()), "language.lan", ref _languageFailed);
            return _language;
        }
    }

    /// <summary>Localised text for a <c>translate…</c> id (the id itself if unknown or unavailable).</summary>
    public string Translate(string id) => Language?.Get(id) ?? id;

    public float MasterVolume { get => AudioBuses.GetVolume(AudioBuses.Master); set => AudioBuses.SetVolume(AudioBuses.Master, value); }
    public float MusicVolume { get => AudioBuses.GetVolume(AudioBuses.Music); set => AudioBuses.SetVolume(AudioBuses.Music, value); }
    public float EffectsVolume { get => AudioBuses.GetVolume(AudioBuses.Effects); set => AudioBuses.SetVolume(AudioBuses.Effects, value); }
    public float VoiceVolume { get => AudioBuses.GetVolume(AudioBuses.Voice); set => AudioBuses.SetVolume(AudioBuses.Voice, value); }
    public float UiVolume { get => AudioBuses.GetVolume(AudioBuses.Ui); set => AudioBuses.SetVolume(AudioBuses.Ui, value); }

    public override void _EnterTree()
    {
        if (Instance != null && Instance != this)
            GD.PushWarning("AudioService: a second instance replaces the first.");
        Instance = this;
        AudioBuses.Ensure();
    }

    public override void _ExitTree()
    {
        if (Instance == this)
            Instance = null;
        StopAll();
        ClearCache();
    }

    /// <summary>Stops every sound this service started (positional, UI, voices); attached loops are left alone.</summary>
    public void StopAll()
    {
        StopVoices();
        foreach (var slot in _positional)
        {
            slot.Player.Stop();
            slot.Player.Stream = null;
            slot.Pack = null;
        }

        foreach (var player in _ui)
        {
            player.Stop();
            player.Stream = null;
        }

        if (_voice != null)
            _voice.Stream = null;
    }

    public override void _Ready()
    {
        _listener = new AudioListener3D { Name = "Listener" };
        AddChild(_listener);

        for (var i = 0; i < PositionalVoices; i++)
        {
            var player = new AudioStreamPlayer3D
            {
                Name = $"Positional{i}",
                Bus = AudioBuses.Effects,
                AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.InverseDistance,
                UnitSize = UnitSize,
                MaxDistance = MaxDistance,
                MaxDb = 0f,
                PanningStrength = 0.8f,
            };
            AddChild(player);
            _positional.Add(new Slot(player));
        }

        for (var i = 0; i < UiVoices; i++)
        {
            // UI sounds keep playing while the game is paused.
            var player = new AudioStreamPlayer { Name = $"Ui{i}", Bus = AudioBuses.Ui, ProcessMode = ProcessModeEnum.Always };
            AddChild(player);
            _ui.Add(player);
        }

        _voice = new AudioStreamPlayer { Name = "Voice", Bus = AudioBuses.Voice };
        _voice.Finished += OnVoiceFinished;
        AddChild(_voice);
    }

    public override void _Process(double delta)
    {
        UpdateListener();
        foreach (var slot in _positional)
        {
            if (slot.Player.Playing)
                ApplyAttenuation(slot.Player, slot.BaseDb);
        }

        if (_loops.Count > 0)
        {
            // Removing entries while a dictionary is walked is allowed; a copy would be made every frame.
            foreach (var (player, baseDb) in _loops)
            {
                if (!IsInstanceValid(player) || !player.IsInsideTree())
                    _loops.Remove(player);
                else
                    ApplyAttenuation(player, baseDb);
            }
        }
    }

    /// <summary>Plays a random variant of <paramref name="packName"/> at a world position. Returns the player, or null if culled/unavailable.</summary>
    public AudioStreamPlayer3D? PlayAt(string packName, Vector3 position, int group = -1)
    {
        if (!IsNodeReady() || !IsAudible(position) || !TryPick(packName, group, out var entry, out var stream))
            return null;

        var slot = AcquireSlot(packName);
        var player = slot.Player;
        player.Stop();
        player.Stream = stream;
        player.GlobalPosition = position;
        slot.Pack = packName;
        slot.StartedMs = Time.GetTicksMsec();
        slot.BaseDb = Mathf.LinearToDb(entry.Gain);
        ApplyAttenuation(player, slot.BaseDb);
        player.Play();
        return player;
    }

    /// <summary>Plays a UI sound: a pack name, or the name of a <c>Wave22kH\interface</c> wave (e.g. <c>ButtonED</c>, <c>moveInLC</c>).</summary>
    public AudioStreamPlayer? PlayUi(string packOrInterfaceSound)
    {
        if (!IsNodeReady())
            return null;

        AudioStreamWav? stream;
        var volumeDb = 0f;
        if (Library?.TryGetPack(packOrInterfaceSound, out _) == true)
        {
            if (!TryPick(packOrInterfaceSound, -1, out var entry, out stream))
                return null;
            volumeDb = Mathf.LinearToDb(entry.Gain);
        }
        else
        {
            stream = GetStream($@"interface\{packOrInterfaceSound}.wav");
            if (stream == null)
            {
                WarnOnce(packOrInterfaceSound, $"UI sound '{packOrInterfaceSound}' is neither a pack nor an interface wave.");
                return null;
            }
        }

        var player = _ui.FirstOrDefault(p => !p.Playing) ?? _ui[_nextUi++ % _ui.Count];
        player.Stream = stream;
        player.VolumeDb = volumeDb;
        player.Play();
        return player;
    }

    /// <summary>
    /// Queues a voice line (TALK_* responses, EDM/LCM/UCM messages). Voices never overlap: the line plays when the
    /// current one ends. Returns false when dropped (same event already playing/queued, queue full, or no wave).
    /// </summary>
    public bool PlayVoice(string packName, int group = -1)
    {
        if (!IsNodeReady())
            return false;
        if (_voice.Playing && string.Equals(_currentVoicePack, packName, StringComparison.OrdinalIgnoreCase))
            return false;
        if (_voiceQueue.Any(v => string.Equals(v.Pack, packName, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (_voice.Playing && _voiceQueue.Count >= MaxQueuedVoices)
            return false;
        if (!TryPick(packName, group, out var entry, out var stream))
            return false;

        var db = Mathf.LinearToDb(entry.Gain);
        if (_voice.Playing)
            _voiceQueue.Enqueue((packName, stream, db));
        else
            StartVoice(packName, stream, db);
        return true;
    }

    public bool IsVoicePlaying => _voice?.Playing == true;

    /// <summary>Pack of the voice line playing now (null when silent), e.g. to let a new unit response cut an old one.</summary>
    public string? CurrentVoice => IsVoicePlaying ? _currentVoicePack : null;

    /// <summary>Voice lines waiting behind the current one.</summary>
    public int QueuedVoices => _voiceQueue.Count;

    /// <summary>Stops the current voice line and drops the queue.</summary>
    public void StopVoices()
    {
        _voiceQueue.Clear();
        _voice?.Stop();
        _currentVoicePack = null;
    }

    /// <summary>
    /// Attaches a looping positional sound (engine/work packs such as <c>SND_EDUHT</c>, <c>SND_UMIWork</c>) to
    /// <paramref name="parent"/>, at its origin or at the world position <paramref name="at"/>. It follows the node and is freed with
    /// it. Returns null if unavailable.
    /// </summary>
    public AudioStreamPlayer3D? AttachLoop(Node3D parent, string packName, int group = -1, Vector3? at = null)
    {
        var entry = Library?.Pick(packName, _random, group);
        if (entry == null || entry.Gain <= 0f)
            return null;
        var stream = GetStream(entry.WavePath, loop: true);
        if (stream == null)
            return null;

        var player = new AudioStreamPlayer3D
        {
            Name = "Loop_" + packName,
            Stream = stream,
            Bus = AudioBuses.Effects,
            AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.InverseDistance,
            MaxDb = 0f,
            PanningStrength = 0.8f,
        };
        var baseDb = Mathf.LinearToDb(entry.Gain);
        ApplyAttenuation(player, baseDb);
        _loops[player] = baseDb;
        parent.AddChild(player);
        if (at is { } position)
            player.GlobalPosition = position; // before it plays, or it would start at the parent's place
        player.Play();
        return player;
    }

    /// <summary>A cached Godot stream for a wave path relative to <c>Wave22kH\</c> (e.g. <c>EXPL\Ex_sm1.wav</c>).</summary>
    public AudioStreamWav? GetStream(string wavePath, bool loop = false)
    {
        var key = GameFileSystem.Normalize(wavePath) + (loop ? "|loop" : "");
        if (_streams.TryGetValue(key, out var cached))
            return cached;

        AudioStreamWav? stream = null;
        try
        {
            var entry = GameAssets.RequireFiles().Find(SoundLibrary.ResolveWavePath(wavePath));
            if (entry != null)
                stream = CreateStream(WaveFile.Parse(entry.Read()), loop);
            if (stream == null)
                WarnOnce(key, $"Wave '{wavePath}' missing or unsupported.");
        }
        catch (Exception e)
        {
            WarnOnce(key, $"Wave '{wavePath}': {e.Message}");
        }

        _streams[key] = stream;
        return stream;
    }

    /// <summary>Releases cached streams (e.g. when leaving a mission). Players still holding a stream keep it alive.</summary>
    public void ClearCache()
    {
        foreach (var stream in _streams.Values)
            stream?.Dispose();
        _streams.Clear();
    }

    /// <summary>Converts decoded PCM to an <see cref="AudioStreamWav"/> (avoids LoadFromBuffer's LIST-chunk warnings).</summary>
    public static AudioStreamWav? CreateStream(WaveFile wave, bool loop = false)
    {
        if (wave.FormatTag != WaveFile.FormatPcm || wave.BitsPerSample is not (8 or 16) || wave.Channels is < 1 or > 2 || wave.BlockAlign <= 0)
            return null;

        var data = wave.Pcm[..(wave.SampleFrames * wave.BlockAlign)].ToArray();
        if (wave.BitsPerSample == 8)
        {
            // WAV stores unsigned 8-bit samples; Godot expects signed.
            for (var i = 0; i < data.Length; i++)
                data[i] ^= 0x80;
        }

        var stream = new AudioStreamWav
        {
            Format = wave.BitsPerSample == 8 ? AudioStreamWav.FormatEnum.Format8Bits : AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = wave.SampleRate,
            Stereo = wave.Channels == 2,
            Data = data,
        };
        if (loop)
        {
            stream.LoopMode = AudioStreamWav.LoopModeEnum.Forward;
            stream.LoopBegin = 0;
            stream.LoopEnd = wave.SampleFrames;
        }

        return stream;
    }

    /// <summary>
    /// Most weapons and explosions name a rules sound entity, not a WPK file: PAR <c>SND_SHT_C1</c> → wave pack
    /// <c>SHT_CH</c>, <c>SND_EXP_CH1/2/3</c> → <c>EXP_CH_G/W/U</c> (ground, water, underground). Returns its first wave pack.
    /// </summary>
    private static string? RulesSoundPack(string name) =>
        GameAssets.Rules.Find(name)?.Model is EarthTool.PAR.Models.SoundPack sound
            ? new[] { sound.NormalWavePack1, sound.NormalWavePack2, sound.NormalWavePack3, sound.NormalWavePack4, sound.LoopedWavePack1 }
                .FirstOrDefault(p => !string.IsNullOrEmpty(p))
            : null;

    private bool TryPick(string packName, int group, out SoundPackEntry entry, out AudioStreamWav stream)
    {
        entry = null!;
        stream = null!;
        var library = Library;
        if (library == null)
            return false;

        var picked = library.Pick(packName, _random, group) ?? (RulesSoundPack(packName) is { } wavePack ? library.Pick(wavePack, _random, group) : null);
        if (picked == null)
        {
            WarnOnce(packName, library.TryGetPack(packName, out _)
                ? $"Sound pack '{packName}' has no shipped wave."
                : $"Unknown sound pack '{packName}'.");
            return false;
        }

        if (picked.Gain <= 0f)
            return false;
        var wav = GetStream(picked.WavePath);
        if (wav == null)
            return false;

        entry = picked;
        stream = wav;
        return true;
    }

    private Slot AcquireSlot(string packName)
    {
        Slot? oldestSamePack = null, oldest = null;
        var samePack = 0;
        foreach (var slot in _positional)
        {
            if (!slot.Player.Playing)
                continue;
            if (oldest == null || slot.StartedMs < oldest.StartedMs)
                oldest = slot;
            if (!string.Equals(slot.Pack, packName, StringComparison.OrdinalIgnoreCase))
                continue;
            samePack++;
            if (oldestSamePack == null || slot.StartedMs < oldestSamePack.StartedMs)
                oldestSamePack = slot;
        }

        // Mass battles: restart the oldest copy of the same event instead of stacking more.
        if (samePack >= MaxInstancesPerPack && oldestSamePack != null)
            return oldestSamePack;
        return _positional.FirstOrDefault(s => !s.Player.Playing) ?? oldest ?? _positional[0];
    }

    private void StartVoice(string pack, AudioStreamWav stream, float db)
    {
        _currentVoicePack = pack;
        _voice.Stream = stream;
        _voice.VolumeDb = db;
        _voice.Play();
    }

    private void OnVoiceFinished()
    {
        _currentVoicePack = null;
        if (_voiceQueue.TryDequeue(out var next))
            StartVoice(next.Pack, next.Stream, next.Db);
    }

    private void UpdateListener()
    {
        var camera = GetViewport()?.GetCamera3D();
        var zoomDistance = ZoomReference;
        if (camera != null && ListenerFocus != null && IsInstanceValid(ListenerFocus) && ListenerFocus.IsInsideTree())
        {
            var focus = ListenerFocus.GlobalPosition;
            var toCamera = camera.GlobalPosition - focus;
            zoomDistance = toCamera.Length();
            var position = zoomDistance > ListenerHeight ? focus + toCamera / zoomDistance * ListenerHeight : camera.GlobalPosition;
            _listener.GlobalTransform = new Transform3D(camera.GlobalBasis, position);
            if (!_listener.IsCurrent())
                _listener.MakeCurrent();
        }
        else if (_listener.IsCurrent())
        {
            _listener.ClearCurrent();
        }

        _zoomScale = Mathf.Clamp(zoomDistance / ZoomReference, 1f, MaxZoomScale);
        var range = Mathf.Max(1f, FullZoomOutDistance - ZoomReference);
        _zoomDb = -ZoomOutAttenuationDb * Mathf.Clamp((zoomDistance - ZoomReference) / range, 0f, 1f);
    }

    private void ApplyAttenuation(AudioStreamPlayer3D player, float baseDb)
    {
        player.UnitSize = UnitSize * _zoomScale;
        player.MaxDistance = MaxDistance * _zoomScale;
        player.VolumeDb = baseDb + _zoomDb;
    }

    private bool IsAudible(Vector3 position)
    {
        Vector3? listener = _listener.IsCurrent() ? _listener.GlobalPosition : GetViewport()?.GetCamera3D()?.GlobalPosition;
        return listener == null || listener.Value.DistanceTo(position) <= MaxDistance * _zoomScale;
    }

    private T? TryLoad<T>(Func<T> load, string what, ref bool failed) where T : class
    {
        try
        {
            return load();
        }
        catch (Exception e)
        {
            failed = GameAssets.Files != null; // retry later if the data simply was not mounted yet
            WarnOnce(what, $"AudioService: cannot load {what}: {e.Message}");
            return null;
        }
    }

    private void WarnOnce(string key, string message)
    {
        if (_warned.Add(key))
            GD.PushWarning(message);
    }
}
