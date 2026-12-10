namespace Earth2150.Simulation.Scripting;

/// <summary>
/// Feature bits of the original computer player, as passed to EnableAIFeatures (see docs/formats/ECO.md). The engine
/// starts every computer player with all bits set (its AI constructor stores 0xFFFFFFFF in both masks). Values seen in
/// the compiled scripts are verified; the others ("doc order") follow from the SDK's list order, which matches every
/// verified bit and both composites (<see cref="BuildBuildings"/>, <see cref="BuildSpecialUnits"/>) exactly.
/// </summary>
public static class AiFeatures
{
    public const uint BuildMiningBuildings = 0x10;
    public const uint BuildMiningUnits = 0x20;
    public const uint ControlMiningUnits = 0x40;
    /// <summary>Supply centres (doc order).</summary>
    public const uint BuildSupplyBuildings = 0x80;
    /// <summary>Supply transporters (doc order).</summary>
    public const uint BuildSupplyUnits = 0x100;
    /// <summary>Sends supply transporters to work (doc order).</summary>
    public const uint ControlSupplyUnits = 0x200;
    /// <summary>Power plants and power distribution (doc order).</summary>
    public const uint BuildPowerBuildings = 0x400;
    /// <summary>Research centres (doc order).</summary>
    public const uint BuildResearchBuildings = 0x800;
    /// <summary>Chooses and starts research (doc order).</summary>
    public const uint ControlResearches = 0x1000;
    public const uint ControlDefense = 0x2000;
    public const uint ControlOffense = 0x4000;
    /// <summary>Builders (doc order).</summary>
    public const uint BuildBuilders = 0x8000;
    /// <summary>Repair units (doc order).</summary>
    public const uint BuildRepairers = 0x10000;
    public const uint BuildShadows = 0x20000;
    public const uint BuildScreamers = 0x40000;
    /// <summary>Composite: the special-unit bits (builders, repairers, shadows, screamers, super attack).</summary>
    public const uint BuildSpecialUnits = 0xF8000;
    /// <summary>Mass-destruction weapon (its building is part of <see cref="BuildBuildings"/>).</summary>
    public const uint BuildSuperAttack = 0x80000;
    public const uint Enabled = 0x100000;
    public const uint BuildTanks = 0x200000;
    public const uint BuildShips = 0x400000;
    public const uint BuildHelicopters = 0x800000;
    /// <summary>Civil vehicle factory (doc order).</summary>
    public const uint BuildCivilFactory = 0x1000000;
    /// <summary>Military factory (doc order).</summary>
    public const uint BuildMilitaryFactory = 0x2000000;
    /// <summary>Shipyard (doc order).</summary>
    public const uint BuildShipyard = 0x4000000;
    /// <summary>Composite: all building-construction bits.</summary>
    public const uint BuildBuildings = 0x7080C90;
    /// <summary>A half-full first offensive platoon is enough for an attack, and the defensive platoons go along.</summary>
    public const uint Rush = 0x10000000;
    /// <summary>The computer player refits its buildings' weapons (PAR.md, "The computer player"; here AiPlayer.Refit).</summary>
    public const uint UpgradeCannons = 0x20000000;
    public const uint DefenseTowers = 0x40000000;
    public const uint RejectAlliance = 0x80000000;

    /// <summary>EnableAIFeatures2: towers next to heavily attacked buildings.</summary>
    public const uint Second_BuildingTowers = 0x2;
    /// <summary>EnableAIFeatures2: keeps its buildings near the starting point (doc order, unused by the scripts).</summary>
    public const uint Second_BuildFromStartingPoint = 0x4;
    /// <summary>EnableAIFeatures2: sappers that mine the area (doc order, unused by the scripts).</summary>
    public const uint Second_BuildSappers = 0x8;
    /// <summary>EnableAIFeatures2: the AI picks its enemy itself (doc order, unused by the scripts).</summary>
    public const uint Second_ChooseEnemy = 0x10;
    /// <summary>EnableAIFeatures2: other computer players count as neutral (the Arena game type turns it off).</summary>
    public const uint Second_NeutralAI = 0x20;
    public const uint Second_SendResult = 0x80000000;
}

public enum AiPointKind
{
    Assemble,
    Guard,
    Avoid,
    Quarter,
}

/// <summary>A numbered point given to the computer player (SetPointToAssemble / Guard / Avoid / Quarter).</summary>
public sealed record AiPoint(AiPointKind Kind, int Index, int X, int Y, int Z);

/// <summary>An attack request (Attack / RussianAttack) on a point or a unit. "Russian" attacks commit everything.</summary>
public sealed record AiAttackOrder(int Tick, int X, int Y, int TargetUnitId, bool AllOut);

