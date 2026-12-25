using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// One unit or building as carried between worlds or across missions (see <see cref="SimWorld.CaptureEntity"/>): what
/// it is, where it stands, its health, shield, ammunition, construction and production state and its standing orders
/// (automatic harvesting and repair). In a <see cref="WorldSnapshot"/> (version 3) it also keeps its id and what it is
/// doing (<see cref="Activity"/>); a unit flying to another world lands there idle with a new id. Plain data, JSON
/// serialisable; positions are raw 48.16 fixed-point values.
/// </summary>
public sealed class EntitySnapshot
{
    public string Type { get; set; } = "";
    public int Owner { get; set; }
    public long X { get; set; }
    public long Y { get; set; }
    public int Layer { get; set; }
    public int Heading { get; set; }
    public int Hp { get; set; }
    /// <summary>Fitted shield generator id, or null.</summary>
    public string? Shield { get; set; }
    public int ShieldPoints { get; set; }
    /// <summary>Rounds per weapon, in weapon order.</summary>
    public List<int> Ammo { get; set; } = [];
    /// <summary>Occupied cells of a building, as [x, y] pairs.</summary>
    public List<int[]> Footprint { get; set; } = [];
    public bool UnderConstruction { get; set; }
    public long BuildProgress { get; set; }
    public bool SelfBuild { get; set; }
    /// <summary>The height a building stands at (SimWorld.SiteGround), or null when never levelled (and in snapshots before version 7).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? GroundLevel { get; set; }
    /// <summary>A site's levelling step (0 = its ground is final).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LevelStep { get; set; }
    public int Containers { get; set; }
    public long WorkProgress { get; set; }
    /// <summary>Factory queue (blueprints, current first), its progress and whether the current item was paid.</summary>
    public List<string> Queue { get; set; } = [];
    public long ProductionProgress { get; set; }
    public bool ProductionPaid { get; set; }
    public string? ProductionShield { get; set; }
    public int[]? Rally { get; set; }
    public bool AutoHarvest { get; set; } = true;
    public bool AutoRepair { get; set; } = true;
    public int SupplyStock { get; set; }

    // ---- add-ons, batteries, self-destruction, production loop, unit limit (SimWorld.AddOns, SimWorld.UnitLimit)

    /// <summary>The master building an add-on is attached to, by id (world snapshots keep ids); 0 = none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AddOnOf { get; set; }
    /// <summary>Energy a battery stores.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Energy { get; set; }
    /// <summary>Ticks left of a self-destruction countdown (0 = none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int SelfDestruct { get; set; }
    /// <summary>A factory repeats its queue ("Wiederholen").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Loop { get; set; }
    /// <summary>Credits of the military unit limit the unit holds, and those its factory reserved for the current item.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LimitValue { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LimitReserved { get; set; }

    // ---- repair units' take-over, repaint and upgrade settings, side colour, weapon changes (SimWorld.Refit)

    /// <summary>A repair unit's automatic take-over is off ("*Capture aus").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NoAutoCapture { get; set; }
    /// <summary>The upgrade parts a repair unit leaves out (Units.UpgradeParts bits; 0 = it upgrades everything).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int UpgradeOff { get; set; }
    /// <summary>A repair unit's chosen repaint colour (player slot), or null for the default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RepaintColor { get; set; }
    /// <summary>The side colour the entity wears (player slot), or null for its owner's.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SideColor { get; set; }
    /// <summary>A building's weapon change under way: the blueprint it ends with, and the ticks left.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Refit { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int RefitTicks { get; set; }

    // ---- power networks, headquarters automation (SimWorld.Power; world snapshots only, where ids are kept)

    /// <summary>The power network (its master's id) the building belongs to; 0 = none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int PowerNet { get; set; }
    /// <summary>When it joined its network (the members' order).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long PowerOrder { get; set; }
    /// <summary>Ticks until it tries to connect again; null: not waiting.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PowerRetry { get; set; }
    /// <summary>Switched off by its player ("Strom aus").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PowerOff { get; set; }
    /// <summary>A network master's count of plants, transmitters and batteries.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int PowerNodes { get; set; }
    /// <summary>A battery's flow in the last step (positive charging, negative delivering).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int BatteryFlow { get; set; }
    /// <summary>A headquarters' automation (Units.HeadquartersMode bits; 0 = none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Hq { get; set; }

    /// <summary>Enemies it destroyed, which make its experience level (SimWorld.Experience); a unit keeps them on the way to another world.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Kills { get; set; }

    /// <summary>Mines on board a minelayer (SimWorld.Mines); null: full, as it leaves the factory.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Mines { get; set; }

    /// <summary>
    /// The entity's id in its world (version 3): restored with it, so orders, scripts and the state hash keep referring to
    /// it. 0 in older snapshots and for units on board a transporter (they get a new id where they land).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Id { get; set; }

    /// <summary>What the entity is doing (version 3; null in older snapshots and for units on board a transporter).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EntityActivity? Activity { get; set; }

    /// <summary>Its unit script and settings ("Feste Position", fire mode, …; SimWorld.Behaviour); null: the defaults.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StanceSnapshot? Stance { get; set; }
}

/// <summary>
/// What an entity is doing when its world is carried (<see cref="WorldSnapshot"/> version 3): its order with targets, the
/// path it follows and its progress along it, an attack-move's goal, a lift ride, the harvesting, repair and supply
/// cycles, the builder's site, heat and disabling, weapon timers and the ticks of its last work, repair and supply. Only
/// values other than the defaults are written; cells are "x,y", paths "x,y;x,y;…". Ticks are the world's own (the
/// snapshot restores its tick too).
/// </summary>
public sealed class EntityActivity
{
    private const JsonIgnoreCondition Skip = JsonIgnoreCondition.WhenWritingDefault;

    [JsonIgnore(Condition = Skip)] public int Order { get; set; }
    [JsonIgnore(Condition = Skip)] public int Target { get; set; }
    [JsonIgnore(Condition = Skip)] public int AttackTarget { get; set; }
    [JsonIgnore(Condition = Skip)] public string? LastSeen { get; set; }
    [JsonIgnore(Condition = Skip)] public bool Chasing { get; set; }
    [JsonIgnore(Condition = Skip)] public string? Path { get; set; }
    [JsonIgnore(Condition = Skip)] public int PathIndex { get; set; }
    [JsonIgnore(Condition = Skip)] public int Repath { get; set; }
    /// <summary>An aircraft's height band when it is not the cruising band (null: cruising).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Band { get; set; }
    /// <summary>An aircraft's <see cref="Units.AirPhase"/> when it is not simply flying (null: flying; SimWorld.Landing).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Air { get; set; }
    /// <summary>
    /// An aircraft's height now, at the start and at the end of its segment as "now,from,to" (raw 8.8 units; version 14, SimWorld.Air). An
    /// older snapshot has none: the heights come from its bands.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Heights { get; set; }
    /// <summary>Ticks to an aircraft's next step down or up, or until its rotor has spun up.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int AirTimer { get; set; }
    /// <summary>
    /// A step in progress as "fromX,fromY,toX,toY,duration,remaining,airBandFrom" (null: none; SimWorld.Cells); version 12 adds
    /// fields 8 to 10: its segment kind, the direction the unit entered its cell and whether a push began it (0 or 1). From version 14
    /// on an aircraft's step is a segment too.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Step { get; set; }
    /// <summary>The 45° segment of a turn on the spot under way as "ticksLeft,endHeading" (null: none; version 12, SimWorld.Cells).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Turn { get; set; }
    /// <summary>Ticks waited for the next cell.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Wait { get; set; }
    [JsonIgnore(Condition = Skip)] public bool AttackMove { get; set; }
    [JsonIgnore(Condition = Skip)] public string? MoveGoal { get; set; }
    [JsonIgnore(Condition = Skip)] public int MoveLayer { get; set; }
    [JsonIgnore(Condition = Skip)] public int LiftTicks { get; set; }
    [JsonIgnore(Condition = Skip)] public int LiftTarget { get; set; }
    [JsonIgnore(Condition = Skip)] public int Attacker { get; set; }
    [JsonIgnore(Condition = Skip)] public int Heat { get; set; }
    /// <summary>The heat the unit holds without lasers (Unit.UntouchedHeat; presentation only, not in the state hash). Null in older snapshots: then the air's floor, or the heat where lower.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Untouched { get; set; }
    /// <summary>Electronics damage (Unit.Electronics; disabled while above the unit's DisableResist).</summary>
    [JsonIgnore(Condition = Skip)] public int Disabled { get; set; }
    [JsonIgnore(Condition = Skip)] public int BuildTarget { get; set; }
    /// <summary>The building a builder heads for whose site is not up yet (Unit.PlannedBuild): its blueprint (null: none), anchor "x,y" and heading.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? PlanType { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? PlanCell { get; set; }
    [JsonIgnore(Condition = Skip)] public int PlanHeading { get; set; }
    /// <summary>A builder's crane (Unit.BuildArm, BuildArmTicks). Missing in older snapshots: it is down, and a builder at work raises it again.</summary>
    [JsonIgnore(Condition = Skip)] public int BuildArm { get; set; }
    [JsonIgnore(Condition = Skip)] public int BuildArmTicks { get; set; }
    /// <summary>Tick of the builder's last work (null: never).</summary>
    [JsonIgnore(Condition = Skip)] public int? WorkTick { get; set; }
    [JsonIgnore(Condition = Skip)] public int WorkKind { get; set; }
    [JsonIgnore(Condition = Skip)] public int Harvest { get; set; }
    [JsonIgnore(Condition = Skip)] public int HarvestTarget { get; set; }
    [JsonIgnore(Condition = Skip)] public string? HarvestCell { get; set; }
    /// <summary>The heading at a transporter's loading point plus one (0: none; SimWorld.Containers).</summary>
    [JsonIgnore(Condition = Skip)] public int HarvestFacing { get; set; }
    /// <summary>A transporter's or harvester's route as "set,source,destination,point" (SimWorld.Routes; null: none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Route { get; set; }
    [JsonIgnore(Condition = Skip)] public int Grab { get; set; }
    [JsonIgnore(Condition = Skip)] public int GrabTicks { get; set; }
    [JsonIgnore(Condition = Skip)] public int CraneTicks { get; set; }
    [JsonIgnore(Condition = Skip)] public int LockHolder { get; set; }
    [JsonIgnore(Condition = Skip)] public int LockTick { get; set; }
    [JsonIgnore(Condition = Skip)] public bool NextLoadingPoint { get; set; }
    [JsonIgnore(Condition = Skip)] public int RepairTarget { get; set; }
    [JsonIgnore(Condition = Skip)] public int RepairTicks { get; set; }
    /// <summary>What a repair unit does to its target (Units.RepairOperation: 0 repair, 1 take-over, 2 repaint, 3 upgrade).</summary>
    [JsonIgnore(Condition = Skip)] public int RepairOperation { get; set; }
    [JsonIgnore(Condition = Skip)] public int? RepairedTick { get; set; }
    [JsonIgnore(Condition = Skip)] public int SupplyPhase { get; set; }
    [JsonIgnore(Condition = Skip)] public int SupplyTarget { get; set; }
    [JsonIgnore(Condition = Skip)] public int SupplyCenter { get; set; }
    [JsonIgnore(Condition = Skip)] public int SupplyTicks { get; set; }
    [JsonIgnore(Condition = Skip)] public bool SupplyRequested { get; set; }
    /// <summary>A supply centre's requests as "unit:engine:tick", oldest first (SimWorld.SupplyQueue; null: none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? SupplyQueue { get; set; }
    /// <summary>A supply centre's "Reaktion" when not Quick (null: Quick).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? SupplyReaction { get; set; }
    /// <summary>Ticks until a supply centre looks at its queue again.</summary>
    [JsonIgnore(Condition = Skip)] public int SupplyClock { get; set; }
    /// <summary>A supply transporter's load as "unit:rounds:cost", in serving order (null: none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? SupplyDeliveries { get; set; }
    /// <summary>What a supply transporter's rounds not handed over cost, refunded at its next loading.</summary>
    [JsonIgnore(Condition = Skip)] public int SupplyRefund { get; set; }
    [JsonIgnore(Condition = Skip)] public int? RegenTick { get; set; }
    [JsonIgnore(Condition = Skip)] public int? SuppliedTick { get; set; }
    /// <summary>Banner marks: bit 0 this window, bit 1 the last one, the levels from bit 2 (SimWorld.Experience).</summary>
    [JsonIgnore(Condition = Skip)] public int Banner { get; set; }
    /// <summary>Hidden and detected marks, 16 bits per mask and window (SimWorld.Stealth.PackStealth).</summary>
    [JsonIgnore(Condition = Skip)] public long Stealth { get; set; }
    /// <summary>Jammed by a screamer: bit 0 this window, bit 1 the last one (SimWorld.Stealth).</summary>
    [JsonIgnore(Condition = Skip)] public int Jammed { get; set; }
    /// <summary>A minelayer's work (Units.MineWork), its ticks and its mining points (Units.MinePlan; SimWorld.Mines).</summary>
    [JsonIgnore(Condition = Skip)] public int MineWork { get; set; }
    [JsonIgnore(Condition = Skip)] public int MineTicks { get; set; }
    [JsonIgnore(Condition = Skip)] public string? MinePlan { get; set; }
    /// <summary>
    /// Per weapon "turret yaw,cooldown,recharge ticks", in weapon order, separated by ';' (null: all at rest); from version
    /// 10 followed, while the weapon aims or holds a beam, by "wake,aimed,aimed at,from x,from y,to x,to y,to height,beam
    /// hold" (12 fields in all), and later by "beam target (-1: the beam was cut),shooter height at the aim" (14 fields in all;
    /// raw fixed point for the positions; Combat.WeaponPace). The forms are 3, 12 and 14 fields.
    /// </summary>
    [JsonIgnore(Condition = Skip)] public string? Weapons { get; set; }
    /// <summary>What its unit script keeps track of: the fight's anchor, patrol, escort, ground fire, retreat, order lists (SimWorld.Behaviour).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ScriptActivity? Script { get; set; }
}

/// <summary>A player's economy and research in a <see cref="WorldSnapshot"/> (research by original names).</summary>
public sealed class PlayerSnapshot
{
    public int Id { get; set; }
    public int Money { get; set; }
    public List<string> Research { get; set; } = [];
    public List<string> ResearchQueue { get; set; } = [];
    /// <summary>Version 5 and before: the current topic's progress in base ticks (raw fixed point) and whether it was paid.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long ResearchProgress { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool ResearchPaid { get; set; }
    /// <summary>
    /// Version 5 and before: every paid queued topic as "NAME:progress" (raw fixed point), when one besides the current
    /// topic was paid or a topic was paused; otherwise <see cref="ResearchProgress"/> and <see cref="ResearchPaid"/> held
    /// the current topic's.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? ResearchStarted { get; set; }
    /// <summary>
    /// Version 6: every queued topic's entry as "NAME:price:time left:whole time:paid by slot 0:1:2:3" (SimWorld.ResearchPayment).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? ResearchEntries { get; set; }
    /// <summary>
    /// Version 6: the payment as [countdown, part, starved, ascending, centres in slots 0-3, refunds due to slots 0-3] and
    /// the topic it runs for (null: none).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<int>? ResearchPayment { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ResearchRunning { get; set; }
    /// <summary>Paused queued topics by name (null: none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? ResearchPaused { get; set; }
    /// <summary>
    /// Version 6: the topics a mission script forbids, by name (an empty list when none; null: an older snapshot, which does
    /// not know them). A continued campaign base takes them along, so what an earlier mission enabled stays enabled.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? ResearchDisabled { get; set; }
    /// <summary>
    /// Version 6: topics completed by the shared research tick (between steps) whose <see cref="ResearchCompleted"/> event has
    /// not gone out yet, by name (null: none). The restored world announces them with its first step, so a capture between
    /// the shared tick and the world's next step loses no completion (statistics, score, notice).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? ResearchAnnounced { get; set; }

