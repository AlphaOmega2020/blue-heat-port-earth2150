using Earth2150.Simulation.Math;

namespace Earth2150.Simulation.Units;

public enum UnitOrder
{
    Idle,
    Move,
    Attack,
    /// <summary>Automatic resource gathering trip.</summary>
    Harvest,
    /// <summary>Builder working on a construction site.</summary>
    Build,
    /// <summary>Builder digging a tunnel (see SimWorld.Tunnels).</summary>
    Dig,
    /// <summary>Builder levelling ground or digging a trench (see SimWorld.Terraform).</summary>
    Terraform,
    /// <summary>Repair unit working on <see cref="Unit.RepairTargetId"/> (see SimWorld.Support).</summary>
    Repair,
    /// <summary>Supply transporter on a delivery or loading trip, or a unit driving to a supply centre to reload (SimWorld.Support).</summary>
    Supply,
    // Combat unit scripts' orders (SimWorld.Behaviour); numbered apart so other new orders keep their own numbers.
    /// <summary>Patrolling between two points (original Patrol, "Patrouille zwischen zwei Punkten").</summary>
    Patrol = 20,
    /// <summary>Escorting <see cref="UnitBehaviour.EscortId"/> (original Escort, "Einheit eskortieren").</summary>
    Escort = 21,
    /// <summary>Firing at a ground point (original AttackOnPoint, CannonFireGround).</summary>
    FireAtPoint = 22,
    /// <summary>Withdrawing from the nearest enemy in sight (Profi script: "Rückzug", automatic retreat; computer players without ammunition).</summary>
    Retreat = 23,
    /// <summary>Minelayer working through its mining points (original MineTerrainClose/Medium/Far/Line, AddPoint; SimWorld.Mines).</summary>
    LayMines = 30,
}

/// <summary>A mobile entity. State is only mutated by <see cref="SimWorld"/> during a tick.</summary>
public sealed class Unit
{
    private static readonly UnitStats DefaultStats = new() { MaxHp = 100 };

    private string _typeId = "";
    private UnitStats _stats = DefaultStats;

    public required int Id { get; init; }
    /// <summary>The blueprint ("CHASSIS # WEAPON@SUB ..." or a plain entity); changes when the unit is refitted (SimWorld.Refit).</summary>
    public required string TypeId { get => _typeId; init => _typeId = value; }
    /// <summary>Player slot (changes when a unit is given or captured).</summary>
    public int Owner { get; internal set; }
    /// <summary>Rules of <see cref="TypeId"/>; change with it when the unit is refitted (SimWorld.Refit).</summary>
    public UnitStats Stats { get => _stats; init => _stats = value; }

    /// <summary>Gives the unit another blueprint and its rules (refitting; weapons and shield are the caller's job).</summary>
    internal void Retype(string typeId, UnitStats stats)
    {
        _typeId = typeId;
        _stats = stats;
    }

    public FixVec2 Position { get; internal set; }
    /// <summary>Binary angle (see <see cref="BinaryAngle"/>).</summary>
    public int Heading { get; internal set; }
    public int Hp { get; internal set; }
    /// <summary>Removed by its owner (sold) rather than destroyed.</summary>
    internal bool Sold { get; set; }
    /// <summary>
    /// Flying (aircraft that are not on the ground, and an LC building hanging under its transporter or falling, see
    /// <see cref="InDelivery"/>): only anti-air weapons can hit it. A landed aircraft is a ground target (SimWorld.Landing).
    /// </summary>
    public bool IsAirborne => (Stats.Movement == Navigation.MovementClass.Air && !IsGrounded) || InDelivery;
    /// <summary>An aircraft by its chassis, flying or landed (what it is, not where it is: see <see cref="IsAirborne"/>).</summary>
    public bool IsAircraft => Stats.Movement == Navigation.MovementClass.Air;
    /// <summary>An aircraft on the ground: landed, or spinning its rotor up to take off (SimWorld.Landing).</summary>
    public bool IsGrounded => AirPhase is AirPhase.Grounded or AirPhase.SpinningUp;
    /// <summary>Aircraft: flying, hovering low, landing, on the ground or taking off (SimWorld.Landing).</summary>
    public AirPhase AirPhase { get; internal set; }
    /// <summary>Ticks until an aircraft's next step down or up, or until its rotor has spun up (SimWorld.Landing).</summary>
    internal int AirTimer { get; set; }
    /// <summary>Unit whose shot last damaged this one (0 = none).</summary>
    public int LastAttackerId { get; internal set; }
    public bool IsAlive => Hp > 0;

