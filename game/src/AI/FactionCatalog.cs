using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Earth2150.World;

namespace Earth2150.AI;

public enum AiBuildingKind
{
    Power,
    Mine,
    Refinery,
    MiningRefinery,
    Factory,
    ResearchCenter,
    Tower,
    /// <summary>Supply centre (repair/supply hook, AiPlayer.Support.cs; not in the generic catalog lists).</summary>
    SupplyCenter,
    /// <summary>Shipyard (naval part, AiPlayer.Naval.cs; <see cref="FactionCatalog.Shipyard"/>, not in the generic lists).</summary>
    Shipyard,
    /// <summary>Energy transmitter (power networks, AiPlayer.Power.cs; <see cref="FactionCatalog.Transmitter"/>, not in the generic lists).</summary>
    Transmitter,
    /// <summary>Energy battery for the night (AiPlayer.Power.cs; <see cref="FactionCatalog.Battery"/>, not in the generic lists).</summary>
    Battery,
}

/// <summary>A building the AI may place: blueprint as used in <c>BuildCommand</c> plus its simulation stats.</summary>
public sealed record AiBuildingOption(string Name, string Blueprint, UnitStats Stats, AiBuildingKind Kind, string BuildingType)
{
    public int Cost => Stats.Cost;
    public int PowerProduced => Stats.Structure?.PowerProduced ?? 0;
    /// <summary>
    /// Power the building gives with all its add-ons (LC solar power plant: 10 solar cells, UCS nuclear plant: 4 reactors;
    /// Simulation.SimWorld.AddOns), and what it costs with them.
    /// </summary>
    public int FullPower => PowerProduced + (AddOnStats is { Structure: { } a } ? a.PowerProduced * (Stats.Structure?.MaxAddOns ?? 0) : 0);
    public int FullCost => Cost + (AddOnStats?.Cost ?? 0) * (Stats.Structure?.MaxAddOns ?? 0);
    /// <summary>Stats of the add-on the building takes, or null.</summary>
    public UnitStats? AddOnStats => Stats.Structure?.AddOn is { } addOn ? RulesAdapter.ForBlueprint(RulesAdapter.BuildingBlueprint(addOn, [])) : null;
    public int PowerNeeded => Stats.Structure?.PowerNeeded ?? 0;
}

/// <summary>A producible unit design with a rough combat value.</summary>
/// <param name="Power">Damage per second times effective hit points (Lanchester-style fighting value).</param>
public sealed record AiUnitDesign(string Blueprint, UnitStats Stats, double Dps, double Power, bool AntiAir)
{
    public int Cost => Math.Max(Stats.Cost, 1);
    /// <summary>Only lasers on board: deadly to units, nearly useless against buildings.</summary>
    public bool HeatOnly => Stats.Weapons.Count > 0 && Stats.Weapons.All(w => w.Effect == WeaponEffect.Heat);
    public MovementClass Movement => Stats.Movement;
    /// <summary>Fighting value per credit, mildly favouring stronger (more expensive) units, which also save factory time.</summary>
    public double Score => Power / FactionCatalog.CostWeight(Cost);
}

/// <summary>
/// What one faction can build, derived from the original rules: buildings by role, the builder and harvester
/// blueprints and armed designs (the objdef.txt samples plus every chassis with each fitting weapon).
/// Plain data plus two delegates (footprint and heading conversion), so the AI core does not touch Godot.
/// Research requirements are kept in each entry's stats; the AI checks them against the player's progress.
/// </summary>
public sealed class FactionCatalog
{
    public required ParFaction Faction { get; init; }
    public required IReadOnlyList<AiBuildingOption> Buildings { get; init; }
    public required IReadOnlyList<AiUnitDesign> Combat { get; init; }
    /// <summary>Construction unit (ED/UCS), or null when buildings assemble themselves (LC).</summary>
    public string? Builder { get; init; }
    /// <summary>Resource gatherers, best first: UCS harvesters (dig) or ED container transporters (carry); empty for LC.</summary>
    public required IReadOnlyList<string> Harvesters { get; init; }
    /// <summary>Shipyard (WaterBase) of the faction, or null (LC has none). Placed by the naval part (AiPlayer.Naval).</summary>
    public AiBuildingOption? Shipyard { get; init; }
    /// <summary>Armed ship designs (built only at shipyards), cheapest first.</summary>
    public IReadOnlyList<AiUnitDesign> Naval { get; init; } = [];
    /// <summary>Energy transmitter that carries a power network on (UCS UCSBET), or null (ED and LC have none). AiPlayer.Power.</summary>
    public AiBuildingOption? Transmitter { get; init; }
    /// <summary>Energy battery that carries the base through the night (LC LCBBA), or null (ED and UCS have none). AiPlayer.Power.</summary>
    public AiBuildingOption? Battery { get; init; }

