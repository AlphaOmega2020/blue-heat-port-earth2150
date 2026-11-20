namespace Earth2150.Simulation.Units;

/// <summary>
/// Repair equipment of a unit (original Repairer entity, the "RepTure-Einheit" EDREPAIR1/2, UCSREPAIR1/2): every
/// <see cref="TicksPerStep"/> ticks it restores <see cref="HpPerStep"/> hit points of a damaged own or allied unit or
/// building next to it and repairs its electronics (shortens a disable). See docs/formats/PAR.md "Repair and supply".
/// </summary>
public sealed class RepairStats
{
    public required string Id { get; init; }
    /// <summary>Hit points per step (RepairHPPerTick: 5, UPG1 10).</summary>
    public int HpPerStep { get; init; } = 5;
    /// <summary>Electronics damage (Unit.Electronics) removed per step (RepairElectronicsPerTick: 5, UPG1 10).</summary>
    public int ElectronicsPerStep { get; init; } = 5;
    /// <summary>Ticks per step (TicksPerRepair: 4).</summary>
    public int TicksPerStep { get; init; } = 4;
    /// <summary>RepairerCapabilities CanRepairUnits (0x1).</summary>
    public bool RepairsUnits { get; init; } = true;
    /// <summary>RepairerCapabilities CanRepairBuildings (0x2).</summary>
    public bool RepairsBuildings { get; init; } = true;
    /// <summary>RepairerCapabilities 0x4: takes over disabled enemy units (Convert, "Übernahme"; see SimWorld.Refit).</summary>
    public bool CapturesUnits { get; init; }
    /// <summary>RepairerCapabilities 0x8: takes over disabled enemy buildings.</summary>
    public bool CapturesBuildings { get; init; }
    /// <summary>RepairerCapabilities 0x10: repaints own and allied units in another side colour.</summary>
    public bool Repaints { get; init; }
    /// <summary>RepairerCapabilities 0x20 (only the UPG1 repairers): refits own units with researched parts.</summary>
    public bool Upgrades { get; init; }
    /// <summary>Ticks to take over a target (EFTBP field 23, Earth2150.exe repairer params +0x5C: 50, UPG1 25).</summary>
    public int CaptureTicks { get; init; } = 50;
    /// <summary>Ticks to repaint a target (field 24, params +0x60: 50, UPG1 20).</summary>
    public int RepaintTicks { get; init; } = 50;
    /// <summary>Ticks to upgrade a target (field 25, params +0x64: 100, UPG1 70).</summary>
    public int UpgradeTicks { get; init; } = 100;
}

/// <summary>
/// Ammunition supply transporter (original SupplyTransporter chassis EDUAS1 "MI 27 Bojar", UCSUAS1 "Condor", LCUAS1
/// "Versorgungsflugzeug"): carries <see cref="Capacity"/> rounds from a supply centre (Versorgungsdepot) to units whose
/// ammunition weapons run low.
/// </summary>
public sealed class SupplyStats
{
    /// <summary>Rounds carried when full (AmmoCapacity 500 for all three factions).</summary>
    public int Capacity { get; init; } = 500;
    /// <summary>Ticks to hand ammunition over (the AnimSupplyDown frames, 0..31).</summary>
    public int PutTicks { get; init; } = 32;
    /// <summary>Ticks to load up at the supply centre (assumed equal to <see cref="PutTicks"/>).</summary>
    public int LoadTicks { get; init; } = 32;
}

/// <summary>
/// LC regenerator (OmnidirectionalEquipment LCSREG1-3 "Regenerator I-III" on the probe LCUOB1): own and allied units and
/// buildings within <see cref="Radius"/> cells regenerate <see cref="Multiple"/> times their HpRegeneration
/// (RegenerationHPMultiple 2/3/4; radius from LookRoundRange 1 in sight levels, an assumption).
/// </summary>
public sealed class RegeneratorStats
{
    public int Multiple { get; init; } = 2;
    public int Radius { get; init; } = 4;
}

/// <summary>
/// A unit's request for ammunition in a supply centre's queue (Earth2150.exe 0x4CE360; SimWorld.SupplyQueue): asked by its script
/// or the player (<paramref name="Engine"/> false: SendSupplyRequest, towers) or by the engine when a weapon ran dry or a minelayer
/// has no mines left (true); <paramref name="Tick"/> is when it was asked, for the delay before a transporter is called.
/// </summary>
public readonly record struct SupplyRequest(int UnitId, bool Engine, int Tick);

/// <summary>Rounds a supply transporter carries for one unit, loaded and paid for at its centre (0x431D10; SimWorld.SupplyQueue).</summary>
public readonly record struct SupplyDelivery(int UnitId, int Rounds, int Cost);

/// <summary>
/// A supply centre's "Reaktion auf Munitionsanfrage" (its byte +668; Quick by default): how long a request the engine made waits
/// before a transporter is called (table 0x741130; SimWorld.SupplyQueue).
/// </summary>
public enum SupplyReaction : byte
{
    Slow,
    Average,
    Quick,
}

/// <summary>Work cycle of a supply transporter (the original supplier script's states).</summary>
public enum SupplyPhase
{
    Idle,
    /// <summary>Flying to the unit it supplies.</summary>
    ToTarget,
    /// <summary>Handing ammunition over (CallPutAmmo).</summary>
    Unloading,
    /// <summary>Flying back to its supply centre.</summary>
    ToCenter,
    /// <summary>Loading ammunition at the supply centre (CallLoadAmmo; a rearming aircraft: over the pad, CallGetFlyingSupply).</summary>
    Loading,
    /// <summary>A rearmed aircraft flying back to where it broke off (SimWorld.Rearm).</summary>
    Returning,
}
