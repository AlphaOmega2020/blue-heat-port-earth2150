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
/// </summary>
public partial class EffectInstance : Node3D
{
    [Signal]
    public delegate void FinishedEventHandler();

    private readonly EffectFrame _frame = new();
    private Node3D _content = null!;
    private EffectRecord? _root;
    private GpuParticles3D? _emitter;
    private GpuParticles3D? _sparks;
    private GpuParticles3D? _embers;
    private bool _stopping;
    private float _stopTime;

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

    public EffectRecord? Root => _root;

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
        AddChild(content);
        foreach (var p in new[] { emitter, sparks, embers })
        {
            if (p != null)
                AddChild(p);
        }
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
        _content.Visible = true;
        if (_root != null)
        {
            foreach (var record in _root.All())
                record.Visual?.Reset();
        }

        foreach (var p in new[] { _emitter, _sparks, _embers })
        {
            if (p != null)
                p.SpeedScale = SpeedScale;
        }

        if (_emitter != null)
            _emitter.Emitting = true;
        if (_sparks != null && IsInsideTree())
            _sparks.Restart();
        if (_embers != null)
            _embers.Emitting = true;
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
            return;

        Elapsed += (float)delta * SpeedScale;
        if (_emitter != null)
        {
            // Emitters run until stopped, then until their last particle has died.
            if (_stopping && Elapsed - _stopTime >= _emitter.Lifetime)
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
        if (!AutoFree)
            return;

        // Let in-flight sparks die out before freeing.
        var linger = _sparks?.Lifetime ?? 0;
        if (_embers != null)
            linger = Math.Max(linger, _embers.Lifetime);
        if (linger > 0 && IsInsideTree())
            GetTree().CreateTimer(linger).Timeout += QueueFree;
        else
            QueueFree();
    }
}
