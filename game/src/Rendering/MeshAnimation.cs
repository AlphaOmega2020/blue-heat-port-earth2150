using Godot;

namespace Earth2150.Rendering;

/// <summary>
/// Plays the baked MSH frame animation of one mesh instance (child node of the mesh root built by
/// <see cref="MeshFactory"/>). Each of the four animation classes A..D (0..3) is an independent channel with its own
/// frame, like the original entity's four frame bytes. Frames advance at <see cref="MeshAnimationData.FramesPerSecond"/>
/// (20 Hz, one frame per game tick) unless a rate is given, and are interpolated between baked frames so motion stays
/// smooth at any render rate.
/// <para>
/// Class A (0) is the engine's automatic loop and starts by itself (radar dishes, banners, artefacts). Classes B..D
/// are driven by the owner's state: see <c>World/UnitAnimator</c> for what they mean on units and weapons.
/// </para>
/// <para>
/// All classes follow the world's clock, its pause and its speed (<see cref="WorldDelta"/>), as in the original: its world
/// tick (0x469610, on a thread the pause holds) raises every object's class A byte by one (0x4776D0, artefacts 0x416590),
/// and the per-tick state handlers write classes B..D.
/// </para>
/// </summary>
public partial class MeshAnimation : Node
{
    public const string NodeName = "MeshAnimation";

    /// <summary>Process priority of the nodes that read <see cref="WorldDelta"/>: after the simulation view (0) published it.</summary>
    internal const int AfterWorldPriority = 10;

    private static readonly NodePath NodeNamePath = NodeName;
    private const int Classes = 4;
    private readonly Channel[] _channels = new Channel[Classes];
    private MeshAnimationData? _data;
    private Node3D? _root;
    private Node3D?[] _parts = [];
    private Vector3 _rootBase;
    private bool _initialized;
    private World.UnitView? _owner;
    private bool _ownerResolved;

    /// <summary>
    /// Frames between poses of animations outside unit views (scenery, effects): 1 close up, 2-3 from the camera heights
    /// where unit models are staggered too (set by the simulation view each frame, see World.SimulationView.DetailStep).
    /// </summary>
    public static int UnownedDetailStep { get; set; } = 1;

    /// <summary>Presentation frame counter for the stagger (set with <see cref="UnownedDetailStep"/>).</summary>
    public static ulong Frame { get; set; }

    private static double _worldSeconds;
    private static ulong _worldFrame = ulong.MaxValue;

    /// <summary>
    /// Called by the simulation view that runs the world's clock, once per frame: the game seconds the world advanced in
    /// this frame (0 on a pause). A scene has one such view; a linked world follows its leader's clock.
    /// </summary>
    public static void PublishWorldTime(double seconds)
    {
        _worldSeconds = seconds;
        _worldFrame = Engine.GetProcessFrames();
    }

    /// <summary>
    /// The time models advance by in this frame: the world's (<see cref="PublishWorldTime"/>), or the real
    /// <paramref name="delta"/> when no world runs (the model gallery and, while the menu's battle warms up, the menu's scenery
    /// and rotors; the units there otherwise stand still, as their view is disabled).
    /// </summary>
    public static double WorldDelta(double delta) => _worldFrame == Engine.GetProcessFrames() ? _worldSeconds : delta;

    /// <summary>Apply <see cref="RootOffset"/> to the mesh root's position. Presenters that place the model themselves
    /// (e.g. units) turn this off and add <see cref="RootOffset"/> on their own.</summary>
    public bool ApplyRootMotion { get; set; } = true;

    /// <summary>Current body offset from the root record's translation track (UCS walker bob), Godot space.</summary>
    public Vector3 RootOffset { get; private set; }

    /// <summary>Raised when a non-looping playback reaches its last frame (argument: animation class).</summary>
    public event Action<int>? Finished;

    public MeshAnimationData? Data
    {
        get
        {
            EnsureInitialized();
            return _data;
        }
    }