    // ---- version 3
    public int PowerProduced { get; set; }
    public int PowerNeeded { get; set; }
    public bool Defeated { get; set; }

    // ---- LC building deliveries (SimWorld.LcDelivery; any version)

    /// <summary>Ticks until the delivery queue is looked through again (0 is not written).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int DeliveryClock { get; set; }
    /// <summary>Aircraft sent to rearm so far, for the turn among the supply centres (SimWorld.Rearm; 0 is not written).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int RearmTurn { get; set; }
    /// <summary>
    /// LC buildings waiting in the delivery queue, oldest first, as "blueprint|x|y|heading|price|time|paid|transporters|
    /// parent|previous x|previous y|next x|next y" (null: none).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? Deliveries { get; set; }
}

/// <summary>A shot in flight (version 3): its weapon by the shooter's type and the weapon id.</summary>
public sealed class ProjectileSnapshot
{
    public int Id { get; set; }
    public int Owner { get; set; }
    public int Shooter { get; set; }
    public string ShooterType { get; set; } = "";
    public string Weapon { get; set; } = "";
    public int TargetUnit { get; set; }
    public long TargetX { get; set; }
    public long TargetY { get; set; }
    public long X { get; set; }
    public long Y { get; set; }
    public int Layer { get; set; }
    public int Count { get; set; } = 1;
    public int Damage { get; set; }
    public bool Homing { get; set; }
    /// <summary>Raw height of the aim point above the ground (presentation of the hit; 0 in older snapshots).</summary>
    public long AimHeight { get; set; }
    /// <summary>Version 9: the shot's flight (<see cref="Units.ShotFlight"/>; 0 = the legacy flight of older snapshots) and its state (raw fixed point).</summary>
    public int Flight { get; set; }
    public int WeaponIndex { get; set; } = -1;
    /// <summary>The unit the turret was aimed at when the shot was fired (a beam breaks when its shooter takes another target; 0: the shot's target).</summary>
    public int AimTarget { get; set; }
    public long TargetHeight { get; set; }
    public long Height { get; set; }
    public long[] Velocity { get; set; } = [];
    public int Yaw { get; set; }
    public int Pitch { get; set; }
    public int PitchStep { get; set; }
    public int TicksLeft { get; set; }
    public int Age { get; set; }
    public int Phase { get; set; }
    public int PhaseTicks { get; set; }
    public int GuidanceTicks { get; set; }
    public int Dealt { get; set; }
    public long AreaRadius { get; set; }
    /// <summary>Raw X, Y and height of where the shot started; a ballistic shot has a fourth entry, the height of its path's end (the ground at the aim when it fired).</summary>
    public long[] Origin { get; set; } = [];
    public long Remaining { get; set; }
    public bool Near { get; set; }
    /// <summary>Ids of the units an area wave has already struck (each is struck once).</summary>
    public int[] Struck { get; set; } = [];
}

/// <summary>A flatten or trench order in progress (version 3): its cells, the vertices' target heights and how far it got.</summary>
public sealed class TerraformJobSnapshot
{
    public int Id { get; set; }
    public int Player { get; set; }
    public int Kind { get; set; }
    /// <summary>Cells in work order, "x,y;x,y;…".</summary>
    public string Cells { get; set; } = "";
    public int TicksPerCell { get; set; }
    public int Index { get; set; }
    public int Progress { get; set; }
    /// <summary>Target height per vertex, "x,y,height;…" (vertex order).</summary>
    public string Targets { get; set; } = "";
}

/// <summary>A tunnel being dug (version 3): the builders sharing it, its cells and how far it got.</summary>
public sealed class DigOrderSnapshot
{
    public List<int> Builders { get; set; } = [];
    public string Cells { get; set; } = "";
    public int TunnelId { get; set; }
    public int TicksPerCell { get; set; }
    public int Index { get; set; }
    public int Progress { get; set; }
    public bool Cancelled { get; set; }
}

/// <summary>The original model's transporter in this world (version 3), with what is on board.</summary>
public sealed class TransporterSnapshot
{
    public int Owner { get; set; }
    /// <summary>Its unit (an entity of the snapshot, by id).</summary>
    public int Unit { get; set; }
    public int Phase { get; set; }
    public int PhaseTick { get; set; }
    public int Destination { get; set; } = -1;
    public int QueuedDestination { get; set; } = -1;
    public int Credits { get; set; }
    public List<TransporterCargoSnapshot> Cargo { get; set; } = [];
}

/// <summary>
/// A unit on board the transporter: the world and id it boarded with (the scripts follow it; a placeholder id once the base was
/// carried to the next game, for all cargo that came back from outside the base) and its state.
/// </summary>
public sealed class TransporterCargoSnapshot
{
    public int World { get; set; }
    public int Id { get; set; }
    public EntitySnapshot Unit { get; set; } = new();
}

/// <summary>
/// The state of a world that lives on after its game (a campaign's home base between missions): entities, players'
/// money and research, remaining ore, explored cells, laser fence links and script units, and everything the players
/// changed in the ground: terraformed vertices (levelled ground, trenches) with the ground costs they changed, dug
/// tunnel cells and connected entrances, wall, bridge and fence orders with the bridges' decks. Since version 3 it carries the
/// world exactly, so it simply goes on: its tick and random state, entity ids, every order in progress (paths, targets,
/// builders' sites and works queues, flatten, trench and dig orders, harvesting, repair and supply cycles, units on their
/// way to a landing zone, lift rides), shots in flight, what each player sees now, script reveals, the original model's
/// transporter with what is on board, the space ports' launch timers and commands issued but not yet applied. Restored
/// onto the same level freshly loaded (<see cref="SimWorld.ApplySnapshot"/>), deterministically and exactly: the restored
/// world steps on like the one captured (the same state hash tick by tick). Version 4 adds the units' steps from cell to cell
/// (issue #36): a version 3 snapshot (the base worlds of campaigns saved before) is restored with everything in progress too,
/// but its units, which moved freely then, are set on the centres of their cells and plan a way that no longer starts next to
/// them again. Version 5 adds ED's container cycle (issue #38); a refinery of an older snapshot smelts the container in hand
/// again, because it paid only when it was done then. Version 6 adds research paid in parts (issue #12): every queued topic's
/// price, times and what each world paid, the payment's state and the topics forbidden (the shared player's research
/// permissions); in an older snapshot a topic begun was paid in full by the world captured. Version 7 adds the ground under
/// buildings (issue #34): each building's level and a site's levelling step; buildings of an older snapshot were never
/// levelled and stand on the ground under their centre. Version 8 adds the vehicles' own lights and the game clock (issue
/// #54); in an older snapshot only platoons had a lights button, and their members take its mode. Version 9 adds the shots' own
/// flight (issue #80): kind, height, velocity, heading, lifetime, phase, a beam's damage dealt, an area wave; shots of an older
/// snapshot finish the port's earlier straight flight, and super missiles their arc. Version 10 adds the building a builder
/// heads for while its site is not up yet (issue #87: an activity's PlanType, PlanCell, PlanHeading; SimWorld.PlannedSites);
/// in an older snapshot a build order's site stands already, and a builder whose plan is missing goes idle. Version 11 adds the
/// weapons' pace (issue #89): the wait for the next look, the aim and its reference positions (the shooter's height too), a held
/// beam and the unit it is held on, and the season; the weapons of an older snapshot aim anew. Version 12 adds the segments of
/// the ground units' steps (a start, a crossing along an arc, a stop: their kind and the direction a unit entered its cell, whether
/// a push began a start) and the 45° segment of a turn on the spot under way; a step of an older snapshot finishes the way it
/// began, from centre to centre. Version 13 adds the original's passability (issue #108): water and steps of the cells baked since the level
/// began, the vertices painted dug soil, and the bridges' deck heights and ends; the cells an older snapshot lists are baked by the new
/// rules, its changed vertices counting as painted. Version 14 adds the aircraft's flight segments (issue #103): their height, starts
/// along a curve and climbs on the spot; an aircraft's step of an older snapshot finishes from centre to centre, its height going from
/// the height of the one band to that of the other. Version 1 (without the ground)
/// and 2 (without the orders: units stop where they stood) still load as before.
/// </summary>
public sealed class WorldSnapshot
{
    public const int CurrentVersion = 14;
    /// <summary>The first version whose vehicles carry their own lights (issue #54); older ones take their platoon's.</summary>
    public const int UnitLightsVersion = 8;
    /// <summary>The first version restored with everything in progress (<see cref="SimWorld.ApplySnapshot"/>).</summary>
    public const int ExactVersion = 3;
    /// <summary>The first version whose units step from cell to cell (issue #36); older ones are set on their cells when restored.</summary>
    public const int CellsVersion = 4;
    /// <summary>The first version whose refineries pay while they smelt (issue #38); older ones smelt the container in hand again, unpaid.</summary>
    public const int SmeltPayVersion = 5;
    /// <summary>The first version whose ground steps are segments (kind, entry direction and push in the step's fields 8 to 10); older steps go from centre to centre.</summary>
    public const int SegmentsVersion = 12;
    /// <summary>The first version that carries the ground as baked by the original's rules (issue #108); an older one's changed cells are baked again.</summary>
    public const int PassabilityVersion = 13;
    /// <summary>The first version whose aircraft fly in segments and carry their height (issue #103); older steps of aircraft go from centre to centre.</summary>
    public const int AirSegmentsVersion = 14;

    public int Version { get; set; } = CurrentVersion;
    public List<EntitySnapshot> Entities { get; set; } = [];
    public List<PlayerSnapshot> Players { get; set; } = [];
    /// <summary>Cells with ore left, as [cell index, amount] (every other cell is empty).</summary>
    public List<int[]> Ore { get; set; } = [];
    /// <summary>Explored masks per cell (surface, then underground), little-endian ushorts in base64; empty: none.</summary>
    public string Explored { get; set; } = "";
    public string ExploredUnderground { get; set; } = "";
    /// <summary>Linked laser fence posts as [entity index, entity index].</summary>
    public List<int[]> LaserLinks { get; set; } = [];
    /// <summary>Teleporter connections as [teleporter entity index, destination entity index] (SimWorld.Teleport).</summary>
    public List<int[]> TeleportLinks { get; set; } = [];
    /// <summary>Script unit slots as [player, slot, entity index].</summary>
    public List<int[]> ScriptUnits { get; set; } = [];

    // ---- the ground the players changed (version 2)

    /// <summary>Terrain vertices changed by flatten and trench orders, as [vertex index, height] (raw 8.8 units).</summary>
    public List<int[]> Heights { get; set; } = [];
    /// <summary>Terrain vertices painted dug soil by work on the ground (vertex indices, version 13), moved or not.</summary>
    public List<int> PaintedVertices { get; set; } = [];
    /// <summary>The terrain heights' change hash (part of the state hash).</summary>
    public long HeightsRevision { get; set; }
    /// <summary>
    /// Every cell whose ground or steps a later bake changed, as [cell index, cost, class, water (0 dry, 1 bank, 2 submerged), steps]
    /// (before version 13 cost and class alone, older snapshots: no class).
    /// </summary>
    public List<int[]> GroundCosts { get; set; } = [];
    /// <summary>Dug trench cells (cell indices); a trench is not dug twice.</summary>
    public List<int> Trenches { get; set; } = [];
    /// <summary>Tunnel cells dug by builders and new entrances, as [cell index, tunnel profile id].</summary>
    public List<int[]> Tunnels { get; set; } = [];
    /// <summary>The tunnels' change hash (part of the state hash).</summary>
    public long TunnelHash { get; set; }
    /// <summary>Connected tunnel entrances (entity indices, both ends).</summary>
    public List<int> LinkedEntrances { get; set; } = [];
    /// <summary>Wall, bridge and laser fence orders as [player, kind, entity index…] (a bridge's pieces share one deck).</summary>
    public List<int[]> WorksJobs { get; set; } = [];
    /// <summary>Finished bridge pieces as [entity index] (before version 13 with the ground cost of the cell under the bridge).</summary>
    public List<int[]> BridgeDecks { get; set; } = [];
    /// <summary>Bridge pieces, sites included, as [entity index, deck height in raw 8.8 units, way out of an end piece or -1] (version 13).</summary>
    public List<int[]> BridgePieces { get; set; } = [];
    /// <summary>Script players' military unit limits as [player, enabled (0/1), limit].</summary>
    public List<int[]> UnitLimits { get; set; } = [];
    /// <summary>Landing zones set "Aktiv" (the original transporter lands there) as [player, entity index].</summary>
    public List<int[]> ActiveLandingZones { get; set; } = [];

    // ---- the world exactly as it goes on (version 3; entities by id from here on)

    /// <summary>The world's tick (it goes on counting from here).</summary>
    public int Tick { get; set; }
    /// <summary>Ticks the game's clock runs ahead of the tick (SimWorld.Rules, <c>SetTime</c>; older snapshots: 0).</summary>
    public int ClockOffset { get; set; }
    /// <summary>World ticks a day of the clock lasts (SimWorld.DayLengthTicks, 0: stopped); null: the original's 16,384 (also in older snapshots).</summary>
    public int? DayLengthTicks { get; set; }
    /// <summary>The tick count the scaled clock counts from (SimWorld.ClockTickOrigin, saved with <see cref="ClockOffset"/>, which is relative to it); null: 0 (also in older snapshots).</summary>
    public long? ClockTickOrigin { get; set; }
    /// <summary>
    /// The level's season (<see cref="SimWorld.Season"/>, 0..7), which sets the air's temperature and with it the units' laser
    /// heat (issue #89); null in a snapshot from before it was carried here (it was saved with the super weapons then).
    /// </summary>
    public int? Season { get; set; }
    /// <summary>The random generator's state.</summary>
    public ulong Random { get; set; }
    /// <summary>The next entity (and shot) id.</summary>
    public int NextId { get; set; }
    /// <summary>The next works order id, and the ids of <see cref="WorksJobs"/> (same order).</summary>
    public int NextWorksJobId { get; set; }
    public List<int> WorksJobIds { get; set; } = [];
    /// <summary>Builders' works queues as [builder id, order id…] (wall, bridge, fence, flatten and trench orders, current first).</summary>
    public List<int[]> BuilderJobs { get; set; } = [];
    public List<TerraformJobSnapshot> TerraformJobs { get; set; } = [];
    public List<DigOrderSnapshot> DigOrders { get; set; } = [];
    public List<ProjectileSnapshot> Projectiles { get; set; } = [];
    /// <summary>Units on their way to a landing zone to board, as [unit id, destination world].</summary>
    public List<int[]> Travelling { get; set; } = [];
    /// <summary>Credits transport bases hold for their next resource transporter, as [building id, credits].</summary>
    public List<int[]> ShipStores { get; set; } = [];
    /// <summary>Space ports as [player, store, launched, launches, tick of the last launch].</summary>
    public List<long[]> SpacePorts { get; set; } = [];
    /// <summary>Credits on board the per-flight transporters, as [player, credits].</summary>
    public List<int[]> TransporterCredits { get; set; } = [];
    public List<TransporterSnapshot> Transporters { get; set; } = [];
    /// <summary>Script reveals as [viewers mask, x, y, radius, until tick, layer].</summary>
    public List<int[]> Reveals { get; set; } = [];
    /// <summary>Visible masks per cell as of the last vision rebuild (as <see cref="Explored"/>), its tick, and whether a rebuild is due.</summary>
    public string Visible { get; set; } = "";
    public string VisibleUnderground { get; set; } = "";
    public int VisionTick { get; set; }
    public bool VisionDirty { get; set; }
    /// <summary>Vehicles and buildings the last vision rebuild found dark (night, lights off), as [unit id, players that see it] (version 8).</summary>
    public List<int[]> DarkUnits { get; set; } = [];
    /// <summary>Ore cells harvesters found unreachable, as [movement class, x, y].</summary>
    public List<int[]> UnreachableOre { get; set; } = [];
    /// <summary>Players that had entities (defeat checks) and the winners, if the game was decided.</summary>
    public List<int> EverHadEntities { get; set; } = [];
    public List<int> Winners { get; set; } = [];
    /// <summary>Commands issued but not applied yet (they apply with the next step), as JSON (Replay.CommandCodec).</summary>
    public List<string> Pending { get; set; } = [];

