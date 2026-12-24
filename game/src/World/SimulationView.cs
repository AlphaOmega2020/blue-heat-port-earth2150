using Earth2150.Core;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Runs a <see cref="SimWorld"/> at its fixed tick rate and presents it: one model per unit, positions, headings and
/// turret yaw interpolated between the previous and current tick so motion is smooth at any frame rate.
/// Tick events (shots, impacts, destruction) are forwarded to <see cref="TickEvents"/> for effects and sound.
/// </summary>
public partial class SimulationView : Node3D
{
    private readonly Dictionary<int, UnitView> _views = new();
    private double _accumulator;

    public SimWorld World { get; private set; } = null!;
    public Func<float, float, float> HeightSampler { get; set; } = (_, _) => 0f;
    /// <summary>Optional water surface height at a Godot X/Z position (hover units and ships float on it; see UnitMotion).</summary>
    public Func<float, float, float>? WaterSampler { get; set; }
    public PartAnimator? Animator { get; set; }

    /// <summary>
    /// The player the camera belongs to. When set, <see cref="Initialize"/> adds the <see cref="FogOfWar"/> presenter for
    /// that player's vision; null (menu background, debug views) shows everything.
    /// </summary>
    public int? LocalPlayer { get; set; }

    /// <summary>Fog of war presenter, or null without a <see cref="LocalPlayer"/>.</summary>
    public FogOfWar? Fog { get; private set; }

    /// <summary>Ore deposits as the local player knows them (glints, minimap marks, mine catchments); set by <see cref="Initialize"/>.</summary>
    public OreDeposits? Ore { get; private set; }

    /// <summary>The plan of a building being placed, on the ground (the HUD's placement); set by <see cref="Initialize"/>.</summary>
    public PlacementMarks? Marks { get; private set; }

    /// <summary>Selection frames of the buildings on the surface, drawn on the ground and the water (issue #60).</summary>
    public BuildingFrames? Frames { get; private set; }

    /// <summary>Interpolation factor between the previous and current tick for this frame.</summary>
    public float Alpha { get; private set; }

    /// <summary>Raised after every simulation tick with that tick's events.</summary>
    public event Action<IReadOnlyList<SimEvent>>? TickEvents;

    /// <summary>Raised right before each simulation tick (presenters store previous positions here).</summary>
    public event Action? BeforeTick;

    // ---- save games and replays (see Persistence/GameSession) ----

    /// <summary>
    /// Raised first in every tick, before <see cref="BeforeTick"/> and the step: replays feed recorded commands here and
    /// recorders take state-hash checkpoints (see Simulation.Replay.CommandLog for the tick convention).
    /// </summary>
    public event Action<SimWorld>? PreTick;

    /// <summary>
    /// True while a tick runs (<see cref="PreTick"/> to <see cref="TickEvents"/>). Commands issued then come from the
    /// simulation side (mission scripts, computer players) and are not recorded; commands issued between ticks are live
    /// input.
    /// </summary>
    public bool InTick { get; private set; }

    /// <summary>While true the view does not advance the world (a replay driver steps it, e.g. fast-forward on load).</summary>
    public bool Hold { get; set; }

    /// <summary>Game speed factor for replays (1, 2, 4, 8); 0 pauses the simulation.</summary>
    public double TimeScale { get; set; } = 1;

    /// <summary>
    /// The most ticks one frame steps at the current <see cref="TimeScale"/> (5 × its ceiling, at least 5): a frame that needs
    /// more drops the time instead. A linked world steps with its leader's clock, so read this on the leader. Presenters bound
    /// how late a queued effect can be in a running frame by it (ExplosionPlayer.Advance).
    /// </summary>
    public int MaxStepsPerFrame => 5 * Math.Max(1, (int)Math.Ceiling(TimeScale));

    /// <summary>The view stops advancing the world at this tick (the end of a replay), or null.</summary>
    public int? StopAtTick { get; set; }

    /// <summary>
    /// Game seconds the clock advanced in this view's last frame: its ticks and the change of the remainder between them, so 0
    /// on a pause or a hold. Time dropped by a slow frame and ticks of a fast-forward don't count. A linked view has its
    /// <see cref="Leader"/>'s, and 0 while it is hidden or its leader holds.
    /// </summary>
    public double FrameSeconds { get; private set; }

