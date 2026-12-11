using Earth2150.Formats.Mis;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;

namespace Earth2150.Mission.Campaigns;

/// <summary>What <see cref="CampaignWorldLink.Create"/> needs to start the home base world next to a campaign mission.</summary>
public sealed class CampaignWorldSetup
{
    /// <summary>
    /// The mission world (world 0) and its runtime (null: a level without a script). A null world runs the home base on
    /// its own: the campaign between missions, where the player lives in the base and picks the next mission on the globe.
    /// </summary>
    public SimWorld? Mission { get; init; }
    public MissionRuntime? MissionRuntime { get; init; }

    /// <summary>The home base level, freshly loaded (its own units and buildings are replaced by a carried snapshot).</summary>
    public required SimWorld Base { get; init; }
    public required MisFile BaseMission { get; init; }
    public required string BaseLevel { get; init; }
    /// <summary>LoadBase world number of the home base: 1 UCS, 2 ED, 3 LC.</summary>
    public required int BaseWorldNumber { get; init; }

    public required GameFileSystem Files { get; init; }
    public MissionCatalog? Catalog { get; init; }
    public ParDatabase? Rules { get; init; }
    public LanguageFile? Language { get; init; }
    public Action<string>? Log { get; init; }

    /// <summary>Campaign script name (picks the campaign's own base script).</summary>
    public required string Campaign { get; init; }
    public required int LocalPlayer { get; init; }
    public int Difficulty { get; init; } = 1;
    /// <summary>What the campaign's players carry (research, its permissions, script data, money in orbit).</summary>
    public CampaignCarryOver? CarryOver { get; init; }
    /// <summary>The base world at the end of the previous mission, or null to start it from the level.</summary>
    public CampaignBaseWorldState? State { get; init; }

    /// <summary>
    /// The mission's transporter distance from this base (RegisterMission's dist1..3; 60 for the first ED mission, 360 for
    /// the last ones). A unit transporter (speed 10) needs as many seconds, a resource transporter (speed 20) half [M].
    /// </summary>
    public int FlightDistance { get; init; } = 60;

    /// <summary>
    /// How units travel between the worlds: the original's one transporter per player (<see cref="TransportMode.Original"/>,
    /// <see cref="TransporterRoutes"/>) or the port's transporter per flight (<see cref="TransportMode.Auto"/>). Fixed for a
    /// game: saves and replays carry it.
    /// </summary>
    public TransportMode TransportMode { get; init; } = TransportMode.Auto;
}

/// <summary>A unit of the campaign's other world (or in a transporter between the worlds, <see cref="InFlight"/>).</summary>
public sealed record CrossWorldUnit(int World, Unit? Unit, int Owner)
{
    public bool InFlight => World < 0;
}

/// <summary>A transporter between the worlds: units or credits, where from, where to, and when it lands (link ticks).</summary>
public sealed class CampaignFlight
{
    public int Id { get; init; }
    public int Source { get; init; }
    public int Destination { get; init; }
    public int Owner { get; init; }
    public int Departed { get; init; }
    /// <summary>When the transporter takes off: it waits for more units heading for it (a few seconds).</summary>
    public int Departs { get; set; }
    public int Arrives { get; set; }
    /// <summary>Units on board with their keys in the world they boarded in.</summary>
    public List<(int Key, EntitySnapshot Unit)> Units { get; } = [];
    /// <summary>Credits of a resource transporter (a transport base's load for the space port); 0 for a unit transporter.</summary>
    public int Credits { get; init; }
    /// <summary>
    /// Credits on board a unit transporter ("5000 ein" at its landing zone), taken on when it takes off; they land in the
    /// destination's transporter and stay on board there until paid out ("5000 aus").
    /// </summary>
    public int CreditsOnBoard { get; set; }
    /// <summary>Whether the transporter took off (from then on it takes no more units on board).</summary>
    public bool Airborne { get; set; }
    /// <summary>The landing zone it loads at in the source world (presentation), 0 if unknown.</summary>
    public int ZoneId { get; init; }
}

/// <summary>
/// The two worlds of a campaign mission (see docs/ROADMAP.md, "Two-world campaign"): the mission world (0) and the
/// faction's home base world, which runs its base script alongside, stepped in lockstep on the same ticks.
/// <para>Per tick the game (or a test) runs, in this order: the mission world's step and its hooks (mission script,
/// computer players), <see cref="ShareClockNow"/>, the base world's step and its base script, then <see cref="Tick"/> here:</para>
/// <list type="bullet">
/// <item>units that boarded a landing zone's transporter (<see cref="TravelCommand"/>) fly to the other world, at most 10
/// per transporter, and land at the player's landing zone there after the mission's flight time; scripts follow them
/// across (<see cref="Locate"/>: the LC hero's <c>IsInWorld</c>). Credits on board ("5000 ein" at the landing zone,
/// <see cref="TransporterCreditsCommand"/>) fly along when the transporter takes off and stay on board at the
/// destination until paid out; <see cref="LaunchTransporterCommand"/> starts a transporter at once, also with nothing but
/// credits on board;</item>
/// <item>credits the mission's transport bases shipped fly to the base's space port store; the base world's space port
/// launches them to orbit (<see cref="MoneySentToOrbit"/>, the evacuation);</item>
/// <item>the shared player: one research for both worlds (<see cref="Research"/>): one queue, paid by both worlds by
/// their research centres, with research permissions that either world's scripts change for both.</item>
/// </list>
/// Everything is deterministic; <see cref="Hash"/> is mixed into the mission world's <see cref="SimWorld.StateHash"/>
/// (<see cref="SimWorld.LinkedHash"/>), so checkpoints, saves and replays cover both worlds. At the end of the mission
/// <see cref="CaptureBase"/> takes the base world along to the next mission (<see cref="CampaignState.BaseWorld"/>);
/// units in the air then land at the base when it continues.
/// <para>Between missions the base runs on its own (<see cref="HasMission"/> false, as the original's world 0 stayed
/// empty until the next mission was loaded): its script, its space port and its link state go on; nothing can fly to a
/// mission area (credits can still be put on board the transporter), and its own state hash covers the link.</para>
/// </summary>
public sealed class CampaignWorldLink
{
    /// <summary>World number used by mission scripts for the mission world (GetWorldNum).</summary>
    public const int MissionWorldNumber = 0;
    /// <summary>Units a transporter carries (the rules' UnitTransporter.UnitsCount: 10 for every faction).</summary>
    public const int TransporterCapacity = 10;
    /// <summary>A transporter waits this long after a unit boarded for more [port], and at most <see cref="MaxLoadTicks"/> while units are on their way to it.</summary>
    public const int LoadTicks = 5 * SimWorld.TicksPerSecond, MaxLoadTicks = 30 * SimWorld.TicksPerSecond;