    /// <summary>The animation component of a mesh root, or null if it has none (yet).</summary>
    public static MeshAnimation? Find(Node3D meshRoot) => meshRoot.GetNodeOrNull<MeshAnimation>(NodeNamePath);

    /// <summary>The animation component of a mesh root, attached on first use; null if the mesh has no animation.</summary>
    public static MeshAnimation? Of(Node3D meshRoot)
    {
        if (Find(meshRoot) is { } existing)
            return existing;
        if (!meshRoot.HasMeta(MeshFactory.AnimationMeta) || MeshAnimationData.Get((int)meshRoot.GetMeta(MeshFactory.AnimationMeta)) == null)
            return null;
        var animation = new MeshAnimation { Name = NodeName };
        meshRoot.AddChild(animation);
        animation.EnsureInitialized();
        return animation;
    }

    /// <summary>Attaches components to every animated mesh root in <paramref name="model"/> (chassis, weapons, sub-weapons, scenery).</summary>
    public static void AttachAll(Node model)
    {
        if (model is Node3D root)
            Of(root);
        foreach (var node in model.FindChildren("*", nameof(Node3D), recursive: true, owned: false))
        {
            if (node is Node3D candidate && candidate.HasMeta(MeshFactory.AnimationMeta))
                Of(candidate);
        }
    }

    /// <summary>Header length of a class (0 and 1 both mean a single frame).</summary>
    public int Length(int animationClass) => Data?.Lengths[animationClass & 3] ?? 0;

    /// <summary>Whether a class has any baked motion on this mesh.</summary>
    public bool HasTracks(int animationClass) => Data?.HasTracks(animationClass) == true;

    public bool IsPlaying(int animationClass) => _channels[animationClass & 3].Playing;

    /// <summary>Whether a crossfade from the pose before the last change is still running on a class.</summary>
    public bool IsBlending(int animationClass) => _channels[animationClass & 3].BlendWeight > 0;

    public float GetFrame(int animationClass) => _channels[animationClass & 3].Frame;

    /// <summary>
    /// Plays a whole class from frame 0 at the original 20 frames per second. <paramref name="after"/>: the seconds of the
    /// coming step that passed before the start (a shot in a later tick of a frame), which the first step does not count.
    /// </summary>
    public void Play(int animationClass, bool loop, float after = 0f)
    {
        PlayRange(animationClass, 0, Data?.FrameCount(animationClass) ?? 1, loop);
        _channels[animationClass & 3].After = after;
    }

    /// <summary>
    /// Plays frames [<paramref name="start"/>, <paramref name="end"/>) of a class. Looping wraps from end-1 back to
    /// start; otherwise playback holds the last frame. <paramref name="blend"/> crossfades from the current pose (seconds).
    /// </summary>
    public void PlayRange(int animationClass, float start, float end, bool loop, float framesPerSecond = MeshAnimationData.FramesPerSecond, float blend = 0f)
    {
        EnsureInitialized();
        ref var c = ref _channels[animationClass & 3];
        StartBlend(ref c, blend);
        var count = _data?.FrameCount(animationClass) ?? 1;
        c.Start = Mathf.Clamp(start, 0, count - 1);
        c.End = Mathf.Clamp(end, c.Start + 1, count);
        c.Frame = c.Start;
        c.Loop = loop;
        c.Rate = framesPerSecond;
        c.After = 0;
        c.Playing = true;
        c.Dirty = true;
    }

    /// <summary>
    /// Plays frames from <paramref name="from"/> back down to <paramref name="to"/> once and holds <paramref name="to"/>
    /// (a builder's "end" ranges run backwards, its arm retracting from 120 to 101).
    /// </summary>
    public void PlayBackwards(int animationClass, float from, float to, float framesPerSecond = MeshAnimationData.FramesPerSecond, float blend = 0f)
    {
        EnsureInitialized();
        ref var c = ref _channels[animationClass & 3];
        StartBlend(ref c, blend);
        var count = _data?.FrameCount(animationClass) ?? 1;
        c.Start = Mathf.Clamp(Mathf.Min(from, to), 0, count - 1);
        c.End = Mathf.Clamp(Mathf.Max(from, to) + 1, c.Start + 1, count);
        c.Frame = Mathf.Clamp(from, c.Start, c.End - 1);
        c.Loop = false;
        c.Rate = -framesPerSecond;
        c.After = 0;
        c.Playing = true;
        c.Dirty = true;
    }

