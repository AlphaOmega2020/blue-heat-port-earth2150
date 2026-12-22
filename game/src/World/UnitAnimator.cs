using Earth2150.Rendering;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Drives the baked MSH animation classes of a unit model from simulation state.
/// <para>
/// What the classes mean was worked out from the official meshes (probe <c>mshanimscan</c>/<c>mshanimfeet</c>) and the
/// runtime notes in third_party/EarthTool/docs/MSH_FORMAT.md:
/// <list type="bullet">
/// <item>A (0): the engine's automatic loop: radar dishes, banners, artefacts, ship radars. Started by <see cref="MeshAnimation"/> itself.</item>
/// <item>B (1): movement/operation. Every UCS walker carries the same 229-frame walk sheet (see <see cref="Walk"/>);
/// aircraft declare 32/33 frames without track data (their rotor spins procedurally); factories open their doors with it.</item>
/// <item>C (2): action. Weapons recoil on it (6..16 frames: the barrel slides back on frame 1 and returns by the last
/// frame); builders, harvesters and minelayers work with it; construction sites (EDBB*) use it as build progress.</item>
/// <item>D (3): transporter loading and the construction-site crane loop.</item>
/// </list>
/// Tracked, wheeled and hover chassis carry no tracks at all, so only walkers animate while moving; any other chassis
/// that does have class B tracks loops them while it moves.
/// </para>
/// </summary>
public sealed class UnitAnimator
{
    public const int ClassA = 0, ClassB = 1, ClassC = 2, ClassD = 3;

    /// <summary>
    /// Frame ranges of the UCS walker sheet (identical in UCSU4L*, UCSUBL*, UCSUHL*, UCSUML*, UCSUSL*): a grounded foot
    /// slides backwards at a constant speed in both cycles, so playback is matched to ground speed (no foot sliding).
    /// </summary>
    private static class Walk
    {
        public const int SheetLength = 229;
        // 0..7 first step from rest; 7..55 walk cycle (repeated 55..103); 103..107 back to rest.
        public const int CycleStart = 7, CycleEnd = 55;
        public const float CycleStride = 1.0f / 48f; // cells per frame (one cell per 48-frame cycle)
        // 107..132 stepping on the spot (two 12-frame step pairs between rest poses at 108, 120, 132).
        public const int TurnStart = 108, TurnEnd = 132;
        // 132 rest, then a long-stride cycle 133..181 (repeated to 228) covering ~1.41 cells per 48 frames.
        public const int LongStart = 133, LongEnd = 181;
        public const float LongStride = 1.41f / 48f;
    }

    private enum Gait { Rest, Walk, Long, Turn, Moving }

    private readonly Unit _unit;
    private readonly Node3D _model;
    private readonly MeshAnimation?[] _weapons;
    private readonly bool[] _weaponResolved;
    private MeshAnimation? _chassis;
    private bool _resolved, _walkSheet;
    private Gait _gait = Gait.Rest;
    private Gait _pending = Gait.Rest;
    private float _pendingTime;

    public UnitAnimator(Unit unit, Node3D model)
    {
        _unit = unit;
        _model = model;
        _weapons = new MeshAnimation?[unit.Weapons.Count];
        _weaponResolved = new bool[unit.Weapons.Count];
    }

    /// <summary>Body offset from the chassis' walk animation (UCS walker bob), model space.</summary>
    public Vector3 BodyOffset => _chassis?.RootOffset ?? Vector3.Zero;