    private readonly long _baseTicksBefore;
    private readonly int _missionsBefore;
    private readonly long _orbitBefore;
    private readonly List<CampaignFlight> _flights = [];
    private readonly Dictionary<(int World, int Id), Traveller> _travellers = [];
    private int _nextFlight = 1;

    /// <summary>A traveller's world when it was on board a transporter that was shot down (dead for the scripts).</summary>
    private const int LostWithTransporter = int.MinValue;

    private sealed class Traveller
    {
        public int World;
        public int Id;
        public int Owner;
    }

    /// <summary>The mission world, or null while the home base runs on its own between missions.</summary>
    public SimWorld? Mission { get; }
    public SimWorld Base { get; }
    /// <summary>Whether a mission world runs next to the base (false: the campaign between missions).</summary>
    public bool HasMission => Mission != null;
    public MissionRuntime? MissionRuntime { get; }
    public MissionRuntime BaseRuntime { get; }
    public string BaseLevel { get; }
    public int BaseWorldNumber { get; }
    public int LocalPlayer { get; }
    public string Campaign { get; }

    /// <summary>Ticks of a unit transporter's flight between the worlds, and of a resource transporter's.</summary>
    public int FlightTicks { get; }
    public int ShipmentTicks { get; }

    /// <summary>Ticks both worlds ran together in this mission (between missions: ticks the base ran in this game).</summary>
    public int Ticks { get; private set; }

    /// <summary>
    /// The base world's own tick when this game began: a carried base goes on counting from where it was left (its tick is
    /// <see cref="BaseTickAtStart"/> + <see cref="Ticks"/>, the mission world's is <see cref="Ticks"/>).
    /// </summary>
    public int BaseTickAtStart { get; }

    /// <summary>
    /// The game's time of day (hours) for <see cref="CaptureBase"/>: the day goes on from there in the campaign's next game
    /// (presentation, set by the game; null: not known).
    /// </summary>
    public Func<double?>? DayHour { get; set; }

    /// <summary>Whether the base world was continued from an earlier mission (false: started from its level).</summary>
    public bool Continued { get; }

    /// <summary>Transporters in the air, oldest first.</summary>
    public IReadOnlyList<CampaignFlight> Flights => _flights;

    /// <summary>Units that came over to the other world so far, and credits that reached the base's space port.</summary>
    public int UnitsTransported { get; private set; }
    public long CreditsShipped { get; private set; }
    /// <summary>Credits that transporters carried on board to the other world ("5000 ein/aus").</summary>
    public long CreditsCarried { get; private set; }

    /// <summary>How units travel between the worlds in this game (<see cref="CampaignWorldSetup.TransportMode"/>).</summary>
    public TransportMode TransportMode { get; }

    /// <summary>The original model's transporter between the worlds (null with <see cref="TransportMode.Auto"/>).</summary>
    public TransporterRoutes? Routes { get; private set; }

    /// <summary>The campaign player's research, shared by both worlds (set by <see cref="Create"/>).</summary>
    public SharedResearch Research { get; private set; } = null!; // set in Create before the link is handed out

    private CampaignWorldLink(CampaignWorldSetup setup, MissionRuntime baseRuntime, bool continued)
    {
        Mission = setup.Mission;
        Base = setup.Base;
        MissionRuntime = setup.MissionRuntime;
        BaseRuntime = baseRuntime;
        BaseLevel = setup.BaseLevel;
        BaseWorldNumber = setup.BaseWorldNumber;
        LocalPlayer = setup.LocalPlayer;
        Campaign = setup.Campaign;
        Continued = continued;
        _baseTicksBefore = setup.State?.Ticks ?? 0;
        _missionsBefore = setup.State?.Missions ?? 0;
        _orbitBefore = setup.CarryOver?.MoneySentToOrbit ?? 0;
        FlightTicks = Math.Max(setup.FlightDistance, 10) * SimWorld.TicksPerSecond;
        ShipmentTicks = Math.Max(FlightTicks / 2, 5 * SimWorld.TicksPerSecond);
        TransportMode = setup.TransportMode;
        BaseTickAtStart = setup.Base.Tick;
        // The sets already made (StartClock's SetTime, the mission world's clock taken from the base) are shared: only a
        // SetTime or a day clock command's time from here on moves the other world, so a mission script's first tick is not
        // overwritten. Create shares the base script's set-up once more, before the mission's first step.
        _baseClockSets = setup.Base.ClockSets;
        _missionClockSets = setup.Mission?.ClockSets ?? 0;
    }

