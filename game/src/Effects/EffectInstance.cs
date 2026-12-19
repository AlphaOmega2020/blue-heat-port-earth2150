using EarthTool.MSH.Assets;
using Godot;

namespace Earth2150.Effects;

/// <summary>
/// A playing dynamic-MSH effect. Created by <see cref="EffectFactory"/>; animates itself in <c>_Process</c>.
/// <para>
/// Timing follows the original: <see cref="Duration"/> is the owning entity's lifetime D (lifetime-mode records spread
/// their frames, size, alpha and child motion over it); records with a frame period cycle independently every
/// period ticks (20 ticks per second at normal game speed, scaled by <see cref="SpeedScale"/>).
/// </para>
/// Beams (Laser, LaserWall, ElectricalCannon, Lightning) run from this node's origin to <see cref="Target"/>.
/// <para>
/// A pooled instance (<see cref="EffectPool"/>) is not freed when it finishes: once its sparks have died out it goes back
/// to its pool through <see cref="Recycle"/>, which parks it hidden with processing off until it is rented again.
/// </para>
/// </summary>
public partial class EffectInstance : Node3D, IPooledNode
{
    [Signal]
    public delegate void FinishedEventHandler();

    private readonly EffectFrame _frame = new();
    private Node3D _content = null!;
    private EffectRecord? _root;
    private EffectRecord[] _records = [];
    private GpuParticles3D? _emitter;
    private GpuParticles3D? _sparks;
    private GpuParticles3D? _embers;
    private bool _stopping;
    private float _stopTime;
    // Finished, sparks still dying out (seconds left); a pooled instance goes back to its pool when it runs out.
    private float _linger;

    /// <summary>Mesh name the effect was built from, e.g. "PYEXP_B1".</summary>
    public string EffectName { get; private set; } = "";

    public DynamicMeshAsset Asset { get; private set; } = null!;

    /// <summary>Effect type of the root record (Group for multi-part effects).</summary>
    public DynamicEffectType? RootType => Asset.RootDynamicObject.Extension.KnownEffectType;

    /// <summary>Lifetime D of the owning entity in seconds (at <see cref="SpeedScale"/> 1).</summary>
    public float Duration { get; set; } = 1f;

    /// <summary>Restart automatically after <see cref="Duration"/> + <see cref="LoopDelay"/>.</summary>
    public bool Loop { get; set; }

    public float LoopDelay { get; set; } = 0.3f;

    /// <summary>Free the node once finished (and once its spark particles have died out).</summary>
    public bool AutoFree { get; set; }

    /// <summary>Start playing when entering the tree.</summary>
    public bool AutoPlay { get; set; } = true;

    /// <summary>Game-speed multiplier (the original's tick rate varies from 5 to 50 per second).</summary>
    public float SpeedScale { get; set; } = 1f;

    /// <summary>Beam endpoint in this node's local space (Godot axes).</summary>
    public Vector3 Target { get; set; } = new(6, 0, 0);

    /// <summary>Cross-fade sprite-sheet frames instead of stepping them.</summary>
    public bool SmoothFrames { get; set; } = true;

    /// <summary>Stand-in for the sampled terrain light that tints smoke (0..1).</summary>
    public float AmbientLight { get; set; } = 0.85f;

    /// <summary>Multiplier for the dynamic lights' energy.</summary>
    public float LightEnergy { get; set; } = 1f;

    public bool IsPlaying { get; private set; }

    /// <summary>Seconds since <see cref="Play"/> (scaled by <see cref="SpeedScale"/>).</summary>
    public float Elapsed { get; private set; }

    /// <summary>True when the effect is a continuous GPU particle emitter (smoke trail, keelwater).</summary>
    public bool IsEmitter => _emitter != null;

    /// <summary>
    /// Whether a playing emitter spawns particles now (its particles in flight live on either way); off for a smoke trail
    /// while its rocket is hidden. No effect on other effects, or once <see cref="Stop"/> was called.
    /// </summary>
    public bool Emitting
    {
        get => _emitter?.Emitting == true;
        set
        {
            if (_emitter != null && IsPlaying && !_stopping && _emitter.Emitting != value)
                _emitter.Emitting = value;
        }
    }