    /// <summary>Changes the playback rate of a class (frames per second) without restarting it.</summary>
    public void SetRate(int animationClass, float framesPerSecond) => _channels[animationClass & 3].Rate = framesPerSecond;

    /// <summary>Stops a class and returns it to frame 0 (the static pose), optionally crossfading over <paramref name="blend"/> seconds.</summary>
    public void Stop(int animationClass, float blend = 0f) => SetFrame(animationClass, 0, blend);

    /// <summary>Stops a class and holds <paramref name="frame"/> (fractional frames interpolate).</summary>
    public void SetFrame(int animationClass, float frame, float blend = 0f)
    {
        EnsureInitialized();
        ref var c = ref _channels[animationClass & 3];
        StartBlend(ref c, blend);
        var count = _data?.FrameCount(animationClass) ?? 1;
        c.Frame = Mathf.Clamp(frame, 0, count - 1);
        c.Start = 0;
        c.End = count;
        c.Loop = false;
        c.After = 0;
        c.Playing = false;
        c.Dirty = true;
    }

    /// <summary><see cref="SetFrame"/> that poses the parts at once, also outside the tree (a model measured in a pose before it is shown).</summary>
    public void Pose(int animationClass, float frame)
    {
        SetFrame(animationClass, frame);
        if (_data == null)
            return;
        ref var c = ref _channels[animationClass & 3];
        Apply(animationClass & 3, ref c);
        c.Dirty = false;
    }

    public override void _Ready()
    {
        EnsureInitialized();
        _staggerSeed = GetInstanceId() % 7;
        SetProcess(!UseDriver);
        if (!UseDriver)
            ProcessPriority = AfterWorldPriority;
        // Class A is the engine's automatic loop; random phase so neighbouring dishes and banners don't move in lockstep.
        if (_data != null && _data.HasTracks(0) && !_channels[0].Playing)
        {
            PlayRange(0, 0, _data.FrameCount(0), loop: true);
            _channels[0].Frame = GD.Randf() * (_data.FrameCount(0) - 1);
        }
    }

    // ---- one driver for all animations: a script _Process per node costs more than the animation itself ----
    private static readonly List<MeshAnimation> Animations = [];
    private static MeshAnimationDriver? _driver;
    private bool _listed, _inTree;
    private ulong _staggerSeed;

    /// <summary>Off with <c>--no-animation-driver</c>: every animation processes itself, as before (A/B comparisons).</summary>
    public static bool UseDriver { get; set; } = !OS.GetCmdlineUserArgs().Contains("--no-animation-driver");

    public override void _Process(double delta) => Step(WorldDelta(delta)); // only without the driver (see _Ready)

    public override void _EnterTree()
    {
        _inTree = true;
        if (!UseDriver)
            return;
        if (!_listed)
        {
            _listed = true;
            Animations.Add(this);
        }

        if (_driver == null || !IsInstanceValid(_driver))
        {
            // Processes even while paused; each animation still asks CanProcess (pause menu, previews).
            _driver = new MeshAnimationDriver { Name = "MeshAnimationDriver", ProcessMode = ProcessModeEnum.Always };
            GetTree().Root.CallDeferred(Node.MethodName.AddChild, _driver);
        }
    }

    public override void _ExitTree() => _inTree = false;