    /// <summary>Per-frame update from the presented ground speed (cells/s) and yaw rate (rad/s), in game seconds.</summary>
    public void Update(float dt, float speed, float yawRate)
    {
        Resolve();
        if (_chassis == null || !_chassis.HasTracks(ClassB))
            return;

        var moving = speed > 0.05f;
        var want = _walkSheet
            ? moving ? ChooseStride(speed) : Mathf.Abs(yawRate) > 0.6f ? Gait.Turn : Gait.Rest
            : moving ? Gait.Moving : Gait.Rest;

        // Debounce: brief stops (turning before the next waypoint) should not snap the legs back to rest.
        if (want != _gait)
        {
            _pendingTime = want == _pending ? _pendingTime + dt : 0f;
            _pending = want;
            var hold = _gait is Gait.Walk or Gait.Long && want is Gait.Rest or Gait.Turn ? 0.25f : 0.06f;
            if (_pendingTime >= hold)
                Switch(want, speed);
        }
        else
        {
            _pending = _gait;
            _pendingTime = 0;
        }

        // Ground-speed matched cadence while walking.
        if (_gait == Gait.Walk)
            _chassis.SetRate(ClassB, Mathf.Max(speed, 0.2f) / Walk.CycleStride);
        else if (_gait == Gait.Long)
            _chassis.SetRate(ClassB, Mathf.Max(speed, 0.2f) / Walk.LongStride);
    }

    /// <summary>
    /// A builder's or harvester's work animation (class C) as the rules define it per chassis (<c>Builder.AnimBuildObject*</c>
    /// for construction sites, walls and bridges is <see cref="ShowBuildArm"/>'s; <c>AnimDigNormal*</c> for levelling and trenches; <c>AnimDigLow*</c> for
    /// tunnels; <c>Harvester.AnimHarvest*</c> for digging ore): the start range once, then the work range (looped, or held
    /// when it is a single frame), and the end range, forwards or backwards as the rules give it (a builder's 40 → 0,
    /// a harvester's 101 → 170), when the unit stops. Brief pauses between cells don't end it (one as the start range ends
    /// holds its last frame). A reversed work range (From > To; none in the original's rules) holds its first frame, as a
    /// single-frame one does; work that resumes during the end range starts again (start range) once the end range has
    /// played out. <paramref name="dt"/> is in game seconds: nothing changes while the world stands still.
    /// </summary>
    public void UpdateWork(float dt, UnitOrder work)
    {
        Resolve();
        if (dt <= 0f || _chassis == null || !_chassis.HasTracks(ClassC))
            return;
        var want = WantedClip(work);
        // -1: at work. The frame in which the work stopped is not counted (it may have stopped in its last tick).
        _workIdle = want != null ? -1f : _workIdle < 0f ? 0f : _workIdle + dt;

        switch (_workPhase)
        {
            case WorkPhase.Idle when want is { } clip:
                PlayClip(clip.Start);
                _workClip = clip;
                _workPhase = WorkPhase.Starting;
                break;
            case WorkPhase.Starting when want == _workClip && !_chassis.IsPlaying(ClassC):
                PlayWork();
                _workPhase = WorkPhase.Working;
                break;
            case WorkPhase.Starting or WorkPhase.Working when (want == null && _workIdle > 0.6f) || (want is { } other && other != _workClip):
                PlayClip(_workClip.End);
                _workPhase = WorkPhase.Ending;
                break;
            case WorkPhase.Ending when !_chassis.IsPlaying(ClassC):
                _workPhase = WorkPhase.Idle;
                break;
        }
    }

    /// <summary>
    /// A builder's crane at a building, wall or bridge, on the frame the simulation's phase gives (SimWorld.BuildArm), so it
    /// also stands right after the unit was not presented and stays put on a pause: the start range on its way up, the work
    /// range while it is up, the end range on its way down. True while the crane has class C; the frame it is down again class C
    /// is left at the end range's last frame. <paramref name="alpha"/>: how far the frame is into the current tick.
    /// </summary>
    public bool ShowBuildArm(Unit unit, float alpha)
    {
        var phase = unit.BuildArm;
        if (phase == BuildArmPhase.Down && _shownArm == BuildArmPhase.Down)
            return false;
        Resolve();
        if (_chassis == null || !_chassis.HasTracks(ClassC) || WorkClips(UnitOrder.Build) is not { } clip)
            return false;
        switch (phase)
        {
            case BuildArmPhase.Raising:
                HoldArm(clip.Start, unit.Stats.BuildArmRaiseTicks, unit.BuildArmTicks, alpha);
                break;
            case BuildArmPhase.Lowering:
                HoldArm(clip.End, unit.Stats.BuildArmLowerTicks, unit.BuildArmTicks, alpha);
                break;
            case BuildArmPhase.Up when _shownArm != BuildArmPhase.Up:
                _workClip = clip;
                PlayWork();
                break;
            case BuildArmPhase.Down:
                _chassis.SetFrame(ClassC, clip.End.To);
                break;
        }

        _shownArm = phase;
        _workPhase = WorkPhase.Idle; // a dig animation still ending gives way
        return phase != BuildArmPhase.Down;
    }

