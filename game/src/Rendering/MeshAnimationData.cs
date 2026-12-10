using Earth2150.Core;
using EarthTool.MSH.Assets;
using Godot;

namespace Earth2150.Rendering;

/// <summary>
/// Baked MSH frame animation of one mesh template, shared by all its instances (see <see cref="MeshAnimation"/>).
/// <para>
/// Static meshes carry four animation classes A..D (types 0..3) whose lengths are in the base header; every nested
/// part belongs to one class and may carry per-frame scale, translation and matrix tracks. The original renderer
/// indexes all three tracks with the part's class frame (no interpolation, one frame per 20 Hz game tick) and composes
/// <c>scale, matrix, translation</c> exactly like the static frame-0 pose built by <see cref="MeshFactory"/>.
/// Here every frame is pre-composed into a Godot-space local transform (and decomposed for smooth interpolation).
/// </para>
/// <para>
/// The root record's own translation track is not applied by the original renderer, but UCS walkers store their body
/// height there (it keeps the planted foot on the ground); it is kept as <see cref="RootOffsets"/> so presenters can
/// use it as an authored walking bob.
/// </para>
/// </summary>
public sealed class MeshAnimationData
{
    /// <summary>Original playback rate: one frame per simulation tick at normal game speed.</summary>
    public const float FramesPerSecond = 20f;

    private static readonly List<MeshAnimationData> Registry = [];

    /// <summary>Header lengths of classes A..D (raw bytes; 0 and 1 both mean a single frame).</summary>
    public int[] Lengths { get; } = new int[4];

    /// <summary>Animated parts in build order; <see cref="MeshFactory.AnimationPartMeta"/> on a part node indexes this.</summary>
    public IReadOnlyList<PartTrack> Parts => _parts;

    /// <summary>Body offset per frame of the root's class (Godot space, relative to frame 0), or null.</summary>
    public Vector3[]? RootOffsets { get; private set; }

    public int RootClass { get; private set; }

    /// <summary>Whether any part (or the root offset) of a class actually moves.</summary>
    public bool HasTracks(int animationClass)
    {
        if (animationClass is < 0 or >= 4)
            return false;
        for (var i = 0; i < _parts.Count; i++)
        {
            if (_parts[i].Class == animationClass)
                return true;
        }

        return RootOffsets != null && RootClass == animationClass;
    }

    private readonly List<PartTrack> _parts = [];

    public static MeshAnimationData? Get(int id) => id >= 0 && id < Registry.Count ? Registry[id] : null;

    internal static MeshAnimationData Create(StaticMeshAsset asset)
    {
        var lengths = asset.CommonBaseHeader.AnimationLengths;
        var data = new MeshAnimationData();
        data.Lengths[0] = lengths.A;
        data.Lengths[1] = lengths.B;
        data.Lengths[2] = lengths.C;
        data.Lengths[3] = lengths.D;

        var root = asset.RootSourceObject.StaticRenderObjects.FirstOrDefault();
        if (root != null && !root.KnownFlags.HasFlag(StaticRenderObjectFlags.BeginsNestedSourceObject) && root.AnimationClassValue < 4)
        {
            var track = root.AnimationTracks.TranslationFrames;
            var count = data.FrameCount((int)root.AnimationClassValue);
            if (track.Count > 1 && count > 1)
            {
                var offsets = new Vector3[count];
                var origin = GameSpace.FromMsh(track[0]);
                var moves = false;
                for (var f = 0; f < count; f++)
                {
                    offsets[f] = GameSpace.FromMsh(track[Math.Min(f, track.Count - 1)]) - origin;
                    moves |= offsets[f].LengthSquared() > 1e-8f;
                }

                if (moves)
                {
                    data.RootOffsets = offsets;
                    data.RootClass = (int)root.AnimationClassValue;
                }
            }
        }

        return data;
    }

    /// <summary>Frames of a class as the renderer indexes them (lengths 0 and 1 expose frame 0 only).</summary>
    public int FrameCount(int animationClass) => Math.Max(Lengths[animationClass & 3], 1);