/// <summary>
/// Directives for the built-in computer player of one slot, recorded from the mission's AI calls. The native AI
/// (game/src/AI) reads these; <see cref="Revision"/> changes whenever anything changes.
/// </summary>
public sealed class AiDirectives
{
    private readonly List<AiPoint> _points = [];
    private readonly List<AiAttackOrder> _attacks = [];
    private readonly List<int> _mainTargets = [];
    private readonly List<int> _preferredBuildingTypes = [];

    public int Revision { get; private set; }

    /// <summary>The slot is a computer player (campaign enemy/ally or an EnableAI call).</summary>
    public bool Enabled { get; private set; }
    /// <summary>Behaviour script selected by LoadScript (e.g. <c>single\singleEasy</c>, an aiplayers\*.eco), or null.</summary>
    public string? Script { get; private set; }
    /// <summary>EnableAIFeatures bit set; starts with every feature on.</summary>
    public uint Features { get; private set; } = 0xFFFFFFFF;
    public uint Features2 { get; private set; } = 0xFFFFFFFF;
    public int MaxTankPlatoonSize { get; private set; }
    public int MaxShipPlatoonSize { get; private set; }
    public int MaxHelicopterPlatoonSize { get; private set; }
    public int OffensiveTankPlatoons { get; private set; }
    public int OffensiveShipPlatoons { get; private set; }
    public int OffensiveHelicopterPlatoons { get; private set; }
    public int DefensiveTankPlatoons { get; private set; }
    public int DefensiveShipPlatoons { get; private set; }
    public int DefensiveHelicopterPlatoons { get; private set; }
    /// <summary>Minimum ticks between attacks (SetMaxAttackFrequency), 0 = AI default.</summary>
    public int MaxAttackFrequency { get; private set; }
    /// <summary>Preferred enemy player (ChooseEnemy), or null.</summary>
    public int? Enemy { get; private set; }

    public IReadOnlyList<AiPoint> Points => _points;
    public IReadOnlyList<AiAttackOrder> Attacks => _attacks;
    public IReadOnlyList<int> MainTargets => _mainTargets;
    public IReadOnlyList<int> PreferredBuildingTypes => _preferredBuildingTypes;

    public bool Has(uint feature) => (Features & feature) == feature;

    public void SetEnabled(bool enabled) => Change(() => Enabled = enabled);

    public void SetScript(string? script) => Change(() => Script = script);

    public void SetFeatures(uint flags, bool enable) => Change(() => Features = enable ? Features | flags : Features & ~flags);

    public void SetFeatures2(uint flags, bool enable) => Change(() => Features2 = enable ? Features2 | flags : Features2 & ~flags);

    public void SetPlatoonSizes(int? tank = null, int? ship = null, int? helicopter = null) => Change(() =>
    {
        MaxTankPlatoonSize = tank ?? MaxTankPlatoonSize;
        MaxShipPlatoonSize = ship ?? MaxShipPlatoonSize;
        MaxHelicopterPlatoonSize = helicopter ?? MaxHelicopterPlatoonSize;
    });

    public void SetOffensivePlatoons(int? tank = null, int? ship = null, int? helicopter = null) => Change(() =>
    {
        OffensiveTankPlatoons = tank ?? OffensiveTankPlatoons;
        OffensiveShipPlatoons = ship ?? OffensiveShipPlatoons;
        OffensiveHelicopterPlatoons = helicopter ?? OffensiveHelicopterPlatoons;
    });

    public void SetDefensivePlatoons(int? tank = null, int? ship = null, int? helicopter = null) => Change(() =>
    {
        DefensiveTankPlatoons = tank ?? DefensiveTankPlatoons;
        DefensiveShipPlatoons = ship ?? DefensiveShipPlatoons;
        DefensiveHelicopterPlatoons = helicopter ?? DefensiveHelicopterPlatoons;
    });

    public void SetMaxAttackFrequency(int ticks) => Change(() => MaxAttackFrequency = ticks);

    public void SetEnemy(int? player) => Change(() => Enemy = player);

    public void SetPoint(AiPointKind kind, int index, int x, int y, int z) => Change(() =>
    {
        _points.RemoveAll(p => p.Kind == kind && p.Index == index);
        _points.Add(new AiPoint(kind, index, x, y, z));
    });

    public void AddAttack(AiAttackOrder order) => Change(() => _attacks.Add(order));

    public void AddMainTarget(int unitId) => Change(() => _mainTargets.Add(unitId));

    public void ClearMainTargets() => Change(_mainTargets.Clear);

    public void AddPreferredBuildingType(int buildingType) => Change(() => _preferredBuildingTypes.Add(buildingType));

    public void ClearPreferredBuildingTypes() => Change(_preferredBuildingTypes.Clear);

    private void Change(Action change)
    {
        change();
        Revision++;
    }
}
