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
    /// <summary>Shelling a cell (<see cref="Unit.AttackPoint"/>) with its area weapons; moves into their range first.</summary>
    AttackPoint,
}

/// <summary>A mobile entity. State is only mutated by <see cref="SimWorld"/> during a tick.</summary>
public sealed class Unit
{
    private static readonly UnitStats DefaultStats = new() { MaxHp = 100 };

    public required int Id { get; init; }
    public required string TypeId { get; init; }
    /// <summary>Player slot (changes when a unit is given or captured).</summary>
    public int Owner { get; internal set; }
    public UnitStats Stats { get; init; } = DefaultStats;

    public FixVec2 Position { get; internal set; }
    /// <summary>Binary angle (see <see cref="BinaryAngle"/>).</summary>
    public int Heading { get; internal set; }
    public int Hp { get; internal set; }
    /// <summary>Removed by its owner (sold) rather than destroyed.</summary>
    internal bool Sold { get; set; }
    /// <summary>Flying (aircraft): only anti-air weapons can hit it.</summary>
    public bool IsAirborne => Stats.Movement == Navigation.MovementClass.Air;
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

    public Fix Speed => Stats.Speed;
    public int TurnRate => Stats.TurnRate;
    public IReadOnlyList<WeaponState> Weapons { get; internal set; } = [];

    public UnitOrder Order { get; internal set; }
    /// <summary>Unit currently engaged by the weapons (ordered or automatically acquired), or 0.</summary>
    public int TargetId { get; internal set; }
    /// <summary>Explicit attack order target, or 0.</summary>
    public int AttackOrderTargetId { get; internal set; }
    /// <summary>The cell shelled by an <see cref="UnitOrder.AttackPoint"/> order, and its layer.</summary>
    public (int X, int Y) AttackPoint { get; internal set; }
    public int AttackPointLayer { get; internal set; }
    /// <summary>Cell where the attack target was last seen; the unit heads there while the target is out of sight.</summary>
    internal (int X, int Y) AttackLastSeen { get; set; }
    /// <summary>The attack target is out of sight and the unit is on its way to <see cref="AttackLastSeen"/>.</summary>
    internal bool ChasingLastSeen { get; set; }

    internal List<(int X, int Y)> Path { get; } = [];
    internal int PathIndex { get; set; }
    internal int RepathCountdown { get; set; }
    /// <summary>Consecutive ticks without progress towards the current waypoint.</summary>
    internal int StuckTicks { get; set; }
    /// <summary>The waypoint <see cref="ProgressBest"/> belongs to.</summary>
    internal (int X, int Y) ProgressCell { get; set; } = (-1, -1);
    /// <summary>Closest the unit has come to <see cref="ProgressCell"/> so far (cells): progress is getting closer than that.</summary>
    internal Fix ProgressBest { get; set; } = Fix.MaxValue;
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
    /// <summary>Construction progress in ticks (towards Stats.BuildTicks).</summary>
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
    /// <summary>Where new units drive after leaving the factory, if set.</summary>
    public (int X, int Y)? RallyPoint { get; internal set; }

    // ---- construction (builders)
    internal int BuildTargetId { get; set; }
    /// <summary>The construction site a builder works on or heads for (<see cref="UnitOrder.Build"/>), else 0 or stale (read only).</summary>
    public int BuildSiteId => BuildTargetId;
    /// <summary>
    /// Last tick a builder worked: on a construction site (buildings, walls, bridges), levelling or trenching ground, or
    /// digging a tunnel (presentation: the builder's work animation, see <see cref="LastWorkKind"/>).
    /// </summary>
    public int LastWorkTick { get; internal set; } = int.MinValue / 2;
    /// <summary>What the builder did at <see cref="LastWorkTick"/>: <see cref="UnitOrder.Build"/>, <see cref="UnitOrder.Terraform"/> or <see cref="UnitOrder.Dig"/>.</summary>
    public UnitOrder LastWorkKind { get; internal set; }
    /// <summary>Site placed without builders (e.g. LC delivery): it assembles itself.</summary>
    internal bool SelfBuild { get; set; }

    // ---- economy
    /// <summary>Containers stored (mines, refineries) or carried (harvesters).</summary>
    public int Containers { get; internal set; }
    /// <summary>Work accumulated towards the next container (fixed point, scaled by power).</summary>
    public Fix WorkProgress { get; internal set; }
    public HarvestState Harvest { get; internal set; }
    /// <summary>Whether a harvester gathers on its own; player move/stop orders switch it off.</summary>
    public bool AutoHarvest { get; internal set; } = true;
    internal int HarvestTargetId { get; set; }
    internal (int X, int Y) HarvestCell { get; set; }

    // ---- repair and supply (see SimWorld.Support)
    /// <summary>Repair units: what they repair (0 = nothing).</summary>
    public int RepairTargetId { get; internal set; }
    /// <summary>Repair units: repair damaged units and buildings nearby on their own when idle (original "*AutoReparatur").</summary>
    public bool AutoRepair { get; internal set; } = true;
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
    /// <summary>The unit asked for ammunition ("Munition anfordern"); transporters serve it first.</summary>
    public bool SupplyRequested { get; internal set; }
    /// <summary>Last tick a regenerator boosted this entity's regeneration (one boost per second, the strongest).</summary>
    internal int RegenBoostTick { get; set; } = int.MinValue / 2;
    /// <summary>Last tick this entity received ammunition (presentation: "Munition wird geladen").</summary>
    public int LastSuppliedTick { get; internal set; } = int.MinValue / 2;

    /// <summary>The platoon the unit belongs to (<see cref="SimWorld.FindPlatoon"/>), 0 = none.</summary>
    public int PlatoonId { get; internal set; }
    /// <summary>Tick at which the platoon holds this member back for a tick (set and read within one tick, not saved).</summary>
    internal int PlatoonHoldTick { get; set; } = int.MinValue;

    /// <summary>True while following a path (player orders, attacks and harvesting trips).</summary>
    public bool IsMoving => Path.Count > 0;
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