    /// <summary>Records a part's tracks if they animate; returns its part index or -1.</summary>
    internal int AddPart(StaticRenderObject head)
    {
        var tracks = head.AnimationTracks;
        if (head.AnimationClassValue > 3 || (tracks.ScaleFrames.Count < 2 && tracks.TranslationFrames.Count < 2 && tracks.Matrices.Count < 2))
            return -1;

        var animationClass = (int)head.AnimationClassValue;
        var count = FrameCount(animationClass);
        if (count < 2)
            return -1;

        var frames = new Transform3D[count];
        for (var f = 0; f < count; f++)
            frames[f] = Pose(head, f);
        if (frames.All(t => t.IsEqualApprox(frames[0])))
            return -1;

        _parts.Add(new PartTrack(animationClass, frames));
        return _parts.Count - 1;
    }

    internal int Register()
    {
        Registry.Add(this);
        return Registry.Count - 1;
    }

    /// <summary>
    /// Local transform of a nested part at <paramref name="frame"/>: scale, then matrix, then translation (or pivot).
    /// Tracks are indexed directly like the original renderer, clamped to their own serialized count. Scale and matrix
    /// frames are raw model space; translations and pivots come Y-negated from EarthTool (see <see cref="GameSpace"/>).
    /// </summary>
    public static Transform3D Pose(StaticRenderObject head, int frame)
    {
        var tracks = head.AnimationTracks;
        var transform = Transform3D.Identity;
        if (tracks.ScaleFrames.Count > 0)
            transform = transform.Scaled(Abs(GameSpace.ToGodot(tracks.ScaleFrames[Math.Min(frame, tracks.ScaleFrames.Count - 1)])));
        if (tracks.Matrices.Count > 0)
            transform = GameSpace.ToGodot(tracks.Matrices[Math.Min(frame, tracks.Matrices.Count - 1)]) * transform;

        var position = tracks.TranslationFrames.Count > 0 ? tracks.TranslationFrames[Math.Min(frame, tracks.TranslationFrames.Count - 1)] : head.Pivot;
        transform.Origin += GameSpace.FromMsh(position);
        return transform;
    }

    private static Vector3 Abs(Vector3 v) => new(Mathf.Abs(v.X), Mathf.Abs(v.Y), Mathf.Abs(v.Z));

    /// <summary>All frames of one animated part, pre-composed and (when possible) decomposed for interpolation.</summary>
    public sealed class PartTrack
    {
        public PartTrack(int animationClass, Transform3D[] frames)
        {
            Class = animationClass;
            Frames = frames;
            Origins = new Vector3[frames.Length];
            Rotations = new Quaternion[frames.Length];
            Scales = new Vector3[frames.Length];
            Smooth = true;
            for (var f = 0; f < frames.Length; f++)
            {
                var basis = frames[f].Basis;
                Origins[f] = frames[f].Origin;
                var scale = new Vector3(basis.Column0.Length(), basis.Column1.Length(), basis.Column2.Length());
                Scales[f] = scale;
                if (scale.X < 1e-6f || scale.Y < 1e-6f || scale.Z < 1e-6f)
                {
                    Smooth = false;
                    continue;
                }

                var rotation = new Basis(basis.Column0 / scale.X, basis.Column1 / scale.Y, basis.Column2 / scale.Z);
                // Interpolate only proper rotations times axis scale (no reflection or shear).
                if (rotation.Determinant() < 0.99f || rotation.Determinant() > 1.01f ||
                    Mathf.Abs(rotation.Column0.Dot(rotation.Column1)) > 1e-3f || Mathf.Abs(rotation.Column0.Dot(rotation.Column2)) > 1e-3f ||
                    Mathf.Abs(rotation.Column1.Dot(rotation.Column2)) > 1e-3f)
                {
                    Smooth = false;
                    continue;
                }

                Rotations[f] = rotation.Orthonormalized().GetRotationQuaternion();
            }
        }

        public int Class { get; }

        /// <summary>Exact local transform per frame (frame 0 equals the static pose).</summary>
        public Transform3D[] Frames { get; }

        public Vector3[] Origins { get; }
        public Quaternion[] Rotations { get; }
        public Vector3[] Scales { get; }

        /// <summary>False if some frame is not rotation × axis scale; such parts step frame by frame.</summary>
        public bool Smooth { get; }

        /// <summary>Pose between frames <paramref name="a"/> and <paramref name="b"/> (weight <paramref name="t"/> towards b).</summary>
        public void Sample(int a, int b, float t, out Vector3 origin, out Quaternion rotation, out Vector3 scale)
        {
            origin = Origins[a].Lerp(Origins[b], t);
            rotation = Rotations[a].Slerp(Rotations[b], t);
            scale = Scales[a].Lerp(Scales[b], t);
        }
    }
}