    /// <summary>Advances every animation in the tree that can process (called once per frame by <see cref="MeshAnimationDriver"/>).</summary>
    internal static void ProcessAll(double delta)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        ProcessAllAnimations(WorldDelta(delta));
        ProcessTime += System.Diagnostics.Stopwatch.GetElapsedTime(start);
    }

    /// <summary>Time spent advancing animations through the driver and poses applied, summed (diagnostics).</summary>
    public static TimeSpan ProcessTime { get; set; }

    public static long PosesApplied { get; set; }

    private static void ProcessAllAnimations(double delta)
    {
        for (var i = 0; i < Animations.Count; i++)
        {
            var animation = Animations[i];
            if (!animation._inTree)
            {
                Animations[i] = Animations[^1];
                Animations.RemoveAt(Animations.Count - 1);
                animation._listed = false;
                i--;
                continue;
            }

            if (animation.CanProcess())
                animation.Step(delta);
        }
    }

    private void Step(double delta)
    {
        if (_data == null || _root == null)
            return;

        var dt = (float)delta;
        // Models of unit views: no poses while off screen, and at far zoom only every few frames (see UnitView.Detail).
        if (!_ownerResolved)
        {
            _ownerResolved = true;
            for (var node = GetParent(); node != null; node = node.GetParent())
            {
                if (node is World.UnitView view)
                {
                    _owner = view;
                    break;
                }
            }
        }

        // Far models (see World/FarModels) draw a merged mesh: the parts are not posed until the full model shows again.
        // Animations outside unit views (scenery, effects) are posed every few frames at far zoom, staggered.
        var deferred = _owner != null
            ? !_owner.ShowsDetail || _owner.ShowsFarModel
            : UnownedDetailStep > 1 && (Frame + _staggerSeed) % (ulong)UnownedDetailStep != 0;
        var visible = -1; // asked only when a pose has to be applied (the tree walk is the costly part for idle models)
        for (var k = 0; k < Classes; k++)
        {
            ref var c = ref _channels[k];
            if (dt > 0) // the world stands still: the frames and the crossfades too
            {
                if (c.Playing)
                    Advance(ref c, k, dt);
                if (c.BlendWeight > 0)
                {
                    c.BlendWeight = Mathf.Max(c.BlendWeight - c.BlendSpeed * dt, 0);
                    c.Dirty = true;
                }
            }

            if (!c.Dirty || deferred)
                continue; // a deferred pose stays dirty and is applied when the view shows detail again
            if (visible < 0)
                visible = _root.IsVisibleInTree() ? 1 : 0;
            if (visible == 1)
            {
                Apply(k, ref c);
                PosesApplied++;
                c.Dirty = false;
            }
        }
    }

    private void Advance(ref Channel c, int animationClass, float dt)
    {
        if (c.After > 0)
        {
            dt = Math.Max(dt - c.After, 0); // started later within this step: the time before the start does not count
            c.After = 0;
        }

        c.Frame += c.Rate * dt;
        c.Dirty = true;
        if (c.Rate < 0)
        {
            // Backwards (PlayBackwards): one pass down to Start, then hold it.
            if (c.Frame > c.Start)
                return;
            c.Frame = c.Start;
            c.Playing = false;
            Finished?.Invoke(animationClass);
            return;
        }

        if (c.Frame < c.End)
            return;
        if (c.Loop)
        {
            var span = c.End - c.Start;
            c.Frame = c.Start + (c.Frame - c.Start) % span;
            return;
        }

        c.Frame = c.End - 1;
        c.Playing = false;
        Finished?.Invoke(animationClass);
    }

    private static void StartBlend(ref Channel c, float blend)
    {
        if (blend <= 0)
        {
            c.BlendWeight = 0;
            return;
        }

        // Crossfade from the pose currently shown (frozen), whichever frame that is.
        c.BlendFrame = c.Frame;
        c.BlendStart = c.Start;
        c.BlendEnd = c.End;
        c.BlendLoop = c.Loop;
        c.BlendWeight = 1;
        c.BlendSpeed = 1 / blend;
    }

    private void Apply(int animationClass, ref Channel c)
    {
        var data = _data!;
        for (var i = 0; i < _parts.Length; i++)
        {
            var node = _parts[i];
            var track = data.Parts[i];
            if (node == null || track.Class != animationClass)
                continue;

            if (!track.Smooth)
            {
                var frame = c.BlendWeight >= 0.5f ? c.BlendFrame : c.Frame;
                node.Transform = track.Frames[Math.Clamp((int)frame, 0, track.Frames.Length - 1)];
                continue;
            }

            Indices(c.Frame, c.Start, c.End, c.Loop, track.Frames.Length, out var a, out var b, out var t);
            track.Sample(a, b, t, out var origin, out var rotation, out var scale);
            if (c.BlendWeight > 0)
            {
                Indices(c.BlendFrame, c.BlendStart, c.BlendEnd, c.BlendLoop, track.Frames.Length, out a, out b, out t);
                track.Sample(a, b, t, out var fromOrigin, out var fromRotation, out var fromScale);
                var w = Smooth(c.BlendWeight);
                origin = origin.Lerp(fromOrigin, w);
                rotation = rotation.Slerp(fromRotation, w);
                scale = scale.Lerp(fromScale, w);
            }

            node.Transform = new Transform3D(new Basis(rotation) * Basis.FromScale(scale), origin);
        }

        if (data.RootOffsets is { } offsets && data.RootClass == animationClass)
        {
            Indices(c.Frame, c.Start, c.End, c.Loop, offsets.Length, out var a, out var b, out var t);
            var offset = offsets[a].Lerp(offsets[b], t);
            if (c.BlendWeight > 0)
            {
                Indices(c.BlendFrame, c.BlendStart, c.BlendEnd, c.BlendLoop, offsets.Length, out a, out b, out t);
                offset = offset.Lerp(offsets[a].Lerp(offsets[b], t), Smooth(c.BlendWeight));
            }

            RootOffset = offset;
            if (ApplyRootMotion)
                _root!.Position = _rootBase + offset;
        }
    }

    private static float Smooth(float w) => w * w * (3 - 2 * w);

    /// <summary>Neighbouring baked frames around a fractional frame; loops wrap end-1 → start, one-shots hold.</summary>
    private static void Indices(float frame, float start, float end, bool loop, int count, out int a, out int b, out float t)
    {
        var floor = Mathf.Floor(frame);
        t = frame - floor;
        a = Math.Clamp((int)floor, 0, count - 1);
        b = a + 1;
        if (b >= (int)Mathf.Ceil(end))
            b = loop ? (int)start : a;
        b = Math.Clamp(b, 0, count - 1);
    }

    private void EnsureInitialized()
    {
        if (_initialized)
            return;
        _initialized = true;
        _root = GetParent() as Node3D;
        if (_root == null || !_root.HasMeta(MeshFactory.AnimationMeta))
            return;
        _data = MeshAnimationData.Get((int)_root.GetMeta(MeshFactory.AnimationMeta));
        if (_data == null)
            return;

        _rootBase = _root.Position;
        _parts = new Node3D?[_data.Parts.Count];
        CollectParts(_root);
        for (var k = 0; k < Classes; k++)
            _channels[k] = new Channel { Start = 0, End = _data.FrameCount(k) };
    }

    /// <summary>Maps part indices to nodes, without descending into other animated meshes (attached weapons).</summary>
    private void CollectParts(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is not Node3D part || part.HasMeta(MeshFactory.AnimationMeta))
                continue;
            if (part.HasMeta(MeshFactory.AnimationPartMeta) && (int)part.GetMeta(MeshFactory.AnimationPartMeta) is var index && index < _parts.Length)
                _parts[index] = part;
            CollectParts(part);
        }
    }

    private struct Channel
    {
        public float Frame, Start, End, Rate, After;
        public bool Playing, Loop, Dirty;
        public float BlendFrame, BlendStart, BlendEnd, BlendWeight, BlendSpeed;
        public bool BlendLoop;
    }
}