    // ---- combat status (see SimWorld.Combat)
    /// <summary>Fitted shield generator, or null.</summary>
    public ShieldStats? ShieldGenerator { get; internal set; }
    /// <summary>Current shield points (0..ShieldGenerator.Max).</summary>
    public int Shield { get; internal set; }
    public int MaxShield => ShieldGenerator?.Max ?? 0;
    /// <summary>Laser heat; the unit explodes when it exceeds <see cref="UnitStats.CalorificCapacity"/>.</summary>
    public int Temperature { get; internal set; }
    /// <summary>
    /// For presentation only: what the unit's heat would be without lasers. It follows the air's floor and the cooling exactly as
    /// <see cref="Temperature"/> does (raised to the floor, one point down per cooling step while above it) but takes no laser hit,
    /// so <see cref="Temperature"/> above it is the lasers' heat (<c>SimWorld.IsHeated</c>). The simulation never reads it. It is
    /// saved with the entity's activity (<c>EntityActivity.Untouched</c>) but not hashed; a snapshot without it starts the unit at
    /// the lower of its heat and the floor.
    /// </summary>
    public int UntouchedHeat { get; internal set; }
    /// <summary>
    /// Electronics damage (the original's "Elektronik" status): ion hits add ten times their damage, electro hits their
    /// damage, up to <see cref="ElectronicsCap"/>. It drops by one per tick, except at the cap for units whose electronics
    /// do not recover (<see cref="UnitStats.ElectronicsRecover"/>); repair units remove it. See SimWorld.Combat.
    /// </summary>
    public int Electronics { get; internal set; }
    /// <summary>Most electronics damage a unit takes (Earth2150.exe caps the counter at 0x400).</summary>
    public const int ElectronicsCap = 1024;
    /// <summary>DisableResist of entities whose rules give none.</summary>
    public const int DefaultDisableResist = 300;
    /// <summary>The electronics damage above which the unit is disabled.</summary>
    public int DisableThreshold => Stats.DisableResist > 0 ? Stats.DisableResist : DefaultDisableResist;
    /// <summary>Disabled electronics (ion/electro hits): no movement, no fire.</summary>
    public bool IsDisabled => Electronics > DisableThreshold;
    /// <summary>Electronics at the cap that will not recover on their own: disabled until repaired.</summary>
    public bool ElectronicsDestroyed => Electronics >= ElectronicsCap && !Stats.ElectronicsRecover;
    /// <summary>Ticks until the unit works again (0: not disabled; int.MaxValue: only a repair unit helps).</summary>
    public int DisabledTicks => !IsDisabled ? 0 : ElectronicsDestroyed ? int.MaxValue : Electronics - DisableThreshold;

    /// <summary>Cells per second: the rules', faster with experience (the movement delay per cell less the level's bonus, 0x4B51E8).</summary>
    public Fix Speed => Bonus.MoveDelay > 0 && Stats.MoveDelay > 0
        ? Fix.FromRatio(SimWorld.TicksPerSecond, System.Math.Max(Stats.MoveDelay - Bonus.MoveDelay, 1))
        : Stats.Speed;
    public int TurnRate => Stats.TurnRate;
    public IReadOnlyList<WeaponState> Weapons { get; internal set; } = [];

    public UnitOrder Order { get; internal set; }
    /// <summary>Unit currently engaged by the weapons (ordered or automatically acquired), or 0.</summary>
    public int TargetId { get; internal set; }
    /// <summary>Explicit attack order target, or 0.</summary>
    public int AttackOrderTargetId { get; internal set; }
    /// <summary>Cell where the attack target was last seen; the unit heads there while the target is out of sight.</summary>
    internal (int X, int Y) AttackLastSeen { get; set; }
    /// <summary>The attack target is out of sight and the unit is on its way to <see cref="AttackLastSeen"/>.</summary>
    internal bool ChasingLastSeen { get; set; }