    /// <summary>
    /// Starts the home base world next to a mission: runs (or continues, from <see cref="CampaignWorldSetup.State"/>) the
    /// campaign's base script on <see cref="CampaignWorldSetup.Base"/> and links the worlds. Call before the first tick.
    /// </summary>
    public static CampaignWorldLink Create(CampaignWorldSetup setup)
    {
        var context = new MissionContext
        {
            Catalog = setup.Catalog, Rules = setup.Rules, Language = setup.Language, Log = setup.Log, Campaign = setup.Campaign,
            LocalPlayer = setup.LocalPlayer, Difficulty = setup.Difficulty, CarryOver = setup.CarryOver, HomeBaseDelivery = false,
            WorldNumber = setup.BaseWorldNumber,
        };
        // What the base paid for research keeps its world slot (an older snapshot's paid topics go to it).
        setup.Base.ResearchSlot = setup.BaseWorldNumber;
        var baseRuntime = MissionRuntime.Create(setup.Base, setup.Files, setup.BaseMission, setup.BaseLevel, context);
        var continued = false;
        var state = setup.State is { } s && string.Equals(s.Level, setup.BaseLevel, StringComparison.OrdinalIgnoreCase) ? s : null;
        if (state?.World is { } snapshot)
        {
            setup.Base.ApplySnapshot(snapshot);
            continued = state.Script == null || baseRuntime.RestoreState(state.Script);
            if (continued)
            {
                // RestoreState replayed the base script's own research decisions, which forbids again what an earlier mission
                // enabled: the permissions the base was left with win (a snapshot before version 6 has none: the campaign's).
                setup.Base.RestoreResearchPermissions(snapshot);
                if (snapshot.Players.FirstOrDefault(p => p.Id == setup.LocalPlayer)?.ResearchDisabled == null &&
                    setup.CarryOver?.Players.FirstOrDefault(p => p.Number == setup.LocalPlayer) is { } carried)
                {
                    foreach (var (topic, enabled) in carried.ResearchPermissions)
                        setup.Base.ScriptSetResearchEnabled(setup.LocalPlayer, topic, enabled);
                }

                // A base from before its building permissions were kept: the campaign's list of that time has the last
                // mission's mixed in, so they come from the base script again. All of the original's base scripts decide them
                // in their set-up only, so these are exactly the base's own.
                if (state.Script?.BuildingPermissions == null && baseRuntime.Script is { } script)
                    baseRuntime.RestoreBuildingPermissions(HomeBaseRecorder.Run(script, setup.Difficulty, log: setup.Log).BuildingPermissions);
            }
        }

        // One clock for the campaign's worlds (the original's one counter, dword_767A50): a campaign starts it at 12:00
        // (0x464530 sets 0x2000 entering game mode 3; a world added later keeps it, 0x4648E0) and its start script's SetTime
        // moves it on; a carried base brings its clock in its snapshot, and the mission world takes the base's.
        if (state?.World == null)
            StartClock(setup.Base, setup.CarryOver?.StartTime);

        // The mission world takes the base's length of day (a snapshot's or the carried base's) and the tick origin of its scaled
        // clock (the two worlds' tick counts differ) before its clock.
        if (setup.Mission is { } clockMission)
        {
            clockMission.SetClockTickOrigin(setup.Base.Tick - clockMission.Tick);
            clockMission.SetDayLength(setup.Base.DayLengthTicks);
            clockMission.SetClockTick(setup.Base.ClockTick);
        }
        var link = new CampaignWorldLink(setup, baseRuntime, continued);
        baseRuntime.Link = link;
        if (setup.MissionRuntime != null)
            setup.MissionRuntime.Link = link;
        if (setup.Mission is { } missionWorld)
        {
            missionWorld.LinkedHash = link.Hash;
            // The transport between the worlds: landing zones on both sides, shipments from the mission, launches at the base.
            missionWorld.ShipsResources = true;
            missionWorld.CanTravelTo = (player, destination) => destination == link.BaseWorldNumber && link.Base.HasLandingZone(player);
            setup.Base.CanTravelTo = (player, destination) => destination == MissionWorldNumber && missionWorld.HasLandingZone(player);
        }
        else
        {
            // The base on its own: its state hash takes the link's state (the base script's clock) along; there is no
            // mission area to fly to yet, but the transporter at the landing zone takes credits on board ("5000 ein").
            setup.Base.LinkedHash = link.OwnHash;
            setup.Base.CanTravelTo = (_, _) => false;
        }
        setup.Base.SetSpacePort(setup.LocalPlayer, state?.SpacePortStore ?? 0, link._orbitBefore, state?.Launches ?? 0);
        setup.Base.SetTransporterCredits(setup.LocalPlayer, state?.TransporterCredits ?? 0);
        if (state is { PendingArrivals.Count: > 0 })
        {
            var landed = setup.Base.Arrive(setup.LocalPlayer, state.PendingArrivals, MissionWorldNumber);
            link.Log(setup.Log, $"{landed.Count} unit(s) that were in the air when the last mission ended landed at the base.");
        }

        link.SetUpTransporter(state, setup.Log);

        // The shared player (the original's player object): one research for both worlds, the base's carrying its queue,
        // with the mission's completed topics added. From here on either world's scripts change its permissions for both.
        link.Research = new SharedResearch(setup.LocalPlayer, setup.Mission is { } mission
            ? [(setup.BaseWorldNumber, setup.Base), (MissionWorldNumber, mission)]
            : [(setup.BaseWorldNumber, setup.Base)]);

        // A campaign starts in its main base: a base started now runs its script's set-up (goals, money, research
        // permissions, the LC hero as script unit 0) before the mission's first tick, as the original did before the
        // player chose the first mission.
        if (!continued)
            baseRuntime.Tick();
        // A SetTime in that set-up reaches the mission world before its first step, and counts as shared: left to the first
        // ShareClockNow, the base's earlier set would win over a SetTime of the mission script's first tick. The script's
        // tick steps no world, so the worlds are as far apart as when the mission took the base's clock above (0 behind).
        link.ShareClock(0);
        // The levels' units were placed at the default 09:00 before the clock was set (and the set-up's SetTime above may
        // have moved it again): they start as warm as the air of their world's clock (SimWorld.ResetAirHeat). Units the
        // set-up spawned already have it. A carried base keeps the heat of its snapshot.
        setup.Mission?.ResetAirHeat();
        if (state?.World == null)
            setup.Base.ResetAirHeat();
        link.ShareScriptUnits();
        setup.Log?.Invoke($"Campaign worlds: home base {setup.BaseLevel} (world {setup.BaseWorldNumber}) {(setup.Mission != null ? "runs alongside" : "runs on its own (no mission area)")}, " +
                          (continued ? $"continued from the last mission ({state!.Ticks} ticks, {state.Missions} missions)" : "started from its level") +
                          $"; base script {(baseRuntime.HasScript ? baseRuntime.Script!.Name : "none")}; transporters fly {link.FlightTicks / SimWorld.TicksPerSecond} s, " +
                          $"resource transporters {link.ShipmentTicks / SimWorld.TicksPerSecond} s; {link._orbitBefore} CR in orbit.");
        return link;
    }

