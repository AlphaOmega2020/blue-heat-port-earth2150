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
    /// <summary>Loading ammunition at the supply centre (CallLoadAmmo).</summary>
    Loading,
}