    internal List<(int X, int Y)> Path { get; } = [];
    internal int PathIndex { get; set; }
    internal int RepathCountdown { get; set; }
    // ---- cell-by-cell movement (ground, hover and naval units; see SimWorld.Cells)
    /// <summary>
    /// A ground segment or a step to a neighbouring cell is under way: the unit holds <see cref="StepFrom"/> and <see cref="StepTo"/>
    /// until it arrives. Also true for a start still turning on the spot, and for a given-up start finishing its turn segment on a stop.
    /// </summary>
    public bool StepActive { get; internal set; }
    /// <summary>The cell the step started on.</summary>
    public (int X, int Y) StepFrom { get; internal set; }
    /// <summary>The neighbouring cell the step goes to (the unit's own cell on a stop, where it equals <see cref="StepFrom"/>).</summary>
    public (int X, int Y) StepTo { get; internal set; }
    /// <summary>Length of the step in 1/64 tick.</summary>
    internal int StepDuration { get; set; }
    /// <summary>What is left of the step in 1/64 tick.</summary>
    internal int StepRemaining { get; set; }
    /// <summary>The step's segment: a start, a crossing, a stop, an aircraft's climb on the spot, or a plain step from centre to centre (older snapshots; SimWorld.Cells, SimWorld.AirSegments).</summary>
    internal StepKind StepKind { get; set; }
    /// <summary>
    /// The direction (0 to 7, eighths of a turn from east towards south) the unit went when it reached the cell where a crossing or a
    /// stop begins: its entry point, and the direction an arc turns from.
    /// </summary>
    internal int StepEntryOctant { get; set; }
    /// <summary>
    /// A start that was begun by a push (SimWorld.Cells.BeginForcedStep): it needs no way through its cell to be kept (saved and
    /// hashed with the step).
    /// </summary>
    internal bool StepForced { get; set; }
    /// <summary>
    /// Ticks left of the 45° segment the unit is turning on the spot in (0: none; SimWorld.Cells). A segment once begun is finished
    /// also when the start it was made for is given up: the unit then holds its cell on a stop until it ends (saved and hashed).
    /// </summary>
    internal int TurnTicks { get; set; }
    /// <summary>The heading the turn segment under way ends on (binary angle).</summary>
    internal int TurnHeading { get; set; }
    /// <summary>
    /// A start or a crossing ended this tick: the unit stands on the entry point of its cell and goes on across it or stops at its
    /// centre (not saved: settled before the unit's movement of the tick ends, SimWorld.UpdateMovement).
    /// </summary>
    internal bool Rolling { get; set; }
    /// <summary>
    /// Aircraft: a 45° segment of a turn on the spot ended this tick, and the turn goes on until the aircraft faces its way (not saved:
    /// settled before the unit's movement of the tick ends, SimWorld.UpdateMovement).
    /// </summary>
    internal bool TurnedOnSpot { get; set; }
    /// <summary>
    /// Aircraft: the height band (0 to 14) it flies in; it holds that band and the ones next to it above the cell it is over (SimWorld.Air).
    /// </summary>
    public int AirBand { get; internal set; } = SimWorld.CruiseBand;
    /// <summary>Aircraft on a step: the band it held above the cell it left, or climbs or sinks from (<see cref="AirBand"/> is the one above the cell it enters, or it goes to).</summary>
    internal int AirBandFrom { get; set; } = SimWorld.CruiseBand;
    /// <summary>
    /// The bands an aircraft flies in above one of the cells it holds, lowest and highest (it holds the ones next to them too): the cell it
    /// leaves on a step has its own band, and a climb on the spot takes all from the old one to the new one until it ends.
    /// </summary>
    public (int Low, int High) AirBandsAbove((int X, int Y) cell)
    {
        if (!StepActive || cell != StepFrom)
            return (AirBand, AirBand);
        return StepFrom == StepTo ? (System.Math.Min(AirBandFrom, AirBand), System.Math.Max(AirBandFrom, AirBand)) : (AirBandFrom, AirBandFrom);
    }

    /// <summary>
    /// Aircraft: its height now in the terrain's raw units (256 = one cell), like the ground's (issue #103; SimWorld.AirSegments, SimWorld.AirGround). It moves evenly
    /// from <see cref="AirHeightFrom"/> to <see cref="AirHeightTo"/> over a segment; saved and hashed.
    /// </summary>
    public int AirHeight { get; internal set; }
    /// <summary>Whether <see cref="AirHeight"/> is the unit's height: an aircraft, but no LC building transporter (it flies above the bands, SimWorld.LcDelivery).</summary>
    public bool HasAirHeight => IsAircraft && !IsStructure && DeliveryRole == DeliveryRole.None;
    /// <summary>The aircraft's height at the start of its segment.</summary>
    internal int AirHeightFrom { get; set; }
    /// <summary>The aircraft's height at the end of its segment (of the last one, when none is under way).</summary>
    internal int AirHeightTo { get; set; }
    /// <summary>Ticks the unit has waited for the next cell of its way to be free.</summary>
    internal int WaitTicks { get; set; }
    /// <summary>The push search that last looked at the unit (SimWorld.Cells.PushAside; only compared within one search, not saved).</summary>
    internal int PushMark { get; set; }
    /// <summary>On an attack-move: engage enemies met on the way, then continue to <see cref="AttackMoveGoal"/>.</summary>
    public bool AttackMoving { get; internal set; }
    internal (int X, int Y) AttackMoveGoal { get; set; }
    /// <summary>Layer of <see cref="AttackMoveGoal"/>.</summary>
    internal int AttackMoveLayer { get; set; }

