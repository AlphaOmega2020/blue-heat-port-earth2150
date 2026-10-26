using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Units;
using Earth2150.UI.Designer;
using Earth2150.World;
using EarthTool.PAR.Models;

namespace Earth2150.UI;

/// <summary>Production tab of a unit design (original tab names: Land, Luft, Wasser, Zivil).</summary>
public enum DesignGroup
{
    Land,
    Air,
    Water,
    Civil,
}

/// <summary>Construction tab of a building (original: Produktion, Wirtschaft, Verteidigung, Andere).</summary>
public enum BuildingGroup
{
    Production,
    Economy,
    Defence,
    Other,
}

/// <summary>Research tab (original: Chassis, Waffen, Munition, Spezialausrüstung).</summary>
public enum ResearchGroup
{
    Chassis,
    Weapon,
    Ammo,
    Special,
}

/// <summary>A unit design a factory can produce; <paramref name="Custom"/> = made in the Konstruktionszentrum (<see cref="DesignStore"/>).</summary>
public sealed record UnitDesign(string Blueprint, string Name, string Equipment, DesignGroup Group, UnitStats Stats, bool Custom = false);

/// <summary>A building a builder (or LC base) can construct.</summary>
public sealed record BuildingDesign(string Type, string Blueprint, string Name, BuildingGroup Group, UnitStats Stats);

/// <summary>A research topic as shown in the research panel.</summary>
public sealed record ResearchTopic(int Id, string Name, ResearchGroup Group, string? Mesh, ResearchDef Def);

/// <summary>
/// What the HUD offers: unit designs per factory (original objdef sample loadouts), buildings per faction and research
/// topics, plus German display names from language.lan ("translate" + entity/research name).
/// </summary>
public static class HudCatalog
{
    private static readonly Dictionary<ParFaction, List<UnitDesign>> DesignCache = new();
    private static readonly Dictionary<ParFaction, List<BuildingDesign>> BuildingCache = new();
    private static readonly Dictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ names

    /// <summary>Name of an entity or research id in the install's language, or the id itself when language.lan lacks it.</summary>
    public static string Name(string id)
    {
        if (NameCache.TryGetValue(id, out var cached))
            return cached;
        var key = "translate" + id;
        var text = GameAssets.Translate(key);
        var name = text == key || string.IsNullOrWhiteSpace(text) ? id : text.Trim();
        NameCache[id] = name;
        return name;
    }

    /// <summary>
    /// Name of a platoon: its banner's name in the install's language (the entities PLATOON_ED1..5, PLATOON_UCS1..5 and
    /// PLATOON_LC1..5) or "Zug 3" without one, and its number when it is not the first of that banner.
    /// </summary>
    public static string PlatoonName(ParFaction faction, int banner, int number)
    {
        var id = $"PLATOON_{faction}{banner}";
        var name = Name(id);
        var baseName = name == id ? UiText.F("Zug {0}", banner) : name;
        return number > 1 ? $"{baseName} {number}" : baseName;
    }

    public static string ChassisOf(string blueprint) => blueprint.Split('#', 2)[0].Trim();