    // ---- end-of-game statistics (SimWorld.Statistics; not part of the state hash)

    /// <summary>Every player's statistics counters.</summary>
    public List<Economy.PlayerStatisticsSnapshot> Statistics { get; set; } = [];
    /// <summary>Owners of the entities removed last, as [id, owner], oldest first (their shots still in flight credit them).</summary>
    public List<int[]> RemovedOwners { get; set; } = [];
    /// <summary>Super weapon cycles, super missiles in flight and the weather fronts (SimWorld.SuperWeapons); null: none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SuperWeaponsSnapshot? SuperWeapons { get; set; }
    /// <summary>The units still standing were counted by experience level (the end of the game, SimWorld.Experience).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SurvivorsCounted { get; set; }
    /// <summary>The power networks' join counter (SimWorld.Power): the order of the next building that connects.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long PowerSequence { get; set; }

    // ---- mines (SimWorld.Mines; any version)

    /// <summary>Mines lying on the map.</summary>
    public List<MineSnapshot> Mines { get; set; } = [];

    // ---- diplomacy (SimWorld.Diplomacy; version 3)

    /// <summary>Relations, pending alliance offers and the diplomacy log once a diplomacy command changed something; null: none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiplomacySnapshot? Diplomacy { get; set; }
    /// <summary>Platoons (absent when none; worlds without platoons are written as before).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PlatoonSnapshot>? Platoons { get; set; }
    /// <summary>The id the next platoon gets (absent until a platoon was made).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int NextPlatoonId { get; set; }
    /// <summary>
    /// LC building deliveries under way (SimWorld.LcDelivery), as [owner, building, leader, escort, escort, phase, height,
    /// target, speed, foundation, falling, fall height, fall step, parent, previous x, previous y, next x, next y] with
    /// entity ids; null: none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int[]>? Deliveries { get; set; }
}

/// <summary>A platoon (version 3): <see cref="Members"/> are [unit id, dx, dy, member flags], leader first.</summary>
public sealed class PlatoonSnapshot
{
    public int Id { get; set; }
    public int Owner { get; set; }
    public int Kind { get; set; }
    public int Flags { get; set; }
    public int Mode { get; set; }
    public int Lights { get; set; }
    public int Banner { get; set; }
    public int Number { get; set; }
    public int Order { get; set; }
    public int TargetX { get; set; }
    public int TargetY { get; set; }
    public int TargetLayer { get; set; }
    public int TargetUnit { get; set; }
    public List<int[]> Members { get; set; } = [];

    // Movement as a group (absent for a platoon that has never marched).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Motion { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int GoalX { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int GoalY { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int GoalLayer { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int StartX { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int StartY { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int EndX { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int EndY { get; set; }
    /// <summary>The chunk's steps as digits 0-7 (direction codes), in order.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Steps { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int MoveFlags { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Deadline { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Settles { get; set; }

    // Behaviour (absent while the platoon is idle and nobody hit it).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Engagement { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int EngageTarget { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Attacker { get; set; }

    /// <summary>The platoon's Shift orders (<see cref="Units.Platoon.QueuedOrders"/>) as command JSON; absent when there are none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? Queue { get; set; }
}

public sealed partial class SimWorld
{
    /// <summary>The carried state of one entity (see <see cref="EntitySnapshot"/>), without its id and activity.</summary>
    public static EntitySnapshot CaptureEntity(Unit unit) => new()
    {
        Type = unit.TypeId, Owner = unit.Owner, X = unit.Position.X.Raw, Y = unit.Position.Y.Raw, Layer = unit.Layer, Heading = unit.Heading,
        Hp = unit.Hp, Shield = unit.ShieldGenerator?.Id, ShieldPoints = unit.Shield, Ammo = unit.Weapons.Select(w => w.Ammo).ToList(),
        Footprint = unit.Footprint.Select(c => new[] { c.X, c.Y }).ToList(), UnderConstruction = unit.UnderConstruction,
        BuildProgress = unit.BuildProgress.Raw, SelfBuild = unit.SelfBuild,
        GroundLevel = unit.GroundLevel == NoGroundLevel ? null : unit.GroundLevel, LevelStep = unit.LevelStep,
        Containers = unit.Containers, WorkProgress = unit.WorkProgress.Raw,
        Queue = unit.QueueInternal.ToList(), ProductionProgress = unit.ProductionProgress.Raw, ProductionPaid = unit.ProductionPaid,
        ProductionShield = unit.ProductionShield?.Id, Rally = unit.RallyPoint is { } rally ? [rally.X, rally.Y, unit.RallyLayer] : null,
        AutoHarvest = unit.AutoHarvest, AutoRepair = unit.AutoRepair, SupplyStock = unit.SupplyStock,
        AddOnOf = unit.AddOnOf, Energy = unit.StoredEnergy, SelfDestruct = unit.SelfDestructTicks, Loop = unit.ProductionLoop,
        LimitValue = unit.LimitValue, LimitReserved = unit.LimitReserved, Stance = CaptureStance(unit),
        NoAutoCapture = !unit.AutoCapture, UpgradeOff = (int)(UpgradeParts.All & ~unit.UpgradeParts),
        RepaintColor = unit.RepaintColor >= 0 ? unit.RepaintColor : null, SideColor = unit.SideColor >= 0 ? unit.SideColor : null,
        Refit = unit.RefitBlueprint, RefitTicks = unit.RefitTicks,
        Kills = unit.Kills, Mines = unit.Stats.Sapper is { } sapper && unit.Mines != sapper.MaxMines ? unit.Mines : null,
    };