    /// <summary>Class C on the frame of a crane with <paramref name="left"/> of its <paramref name="ticks"/> to go.</summary>
    private void HoldArm(FrameRange range, int ticks, int left, float alpha)
    {
        var done = ticks > 0 ? Mathf.Clamp((ticks - left - 1 + alpha) / ticks, 0f, 1f) : 1f;
        var frame = Mathf.Lerp(range.From, range.To, done);
        if (_chassis!.IsPlaying(ClassC) || _chassis.GetFrame(ClassC) != frame) // non-null: ShowBuildArm returns early without one
            _chassis.SetFrame(ClassC, frame);
    }

    /// <summary>
    /// Jumps the work animation to the unit's current state after its work state machine was not updated while the unit was
    /// not presented (UpdateWork runs in Present; hidden in the fog, or its world not shown): looping its work range if it
    /// still works (<paramref name="work"/> as in <see cref="UpdateWork"/>), at rest (class C on the frame the end range
    /// leaves it at) otherwise. The legs are settled by <see cref="SettleGait"/>.
    /// </summary>
    public void SettleWork(UnitOrder work)
    {
        Resolve();
        if (_chassis == null || !_chassis.HasTracks(ClassC))
            return;
        var want = WantedClip(work);
        _workIdle = want != null ? -1f : 0f;
        if (want != null)
        {
            if (_workPhase == WorkPhase.Working && want == _workClip)
                return;
            _workClip = want;
            PlayWork();
            _workPhase = WorkPhase.Working;
        }
        else if (_workPhase != WorkPhase.Idle)
        {
            _chassis.SetFrame(ClassC, _workClip.End.To);
            _workPhase = WorkPhase.Idle;
        }
    }

    /// <summary>
    /// Puts the legs (class B) to rest, without a crossfade, after the gait was not updated while the unit was not presented
    /// (Update runs in Present) and it stands now, also waiting for a cell or disabled. One in a step (<paramref name="moving"/>:
    /// driving, or turning on the spot for one) keeps its walk, which Update corrects as it goes on.
    /// The gait is Rest from the start of the crossfade into rest, so one still blending (frozen while hidden) is stopped too;
    /// only <see cref="Switch"/> starts a crossfade on class B, so a unit that never left rest (a building) is left alone.
    /// </summary>
    public void SettleGait(bool moving)
    {
        Resolve();
        if (moving || _chassis == null || !_chassis.HasTracks(ClassB) || (_gait == Gait.Rest && !_chassis.IsBlending(ClassB)))
            return;
        _chassis.Stop(ClassB);
        _gait = _pending = Gait.Rest;
        _pendingTime = 0;
    }

    private enum WorkPhase { Idle, Starting, Working, Ending }

    private readonly record struct FrameRange(int From, int To);

    private sealed record WorkClip(FrameRange Start, FrameRange Work, FrameRange End);

    private WorkPhase _workPhase;
    private BuildArmPhase _shownArm;
    private WorkClip _workClip = null!;
    private float _workIdle;
    private Dictionary<UnitOrder, WorkClip?>? _workClips;

    // PlayClip and PlayWork: _chassis is non-null, their callers (UpdateWork, SettleWork) return early without one.
    private void PlayClip(FrameRange range)
    {
        if (range.From <= range.To)
            _chassis!.PlayRange(ClassC, range.From, EndExclusive(range.To), loop: false);
        else
            _chassis!.PlayBackwards(ClassC, range.From, range.To);
    }