    // ---- underground (see SimWorld.Underground)
    /// <summary>
    /// Layer the unit is on: <see cref="SimWorld.SurfaceLayer"/> (0) or <see cref="SimWorld.UndergroundLayer"/> (1).
    /// Units on different layers never collide, see or fight each other; tunnel entrances connect the layers.
    /// </summary>
    public int Layer { get; internal set; }
    /// <summary>Ticks left on a tunnel entrance's lift (0 = not riding one). The layer changes halfway.</summary>
    public int LiftTicks { get; internal set; }
    /// <summary>Layer the current lift ride goes to.</summary>
    public int LiftTarget { get; internal set; }

    // ---- buildings
    public bool IsStructure => Stats.Structure != null;
    /// <summary>Cells occupied by a building (empty for units).</summary>
    public IReadOnlyList<(int X, int Y)> Footprint { get; internal set; } = [];

    /// <summary>Building still under construction: no weapons, economy or power until finished.</summary>
    public bool UnderConstruction { get; internal set; }
    /// <summary>Construction progress in ticks (towards Stats.BuildTicks; the work is done at Stats.WorkTicks, the rest is the opening of the dome).</summary>
    public Fix BuildProgress { get; internal set; }

    // ---- production (factories)
    internal List<string> QueueInternal { get; } = [];
    /// <summary>Blueprints waiting in this factory, first is in production.</summary>
    public IReadOnlyList<string> ProductionQueue => QueueInternal;
    /// <summary>Progress of the current item in ticks, or zero when not yet paid for.</summary>
    public Fix ProductionProgress { get; internal set; }
    /// <summary>Whether the current item has been paid for.</summary>
    public bool ProductionPaid { get; internal set; }
    /// <summary>Shield generator paid for with the current item (fitted when it leaves the factory), or null.</summary>
    public ShieldStats? ProductionShield { get; internal set; }
    /// <summary>Where new units drive after leaving the factory, if set (a teleporter's or tunnel entrance's: units that come out of it).</summary>
    public (int X, int Y)? RallyPoint { get; internal set; }
    /// <summary>The layer of <see cref="RallyPoint"/> (the original's third value of command 0xFB, +472: the layer of the cell table in 0x430150).</summary>
    public int RallyLayer { get; internal set; }
    /// <summary>
    /// Production loop (original "Wiederholen", command ProductionContinuous): a finished item goes to the back of the
    /// queue instead of leaving it, so the factory repeats its queue.
    /// </summary>
    public bool ProductionLoop { get; internal set; }
    /// <summary>
    /// Credits of the military unit limit the current item holds (reserved when its production starts, see
    /// SimWorld.UnitLimit); 0 = none.
    /// </summary>
    public int LimitReserved { get; internal set; }
    /// <summary>Credits this unit counts against its owner's military unit limit (0 = it does not count).</summary>
    public int LimitValue { get; internal set; }

    // ---- add-ons, batteries, self-destruction (see SimWorld.AddOns)
    /// <summary>The master building this add-on is attached to (a solar cell's power plant, a reactor's plant), or 0.</summary>
    public int AddOnOf { get; internal set; }
    /// <summary>Energy batteries: energy stored (power units times ticks, up to SimWorld.BatteryCapacityOf of UnitStats.Structure).</summary>
    public int StoredEnergy { get; internal set; }
    /// <summary>Energy batteries: power flowing in this tick (positive: charging, negative: covering a shortfall).</summary>
    public int BatteryFlow { get; internal set; }
    /// <summary>Ticks left until the building destroys itself (original Autodestruction); 0 = no countdown.</summary>
    public int SelfDestructTicks { get; internal set; }

    // ---- power networks, headquarters automation (SimWorld.Power)

    /// <summary>The power network the building belongs to: the id of its master (the plant that formed it); 0 = none.</summary>
    public int PowerNetwork { get; internal set; }
    /// <summary>When it joined its network (the original's member lists keep that order; overloads cut the earliest consumers first).</summary>
    internal long PowerOrder { get; set; }
    /// <summary>Ticks until a building outside a network tries to connect again; -1 = not waiting.</summary>
    public int PowerRetry { get; internal set; } = -1;
    /// <summary>Switched off by its player (the original's "Strom aus"): it leaves its network and does not work.</summary>
    public bool PowerOff { get; internal set; }
    /// <summary>A network master: the plants, transmitters and batteries its network has; one gone takes the network apart.</summary>
    internal int PowerNodes { get; set; }