    /// <summary>
    /// One tick without presentation (fast-forward): <see cref="PreTick"/>, the step and only those
    /// <see cref="BeforeTick"/>/<see cref="TickEvents"/> subscribers for which <paramref name="isLogic"/> holds (mission
    /// scripts, computer players). Views are not updated; call <see cref="CatchUp"/> afterwards.
    /// </summary>
    public void StepHeadless(Func<Delegate, bool> isLogic)
    {
        InTick = true;
        try
        {
            RaisePreTick();
            RaiseBeforeTick(isLogic);
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            World.Step();
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start);
            HeadlessStepTime += elapsed;
            StepTime += elapsed;
            StepCount++;
            RaiseTickEvents(isLogic);
            RaiseStepped(true);
        }
        finally
        {
            InTick = false;
        }
    }

    private void RaiseBeforeTick(Func<Delegate, bool>? only)
    {
        if (BeforeTick == null)
            return;
        if (only == null && !Debug.FrameProbe.Enabled)
        {
            BeforeTick();
            return;
        }

        foreach (var handler in BeforeTick.GetInvocationList())
        {
            if (only != null && !only(handler))
                continue;
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            ((Action)handler)();
            Debug.FrameProbe.AddHook(Debug.FrameProbe.HookName(handler), System.Diagnostics.Stopwatch.GetTimestamp() - start);
        }
    }

    private void RaiseTickEvents(Func<Delegate, bool>? only)
    {
        if (TickEvents == null)
            return;
        if (only == null && !Debug.FrameProbe.Enabled)
        {
            TickEvents(World.Events);
            return;
        }

        foreach (var handler in TickEvents.GetInvocationList())
        {
            if (only != null && !only(handler))
                continue;
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            ((Action<IReadOnlyList<SimEvent>>)handler)(World.Events);
            Debug.FrameProbe.AddHook(Debug.FrameProbe.HookName(handler), System.Diagnostics.Stopwatch.GetTimestamp() - start);
        }
    }

    /// <summary><see cref="PreTick"/>, timed per subscriber while the frame probe runs (Debug.FrameProbe).</summary>
    private void RaisePreTick()
    {
        if (PreTick == null)
            return;
        if (!Debug.FrameProbe.Enabled)
        {
            PreTick(World);
            return;
        }

        foreach (var handler in PreTick.GetInvocationList())
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            ((Action<SimWorld>)handler)(World);
            Debug.FrameProbe.AddHook("PreTick " + Debug.FrameProbe.HookName(handler), System.Diagnostics.Stopwatch.GetTimestamp() - start);
        }
    }

    /// <summary><see cref="Stepped"/> (the linked worlds' ticks), timed while the frame probe runs.</summary>
    private void RaiseStepped(bool headless)
    {
        if (Stepped == null)
            return;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        Stepped(headless);
        Debug.FrameProbe.AddHook("linked worlds", System.Diagnostics.Stopwatch.GetTimestamp() - start);
    }

    /// <summary>
    /// Tick-hook subscribers that run when the world steps without presentation (a save being fast-forwarded, or a
    /// campaign world that is not shown): everything but pure presentation (effects and sounds, voices, HUD feedback).
    /// Mission scripts, computer players and the presenters that keep state in step with the world (terrain changes,
    /// tunnels, layers) run.
    /// </summary>
    public static bool IsSimulationSide(Delegate handler)
    {
        for (var type = handler.Target?.GetType() ?? handler.Method.DeclaringType; type != null; type = type.DeclaringType)
        {
            if (type == typeof(CombatPresenter) || type == typeof(Audio.VoicePresenter) || type == typeof(UI.GameHud))
                return false;
        }

        return true;
    }

    // ---- several worlds in lockstep (a campaign mission and its home base, see Campaigns.CampaignWorlds) ----

    /// <summary>
    /// Raised at the end of every tick this view steps, still inside the tick (<see cref="InTick"/>): worlds linked to
    /// this one step here, so they advance on the same ticks, also while a save is fast-forwarded. The argument is true
    /// for a fast-forward step (<see cref="StepHeadless"/>).
    /// </summary>
    public event Action<bool>? Stepped;

    /// <summary>
    /// Whether this world is shown. A world that is not shown still steps (it may be the clock of linked worlds) but runs
    /// only the simulation side of its tick hooks (<see cref="IsSimulationSide"/>) and updates no views;
    /// <see cref="BackgroundTickEvents"/> report its events instead. Showing it again snaps every view but those out of sight to its unit.
    /// </summary>
    public bool Presenting
    {
        get => _presenting;
        set
        {
            if (_presenting == value)
                return;
            _presenting = value;
            // A hidden linked view may not be processed at all (the campaign disables its base), so _Process would never write the 0.
            if (!value && Leader != null)
                FrameSeconds = 0;
            if (value && World != null)
                CatchUp();
        }
    }

    private bool _presenting = true;

    /// <summary>A tick's events while the world is not shown (<see cref="Presenting"/> false), outside fast-forwards: alerts.</summary>
    public event Action<IReadOnlyList<SimEvent>>? BackgroundTickEvents;

    /// <summary>
    /// The view whose clock steps this one (a linked world): this view never steps by itself, its world advances through
    /// <see cref="StepLinked"/> and it interpolates with the leader's <see cref="Alpha"/>. Null: this view keeps its own clock.
    /// </summary>
    public SimulationView? Leader { get; set; }

    /// <summary>Whether this view's units may show health bars (the menu's background battle: option "Lebensbalken im Hintergrund").</summary>
    public Func<bool> HealthBarsAllowed { get; set; } = () => true;

    /// <summary>
    /// One tick of a linked world, called from the leader's <see cref="Stepped"/>: the tick hooks run as for a world of
    /// its own, all of them while shown, only the simulation side otherwise (and during a fast-forward).
    /// </summary>
    public void StepLinked(bool headless)
    {
        var present = _presenting && !headless;
        if (present && _presentedLastStep == false)
            CatchUp(); // shown again: start from the current state
        _presentedLastStep = present;
        InTick = true;
        try
        {
            RaisePreTick();
            if (present)
            {
                foreach (var view in _views.Values)
                    view.StorePrevious();
            }

            RaiseBeforeTick(present ? null : IsSimulationSide);
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            World.Step();
            StepTime += System.Diagnostics.Stopwatch.GetElapsedTime(start);
            StepCount++;
            RaiseTickEvents(present ? null : IsSimulationSide);
            if (!present && !headless)
                BackgroundTickEvents?.Invoke(World.Events);
            RaiseStepped(headless);
        }
        finally
        {
            InTick = false;
        }

        if (!headless)
            RememberTick();
        if (present)
            PlayRecoils(Leader?._tickEndSeconds ?? 0);
    }

    /// <summary>
    /// Unit animation: the weapons that fired in the tick just run recoil (MSH class C), unless the view keeps what the player saw last
    /// (<see cref="UnitView.KeptAsSeen"/>): a remembered building out of sight must not give its shot away with its barrel. The sight at the
    /// end of that tick decides, as in <see cref="CatchUp"/>, not <see cref="UnitView.KeptAsSeen"/>, which <see cref="ApplyFog"/> sets only
    /// later in the frame: a unit that comes into sight in the tick of its shot recoils. <paramref name="after"/>: the game seconds of this
    /// frame up to the end of the tick.
    /// </summary>
    private void PlayRecoils(double after)
    {
        var events = World.Events;
        for (var i = 0; i < events.Count; i++) // not foreach: over the interface it would allocate its enumerator every tick
        {
            if (events[i] is WeaponFired fired && ViewOf(fired.UnitId) is { } view && (IsLive(view) || IsFollowedForOthers(view)))
                view.OnWeaponFired(fired.WeaponIndex, (float)after);
        }
    }

    private bool? _presentedLastStep;

    /// <summary>The game seconds of the current frame up to the end of the tick being run (a shot's recoil counts from there).</summary>
    private double _tickEndSeconds;

    /// <summary>Time spent in <see cref="SimWorld.Step"/> by <see cref="StepHeadless"/> (load-speed diagnostics).</summary>
    public TimeSpan HeadlessStepTime { get; set; }

    /// <summary>Time spent in <see cref="SimWorld.Step"/> by every tick of this view, and the number of ticks (diagnostics).</summary>
    public TimeSpan StepTime { get; set; }

    public long StepCount { get; set; }

    /// <summary>
    /// After a fast-forward, or when the world is shown again: creates and removes models to match the world and snaps every view to its
    /// unit, but for those out of sight, which keep what was seen last (<see cref="ApplyFog"/> snaps them once they are in sight).
    /// </summary>
    public void CatchUp()
    {
        _accumulator = 0;
        SyncViews();
        ViewsMade++; // no hit of the ticks run meanwhile was shown: every view is as good as new
        foreach (var view in _views.Values)
        {
            // The fog was not applied meanwhile: one in sight when the world was shown last may be out of sight now.
            view.KeptAsSeen = !IsLive(view) && !IsFollowedForOthers(view);
            if (view.KeptAsSeen)
                view.FogFrozen = true;
            else
            {
                view.Snap();
                NoteSeen(view);
            }
        }
    }

    /// <summary>Builds the model for a unit, whose type id is a designer blueprint ("CHASSIS # WEAPON@SUB ...") or a type without equipment.</summary>
    public Func<Unit, Node3D?> ModelFactory { get; set; } = DefaultModel;

    private static Node3D? DefaultModel(Unit unit)
    {
        // Walls, bridge pieces and laser-fence towers (variants, decks, beams).
        if (WorksVisuals.Create(unit) is { } works)
            return works;
        if (unit.UnderConstruction && !unit.InDelivery && ConstructionSiteModel(unit) is { } site)
            return site;
        // With or without equipment: the mesh the rules name, in the player's colour. The original loads a model by its rules
        // record's mesh name (0x5EF7A0) and asks every entity it draws for its colour (0x5D41E0, the byte at +160 through
        // 0x40D2F0). The mesh files UCSUAS1 and LCUBU exist too, but the rules give these types UCSUAS and LCUBU1.
        var model = UnitComposer.Compose(unit.TypeId);
        if (model != null)
            UnitComposer.ApplyPlayer(model, unit.ColorOwner, UnitComposer.FactionOf(unit.TypeId)); // a repainted unit wears another side colour
        return model;
    }

    /// <summary>Marks models that show a construction site (replaced by the real building once finished).</summary>
    public const string ConstructionSiteMeta = "e2150_construction_site";

    /// <summary>
    /// UCS buildings go up in the scaffold their rules name (<see cref="ScaffoldModel"/>). ED buildings have dedicated
    /// construction-site meshes: EDBxx → EDBBxx (e.g. EDBMI → EDBBMI, EDBBA → EDBBBA), whose class C animation is the build
    /// progress and class D the crane loop.
    /// </summary>
    private static Node3D? ConstructionSiteModel(Unit unit)
    {
        var mesh = UnitComposer.MeshOf(unit.TypeId);
        if (!mesh.StartsWith("EDB", StringComparison.OrdinalIgnoreCase))
            return ScaffoldModel.Create(unit);
        var site = GameAssets.InstantiateMesh($"meshes\\EDBB{mesh[3..]}.msh");
        if (site == null)
            return null;
        UnitComposer.ApplyPlayer(site, unit.Owner, Formats.Par.ParFaction.ED);
        site.SetMeta(ConstructionSiteMeta, true);
        return site;
    }

    /// <summary>Drives construction visuals: site animation by progress, or a rising placeholder.</summary>
    private static void PresentConstruction(UnitView view, float alpha)
    {
        var unit = view.Unit;
        if (view.Model is ScaffoldModel scaffold)
        {
            scaffold.Present(unit.BuildProgress.ToFloat() - 1f + alpha); // from the last tick's state to this one's, as UnitAnimator.HoldArm
            view.SetHeightScale(1f);
            return;
        }

        var fraction = Mathf.Clamp(unit.BuildProgress.ToFloat() / Math.Max(unit.Stats.BuildTicks, 1), 0f, 1f);
        var model = view.Model;
        if (model != null && view.IsConstructionSite)
        {
            if (MeshAnimation.Find(model) is { } animation)
            {
                if (animation.HasTracks(2))
                    animation.SetFrame(2, fraction * Math.Max(animation.Length(2) - 1, 0));
                if (animation.HasTracks(3) && !animation.IsPlaying(3))
                    animation.Play(3, loop: true);
            }

            view.SetHeightScale(1f);
        }
        else
        {
            // No original site mesh: the building rises out of the ground as it is built.
            view.SetHeightScale(Mathf.Lerp(0.08f, 1f, fraction));
        }
    }

    // ---- LC deliveries (Simulation.SimWorld.LcDelivery) ----
    private readonly List<MeshInstance3D> _deliveryBeams = [];
    private int _deliveryBeamsUsed;
    private CylinderMesh? _deliveryBeamMesh;
    private StandardMaterial3D? _deliveryBeamMaterial;
    /// <summary>The centre (slot 45, CE) of each mesh a delivery shows, in the model's own space, read once per type.</summary>
    private readonly Dictionary<string, Vector3> _deliveryCentres = [];
    /// <summary>
    /// Where the transporters of each delivery stand, kept from the first frame one of them is shown until the delivery is
    /// over: they follow a transporter through a script hand-over (its new id) and keep their places when a leader is lost,
    /// and still hold for the climb once the building is down or gone.
    /// </summary>
    private readonly Dictionary<DeliveryFlight, DeliveryStands> _deliveryStands = [];
    private readonly List<DeliveryFlight> _deliveryStandsOver = [];

    /// <summary>
    /// The three places of a delivery (slot 0 the leader, 1 escort A, 2 escort B) and the transporter each belongs to, with
    /// the roles the flight had at the end of the last frame it was presented: they tell a role handed to a new id by a
    /// script from a role taken over by another transporter.
    /// </summary>
    private sealed class DeliveryStands
    {
        /// <summary>Where each slot's transporter has its own centre (X, Z in this node's space), not yet less that centre.</summary>
        public readonly Vector2[] Points = new Vector2[3];
        /// <summary>The transporter holding each slot (0 = none was there when the places were set).</summary>
        public readonly int[] Ids = new int[3];
        /// <summary>The flight's leader and escorts as of the last frame (kept up to date by <see cref="ForgetDeliveryStands"/>).</summary>
        public int LastLeader, LastEscortA, LastEscortB;
    }

    /// <summary>How far the three transporters of a delivery stand from the building's centre (cells: 384 in 8.8 units).</summary>
    private const float DeliverySpread = 1.5f;
    /// <summary>
    /// Where the three transporters stand around the building's centre, in 256ths of a turn from the building's facing
    /// towards its right: escort A behind it, the leader in front on its right, escort B in front on its left. The original
    /// takes h + 64, h − 22 and h − 107 of the MIS heading h, whose native facing is 64, and moves each transporter by 384
    /// times the cosine table (0xA69900) of that angle in x and the sine table (0xA69D00) in y (Earth2150.exe 0x555B30). That
    /// reading of the tables is the one under which the slot turn (0x5F0030) leaves a slot as it is at the native facing.
    /// </summary>
    private const int LeaderStand = 42, EscortAStand = 128, EscortBStand = -43;
    /// <summary>
    /// Where the beams meet a building whose mesh gives no centre (no game files, a dynamic mesh, no slot 45, a type not
    /// resolved): this far above its origin (cells).
    /// </summary>
    private static readonly Vector3 DefaultBuildingCentre = new(0, 1f, 0);

    /// <summary>
    /// A building on its way down hangs whole at its delivery height, and falls from there when the delivery broke off; the
    /// building transporters fly at theirs, 768 above it. The original holds the building by slot 45 (CE) of both meshes
    /// (Earth2150.exe 0x555B30): a lone transporter has its centre straight above the building's, three stand with theirs
    /// 384 from it a third of a turn apart (<see cref="LeaderStand"/>), and each has a construction beam (LCUBULINE, 0x416E90;
    /// a plain beam here) from its centre to the building's while it is lowered, so the three beams meet there. The
    /// simulation keeps the transporters over the anchor cell; only the view stands them so. Heights are the simulation's,
    /// in 8.8 units of the terrain (256 to a cell).
    /// </summary>
    private void PresentDelivery(UnitView view)
    {
        var unit = view.Unit;
        if (unit.InDelivery)
            view.SetHeightScale(1f);
        if (World.DeliveryOf(unit.Id) is not { } flight)
            return;
        var position = view.Position;
        if (unit.Id == flight.BuildingId)
        {
            view.OffsetPosition(new Vector3(0, flight.BuildingHeight / 256f - position.Y, 0));
            return;
        }

        // The building's centre from the simulation, not from its view: that may be presented after this one, or not at all
        // under fog. Buildings stand at the middle of their anchor cell, turned as the view turns them (UnitView.Read).
        Vector3? centre = null;
        var hull = World.Find(flight.BuildingId);
        if (hull != null)
        {
            var origin = new Vector3(hull.Position.X.ToFloat(), flight.BuildingHeight / 256f, hull.Position.Y.ToFloat());
            centre = origin + Turn(hull.Heading) * DeliveryCentre(hull.TypeId, DefaultBuildingCentre);
        }

        // The stands are kept per delivery from the first frame one of its transporters is shown, by the roles they have
        // then (the original places them once, at the start). They follow a transporter through a script hand-over (a new
        // id) and keep their places when a leader is lost, so an escort does not move onto the leader's place.
        if (!_deliveryStands.TryGetValue(flight, out var stands))
        {
            stands = new DeliveryStands();
            if (hull != null && centre is { } built)
                SetDeliveryStands(stands, flight, new Vector2(built.X, built.Z), hull.Heading,
                    flight.EscortA != 0 || flight.EscortB != 0 || hull.Footprint.Count > 1);
            else
            {
                // First shown after the delivery let go of the building (after touchdown) or lost it: the transporters
                // still hold the origin and the heading the building had at the start, so stand them around the anchor
                // cell (the building's own centre is not known any more).
                SetDeliveryStands(stands, flight, new Vector2(unit.Position.X.ToFloat(), unit.Position.Y.ToFloat()),
                    unit.Heading, flight.EscortA != 0 || flight.EscortB != 0);
            }

            _deliveryStands[flight] = stands;
        }

        var own = Turn(unit.Heading) * DeliveryCentre(unit.TypeId, Vector3.Zero);
        var at = stands.Points[DeliverySlot(stands, flight, unit)] - new Vector2(own.X, own.Z);
        view.OffsetPosition(new Vector3(at.X - position.X, flight.Height / 256f - position.Y, at.Y - position.Z));
        // The beam needs this transporter shown and the building shown and in sight now: the building's state is read, not its
        // view's flags, because its view may come later in this frame (one a script handed over gets a new view at the end).
        if (flight.Phase != DeliveryPhase.Descent || flight.Falling || centre is not { } meet || hull == null || !view.Visible ||
            !LayerView.Shows(hull.Layer) || ViewOf(hull.Id) is not { } building || !IsLive(building))
            return;
        var beam = NextDeliveryBeam();
        Beam.Stretch(beam, ToGlobal(view.Position + own), ToGlobal(meet));
        beam.Visible = true;
    }

    /// <summary>
    /// Sets the places of a delivery's three transporters (X, Z in this node's space): the centre they hold the building
    /// by, or around it (the three of a delivery, <paramref name="around"/>) for a building turned by <paramref name="heading"/>.
    /// </summary>
    private static void SetDeliveryStands(DeliveryStands stands, DeliveryFlight flight, Vector2 centre, int heading, bool around)
    {
        stands.Ids[0] = flight.LeaderId;
        stands.Ids[1] = flight.EscortA;
        stands.Ids[2] = flight.EscortB;
        stands.LastLeader = flight.LeaderId;
        stands.LastEscortA = flight.EscortA;
        stands.LastEscortB = flight.EscortB;
        for (var i = 0; i < 3; i++)
        {
            stands.Points[i] = centre;
            if (!around)
                continue;
            var stand = i == 0 ? LeaderStand : i == 1 ? EscortAStand : EscortBStand;
            var angle = BinaryAngle.ToRadians(heading) + stand * Mathf.Tau / 256f;
            stands.Points[i] += new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * DeliverySpread;
        }
    }

    /// <summary>
    /// The place of a transporter in its delivery's stands: the one it was given (a script hand-over is followed by
    /// <see cref="RebindDeliveryStands"/>, so the new id is already there), else (a transporter that was not there at the
    /// start, or a case the roles cannot resolve) the place of its role if that one's transporter is gone, or the first free
    /// place. Two limits: a leader lost and the new leader handed over in the same frame cannot be told from an escort lost
    /// and the leader handed over, so the transporter takes its role's place; and the re-binding runs only while this world
    /// is presented (<see cref="ForgetDeliveryStands"/> runs at the start of the present loop), so a lost leader plus a
    /// hand-over while another world is shown or a replay fast-forwards (<see cref="Hold"/>) also falls back to the role. A
    /// hand-over alone is always kept (its old id is still there).
    /// </summary>
    private static int DeliverySlot(DeliveryStands stands, DeliveryFlight flight, Unit unit)
    {
        for (var i = 0; i < 3; i++)
        {
            if (stands.Ids[i] == unit.Id)
                return i;
        }

        var role = unit.Id == flight.LeaderId ? 0 : unit.Id == flight.EscortA ? 1 : 2;
        var slot = role;
        if (IsDeliveryMember(flight, stands.Ids[role]))
        {
            slot = -1;
            for (var i = 0; i < 3 && slot < 0; i++)
            {
                if (!IsDeliveryMember(flight, stands.Ids[i]))
                    slot = i;
            }

            // No place is free (should not happen): share the one of its role.
            if (slot < 0)
                return role;
        }

        stands.Ids[slot] = unit.Id;
        return slot;
    }

    /// <summary>
    /// Drops the stands of the deliveries that are over (the flight is no longer in the world's list), follows the script
    /// hand-overs of the others and notes their roles for the next frame. It runs at the start of the present loop, before
    /// the views, so a hand-over is re-bound before any transporter of that frame asks for its place.
    /// </summary>
    private void ForgetDeliveryStands()
    {
        _deliveryStandsOver.Clear();
        foreach (var (flight, stands) in _deliveryStands)
        {
            var found = false;
            var flights = World.DeliveryFlights;
            for (var i = 0; i < flights.Count && !found; i++)
                found = ReferenceEquals(flights[i], flight);
            if (!found)
            {
                _deliveryStandsOver.Add(flight);
                continue;
            }

            RebindDeliveryStands(stands, flight);
        }

        foreach (var flight in _deliveryStandsOver)
            _deliveryStands.Remove(flight);
    }

    /// <summary>
    /// Follows a script hand-over: a role whose id changed since the last frame (the old one no longer a member) gives its
    /// place to the new id, so the transporter keeps its place whether or not it was shown in between. Then notes the roles.
    /// </summary>
    private static void RebindDeliveryStands(DeliveryStands stands, DeliveryFlight flight)
    {
        RebindDeliveryRole(stands, flight, stands.LastLeader, flight.LeaderId);
        RebindDeliveryRole(stands, flight, stands.LastEscortA, flight.EscortA);
        RebindDeliveryRole(stands, flight, stands.LastEscortB, flight.EscortB);
        stands.LastLeader = flight.LeaderId;
        stands.LastEscortA = flight.EscortA;
        stands.LastEscortB = flight.EscortB;
    }

    private static void RebindDeliveryRole(DeliveryStands stands, DeliveryFlight flight, int old, int now)
    {
        if (old == now || old == 0 || now == 0 || IsDeliveryMember(flight, old))
            return;
        for (var i = 0; i < 3; i++)
        {
            if (stands.Ids[i] == now)
                return;
        }

        for (var i = 0; i < 3; i++)
        {
            if (stands.Ids[i] != old)
                continue;
            stands.Ids[i] = now;
            return;
        }
    }

    private static bool IsDeliveryMember(DeliveryFlight flight, int id) =>
        id != 0 && (id == flight.LeaderId || id == flight.EscortA || id == flight.EscortB);

    /// <summary>The turn of a view with <paramref name="heading"/> (UnitView.Read: the game turns from +X towards +Z).</summary>
    private static Basis Turn(int heading) => new(Vector3.Up, -BinaryAngle.ToRadians(heading));

    /// <summary>The centre (slot 45, CE) of a type's mesh in the model's own space, or <paramref name="fallback"/> without one.</summary>
    private Vector3 DeliveryCentre(string typeId, Vector3 fallback)
    {
        if (_deliveryCentres.TryGetValue(typeId, out var centre))
            return centre;
        // Of the mesh DefaultModel draws, or the beams would start beside the craft.
        var info = GameAssets.Files != null ? GameAssets.GetMeshInfo($"meshes\\{UnitComposer.MeshOf(typeId)}.msh") : null;
        centre = info?.Attachments[MeshInfo.Center] is { } ce ? ce.Position : fallback;
        _deliveryCentres[typeId] = centre;
        return centre;
    }

    private MeshInstance3D NextDeliveryBeam()
    {
        if (_deliveryBeamsUsed < _deliveryBeams.Count)
            return _deliveryBeams[_deliveryBeamsUsed++];
        _deliveryBeamMesh ??= new CylinderMesh { TopRadius = 0.04f, BottomRadius = 0.04f, Height = 1f, RadialSegments = 6, Rings = 1 };
        _deliveryBeamMaterial ??= Flash.Emissive(new Color(0.55f, 0.85f, 1f, 0.75f), additive: true);
        var beam = new MeshInstance3D
        {
            Name = $"DeliveryBeam{_deliveryBeams.Count}", Mesh = _deliveryBeamMesh, MaterialOverride = _deliveryBeamMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(beam);
        _deliveryBeams.Add(beam);
        _deliveryBeamsUsed++;
        return beam;
    }

    public IEnumerable<UnitView> Views => _views.Values;

    public void Initialize(SimWorld world)
    {
        World = world;
        if (LocalPlayer is { } player)
        {
            Fog = new FogOfWar { Name = "FogOfWar", World = world, Player = player };
            AddChild(Fog);
        }

        Ore = new OreDeposits { Name = "OreDeposits", World = world };
        AddChild(Ore);
        Marks = new PlacementMarks { Name = "PlacementMarks", World = world };
        AddChild(Marks);
        Frames = new BuildingFrames { Name = "BuildingFrames", World = world };
        AddChild(Frames);

        SyncViews();
        foreach (var view in _views.Values)
            view.Snap();
    }

    public UnitView? ViewOf(int unitId) => _views.GetValueOrDefault(unitId);

    /// <summary>
    /// Players (bit per slot) besides the one watched whose memory of the buildings seen is kept (<see cref="UnitView.SeenBy"/>): those
    /// a replay can be watched as (GameSession). 0 in a game, where the player watched does not change.
    /// </summary>
    public int RememberFor { get; set; }

    /// <summary>
    /// Counts the changes of what <see cref="IsShownOnItsLayer"/> answers: a view made, replaced or removed, or what the fog and radar
    /// let the player see of it changed. An overlay that reads IsShownOnItsLayer compares this number (the fog's sight and radar
    /// detection change it on their own times). The layer in view does not change it.
    /// </summary>
    public int ShownVersion { get; private set; }

    internal void MarkShownChanged() => ShownVersion++;

    /// <summary>
    /// Counts how often a laser-fence post left or came back into the local player's sight (<see cref="UnitView.FogFrozen"/>); radar
    /// detection and the fog's option change it between two rebuilds of the vision. Read by the posts' models (LaserTowerModel).
    /// </summary>
    internal int FenceSightVersion { get; private set; }

    internal void MarkFenceSightChanged() => FenceSightVersion++;

    /// <summary>Whether the unit is on screen for the local player (in sight, own/allied, or a remembered building).</summary>
    public bool IsShown(int unitId) => _views.TryGetValue(unitId, out var view) ? view.Visible : Fog is null || !FogOfWar.Enabled;

    /// <summary>
    /// Whether the unit would be on screen if its layer were in view: <see cref="IsShown"/> without the layer in view, which hides
    /// every unit of the other layer. Without a view of the unit: as IsShown.
    /// </summary>
    public bool IsShownOnItsLayer(int unitId) => _views.TryGetValue(unitId, out var view) ? view.ShownOnItsLayer : Fog is null || !FogOfWar.Enabled;

    /// <summary>
    /// Whether the minimap shows the unit: as on screen, except with "Nebel des Krieges: Nur Minikarte", where the world
    /// shows everything but the minimap keeps the fog: friendly units, others in sight, and buildings once seen. A remembered
    /// building that no longer exists (<see cref="UnitView.Ghost"/>) is shown by the memory alone: its owner or the player who sees its
    /// empty place would otherwise get a dot for it from the fog's friendly and in-sight answers.
    /// </summary>
    public bool IsShownOnMinimap(Unit unit)
    {
        if (Fog == null || FogOfWar.Enabled || !FogOfWar.MinimapEnabled)
            return IsShown(unit.Id);
        if (!LayerView.Shows(unit.Layer))
            return false;
        var view = _views.GetValueOrDefault(unit.Id);
        if (view is { Ghost: true })
            return view.Seen;
        return Fog.RevealsOnMinimap(unit) || (unit.IsStructure && view is { Seen: true });
    }

    /// <summary>
    /// The player whose colour the minimap gives the unit: for a remembered building the owner it was last seen with. With "Nur
    /// Minikarte" the world shows the owner now, but the minimap keeps the one seen with its own fog (<see cref="UnitView.MinimapOwner"/>).
    /// </summary>
    public int OwnerOnMinimap(Unit unit) =>
        !_views.TryGetValue(unit.Id, out var view) ? unit.Owner : MinimapAloneKeepsFog ? view.MinimapOwner : view.SeenOwner;

    private bool MinimapAloneKeepsFog => Fog != null && !FogOfWar.Enabled && FogOfWar.MinimapEnabled;

    /// <summary>Notes the state a view presented now shows, for as long as its building is out of sight afterwards.</summary>
    private void NoteSeen(UnitView view)
    {
        view.NoteSeen();
        // With the minimap's fog alone (there is a fog then) the colour follows the world while nobody remembers another one.
        if (!MinimapAloneKeepsFog || !view.Unit.IsStructure || InSightOfAllWhoRemember(view) || Fog!.RevealsOnMinimap(view.Unit))
            view.MinimapOwner = view.Unit.Owner;
    }

    /// <summary>
    /// Counts the views made or brought up to date after ticks nobody was shown (<see cref="CatchUp"/>): what is drawn with a unit besides
    /// its view looks at them all then (CombatPresenter.Status.cs).
    /// </summary>
    internal int ViewsMade { get; private set; }

    private readonly List<UnitView> _ghosts = [];

    /// <summary>
    /// The buildings that no longer exist and are still remembered by somebody (<see cref="UnitView.Ghost"/>). The world's units do not
    /// hold them any more; <see cref="IsShownOnMinimap"/> tells whether the player watched is one who remembers.
    /// </summary>
    public IReadOnlyList<UnitView> Ghosts => _ghosts; // in the order of their units' ids

    /// <summary>
    /// Whether the view shows its unit as it is now. Not while it is kept as seen last (<see cref="UnitView.KeptAsSeen"/>), nor while the
    /// world is not shown or fast-forwards: then nobody asks the fog. For what draws a unit's state besides <see cref="UnitView.Present"/>.
    /// </summary>
    internal bool Follows(UnitView view) => _presenting && !view.KeptAsSeen && !Hold && Leader?.Hold != true;

    /// <summary>
    /// The wall segment or bridge piece a segment in sight joins on a cell: the one there if it is shown, else a remembered one that no
    /// longer exists, so the segment does not tell what became of it out of sight; else the one there, which the player has never seen: a
    /// wall at the edge of sight goes on.
    /// </summary>
    internal Unit? WorksJoinedAt(int x, int y)
    {
        var works = World.WorksAt(x, y);
        if (works != null && IsShownOnItsLayer(works.Id))
            return works;
        foreach (var ghost in _ghosts)
        {
            if (ghost.ShownOnItsLayer && ghost.Unit.Stats.Works != WorksKind.None && ghost.Unit.Position.Cell == (x, y))
                return ghost.Unit;
        }

        return works;
    }

    /// <summary>Whether effects at a map position are visible to the local player (always without fog).</summary>
    public bool Reveals(FixVec2 position) => Fog?.Reveals(position) ?? true;

    /// <summary>Whether effects at a position on a layer are visible: that layer is shown and the local player sees the spot.</summary>
    public bool Reveals(FixVec2 position, int layer) => LayerView.Shows(layer) && (Fog?.Reveals(position, layer) ?? true);

    /// <summary>Whether the local player sees the unit now, a building by any of its cells: its layer is shown and the fog reveals it.</summary>
    public bool Reveals(Unit unit) => LayerView.Shows(unit.Layer) && (Fog?.Reveals(unit) ?? true);

    /// <summary>Ground height plus a small offset at a sim position (Godot coordinates).</summary>
    public Vector3 ToWorld(FixVec2 p, float above = 0f)
    {
        float x = p.X.ToFloat(), z = p.Y.ToFloat();
        return new Vector3(x, HeightSampler(x, z) + above, z);
    }

    /// <summary>
    /// The height of a layer's ground at a map position: the tunnel floor underground, else <see cref="HeightSampler"/>. The one place
    /// that decides it, whichever layer is in view: everything drawn at a place on its own layer (a destination's flag and line, the
    /// camera's jump to it) goes through here.
    /// </summary>
    public float HeightOn(int layer, float x, float z) => layer == SimWorld.UndergroundLayer ? TunnelRenderer.Floor : HeightSampler(x, z);

    /// <summary>Like <see cref="ToWorld(FixVec2, float)"/> on a layer: underground positions stand on the tunnel floor.</summary>
    public Vector3 ToWorld(FixVec2 p, int layer, float above)
    {
        float x = p.X.ToFloat(), z = p.Y.ToFloat();
        return new Vector3(x, HeightOn(layer, x, z) + above, z);
    }

    private static float UndergroundHeight(float x, float z) => TunnelRenderer.Floor;

    public override void _ExitTree() => MeshAnimation.UnownedDetailStep = 1;

    public override void _Process(double delta)
    {
        // Hold: a replay driver steps the world itself (fast-forward while loading a save, views not updated).
        if (World == null)
            return;
        if (Hold)
        {
            Advanced(0);
            return;
        }

        const double tickLength = 1.0 / SimWorld.TicksPerSecond;
        if (Leader != null)
        {
            // A linked world: the leader's clock stepped it (StepLinked); interpolate as the leader does.
            if (!_presenting || Leader.Hold)
            {
                FrameSeconds = 0;
                return;
            }

            Alpha = Leader.Alpha;
            FrameSeconds = Leader.FrameSeconds; // of the same frame as Alpha
        }
        else
        {
            var remainder = _accumulator;
            var advanced = 0.0;
            _accumulator += delta * TimeScale; // replay speed
            var steps = 0;
            var maxSteps = MaxStepsPerFrame;
            while (_accumulator >= tickLength && steps++ < maxSteps && (StopAtTick is not { } stop || World.Tick < stop))
            {
                _tickEndSeconds = Math.Max(advanced + tickLength - remainder, 0);
                InTick = true;
                try
                {
                    RaisePreTick();
                    if (_presenting)
                    {
                        foreach (var view in _views.Values)
                            view.StorePrevious();
                    }

                    RaiseBeforeTick(_presenting ? null : IsSimulationSide);
                    var start = System.Diagnostics.Stopwatch.GetTimestamp();
                    World.Step();
                    StepTime += System.Diagnostics.Stopwatch.GetElapsedTime(start);
                    StepCount++;
                    RaiseTickEvents(_presenting ? null : IsSimulationSide);
                    if (!_presenting)
                        BackgroundTickEvents?.Invoke(World.Events);
                    RaiseStepped(false);
                }
                finally
                {
                    InTick = false;
                }

                RememberTick();

                if (_presenting)
                    PlayRecoils(_tickEndSeconds);

                _accumulator -= tickLength;
                advanced += tickLength;
            }

            if (steps > maxSteps)
                _accumulator = 0; // too slow to catch up; drop time instead of spiralling
            if (StopAtTick is { } end && World.Tick >= end)
                _accumulator = Math.Min(_accumulator, tickLength * 0.999); // stopped: show the last tick
            Alpha = (float)(_accumulator / tickLength);
            Advanced(Math.Max(advanced + _accumulator - remainder, 0));
            if (!_presenting)
                return; // another world is shown: no views to update
        }

        var presentStart = System.Diagnostics.Stopwatch.GetTimestamp();
        SyncViews();
        UpdateDetail();
        var context = new PresentContext(_frustum[0].Normal != Vector3.Zero ? _frustum : null, _detailStep, _presentFrame, (float)FrameSeconds, _farModels, World.Tick);
        var onScreen = 0;
        // Before the views: a script hand-over is re-bound before any transporter of this frame asks for its place.
        if (_deliveryStands.Count > 0)
            ForgetDeliveryStands();
        foreach (var view in _views.Values)
        {
            Remember(view);
            var wasKept = view.KeptAsSeen;
            view.KeptAsSeen = !ApplyFog(view);
            if (view.KeptAsSeen)
            {
                view.SetFarModel(false); // hidden or remembered as last seen: the full model
                continue;
            }

            // Every way out of being kept as seen (in sight, followed for another player of a replay, the fog off) passes here: its
            // pose was not read meanwhile (UnitView.StorePrevious), so it is set to the unit's state now, not interpolated.
            if (wasKept)
                view.Snap();

            NoteSeen(view);

            // Underground units stand on the tunnel floor; units riding an entrance's lift sink or rise (LayerView).
            if (view.Unit.Layer == SimWorld.UndergroundLayer)
                view.Present(Alpha, UndergroundHeight, null, context);
            else
                view.Present(Alpha, HeightSampler, WaterSampler, context);
            if (view.OnScreen)
                onScreen++;
            if (view.Unit.LiftTicks > 0)
                view.OffsetPosition(Vector3.Up * LayerView.LiftOffset(view.Unit, Alpha));
            if (view.Unit.InDelivery || view.Unit.DeliveryRole != DeliveryRole.None)
                PresentDelivery(view);
            else if (view.Unit.UnderConstruction)
                PresentConstruction(view, Alpha);
        }

        for (var i = _deliveryBeamsUsed; i < _deliveryBeams.Count; i++)
            _deliveryBeams[i].Visible = false;
        _deliveryBeamsUsed = 0;
        ViewsOnScreen = onScreen;
        PresentTime += System.Diagnostics.Stopwatch.GetElapsedTime(presentStart);
    }

    /// <summary>The clock advanced by <paramref name="seconds"/> in this frame: the models' animations follow it (MeshAnimation.WorldDelta).</summary>
    private void Advanced(double seconds)
    {
        FrameSeconds = seconds;
        if (Leader == null)
            MeshAnimation.PublishWorldTime(seconds);
    }

    /// <summary>Time spent presenting the views (sync, fog, poses; not the simulation step), summed (diagnostics).</summary>
    public TimeSpan PresentTime { get; set; }

    /// <summary>Presented views that were on screen in the last frame (diagnostics).</summary>
    public int ViewsOnScreen { get; private set; }

    /// <summary>Frames between model poses at the current zoom (1 close up, 2-3 far out; diagnostics).</summary>
    public int DetailStep => _detailStep;

    // ---- presentation detail: frustum and zoom (see UnitView.ShowsDetail) ----
    private readonly Plane[] _frustum = new Plane[6];
    private int _detailStep = 1;
    private bool _farModels;

    /// <summary>
    /// Camera height above the ground from which unit views draw their merged far model (see <see cref="FarModels"/>);
    /// they switch back below <see cref="FarModelHeight"/> minus a margin.
    /// </summary>
    public const float FarModelHeight = 180f;
    private int _presentFrame;

    /// <summary>The number of the frame the views were last presented in (<see cref="UnitView.PresentedIn"/>).</summary>
    internal int PresentFrame => _presentFrame;

    /// <summary>
    /// Camera height above the ground from which unit models are posed (tilt, bob, turrets, mesh animation) only every
    /// second or third frame, staggered per unit; positions and headings still move every frame. Units are a few
    /// pixels tall there, so the difference is invisible, while every pose write re-propagates the model's transforms.
    /// </summary>
    public const float ReducedDetailHeight = 90f, LowDetailHeight = 180f;

    private void UpdateDetail()
    {
        _presentFrame++;
        var camera = GetViewport()?.GetCamera3D();
        if (camera == null)
        {
            _frustum[0] = default; // no culling
            _detailStep = 1;
            _farModels = false;
            MeshAnimation.UnownedDetailStep = 1;
            return;
        }

        var planes = camera.GetFrustum();
        for (var i = 0; i < _frustum.Length; i++)
            _frustum[i] = i < planes.Count ? planes[i] : default;
        var eye = camera.GlobalPosition;
        var height = eye.Y - HeightSampler(eye.X, eye.Z);
        _detailStep = height >= LowDetailHeight ? 3 : height >= ReducedDetailHeight ? 2 : 1;
        _farModels = FarModels.Enabled && height >= (_farModels ? FarModelHeight - 15f : FarModelHeight);
        MeshAnimation.UnownedDetailStep = _detailStep;
        MeshAnimation.Frame = (ulong)_presentFrame;
    }

    /// <summary>A view of a structure was made in the current <see cref="SyncViews"/> run (<see cref="KeepAsGhost"/> looks for a hand-over then).</summary>
    private bool _structureViewed;

    private void SyncViews()
    {
        // Finished buildings: swap the construction site/placeholder for the real model (once in sight: fog keeps the
        // last known state).
        List<int>? finished = null;
        foreach (var (id, view) in _views)
        {
            // Not for one changed and then destroyed since the last frame: its ghost stays as it was seen.
            if (!view.Unit.UnderConstruction && view.Unit.IsStructure && (view.IsConstructionSite || view.HeightScale < 0.999f) &&
                (IsLive(view) || IsFollowedForOthers(view)) && World.Find(id) != null)
                (finished ??= []).Add(id);
            // Refitted (other weapons, an upgrade copula), taken over or repainted (SimWorld.Refit): build the model anew.
            else if (!view.IsConstructionSite && (view.BuiltType != view.Unit.TypeId || view.BuiltColor != view.Unit.ColorOwner) &&
                     (IsLive(view) || IsFollowedForOthers(view)) && World.Find(id) != null)
                (finished ??= []).Add(id);
        }

        if (finished != null)
        {
            foreach (var id in finished)
            {
                var old = _views[id];
                _views.Remove(id);
                var replacement = new UnitView(old.Unit, ModelFactory(old.Unit) ?? new Node3D()) { Name = $"Unit_{id}", OwnerView = this };
                AddChild(replacement);
                if (old.Unit.Layer == SimWorld.UndergroundLayer)
                    LayerView.SetRenderLayer(replacement, underground: true);
                Animator?.Register(replacement.Model ?? replacement);
                _views[id] = replacement;
                ShownVersion++;
                replacement.Snap();
                replacement.TakePlace(old);
                replacement.Selected = old.Selected;
                replacement.SeenBy = old.SeenBy;
                replacement.FogFrozen = old.FogFrozen; // ended by ApplyFog in this frame, so a fence post's return to sight counts
                replacement.KeptAsSeen = old.KeptAsSeen;
                replacement.MinimapOwner = old.MinimapOwner;
                ViewsMade++;
                old.QueueFree();
            }
        }

        _structureViewed = false;
        foreach (var unit in World.Units)
        {
            if (_views.ContainsKey(unit.Id))
                continue;

            var model = ModelFactory(unit) ?? new Node3D();
            var view = new UnitView(unit, model) { Name = $"Unit_{unit.Id}", OwnerView = this };
            AddChild(view);
            if (unit.Layer == SimWorld.UndergroundLayer)
                LayerView.SetRenderLayer(view, underground: true); // tunnels have their own lights, not the sun
            Animator?.Register(model);
            _views[unit.Id] = view;
            ShownVersion++;
            view.Snap();
            ViewsMade++;
            _structureViewed |= unit.IsStructure;
        }

        // Destroyed units: their explosion is spawned from the UnitDestroyed event; remove the model. Remembered
        // buildings that disappear out of sight stay as ghosts until their place is seen again by everyone who remembers them.
        List<int>? gone = null;
        foreach (var (id, view) in _views)
        {
            if (World.Find(id) == null && !KeepAsGhost(view))
                (gone ??= []).Add(id);
        }

        if (gone == null)
            return;
        foreach (var id in gone)
        {
            var view = _views[id];
            if (view.Ghost)
                _ghosts.Remove(view);
            view.QueueFree();
            _views.Remove(id);
            ShownVersion++;
        }
    }

    /// <summary>Whether the view shows its unit's current state: always without fog, else own/allied or in sight.</summary>
    private bool IsLive(UnitView view) =>
        Fog == null || (!view.Ghost && (Fog.IsFriendly(view.Unit) || Fog.Reveals(view.Unit)));

    /// <summary>
    /// Whether a view that is not live is kept up to date all the same: a building the player watched has never seen, so it is hidden,
    /// and that another player whose memory is kept has in sight (a replay). That player, watched later, then finds it as they saw it last
    /// (but for a look that followed the world meanwhile: without fog every view is live). Its owner and their allies always see it, so they
    /// count only until somebody who remembers it has lost sight of it: the one view then keeps what that player saw.
    /// </summary>
    private bool IsFollowedForOthers(UnitView view)
    {
        if (RememberFor == 0 || !view.Unit.IsStructure || view.Ghost || view.Seen)
            return false;
        var friendly = false;
        for (var players = RememberFor; players != 0; players &= players - 1)
        {
            var player = System.Numerics.BitOperations.TrailingZeroCount(players);
            if (!World.IsVisibleTo(player, view.Unit))
                continue;
            if (view.Unit.Owner != player && !World.SharesVision(view.Unit.Owner, player))
                return true;
            friendly = true;
        }

        return friendly && InSightOfAllWhoRemember(view);
    }

    /// <summary>Whether nobody who remembers the building has lost sight of it (also when nobody remembers it).</summary>
    private bool InSightOfAllWhoRemember(UnitView view)
    {
        for (var players = view.SeenBy; players != 0; players &= players - 1)
        {
            if (!World.IsVisibleTo(System.Numerics.BitOperations.TrailingZeroCount(players), view.Unit))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Notes who has the building in sight now, for the player watched and those in <see cref="RememberFor"/>. It asks the simulation,
    /// not what is on screen: looking through another player's eyes (a replay) or with the fog option off teaches nobody which buildings
    /// there are (how a known one looks follows the world meanwhile, its views being live).
    /// </summary>
    private void Remember(UnitView view)
    {
        if (Fog == null || !view.Unit.IsStructure || view.Ghost)
            return;
        for (var players = (Fog.PlayerBit | RememberFor) & ~view.SeenBy; players != 0; players &= players - 1)
        {
            if (World.IsVisibleTo(System.Numerics.BitOperations.TrailingZeroCount(players), view.Unit))
                view.SeenBy |= players & -players;
        }
    }

    /// <summary>
    /// The memory of a replay's players after each tick: at its higher speeds a frame takes several, and what was in sight only between two
    /// frames would be remembered or not by the speed. Also in the world of a campaign that is not shown, there in a game too. In the one
    /// shown in a game (<see cref="RememberFor"/> 0) the frames are enough. A building placed since the last frame shown has its view, and
    /// with it a memory, from the next one on (<see cref="SyncViews"/>).
    /// </summary>
    private void RememberTick()
    {
        if (RememberFor == 0 && _presenting)
            return;
        foreach (var (id, view) in _views)
        {
            if (World.Find(id) == null)
                Forget(view);
            else
                Remember(view);
        }
    }

    /// <summary>Takes a building that no longer exists from the memory of who sees its place (its owner and their allies at once).</summary>
    private void Forget(UnitView view)
    {
        if (Fog == null)
            return;
        for (var players = view.SeenBy; players != 0; players &= players - 1)
        {
            if (World.IsVisibleTo(System.Numerics.BitOperations.TrailingZeroCount(players), view.Unit))
                view.SeenBy &= ~(players & -players);
        }
    }

    /// <summary>
    /// Fog of war for one view: other players' units are shown only while the local player sees them, buildings once
    /// seen stay as last known (frozen, not updated) until seen again. Returns whether to present the view live.
    /// Entities on the layer that is not shown (see <see cref="LayerView"/>) are hidden but still presented, as are buildings only
    /// another player of a replay sees (<see cref="IsFollowedForOthers"/>).
    /// </summary>
    private bool ApplyFog(UnitView view)
    {
        var onLayer = LayerView.Shows(view.Unit.Layer);
        if (Fog == null)
        {
            view.SetShown(onLayer, onItsLayer: true);
            return true;
        }

        var live = IsLive(view);
        var onItsLayer = live || (FogOfWar.Enabled && view.Seen && (view.Unit.IsStructure || view.Ghost));
        view.SetShown(onLayer && onItsLayer, onItsLayer);
        if (!live)
        {
            view.FogFrozen = true;
            if (IsFollowedForOthers(view))
                return true;
            if (!view.Seen || view.Placed)
                return false;
            view.Snap(); // seen only between two frames, or while the world was not shown: placed once, as it is now
            return true;
        }

        if (view.FogFrozen)
        {
            // Back in sight: jump to the current state (position, work animation) instead of interpolating from where it was
            // last seen.
            view.FogFrozen = false;
            view.Snap();
        }

        return true;
    }

    /// <summary>
    /// Whether a building that no longer exists stays as a ghost: while a player remembers it who has not seen its place since. Who sees
    /// the place (its owner and their allies at once) forgets it, whoever is watched and whether the fog is shown or not.
    /// </summary>
    private bool KeepAsGhost(UnitView view)
    {
        Forget(view);
        if (Fog == null || view.SeenBy == 0)
            return false;
        // A ghost kept meanwhile is replaced by a hand-over of its place too (a second one): the search runs when a structure got its view.
        // The one found may come into sight later, at once when its owner becomes an ally.
        if (!view.Ghost || _structureViewed)
            ForgetReplaced(view);
        else if (view.ReplacedBy is { } replacement)
        {
            if (World.Find(replacement.Id) == replacement)
                ForgetSeeing(view, replacement);
            else
                view.ReplacedBy = null; // gone too
        }
        if (view.SeenBy == 0)
            return false;
        if (view.Ghost)
            return true;
        view.BecomeGhost();
        var at = _ghosts.Count; // in the order of the ids, as the world's units (the minimap draws them in that order)
        while (at > 0 && _ghosts[at - 1].Unit.Id > view.Unit.Id)
            at--;
        _ghosts.Insert(at, view);
        return true;
    }

    /// <summary>
    /// A building given to another player by a script is a new one in its place (SimWorld.ScriptTransferUnit). Who sees that one, above
    /// all its new owner, forgets the old one at once and not with the next vision pass: until then both would be drawn, one in the other.
    /// The original keeps the object and changes its owner (Earth2150.exe 0x587F60, 0x42E010, 0x410030), so it never shows two.
    /// </summary>
    private void ForgetReplaced(UnitView view)
    {
        var units = World.Units;
        for (var i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (!unit.IsStructure || unit.Layer != view.Unit.Layer || unit.Position != view.Unit.Position)
                continue;
            view.ReplacedBy = unit;
            ForgetSeeing(view, unit);
        }
    }

    /// <summary>Takes a building from the memory of who sees the one that stands in its place now.</summary>
    private void ForgetSeeing(UnitView view, Unit replacement)
    {
        for (var players = view.SeenBy; players != 0; players &= players - 1)
        {
            if (World.IsVisibleTo(System.Numerics.BitOperations.TrailingZeroCount(players), replacement))
                view.SeenBy &= ~(players & -players);
        }
    }
}

/// <summary>Visual representation of one simulated unit.</summary>
public partial class UnitView : Node3D
{
    private readonly Node3D?[] _turrets = new Node3D?[4];
    // Mount yaw of each turret (UnitComposer.BaseYawMeta, set when the model is composed), read once.
    private readonly float[] _turretBaseYaw = new float[4];
    private readonly float[] _previousTurretYaw = new float[4];
    private readonly float[] _currentTurretYaw = new float[4];
    private Vector2 _previous, _current;
    private float _previousYaw, _currentYaw;
    private float _previousAir, _currentAir; // an aircraft's simulated height (cells)
    private SelectionRing? _selectionRing;
    private HealthBar? _healthBar;
    private float _shownRatio = float.NaN;
    private bool _barShown = true; // a new health bar is visible
    private bool _barOnItsOwn; // by the last update the bar would show without the selection or the pointer

    /// <summary>Vertical scale of the view (rising placeholder of a building under construction; 1 otherwise).</summary>
    public float HeightScale { get; private set; } = 1f;

    /// <summary>Sets <see cref="HeightScale"/> (the only writer of the view's scale).</summary>
    internal void SetHeightScale(float y)
    {
        if (y == HeightScale)
            return;
        HeightScale = y;
        Scale = new Vector3(1, y, 1);
        _modelTransformDirty = true;
    }
    private Vector3 _shownBarPosition = new(float.NaN, float.NaN, float.NaN);
    private bool _selected, _hovered, _hoveredEnemy;
    private (float Radius, float Top, Vector2 Centre, Vector2 Half)? _size;
    // Movement presentation (altitude, hover, tilt, bob) and MSH animation classes; see UnitMotion / UnitAnimator.
    private readonly Node3D? _model;

    /// <summary>The unit's model (composed unit, building, or construction site).</summary>
    public Node3D? Model => _model;
    private readonly UnitMotion? _motion;
    private readonly UnitAnimator? _animator;

    /// <summary>ED's containers on this model (mines, refineries, transporters), else null.</summary>
    public ContainerAnimator? Containers { get; }

    public Unit Unit { get; }

    /// <summary>The model is a construction site or placeholder (<see cref="SimulationView.ConstructionSiteMeta"/>, set at creation).</summary>
    public bool IsConstructionSite { get; }

    /// <summary>The blueprint and side colour the model was built with (a refit, take-over or repaint rebuilds it).</summary>
    public string BuiltType { get; } = "";
    public int BuiltColor { get; }

    /// <summary>The view that presents this unit (its <see cref="SimulationView.HealthBarsAllowed"/>).</summary>
    internal SimulationView? OwnerView { get; init; }

    /// <summary>Whether the view was presented at its place once or took it from the view it replaces (a new view stands at the origin until then).</summary>
    internal bool Placed { get; private set; }

    /// <summary>
    /// Fog of war: the players (bit per slot) who have had this building in sight at least once while it had this view and their memory
    /// was kept (the player watched and <see cref="SimulationView.RememberFor"/>); always 0 for a vehicle. How it looked last is kept
    /// once for all of them: the view is one.
    /// </summary>
    internal int SeenBy { get; set; }

    /// <summary>
    /// Fog of war: the player watched has seen this building at least once, so it stays shown as last known, on the minimap also with
    /// "Nebel des Krieges: Nur Minikarte".
    /// </summary>
    public bool Seen => OwnerView?.Fog is { } fog && (SeenBy & fog.PlayerBit) != 0;

    /// <summary>
    /// Fog of war: a building that no longer exists, shown to the players who remember it (<see cref="SeenBy"/>) until they see its
    /// place again.
    /// </summary>
    public bool Ghost { get; private set; }

    /// <summary>
    /// Fog of war: hidden from the player watched or shown as last known, so the view is not updated (unless another player of a replay
    /// sees a hidden building). A change on a laser-fence post counts in <see cref="SimulationView.FenceSightVersion"/>.
    /// </summary>
    internal bool FogFrozen
    {
        get => _fogFrozen;
        set
        {
            if (_fogFrozen == value)
                return;
            _fogFrozen = value;
            if (Unit.Stats.Works == WorksKind.LaserWall)
                OwnerView?.MarkFenceSightChanged();
        }
    }

    private bool _fogFrozen;

    /// <summary>
    /// Fog of war: the view is not presented in this frame and keeps what it showed last. Other than <see cref="FogFrozen"/> not set for a
    /// building that is kept up to date for another player of a replay. Ask <see cref="SimulationView.Follows"/>.
    /// </summary>
    internal bool KeptAsSeen { get; set; }

    /// <summary>The unit's owner when the view was presented last: a building taken over out of sight keeps it until it is seen again.</summary>
    internal int SeenOwner { get; private set; }

    /// <summary>The building that stands in the place of this one, which is gone (SimulationView.ForgetReplaced).</summary>
    internal Unit? ReplacedBy { get; set; }

    /// <summary>The unit's owner when it was last seen with the minimap's fog (SimulationView.OwnerOnMinimap).</summary>
    internal int MinimapOwner { get; set; }

    /// <summary>Whether the unit's electronics were out when the view was presented last (its sparks): the take-over is offered by it out of sight.</summary>
    internal bool SeenDisabled { get; private set; }

    /// <summary>
    /// Whether the unit was a construction site when the view was presented last, also one without a site model of its own, for which
    /// <see cref="IsConstructionSite"/> is false (such a building rises out of the ground): a site is not taken over.
    /// </summary>
    internal bool SeenUnderConstruction { get; private set; }

    /// <summary>Notes the state the view shows from now on, for as long as the building is out of sight afterwards.</summary>
    internal void NoteSeen()
    {
        SeenOwner = Unit.Owner;
        SeenDisabled = Unit.IsDisabled;
        SeenUnderConstruction = Unit.UnderConstruction;
    }

    public UnitView(Unit unit, Node3D model)
    {
        Unit = unit;
        NoteSeen();
        MinimapOwner = unit.Owner;
        AddChild(model);
        for (var i = 0; i < 4; i++)
        {
            _turrets[i] = model.GetNodeOrNull<Node3D>($"Turret{i + 1}");
            if (_turrets[i] is { } turret && turret.HasMeta(UnitComposer.BaseYawMeta))
                _turretBaseYaw[i] = (float)turret.GetMeta(UnitComposer.BaseYawMeta);
        }

        IsConstructionSite = model.HasMeta(SimulationView.ConstructionSiteMeta);
        BuiltType = unit.TypeId;
        BuiltColor = unit.ColorOwner;
        _model = model;
        _modelLocal = model.Transform;
        // Far model (FarModels): finished units and buildings with their own geometry; walls, bridges, fences and
        // construction sites change their meshes and keep the full model.
        if (!IsConstructionSite && !unit.UnderConstruction && unit.Stats.Works == WorksKind.None)
        {
            _detailMeshes = model.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false).OfType<MeshInstance3D>()
                .Where(m => m.Mesh != null && m.Visible).ToArray();
            _farKey = $"{unit.TypeId}|{GameAssets.ColorFrameOf(unit.ColorOwner)}";
        }

        _motion = new UnitMotion(unit, model);
        _animator = new UnitAnimator(unit, model);
        _panelTurnRate = !IsConstructionSite && SolarPanelPose.Has(unit) ? SolarPanelPose.TurnRateOf(unit.TypeId) : 0;
        Containers = ContainerAnimator.For(unit, model); // after the far model's meshes: the container is not one of them
    }

    /// <summary>A weapon of this unit fired this tick (plays its recoil animation).</summary>
    public void OnWeaponFired(int weaponIndex, float after = 0f) => _animator?.OnWeaponFired(weaponIndex, after);

    public UnitView() => Unit = null!; // required by Godot for script instancing

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value)
                return;
            _selected = value;
            UpdateRing();
            MarkHealthBar();
        }
    }

    /// <summary>
    /// The building is gone, and this view stays as it was seen last (<see cref="Ghost"/>). It is no longer selected. It keeps the pointer's
    /// mark and its health bar, whether it was in sight or not, or the pointer resting on it would tell (<see cref="MarkHealthBar"/>); the
    /// selection controller unmarks it once the pointer leaves it.
    /// </summary>
    internal void BecomeGhost()
    {
        if (Ghost)
            return;
        Ghost = true;
        Selected = false;
    }

    /// <summary>
    /// The health bar after a change of the selection or the pointer. One of a building out of sight stays as drawn last, or goes with the
    /// mark it was shown for; none appears: it would tell the building's state now.
    /// </summary>
    private void MarkHealthBar()
    {
        if (!Ghost && !FogFrozen)
        {
            UpdateHealthBar();
            return;
        }

        if (_selected || _hovered || _barOnItsOwn || _healthBar == null)
            return;
        _barShown = false;
        _healthBar.Visible = false;
    }

    /// <summary>Whether a health bar is drawn over the unit (QA).</summary>
    internal bool HealthBarShown => _healthBar != null && _barShown;

    private bool _leader;

    /// <summary>The unit leads its platoon: while selected, its ring gets a second ring outside (the original draws its leader apart too).</summary>
    public bool Leader
    {
        get => _leader;
        set
        {
            if (_leader == value)
                return;
            _leader = value;
            UpdateRing();
        }
    }

    /// <summary>The mouse is over this unit (see SelectionController): faint ring and health bar.</summary>
    public bool Hovered => _hovered;

    public void SetHovered(bool hovered, bool enemy = false)
    {
        if (_hovered == hovered && _hoveredEnemy == enemy)
            return;
        _hovered = hovered;
        _hoveredEnemy = enemy;
        UpdateRing();
        MarkHealthBar();
    }

    /// <summary>The distance in one tick (cells) from which a change of position is a jump, not movement.</summary>
    private const float JumpCells = 3f;

    private static bool IsJump(Vector2 from, Vector2 to) => (to - from).LengthSquared() > JumpCells * JumpCells;

    // An earlier tick of this frame set the unit down elsewhere: Present compares only the states around the last tick.
    private bool _jumped;

    /// <summary>
    /// Right before every tick: the unit's state now is where the frame interpolates from if no other tick follows in it. It is
    /// read from the unit, not taken from the last frame: a frame may run several ticks (a slow PC, a replay at 8x), and the view
    /// shows the way of the last one only. A view kept as seen is not read: it is snapped before it is shown again, by whichever
    /// way (SimulationView._Process, CatchUp), so nothing read here would be used.
    /// </summary>
    public void StorePrevious()
    {
        if (KeptAsSeen)
            return;
        var last = _current; // the state before the tick before this one, or as presented last when this is the frame's first tick
        ReadPose();
        _jumped |= IsJump(last, _current);
        KeepAsPrevious();
    }

    private void KeepAsPrevious()
    {
        _previous = _current;
        _previousYaw = _currentYaw;
        _previousAir = _currentAir;
        Array.Copy(_currentTurretYaw, _previousTurretYaw, 4);
    }

    /// <summary>
    /// Jumps to the unit's current state instead of interpolating from where it was last presented. With
    /// <paramref name="settleWork"/> (a new view, a load, back in sight, a world shown again) its work state machine and its
    /// gait, not updated while the unit was not presented (UpdateWork and Update run in Present), are set as they are now too:
    /// looping its work range if the unit still works, its legs at rest unless it is in a step (driving, or turning on the spot
    /// for one; a unit that waits for a cell or lies disabled stands). A presented unit that only jumps (a teleport) keeps its
    /// machine, so its start and end ranges play out. Either way its motion starts over (height, tilt, speed), also on a
    /// pause: a teleport is no movement.
    /// </summary>
    public void Snap(bool settleWork = true)
    {
        Read();
        KeepAsPrevious();
        _jumped = false;
        _motion?.Restart();
        if (settleWork && OwnerView != null)
        {
            _animator?.SettleWork(WorkNow(OwnerView.World.Tick));
            _animator?.SettleGait(Unit is { StepActive: true, IsDisabled: false });
        }
    }

    /// <summary>
    /// The kind of work the unit does at this tick (UnitAnimator.UpdateWork): a builder that worked within the last few
    /// ticks (not its crane at a building, wall or bridge, which the simulation times: UnitAnimator.ShowBuildArm), and a harvester digging at its ore cell on the ground, by the simulation's own digging condition
    /// (SimWorld.Economy: the AutoHarvest and Order gate of UpdateHarvester, HarvestState.Loading of a Dig-mode harvester):
    /// the original lands its air harvesters to dig (docs/roadmap/simulation.md, "Landen"), which the port does not do yet
    /// (issue #109).
    /// </summary>
    private UnitOrder WorkNow(int tick) =>
        Unit is { Stats.Harvest.Mode: HarvestMode.Dig, AutoHarvest: true, Order: UnitOrder.Harvest or UnitOrder.Idle,
            Harvest: HarvestState.Loading, IsAirborne: false }
            ? UnitOrder.Harvest
            : tick - Unit.LastWorkTick is >= 0 and <= 3 && !(Unit.LastWorkKind == UnitOrder.Build && Unit.Stats.HasBuildArm)
                ? Unit.LastWorkKind
                : UnitOrder.Idle;

    /// <summary>
    /// Presents the unit for this frame. With a camera <see cref="PresentContext.Frustum"/>, views off screen skip their
    /// transform writes (unless their node is still on screen and has to be moved away) and model poses; at far zoom
    /// poses are staggered (see <see cref="ShowsDetail"/>).
    /// </summary>
    internal void Present(float alpha, Func<float, float, float> height, Func<float, float, float>? water, in PresentContext context)
    {
        Read();
        _movedAfterPresent = false;
        // A unit set down elsewhere (a teleporter, a lift, a move out of a crowded cell) appears there; it does not slide across the
        // map. Steps and flight never come near this far in one tick. After a jump in an earlier tick of the frame it may have moved on.
        var jumpedLast = IsJump(_previous, _current);
        var jumped = jumpedLast || _jumped;
        _jumped = false;
        var p = jumpedLast ? _current : _previous.Lerp(_current, alpha);
        var yaw = Mathf.LerpAngle(_previousYaw, _currentYaw, alpha);
        var position = new Vector3(p.X, height(p.X, p.Y), p.Y);
        // ---- movement presentation + model animation (UnitMotion, UnitAnimator) ----
        var modelTransform = Transform3D.Identity;
        var posesModel = false;
        if (_motion != null && _animator != null && _model != null)
        {
            if (jumped)
                _motion.Restart(); // a jump is no speed, nor a climb
            float? airHeight = Unit.HasAirHeight ? Mathf.Lerp(jumpedLast ? _currentAir : _previousAir, _currentAir, alpha) : null;
            (position, modelTransform) = _motion.Update(context.Delta, p, yaw, height, water, _animator.BodyOffset, Unit.AirBand, Unit.IsGrounded, airHeight,
                landing: Unit.AirPhase is not (AirPhase.Flying or AirPhase.Low));
            posesModel = _motion.Kind != MovementKind.Structure;
            _animator.Update(context.Delta, _motion.Speed, _motion.YawRate);
            if (!_animator.ShowBuildArm(Unit, alpha))
                _animator.UpdateWork(context.Delta, WorkNow(context.Tick));
        }

        // A building stands at the level of its ground (SimWorld.SiteGround), also while a site is still levelling it, as the
        // original sets its height to the level at once; without one (never levelled) on the ground under its centre.
        if (Unit.IsStructure && Unit.GroundLevel != Earth2150.Simulation.SimWorld.NoGroundLevel)
            position.Y = Unit.GroundLevel / 256f;
        // ---- end movement presentation ----

        SetFarModel(context.FarModels);
        var onScreen = context.Frustum == null || InFrustum(context.Frustum, position);
        var entering = onScreen && !_wasOnScreen;
        _wasOnScreen = onScreen;
        // Entering the screen (or the first frame) always poses the model at once.
        ShowsDetail = onScreen && (context.DetailStep <= 1 || entering || !_posed || (context.Frame + Unit.Id) % context.DetailStep == 0);
        _posed |= ShowsDetail;
        if (ShowsDetail)
            Containers?.Update(context.Tick);

        // Transforms are only written when they change (every write re-propagates the transform through the model's
        // node tree, and most entities stand still) and, off screen, only to move a node that is still on screen away.
        if (onScreen || float.IsNaN(_shownPosition.X) || InFrustum(context.Frustum!, _shownPosition))
        {
            if (position != _shownPosition)
            {
                Position = position;
                Placed = true;
                _shownPosition = position;
                _nodePosition = position;
                _modelTransformDirty = true;
            }

            if (yaw != _shownYaw)
            {
                Rotation = new Vector3(0, yaw, 0);
                _shownYaw = yaw;
                _nodeYaw = yaw;
                _modelTransformDirty = true;
            }
        }

        if (posesModel && ShowsDetail && (!_modelShown || modelTransform != _shownModel))
        {
            _model!.Transform = modelTransform;
            _shownModel = modelTransform;
            _modelShown = true;
            _modelLocal = modelTransform;
            _modelTransformDirty = true;
        }

        _presentedFrame = context.Frame;

        for (var i = 0; i < 4; i++)
        {
            if (_turrets[i] is not { } turret)
                continue;
            var turretYaw = _turretBaseYaw[i] + Mathf.LerpAngle(_previousTurretYaw[i], _currentTurretYaw[i], alpha);
            if (turretYaw == _shownTurretYaw[i] || !ShowsDetail || _farShown)
                continue;
            turret.Rotation = new Vector3(0, turretYaw, 0);
            _shownTurretYaw[i] = turretYaw;
        }

        UpdateHealthBar();
    }

    /// <summary>
    /// Whether the model's pose (tilt and bob, turrets, mesh animation) is updated this frame: the view is on screen and,
    /// at far zoom, it is this unit's turn (see <see cref="SimulationView.ReducedDetailHeight"/>). Set every frame by
    /// the simulation view before <see cref="Present"/>.
    /// </summary>
    public bool ShowsDetail { get; private set; } = true;

    /// <summary>Margin (cells) around a view's position for the on-screen test (models, aircraft altitude).</summary>
    private const float ScreenMargin = 8f;

    private static bool InFrustum(Plane[] frustum, Vector3 point)
    {
        foreach (var plane in frustum)
        {
            if (plane.DistanceTo(point) > ScreenMargin)
                return false;
        }

        return true;
    }

    private bool _shown = true; // Node3D.Visible, mirrored (only SimulationView.ApplyFog changes it)

    /// <summary>Whether the view would be shown if its layer were in view (the fog of war and radar only; SimulationView.IsShownOnItsLayer).</summary>
    internal bool ShownOnItsLayer { get; private set; } = true;

    /// <summary>
    /// Shows or hides the view (fog of war, layer) without asking the engine for the current state. <paramref name="onItsLayer"/> is the
    /// answer without the layer in view; its changes count in SimulationView.ShownVersion.
    /// </summary>
    internal void SetShown(bool shown, bool onItsLayer)
    {
        if (ShownOnItsLayer != onItsLayer)
        {
            ShownOnItsLayer = onItsLayer;
            OwnerView?.MarkShownChanged();
        }

        if (_shown == shown)
            return;
        _shown = shown;
        Visible = shown;
    }

    private bool _wasOnScreen, _posed;

    // ---- far model (see FarModels) ----
    private readonly string? _farKey;
    private readonly MeshInstance3D[]? _detailMeshes;
    private MeshInstance3D? _far;
    private bool _farShown, _farUnavailable;
    private bool[]? _detailNotified; // transform notifications of the parts before far mode turned them off

    /// <summary>The view draws its merged far model instead of the full model (turrets and animated parts are not posed).</summary>
    public bool ShowsFarModel => _farShown;

    /// <summary>Switches between the full model and the merged far model (built on first use, see <see cref="FarModels"/>).</summary>
    internal void SetFarModel(bool far)
    {
        if (far == _farShown || _model == null || _detailMeshes == null || far && _farUnavailable)
            return;
        if (far && _far == null)
        {
            var mesh = FarModels.Get(_farKey!, _model, _detailMeshes, out var pending);
            if (mesh == null)
            {
                _farUnavailable = !pending;
                return;
            }

            // A child of the model: it follows the model's pose (tilt, altitude) and its tunnel render layer. It exists only
            // while shown: a hidden instance would still be moved with the unit every frame. Made while a shadow generator hides
            // the vehicle, it is see-through from the start: StealthPresenter sets the parts the view has when that begins and ends.
            _far = new MeshInstance3D { Name = "FarModel", Mesh = mesh, Visible = false, Transparency = CloakTransparency };
            if (IsInstanceValid(_detailMeshes[0]))
                _far.Layers = _detailMeshes[0].Layers;
            _model.AddChild(_far);
        }

        _farShown = far;
        _detailNotified ??= new bool[_detailMeshes.Length];
        for (var i = 0; i < _detailMeshes.Length; i++)
        {
            var mesh = _detailMeshes[i];
            if (!IsInstanceValid(mesh))
                continue;
            mesh.Visible = !far;
            // Hidden parts skip the renderer's transform updates while the unit moves; back in view, the current
            // transform is pushed once.
            if (far)
            {
                _detailNotified[i] = mesh.IsTransformNotificationEnabled();
                mesh.SetNotifyTransform(false);
            }
            else if (_detailNotified[i])
            {
                mesh.SetNotifyTransform(true);
                mesh.Transform = mesh.Transform;
            }
        }

        if (far)
        {
            _far!.Visible = true;
        }
        else
        {
            _posed = false; // pose the full model at once
            if (_far != null && IsInstanceValid(_far))
                _far.QueueFree();
            _far = null;
        }
    }

    /// <summary>Whether the view passed the on-screen test this frame.</summary>
    public bool OnScreen => _wasOnScreen;

    private bool _movedAfterPresent;

    /// <summary>
    /// The view was moved after <see cref="Present"/> this frame (<see cref="OffsetPosition"/>), so <see cref="OnScreen"/>, tested on
    /// the simulation position, does not tell where it is drawn.
    /// </summary>
    internal bool MovedAfterPresent => _movedAfterPresent;

    // Last transforms written by Present (NaN: nothing written yet, or changed by someone else since).
    private Vector3 _shownPosition = new(float.NaN, float.NaN, float.NaN);
    private float _shownYaw = float.NaN;
    private readonly float[] _shownTurretYaw = [float.NaN, float.NaN, float.NaN, float.NaN];
    private Transform3D _shownModel;
    private bool _modelShown;

    // The transforms the view's and the model's nodes hold, mirrored where they are written, so the unit lights can be
    // drawn where the model is without asking the engine (UnitLights, issue #22). Every writer of Position, Rotation and
    // Scale of a view, and of its model's Transform, goes through Present, OffsetPosition, SetYaw, SetHeightScale or TakePlace.
    private Vector3 _nodePosition;
    private float _nodeYaw;
    private Transform3D _modelLocal = Transform3D.Identity;
    private int _presentedFrame = -1;
    private Transform3D _modelTransform;
    private bool _modelTransformDirty = true;

    /// <summary>
    /// The model's transform in the simulation view's space, as its nodes hold it now: the view's position, heading and
    /// height scale, then the model's pose. Composed again only after one of them was written (standing units and
    /// buildings keep theirs).
    /// </summary>
    internal Transform3D ModelTransform
    {
        get
        {
            if (_modelTransformDirty)
            {
                _modelTransform = TransformMath.Multiply(TransformMath.YawScaled(_nodePosition, _nodeYaw, HeightScale), _modelLocal);
                _modelTransformDirty = false;
            }

            return _modelTransform;
        }
    }

    /// <summary>
    /// The transparency <see cref="StealthPresenter"/> gives the view's geometry (0 = opaque); <see cref="Atmosphere.UnitLights"/>
    /// dims the view's flares and beams by it, and a far model made meanwhile takes it over (<see cref="SetFarModel"/>).
    /// </summary>
    internal float CloakTransparency { get; set; }

    /// <summary>The view was presented in frame <paramref name="frame"/> (<see cref="SimulationView.PresentFrame"/>) and is shown.</summary>
    internal bool PresentedIn(int frame) => _presentedFrame == frame && _shown;

    /// <summary>
    /// Stands a new view where the one it replaces stands. <see cref="Present"/> places it anew, but a building that gets out of sight
    /// before its first frame (a world shown again, whose next tick ends the sight) is not presented: it stays here as last seen.
    /// </summary>
    internal void TakePlace(UnitView replaced)
    {
        if (!replaced.Placed)
            return;
        Position = _nodePosition = replaced._nodePosition;
        _nodeYaw = replaced._nodeYaw;
        Rotation = new Vector3(0, _nodeYaw, 0);
        _modelTransformDirty = true;
        Placed = true;
    }

    /// <summary>Moves the view by <paramref name="offset"/> after <see cref="Present"/> (e.g. riding a tunnel lift).</summary>
    public void OffsetPosition(Vector3 offset)
    {
        Position += offset;
        _movedAfterPresent = true;
        _nodePosition += offset;
        _modelTransformDirty = true;
        _shownPosition = new Vector3(float.NaN, float.NaN, float.NaN); // written again next frame
    }

    /// <summary>Turns the view to <paramref name="yaw"/> after <see cref="Present"/> (the campaign transporter).</summary>
    public void SetYaw(float yaw)
    {
        Rotation = new Vector3(0, yaw, 0);
        _nodeYaw = yaw;
        _modelTransformDirty = true;
        _shownYaw = float.NaN; // written again next frame
    }

    /// <summary>Reads the unit's state for a frame: its pose, and the fold of an LC solar cell's panel.</summary>
    private void Read()
    {
        var panelFrame = ReadPose();
        if (panelFrame >= 0)
            _animator?.HoldPanel(panelFrame);
    }

    /// <summary>
    /// Reads what the view interpolates: position, heading and turrets. Runs before every tick for every view not kept as seen (StorePrevious), so it writes
    /// nothing to the model and allocates nothing. Returns the frame of an LC solar cell's panel, -1 for other units.
    /// </summary>
    private int ReadPose()
    {
        _current = new Vector2(Unit.Position.X.ToFloat(), Unit.Position.Y.ToFloat());
        // Game heading turns from +X towards +Y (Godot +Z), i.e. clockwise seen from above: negative Godot yaw.
        _currentYaw = -BinaryAngle.ToRadians(Unit.Heading);
        _currentAir = Unit.AirHeight / 256f;
        var weapons = Unit.Weapons;
        for (var i = 0; i < weapons.Count; i++) // by index: a foreach over the interface allocates its enumerator
        {
            var weapon = weapons[i];
            var slot = weapon.Stats.Slot;
            if (slot is >= 0 and < 4)
                _currentTurretYaw[slot] = -BinaryAngle.ToRadians(weapon.TurretYaw);
        }

        // An LC solar cell's panel follows the game's clock: folded at night, turned to the sun and unfolded by day.
        if (_panelTurnRate <= 0 || OwnerView?.World is not { } world || _animator?.PanelLastFrame() is not (>= 0 and var last))
            return -1;
        var (yaw, frame) = SolarPanelPose.Of(world, Unit, last, _panelTurnRate);
        _currentTurretYaw[0] = -BinaryAngle.ToRadians(yaw);
        return frame;
    }

    /// <summary>An LC solar cell: how fast its panel turns (<see cref="SolarPanelPose.TurnRateOf"/>), 0 for other units; set at creation.</summary>
    private readonly int _panelTurnRate;

    /// <summary>Draws the unit's state now: for a view presented live.</summary>
    private void UpdateHealthBar()
    {
        if (Ghost)
            return; // the unit is destroyed: its hit points would tell so
        var ratio = Unit.MaxHp > 0 ? (float)Unit.Hp / Unit.MaxHp : 1f; // a veteran's maximum includes its experience bonus
        // Wall and bridge sites grow their health as they are built; a bar on each of them would only clutter the line.
        var onlySelected = Unit.UnderConstruction && Unit.Stats.Works is WorksKind.Wall or WorksKind.Bridge;
        // Shown when useful (Menu.GameSettings.HealthBars): selected or hovered, by default also when damaged.
        _barOnItsOwn = !onlySelected && Menu.GameSettings.HealthBars switch
        {
            Menu.HealthBarMode.Always => true,
            Menu.HealthBarMode.Selected => false,
            // shield down, heated or disabled count as damaged
            _ => ratio < 0.999f || (OwnerView != null ? HealthBar.HasStatus(OwnerView.World, Unit) : Unit.Shield < Unit.MaxShield || Unit.IsDisabled),
        };
        var show = _selected || (_hovered && !onlySelected) || _barOnItsOwn;
        if (OwnerView != null && !OwnerView.HealthBarsAllowed())
            show = false;
        if (show && _healthBar == null)
        {
            _healthBar = new HealthBar { Name = "HealthBar" };
            AddChild(_healthBar);
            _healthBar.UnitRadius = Size().Radius;
        }

        if (_healthBar == null)
            return;
        if (_barShown != show)
        {
            _barShown = show;
            _healthBar.Visible = show;
        }

        if (!show)
            return;
        if (ratio != _shownRatio)
        {
            _shownRatio = ratio;
            _healthBar.Ratio = ratio;
        }

        _healthBar.ShowStatus(Unit, OwnerView?.World); // shield, laser heat, disabled electronics

        // Above the model's top, following its altitude and tilt (aircraft, hover units).
        var model = _modelShown ? _shownModel : _model?.Transform ?? Transform3D.Identity; // the pose this view wrote last
        var (_, top, centre, _) = Size();
        var barPosition = model * new Vector3(centre.X, top, centre.Y);
        if (barPosition != _shownBarPosition)
        {
            _healthBar.Position = barPosition;
            _shownBarPosition = barPosition;
        }

        UnitOverlayScale.Sync(this);
    }

    private static readonly Color SelectedColor = new(0.25f, 0.95f, 0.35f);
    private static readonly Color HoverEnemyColor = new(1f, 0.32f, 0.26f, 0.6f);

    /// <summary>
    /// Footprint radius, top, ground centre and half sides of the model (measured once, for the ring, the health bar and
    /// the pick point). A building's centre and half sides take in all its cells as well, so its frame covers the whole
    /// building, also where the model is narrower than its cells.
    /// </summary>
    private (float Radius, float Top, Vector2 Centre, Vector2 Half) Size()
    {
        if (_size is { } known)
            return known;
        (float Radius, float Top, Vector2 Centre, Vector2 Half) size =
            _model switch
            {
                null => (0.5f, 1f, Vector2.Zero, new Vector2(0.5f, 0.5f)),
                ScaffoldModel site => site.Size, // not the dome's pose of the moment
                _ => SelectionRing.Measure(_model, Unit.IsStructure),
            };
        if (Unit.IsStructure && CellBounds() is { } cells)
        {
            var frame = new Rect2(size.Centre - size.Half, size.Half * 2f).Merge(cells);
            size.Centre = frame.GetCenter();
            size.Half = frame.Size * 0.5f;
        }

        _size = size;
        return size;
    }

    /// <summary>A building's cells in the view's own space (x, z); the origin is the middle of the anchor cell.</summary>
    private Rect2? CellBounds()
    {
        var cells = Unit.Footprint;
        // The inverse of the view's yaw (Read): buildings stand in quarter turns, so the cells stay squares along the axes.
        var turn = new Basis(Vector3.Up, BinaryAngle.ToRadians(Unit.Heading));
        float originX = Unit.Position.X.ToFloat(), originY = Unit.Position.Y.ToFloat();
        Rect2? bounds = null;
        for (var i = 0; i < cells.Count; i++)
        {
            var middle = turn * new Vector3(cells[i].X + 0.5f - originX, 0f, cells[i].Y + 0.5f - originY);
            var cell = new Rect2(middle.X - 0.5f, middle.Z - 0.5f, 1f, 1f);
            bounds = bounds is { } b ? b.Merge(cell) : cell;
        }

        return bounds;
    }

    /// <summary>Where the view is aimed at on screen (box selection, the pick disc): above the middle of a building's frame.</summary>
    internal Vector3 PickPoint
    {
        get
        {
            if (!Unit.IsStructure)
                return GlobalPosition + Vector3.Up * 0.4f;
            var centre = Size().Centre;
            return ToGlobal(new Vector3(centre.X, 0f, centre.Y)) + Vector3.Up * 0.4f;
        }
    }

    // The model's meshes for picking (not effects, overlays or the far model), collected once; shown or not is checked
    // when picking (far mode hides them, a construction site shows its parts as it is built).
    private MeshInstance3D[]? _pickMeshes;

    // Triangles of each mesh in its own space (Mesh.GetFaces), shared by the views of a type.
    private static readonly Dictionary<ulong, Vector3[]> Faces = new();

    private MeshInstance3D[] PickMeshes(Node3D model)
    {
        if (_pickMeshes != null)
            return _pickMeshes;
        var meshes = new List<MeshInstance3D>();
        CollectPickMeshes(model, meshes);
        return _pickMeshes = meshes.ToArray();
    }

    private void CollectPickMeshes(Node node, List<MeshInstance3D> into)
    {
        foreach (var child in node.GetChildren())
        {
            if (child == _far || child is HealthBar or SelectionRing or Earth2150.Effects.EffectInstance)
                continue;
            if (child is MeshInstance3D { Mesh: not null } mesh)
                into.Add(mesh);
            CollectPickMeshes(child, into);
        }
    }

    private static Vector3[] FacesOf(Mesh mesh)
    {
        var key = mesh.GetInstanceId();
        if (Faces.TryGetValue(key, out var faces))
            return faces;
        if (Faces.Count > 1024)
            Faces.Clear();
        return Faces[key] = mesh.GetFaces();
    }

    /// <summary>
    /// How far along a world ray (<paramref name="origin"/>, <paramref name="direction"/> of length 1) it first meets a
    /// building's model: the triangles of its shown meshes (the merged far model while that is shown), so the building
    /// is picked where it is drawn and a neighbour's model reaches over its cells only where it covers them on screen.
    /// Without a model, the frame's box: the cells and the model's bounds up to the model's top. Null when the ray
    /// misses. The distance is in world units also on a scaled view (a rising placeholder): the ray keeps its parameter
    /// through the inverse transforms.
    /// </summary>
    internal float? ModelHit(Vector3 origin, Vector3 direction)
    {
        var (_, top, centre, half) = Size();
        var inverse = GlobalTransform.AffineInverse();
        var from = inverse * origin;
        var along = inverse.Basis * direction;
        if (_model == null)
            return RayEnter(new Aabb(new Vector3(centre.X - half.X, -0.2f, centre.Y - half.Y), new Vector3(half.X * 2f, top + 0.2f, half.Y * 2f)), from, along);
        // A column over the frame first, open upwards (turrets and masts may stand higher than the measured top):
        // most buildings are missed there.
        if (RayEnter(new Aabb(new Vector3(centre.X - half.X - 0.5f, -2f, centre.Y - half.Y - 0.5f), new Vector3(half.X * 2f + 1f, 64f, half.Y * 2f + 1f)), from, along) == null)
            return null;
        float? nearest = null;
        if (_farShown && _far != null)
        {
            MeshHit(_far, origin, direction, ref nearest);
            return nearest;
        }

        foreach (var mesh in PickMeshes(_model))
        {
            if (IsInstanceValid(mesh) && mesh.IsVisibleInTree())
                MeshHit(mesh, origin, direction, ref nearest);
        }

        return nearest;
    }

    /// <summary>Lowers <paramref name="nearest"/> to where a world ray meets a mesh's triangles, if it does sooner.</summary>
    private static void MeshHit(MeshInstance3D instance, Vector3 origin, Vector3 direction, ref float? nearest)
    {
        if (instance.Mesh is not { } mesh)
            return;
        var inverse = instance.GlobalTransform.AffineInverse();
        var from = inverse * origin;
        var along = inverse.Basis * direction;
        if (RayEnter(instance.GetAabb(), from, along) is not { } enter || nearest is { } n && enter >= n)
            return;
        var faces = FacesOf(mesh);
        for (var i = 0; i + 2 < faces.Length; i += 3)
        {
            if (RayTriangle(from, along, faces[i], faces[i + 1], faces[i + 2]) is { } t && (nearest is not { } m || t < m))
                nearest = t;
        }
    }

    /// <summary>The ray's parameter where it meets a triangle from either side (Möller–Trumbore), or null.</summary>
    private static float? RayTriangle(Vector3 from, Vector3 along, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 e1 = b - a, e2 = c - a;
        var p = along.Cross(e2);
        var det = e1.Dot(p);
        if (Mathf.Abs(det) < 1e-12f)
            return null;
        var inverse = 1f / det;
        var s = from - a;
        var u = s.Dot(p) * inverse;
        if (u < 0f || u > 1f)
            return null;
        var q = s.Cross(e1);
        var v = along.Dot(q) * inverse;
        if (v < 0f || u + v > 1f)
            return null;
        var t = e2.Dot(q) * inverse;
        return t >= 0f ? t : null;
    }

    /// <summary>
    /// The middle of the highest roughly level triangle of a building's shown meshes, in world space (QA: a click there
    /// picks the building, whatever lies behind it on the ground). Null without one.
    /// </summary>
    internal Vector3? TopPoint()
    {
        if (_model == null)
            return null;
        Vector3? best = null;
        foreach (var mesh in PickMeshes(_model))
        {
            if (!IsInstanceValid(mesh) || !mesh.IsVisibleInTree() || mesh.Mesh is not { } resource)
                continue;
            var faces = FacesOf(resource);
            var transform = mesh.GlobalTransform;
            for (var i = 0; i + 2 < faces.Length; i += 3)
            {
                Vector3 a = transform * faces[i], b = transform * faces[i + 1], c = transform * faces[i + 2];
                var normal = (b - a).Cross(c - a);
                if (normal.LengthSquared() < 1e-6f || Mathf.Abs(normal.Normalized().Y) < 0.5f)
                    continue; // tiny or steep: seen nearly edge-on from above
                var middle = (a + b + c) / 3f;
                if (best is not { } top || middle.Y > top.Y)
                    best = middle;
            }
        }

        return best;
    }

    /// <summary>
    /// The ray's parameter where it enters a box (0 when it starts inside), or null when it misses. A slab test: the ray
    /// is inside the box between the latest entry and the earliest exit over the three axes.
    /// </summary>
    private static float? RayEnter(in Aabb box, Vector3 from, Vector3 along)
    {
        Vector3 min = box.Position, max = box.End;
        float enter = 0f, leave = float.MaxValue;
        for (var axis = 0; axis < 3; axis++)
        {
            if (Mathf.Abs(along[axis]) < 1e-6f)
            {
                if (from[axis] < min[axis] || from[axis] > max[axis])
                    return null;
                continue;
            }

            float near = (min[axis] - from[axis]) / along[axis], far = (max[axis] - from[axis]) / along[axis];
            if (near > far)
                (near, far) = (far, near);
            enter = Mathf.Max(enter, near);
            leave = Mathf.Min(leave, far);
            if (enter > leave)
                return null;
        }

        return enter;
    }

    /// <summary>Ground ring (a frame with rounded corners around a building): full when selected, faint while hovered (red over enemies).</summary>
    private void UpdateRing()
    {
        var show = _selected || _hovered;
        var color = _selected ? SelectedColor : _hoveredEnemy ? HoverEnemyColor : SelectedColor with { A = 0.45f };
        // Buildings on the surface: the frame lies on the ground as drawn (issue #60). Bridge pieces stand on their deck
        // above the ground and the water, and underground the tunnel floor is flat: they keep the ring.
        if (Unit.IsStructure && Unit.Layer == SimWorld.SurfaceLayer && Unit.Stats.Works != WorksKind.Bridge && OwnerView?.Frames is { } frames)
        {
            if (show)
                frames.Show(this, color);
            else
                frames.Hide(this);
            return;
        }

        if (show && _selectionRing == null)
        {
            var (radius, _, centre, half) = Size();
            _selectionRing = new SelectionRing { Name = "SelectionRing", Position = new Vector3(centre.X, 0.03f, centre.Y) };
            AddChild(_selectionRing);
            if (Unit.IsStructure)
                _selectionRing.Box = half;
            else
                _selectionRing.Radius = radius;
            _selectionRing.Structure = Unit.IsStructure;
        }

        if (_selectionRing == null)
            return;
        _selectionRing.Visible = show;
        _selectionRing.Leader = _selected && _leader;
        _selectionRing.Color = color;
    }

    /// <summary>Middle (the view's own x, z) and half sides of a building's frame, its gap to the bounds included.</summary>
    internal (Vector2 Centre, Vector2 Half) FrameBox()
    {
        var (_, _, centre, half) = Size();
        return (centre, SelectionRing.BoxHalf(half));
    }
}

/// <summary>Per-frame inputs of a unit view's presentation (see <see cref="UnitView.Present"/>).</summary>
/// <param name="Frustum">Camera frustum planes for the on-screen test, or null to treat every view as on screen.</param>
/// <param name="DetailStep">Frames between model poses (1 = every frame).</param>
/// <param name="Frame">Frame counter (staggers the poses between units).</param>
/// <param name="Delta">Game seconds the world advanced in this frame (<see cref="SimulationView.FrameSeconds"/>; 0 on a pause).</param>
/// <param name="FarModels">Views draw their merged far models (see <see cref="SimulationView.FarModelHeight"/>).</param>
internal readonly record struct PresentContext(Plane[]? Frustum, int DetailStep, int Frame, float Delta, bool FarModels = false, int Tick = 0);