    /// <summary>Absolute footprint cells of a building blueprint at (x, y) with a MIS heading.</summary>
    public required Func<string, int, int, int, IReadOnlyList<(int X, int Y)>> Footprint { get; init; }
    /// <summary>MIS heading (256 per turn) to simulation binary angle.</summary>
    public required Func<int, int> SimHeading { get; init; }
    /// <summary>Stats of any blueprint (the simulation's resolver).</summary>
    public required Func<string, UnitStats> Stats { get; init; }

    public bool SelfAssembling => Builder == null;

    public IEnumerable<AiBuildingOption> OfKind(AiBuildingKind kind) => Buildings.Where(b => b.Kind == kind);

    private static readonly Dictionary<ParFaction, FactionCatalog> Cache = new();

    /// <summary>
    /// Building types the AI never places: special-purpose ones (tunnels, landing zones, space stations, walls, ship
    /// yards, SDI, teleporters) and the radar and shadow tower (their equipment works, SimWorld.Stealth, but nothing shows
    /// the original's computer players building them; its feature bits cover screamer and shadow units only).
    /// </summary>
    private static readonly HashSet<string> IgnoredBuildingTypes =
    [
        "WaterBase", "TunnelEntrance", "TransportCenter", "SpaceStation", "Teleport", "LaserWall", "Copula", "EnergyTransmitter",
        "SDIDefence", "Radar", "ShadowTower", "SupplyCenter", "Headquater", "Silos", "BBC", "PlasmaControl",
        "PlasmaCannon", "WeatherControl", "EnergyBattery",
    ];