    /// <summary>
    /// Whether the building has power and works: not switched off and, when it takes part in power networks, connected to
    /// one (Earth2150.exe 0x4254A1: only then does its work and its weapons run). Units and buildings that need no power: true.
    /// </summary>
    public bool HasPower => Stats.Structure is not { } s || Owner == SimWorld.NeutralOwner || (!PowerOff && (!s.NeedsNetwork || PowerNetwork != 0));

    /// <summary>A headquarters' automation (the original's HQ commands, one at a time per HQ); None when off.</summary>
    public HeadquartersMode HeadquartersMode { get; internal set; }

    // ---- construction (builders)
    internal int BuildTargetId { get; set; }
    /// <summary>The construction site a builder works on or heads for (<see cref="UnitOrder.Build"/>), else 0 or stale (read only).</summary>
    public int BuildSiteId => BuildTargetId;
    /// <summary>
    /// The building a builder heads for while its site is not up yet (<see cref="UnitOrder.Build"/> with no
    /// <see cref="BuildSiteId"/>): the original's builder carries the building's type and place, and the scaffold goes up only
    /// once it has arrived (SimWorld.PlannedSites). Null otherwise, but cleared lazily: it may still hold a stale plan for a tick
    /// after the unit was given another order, so readers use <see cref="SimWorld.LivePlanOf"/>.
    /// </summary>
    public BuildPlan? PlannedBuild { get; internal set; }
    /// <summary>Where a builder's crane is (SimWorld.BuildArm); unless it is down the builder neither drives off nor starts other work.</summary>
    public BuildArmPhase BuildArm { get; internal set; }
    /// <summary>Ticks left of the crane's way up or down.</summary>
    public int BuildArmTicks { get; internal set; }
    /// <summary>
    /// Last tick a builder worked: on a construction site (buildings, walls, bridges), levelling or trenching ground, or
    /// digging a tunnel (presentation: the builder's work animation, see <see cref="LastWorkKind"/>).
    /// </summary>
    public int LastWorkTick { get; internal set; } = int.MinValue / 2;
    /// <summary>What the builder did at <see cref="LastWorkTick"/>: <see cref="UnitOrder.Build"/>, <see cref="UnitOrder.Terraform"/> or <see cref="UnitOrder.Dig"/>.</summary>
    public UnitOrder LastWorkKind { get; internal set; }
    /// <summary>Site placed without builders (ED/UCS sites ordered by scripts or with nobody selected): it assembles itself.</summary>
    internal bool SelfBuild { get; set; }
    /// <summary>
    /// An LC building on its way down: hanging under its building transporter or falling (SimWorld.LcDelivery). It stays
    /// <see cref="UnderConstruction"/> until it touches down, finished at once.
    /// </summary>
    public bool InDelivery { get; internal set; }
    /// <summary>
    /// The height a building stands at and levels its ground to (raw 8.8 units, SimWorld.SiteGround); for an LC building on
    /// its way down, its foundation. <see cref="SimWorld.NoGroundLevel"/> when never levelled (no terrain, underground).
    /// </summary>
    public int GroundLevel { get; internal set; } = SimWorld.NoGroundLevel;
    /// <summary>How far one unit of work moves a site's vertices towards <see cref="GroundLevel"/>; 0 when its ground is final.</summary>
    internal int LevelStep { get; set; }
    /// <summary>Last tick a step of the site's levelling raised <see cref="TerrainChanged"/>: at most one event a site every <c>LevelEventInterval</c> ticks, however many builders work on it. Presentation only (not hashed, not in snapshots).</summary>
    internal int LevelEventTick { get; set; } = int.MinValue;
    /// <summary>An LC building transporter at work (SimWorld.LcDelivery): it takes no orders and holds no air band.</summary>
    public DeliveryRole DeliveryRole { get; internal set; }