    /// <summary>Plays the current clip's work range: looped, or held when it is a single frame.</summary>
    private void PlayWork()
    {
        if (_workClip.Work.From == _workClip.Work.To)
            _chassis!.SetFrame(ClassC, _workClip.Work.From);
        else
            _chassis!.PlayRange(ClassC, _workClip.Work.From, EndExclusive(_workClip.Work.To), loop: true);
    }

    /// <summary>The exclusive end of a range ending at <paramref name="to"/> (int.MaxValue does not overflow).</summary>
    private static int EndExclusive(int to) => to == int.MaxValue ? to : to + 1;

    /// <summary>
    /// The clip for the work being done (null when it is none of the kinds that animate, or the chassis does not do it).
    /// </summary>
    private WorkClip? WantedClip(UnitOrder work) =>
        work is UnitOrder.Build or UnitOrder.Terraform or UnitOrder.Dig or UnitOrder.Harvest ? WorkClips(work) : null;

    /// <summary>
    /// The chassis' frame ranges for a kind of work, from the rules (null when the chassis does no such work: digging ore is a
    /// harvester's, the rest a builder's).
    /// </summary>
    private WorkClip? WorkClips(UnitOrder work)
    {
        _workClips ??= [];
        if (_workClips.TryGetValue(work, out var cached))
            return cached;
        WorkClip? clip = null;
        var model = Core.GameAssets.Rules.Find(_unit.TypeId.Split('#')[0].Trim())?.Model;
        if (work == UnitOrder.Harvest)
        {
            if (model is EarthTool.PAR.Models.Harvester harvester)
                clip = new WorkClip(new(harvester.AnimHarvestStartStart, harvester.AnimHarvestStartEnd),
                    new(harvester.AnimHarvestWorkStart, harvester.AnimHarvestWorkEnd), new(harvester.AnimHarvestEndStart, harvester.AnimHarvestEndEnd));
        }
        else if (model is EarthTool.PAR.Models.Builder chassis)
        {
            clip = work switch
            {
                UnitOrder.Build => new WorkClip(new(chassis.AnimBuildObjectStartStart, chassis.AnimBuildObjectStartEnd),
                    new(chassis.AnimBuildObjectWorkStart, chassis.AnimBuildObjectWorkEnd), new(chassis.AnimBuildObjectEndStart, chassis.AnimBuildObjectEndEnd)),
                UnitOrder.Terraform => new WorkClip(new(chassis.AnimDigNormalStartStart, chassis.AnimDigNormalStartEnd),
                    new(chassis.AnimDigNormalWorkStart, chassis.AnimDigNormalWorkEnd), new(chassis.AnimDigNormalEndStart, chassis.AnimDigNormalEndEnd)),
                _ => new WorkClip(new(chassis.AnimDigLowStartStart, chassis.AnimDigLowStartEnd),
                    new(chassis.AnimDigLowWorkStart, chassis.AnimDigLowWorkEnd), new(chassis.AnimDigLowEndStart, chassis.AnimDigLowEndEnd)),
            };
        }

        return _workClips[work] = clip;
    }

    /// <summary>
    /// A weapon fired: play its class C (recoil) once from frame 0. <paramref name="after"/>: the game seconds of this frame
    /// that passed before the shot's tick ended, which the recoil does not count.
    /// </summary>
    public void OnWeaponFired(int weaponIndex, float after = 0f)
    {
        if (WeaponAnimation(weaponIndex) is { } animation && animation.HasTracks(ClassC))
            animation.Play(ClassC, loop: false, after);
    }

    private MeshAnimation? _panel;
    private bool _panelResolved;
    private int _shownPanelFrame = -1;
    private int _panelLastFrame = -1;