    /// <summary>Builds (and caches) the catalog of a faction from <see cref="GameAssets.Rules"/> and the objdef loadouts.</summary>
    public static FactionCatalog For(ParFaction faction)
    {
        if (Cache.TryGetValue(faction, out var cached))
            return cached;

        var rules = GameAssets.Rules;
        var reachable = new Dictionary<int, bool>();
        // Entities whose research chain contains a game-mode gate or disabled topic can never be built.
        bool ResearchReachable(int id)
        {
            if (reachable.TryGetValue(id, out var known))
                return known;
            reachable[id] = false; // cycle guard
            var research = rules.FindResearch(id);
            var ok = research != null && !research.IsSelfReferencing &&
                     research.RequiredResearch.Where(r => r != id).All(ResearchReachable);
            reachable[id] = ok;
            return ok;
        }

        bool Buildable(ParEntity e) => e.RequiredResearch.All(ResearchReachable);

        var buildings = new List<AiBuildingOption>();
        AiBuildingOption? shipyard = null, transmitter = null, battery = null;
        foreach (var entity in rules.OfCategory(ParCategory.Building, faction))
        {
            if (entity.Model is not EarthTool.PAR.Models.Building model || (entity.Cost ?? 0) <= 0 || !Buildable(entity))
                continue;
            var type = model.BuildingType.ToString();
            if (type == "EnergyTransmitter" && transmitter == null && RulesAdapter.BuildingBlueprint(entity.Name, []) is var link &&
                RulesAdapter.ForBlueprint(link) is { Structure.Transmitter: true } linkStats && linkStats.RequiredResearch.All(ResearchReachable))
                transmitter = new AiBuildingOption(entity.Name, link, linkStats, AiBuildingKind.Transmitter, type);
            if (type == "WaterBase" && shipyard == null && RulesAdapter.BuildingBlueprint(entity.Name, []) is var yard &&
                RulesAdapter.ForBlueprint(yard) is { Structure.Shipyard: true } yardStats && yardStats.RequiredResearch.All(ResearchReachable))
                shipyard = new AiBuildingOption(entity.Name, yard, yardStats, AiBuildingKind.Shipyard, type);
            if (type == "EnergyBattery" && battery == null && RulesAdapter.BuildingBlueprint(entity.Name, []) is var store &&
                RulesAdapter.ForBlueprint(store) is { Structure.BatteryCapacity: > 0 } storeStats && storeStats.RequiredResearch.All(ResearchReachable))
                battery = new AiBuildingOption(entity.Name, store, storeStats, AiBuildingKind.Battery, type);
            if (IgnoredBuildingTypes.Contains(type))
                continue;
            var blueprint = RulesAdapter.BuildingBlueprint(entity.Name, []);
            var stats = RulesAdapter.ForBlueprint(blueprint);
            if (stats.Structure is not { } structure || !stats.RequiredResearch.All(ResearchReachable))
                continue;
            AiBuildingKind? kind = structure.Role switch
            {
                StructureRole.Mine => AiBuildingKind.Mine,
                StructureRole.Refinery => AiBuildingKind.Refinery,
                StructureRole.MiningRefinery => AiBuildingKind.MiningRefinery,
                StructureRole.Factory when type != "WaterBase" => AiBuildingKind.Factory,
                StructureRole.ResearchCenter => AiBuildingKind.ResearchCenter,
                StructureRole.PowerPlant => AiBuildingKind.Power,
                _ when structure.IsAddOn => null, // solar cells and reactors come with their plant (AiPlayer.AddPowerAddOn)
                _ when structure.PowerProduced > 0 => AiBuildingKind.Power,
                _ when stats.Weapons.Any(w => w.Damage > 1) => AiBuildingKind.Tower,
                _ => null,
            };
            if (kind is { } k)
                buildings.Add(new AiBuildingOption(entity.Name, blueprint, stats, k, type));
        }

        string? builder = rules.OfKind(ParEntityKind.Builder).FirstOrDefault(e => e.Faction == faction && Buildable(e))?.Name;

        // Harvesters: UCS diggers from the rules, ED container transporters from the sample loadouts.
        var loadouts = GameAssets.Loadouts.Select(UnitComposer.Blueprint).Distinct().ToList();
        var harvesters = rules.OfKind(ParEntityKind.Harvester).Where(e => e.Faction == faction && Buildable(e)).Select(e => e.Name)
            .Concat(loadouts.Where(bp => FactionOf(rules, bp) == faction))
            .Select(bp => (Blueprint: bp, Stats: RulesAdapter.ForBlueprint(bp)))
            .Where(h => h.Stats.Harvest != null && h.Stats.Speed > Simulation.Math.Fix.Zero && h.Stats.Movement is MovementClass.Ground or MovementClass.Hover
                        && h.Stats.RequiredResearch.All(ResearchReachable))
            .OrderByDescending(h => (double)h.Stats.Harvest!.Capacity / Math.Max(h.Stats.Harvest.TicksPerContainer, 1))
            .ThenBy(h => h.Stats.Cost)
            .Select(h => h.Blueprint)
            .ToList();

        // Armed designs: the sample loadouts plus every chassis carrying one weapon type on each fitting slot.
        var weapons = rules.OfKind(ParEntityKind.Weapon).Where(w => w.Faction == faction && Buildable(w) && w.PlugType is > 0).ToList();
        var candidates = new List<string>(loadouts);
        foreach (var chassis in rules.OfKind(ParEntityKind.Vehicle).Where(c => c.Faction == faction && Buildable(c)))
        {
            var slots = chassis.Slots;
            if (slots.Count == 0 || slots[0] == 0)
                continue;
            foreach (var weapon in weapons)
            {
                var plug = weapon.PlugType!.Value;
                if ((plug & slots[0]) == 0)
                    continue;
                var mounts = new List<string> { weapon.Name };
                for (var s = 1; s < slots.Count && slots[s] != 0 && (plug & slots[s]) != 0; s++)
                    mounts.Add(weapon.Name);
                candidates.Add($"{chassis.Name} # {string.Join(' ', mounts)}");
            }
        }

        var combat = new List<AiUnitDesign>();
        var naval = new List<AiUnitDesign>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var blueprint in candidates)
        {
            if (!seen.Add(blueprint))
                continue;
            var chassis = rules.Find(blueprint.Split('#')[0].Trim());
            if (chassis == null || chassis.Faction != faction || chassis.Kind != ParEntityKind.Vehicle || !Buildable(chassis) || !blueprint.Contains('#'))
                continue;
            var parts = blueprint.Split('#', 2)[1].Split([' ', '@'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Any(p => rules.Find(p) is not { } part || !Buildable(part)))
                continue;
            // The designer's slot rules (e.g. no bombs on light helicopters), which the simple plug test above misses.
            if (!UI.Designer.DesignStore.Rules.IsLegal(blueprint))
                continue;
            var stats = RulesAdapter.ForBlueprint(blueprint);
            if (stats.Weapons.Count == 0 || stats.Harvest != null || stats.Speed <= Simulation.Math.Fix.Zero)
                continue;
            var antiAir = parts.Any(p => rules.Find(p)?.Model is EarthTool.PAR.Models.Weapon w && ((int)w.TargetType & 1) != 0);
            var dps = Dps(stats);
            if (dps <= 0)
                continue;
            // Ships go to their own list: only shipyards build them (AiPlayer.Naval).
            (stats.Movement == MovementClass.Naval ? naval : combat).Add(new AiUnitDesign(blueprint, stats, dps, dps * EffectiveHp(stats), antiAir));
        }

        var catalog = new FactionCatalog
        {
            Faction = faction,
            Buildings = buildings,
            Combat = combat.OrderBy(c => c.Cost).ThenBy(c => c.Blueprint, StringComparer.Ordinal).ToList(),
            Builder = builder,
            Harvesters = harvesters,
            Shipyard = shipyard,
            Transmitter = transmitter,
            Battery = battery,
            Naval = naval.OrderBy(c => c.Cost).ThenBy(c => c.Blueprint, StringComparer.Ordinal).ToList(),
            Footprint = (blueprint, x, y, heading) => LevelLoader.FootprintCells(blueprint, x, y, heading),
            SimHeading = LevelLoader.SimHeading,
            Stats = RulesAdapter.ForBlueprint,
        };
        Cache[faction] = catalog;
        return catalog;
    }