    // ---- economy
    /// <summary>Containers stored (mines, refineries) or carried (harvesters).</summary>
    public int Containers { get; internal set; }
    /// <summary>Work accumulated towards the next container (fixed point, scaled by power).</summary>
    public Fix WorkProgress { get; internal set; }
    public HarvestState Harvest { get; internal set; }
    /// <summary>Whether a harvester gathers on its own; player move/stop orders switch it off.</summary>
    public bool AutoHarvest { get; internal set; } = true;
    /// <summary>
    /// The player gave a route order (mine, refinery or harvest point; SimWorld.Routes): the unit then keeps the mine and refinery
    /// it is given or finds, as the original's scripts do; without one the port picks them anew on every trip.
    /// </summary>
    public bool RouteSet { get; internal set; }
    /// <summary>Transporters: the mine they fetch containers from (0 = none yet; units\Carrier.eco Get/SetSourceBuilding).</summary>
    public int RouteSource { get; internal set; }
    /// <summary>Transporters and harvesters: the refinery or transport base they unload at (0 = none yet; Get/SetDestinationBuilding).</summary>
    public int RouteDestination { get; internal set; }
    /// <summary>Digging harvesters: a harvest point was set; it is the cell they work (<see cref="HarvestCell"/>; units\Harvester.eco m_20).</summary>
    public bool HarvestPointSet { get; internal set; }
    /// <summary>Presentation: the harvest point a player set, or null.</summary>
    public (int X, int Y)? HarvestPoint => HarvestPointSet ? HarvestCell : null;
    internal int HarvestTargetId { get; set; }
    internal (int X, int Y) HarvestCell { get; set; }
    /// <summary>The heading a transporter takes at its loading point, or -1 for none (SimWorld.Containers).</summary>
    internal int HarvestFacing { get; set; } = -1;
    /// <summary>Where a transporter's grabber stands in loading or unloading (SimWorld.Containers).</summary>
    public GrabPhase Grab { get; internal set; }
    /// <summary>Ticks left of <see cref="Grab"/>.</summary>
    public int GrabTicks { get; internal set; }
    /// <summary>Mines, refineries: ticks left of the crane's run (<see cref="StructureStats.CraneTicks"/>).</summary>
    public int CraneTicks { get; internal set; }
    /// <summary>Mines, refineries: the transporter that has the building to itself; 0: nobody (SimWorld.Containers).</summary>
    internal int ContainerLockHolder { get; set; }
    /// <summary>Mines, refineries: the tick <see cref="ContainerLockHolder"/> took it.</summary>
    internal int ContainerLockTick { get; set; }
    /// <summary>Mines, refineries: the loading point the next transporter gets, the first or the second.</summary>
    internal bool NextLoadingPoint { get; set; }