    private void Log(Action<string>? log, string message) => log?.Invoke($"Campaign worlds: {message}");

    /// <summary>
    /// The original model (<see cref="TransportMode.Original"/>): the routes between the worlds and the player's one
    /// transporter. One that was at the base when the base was left came back with the base's world and goes on with what
    /// it was doing (coming down, waiting, unloading, resting); one that was flying to the base flies on and lands when it
    /// is due; one from the mission area waits over the base's landing zone at once [port] (none yet: a new one). A
    /// transporter carried by the other mode is converted: units on board come down at the base, credits stay on board.
    /// </summary>
    private void SetUpTransporter(CampaignBaseWorldState? state, Action<string>? log)
    {
        var carried = state?.Transporter;
        if (TransportMode != TransportMode.Original)
        {
            if (Base.DissolveTransporter(LocalPlayer) is { } kept)
            {
                Base.Arrive(LocalPlayer, kept.Cargo, BaseWorldNumber);
                Base.SetTransporterCredits(LocalPlayer, Base.TransporterCredits(LocalPlayer) + kept.Credits);
            }

            if (carried == null)
                return;
            Base.Arrive(LocalPlayer, carried.Cargo, BaseWorldNumber);
            Base.SetTransporterCredits(LocalPlayer, Base.TransporterCredits(LocalPlayer) + carried.Credits);
            return;
        }

        var worlds = new List<(int, SimWorld)> { (BaseWorldNumber, Base) };
        if (Mission != null)
            worlds.Add((MissionWorldNumber, Mission));
        Routes = new TransporterRoutes(worlds, [LocalPlayer], (_, _) => FlightTicks);
        if (Base.TransporterOf(LocalPlayer) is { } here)
        {
            // Carried with the base's world: it goes on (credits of a transporter per flight go on board).
            Base.BoardTransporterCredits(LocalPlayer);
            Log(log, $"the transporter goes on at the base ({here.Phase}, {here.Cargo.Count} unit(s) and {here.Credits} CR on board).");
            return;
        }

        // Credits on board a transporter of the other mode stay on board.
        var credits = Base.TransporterCredits(LocalPlayer) + (carried?.Credits ?? 0);
        Base.SetTransporterCredits(LocalPlayer, 0);
        if (carried is { ArrivesIn: > 0 } flying)
        {
            // Still on its way to the base: it lands when it is due (or waits in the air until there is a landing zone).
            Routes.Hold(new TransporterTransit
            {
                Owner = LocalPlayer, Source = MissionWorldNumber, Destination = BaseWorldNumber, Departed = 0, Arrives = flying.ArrivesIn, Craft = flying.Craft,
                Cargo = flying.Cargo.Select((u, i) => new TransporterCargo(BaseWorldNumber, -1 - i, u)).ToList(), Credits = credits,
            });
            Log(log, $"the transporter flies on to the base ({flying.ArrivesIn / SimWorld.TicksPerSecond} s, {flying.Cargo.Count} unit(s) and {credits} CR on board).");
            return;
        }

        var placed = Base.RestoreTransporter(LocalPlayer, carried?.Craft, carried?.Cargo ?? [], credits);
        Log(log, placed != null
            ? $"the transporter waits over the base's landing zone ({placed.Cargo.Count} unit(s) and {placed.Credits} CR on board)."
            : "the base has no landing zone: a transporter comes when one is built.");
        if (placed == null && carried is { } lost && (lost.Cargo.Count > 0 || credits > 0))
        {
            // Nowhere to land: what was on board waits in the air until the base has a landing zone.
            Routes.Hold(new TransporterTransit
            {
                Owner = LocalPlayer, Source = BaseWorldNumber, Destination = BaseWorldNumber, Craft = lost.Craft,
                Cargo = lost.Cargo.Select((u, i) => new TransporterCargo(BaseWorldNumber, -1 - i, u)).ToList(), Credits = credits,
            });
        }
    }