    /// <summary>
    /// Removes the particles an emitter has in flight, keeping whether it emits (a trail's puffs laid so far; <see cref="Emitting"/>
    /// goes on as it was). No effect on other effects, or outside the tree.
    /// </summary>
    public void ClearParticles()
    {
        if (_emitter == null || !IsInsideTree())
            return;
        var emitting = _emitter.Emitting;
        _emitter.Restart(); // clears the particles, and starts emitting
        _emitter.Emitting = emitting;
    }

    /// <summary>
    /// An emitter stops by itself after this many seconds (scaled by <see cref="SpeedScale"/>), its particles in flight
    /// living on; 0 keeps it emitting until <see cref="Stop"/> (a trail). Set after <see cref="Rearm"/>.
    /// </summary>
    public float EmitTime { get; set; }

    public EffectRecord? Root => _root;

    /// <summary>The owner lifetime this instance was built with (seconds), which a pooled rent restores.</summary>
    public float BaseDuration { get; private set; } = 1f;

    /// <summary>Counts the instance's returns to its pool: a holder whose number differs no longer owns it.</summary>
    public int Lease { get; private set; }

    /// <summary>Rented from its pool (always true for an instance without a pool).</summary>
    public bool InUse { get; private set; } = true;

    /// <summary>Gives a finished pooled instance back to its pool instead of freeing it (<see cref="EffectPool"/>).</summary>
    internal Action<EffectInstance>? Recycle { get; set; }

    /// <summary>The pool key the instance was built for (<see cref="EffectPool"/>).</summary>
    internal EffectPoolKey PoolKey { get; set; }

    /// <summary>Sets <see cref="Target"/> from a global position.</summary>
    public void SetTargetGlobal(Vector3 globalPosition) => Target = IsInsideTree() ? ToLocal(globalPosition) : globalPosition - Position;

    internal void Initialize(string name, DynamicMeshAsset asset, Node3D content, EffectRecord? root, GpuParticles3D? emitter,
        GpuParticles3D? sparks, GpuParticles3D? embers)
    {
        EffectName = name;
        Asset = asset;
        _content = content;
        _root = root;
        _emitter = emitter;
        _sparks = sparks;
        _embers = embers;
        _records = root?.All().ToArray() ?? [];
        BaseDuration = Duration;
        AddChild(content);
        if (emitter != null)
            AddChild(emitter);
        if (sparks != null)
            AddChild(sparks);
        if (embers != null)
            AddChild(embers);
    }

    /// <summary>
    /// Before a pooled instance plays again: restores what a run or its spawn may have changed, the build's lifetime unless
    /// <paramref name="duration"/> gives one.
    /// </summary>
    internal void Rearm(float? duration, float speedScale, Vector3 target, bool loop)
    {
        Transform = Transform3D.Identity;
        Duration = duration ?? BaseDuration;
        SpeedScale = speedScale;
        Target = target;
        Loop = loop;
        LoopDelay = 0.3f;
        AmbientLight = 0.85f;
        LightEnergy = 1f;
        EmitTime = 0f;
        InUse = true;
        Visible = true;
        ProcessMode = ProcessModeEnum.Inherit;
    }

    /// <summary>
    /// Follows a changing game speed while playing (0 freezes an emitter's particles with the game): sets
    /// <see cref="SpeedScale"/> and the emitter's, only when the value changed.
    /// </summary>
    public void SetSpeed(float scale)
    {
        if (SpeedScale == scale)
            return;
        SpeedScale = scale;
        if (_emitter != null)
            _emitter.SpeedScale = scale;
    }

    /// <summary>
    /// Grows an emitter's visibility box by <paramref name="cells"/> on every side: an emitter that moves leaves its particles
    /// where they were spawned (<c>LocalCoords</c> off), up to its speed times their lifetime behind it, and the box follows
    /// the node only. Call once, when building.
    /// </summary>
    internal void ExtendVisibility(float cells)
    {
        if (_emitter != null && cells > 0f)
            _emitter.VisibilityAabb = _emitter.VisibilityAabb.Grow(cells);
    }

    /// <summary>Takes a pooled instance out of play: hidden, not processed, and no longer owned by its holder.</summary>
    internal void Park()
    {
        IsPlaying = false;
        _stopping = false;
        _linger = 0f;
        _content.Visible = false;
        if (_emitter != null)
            _emitter.Emitting = false;
        if (_embers != null)
            _embers.Emitting = false;
        InUse = false;
        Lease++;
        Visible = false;
        ProcessMode = ProcessModeEnum.Disabled;
    }