    // ---- repair and supply (see SimWorld.Support)
    /// <summary>Repair units: what they repair (0 = nothing).</summary>
    public int RepairTargetId { get; internal set; }
    /// <summary>Repair units: repair damaged units and buildings nearby on their own when idle (original "*AutoReparatur").</summary>
    public bool AutoRepair { get; internal set; } = true;
    /// <summary>Repair units: what they do to <see cref="RepairTargetId"/> (repair, take over, repaint, upgrade; SimWorld.Refit).</summary>
    public RepairOperation RepairOperation { get; internal set; }
    /// <summary>
    /// Repair units: take over disabled enemies nearby on their own when idle and nothing needs repair (original
    /// "*CaptureModus"; the player's repairer script switches it on, the computer player's off).
    /// </summary>
    public bool AutoCapture { get; internal set; } = true;
    /// <summary>Repair units: the parts their upgrade changes (original "*Waffen-Upg.", "*Chassis-Upg.", "*Schild-Upg."; all by default).</summary>
    public UpgradeParts UpgradeParts { get; internal set; } = UpgradeParts.All;
    /// <summary>Repair units: the side colour (a player slot) they repaint in; -1 = the next player's after their own.</summary>
    public int RepaintColor { get; internal set; } = -1;
    /// <summary>The side colour the entity wears (a player slot whose colour it shows), -1 = its owner's (SimWorld.Refit: repaint).</summary>
    public int SideColor { get; internal set; } = -1;
    /// <summary>The player slot whose colour the entity shows: <see cref="SideColor"/>, else its owner.</summary>
    public int ColorOwner => SideColor >= 0 ? SideColor : Owner;
    /// <summary>Buildings: ticks left until the weapon change under an upgrade copula is done (0 = none; SimWorld.Refit).</summary>
    public int RefitTicks { get; internal set; }
    /// <summary>Buildings: the blueprint the weapon change under way ends with, or null.</summary>
    public string? RefitBlueprint { get; internal set; }
    /// <summary>Buildings: a weapon is being changed under an upgrade copula (original state "Upgrading").</summary>
    public bool IsRefitting => RefitBlueprint != null;
    internal int RepairTicks { get; set; }
    /// <summary>Last tick a repair unit restored hit points of this entity (presentation: "wird repariert").</summary>
    public int LastRepairedTick { get; internal set; } = int.MinValue / 2;
    /// <summary>Supply transporters: rounds on board.</summary>
    public int SupplyStock { get; internal set; }
    public SupplyPhase SupplyPhase { get; internal set; }
    /// <summary>Supply transporters: the unit they deliver to; units on a reload trip: the supply centre (0 = none).</summary>
    public int SupplyTargetId { get; internal set; }
    /// <summary>Supply transporters: their supply centre (original SetSupplyCenterBuilding; 0 = none yet).</summary>
    public int SupplyCenterId { get; internal set; }
    internal int SupplyTicks { get; set; }
    /// <summary>The unit asked for ammunition ("Munition anfordern", the script native SendSupplyRequest; SimWorld.SupplyQueue).</summary>
    public bool SupplyRequested { get; internal set; }
    /// <summary>Supply centres: the requests waiting for a transporter, oldest first (SimWorld.SupplyQueue).</summary>
    internal List<SupplyRequest> SupplyQueue { get; } = [];
    /// <summary>Supply centres: requests waiting for a transporter (presentation: "Munitionsanfragen: %d").</summary>
    public int SupplyRequestCount => SupplyQueue.Count;
    /// <summary>Supply centres: "Reaktion auf Munitionsanfrage" (Quick by default, the constructor 0x4172E0).</summary>
    public SupplyReaction SupplyReaction { get; internal set; } = SupplyReaction.Quick;
    /// <summary>Supply centres: ticks until the centre looks at its queue again (40, 80 when it cannot send, 100 after a call; 0x425DB0).</summary>
    internal int SupplyClock { get; set; }
    /// <summary>Supply transporters: the rounds on board for each unit they serve, in the order they are served (SimWorld.SupplyQueue).</summary>
    internal List<SupplyDelivery> SupplyDeliveries { get; } = [];
    /// <summary>Supply transporters: what rounds paid for but not handed over cost; refunded at the next loading (0x54DDB0).</summary>
    internal int SupplyRefund { get; set; }
    /// <summary>Last tick a regenerator boosted this entity's regeneration (one boost per second, the strongest).</summary>
    internal int RegenBoostTick { get; set; } = int.MinValue / 2;
    /// <summary>Last tick this entity received ammunition (presentation: "Munition wird geladen").</summary>
    public int LastSuppliedTick { get; internal set; } = int.MinValue / 2;

    /// <summary>The platoon the unit belongs to (<see cref="SimWorld.FindPlatoon"/>), 0 = none.</summary>
    public int PlatoonId { get; internal set; }
    /// <summary>Tick at which the platoon holds this member back for a tick (set and read within one tick, not saved).</summary>
    internal int PlatoonHoldTick { get; set; } = int.MinValue;
    // ---- experience and banners (see SimWorld.Experience)
    /// <summary>Enemy units and buildings this entity destroyed (the original's kill counter, entity+0xC0).</summary>
    public int Kills { get; internal set; }
    /// <summary>Experience level from the kills, 0..8 (the original's byte at entity+0xC2): what the hit point bonus follows.</summary>
    public int ExperienceLevel { get; internal set; }
    /// <summary>
    /// The level its weapons, sight and engine use: <see cref="ExperienceLevel"/> plus the levels of a banner nearby, up to
    /// 8 (the original's level getter, 0x4102A0).
    /// </summary>
    public int EffectiveLevel { get; internal set; }
    /// <summary>Levels the last banner pass gave (0 = none; the original's nibble at entity+0xCC).</summary>
    public int BannerLevels { get; internal set; }
    /// <summary>Banner passes that reached the entity: bit 0 the current 21-tick window, bit 1 the one before (entity+0xCB).</summary>
    internal int BannerSeen { get; set; }
    /// <summary>Under a banner's aura (this window or the last one).</summary>
    public bool UnderBanner => BannerSeen != 0 && BannerLevels > 0;
    /// <summary>The bonuses of <see cref="EffectiveLevel"/> (refreshed whenever it changes).</summary>
    internal ExperienceBonus Bonus { get; set; } = ExperienceBonus.None;
    /// <summary>Hit point bonus of <see cref="ExperienceLevel"/> in percent (banners give none).</summary>
    internal int HpBonusPercent { get; set; }
    /// <summary>Hit points at full health: the rules' plus the experience bonus (Earth2150.exe 0x410220).</summary>
    public int MaxHp => HpBonusPercent == 0 ? Stats.MaxHp : (int)System.Math.Min(Stats.MaxHp + (long)Stats.MaxHp * HpBonusPercent / 100, int.MaxValue);
    /// <summary>Sight radius in cells: the rules', or with experience the weapons' sight one level higher.</summary>
    public int SightRadius => Bonus.SightLevels > 0 && Stats.VeteranSightRadius > Stats.SightRadius ? Stats.VeteranSightRadius : Stats.SightRadius;