    /// <summary>What an entity is doing (see <see cref="EntityActivity"/>).</summary>
    private static EntityActivity CaptureActivity(Unit unit) => new()
    {
        Order = (int)unit.Order, Target = unit.TargetId, AttackTarget = unit.AttackOrderTargetId, LastSeen = CellText(unit.AttackLastSeen),
        Chasing = unit.ChasingLastSeen, Path = CellsText(unit.Path), PathIndex = unit.PathIndex, Repath = unit.RepathCountdown, Band = unit.AirBand == CruiseBand ? null : unit.AirBand,
        Air = unit.AirPhase == AirPhase.Flying ? null : (int)unit.AirPhase, AirTimer = unit.AirTimer,
        Heights = unit.IsAircraft ? string.Create(CultureInfo.InvariantCulture, $"{unit.AirHeight},{unit.AirHeightFrom},{unit.AirHeightTo}") : null,
        Step = unit.StepActive ? $"{unit.StepFrom.X},{unit.StepFrom.Y},{unit.StepTo.X},{unit.StepTo.Y},{unit.StepDuration},{unit.StepRemaining},{unit.AirBandFrom},{(int)unit.StepKind},{unit.StepEntryOctant},{(unit.StepForced ? 1 : 0)}" : null,
        Turn = unit.TurnTicks > 0 ? $"{unit.TurnTicks},{unit.TurnHeading}" : null, Wait = unit.WaitTicks,
        AttackMove = unit.AttackMoving,
        MoveGoal = CellText(unit.AttackMoveGoal), MoveLayer = unit.AttackMoveLayer, LiftTicks = unit.LiftTicks, LiftTarget = unit.LiftTarget,
        Attacker = unit.LastAttackerId, Heat = unit.Temperature, Untouched = unit.UntouchedHeat, Disabled = unit.Electronics, BuildTarget = unit.BuildTargetId,
        PlanType = LivePlanOf(unit)?.Blueprint, PlanCell = LivePlanOf(unit) is { } plan ? string.Create(CultureInfo.InvariantCulture, $"{plan.X},{plan.Y}") : null,
        PlanHeading = LivePlanOf(unit)?.Heading ?? 0,
        BuildArm = (int)unit.BuildArm, BuildArmTicks = unit.BuildArmTicks,
        WorkTick = unit.LastWorkTick == NeverTick ? null : unit.LastWorkTick, WorkKind = (int)unit.LastWorkKind, Harvest = (int)unit.Harvest,
        HarvestTarget = unit.HarvestTargetId, HarvestCell = CellText(unit.HarvestCell), HarvestFacing = unit.HarvestFacing + 1,
        Route = unit.RouteSet || unit.RouteSource != 0 || unit.RouteDestination != 0 || unit.HarvestPointSet
            ? string.Create(CultureInfo.InvariantCulture, $"{(unit.RouteSet ? 1 : 0)},{unit.RouteSource},{unit.RouteDestination},{(unit.HarvestPointSet ? 1 : 0)}")
            : null,
        Grab = (int)unit.Grab, GrabTicks = unit.GrabTicks, CraneTicks = unit.CraneTicks, LockHolder = unit.ContainerLockHolder,
        LockTick = unit.ContainerLockTick, NextLoadingPoint = unit.NextLoadingPoint, RepairTarget = unit.RepairTargetId,
        RepairTicks = unit.RepairTicks, RepairOperation = (int)unit.RepairOperation,
        RepairedTick = unit.LastRepairedTick == NeverTick ? null : unit.LastRepairedTick,
        SupplyPhase = (int)unit.SupplyPhase, SupplyTarget = unit.SupplyTargetId, SupplyCenter = unit.SupplyCenterId, SupplyTicks = unit.SupplyTicks,
        SupplyRequested = unit.SupplyRequested,
        SupplyQueue = unit.SupplyQueue.Count == 0 ? null : unit.SupplyQueue.Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.UnitId}:{(r.Engine ? 1 : 0)}:{r.Tick}")).ToList(),
        SupplyReaction = unit.SupplyReaction == SupplyReaction.Quick ? null : (int)unit.SupplyReaction, SupplyClock = unit.SupplyClock,
        SupplyDeliveries = unit.SupplyDeliveries.Count == 0 ? null : unit.SupplyDeliveries.Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.UnitId}:{d.Rounds}:{d.Cost}")).ToList(),
        SupplyRefund = unit.SupplyRefund, RegenTick = unit.RegenBoostTick == NeverTick ? null : unit.RegenBoostTick,
        SuppliedTick = unit.LastSuppliedTick == NeverTick ? null : unit.LastSuppliedTick,
        Banner = unit.BannerSeen | unit.BannerLevels << 2, Stealth = PackStealth(unit), Jammed = unit.JammedWindows, MineWork = (int)unit.MineWork, MineTicks = unit.MineTicks, MinePlan = unit.MinePlan?.ToString(),
        Script = CaptureScriptActivity(unit),
        Weapons = unit.Weapons.All(w => w is { TurretYaw: 0, Cooldown: 0, RechargeTicks: 0 } && WeaponPace.AtRest(w)) ? null
            : string.Join(';', unit.Weapons.Select(WeaponText)),
    };

    /// <summary>One weapon of <see cref="EntityActivity.Weapons"/>: the short form while it is at rest (<see cref="WeaponPace.AtRest"/>).</summary>
    private static string WeaponText(WeaponState w) => WeaponPace.AtRest(w)
        ? string.Create(CultureInfo.InvariantCulture, $"{w.TurretYaw},{w.Cooldown},{w.RechargeTicks}")
        : string.Create(CultureInfo.InvariantCulture,
            $"{w.TurretYaw},{w.Cooldown},{w.RechargeTicks},{w.Wake},{(w.Aimed ? 1 : 0)},{w.AimedAt},{w.AimFrom.X.Raw},{w.AimFrom.Y.Raw},{w.AimTo.X.Raw},{w.AimTo.Y.Raw},{w.AimToHeight.Raw},{w.BeamHold},{w.BeamTargetId},{w.AimFromHeight.Raw}");

    /// <summary>The "never" value of an entity's tick stamps (last work, repair, supply, regeneration boost).</summary>
    private const int NeverTick = int.MinValue / 2;

    /// <summary>
    /// Restores a unit's step from its fields (<see cref="EntityActivity.Step"/>); false, the unit untouched but for the step, when a
    /// field is not a number or the step does not fit what the rules can make: both cells on the map, a start or a crossing between
    /// two neighbouring cells with the unit on one of them (a ground unit's start entered in its own direction, an aircraft's at most 90°
    /// off, a crossing without a reversal), a stop on the cell the unit is in (it holds one cell: both its cells are that one), an
    /// aircraft's climb on the centre of that cell. A step lasts a tick at the least and <see cref="MaxStepDuration"/> at most
    /// (<see cref="MaxAirSegmentTicks"/> for an aircraft's segment), and has between 1 and its length left. The segment's fields are read
    /// from <see cref="WorldSnapshot.SegmentsVersion"/> on, an aircraft's from <see cref="WorldSnapshot.AirSegmentsVersion"/> on, and are
    /// then all there (a kind outside the known ones, a direction outside 0 to 7, or a push mark other than 0 or 1, or 1 on anything but
    /// a ground unit's start, is no step); an older snapshot's step is plain.
    /// </summary>
    private bool TryRestoreStep(Unit unit, string[] step, int version)
    {
        // A unit that cannot move (StepGround stages nothing for it) has no step: the times of its segments would divide by its speed.
        if (unit.Speed <= Fix.Zero)
            return false;
        var culture = CultureInfo.InvariantCulture;
        if (!int.TryParse(step[0], culture, out var fromX) || !int.TryParse(step[1], culture, out var fromY) ||
            !int.TryParse(step[2], culture, out var toX) || !int.TryParse(step[3], culture, out var toY) ||
            !int.TryParse(step[4], culture, out var duration) || !int.TryParse(step[5], culture, out var remaining))
            return false;
        var band = unit.AirBand;
        if (step.Length > 6 && !int.TryParse(step[6], culture, out band))
            return false;
        // Version 12: the segment, the direction the unit entered its cell and whether a push began it; a step of an older snapshot
        // goes from centre to centre.
        var kind = (int)StepKind.Plain;
        var octant = 0;
        var forced = 0;
        if (version >= WorldSnapshot.SegmentsVersion)
        {
            if (step.Length < 10 || !int.TryParse(step[7], culture, out kind) || !int.TryParse(step[8], culture, out octant) ||
                !int.TryParse(step[9], culture, out forced))
                return false;
            if (kind is < (int)StepKind.Plain or > (int)StepKind.Vertical || octant is < 0 or > 7 || (kind == (int)StepKind.Vertical && !unit.IsAircraft))
                return false; // checked on the ints: a byte cast would wrap 256 and more into range
            if (forced is < 0 or > 1 || (forced == 1 && (kind != (int)StepKind.Start || unit.IsAircraft)))
                return false; // the push mark is 0 or 1, and only a ground unit's start is begun by a push
        }

        var stepKind = unit.IsAircraft && version < WorldSnapshot.AirSegmentsVersion ? StepKind.Plain : (StepKind)kind;
        (int X, int Y) from = (fromX, fromY);
        (int X, int Y) to = (toX, toY);
        var onSpot = stepKind is StepKind.Stop or StepKind.Vertical;
        if (onSpot && from != to)
            return false; // it holds one cell
        var nav = NavFor(unit.Layer);
        if (!nav.InBounds(from.X, from.Y) || !nav.InBounds(to.X, to.Y))
            return false;
        var cell = unit.Position.Cell;
        if (onSpot)
        {
            if (cell != to || (stepKind == StepKind.Vertical && unit.Position != FixVec2.CellCenter(to.X, to.Y)))
                return false;
        }
        else
        {
            if (from == to || !NextToOrOn(from, to))
                return false;
            if (stepKind != StepKind.Plain)
            {
                var direction = OctantOf(from, to);
                var turn = TurnOctants(octant, direction);
                if ((cell != from && cell != to) || (stepKind != StepKind.Start ? turn == 4 : turn > (unit.IsAircraft ? 2 : 0)))
                    return false;
            }
        }

        unit.AirBandFrom = System.Math.Clamp(band, 0, AirBandCount - 1);
        unit.StepActive = true;
        unit.StepKind = stepKind;
        unit.StepEntryOctant = octant;
        unit.StepForced = forced == 1 && stepKind == StepKind.Start;
        unit.StepFrom = from;
        unit.StepTo = to;
        unit.StepDuration = System.Math.Clamp(duration, 1, unit.IsAircraft && stepKind != StepKind.Plain ? MaxAirSegmentTicks * StepUnit : MaxStepDuration);
        unit.StepRemaining = System.Math.Clamp(remaining, 1, unit.StepDuration);
        return true;
    }

    /// <summary>
    /// Restores the 45° segment of a turn on the spot (<see cref="EntityActivity.Turn"/>) of a unit whose step is restored: only on
    /// a ground unit's start or a stop at the centre of its cell, with between 1 and the most a segment can last ticks left. Anything else
    /// is dropped.
    /// </summary>
    private static void RestoreTurn(Unit unit, string? text)
    {
        if (text?.Split(',') is not [var ticks, var heading] || !int.TryParse(ticks, CultureInfo.InvariantCulture, out var left) ||
            !int.TryParse(heading, CultureInfo.InvariantCulture, out var end))
            return;
        if (!(unit.StepKind == StepKind.Stop || (unit.StepKind == StepKind.Start && !unit.IsAircraft)) || unit.Position != FixVec2.CellCenter(unit.StepFrom.X, unit.StepFrom.Y))
            return;
        unit.TurnTicks = System.Math.Clamp(left, 1, MaxStepDuration / StepUnit);
        unit.TurnHeading = end & 0xFFFF;
    }

    /// <summary>
    /// Restores an aircraft's heights (<see cref="EntityActivity.Heights"/>), after its band and its step. An older snapshot has none, and
    /// text that is no three numbers in the range of heights counts as none: they are then those of its bands, on a step as far from
    /// the one to the other as the step is.
    /// </summary>
    private void RestoreAirHeights(Unit unit, string? text)
    {
        if (!unit.IsAircraft)
            return;
        if (text?.Split(',') is [var now, var from, var to] && Height(now, out var height) && Height(from, out var start) && Height(to, out var end))
        {
            unit.AirHeight = height;
            unit.AirHeightFrom = start;
            unit.AirHeightTo = end;
            return;
        }

        SetAirHeight(unit);
        if (!unit.StepActive)
            return;
        unit.AirHeightFrom = BandHeightAt(unit.StepFrom, unit.AirBandFrom);
        unit.AirHeightTo = BandHeightAt(unit.StepTo, unit.AirBand);
        MoveAirHeight(unit);

        static bool Height(string field, out int value) => int.TryParse(field, CultureInfo.InvariantCulture, out value) && value is >= 0 and <= 0x1FFFF;
    }

    /// <summary>Gives a restored entity what it was doing (see <see cref="EntityActivity"/>).</summary>
    private void ApplyActivity(Unit unit, EntityActivity a, int version)
    {
        unit.Order = (UnitOrder)a.Order;
        unit.TargetId = a.Target;
        unit.AttackOrderTargetId = a.AttackTarget;
        unit.AttackLastSeen = ParseCell(a.LastSeen);
        unit.ChasingLastSeen = a.Chasing;
        unit.Path.Clear();
        unit.Path.AddRange(ParseCells(a.Path));
        unit.PathIndex = a.PathIndex;
        unit.RepathCountdown = a.Repath;
        unit.AirBand = System.Math.Clamp(a.Band ?? CruiseBand, 0, AirBandCount - 1);
        unit.AirPhase = a.Air is { } air && Enum.IsDefined((AirPhase)air) && unit.IsAircraft ? (AirPhase)air : AirPhase.Flying;
        unit.AirTimer = System.Math.Max(a.AirTimer, 0);
        unit.WaitTicks = a.Wait;
        unit.StepActive = false;
        unit.StepForced = false;
        unit.TurnTicks = 0;
        if (a.Step != null)
        {
            // A step that cannot be read or does not fit is dropped: the unit is set down on the centre of its cell, as an older
            // snapshot's units are.
            if (a.Step.Split(',') is { Length: >= 6 } step && TryRestoreStep(unit, step, version))
                RestoreTurn(unit, a.Turn);
            else if (NavFor(unit.Layer).InBounds(unit.Position.Cell.X, unit.Position.Cell.Y))
                PlaceUnit(unit, unit.Position.Cell);
        }

        RestoreAirHeights(unit, a.Heights);
        unit.AttackMoving = a.AttackMove;
        unit.AttackMoveGoal = ParseCell(a.MoveGoal);
        unit.AttackMoveLayer = a.MoveLayer;
        unit.LiftTicks = a.LiftTicks;
        unit.LiftTarget = a.LiftTarget;
        // A way on is followed from PathIndex, which lies within it (past its end only for a unit riding a lift, whose way the lift's
        // end clears; with no way the index left by the last one is kept, as the state hash takes it): any other index would be read
        // out of range by the first step, so the way is dropped. A negative index is set back to 0 with no way too: a start's rule
        // compares the way at the index with the reserved cell (KeepOrGiveUpStart), and a negative one would pass its bound.
        if (unit.PathIndex < 0 || (unit.Path.Count > 0 && (unit.PathIndex > unit.Path.Count || (unit.PathIndex == unit.Path.Count && unit.LiftTicks <= 0))))
        {
            unit.Path.Clear();
            unit.PathIndex = 0;
        }

        unit.LastAttackerId = a.Attacker;
        unit.Temperature = a.Heat;
        // Presentation only (not in the state hash): the saved value, never above the heat itself. An older snapshot has none: the unit
        // starts at the air's floor, or below it where its heat is lower. (A whole snapshot sets that again once its clock is restored, RestoreActivities.)
        unit.UntouchedHeat = a.Untouched is { } untouched
            ? System.Math.Clamp(untouched, 0, System.Math.Max(unit.Temperature, 0))
            : System.Math.Min(unit.Temperature, BaseHeat(unit.Stats.CalorificCapacity, AmbientTemperature));
        unit.Electronics = a.Disabled;
        unit.BuildTargetId = a.BuildTarget;
        // The crane only for a builder that has one, and at most its whole way: a larger wait would lock the builder.
        unit.BuildArm = unit.Stats.HasBuildArm && Enum.IsDefined((BuildArmPhase)a.BuildArm) ? (BuildArmPhase)a.BuildArm : BuildArmPhase.Down;
        unit.BuildArmTicks = unit.BuildArm switch
        {
            BuildArmPhase.Raising => System.Math.Clamp(a.BuildArmTicks, 0, unit.Stats.BuildArmRaiseTicks),
            BuildArmPhase.Lowering => System.Math.Clamp(a.BuildArmTicks, 0, unit.Stats.BuildArmLowerTicks),
            _ => 0,
        };
        unit.LastWorkTick = a.WorkTick ?? NeverTick;
        unit.LastWorkKind = (UnitOrder)a.WorkKind;
        unit.Harvest = (HarvestState)a.Harvest;
        unit.HarvestTargetId = a.HarvestTarget;
        unit.HarvestCell = ParseCell(a.HarvestCell);
        if (a.Route?.Split(',') is [var set, var routeSource, var routeDestination, var point]) // SimWorld.Routes
        {
            unit.RouteSet = set == "1";
            unit.RouteSource = int.Parse(routeSource, CultureInfo.InvariantCulture);
            unit.RouteDestination = int.Parse(routeDestination, CultureInfo.InvariantCulture);
            unit.HarvestPointSet = point == "1";
        }
        unit.HarvestFacing = a.HarvestFacing - 1;
        unit.Grab = (GrabPhase)a.Grab;
        unit.GrabTicks = a.GrabTicks;
        unit.CraneTicks = a.CraneTicks;
        unit.ContainerLockHolder = a.LockHolder;
        unit.ContainerLockTick = a.LockTick;
        unit.NextLoadingPoint = a.NextLoadingPoint;
        unit.RepairTargetId = a.RepairTarget;
        unit.RepairTicks = a.RepairTicks;
        unit.RepairOperation = (RepairOperation)a.RepairOperation;
        unit.LastRepairedTick = a.RepairedTick ?? NeverTick;
        unit.SupplyPhase = (SupplyPhase)a.SupplyPhase;
        unit.SupplyTargetId = a.SupplyTarget;
        unit.SupplyCenterId = a.SupplyCenter;
        unit.SupplyTicks = a.SupplyTicks;
        unit.SupplyRequested = a.SupplyRequested;
        unit.SupplyQueue.Clear(); // SimWorld.SupplyQueue
        foreach (var entry in a.SupplyQueue ?? [])
        {
            if (entry.Split(':') is [var id, var engine, var tick])
                unit.SupplyQueue.Add(new SupplyRequest(int.Parse(id, CultureInfo.InvariantCulture), engine == "1", int.Parse(tick, CultureInfo.InvariantCulture)));
        }

        unit.SupplyReaction = a.SupplyReaction is { } reaction && Enum.IsDefined((SupplyReaction)reaction) ? (SupplyReaction)reaction : SupplyReaction.Quick;
        unit.SupplyClock = a.SupplyClock;
        unit.SupplyDeliveries.Clear();
        foreach (var entry in a.SupplyDeliveries ?? [])
        {
            if (entry.Split(':') is [var id, var rounds, var cost])
                unit.SupplyDeliveries.Add(new SupplyDelivery(int.Parse(id, CultureInfo.InvariantCulture), int.Parse(rounds, CultureInfo.InvariantCulture),
                    int.Parse(cost, CultureInfo.InvariantCulture)));
        }

        unit.SupplyRefund = a.SupplyRefund;
        unit.RegenBoostTick = a.RegenTick ?? NeverTick;
        unit.LastSuppliedTick = a.SuppliedTick ?? NeverTick;
        unit.BannerSeen = a.Banner & 3; // SimWorld.Experience (the effective level follows in RestoreEntity)
        unit.BannerLevels = a.Banner >> 2;
        UnpackStealth(unit, a.Stealth, a.Jammed); // SimWorld.Stealth
        unit.MineWork = (MineWork)a.MineWork; // SimWorld.Mines
        unit.MineTicks = a.MineTicks;
        unit.MinePlan = MinePlan.Parse(a.MinePlan);
        ApplyScriptActivity(unit, a.Script); // SimWorld.Behaviour
        var weapons = a.Weapons?.Split(';') ?? [];
        for (var i = 0; i < unit.Weapons.Count && i < weapons.Length; i++)
        {
            var values = Longs(weapons[i]);
            // 3 fields at rest; 12 before the held beam's target and the shooter's height were carried; 14 as captured now.
            if (values.Length is not (3 or 12 or 14))
                continue;
            // Clamped, so that a malformed snapshot cannot wrap a count or give a position whose Math.Abs throws (WeaponPace.Moved).
            var weapon = unit.Weapons[i];
            weapon.TurretYaw = (int)System.Math.Clamp(values[0], -MaxShotAngle, MaxShotAngle);
            weapon.Cooldown = (int)System.Math.Clamp(values[1], 0, int.MaxValue);
            // RechargeTicks counts up (RechargeWeapon's ++): a live value never exceeds the delay, and int.MaxValue would overflow.
            // The bound is capped below int.MaxValue, so that a delay of int.MaxValue in the rules cannot overflow it either.
            weapon.RechargeTicks = (int)System.Math.Clamp(values[2], 0, System.Math.Max(System.Math.Min(weapon.Stats.ReloadDelay, int.MaxValue - 1), 1));
            if (values.Length < 12)
                continue; // at rest, or a snapshot before version 11: the weapon aims anew (Combat.WeaponPace)
            weapon.Wake = (int)System.Math.Clamp(values[3], 0, System.Math.Max(weapon.Stats.RecheckTicks - 1, 0));
            weapon.Aimed = values[4] != 0;
            weapon.AimedAt = (int)System.Math.Clamp(values[5], int.MinValue, int.MaxValue);
            weapon.AimFrom = RestoredPoint(values[6], values[7]);
            weapon.AimTo = RestoredPoint(values[8], values[9]);
            weapon.AimToHeight = RestoredHeight(values[10]);
            // Only a beam weapon holds a beam: a crafted save cannot give another weapon a hold.
            // The bound is computed in long and capped: BeamTicks + 1 would overflow at int.MaxValue and make Clamp throw.
            weapon.BeamHold = weapon.Stats.HoldsBeam
                ? (int)System.Math.Clamp(values[11], 0, System.Math.Min((long)System.Math.Max(weapon.Stats.BeamTicks, 0) + 1, int.MaxValue))
                : 0;
            if (values.Length < 14)
            {
                // Before the beam's own target was carried: the beam was held on what the weapon aimed at. The shooter's
                // height at the aim was not carried either, so an aimed weapon on high ground turns once at its next look.
                weapon.BeamTargetId = weapon.BeamHold > 0 ? System.Math.Max(weapon.AimedAt, 0) : 0;
                continue;
            }

            // Only a held beam has one; -1 and -2 are a beam that was cut (Combat.WeaponPace.StepBeam).
            weapon.BeamTargetId = weapon.BeamHold > 0 ? (int)System.Math.Clamp(values[12], WeaponPace.BeamCutEarly, int.MaxValue) : 0;
            weapon.AimFromHeight = RestoredHeight(values[13]);
        }
    }

    /// <summary>A comma-separated list of numbers; empty when the text is empty or any entry is not a number (the entry is skipped).</summary>
    private static long[] Longs(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return [];
        var parts = text.Split(',');
        var values = new long[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i]))
                return [];
        }

        return values;
    }

    /// <summary>
    /// Creates an entity from its carried state (stats from <see cref="StatsResolver"/>), at <paramref name="at"/> when
    /// given (a unit arriving at a landing zone: a new id, idle) or where it stood: then with its id and what it was doing,
    /// when the snapshot has them (version 3). Buildings occupy their footprint again. <paramref name="version"/> is the snapshot's
    /// (<see cref="WorldSnapshot.Version"/>), which decides how its steps are read.
    /// </summary>
    public Unit RestoreEntity(EntitySnapshot e, FixVec2? at = null, int? layer = null, int version = WorldSnapshot.CurrentVersion)
    {
        var stats = Resolve(e.Type);
        var position = at ?? new FixVec2(Fix.FromRaw(e.X), Fix.FromRaw(e.Y));
        var nextId = _nextId;
        var keepId = at == null && e.Id > 0 && !_byId.ContainsKey(e.Id);
        if (keepId)
            _nextId = e.Id;
        var unit = SpawnUnit(e.Type, e.Owner, position, e.Heading, stats, layer ?? e.Layer);
        if (keepId)
            _nextId = System.Math.Max(nextId, e.Id + 1);
        RestoreExperience(unit, e.Kills); // before the hit points: a veteran's maximum is higher (SimWorld.Experience)
        unit.Hp = System.Math.Clamp(e.Hp, 1, System.Math.Max(unit.MaxHp, 1));
        if (e.Shield != null && stats.ShieldOptions.FirstOrDefault(s => s.Id == e.Shield) is { } shield)
        {
            unit.ShieldGenerator = shield;
            unit.Shield = System.Math.Clamp(e.ShieldPoints, 0, shield.Max);
        }

        var rounds = e.Ammo ?? []; // a file may say "Ammo": null
        for (var i = 0; i < unit.Weapons.Count && i < rounds.Count; i++)
        {
            var weapon = unit.Weapons[i];
            // A snapshot is read from disk: the rounds stay within the magazine. A magazine that empties by itself (ReloadDelay above
            // 0, no battery or supply) is refilled only by the shot that leaves it short of a salvo (ConsumeShot), so one restored
            // short of a salvo would never be ready again: it is refilled here, as that shot would.
            weapon.Ammo = System.Math.Clamp(rounds[i], 0, System.Math.Max(weapon.Stats.MagazineSize, 0));
            if (weapon.Stats is { Regenerates: false, NeedsSupply: false, ReloadDelay: > 0 } && LacksSalvo(weapon))
                weapon.Ammo = weapon.Stats.MagazineSize;
        }
        if (at == null && e.Footprint is { Count: > 0 })
        {
            // A snapshot is read from disk: a null list or entry and a short entry are skipped. Cells a little off the grid are
            // kept, as the live building keeps them (a level may place one at its edge); occupancy and levelling bounds-check them.
            // A cell is kept only within FootprintReach of the building's anchor cell and of the grid, and once: no live building
            // holds one farther out (a 4×4 mask lies within 3 cells of its anchor) or twice. So every walk over a footprint stays within
            // a 33 × 33 box around the anchor (a builder's search box spans the footprint's extent), and at most
            // MaxFootprintCells cells are kept (live footprints have at most 16).
            var nav = NavFor(unit.Layer);
            var (ax, ay) = unit.Position.Cell;
            var cells = new List<(int X, int Y)>(System.Math.Min(e.Footprint.Count, MaxFootprintCells));
            var seen = new HashSet<(int X, int Y)>();
            foreach (var c in e.Footprint)
            {
                if (cells.Count == MaxFootprintCells)
                    break;
                if (c is { Length: >= 2 } && c[0] >= -FootprintReach && c[0] < nav.Width + FootprintReach &&
                    c[1] >= -FootprintReach && c[1] < nav.Height + FootprintReach &&
                    System.Math.Abs((long)c[0] - ax) <= FootprintReach && System.Math.Abs((long)c[1] - ay) <= FootprintReach &&
                    seen.Add((c[0], c[1])))
                    cells.Add((c[0], c[1]));
            }

            unit.Footprint = cells;
            foreach (var (x, y) in unit.Footprint)
                nav.Occupy(x, y, true);
            SetOpenCorners(unit); // the corners its mesh keeps open, as when it was placed (they are not in the snapshot)
        }

        unit.UnderConstruction = e.UnderConstruction;
        unit.BuildProgress = Fix.FromRaw(e.BuildProgress);
        unit.SelfBuild = e.SelfBuild;
        // A snapshot is read from disk: the level is kept within the heights' range (LND heights are u16, raw 8.8 units) and a
        // levelling step only for a surface structure under construction that has a level, never negative.
        unit.GroundLevel = e.GroundLevel is { } level && unit.IsStructure ? System.Math.Clamp(level, 0, MaxGroundLevel) : NoGroundLevel;
        unit.LevelStep = unit is { IsStructure: true, UnderConstruction: true, Layer: SurfaceLayer } && unit.GroundLevel != NoGroundLevel ? System.Math.Max(e.LevelStep, 0) : 0;
        unit.Containers = e.Containers;
        unit.WorkProgress = Fix.FromRaw(e.WorkProgress);
        unit.QueueInternal.AddRange(e.Queue);
        unit.ProductionProgress = Fix.FromRaw(e.ProductionProgress);
        unit.ProductionPaid = e.ProductionPaid;
        if (e.ProductionShield != null && e.Queue.Count > 0)
            unit.ProductionShield = Resolve(e.Queue[0]).ShieldOptions.FirstOrDefault(s => s.Id == e.ProductionShield);
        // Older snapshots keep the point without its layer: the building's own.
        unit.RallyPoint = e.Rally is [var rx, var ry, ..] ? InMap(rx, ry) : null;
        unit.RallyLayer = RallyLayerOf(e.Rally is [_, _, var rl] ? rl : null, unit);
        unit.AutoHarvest = e.AutoHarvest;
        unit.AutoRepair = e.AutoRepair;
        unit.SupplyStock = e.SupplyStock;
        if (e.Mines is { } mines && stats.Sapper is { } sapper)
            unit.Mines = System.Math.Clamp(mines, 0, sapper.MaxMines);
        unit.StoredEnergy = System.Math.Clamp(e.Energy, 0, System.Math.Max(stats.Structure is { } structure ? BatteryCapacityOf(structure) : 0, 0));
        unit.SelfDestructTicks = System.Math.Max(e.SelfDestruct, 0);
        unit.ProductionLoop = e.Loop;
        unit.LimitValue = System.Math.Max(e.LimitValue, 0);
        unit.LimitReserved = System.Math.Max(e.LimitReserved, 0);
        ApplyStance(unit, e.Stance); // the unit script's settings (SimWorld.Behaviour)
        unit.AutoCapture = !e.NoAutoCapture;
        unit.UpgradeParts = UpgradeParts.All & ~(UpgradeParts)e.UpgradeOff;
        unit.RepaintColor = e.RepaintColor ?? -1;
        unit.SideColor = e.SideColor ?? -1;
        if (e.Refit != null && e.RefitTicks > 0)
        {
            unit.RefitBlueprint = e.Refit;
            unit.RefitTicks = e.RefitTicks;
        }
        // An add-on's master by id: only where ids are kept (a world snapshot restores every entity with its id; a missing
        // master just leaves the add-on without power, see SimWorld.AddOnPowered).
        if (at == null && e.Id > 0)
            unit.AddOnOf = System.Math.Max(e.AddOnOf, 0);
        if (unit.Stats.Works is WorksKind.Wall or WorksKind.Bridge && at == null)
            _worksCells[unit.Position.Cell] = unit.Id;
        if (at == null && e.Activity is { } activity)
        {
            ApplyActivity(unit, activity, version);
            // A builder's building whose site is not up yet (SimWorld.PlannedSites): kept only for a builder with a build order and
            // a building type the rules know that is not delivered (a delivered type, like the LC buildings, never becomes a plan:
            // PlaceBuilding sends it to the delivery queue, so a plan naming one would put it up around the delivery) and a place
            // (two numbers) whose cells lie on the map, derived again from the type, place and quarter turn (RestoredPlan).
            // Without a usable place the plan is dropped and the builder goes idle on its next tick.
            if (activity.PlanType is { } planType && unit.Stats.CanBuild && unit.Order == UnitOrder.Build && unit.BuildTargetId == 0 &&
                Resolve(planType) is { Structure.DeliveredBy: null, Structure: not null } planStats &&
                RestoredPlan(planType, planStats, activity.PlanCell, FootprintShape.Quarter(activity.PlanHeading)) is { } restored)
            {
                unit.PlannedBuild = restored;
                // The countdown came raw from the file: a builder on its way holds at most the money wait's value (SimWorld.PlannedSites),
                // a larger one would keep it from ever putting the site up.
                unit.RepathCountdown = System.Math.Clamp(unit.RepathCountdown, 0, RepathInterval + ScriptCycleTicks);
            }
        }
        if (at == null && e.Id > 0)
            RestorePower(unit, e); // power networks, headquarters (SimWorld.Power)
        RefreshEffectiveLevel(unit); // its banner marks came with the activity (SimWorld.Experience)
        return unit;
    }

    /// <summary>The world's carried state (see <see cref="WorldSnapshot"/>, version 3); entities in id order.</summary>
    public WorldSnapshot CaptureSnapshot()
    {
        var snapshot = new WorldSnapshot { Tick = Tick, ClockOffset = ClockOffset, DayLengthTicks = DayLengthTicks == TicksPerDay ? null : DayLengthTicks, ClockTickOrigin = ClockTickOrigin == 0 ? null : ClockTickOrigin, Season = Season, Random = Random.State, NextId = _nextId, NextWorksJobId = _nextWorksJobId, PowerSequence = _powerSequence };
        var index = new Dictionary<int, int>();
        foreach (var unit in _units)
        {
            if (!unit.IsAlive)
                continue;
            index[unit.Id] = snapshot.Entities.Count;
            var entity = CaptureEntity(unit);
            entity.Id = unit.Id;
            entity.Activity = CaptureActivity(unit);
            CapturePower(unit, entity); // power networks, headquarters (SimWorld.Power)
            snapshot.Entities.Add(entity);
        }

        foreach (var player in _players.Values.OrderBy(p => p.Id))
        {
            var research = player.Research;
            snapshot.Players.Add(new PlayerSnapshot
            {
                Id = player.Id, Money = player.Money,
                Research = research.CompletedInternal.Order().Select(NameOfResearch).OfType<string>().ToList(),
                ResearchQueue = research.QueueInternal.Select(NameOfResearch).OfType<string>().ToList(),
                ResearchEntries = research.QueueInternal.Count > 0
                    ? research.QueueInternal.Select(id => NameOfResearch(id) is { } name && research.EntriesInternal.TryGetValue(id, out var e)
                        ? string.Create(System.Globalization.CultureInfo.InvariantCulture,
                            $"{name}:{e.Price}:{e.TimeLeft}:{e.TimeTotal}:{e.PaidBy[0]}:{e.PaidBy[1]}:{e.PaidBy[2]}:{e.PaidBy[3]}")
                        : null).OfType<string>().ToList()
                    : null,
                ResearchPayment = research.QueueInternal.Count > 0 || research.CentresTotal > 0 || research.Ascending ||
                                  research.PayCountdown != 0 || research.PartSize != 0 || research.Starved || research.Running >= 0 ||
                                  System.Array.Exists(research.PendingRefunds, r => r != 0)
                    ? [
                        research.PayCountdown, research.PartSize, research.Starved ? 1 : 0, research.Ascending ? 1 : 0,
                        .. research.CentresBy, .. research.PendingRefunds,
                    ]
                    : null,
                ResearchRunning = research.Running >= 0 ? NameOfResearch(research.Running) : null,
                ResearchPaused = research.PausedInternal.Count > 0
                    ? research.QueueInternal.Where(research.PausedInternal.Contains).Select(NameOfResearch).OfType<string>().ToList()
                    : null,
                ResearchDisabled = research.Disabled.Select(NameOfResearch).OfType<string>().Order(StringComparer.Ordinal).ToList(),
                ResearchAnnounced = CaptureResearchAnnounced(player.Id),
                PowerProduced = player.PowerProduced, PowerNeeded = player.PowerNeeded, Defeated = player.Defeated,
                DeliveryClock = player.DeliveryClock, Deliveries = CaptureDeliveryOrders(player), // SimWorld.LcDelivery
                RearmTurn = player.RearmTurn, // SimWorld.Rearm
            });
        }

        for (var y = 0; y < Resources.Height; y++)
        {
            for (var x = 0; x < Resources.Width; x++)
            {
                if (Resources[x, y] > 0)
                    snapshot.Ore.Add([y * Resources.Width + x, Resources[x, y]]);
            }
        }

        snapshot.Explored = Encode(Vision.ExploredMasks);
        if (HasUnderground)
            snapshot.ExploredUnderground = Encode(UndergroundVision.ExploredMasks);
        foreach (var link in _laserLinks)
        {
            if (index.TryGetValue(link.TowerA, out var a) && index.TryGetValue(link.TowerB, out var b))
                snapshot.LaserLinks.Add([a, b]);
        }

        foreach (var unit in _units)
        {
            if (unit.TeleportDestinationId != 0 && index.TryGetValue(unit.Id, out var from) && index.TryGetValue(unit.TeleportDestinationId, out var to))
                snapshot.TeleportLinks.Add([from, to]); // SimWorld.Teleport
        }

        if (_scripting != null)
        {
            foreach (var player in _scripting.Players.OrderBy(p => p.Player))
            {
                foreach (var (slot, id) in player.ScriptUnits)
                {
                    if (index.TryGetValue(id, out var i))
                        snapshot.ScriptUnits.Add([player.Player, slot, i]);
                }

                if (!player.MilitaryUnitsLimitEnabled || player.MilitaryUnitsLimit != Earth2150.Simulation.Scripting.PlayerScriptState.DefaultMilitaryUnitsLimit)
                    snapshot.UnitLimits.Add([player.Player, player.MilitaryUnitsLimitEnabled ? 1 : 0, player.MilitaryUnitsLimit]);
            }
        }

        foreach (var (player, zone) in _activeZones)
        {
            if (index.TryGetValue(zone, out var i))
                snapshot.ActiveLandingZones.Add([player, i]);
        }

        CaptureGround(snapshot, index);
        CaptureActivities(snapshot);
        CaptureStatistics(snapshot); // SimWorld.Statistics
        CaptureMines(snapshot); // SimWorld.Mines
        CaptureDiplomacy(snapshot); // SimWorld.Diplomacy
        snapshot.SuperWeapons = CaptureSuperWeapons(); // SimWorld.SuperWeapons
        return snapshot;
    }

    /// <summary>
    /// The ground the players changed (<see cref="WorldSnapshot"/> version 2): terraformed vertices and the ground costs
    /// they re-derived, dug trenches and tunnel cells, connected entrances, works orders and bridge decks.
    /// </summary>
    private void CaptureGround(WorldSnapshot snapshot, Dictionary<int, int> index)
    {
        if (Heights != null)
        {
            snapshot.Heights.AddRange(Heights.Changes.Select(c => new[] { c.Index, c.Height }));
            snapshot.PaintedVertices.AddRange(Heights.Painted);
            snapshot.HeightsRevision = Heights.Revision;
        }

        foreach (var cell in _rederivedCells.Order())
        {
            int x = cell % Nav.Width, y = cell / Nav.Width;
            snapshot.GroundCosts.Add([cell, Nav.GroundCostAt(x, y), Nav.GroundClassAt(x, y), Nav.IsSubmerged(x, y) ? 2 : Nav.IsWater(x, y) ? 1 : 0, Nav.GroundStepsAt(x, y)]);
        }

        // Trench orders in progress go on (version 3), so their undug cells stay taken.
        snapshot.Trenches.AddRange(_trenchCells.Select(c => c.Y * Nav.Width + c.X).Order());
        foreach (var (cell, id) in _dugCells)
            snapshot.Tunnels.Add([cell, id]);
        snapshot.TunnelHash = _tunnelHash;
        snapshot.LinkedEntrances.AddRange(_linkedEntrances.Where(index.ContainsKey).Select(id => index[id]).Order());
        foreach (var job in _worksJobs)
        {
            var sites = job.SitesInternal.Where(index.ContainsKey).Select(id => index[id]).ToList();
            if (sites.Count == 0)
                continue;
            snapshot.WorksJobs.Add([job.Player, (int)job.Kind, .. sites]);
            snapshot.WorksJobIds.Add(job.Id);
        }

        foreach (var unit in _units)
        {
            if (!index.TryGetValue(unit.Id, out var i))
                continue;
            if (_bridgeDecks.ContainsKey(unit.Id))
                snapshot.BridgeDecks.Add([i]);
            if (_bridgePieces.TryGetValue(unit.Id, out var piece))
                snapshot.BridgePieces.Add([i, piece.Height, piece.End]);
        }
    }

    /// <summary>
    /// Everything in progress (version 3): works queues, flatten, trench and dig orders, shots, units heading for a
    /// landing zone, transport bases' and space ports' state, the transporters, vision and script reveals, ore found
    /// unreachable, the defeat bookkeeping and commands not applied yet.
    /// </summary>
    private void CaptureActivities(WorldSnapshot snapshot)
    {
        foreach (var (builder, jobs) in _builderJobs.OrderBy(kv => kv.Key))
        {
            if (jobs.Count > 0)
                snapshot.BuilderJobs.Add([builder, .. jobs]);
        }

        foreach (var job in _terraformJobs.Values)
        {
            snapshot.TerraformJobs.Add(new TerraformJobSnapshot
            {
                Id = job.Id, Player = job.Player, Kind = (int)job.Kind, Cells = CellsText(job.Cells) ?? "", TicksPerCell = job.TicksPerCell,
                Index = job.Index, Progress = job.Progress,
                Targets = string.Join(';', job.Targets.OrderBy(t => t.Key.Y).ThenBy(t => t.Key.X).Select(t => $"{t.Key.X},{t.Key.Y},{t.Value}")),
            });
        }

        // Builders of one dig order share it.
        var orders = new List<(DigOrder Order, DigOrderSnapshot Snapshot)>();
        foreach (var (builder, order) in _digOrders)
        {
            var known = orders.FindIndex(o => ReferenceEquals(o.Order, order));
            if (known >= 0)
            {
                orders[known].Snapshot.Builders.Add(builder);
                continue;
            }

            orders.Add((order, new DigOrderSnapshot
            {
                Builders = [builder], Cells = CellsText(order.Cells) ?? "", TunnelId = order.TunnelId, TicksPerCell = order.TicksPerCell,
                Index = order.Index, Progress = order.Progress, Cancelled = order.Cancelled,
            }));
        }

        snapshot.DigOrders.AddRange(orders.Select(o => o.Snapshot));
        foreach (var projectile in _projectiles)
        {
            var shooterType = projectile.ShooterType.Length > 0 ? projectile.ShooterType : Find(projectile.ShooterId)?.TypeId ??
                              _units.FirstOrDefault(u => u.Stats.Weapons.Contains(projectile.Weapon))?.TypeId;
            if (shooterType == null)
                continue; // its weapon cannot be found again (the shooter type is gone): the shot is lost
            snapshot.Projectiles.Add(new ProjectileSnapshot
            {
                Id = projectile.Id, Owner = projectile.Owner, Shooter = projectile.ShooterId, ShooterType = shooterType, Weapon = projectile.Weapon.Id,
                TargetUnit = projectile.TargetUnitId, TargetX = projectile.Target.X.Raw, TargetY = projectile.Target.Y.Raw,
                X = projectile.Position.X.Raw, Y = projectile.Position.Y.Raw, Layer = projectile.Layer, Count = projectile.Count,
                Damage = projectile.Damage, Homing = projectile.Homing, AimHeight = projectile.AimHeight.Raw,
                Flight = (int)projectile.Flight, WeaponIndex = projectile.WeaponIndex, AimTarget = projectile.AimTargetId,
                TargetHeight = projectile.TargetHeight.Raw,
                Height = projectile.Height.Raw, Velocity = [projectile.Velocity.X.Raw, projectile.Velocity.Y.Raw, projectile.VelocityUp.Raw],
                Yaw = projectile.Yaw, Pitch = projectile.Pitch, PitchStep = projectile.PitchStep, TicksLeft = projectile.TicksLeft,
                Age = projectile.Age, Phase = projectile.Phase, PhaseTicks = projectile.PhaseTicks, GuidanceTicks = projectile.GuidanceTicks,
                Dealt = projectile.Dealt, AreaRadius = projectile.AreaRadius.Raw,
                Origin = projectile.Flight == ShotFlight.Ballistic
                    ? [projectile.Origin.X.Raw, projectile.Origin.Y.Raw, projectile.OriginHeight.Raw, projectile.Path.ToHeight.Raw]
                    : [projectile.Origin.X.Raw, projectile.Origin.Y.Raw, projectile.OriginHeight.Raw],
                Remaining = projectile.Remaining.Raw, Near = projectile.Near, Struck = projectile.Struck?.ToArray() ?? [],
            });
        }

        foreach (var (id, destination) in _travelling)
            snapshot.Travelling.Add([id, destination]);
        foreach (var (id, store) in _shipStores)
            snapshot.ShipStores.Add([id, store]);
        foreach (var (player, port) in _spacePorts)
            snapshot.SpacePorts.Add([player, port.Store, port.Launched, port.Launches, port.LastLaunchTick]);
        foreach (var (player, credits) in _transporterCredits)
            snapshot.TransporterCredits.Add([player, credits]);
        foreach (var (owner, t) in _transporters)
        {
            snapshot.Transporters.Add(new TransporterSnapshot
            {
                Owner = owner, Unit = t.UnitId, Phase = (int)t.Phase, PhaseTick = t.PhaseTick, Destination = t.Destination,
                QueuedDestination = t.QueuedDestination, Credits = t.Credits,
                Cargo = t.CargoInternal.Select(c => new TransporterCargoSnapshot { World = c.World, Id = c.Id, Unit = c.Unit }).ToList(),
            });
        }

        if (_nextPlatoonId != 1)
        {
            snapshot.NextPlatoonId = _nextPlatoonId;
            snapshot.Platoons = [];
            foreach (var platoon in _platoonOrder)
            {
                snapshot.Platoons.Add(new PlatoonSnapshot
                {
                    Id = platoon.Id, Owner = platoon.Owner, Kind = (int)platoon.Kind, Flags = (int)platoon.Flags, Mode = (int)platoon.MovementMode,
                    Lights = (int)platoon.Lights, Banner = platoon.Banner, Number = platoon.Number, Order = (int)platoon.Order,
                    TargetX = platoon.TargetCell.X, TargetY = platoon.TargetCell.Y, TargetLayer = platoon.TargetLayer, TargetUnit = platoon.TargetUnitId,
                    Members = platoon.MembersInternal.Select(m => new[] { m.UnitId, m.Dx, m.Dy, (int)m.Flags }).ToList(),
                    Motion = (int)platoon.Motion, GoalX = platoon.GoalCell.X, GoalY = platoon.GoalCell.Y, GoalLayer = platoon.GoalLayer,
                    StartX = platoon.ChunkStart.X, StartY = platoon.ChunkStart.Y, EndX = platoon.ChunkEnd.X, EndY = platoon.ChunkEnd.Y,
                    Steps = platoon.ChunkCount == 0 ? null : string.Concat(platoon.ChunkCodes.Take(platoon.ChunkCount).Select(c => (char)('0' + c))),
                    MoveFlags = (int)platoon.MoveFlags, Deadline = platoon.Deadline, Settles = platoon.Settles,
                    Engagement = (int)platoon.Engagement, EngageTarget = platoon.EngageTargetId, Attacker = platoon.AttackerId,
                    Queue = platoon.QueueInternal.Count == 0 ? null : platoon.QueueInternal.Select(CommandCodec.ToJson).ToList(),
                });
            }
        }

        snapshot.Deliveries = CaptureDeliveryFlights(); // SimWorld.LcDelivery
        foreach (var reveal in _reveals)
            snapshot.Reveals.Add([reveal.Viewers, reveal.X, reveal.Y, reveal.Radius, reveal.Until, reveal.Layer]);
        snapshot.Visible = Encode(Vision.VisibleMasks);
        if (HasUnderground)
            snapshot.VisibleUnderground = Encode(UndergroundVision.VisibleMasks);
        snapshot.VisionTick = Vision.UpdatedTick;
        snapshot.VisionDirty = _visionDirty;
        foreach (var unit in _units)
        {
            if (unit.Dark)
                snapshot.DarkUnits.Add([unit.Id, unit.DarkSeenBy]);
        }
        for (var movement = 0; movement < _unreachableOreCells.Length; movement++)
        {
            if (_unreachableOreCells[movement] is not { } cells)
                continue;
            for (var i = 0; i < cells.Length; i++)
            {
                if (cells[i])
                    snapshot.UnreachableOre.Add([movement, i % Nav.Width, i / Nav.Width]);
            }
        }

        foreach (var (movement, x, y) in _unreachableOre.OrderBy(o => (int)o.Item1).ThenBy(o => o.Item3).ThenBy(o => o.Item2))
            snapshot.UnreachableOre.Add([(int)movement, x, y]);
        snapshot.EverHadEntities.AddRange(_everHadEntities.Order());
        snapshot.Winners.AddRange(Winners);
        snapshot.Pending.AddRange(_pending.Select(CommandCodec.ToJson));
    }

    /// <summary>
    /// Gives a freshly loaded level the ground of a snapshot (before its entities come back): heights with their
    /// revision, the re-derived ground costs and classes, trenches, and the dug tunnel cells with the tunnels' hash.
    /// </summary>
    private void RestoreGround(WorldSnapshot snapshot)
    {
        var cells = Nav.Width * Nav.Height;
        var baked = snapshot.Version >= WorldSnapshot.PassabilityVersion;
        if (Heights != null && (snapshot.Heights?.Count > 0 || snapshot.PaintedVertices?.Count > 0 || snapshot.HeightsRevision != 0))
        {
            var changes = (snapshot.Heights ?? []).Where(h => h is { Length: 2 }).Select(h => (Index: h[0], Height: h[1])).ToList();
            Heights.Restore(changes, baked ? snapshot.PaintedVertices ?? [] : changes.Select(c => c.Index).ToList(), snapshot.HeightsRevision);
        }

        // As RebakeCells does in the running game: a world put together without a bake (tests) holds steps once a bake changed a cell.
        if (Heights != null && !Nav.HasSteps && snapshot.GroundCosts is { Count: > 0 })
            Nav.EnableSteps();

        // A snapshot is read from disk: a null list is an empty one, and only values the bake gives (TerrainBake) are kept, as a cast to
        // byte would turn 256 into blocked and 266 into normal, a cost the hash does not see.
        foreach (var entry in snapshot.GroundCosts ?? [])
        {
            if (entry is not { Length: 2 or 3 or 5 } || entry[0] < 0 || entry[0] >= cells ||
                (entry[1] != NavGrid.Normal && entry[1] != TerrainBake.SteepCost && entry[1] != NavGrid.Blocked))
                continue;
            int cell = entry[0], x = cell % Nav.Width, y = cell / Nav.Width;
            // Before version 13 the port's own limits decided: the cell and its steps are baked by the original's.
            if (!baked && Heights is { } heights)
            {
                RebakeCells(heights, x, y, x, y);
                continue;
            }

            // What the live world had: it follows the heights only where the cell was baked again, not wherever a vertex moved
            // since. An unknown class, water or step leaves what the freshly loaded level gave the cell.
            var water = entry.Length == 5 && entry[3] is >= 0 and <= 2 ? entry[3] : Nav.IsSubmerged(x, y) ? 2 : Nav.IsWater(x, y) ? 1 : 0;
            var cellClass = entry.Length >= 3 && NavGrid.IsGroundClass(entry[2]) ? (byte)entry[2] : Nav.GroundClassAt(x, y);
            Nav.SetGround(x, y, new TerrainBake.Ground((byte)entry[1], cellClass, water != 0, water == 1));
            if (entry.Length == 5 && entry[4] is >= 0 and <= NavGrid.AllSteps && Nav.HasSteps)
                Nav.SetGroundSteps(x, y, (byte)entry[4]);
            _rederivedCells.Add(cell);
        }

        foreach (var cell in snapshot.Trenches)
        {
            if (cell >= 0 && cell < cells)
                _trenchCells.Add((cell % Nav.Width, cell / Nav.Width));
        }

        if (!HasUnderground)
            return;
        foreach (var entry in snapshot.Tunnels)
        {
            if (entry is [var cell, var id] && cell >= 0 && cell < cells)
                OpenTunnelCell(cell % Nav.Width, cell / Nav.Width, (byte)id);
        }

        _tunnelHash = snapshot.TunnelHash;
    }

    /// <summary>
    /// The deck heights and ends of the bridges of a snapshot from before version 13, which carried neither: as their orders would lay them
    /// now. An end piece stands on dry ground at the end of its order's cells, the way its own heading faces.
    /// </summary>
    private void PlanOldBridges()
    {
        var cells = new List<(int X, int Y)>();
        foreach (var job in _worksJobs)
        {
            if (job.Kind != WorksKind.Bridge)
                continue;
            cells.Clear();
            foreach (var id in job.SitesInternal)
            {
                if (Find(id) is { } site)
                    cells.Add(site.Position.Cell);
            }

            if (cells.Count == 0)
                continue;
            var height = BridgeDeckHeight(cells);
            int minX = cells.Min(c => c.X), maxX = cells.Max(c => c.X), minY = cells.Min(c => c.Y), maxY = cells.Max(c => c.Y);
            foreach (var id in job.SitesInternal)
            {
                if (Find(id) is not { } site)
                    continue;
                // Only a piece of an end type has a way out, and it faces outwards (PlanBridge), so its own heading names it: a span of
                // a narrow bridge faces the way an end piece does. The cells left only rule out an axis the bridge clearly does not run
                // along: a bridge is at most two lanes wide, so one that spans three rows or more along an axis does not run along the
                // other. A stub of up to two rows keeps both.
                var (x, y) = site.Position.Cell;
                var alongX = maxY - minY < 2;
                var alongY = maxX - minX < 2;
                var end = Nav.IsWater(x, y) || IsBridgeSpan(site) ? NavGrid.EndNone
                    : FootprintShape.Quarter(site.Heading) switch
                    {
                        0 when alongX && x == maxX => NavGrid.EndEast,
                        0x8000 when alongX && x == minX => NavGrid.EndWest,
                        0x4000 when alongY && y == maxY => NavGrid.EndSouth,
                        0xC000 when alongY && y == minY => NavGrid.EndNorth,
                        _ => NavGrid.EndNone,
                    };
                _bridgePieces[id] = (height, end);
            }
        }
    }

    /// <summary>
    /// Whether the piece is of a span's type of the bridge pieces of a builder in the world. With no such builder left it is not known
    /// to be one, and its heading decides alone: a whole bridge keeps its ways out.
    /// </summary>
    private bool IsBridgeSpan(Unit piece)
    {
        foreach (var unit in _units)
        {
            if (unit.Stats.Builder?.Bridge is { } set && (piece.TypeId == set.NarrowSpan || piece.TypeId == set.WideSpan))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Replaces the entities of a freshly loaded level with a snapshot's (the level's own units and buildings are
    /// removed), and restores money, research, ore, explored cells, laser fences and script units; a snapshot of
    /// <see cref="WorldSnapshot.ExactVersion"/> on also everything in progress, the tick and the random state, so the world
    /// goes on exactly. Units of a snapshot from before <see cref="WorldSnapshot.CellsVersion"/> are set on their cells. The
    /// grid of who holds which cell is built at once. Returns the new entities in snapshot order. Call before the first step.
    /// </summary>
    public IReadOnlyList<Unit> ApplySnapshot(WorldSnapshot snapshot)
    {
        var exact = snapshot.Version >= WorldSnapshot.ExactVersion;
        foreach (var unit in _units.ToList())
            ScriptRemoveUnit(unit.Id);
        _platoons.Clear(); // a snapshot brings its own (the removals above have emptied them anyway)
        RebuildPlatoonOrder();
        _nextPlatoonId = 1;
        foreach (var link in _laserLinks.Where(l => l.Active))
        {
            foreach (var (x, y) in link.Cells)
                Nav.Occupy(x, y, false);
        }

        foreach (var deck in _bridgeDecks.Values)
        {
            Nav.SetDeck(deck.X, deck.Y, false);
        }

        _laserLinks.Clear();
        LaserLinksVersion++; // the active links above are gone without switching off (the presentation follows the counter)
        _bridgeDecks.Clear();
        _bridgePieces.Clear();
        _worksCells.Clear();
        _worksJobs.Clear();
        _worksJobBySite.Clear();
        _builderJobs.Clear();
        _linkedEntrances.Clear();
        if (exact)
        {
            // The season sets the units' base laser heat (AmbientTemperature): restored before anything reads it. An older snapshot
            // carried it with the super weapons (which exist only then; none: the world keeps its own).
            if ((snapshot.Season ?? snapshot.SuperWeapons?.Season) is { } season)
                Season = System.Math.Clamp(season, 0, 7);
            // The length of day before the batteries (their capacity follows it, BatteryCapacityOf); none saved: the original's.
            DayLengthTicks = snapshot.DayLengthTicks is not { } length ? TicksPerDay
                : length <= 0 ? 0
                : System.Math.Clamp(length, MinDayLengthTicks, MaxDayLengthTicks);
            // The origin ClockOffset is relative to (restored before RestoreActivities applies it). Kept within ±int.MaxValue: a
            // tick is an int, so (tick + origin) × 16384 stays far from a long's overflow whatever a malformed snapshot holds.
            ClockTickOrigin = snapshot.ClockTickOrigin is { } origin ? System.Math.Clamp(origin, -(long)int.MaxValue, int.MaxValue) : 0;
            foreach (var projectile in _projectiles)
                ReturnStruck(projectile);
            _projectiles.Clear();
            _terraformJobs.Clear();
            _trenchJobs.Clear();
            _digOrders.Clear();
            _travelling.Clear();
            _shipStores.Clear();
            _transporters.Clear();
            _reveals.Clear();
            _everHadEntities.Clear();
            _pending.Clear();
        }

        RestoreGround(snapshot);

        var restored = snapshot.Entities.Select(e => RestoreEntity(e, version: snapshot.Version)).ToList();

        Unit? Restored(int i) => i >= 0 && i < restored.Count ? restored[i] : null;
        // Works: the orders' pieces (a bridge's pieces share one deck), the finished bridges' decks, connected entrances.
        for (var j = 0; j < snapshot.WorksJobs.Count; j++)
        {
            var entry = snapshot.WorksJobs[j];
            if (entry.Length < 3)
                continue;
            var id = exact && j < snapshot.WorksJobIds.Count ? snapshot.WorksJobIds[j] : _nextWorksJobId++;
            var job = new WorksJob { Id = id, Player = entry[0], Kind = (WorksKind)entry[1] };
            foreach (var site in entry.Skip(2).Select(Restored).OfType<Unit>())
            {
                if (_worksJobBySite.TryAdd(site.Id, job))
                    job.SitesInternal.Add(site.Id);
            }

            if (job.SitesInternal.Count > 0)
                _worksJobs.Add(job);
        }

        foreach (var entry in snapshot.BridgePieces ?? [])
        {
            if (entry is [var i, var height, var end] && height is >= 0 and <= MaxGroundLevel && end is >= NavGrid.EndNone and <= NavGrid.EndEast &&
                Restored(i) is { Stats.Works: WorksKind.Bridge } piece)
                _bridgePieces[piece.Id] = (height, end);
        }

        if (snapshot.Version < WorldSnapshot.PassabilityVersion)
            PlanOldBridges();
        foreach (var entry in snapshot.BridgeDecks)
        {
            if (entry is not { Length: 1 or 2 } || Restored(entry[0]) is not { Stats.Works: WorksKind.Bridge, UnderConstruction: false } piece)
                continue;
            var (x, y) = piece.Position.Cell;
            var (height, end) = BridgePieceOf(piece);
            _bridgePieces[piece.Id] = (height, end); // kept for the next save, as UpdateWorks does
            _bridgeDecks[piece.Id] = (x, y);
            Nav.SetDeck(x, y, true, height, end);
        }

        foreach (var i in snapshot.LinkedEntrances)
        {
            if (Restored(i) is { } entrance)
                _linkedEntrances.Add(entrance.Id);
        }
        foreach (var p in snapshot.Players)
        {
            var player = Player(p.Id);
            player.Money = p.Money;
            RestoreDeliveryOrders(player, p); // SimWorld.LcDelivery
            player.RearmTurn = p.RearmTurn; // SimWorld.Rearm
            var research = player.Research;
            foreach (var name in p.Research)
            {
                if (ResearchIdOf(name) is { } id)
                    research.CompletedInternal.Add(id);
            }

            research.QueueInternal.Clear();
            foreach (var name in p.ResearchQueue)
            {
                if (ResearchIdOf(name) is { } id)
                    research.QueueInternal.Add(id);
            }

            research.PausedInternal.Clear();
            foreach (var name in p.ResearchPaused ?? [])
            {
                if (ResearchIdOf(name) is { } id && research.QueueInternal.Contains(id))
                    research.PausedInternal.Add(id);
            }

            RestoreResearchPayment(research, p);
            RestoreResearchDisabled(research, p);
            foreach (var name in p.ResearchAnnounced ?? [])
            {
                if (ResearchIdOf(name) is { } id)
                    _deferredEvents.Add(new ResearchCompleted(exact ? snapshot.Tick : Tick, p.Id, id)); // goes out with the first step
            }

            research.Current = FindCurrentResearch(research);
            if (!exact)
                continue;
            player.PowerProduced = p.PowerProduced;
            player.PowerNeeded = p.PowerNeeded;
            player.Defeated = p.Defeated;
        }

        Resources.Restore(snapshot.Ore);
        if (Decode(snapshot.Explored, Vision.Width * Vision.Height) is { } explored)
            Vision.RestoreExplored(explored);
        if (HasUnderground && Decode(snapshot.ExploredUnderground, UndergroundVision.Width * UndergroundVision.Height) is { } below)
            UndergroundVision.RestoreExplored(below);
        foreach (var link in snapshot.LaserLinks)
        {
            if (link is [var a, var b] && a >= 0 && b >= 0 && a < restored.Count && b < restored.Count)
                LinkLaserTowers(restored[a].Id, restored[b].Id);
        }

        foreach (var link in snapshot.TeleportLinks)
        {
            if (link is [var from, var to] && from >= 0 && to >= 0 && from < restored.Count && to < restored.Count)
                LinkTeleporters(restored[from].Id, restored[to].Id); // SimWorld.Teleport
        }

        UpdateLaserBeams(); // the beams of finished fences stand at once, as they did

        foreach (var entry in snapshot.ScriptUnits)
        {
            if (entry is [var player, var slot, var i] && i >= 0 && i < restored.Count)
                Scripting.Player(player).SetScriptUnit(slot, restored[i].Id);
        }

        foreach (var entry in snapshot.UnitLimits)
        {
            if (entry is not [var player, var enabled, var limit])
                continue;
            var script = Scripting.Player(player);
            script.MilitaryUnitsLimitEnabled = enabled != 0;
            script.MilitaryUnitsLimit = limit;
        }

        _activeZones.Clear();
        foreach (var entry in snapshot.ActiveLandingZones)
        {
            if (entry is [var player, var i] && Restored(i) is { } zone)
                _activeZones[player] = zone.Id;
        }

        if (exact)
        {
            RestoreActivities(snapshot, restored);
            RestoreSuperWeapons(snapshot.SuperWeapons); // SimWorld.SuperWeapons
        }

        RestoreStatistics(snapshot); // SimWorld.Statistics
        RestoreMines(snapshot); // SimWorld.Mines
        RestoreDiplomacy(snapshot, exact); // SimWorld.Diplomacy
        if (snapshot.Version < WorldSnapshot.SmeltPayVersion)
        {
            // A refinery paid at the end of the smelting then: nothing of the container in hand has been paid yet (SimWorld.Containers).
            foreach (var unit in restored)
            {
                if (unit.Stats.Structure?.Role == StructureRole.Refinery)
                    unit.WorkProgress = Fix.Zero;
            }
        }

        var beforeCells = snapshot.Version < WorldSnapshot.CellsVersion;
        if (beforeCells)
        {
            // Units moved freely then and stood anywhere in a cell: they are set on its centre, as steps need (SimWorld.Cells).
            foreach (var unit in restored)
            {
                if (!unit.IsStructure)
                    PlaceUnit(unit, unit.Position.Cell);
            }
        }

        if (snapshot.Version < WorldSnapshot.AirSegmentsVersion)
        {
            // No heights in it: they come from the bands, now that the bridges' decks stand too (SimWorld.Air).
            foreach (var unit in restored)
                RestoreAirHeights(unit, null);
        }

        RebuildUnitCells(); // who holds which cell, for whatever asks before the first step (the computer players, the HUD, scripts)
        StampStructureCells(); // which building stands where: the line of fire reads it (SimWorld.Projectiles)
        if (beforeCells)
        {
            // A way that no longer goes on from the cell the unit was set on is planned again from there.
            foreach (var unit in restored)
            {
                if (!unit.IsStructure && unit.Stats.Movement != MovementClass.Air && unit.LiftTicks == 0 && unit.PathIndex < unit.Path.Count &&
                    !NextToOrOn(unit.Position.Cell, unit.Path[unit.PathIndex]))
                    ReplanToPathEnd(unit);
            }
        }

        return restored;
    }

    /// <summary>
    /// The weapon of a restored shot: the object its shooter carries (the weapon at the saved index, when the shooter is still
    /// of the saved type and the id matches), else the one the saved type has there, else the type's first with that id; null
    /// when none is left. Nothing compares the object by reference: a beam checks the shooter's type and the weapon's id,
    /// the missile defence reads <see cref="WeaponStats.Interceptable"/> by value.
    /// </summary>
    private WeaponStats? ShotWeaponOf(ProjectileSnapshot p)
    {
        if (Find(p.Shooter) is { } shooter && shooter.TypeId == p.ShooterType && (uint)p.WeaponIndex < (uint)shooter.Weapons.Count &&
            shooter.Weapons[p.WeaponIndex].Stats.Id == p.Weapon)
            return shooter.Weapons[p.WeaponIndex].Stats;
        var weapons = Resolve(p.ShooterType).Weapons;
        if ((uint)p.WeaponIndex < (uint)weapons.Count && weapons[p.WeaponIndex].Id == p.Weapon)
            return weapons[p.WeaponIndex];
        for (var i = 0; i < weapons.Count; i++)
        {
            if (weapons[i].Id == p.Weapon)
                return weapons[i];
        }

        return null;
    }

    /// <summary>The most a restored shot's or missile's height or speed may be, either way (512 cells: above the highest ground a heightmap holds, 255).</summary>
    private const long MaxShotHeightRaw = 512L << Fix.FractionBits;

    /// <summary>
    /// The most a restored pitch or pitch step may be, either way: two full turns of binary angle. A grenade's step can reach
    /// 2 × (barrel pitch − aim pitch) in one tick (up to 1.5 turns for a barrel at ±90°), so live values stay inside, and
    /// Math.Abs of a difference of two such values cannot overflow.
    /// </summary>
    private const int MaxShotAngle = 2 * BinaryAngle.FullTurn;

    /// <summary>The most damage per projectile a restored shot may carry (live values are hundreds; experience adds a few hundred percent).</summary>
    private const int MaxShotDamage = 1_000_000;

    /// <summary>The margin outside the map a restored point may lie, in cells. A shot is removed in the tick it leaves the map, so no live shot is outside it: the margin only absorbs malformed saved input.</summary>
    private const int ShotMapMargin = 4;

    /// <summary>A restored shot's or missile's point on the ground, clamped to the map and a margin of a few cells around it (a malformed snapshot cannot place it far outside).</summary>
    private FixVec2 RestoredPoint(long x, long y) =>
        new(Fix.FromRaw(System.Math.Clamp(x, -(long)ShotMapMargin << Fix.FractionBits, (long)(Nav.Width + ShotMapMargin) << Fix.FractionBits)),
            Fix.FromRaw(System.Math.Clamp(y, -(long)ShotMapMargin << Fix.FractionBits, (long)(Nav.Height + ShotMapMargin) << Fix.FractionBits)));

    /// <summary>A restored height or speed, clamped to ±<see cref="MaxShotHeightRaw"/> (so that no value of it reaches <c>long.MinValue</c>, whose Math.Abs throws).</summary>
    private static Fix RestoredHeight(long raw) => Fix.FromRaw(System.Math.Clamp(raw, -MaxShotHeightRaw, MaxShotHeightRaw));

    /// <summary>Everything in progress of an exact snapshot (see <see cref="CaptureActivities"/>), the tick and the random state.</summary>
    private void RestoreActivities(WorldSnapshot snapshot, List<Unit> restored)
    {
        Tick = snapshot.Tick;
        ClockOffset = (int)(((long)snapshot.ClockOffset % TicksPerDay + TicksPerDay) % TicksPerDay); // as SetClockTick: any int in a malformed snapshot
        // The entities were restored under the clock the world had before; with the saved one the air's floor is another (see ApplyActivity).
        // Only a unit without a saved value (an older snapshot) takes the floor again.
        for (var i = 0; i < restored.Count && i < snapshot.Entities.Count; i++)
        {
            if (snapshot.Entities[i].Activity?.Untouched == null)
                restored[i].UntouchedHeat = System.Math.Min(restored[i].Temperature, BaseHeat(restored[i].Stats.CalorificCapacity, AmbientTemperature));
        }
        Random.Restore(snapshot.Random);
        _nextId = System.Math.Max(snapshot.NextId, restored.Count > 0 ? restored.Max(u => u.Id) + 1 : 1);
        _nextWorksJobId = System.Math.Max(snapshot.NextWorksJobId, _nextWorksJobId);
        _powerSequence = System.Math.Max(snapshot.PowerSequence, _powerSequence);

        foreach (var entry in snapshot.BuilderJobs)
        {
            if (entry.Length >= 2)
                _builderJobs[entry[0]] = entry.Skip(1).ToList();
        }

        foreach (var j in snapshot.TerraformJobs)
        {
            var targets = new Dictionary<(int X, int Y), int>();
            foreach (var target in j.Targets.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                // A snapshot is read from disk: a target height outside the heights' range (u16, raw 8.8) is skipped, as
                // TerrainHeights.Restore skips one (the levelling's differences are taken in int).
                if (Ints(target) is [var x, var y, var height] && (uint)height <= MaxGroundLevel)
                    targets[(x, y)] = height;
            }

            _terraformJobs[j.Id] = new TerraformJob
            {
                Id = j.Id, Player = j.Player, Kind = (WorksKind)j.Kind, Cells = ParseCells(j.Cells), TicksPerCell = System.Math.Max(j.TicksPerCell, 1),
                Targets = targets, Index = j.Index, Progress = j.Progress,
            };
        }

        RebuildTrenchJobs();

        foreach (var d in snapshot.DigOrders)
        {
            var order = new DigOrder
            {
                Cells = ParseCells(d.Cells), TunnelId = d.TunnelId, TicksPerCell = System.Math.Max(d.TicksPerCell, 1), Index = d.Index,
                Progress = d.Progress, Cancelled = d.Cancelled,
            };
            foreach (var builder in d.Builders)
                _digOrders[builder] = order;
        }

        foreach (var p in snapshot.Projectiles)
        {
            // A shot without its shooter's type (every captured shot has one) is dropped before the rules are asked for a type they do not know.
            if (string.IsNullOrEmpty(p.ShooterType) || ShotWeaponOf(p) is not { } weapon)
                continue;
            // Version 9 carries the flight; older shots fly the legacy way (Flight 0) to their aim point. A flight this version
            // does not know is the legacy one too, and a legacy shot that cannot move would stay for ever: it is dropped.
            // The value is range-checked before the cast to the byte enum (256 would wrap to the legacy flight, 257 to another one).
            var flight = p.Flight is >= 0 and <= byte.MaxValue && Enum.IsDefined((ShotFlight)(byte)p.Flight) ? (ShotFlight)(byte)p.Flight : ShotFlight.Legacy;
            if (flight == ShotFlight.Legacy && weapon.ProjectileSpeed <= Fix.Zero)
                continue;
            // Shots the flights never leave in a state like this are dropped: bullets and sonic waves exist only as a wave, a bomb
            // falls, a radius is not negative.
            if ((flight is ShotFlight.Instant or ShotFlight.Sonic) && p.Phase != WavePhaseOfShots)
                continue;
            // Beams and legacy shots never become a wave (a beam deals its parts, a legacy shot its earlier area hit).
            if ((flight is ShotFlight.Beam or ShotFlight.Legacy) && p.Phase == WavePhaseOfShots)
                continue;
            if ((flight == ShotFlight.Bomb && p.Velocity is not [_, _, < 0]) || p.AreaRadius < 0)
                continue;
            // A layer or a phase the flights never reach (rockets: 0-2, a burst shot's wave: 255) is dropped; the byte cast would wrap a phase into a valid one.
            if ((uint)p.Layer > 1 || (p.Phase != WavePhaseOfShots && (uint)p.Phase > RocketPast))
                continue;
            // An id the world never gives out (ids start at 1; int.MaxValue leaves no next id above it) is dropped too.
            if (p.Id is < 1 or int.MaxValue)
                continue;
            // Positions and heights are clamped to the map and a sane range (a long.MinValue would throw in Math.Abs), ages to the lifetime.
            // The damage and the barrels fired are clamped too (a huge count would make a hit loop for ever on weapons that do no hull damage,
            // a negative damage would heal), and a beam has dealt no more than its damage.
            var damage = System.Math.Clamp(p.Damage, 0, MaxShotDamage);
            var projectile = new Projectile
            {
                Id = p.Id, Owner = p.Owner, ShooterId = p.Shooter, TargetUnitId = p.TargetUnit, AimTargetId = p.AimTarget != 0 ? p.AimTarget : p.TargetUnit,
                Weapon = weapon, Target = RestoredPoint(p.TargetX, p.TargetY), Position = RestoredPoint(p.X, p.Y),
                Layer = p.Layer, Count = System.Math.Clamp(p.Count, 1, System.Math.Max(weapon.Projectiles, 1)), Damage = damage, Homing = p.Homing,
                AimHeight = RestoredHeight(p.AimHeight),
                Flight = flight, WeaponIndex = p.WeaponIndex, TargetHeight = RestoredHeight(p.TargetHeight), Height = RestoredHeight(p.Height),
                Velocity = p.Velocity is [var vx, var vy, _] ? new FixVec2(RestoredHeight(vx), RestoredHeight(vy)) : FixVec2.Zero,
                // A bomb always falls at its speed (the live value, not the saved one).
                VelocityUp = flight == ShotFlight.Bomb ? -Fix.FromRatio(System.Math.Max(weapon.MissileSpeed, 1), 256)
                    : p.Velocity is [_, _, var vz] ? RestoredHeight(vz) : Fix.Zero,
                Yaw = p.Yaw,
                Pitch = System.Math.Clamp(p.Pitch, -MaxShotAngle, MaxShotAngle), PitchStep = System.Math.Clamp(p.PitchStep, -MaxShotAngle, MaxShotAngle),
                // A ballistic shell in flight flies to its path's end, which may lie past MaxShotTicks (a long way at a low Speed): its age
                // is bounded by the restored path below instead, as the live one is.
                TicksLeft = System.Math.Clamp(p.TicksLeft, 0, MaxShotTicks),
                Age = flight == ShotFlight.Ballistic && p.Phase != WavePhaseOfShots ? System.Math.Max(p.Age, 0) : System.Math.Clamp(p.Age, 0, MaxShotTicks),
                Phase = (byte)p.Phase,
                PhaseTicks = System.Math.Clamp(p.PhaseTicks, 0, MaxShotTicks), GuidanceTicks = System.Math.Clamp(p.GuidanceTicks, 0, MaxGuidanceTicks),
                Dealt = System.Math.Clamp(p.Dealt, 0, damage), AreaRadius = Fix.FromRaw(System.Math.Min(p.AreaRadius, MaxShotHeightRaw)), ShooterType = p.ShooterType,
                Origin = p.Origin is [var ox, var oy, ..] ? RestoredPoint(ox, oy) : FixVec2.Zero,
                OriginHeight = p.Origin is [_, _, var oz, ..] ? RestoredHeight(oz) : Fix.Zero,
                Remaining = RestoredHeight(p.Remaining), Near = p.Near,
            };
            if (p.Phase == WavePhaseOfShots)
            {
                // A unit is struck once, and the list also keeps the ids of the units the wave has killed (they are no longer in the world),
                // so the bound is the ids ever given out: distinct ids in [1, _nextId), in their saved order. That also caps the list.
                var struck = TakeStruck();
                var saved = p.Struck ?? [];
                HashSet<int>? seen = null;
                for (var i = 0; i < saved.Length && struck.Count < _nextId - 1; i++)
                {
                    var id = saved[i];
                    if (id >= 1 && id < _nextId && (seen ??= []).Add(id))
                        struck.Add(id);
                }
                projectile.Struck = struck;
            }

            if (flight == ShotFlight.Ballistic)
            {
                // The path ends at the height the ground had when the shell was fired (the fourth entry of Origin); the ground may have changed since.
                var toHeight = p.Origin is [_, _, _, var th, ..] ? RestoredHeight(th) : SurfaceHeight(projectile.Target, projectile.Layer);
                projectile.Path = new BallisticPath(projectile.Origin, projectile.OriginHeight, projectile.Target, toHeight,
                    Fix.FromRatio(System.Math.Max(weapon.MissileSpeed, 1), 256), weapon.AmmoType == 7, (sbyte)(weapon.BarrelPitch & 0xFF) << 8);
                // A shell that has flown past the end of its path is not one the flight leaves behind (it bursts the tick it gets there): dropped.
                if (p.Phase != WavePhaseOfShots && projectile.Age > projectile.Path.Duration)
                {
                    ReturnStruck(projectile);
                    continue;
                }
            }

            _projectiles.Add(projectile);
        }

        // The next id lies above every restored shot's (a malformed snapshot may carry one at or above its NextId): a unit spawned
        // later must not share a shot's id. After the loop, so that each wave's struck list is bounded by the same ids.
        foreach (var shot in _projectiles)
            _nextId = System.Math.Max(_nextId, shot.Id + 1);

        foreach (var entry in snapshot.Travelling)
        {
            if (entry is [var id, var destination])
                _travelling[id] = destination;
        }

        foreach (var entry in snapshot.ShipStores)
        {
            if (entry is [var id, var store])
                _shipStores[id] = store;
        }

        foreach (var entry in snapshot.SpacePorts)
        {
            if (entry is not [var player, var store, var launched, var launches, var last])
                continue;
            var port = SpacePort((int)player);
            port.Store = store;
            port.Launched = launched;
            port.Launches = (int)launches;
            port.LastLaunchTick = (int)last;
        }

        foreach (var entry in snapshot.TransporterCredits)
        {
            if (entry is [var player, var credits])
                SetTransporterCredits(player, credits);
        }

        foreach (var t in snapshot.Transporters)
        {
            if (Find(t.Unit) is not { IsAlive: true })
                continue;
            var state = new TransporterState
            {
                Owner = t.Owner, UnitId = t.Unit, Phase = (TransporterPhase)t.Phase, PhaseTick = t.PhaseTick, Destination = t.Destination,
                QueuedDestination = t.QueuedDestination, Credits = t.Credits,
            };
            state.CargoInternal.AddRange(t.Cargo.Select(c => new TransporterCargo(c.World, c.Id, c.Unit)));
            _transporters[t.Owner] = state;
        }

        RestorePlatoons(snapshot);
        RestoreDeliveryFlights(snapshot); // SimWorld.LcDelivery
        foreach (var entry in snapshot.Reveals)
        {
            if (entry is [var viewers, var x, var y, var radius, var until, var layer])
                _reveals.Add(new Reveal((ushort)viewers, x, y, radius, until, layer));
        }

        if (Decode(snapshot.Visible, Vision.Width * Vision.Height) is { } visible)
            Vision.RestoreVisible(visible, snapshot.VisionTick);
        if (HasUnderground && Decode(snapshot.VisibleUnderground, UndergroundVision.Width * UndergroundVision.Height) is { } visibleBelow)
            UndergroundVision.RestoreVisible(visibleBelow, snapshot.VisionTick);
        _visionDirty = snapshot.VisionDirty;
        // The flag is restored as captured, with no lights test: a vehicle or building switched back to auto or on between two
        // vision passes stays dark until the next pass (UpdateDark), and the exact-snapshot contract holds this window too. Only
        // from a snapshot that knows the lights; the list is empty unless the capturing world had night sight (no other world
        // makes a unit dark), so the restore does not depend on Rules being set first. Only a unit that has lights is taken
        // (a construction site is restored by now, so it is turned away). The seen-by mask keeps the player slots' bits.
        if (snapshot.Version >= WorldSnapshot.UnitLightsVersion)
        {
            foreach (var entry in snapshot.DarkUnits ?? [])
            {
                if (entry is [var id, var seenBy] && Find(id) is { } dark && HasLights(dark))
                    (dark.Dark, dark.DarkSeenBy) = (true, (ushort)(seenBy & AllPlayers));
            }
        }

        foreach (var entry in snapshot.UnreachableOre)
        {
            if (entry is [var movement, var x, var y])
                MarkUnreachableOre((MovementClass)movement, x, y);
        }

        _everHadEntities.UnionWith(snapshot.EverHadEntities);
        Winners = snapshot.Winners.ToList();
        Winner = Winners.Count > 0 ? Winners[0] : null;
        foreach (var json in snapshot.Pending)
        {
            try
            {
                _pending.Add(CommandCodec.FromJson(json));
            }
            catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException or NotSupportedException or InvalidOperationException
                                          or ArgumentException or FormatException or System.Reflection.TargetInvocationException)
            {
                // A command of a kind this build does not know: dropped (it would have been refused anyway).
            }
        }
    }

    // ---------------------------------------------------------------- the transporter carried with a world

    /// <summary>
    /// Credits on board a per-flight transporter here go on board the original model's transporter here (a carried base
    /// that changes the transport model). False when there is none here.
    /// </summary>
    public bool BoardTransporterCredits(int player)
    {
        if (TransporterOf(player) is not { } t)
            return false;
        t.Credits += TakeTransporterCredits(player);
        return true;
    }

    /// <summary>
    /// Takes the original model's transporter out of this world (a carried base played with a transporter per flight):
    /// its unit goes, and what was on board is returned (the units, by their carried state, and the credits). Null when
    /// there is none here.
    /// </summary>
    public (List<EntitySnapshot> Cargo, int Credits)? DissolveTransporter(int player)
    {
        if (!_transporters.Remove(player, out var t))
            return null;
        ScriptRemoveUnit(t.UnitId);
        return (t.CargoInternal.Select(c => c.Unit).ToList(), t.Credits);
    }

    // ---------------------------------------------------------------- text helpers (cells and number lists)

    private static string? CellText((int X, int Y) cell) => cell == (0, 0) ? null : $"{cell.X},{cell.Y}";

    private static (int X, int Y) ParseCell(string? text) => Ints(text) is [var x, var y] ? (x, y) : (0, 0);

    private static string? CellsText(IReadOnlyList<(int X, int Y)> cells)
    {
        if (cells.Count == 0)
            return null;
        var text = new StringBuilder();
        foreach (var (x, y) in cells)
        {
            if (text.Length > 0)
                text.Append(';');
            text.Append(x.ToString(CultureInfo.InvariantCulture)).Append(',').Append(y.ToString(CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }

    private static List<(int X, int Y)> ParseCells(string? text)
    {
        var cells = new List<(int X, int Y)>();
        foreach (var part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Ints(part) is [var x, var y])
                cells.Add((x, y));
        }

        return cells;
    }

    /// <summary>
    /// A builder's plan from the saved type, place ("x,y": exactly two whole numbers) and quarter turn, or null when it cannot
    /// stand: a malformed place, or a cell of its footprint off the map. The order itself refuses a site with a cell off the
    /// grid (SiteProblem: NavGrid.Cost is Blocked there, so SiteCellBlocked answers "site blocked"), so any live plan passes this
    /// and the restored world keeps what the saved one had; it is the cells that count, not the anchor (a shape's cells may lie
    /// away from it).
    /// </summary>
    private BuildPlan? RestoredPlan(string blueprint, UnitStats stats, string? cell, int heading)
    {
        var parts = (cell ?? "").Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y))
            return null;
        // The anchor is any number the file holds: keep it near the grid before the shape's offsets are added to it (no overflow).
        const int Margin = 64;
        if (x < -Margin || x >= Nav.Width + Margin || y < -Margin || y >= Nav.Height + Margin)
            return null;
        var plan = PlanOf(blueprint, stats, x, y, heading);
        foreach (var (cx, cy) in plan.Footprint)
        {
            if (!Nav.InBounds(cx, cy))
                return null;
        }

        return plan;
    }

    private static int[] Ints(string? text) =>
        string.IsNullOrEmpty(text) ? [] : text.Split(',').Select(s => int.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture)).ToArray();

    private string? NameOfResearch(int id) => ResearchCatalog.TryGetValue(id, out var def) ? def.Name : null;

    private static string Encode(ReadOnlySpan<ushort> masks)
    {
        var bytes = new byte[masks.Length * 2];
        for (var i = 0; i < masks.Length; i++)
        {
            bytes[i * 2] = (byte)masks[i];
            bytes[i * 2 + 1] = (byte)(masks[i] >> 8);
        }

        return Convert.ToBase64String(bytes);
    }

    private static ushort[]? Decode(string text, int cells)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        var bytes = Convert.FromBase64String(text);
        if (bytes.Length != cells * 2)
            return null;
        var masks = new ushort[cells];
        for (var i = 0; i < cells; i++)
            masks[i] = (ushort)(bytes[i * 2] | (bytes[i * 2 + 1] << 8));
        return masks;
    }
}