    public override void _Ready()
    {
        if (AutoPlay)
            Play();
        else
            _content.Visible = false;
    }

    /// <summary>(Re)starts the effect from the beginning.</summary>
    public void Play()
    {
        Elapsed = 0f;
        IsPlaying = true;
        _stopping = false;
        _linger = 0f;
        _content.Visible = true;
        foreach (var record in _records)
        {
            record.Visual?.Reset();
            record.Light?.Reset();
        }

        if (_emitter != null)
        {
            _emitter.SpeedScale = SpeedScale;
            // A pooled emitter comes back only once its last particle has died, and is moved before it plays again: restarting
            // keeps it from emitting along the way from where it last stood.
            if (Recycle != null && IsInsideTree())
                _emitter.Restart();
            else
                _emitter.Emitting = true;
        }

        if (_sparks != null)
        {
            _sparks.SpeedScale = SpeedScale;
            if (IsInsideTree())
                _sparks.Restart();
        }

        if (_embers != null)
        {
            _embers.SpeedScale = SpeedScale;
            // A pooled instance restarts them: that clears embers left from a run taken back while they still flew. Others
            // (loops, as in the gallery) keep theirs flying across a restart.
            if (Recycle != null && IsInsideTree())
                _embers.Restart();
            else
                _embers.Emitting = true;
        }

        UpdateRecords();
    }

    /// <summary>
    /// Stops the effect. Emitters stop spawning and finish once their last particle died; other effects disappear
    /// immediately unless <paramref name="immediate"/> is false (then they play out their lifetime).
    /// </summary>
    public void Stop(bool immediate = true)
    {
        if (!IsPlaying)
            return;
        Loop = false;
        if (_emitter != null)
        {
            _emitter.Emitting = false;
            if (_embers != null)
                _embers.Emitting = false;
            _stopping = true;
            _stopTime = Elapsed;
            return;
        }

        if (immediate)
            Finish();
    }

    public override void _Process(double delta)
    {
        if (!IsPlaying)
        {
            if (_linger > 0f)
            {
                _linger -= (float)delta;
                if (_linger <= 0f)
                    Recycle?.Invoke(this);
            }

            return;
        }

        Elapsed += (float)delta * SpeedScale;
        if (_emitter != null)
        {
            // Emitters run until stopped (or for their EmitTime), then until their last particle has died.
            if (!_stopping && EmitTime > 0f && Elapsed >= EmitTime)
                Stop();
            else if (_stopping && Elapsed - _stopTime >= _emitter.Lifetime)
                Finish();
            return;
        }

        if (Elapsed >= Duration)
        {
            if (Loop)
            {
                if (Elapsed >= Duration + LoopDelay)
                    Play();
                else
                    _content.Visible = false;
                return;
            }

            Finish();
            return;
        }

        UpdateRecords();
    }

    private void UpdateRecords()
    {
        // Beams resolve their endpoint through global transforms, so records only update inside the tree.
        if (_root == null || !IsInsideTree())
            return;

        _frame.Instance = this;
        _frame.Clock = new EffectClock(Elapsed * EffectTiming.TicksPerSecond, Duration * EffectTiming.TicksPerSecond);
        _frame.SmoothFrames = SmoothFrames;
        _frame.Target = Target;
        _frame.AmbientLight = AmbientLight;
        _frame.LightEnergy = LightEnergy;
        _frame.TimeSeconds = Elapsed;
        _frame.Camera = IsInsideTree() ? GetViewport().GetCamera3D() : null;
        _root.Update(_frame);
    }

    private void Finish()
    {
        IsPlaying = false;
        _content.Visible = false;
        if (_embers != null)
            _embers.Emitting = false;
        EmitSignal(SignalName.Finished);
        if (Recycle == null && !AutoFree)
            return;

        // Let in-flight sparks die out before freeing (or before going back to the pool, counted in _Process).
        var linger = _sparks?.Lifetime ?? 0;
        if (_embers != null)
            linger = Math.Max(linger, _embers.Lifetime);
        if (Recycle != null)
        {
            if (linger > 0 && IsInsideTree())
                _linger = (float)linger;
            else
                Recycle(this);
            return;
        }

        if (linger > 0 && IsInsideTree())
            GetTree().CreateTimer(linger).Timeout += QueueFree;
        else
            QueueFree();
    }
}