    // ---- stealth and teleporters (see SimWorld.Stealth, SimWorld.Teleport)
    /// <summary>
    /// Players (bit per slot) a shadow generator hid the vehicle from in the current 21-tick window (the original's
    /// entity+0xC6) and in the one before (+0xC8).
    /// </summary>
    internal ushort HiddenNow { get; set; }
    internal ushort HiddenBefore { get; set; }
    /// <summary>Players whose radar, detector or screamer reached the entity in the current and the last window (entity+0x60 and +0xC4 for radar marks).</summary>
    internal ushort DetectedNow { get; set; }
    internal ushort DetectedBefore { get; set; }
    /// <summary>An enemy screamer reached the vehicle: bit 0 the current 21-tick window, bit 1 the one before (entity+0xCB bits 0x01/0x10).</summary>
    internal int JammedWindows { get; set; }
    /// <summary>Players a shadow generator hides the vehicle from (this window or the last one).</summary>
    public ushort HiddenFrom => (ushort)(HiddenNow | HiddenBefore);
    /// <summary>
    /// The last vision pass found the vehicle or building at night with its lights off (SimWorld.Visibility): only the players in
    /// <see cref="DarkSeenBy"/> see it, not everybody whose sight covers its cell.
    /// </summary>
    internal bool Dark { get; set; }
    /// <summary>Players with someone within half their sight of the dark vehicle, or a script reveal over it (see <see cref="Dark"/>).</summary>
    internal ushort DarkSeenBy { get; set; }
    /// <summary>Players whose radar-type equipment detects the entity (this window or the last one), hidden or not.</summary>
    public ushort DetectedBy => (ushort)(DetectedNow | DetectedBefore);
    /// <summary>An enemy screamer jams the vehicle: it takes no orders (original 0x535910).</summary>
    public bool IsJammed => JammedWindows != 0;
    /// <summary>Teleporters: the teleporter its pad sends vehicles to (0 = not connected; original building+0x290).</summary>
    public int TeleportDestinationId { get; internal set; }

    // ---- minelayers (see SimWorld.Mines)
    /// <summary>Mines on board (minelayers, up to UnitStats.Sapper.MaxMines; supply refills them like rounds).</summary>
    public int Mines { get; internal set; }
    /// <summary>What the minelayer does with its mining points.</summary>
    public MineWork MineWork { get; internal set; }
    internal int MineTicks { get; set; }
    internal MinePlan? MinePlan { get; set; }
    /// <summary>The cell the minelayer heads for or works on, or null.</summary>
    public (int X, int Y)? MinePoint => MinePlan is { } plan ? (plan.X, plan.Y) : null;

    /// <summary>True while following a path (player orders, attacks and harvesting trips).</summary>
    public bool IsMoving => Path.Count > 0;
    /// <summary>Unit script, its settings and what it keeps track of (combat units; see SimWorld.Behaviour).</summary>
    public UnitBehaviour Behaviour { get; } = new();
    public IReadOnlyList<(int X, int Y)> CurrentPath => Path;
}

public enum HarvestState
{
    Idle,
    ToSource,
    Loading,
    ToRefinery,
    Unloading,
}

/// <summary>A builder's crane at a building, wall or bridge (SimWorld.BuildArm).</summary>
public enum BuildArmPhase
{
    /// <summary>Folded: the builder is free to drive.</summary>
    Down,
    /// <summary>Going up, before the scaffold is put up or the work begins.</summary>
    Raising,
    /// <summary>Held over the site.</summary>
    Up,
    /// <summary>Going down; the builder is locked until it is.</summary>
    Lowering,
}

/// <summary>A transporter's grabber at a mine or refinery; the container changes hands between the two runs.</summary>
public enum GrabPhase
{
    /// <summary>At rest: on its way, turning, or waiting for its turn.</summary>
    None,
    /// <summary>The run up to the hand-over: the first frame on the tick it starts, then one a tick to the last.</summary>
    ToHandOver,
    /// <summary>The run back after the hand-over, the same way.</summary>
    FromHandOver,
    /// <summary>The run has ended on its last frame; the container changes hands on the next tick.</summary>
    AtHandOver,
}