    /// <summary>All mounted parts (weapons, sub-weapons, equipment) of a blueprint.</summary>
    public static IEnumerable<string> PartsOf(string blueprint)
    {
        var parts = blueprint.Split('#', 2);
        return parts.Length < 2 ? [] : parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).SelectMany(m => m.Split('@'));
    }

    /// <summary>Chassis name of a unit or building blueprint ("HT 600 Kaukasus", "Raffinerie"); a custom design's own name.</summary>
    public static string DisplayName(string blueprint) => DesignStore.Find(blueprint)?.Name ?? Name(ChassisOf(blueprint));

    /// <summary>Comma-separated names of a blueprint's weapons and equipment (banners skipped).</summary>
    public static string EquipmentLine(string blueprint) =>
        string.Join(", ", PartsOf(blueprint).Where(p => !p.Contains("BANNER", StringComparison.OrdinalIgnoreCase))
            .Select(Name).Distinct());

    public static ParFaction FactionOf(string blueprint) => UnitComposer.FactionOf(blueprint);

    /// <summary>
    /// Compact weapon name for tile captions ("Schwerer Raketenwerfer UPG1" → "Schw. Raketenwerfer +1"). The adjective
    /// abbreviations are German, so they apply only to a German install; other languages keep the full name, which the
    /// tiles cut with "…" where it does not fit.
    /// </summary>
    public static string ShortName(string name)
    {
        name = name.Replace(" UPG1", " +1").Replace(" UPG2", " +2").Replace(" UPG", " +1");
        if (GameAssets.LanguageCode == "de")
            name = name.Replace("Schwerer ", "Schw. ").Replace("Schwere ", "Schw. ").Replace("Schweres ", "Schw. ");
        return name.Trim();
    }

    /// <summary>Main weapon (or equipment) of a design, shortened, for the second caption line.</summary>
    public static string MainPartName(string blueprint) =>
        PartsOf(blueprint).Where(p => !p.Contains("BANNER", StringComparison.OrdinalIgnoreCase)).Select(p => ShortName(Name(p))).FirstOrDefault() ?? "";

    /// <summary>Building type of a structure blueprint ("Base", "Factory", "Refinery", ...), or "".</summary>
    public static string BuildingType(string blueprint) =>
        GameAssets.Rules.Find(ChassisOf(blueprint))?.Model is Building b ? b.BuildingType.ToString() : "";

    // ------------------------------------------------------------------ who can do what

    /// <summary>
    /// LC main base / headquarters: deliver self-assembling buildings (LC has no builder vehicles). The landing zone
    /// ("TransportCenter") also orders buildings, a stand-in for what the home base flew in: several LC missions start
    /// with nothing but a landing zone (see docs/formats/ECO.md, "Mission playability").
    /// </summary>
    public static bool IsLcConstructionBase(Unit unit) =>
        unit.IsStructure && FactionOf(unit.TypeId) == ParFaction.LC &&
        BuildingType(unit.TypeId) is "MinningResourceTransportBase" or "Headquater" or "TransportCenter";

    public static bool CanConstruct(Unit unit) =>
        unit is { IsAlive: true, UnderConstruction: false } && (unit.Stats.CanBuild || IsLcConstructionBase(unit));

    public static bool IsFactory(Unit unit) =>
        unit is { IsAlive: true, UnderConstruction: false } && unit.Stats.Structure?.Role == StructureRole.Factory;

    public static bool IsResearchCenter(Unit unit) =>
        unit is { IsAlive: true, UnderConstruction: false } && unit.Stats.Structure?.Role == StructureRole.ResearchCenter;

    // ------------------------------------------------------------------ research availability

    /// <summary>Whether every requirement can still be met (no game-mode gate such as NOT_FOR_BUILD in the chain).</summary>
    public static bool Reachable(SimWorld world, IEnumerable<int> requirements)
    {
        var memo = ReachableMemo(world);
        return requirements.All(id => IsReachable(world, id, memo, 0));
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SimWorld, Dictionary<int, bool>> Memo = new();

    private static Dictionary<int, bool> ReachableMemo(SimWorld world) => Memo.GetValue(world, _ => new Dictionary<int, bool>());

    private static bool IsReachable(SimWorld world, int id, Dictionary<int, bool> memo, int depth)
    {
        if (memo.TryGetValue(id, out var known))
            return known;
        if (!world.ResearchCatalog.TryGetValue(id, out var def) || def.Gate || depth > 64)
            return memo[id] = false;
        memo[id] = false; // cycle guard
        return memo[id] = def.Requires.All(r => IsReachable(world, r, memo, depth + 1));
    }

    /// <summary>Names of the research topics still missing for <paramref name="requirements"/>.</summary>
    public static IEnumerable<string> MissingResearch(SimWorld world, int player, IEnumerable<int> requirements) =>
        requirements.Where(id => !world.Player(player).Research.Has(id))
            .Select(id => world.ResearchCatalog.TryGetValue(id, out var def) ? ResearchName(def.Name) : $"#{id}");

    public static string ResearchName(string researchName) => Name(researchName);

    // ------------------------------------------------------------------ unit designs

    /// <summary>All producible sample designs of a faction, sorted by tab and price.</summary>
    public static IReadOnlyList<UnitDesign> Designs(ParFaction faction)
    {
        if (DesignCache.TryGetValue(faction, out var cached))
            return cached;

        var rules = GameAssets.Rules;
        var list = new List<UnitDesign>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in GameAssets.Loadouts)
        {
            var chassis = rules.Find(entry.Name);
            if (chassis is not { Category: ParCategory.Unit } || chassis.Faction != faction)
                continue;
            if (chassis.Kind is ParEntityKind.ResourceTransporter or ParEntityKind.UnitTransporter or ParEntityKind.BuildingTransporter)
                continue;
            var blueprint = entry.Mounts.Count == 0 ? entry.Name : UnitComposer.Blueprint(entry);
            if (!seen.Add(blueprint))
                continue;
            var stats = RulesAdapter.ForBlueprint(blueprint);
            if (stats.Cost <= 0)
                continue;
            list.Add(new UnitDesign(blueprint, Name(entry.Name), EquipmentLine(blueprint), GroupOf(chassis, blueprint), stats));
        }

        list = list.OrderBy(d => d.Group).ThenBy(d => d.Stats.Cost).ThenBy(d => d.Name, StringComparer.Ordinal).ToList();
        DesignCache[faction] = list;
        return list;
    }

    /// <summary>Production tab of any unit blueprint (custom designs: decides which factories build it).</summary>
    public static DesignGroup GroupOf(string blueprint) =>
        GameAssets.Rules.Find(ChassisOf(blueprint)) is { } chassis ? GroupOf(chassis, blueprint) : DesignGroup.Land;

    /// <summary>The player's own designs of a faction (<see cref="DesignStore"/>) as production entries.</summary>
    public static IReadOnlyList<UnitDesign> CustomDesigns(ParFaction faction)
    {
        if (CustomCache.Version == DesignStore.Version && CustomCache.Designs.TryGetValue(faction, out var cached))
            return cached;
        if (CustomCache.Version != DesignStore.Version)
            CustomCache = (DesignStore.Version, new Dictionary<ParFaction, List<UnitDesign>>());
        var list = DesignStore.For(faction)
            .Select(d => new UnitDesign(d.Blueprint, d.Name, EquipmentLine(d.Blueprint), GroupOf(d.Blueprint), RulesAdapter.ForBlueprint(d.Blueprint), Custom: true))
            .ToList();
        CustomCache.Designs[faction] = list;
        return list;
    }

    private static (int Version, Dictionary<ParFaction, List<UnitDesign>> Designs) CustomCache = (-1, new Dictionary<ParFaction, List<UnitDesign>>());

    private static DesignGroup GroupOf(ParEntity chassis, string blueprint)
    {
        var movement = chassis.Movement;
        if (movement is { Soil: 0, Road: 0, Air: 0 } && movement.Water + movement.DeepWater > 0)
            return DesignGroup.Water;
        var civil = chassis.Kind is ParEntityKind.Builder or ParEntityKind.Harvester or ParEntityKind.SupplyTransporter or ParEntityKind.Sapper ||
                    !PartsOf(blueprint).Any(p => GameAssets.Rules.Find(p)?.Model is Weapon);
        if (civil)
            return DesignGroup.Civil;
        return movement?.IsAircraft == true ? DesignGroup.Air : DesignGroup.Land;
    }

    /// <summary>
    /// Designs a factory offers: civil production (ED Produktionszentrum, UCS Zivilproduktion) builds civil units,
    /// weapon factories build land and air combat units, shipyards build ships. LC has no factories in the simulation yet.
    /// </summary>
    public static IReadOnlyList<UnitDesign> DesignsFor(SimWorld world, Unit factory)
    {
        var faction = FactionOf(factory.TypeId);
        var all = CustomDesigns(faction).Concat(Designs(faction)).Where(d => Reachable(world, d.Stats.RequiredResearch)).ToList();
        // A headquarters on "Konstruktion": the computer player's best designs of the researched parts come along.
        if ((world.ActiveHeadquartersModes(factory.Owner) & HeadquartersMode.Construction) != 0)
            all.AddRange(AutoDesigns(world, factory.Owner, faction).Where(d => all.All(a => a.Blueprint != d.Blueprint)));
        var groups = BuildingType(factory.TypeId) switch
        {
            "Base" => [DesignGroup.Civil],
            "Factory" => [DesignGroup.Land, DesignGroup.Air],
            "WaterBase" => new[] { DesignGroup.Water },
            _ => [DesignGroup.Land, DesignGroup.Air, DesignGroup.Civil],
        };
        var offered = all.Where(d => groups.Contains(d.Group)).ToList();
        // Ships come only from shipyards, and shipyards build nothing else (the simulation enforces both).
        if (groups.Contains(DesignGroup.Water))
            return offered;
        return offered.Count > 0 ? offered : all.Where(d => d.Group != DesignGroup.Water).ToList();
    }

    /// <summary>
    /// The headquarters' "Konstruktion" (the original's computer player designing units, feature 0x2): of the computer
    /// player's designs (AI.FactionCatalog: legal designer combinations of each chassis and weapon) whose parts the
    /// player has researched, the three best per movement (ground, air, water) by fighting value per credit, named like
    /// the designer names them and marked "Auto".
    /// </summary>
    public static IReadOnlyList<UnitDesign> AutoDesigns(SimWorld world, int player, ParFaction faction)
    {
        var catalog = AI.FactionCatalog.For(faction);
        return catalog.Combat.Concat(catalog.Naval)
            .Where(d => world.MeetsRequirements(player, d.Stats.RequiredResearch))
            .GroupBy(d => d.Movement == Simulation.Navigation.MovementClass.Hover ? Simulation.Navigation.MovementClass.Ground : d.Movement)
            .OrderBy(g => g.Key)
            .SelectMany(g => g.OrderByDescending(d => d.Score).ThenBy(d => d.Blueprint, StringComparer.Ordinal).Take(3))
            .Select(d => new UnitDesign(d.Blueprint, UiText.F("Auto: {0}", UnitDesigner.SuggestName(faction, d.Blueprint)), EquipmentLine(d.Blueprint),
                GroupOf(d.Blueprint), d.Stats))
            .ToList();
    }

    public static string GroupTitle(DesignGroup group) => group switch
    {
        DesignGroup.Air => Menu.MenuText.T("translateTabProductionAirLong", "Luft"),
        DesignGroup.Water => Menu.MenuText.T("translateTabProductionWaterLong", "Wasser"),
        DesignGroup.Civil => Menu.MenuText.T("translateTabProductionCivilLong", "Zivil"),
        _ => Menu.MenuText.T("translateTabProductionLandLong", "Land"),
    };

    // ------------------------------------------------------------------ buildings

    /// <summary>Constructible buildings of a faction (no walls, tunnels, build stages or campaign-only buildings; shipyards go on the shore).</summary>
    public static IReadOnlyList<BuildingDesign> Buildings(ParFaction faction)
    {
        if (BuildingCache.TryGetValue(faction, out var cached))
            return cached;

        // Tunnel entrances are offered (the surface half; its lower end needs a never-researchable topic).
        var excluded = new HashSet<string> { "Copula", "LaserWall", "Wall", "Bridge", "Tunnel" };
        var list = new List<BuildingDesign>();
        foreach (var entity in GameAssets.Rules.OfCategory(ParCategory.Building, faction))
        {
            if (entity.Model is not Building b || excluded.Contains(b.BuildingType.ToString()) || (entity.Cost ?? 0) <= 0)
                continue;
            if (entity.Name.Contains("NOT_FOR_BUILD", StringComparison.OrdinalIgnoreCase) || entity.Name.Contains("WALL", StringComparison.OrdinalIgnoreCase))
                continue;
            if (GameAssets.Rules.GetRequiredResearch(entity).Any(r => r.IsSelfReferencing))
                continue;
            var blueprint = RulesAdapter.BuildingBlueprint(entity.Name, []);
            list.Add(new BuildingDesign(entity.Name, blueprint, Name(entity.Name), BuildingGroupOf(b), RulesAdapter.ForBlueprint(blueprint)));
        }

        list = list.OrderBy(d => d.Group).ThenBy(d => d.Stats.Cost).ThenBy(d => d.Name, StringComparer.Ordinal).ToList();
        BuildingCache[faction] = list;
        return list;
    }

    /// <summary>The build menu's group of a building on the map (the "Gebäude" list's tabs, UI.HudRoster); Other when unknown.</summary>
    public static BuildingGroup GroupOfStructure(string blueprint)
    {
        if (StructureGroupCache.TryGetValue(blueprint, out var group))
            return group;
        group = GameAssets.Rules.Find(ChassisOf(blueprint))?.Model is Building b ? BuildingGroupOf(b) : BuildingGroup.Other;
        StructureGroupCache[blueprint] = group;
        return group;
    }

    private static readonly Dictionary<string, BuildingGroup> StructureGroupCache = new(StringComparer.OrdinalIgnoreCase);

    private static BuildingGroup BuildingGroupOf(Building b)
    {
        switch (b.BuildingTabType.ToString())
        {
            case "Production": return BuildingGroup.Production;
            case "Economy": return BuildingGroup.Economy;
            case "Defence" or "Defense": return BuildingGroup.Defence;
            case "Other": return BuildingGroup.Other;
        }

        // LC buildings carry no tab; derive one from the building type.
        return b.BuildingType.ToString() switch
        {
            "PowerPlant" or "SolarPower" or "EnergyBattery" or "Base" or "Factory" or "MinningResourceTransportBase" or "SupplyCenter" => BuildingGroup.Production,
            "Mine" or "Refinery" or "Recycler" or "MinningRefinery" or "ResourceTransportBase" => BuildingGroup.Economy,
            "SDIDefence" or "Normal" => BuildingGroup.Defence,
            _ => BuildingGroup.Other,
        };
    }

    public static string GroupTitle(BuildingGroup group) => group switch
    {
        BuildingGroup.Economy => Menu.MenuText.T("translateTabBuildingsEconomyLong", "Wirtschaft"),
        BuildingGroup.Defence => Menu.MenuText.T("translateTabBuildingsDefenseLong", "Verteidigung"),
        BuildingGroup.Other => Menu.MenuText.T("translateTabBuildingsOtherLong", "Andere"),
        _ => Menu.MenuText.T("translateTabBuildingsProductionLong", "Produktion"),
    };

    // ------------------------------------------------------------------ research

    /// <summary>Research topics of a faction plus the neutral (shared ammunition) topics that can ever be researched.</summary>
    public static IReadOnlyList<ResearchTopic> ResearchTopics(SimWorld world, ParFaction faction)
    {
        var list = new List<ResearchTopic>();
        foreach (var r in GameAssets.Rules.Research)
        {
            if (r.Faction != faction && r.Faction != ParFaction.Neutral)
                continue;
            if (!world.ResearchCatalog.TryGetValue(r.Id, out var def) || def.Gate || !Reachable(world, [r.Id]))
                continue;
            var group = r.Type switch
            {
                ParResearchType.Chassis => ResearchGroup.Chassis,
                ParResearchType.Weapon => ResearchGroup.Weapon,
                ParResearchType.Ammo => ResearchGroup.Ammo,
                _ => ResearchGroup.Special,
            };
            list.Add(new ResearchTopic(r.Id, ResearchName(r.Name), group, string.IsNullOrEmpty(r.Mesh) ? null : r.Mesh, def));
        }

        return list.OrderBy(t => t.Group).ThenBy(t => t.Def.Cost).ThenBy(t => t.Id).ToList();
    }

    public static string GroupTitle(ResearchGroup group) => group switch
    {
        ResearchGroup.Weapon => Menu.MenuText.T("translateTabWeapon", "Waffen"),
        ResearchGroup.Ammo => Menu.MenuText.T("translateTabAmmo", "Munition"),
        ResearchGroup.Special => Menu.MenuText.T("translateTabSpecial", "Spezialausrüstung"),
        _ => Menu.MenuText.T("translateTabChassis", "Chassis"),
    };
}