    /// <summary>
    /// The original model: units that boarded the transporter are between the worlds for the scripts (in no world) until
    /// it sets them down, then in the world they came down in (the same unit for both scripts: the LC hero).
    /// </summary>
    private void TrackCargo(SimWorld world, int number)
    {
        foreach (var e in world.Events)
        {
            switch (e)
            {
                case UnitEnteredTransporter entered:
                {
                    if (!_travellers.TryGetValue((number, entered.UnitId), out var traveller))
                        _travellers[(number, entered.UnitId)] = traveller = new Traveller();
                    traveller.World = -1;
                    traveller.Id = 0;
                    traveller.Owner = entered.Owner;
                    break;
                }
                case UnitUnloaded unloaded when _travellers.TryGetValue((unloaded.FromWorld, unloaded.FromId), out var traveller):
                    traveller.World = number;
                    traveller.Id = unloaded.UnitId;
                    _travellers[(number, unloaded.UnitId)] = traveller;
                    if (unloaded.FromWorld != number)
                        UnitsTransported++;
                    break;
                case TransporterArrived { Source: >= 0 } arrived when arrived.Source != number && world.TransporterOf(arrived.Owner) is { Credits: > 0 } t:
                    CreditsCarried += t.Credits;
                    break;
                case TransporterLost lost:
                    // Shot down with units on board: they are gone for the scripts too (the LC hero: "hero killed").
                    foreach (var cargo in lost.Lost)
                    {
                        if (_travellers.TryGetValue((cargo.World, cargo.Id), out var gone))
                            gone.World = LostWithTransporter;
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// The campaign's player is the same in both worlds: units the base script keeps as script units (the LC hero, base
    /// marker 0) are known to the mission script too, as handles of the base world (<see cref="MissionHandles.Foreign"/>).
    /// </summary>
    private void ShareScriptUnits()
    {
        if (MissionRuntime == null || Mission == null || Base.ScriptingIfPresent is not { } baseScripting)
            return;
        foreach (var player in baseScripting.Players.OrderBy(p => p.Player))
        {
            var mission = Mission.Scripting.Player(player.Player);
            foreach (var (slot, id) in player.ScriptUnits)
            {
                if (id != 0 && mission.GetScriptUnit(slot) == 0 && Base.Find(id) is { IsAlive: true })
                    mission.SetScriptUnit(slot, MissionHandles.Foreign(BaseWorldNumber, id));
            }
        }
    }

    /// <summary>The world with a script world number (0 the mission, <see cref="BaseWorldNumber"/> the base), or null.</summary>
    public SimWorld? World(int number) => number == MissionWorldNumber ? Mission : number == BaseWorldNumber ? Base : null;

    /// <summary>The script runtime of a world number, or null.</summary>
    public MissionRuntime? Runtime(int number) => number == MissionWorldNumber ? MissionRuntime : number == BaseWorldNumber ? BaseRuntime : null;

    /// <summary>Credits launched to orbit: the campaign's so far plus this mission's launches at the base (GetMoneySentToOrbit).</summary>
    public long MoneySentToOrbit => Base.SpacePortOf(LocalPlayer)?.Launched ?? _orbitBefore;

    /// <summary>Credits waiting in the base's space port store (GetMoneyFromFinishedMissions, "CR aus Mission").</summary>
    public long SpacePortStore => Base.SpacePortOf(LocalPlayer)?.Store ?? 0;

    /// <summary>
    /// Where a unit is now. <paramref name="handle"/> is a unit id of <paramref name="callerWorld"/> (possibly one that has
    /// left it) or a foreign handle (<see cref="MissionHandles.Foreign"/>). Null: dead, or never there.
    /// </summary>
    public CrossWorldUnit? Locate(int callerWorld, int handle)
    {
        var key = MissionHandles.IsForeign(handle) ? (MissionHandles.ForeignWorld(handle), MissionHandles.ForeignId(handle)) : (callerWorld, handle);
        if (_travellers.TryGetValue(key, out var traveller))
        {
            if (traveller.World == LostWithTransporter)
                return null;
            if (traveller.World < 0)
                return new CrossWorldUnit(-1, null, traveller.Owner);
            return Runtime(traveller.World)?.ResolveLocal(traveller.Id) is { } there ? new CrossWorldUnit(traveller.World, there, there.Owner) : null;
        }

        // A unit of another world that never travelled (the hero seen from the mission while he waits at the base).
        if (key.Item1 != callerWorld && Runtime(key.Item1)?.ResolveLocal(key.Item2) is { } other)
            return new CrossWorldUnit(key.Item1, other, other.Owner);
        return null;
    }

    /// <summary>The game clock's counter when a campaign starts: 12:00 (Earth2150.exe 0x464530, game mode 3).</summary>
    public const int CampaignClockStart = 0x2000;

    private int _missionClockSets, _baseClockSets;

    /// <summary>
    /// Keeps the worlds on one clock: a script's <c>SetTime</c> in either world (SimWorld.ScriptSetTime) or a time of day from
    /// the day clock command (SimWorld.SetTimeOfDay) moves the other's too. The game calls this between the mission world's step and the base world's (<see cref="ShareClockNow"/>), so the
    /// base ends its tick on the clock the mission's script just set (during that one step it reads the tick before the set,
    /// a port choice: the original's order within a tick is not known); <see cref="Tick"/> calls it again, so a <c>SetTime</c>
    /// of the base reaches the mission world one tick later (the base's wins when both set it in one tick: its scripts run
    /// after the mission's). A call with nothing set since the last one and no change of the length of day changes nothing
    /// (see the static <c>ShareClock</c>).
    /// </summary>
    private void ShareClock(int baseBehind)
    {
        if (Mission != null)
            ShareClock(Mission, Base, ref _missionClockSets, ref _baseClockSets, baseBehind);
    }

    /// <summary>
    /// Shares the clock now (see <see cref="ShareClock(int)"/>): the game calls it after the mission world's step and its hooks,
    /// before the base world steps. The base is then one step behind the mission (its <see cref="SimWorld.Tick"/> goes up at
    /// the end of the step it still has to run), so it takes the mission's clock tick minus one: after its step both worlds
    /// read the same clock. (Only the mission's script can have set the clock here: the base's runs in the base's step, and
    /// <see cref="Tick"/> shared everything before; the other direction would add the step back.)
    /// </summary>
    public void ShareClockNow() => ShareClock(1);

    /// <summary>
    /// The sharing step for two worlds: a <c>SetTime</c> either one ran since the last step (<paramref name="missionSets"/> and
    /// <paramref name="baseSets"/> count the sets already shared) moves the other's clock; the base's wins when both did.
    /// <paramref name="baseBehind"/> is how many steps the base world still has to run to reach the mission world's tick (1
    /// between the mission's step and the base's, 0 after both stepped): the base takes the mission's clock tick minus that,
    /// the mission the base's plus that, so both read the same clock once the base has stepped. At the original's length of
    /// day that is exact (one world tick is one clock tick). At another length the worlds' ticks differ (the carried base
    /// keeps its own count), so the mission world counts its scaled clock from an origin
    /// (<see cref="SimWorld.ClockTickOrigin"/>, set on every call): the base's tick at the same logical point minus its own.
    /// The same logical tick then scales to the same clock tick in both worlds, the shares above are exact at every length and
    /// both worlds' steps read one clock. A change of the length of day is copied to the mission world together with the
    /// base's clock once (the worlds change length at different ticks), unless a SetTime of either world moves the clock in
    /// the same call (a script's SetTime of either world is shared the same way, the base's length decides).
    /// </summary>
    public static void ShareClock(SimWorld mission, SimWorld homeBase, ref int missionSets, ref int baseSets, int baseBehind = 0)
    {
        mission.SetClockTickOrigin(homeBase.Tick + baseBehind - mission.Tick);
        // The mission follows the base's length of day (the game sends a live change to the base only, DayClockSync).
        var lengthChanged = mission.DayLengthTicks != homeBase.DayLengthTicks;
        if (lengthChanged)
            mission.SetDayLength(homeBase.DayLengthTicks);
        // The clock of the tick the other world is at: one world tick need not be one clock tick (SimWorld.DayLengthTicks).
        if (homeBase.ClockSets != baseSets)
            mission.SetClockTick(homeBase.ClockTickAt(homeBase.Tick + baseBehind));
        else if (mission.ClockSets != missionSets)
            homeBase.SetClockTick(mission.ClockTickAt(mission.Tick - baseBehind));
        else if (lengthChanged)
            mission.SetClockTick(homeBase.ClockTickAt(homeBase.Tick + baseBehind)); // the two worlds changed length at different ticks
        missionSets = mission.ClockSets;
        baseSets = homeBase.ClockSets;
    }

    /// <summary>
    /// A campaign's fresh home base starts its clock at 12:00 (<see cref="CampaignClockStart"/>), then the campaign script's
    /// <c>SetTime</c> (<paramref name="startTime"/>, if it has one) moves it on.
    /// </summary>
    public static void StartClock(SimWorld homeBase, int? startTime)
    {
        homeBase.SetClockTick(CampaignClockStart - SimWorld.SolarClockStartTick);
        if (startTime is { } time)
            homeBase.ScriptSetTime(time);
    }

    /// <summary>The link's part of a tick, after both worlds stepped and ran their scripts.</summary>
    public void Tick()
    {
        ShareClock(0);
        Ticks++;
        if (Mission != null)
            Board(Mission, MissionWorldNumber);
        Board(Base, BaseWorldNumber);
        foreach (var shipment in Mission?.TakeShipments() ?? [])
        {
            _flights.Add(new CampaignFlight
            {
                Id = _nextFlight++, Source = MissionWorldNumber, Destination = BaseWorldNumber, Owner = shipment.Owner, Departed = Ticks,
                Departs = Ticks, Arrives = Ticks + ShipmentTicks, Credits = shipment.Amount,
            });
        }

        if (Mission != null)
            Launch(Mission, MissionWorldNumber);
        Launch(Base, BaseWorldNumber);
        for (var i = 0; i < _flights.Count; i++)
        {
            var flight = _flights[i];
            // Loading: the transporter waits while more units drive to its landing zone.
            if (!flight.Airborne && flight.Units.Count > 0 && Ticks + 1 >= flight.Departs && flight.Units.Count < TransporterCapacity &&
                Ticks < flight.Departed + MaxLoadTicks && World(flight.Source) is { } source &&
                source.Travelling.Any(t => t.Value == flight.Destination && source.Find(t.Key)?.Owner == flight.Owner))
            {
                flight.Departs = Ticks + 1;
                flight.Arrives = flight.Departs + FlightTicks;
            }

            if (!flight.Airborne && Ticks >= flight.Departs)
                TakeOff(flight);
            if (flight.Arrives > Ticks)
                continue;
            Land(_flights[i]);
            _flights.RemoveAt(i--);
        }

        if (Routes != null)
        {
            // The original model: the player's one transporter between the worlds (SimWorld.Transporter).
            Routes.Tick(Ticks);
            if (Mission != null)
                TrackCargo(Mission, MissionWorldNumber);
            TrackCargo(Base, BaseWorldNumber);
        }

        // The campaign player's research, one queue paid by both worlds (and by the base alone between missions).
        Research.Tick();
    }

    /// <summary>Units that boarded in a world this tick fly off, at most <see cref="TransporterCapacity"/> per transporter.</summary>
    private void Board(SimWorld world, int number)
    {
        var departures = world.TakeDepartures();
        if (departures.Count == 0)
            return;
        foreach (var departure in departures.OrderBy(d => d.Owner).ThenBy(d => d.Destination).ThenBy(d => d.UnitId))
        {
            // A transporter still loading at this world takes it along; otherwise the next one starts loading.
            var flight = LoadingFlight(number, departure.Destination, departure.Owner);
            if (flight == null)
            {
                flight = new CampaignFlight
                {
                    Id = _nextFlight++, Source = number, Destination = departure.Destination, Owner = departure.Owner, Departed = Ticks,
                    Departs = Ticks + LoadTicks, Arrives = Ticks + LoadTicks + FlightTicks, ZoneId = departure.ZoneId,
                };
                _flights.Add(flight);
            }

            // The unit keeps its identity across worlds: every id it had refers to the same traveller.
            if (!_travellers.TryGetValue((number, departure.UnitId), out var traveller))
                _travellers[(number, departure.UnitId)] = traveller = new Traveller();
            traveller.World = -1;
            traveller.Id = flight.Id;
            traveller.Owner = departure.Owner;
            flight.Units.Add((departure.UnitId, departure.Unit));
        }
    }

    /// <summary>The transporter still loading at a world for a destination and player (it takes more units on), or null.</summary>
    private CampaignFlight? LoadingFlight(int source, int destination, int owner) =>
        _flights.LastOrDefault(f => f.Source == source && f.Destination == destination && f.Owner == owner && f.Credits == 0 && !f.Airborne &&
                                    Ticks < f.Departs && f.Units.Count < TransporterCapacity);

    /// <summary>
    /// "Zur Mission / Zur Basis" on a landing zone: the transporter loading there takes off now; one with nothing but
    /// credits on board flies alone. With nothing on board there is nothing to fly.
    /// </summary>
    private void Launch(SimWorld world, int number)
    {
        foreach (var launch in world.TakeLaunches())
        {
            if (LoadingFlight(number, launch.Destination, launch.Owner) is { } loading)
            {
                loading.Departs = Ticks;
                loading.Arrives = Ticks + FlightTicks;
                TakeOff(loading);
            }
            else if (world.TransporterCredits(launch.Owner) > 0)
            {
                var flight = new CampaignFlight
                {
                    Id = _nextFlight++, Source = number, Destination = launch.Destination, Owner = launch.Owner, Departed = Ticks,
                    Departs = Ticks, Arrives = Ticks + FlightTicks, ZoneId = launch.ZoneId,
                };
                _flights.Add(flight);
                TakeOff(flight);
            }
        }
    }

    /// <summary>A unit transporter takes off: the credits on board at its landing zone fly along.</summary>
    private void TakeOff(CampaignFlight flight)
    {
        flight.Airborne = true;
        if (flight.Credits == 0 && World(flight.Source) is { } source)
            flight.CreditsOnBoard += source.TakeTransporterCredits(flight.Owner);
    }

    private void Land(CampaignFlight flight)
    {
        if (flight.Credits > 0)
        {
            Base.ReceiveShipment(flight.Owner, flight.Credits);
            CreditsShipped += flight.Credits;
        }

        if (flight.CreditsOnBoard > 0 && World(flight.Destination) is { } destination)
        {
            destination.ReceiveTransporterCredits(flight.Owner, flight.CreditsOnBoard, flight.Source);
            CreditsCarried += flight.CreditsOnBoard;
        }

        if (flight.Units.Count == 0 || World(flight.Destination) is not { } world)
            return;
        var landed = world.Arrive(flight.Owner, flight.Units.Select(u => u.Unit).ToList(), flight.Source);
        for (var i = 0; i < landed.Count; i++)
        {
            var traveller = _travellers[(flight.Source, flight.Units[i].Key)];
            traveller.World = flight.Destination;
            traveller.Id = landed[i].Id;
            _travellers[(flight.Destination, landed[i].Id)] = traveller;
        }

        UnitsTransported += landed.Count;
    }

    /// <summary>The base world's state hash and the link's own state (see <see cref="SimWorld.LinkedHash"/>).</summary>
    public ulong Hash() => MixOwn(Base.StateHash());

    /// <summary>
    /// The link's own state alone (the base script's clock, travellers, flights): mixed into the base world's own hash
    /// while it runs without a mission (<see cref="HasMission"/> false).
    /// </summary>
    public ulong OwnHash() => MixOwn(14695981039346656037UL);

    private ulong MixOwn(ulong hash)
    {
        void Mix(long v) => hash = (hash ^ (ulong)v) * 1099511628211UL;
        Mix(Ticks);
        Mix(BaseRuntime.MissionTime);
        Mix(_travellers.Count);
        foreach (var flight in _flights)
        {
            Mix(flight.Id);
            Mix(flight.Departs);
            Mix(flight.Arrives);
            Mix(flight.Destination);
            Mix(flight.Units.Count);
            Mix(flight.Credits);
            Mix(flight.CreditsOnBoard);
            Mix(flight.Airborne ? 1 : 0);
        }

        if (Routes != null)
        {
            Mix((long)TransportMode + 1);
            Mix(Routes.Hash());
        }

        return hash;
    }

    /// <summary>The base script's campaign codes so far (EnableNextMission(0, code): 4 won, 5 lost, 6 the hero died).</summary>
    public IReadOnlyList<int> BaseCodes =>
        BaseRuntime.NextMissionCalls.Where(c => c.Next == 0 && c.Enable >= 2).Select(c => c.Enable).Distinct().ToList();

    /// <summary>
    /// What a mission leaves for the main base when the player ends it [port, after the original's end-mission question
    /// <c>translateEndMissionQuestionGoodResources</c> / <c>…ResourcesNotSecure</c>, Earth2150.exe 0x4900C0 and
    /// 0x473630]: the credits the player's transport bases collected for their next resource transporter, and whether the
    /// area is secured (no unit or building of a hostile player left). Secured, they go to the main base's space port
    /// with the end of the mission (<see cref="CaptureBase"/>); otherwise they stay behind.
    /// </summary>
    public (int Credits, bool Secured) MissionLeftovers(int player)
    {
        if (Mission == null)
            return (0, false);
        var credits = 0;
        var secured = true;
        foreach (var unit in Mission.Units)
        {
            if (!unit.IsAlive)
                continue;
            if (unit.Owner == player && unit.IsStructure && unit.Stats.Structure is { ShipsResources: true })
                credits += Mission.ShipStore(unit.Id);
            else if (unit.Owner != player && Mission.AreHostile(unit.Owner, player))
                secured = false;
        }

        return (credits, secured);
    }

    /// <summary>
    /// The base world as it is now, to continue in the next mission (<see cref="CampaignState.BaseWorld"/>): exactly, with
    /// everything in progress (WorldSnapshot.ExactVersion), so it simply goes on, and the time of day (<see cref="DayHour"/>).
    /// Transporters in the air land at the base then (units flying to the mission turn back: the mission is over); credits
    /// on their way (loads queued but not yet flying included) arrive in the space port store, and so do a won mission's
    /// collected credits when its area is secured (<see cref="MissionLeftovers"/>); credits on board the transporter at the
    /// mission's landing zone come back on board.
    /// The original model's transporter at the base goes on with the base's world (leaving for the mission area that is
    /// over, it turns back); one flying to the base flies on, one flying to the mission area turns back, and one in the
    /// mission area comes back at once [port].
    /// </summary>
    public CampaignBaseWorldState CaptureBase(bool missionWon = false)
    {
        var port = Base.SpacePortOf(LocalPlayer);
        var snapshot = Base.CaptureSnapshot();
        var state = new CampaignBaseWorldState
        {
            Level = BaseLevel, WorldNumber = BaseWorldNumber, World = snapshot, Script = BaseRuntime.SaveState(),
            Ticks = _baseTicksBefore + Ticks, Missions = _missionsBefore + (Mission != null ? 1 : 0),
            MoneySentToOrbit = port?.Launched ?? _orbitBefore, SpacePortStore = port?.Store ?? 0, Launches = port?.Launches ?? 0,
            TransporterCredits = Base.TransporterCredits(LocalPlayer), Hour = DayHour?.Invoke(),
        };
        foreach (var flight in _flights.Where(f => f.Owner == LocalPlayer))
        {
            state.SpacePortStore += flight.Credits;
            state.TransporterCredits += flight.CreditsOnBoard;
            state.PendingArrivals.AddRange(flight.Units.Select(u => u.Unit));
        }

        // A load queued this tick has no flight yet (Tick makes it one): the script already counted it as sent.
        foreach (var shipment in Mission?.PendingShipments ?? [])
        {
            if (shipment.Owner == LocalPlayer)
                state.SpacePortStore += shipment.Amount;
        }

        if (Routes != null && Base.TransporterOf(LocalPlayer) != null)
        {
            if (Mission != null)
                TurnBackHome(snapshot);
        }
        else if (Routes?.Carry(LocalPlayer) is { } transporter)
        {
            state.Transporter = new CampaignTransporterState
            {
                Craft = transporter.Craft, Cargo = transporter.Cargo, Credits = transporter.Credits, ArrivesIn = ArrivalAtBase(),
            };
        }
        else if (Mission != null)
            state.TransporterCredits += Mission.TransporterCredits(LocalPlayer); // a transporter per flight: its credits on board come back too

        // A won mission's secured area sends what its transport bases collected to the main base (the original's end question).
        if (missionWon && MissionLeftovers(LocalPlayer) is { Credits: > 0, Secured: true } left)
            state.SpacePortStore += left.Credits;
        return state;
    }

    /// <summary>
    /// The mission area is over: the transporter at the base that is rising to fly there comes back down (as far into the
    /// descent as it had risen, like the original's call back), and nothing waits to fly there after unloading.
    /// </summary>
    private void TurnBackHome(WorldSnapshot snapshot)
    {
        foreach (var t in snapshot.Transporters.Where(t => t.Owner == LocalPlayer))
        {
            t.QueuedDestination = -1;
            if (t.Phase != (int)TransporterPhase.Leaving)
                continue;
            var risen = Math.Min(snapshot.Tick - t.PhaseTick, SimWorld.TransporterArriveTicks);
            t.Phase = (int)TransporterPhase.Arriving;
            t.PhaseTick = snapshot.Tick - (SimWorld.TransporterArriveTicks - risen);
            t.Destination = -1;
        }
    }

    /// <summary>
    /// Ticks until the transporter between the worlds is down at the base: flying there, what is left of the flight; flying
    /// to the mission area that is over, as long as it has flown (it turns back). 0 when it is not in the air.
    /// </summary>
    private int ArrivalAtBase()
    {
        if (Routes?.TransitOf(LocalPlayer) is not { } flight)
            return 0;
        return flight.Destination == BaseWorldNumber ? Math.Max(flight.Arrives - Ticks, 1) : Math.Max(Ticks - flight.Departed, 1);
    }
}