    /// <summary>The equipment on the first cannon slot (an LC solar cell's panel, a part of no weapon): the mesh under Turret1.</summary>
    private MeshAnimation? Panel()
    {
        if (_panelResolved)
            return _panel;
        _panelResolved = true;
        _panel = _model.GetNodeOrNull<Node3D>("Turret1")?.GetChildren().OfType<Node3D>().FirstOrDefault() is { } mesh ? MeshAnimation.Of(mesh) : null;
        // Looked up once: this is asked every frame.
        _panelLastFrame = _panel != null && _panel.HasTracks(ClassC) ? _panel.Length(ClassC) - 1 : -1;
        return _panel;
    }

    /// <summary>The last frame of the panel's class C (unfolded), -1 without one (World.SolarPanelPose); resolved once, then a field read.</summary>
    public int PanelLastFrame()
    {
        Panel();
        return _panelLastFrame;
    }

    /// <summary>Holds the panel's class C at <paramref name="frame"/> (0 folded; World.SolarPanelPose).</summary>
    public void HoldPanel(int frame)
    {
        if (frame == _shownPanelFrame || Panel() is not { } panel)
            return;
        _shownPanelFrame = frame;
        panel.SetFrame(ClassC, frame);
    }

    private Gait ChooseStride(float speed)
    {
        // Prefer the cycle whose cadence stays closest to the original 20 frames per second; hysteresis avoids flapping.
        var walkRate = speed / Walk.CycleStride;
        var limit = MeshAnimationData.FramesPerSecond * (_gait == Gait.Long ? 1.35f : 1.65f);
        return walkRate <= limit ? Gait.Walk : Gait.Long;
    }

    private void Switch(Gait gait, float speed)
    {
        var chassis = _chassis!;
        switch (gait)
        {
            case Gait.Walk:
                chassis.PlayRange(ClassB, Walk.CycleStart, Walk.CycleEnd, loop: true, Mathf.Max(speed, 0.2f) / Walk.CycleStride, blend: 0.2f);
                break;
            case Gait.Long:
                chassis.PlayRange(ClassB, Walk.LongStart, Walk.LongEnd, loop: true, Mathf.Max(speed, 0.2f) / Walk.LongStride, blend: 0.2f);
                break;
            case Gait.Turn:
                chassis.PlayRange(ClassB, Walk.TurnStart, Walk.TurnEnd, loop: true, MeshAnimationData.FramesPerSecond * 1.5f, blend: 0.15f);
                break;
            case Gait.Moving:
                chassis.Play(ClassB, loop: true);
                break;
            default:
                chassis.Stop(ClassB, blend: 0.3f);
                break;
        }

        _gait = gait;
        _pending = gait;
        _pendingTime = 0;
    }

    private void Resolve()
    {
        if (_resolved)
            return;
        _resolved = true;
        _chassis = MeshAnimation.Of(_model);
        if (_chassis != null)
        {
            _chassis.ApplyRootMotion = false; // the unit view places the body (tilt + bob)
            _walkSheet = _chassis.Length(ClassB) == Walk.SheetLength && _chassis.HasTracks(ClassB);
        }
    }

    /// <summary>The weapon mesh on the weapon's hard point (or its sub-weapon, matched by entity name).</summary>
    private MeshAnimation? WeaponAnimation(int index)
    {
        if (index < 0 || index >= _weapons.Length)
            return null;
        if (_weaponResolved[index])
            return _weapons[index];
        _weaponResolved[index] = true;

        var stats = _unit.Weapons[index].Stats;
        if (_model.GetNodeOrNull<Node3D>($"Turret{stats.Slot + 1}") is not { } turret)
            return null;

        // UnitComposer names weapon and sub-weapon meshes after their entity; fall back to the turret's own weapon.
        var mesh = turret.FindChildren("*", nameof(Node3D), recursive: true, owned: false).OfType<Node3D>()
                       .FirstOrDefault(n => string.Equals(n.Name, stats.Id, StringComparison.OrdinalIgnoreCase))
                   ?? turret.GetChildren().OfType<Node3D>().FirstOrDefault();
        return _weapons[index] = mesh != null ? MeshAnimation.Of(mesh) : null;
    }
}