    private static ParFaction? FactionOf(ParDatabase rules, string blueprint) => rules.Find(blueprint.Split('#')[0].Trim())?.Faction;

    /// <summary>
    /// cost^1.5, the divisor of the AI's value-per-credit ratings. Written as cost × √cost: square root and product are
    /// correctly rounded IEEE operations, so every machine gets the same bits, while <c>Math.Pow</c> comes from the C
    /// runtime and may differ in the last bit between CPUs (FMA paths) and operating systems. The AI runs on every peer of
    /// a lockstep game and in replays, so its decisions must not depend on such bits.
    /// </summary>
    public static double CostWeight(double cost) => cost * Math.Sqrt(cost);

    /// <summary>Seconds of fire a design is valued over (energy batteries fire a burst, then recharge slowly).</summary>
    private const int EngagementSeconds = 30;

    /// <summary>
    /// Damage per second of all weapons over a <see cref="EngagementSeconds"/> engagement (barrels, batteries and
    /// magazines from the simulation's rules), weighted by what a hit does to a typical enemy: physical damage loses to
    /// armour, energy damage partly to shields, laser heat kills at the calorific capacity (about a third of a combat
    /// chassis' hit points), ion hits only disable, electro hits also jam.
    /// </summary>
    public static double Dps(UnitStats stats)
    {
        if (RulesAdapter.Legacy)
            return LegacyDps(stats);
        double total = 0;
        foreach (var w in stats.Weapons)
        {
            if (w.NoUnitTargets)
                continue; // anti-missile weapons and silos' missiles never fire at units (Simulation.SimWorld.SuperWeapons)
            var effect = w.Effect switch
            {
                WeaponEffect.Heat => 2.0,
                WeaponEffect.Disable => 0.1,
                WeaponEffect.DamageAndDisable => 1.25,
                _ => 1.0,
            };
            var defence = w.Energy ? (w.ShieldPiercing ? 1.0 : 0.85) : 0.65;
            var area = w.AreaRadius > Simulation.Math.Fix.Zero ? 1.3 : 1.0;
            total += Simulation.Combat.CombatMath.DamagePerSecond(w, EngagementSeconds) * effect * defence * area;
        }

        return total;
    }

    /// <summary>The valuation before the combat-model review (for <see cref="RulesAdapter.Legacy"/> comparisons).</summary>
    private static double LegacyDps(UnitStats stats)
    {
        double total = 0;
        foreach (var w in stats.Weapons)
        {
            var shots = w.ReloadDelay > 0 ? Math.Max(w.MagazineSize, 1) : 1;
            var cycle = w.ReloadDelay > 0 ? (shots - 1) * w.ShootDelay + Math.Max(w.ShootDelay, w.ReloadDelay) : Math.Max(w.ShootDelay, 1);
            var damage = w.Damage * (w.Energy ? 1.0 : 0.65) * (w.AreaRadius > Simulation.Math.Fix.Zero ? 1.3 : 1.0);
            total += damage * shots * Simulation.SimWorld.TicksPerSecond / Math.Max(cycle, 1);
        }

        return total;
    }

    /// <summary>
    /// Hit points scaled up for armour (armour only stops physical damage, so it counts partly), plus part of the
    /// biggest shield the chassis can carry once researched (shields only stop energy weapons).
    /// </summary>
    public static double EffectiveHp(UnitStats stats) =>
        stats.MaxHp * 100.0 / (100 - stats.Armor * 0.6) + 0.2 * stats.ShieldOptions.Select(s => s.Max).DefaultIfEmpty(0).Max();
}
