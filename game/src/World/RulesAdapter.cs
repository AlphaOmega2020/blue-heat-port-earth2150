using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using EarthTool.PAR.Enums;
using EarthTool.PAR.Models;

namespace Earth2150.World;

/// <summary>
/// Translates original parameters into simulation stats. Unit conversions are working assumptions
/// (see docs/formats/PAR.md for confidence, "Combat model"): delays are 20 Hz ticks, movement delay = ticks per cell,
/// projectile speed = 1/64 cell per tick, area hit range (HitRange) and ranges in cells. Weapons fire all barrels
/// (FireType Full) or half of them (Half) per shot; energy weapons recharge their battery one charge per ReloadDelay
/// ticks; lasers heat (CalorificCapacity), ion and electro hits disable (DisableResist); shields come from the
/// chassis' shield generator line.
/// </summary>
public static partial class RulesAdapter
{
    private static readonly Dictionary<string, UnitStats> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static UnitStats ForBlueprint(string blueprint)
    {
        if (Cache.TryGetValue(blueprint, out var cached))
            return cached;

        var rules = GameAssets.Rules;
        var parts = blueprint.Split('#', 2);
        var chassis = rules.Find(parts[0].Trim());
        var mesh = chassis?.Mesh ?? parts[0].Trim();
        var info = GameAssets.GetMeshInfo($"meshes\\{mesh}.msh");

        var weapons = new List<WeaponStats>();
        var mounts = parts.Length > 1 ? parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        HarvestStats? harvest = null;
        RepairStats? repair = null;
        RegeneratorStats? regenerator = null;
        BannerStats? banner = null;
        SensorStats? sensor = null;
        for (var slot = 0; slot < mounts.Length && slot < 4; slot++)
        {
            var names = mounts[slot].Split('@');
            for (var index = 0; index < names.Length; index++)
            {
                var name = names[index];
                var part = rules.Find(name);
                // Banners (LookRoundTypeMask bit 1): experience levels for own and allied entities nearby (SimWorld.Experience).
                if (part?.Model is OmnidirectionalEquipment { BannerAddExperienceLevel: > 0 } flag && ((int)flag.LookRoundTypeMask & 1) != 0 && !Legacy &&
                    (banner == null || flag.BannerAddExperienceLevel > banner.Levels || flag.LookRoundRange > banner.Range))
                    banner = new BannerStats(Math.Max(flag.BannerAddExperienceLevel, banner?.Levels ?? 0), Math.Max(flag.LookRoundRange, banner?.Range ?? 0));
                // Radars, detectors, screamers, shadow generators (LookRoundTypeMask 2, 4, 8; SimWorld.Stealth).
                if (part?.Model is OmnidirectionalEquipment look && !Legacy)
                    sensor = SensorStats.Combine(sensor, SensorStats.Of((int)look.LookRoundTypeMask, look.LookRoundRange));
                if (part?.Model is ContainerTransporter grabber)
                    harvest = CarrierOf(grabber);
                if (part?.Model is Repairer repairer && !Legacy)
                    repair = RepairOf(name, repairer);
                // LC regenerator (LCSREG1-3): RegenerationHPMultiple within LookRoundRange sight levels.
                if (part?.Model is OmnidirectionalEquipment { RegenerationHPMultiple: > 1 } omni && !Legacy)
                    regenerator = new RegeneratorStats
                    {
                        Multiple = omni.RegenerationHPMultiple,
                        Radius = Math.Max(omni.LookRoundRange, 1) * Simulation.Vision.VisionGrid.CellsPerSightLevel,
                    };
                if (part?.As<Weapon>() is not { } weapon)
                    continue; // banners and equipment carry no weapon
                var mount = info?.Attachments[MeshInfo.FirstCannon + slot];
                weapons.Add(Weapon(name, weapon, rules, mount, slot, BarrelHeight(info, slot, names, index)));
            }
        }

        if (chassis?.Model is Harvester harvester)
            harvest = new HarvestStats { Mode = HarvestMode.Dig, Capacity = Math.Max(harvester.ContainerCount, 1), TicksPerContainer = Math.Max(harvester.TicksPerContainer, 1) };

        var building = chassis?.Model as Building;
        var works = WorksOf(chassis);
        // A missile silo carries its ballistic missile like an ammunition weapon: supply brings it (RulesAdapter.SuperWeapons).
        if (building != null && !Legacy && SiloWeapon(building) is { } silo)
            weapons.Add(silo);
        // Price and build time: chassis plus every mounted part.
        var partNames = mounts.SelectMany(m => m.Split('@'));
        var cost = (chassis?.Cost ?? 0) + partNames.Sum(n => rules.Find(n)?.Cost ?? 0);
        // A building that builds itself takes its scaffold's closing and opening on top (StructureStats.DomeClosingTicks,
        // DomeOpeningTicks). The length comes from the original mesh, never from a mod's: every peer has the same.
        var dome = ParScaffold.DomeTicksOf(rules, chassis, name => GameAssets.GetMeshInfo($"meshes\\{name}.msh")?.AnimationLengths[2] ?? 0);
        var buildTicks = (chassis?.BuildTime ?? 200) + partNames.Sum(n => rules.Find(n)?.BuildTime ?? 0) + (dome?.Total ?? 0);
        var arm = ParBuilderArm.Ticks(chassis);
        var stats = new UnitStats
        {
            MaxHp = Math.Max(chassis?.HitPoints ?? 100, 1),
            Cost = Math.Max(cost, 0),
            BuildTicks = Math.Max(buildTicks, 1),
            CanBuild = chassis?.Model is Builder,
            // Rules angles are 256 per turn; the sim uses binary angles (65536 per turn).
            BuildFacing = chassis?.Model is Builder facing ? (facing.BuildObjectAnimationAngle * 256) & 0xFFFF : 0,
            BuildArmRaiseTicks = arm.Raise,
            BuildArmLowerTicks = arm.Lower,
            RequiredResearch = (chassis?.RequiredResearch ?? []).Concat(partNames.SelectMany(n => rules.Find(n)?.RequiredResearch ?? []))
                .Distinct().OrderBy(id => id).ToArray(),
            // The campaign's unit transporters (EDUTA1, UCSUTA1, LCUTA1) hover; their movement delays give only air.
            Movement = chassis?.Model is UnitTransporter or BuildingTransporter ? MovementClass.Air : MovementOf(chassis?.Movement),
            Armor = Math.Clamp(chassis?.Armor ?? 0, 0, 90),
            Speed = building != null || works != WorksKind.None ? Fix.Zero : Speed(chassis?.Movement),
            // The delay experience shortens (SimWorld.Experience; Unit.Speed).
            MoveDelay = building != null || works != WorksKind.None || Legacy ? 0 : MoveDelay(chassis?.Movement),
            MoveDelays = building != null || works != WorksKind.None || Legacy || chassis?.Movement is not { } delays ? null
                : new[] { delays.Soil, delays.Road, delays.Sand, delays.Bank, delays.Water, delays.DeepWater },
            TurnRate = 32768,
            SightRadius = SightRadius(chassis, partNames, MovementOf(chassis?.Movement)),
            VeteranSightRadius = Legacy ? 0 : SightRadius(chassis, partNames, MovementOf(chassis?.Movement), weaponBonus: 1),
            Banner = banner,
            Sensor = sensor,
            Sapper = chassis?.Model is Sapper sapperChassis && !Legacy ? SapperOf(sapperChassis) : null,
            // The original's mines spare StandType 0 and 2 (the hovering LC units, Earth2150.exe 0x498544).
            TriggersMines = building != null || works != WorksKind.None ||
                            (int)((chassis?.Model as EarthTool.PAR.Models.Abstracts.DestructibleEntity)?.StandType ?? EarthTool.PAR.Enums.StandType.Accurate) is not (0 or 2),
            Weapons = weapons,
            Harvest = harvest,
            // Wall segments and bridge pieces are passive objects in the rules but immobile sites in the simulation.
            Structure = building != null ? Structure(building, chassis!, info, dome) : works != WorksKind.None ? new StructureStats() : null,
            Builder = chassis?.Model is Builder builder ? BuilderOf(builder) : null,
            Works = works,
            CalorificCapacity = Legacy ? 0 : Math.Max((chassis?.Model as EarthTool.PAR.Models.Abstracts.DestructibleEntity)?.CalorificCapacity ?? 0, 0),
            DisableResist = Math.Max((chassis?.Model as EarthTool.PAR.Models.Abstracts.DestructibleEntity)?.DisableResist ?? 0, 0),
            // StoreableFlags bit 1 (every LC entity): electronics recover even from the cap (Earth2150.exe 0x40C179).
            ElectronicsRecover = ((int)((chassis?.Model as EarthTool.PAR.Models.Abstracts.DestructibleEntity)?.StoreableFlags ?? 0) & 1) != 0,
            HpRegeneration = Legacy ? 0 : Math.Max(chassis?.HpRegeneration ?? 0, 0),
            // Buildings carry the same generator lines (ShieldGeneratorId, MaxShieldUpgrade 2); they get one only by the
            // building upgrade (SetBuildingShieldCommand, Simulation.SimWorld.Refit), never with their construction.
            ShieldOptions = Legacy || works != WorksKind.None ? [] : ShieldOptions(chassis),
            Repair = repair,
            Regenerator = regenerator,
            Supply = chassis?.Model is SupplyTransporter transporter && !Legacy ? SupplyOf(transporter) : null,
            TransportCapacity = chassis?.Model is UnitTransporter carrier ? Math.Max(carrier.UnitsCount, 1) : 0,
            VehicleSpeed = chassis?.Model is EarthTool.PAR.Models.Abstracts.VerticalTransporter vertical ? Math.Max(vertical.VehicleSpeed, 0) : 0,
            // The original's military unit limit counts units with a weapon in any slot and minelayers (SimWorld.UnitLimit).
            Military = building == null && (weapons.Count > 0 || chassis?.Kind == ParEntityKind.Sapper),
            AimPoints = Legacy ? [] : AimPointsOf(info),
            BodyTop = info?.Footprint is { } body ? Fix.FromRatio(body.Heights.Max(), 256) : Fix.Zero,
        };
        Cache[blueprint] = stats;
        return stats;
    }

    /// <summary>
    /// Where shots at an entity aim: its mesh's hit-target markers HT1..HT4 (attachments 24-27; the original aims at HT1
    /// of a unit and at the marker of a building nearest to the shooter, 0x549F20 and 0x41D1F0), else the centre marker's
    /// height. Model space at heading 0 in cells: X ahead, Y to the right, Z up.
    /// </summary>
    private static IReadOnlyList<AimPoint> AimPointsOf(MeshInfo? info)
    {
        if (info == null)
            return [];
        var points = new List<AimPoint>();
        for (var i = MeshInfo.FirstHitTarget; i < MeshInfo.FirstHitTarget + 4; i++)
        {
            // Godot space: X ahead, Z to the right (game Y), Y up.
            if (info.Attachments[i] is { } marker)
                points.Add(new AimPoint(Fix.FromFloat(marker.Position.X), Fix.FromFloat(marker.Position.Z), Fix.FromFloat(Math.Max(marker.Position.Y, 0f))));
        }

        if (points.Count == 0 && info.Attachments[MeshInfo.Center] is { } center)
            points.Add(new AimPoint(Fix.Zero, Fix.Zero, Fix.FromFloat(Math.Max(center.Position.Y, 0f))));
        return points;
    }

    /// <summary>
    /// Height of a weapon's barrel above the ground in cells: the chassis' cannon mount (its visible position), for a
    /// sub-weapon plus its host's own cannon slot less the sub-weapon's IN offset (as <see cref="Rendering.UnitComposer"/>
    /// stacks them), plus the weapon's first muzzle marker (MI1).
    /// </summary>
    private static Fix BarrelHeight(MeshInfo? chassis, int slot, string[] names, int index)
    {
        if (Legacy || chassis == null)
            return Fix.Zero;
        var height = chassis.CannonPositions[slot]?.Y ?? chassis.Attachments[MeshInfo.FirstCannon + slot]?.Position.Y ?? 0f;
        var part = MeshInfoOf(names[index]);
        if (index > 0 && MeshInfoOf(names[0]) is { } host)
        {
            height += host.CannonPositions[0]?.Y ?? host.Attachments[MeshInfo.FirstCannon]?.Position.Y ?? 0f;
            height -= part?.Attachments[MeshInfo.Interface]?.Position.Y ?? 0f;
        }

        height += part?.Attachments[MeshInfo.FirstMarker]?.Position.Y ?? 0f;
        return Fix.FromFloat(Math.Max(height, 0f));
    }

    private static MeshInfo? MeshInfoOf(string entity) => GameAssets.GetMeshInfo($"meshes\\{GameAssets.Rules.Find(entity)?.Mesh ?? entity}.msh");

    /// <summary>
    /// Research topics from the rules. Times are minutes with one research centre (assumed); skirmish maps use the
    /// skirmish cost/time columns, campaign missions the campaign ones. Self-referencing topics are game-mode gates.
    /// </summary>
    public static Dictionary<int, ResearchDef> ResearchCatalog(bool skirmish) =>
        GameAssets.Rules.Research.ToDictionary(r => r.Id, r => new ResearchDef(
            r.Id,
            r.Name,
            Math.Max(skirmish ? r.SkirmishCost : r.CampaignCost, 0),
            Math.Max(skirmish ? r.SkirmishTime : r.CampaignTime, 1) * 60 * SimWorld.TicksPerSecond,
            r.RequiredResearch.Where(id => id != r.Id).ToArray(),
            r.IsSelfReferencing));

    /// <summary>Lowest sight level (ED ground units and all buildings have 2) and the extra cells aircraft see.</summary>
    private const int MinSightLevel = 2;
    private const int AirSightBonus = 2;

    /// <summary>
    /// Sight radius in cells: the highest sight level of the chassis (SightRange) and of its mounted weapons and
    /// equipment (RangeOfSight), times <see cref="Simulation.Vision.VisionGrid.CellsPerSightLevel"/>, plus a little for
    /// aircraft. ED tanks see 8 cells (12 with rockets or a heavy cannon), UCS/LC units 16, radars 24 (docs/formats/PAR.md).
    /// </summary>
    private static int SightRadius(ParEntity? chassis, IEnumerable<string> parts, MovementClass movement, int weaponBonus = 0)
    {
        var rules = GameAssets.Rules;
        // weaponBonus: experience raises the weapons' sight level (EXPERIENCE_PARAM [4], Earth2150.exe 0x455560), not the chassis'.
        var level = Math.Max(chassis?.SightRange ?? 0, parts.Select(n => rules.Find(n) is { } p ? (p.SightRange ?? 0) + (p.Model is Weapon ? weaponBonus : 0) : 0)
            .DefaultIfEmpty(0).Max());
        var cells = Math.Max(level, MinSightLevel) * Simulation.Vision.VisionGrid.CellsPerSightLevel;
        return movement == MovementClass.Air ? cells + AirSightBonus : cells;
    }

    /// <summary>
    /// A container transporter carries one container (the carrier script's HaveContainer) and takes as long to load as its
    /// grabber's two runs, one frame a tick, plus three ticks: the tick each run reports itself done and the hand-over's
    /// (SimWorld.Containers).
    /// </summary>
    private static HarvestStats CarrierOf(ContainerTransporter grabber)
    {
        var down = Math.Max(grabber.AnimContainerDownEnd - grabber.AnimContainerDownStart, 0);
        var up = Math.Max(grabber.AnimContainerUpEnd - grabber.AnimContainerUpStart, 0);
        return new HarvestStats { Mode = HarvestMode.Carry, Capacity = 1, TicksPerContainer = down + up + 3, GrabDownTicks = down, GrabUpTicks = up };
    }

    /// <summary>
    /// Blueprint of a building as placed by a level: explicit add-ons (banners, turrets) if given, otherwise its
    /// built-in tower weapons (InitCannonId1-4) on cannon slots 1-4. A blueprint already given (with '#') stays as it is.
    /// </summary>
    public static string BuildingBlueprint(string type, IReadOnlyList<string> addons)
    {
        if (addons.Count > 0)
            return $"{type} # {string.Join(' ', addons)}";
        if (type.Contains('#'))
            return type;
        if (GameAssets.Rules.Find(type)?.Model is not Building b)
            return type;
        var cannons = new[] { b.InitCannonId1, b.InitCannonId2, b.InitCannonId3, b.InitCannonId4 }.TakeWhile(c => !string.IsNullOrEmpty(c)).ToList();
        return cannons.Count > 0 ? $"{type} # {string.Join(' ', cannons)}" : type;
    }

    /// <summary>
    /// Builder works an entity is part of: passive bridge pieces (PassiveMask 0x100), passive wall segments (they name
    /// their construction animation in WallCopulaId) and the LC laser-fence tower (building type LaserWall).
    /// </summary>
    public static WorksKind WorksOf(ParEntity? entity) => entity?.Model switch
    {
        Building b when b.BuildingType.ToString() == "LaserWall" => WorksKind.LaserWall,
        Passive p when entity.Kind == ParEntityKind.Passive && ((int)p.PassiveMask & 0x100) != 0 => WorksKind.Bridge,
        Passive p when entity.Kind == ParEntityKind.Passive && !string.IsNullOrEmpty(p.WallCopulaId) => WorksKind.Wall,
        _ => WorksKind.None,
    };

    /// <summary>
    /// Walls and bridges of a builder: WallId names the wall segment, BridgeId the first of seven consecutive bridge
    /// pieces (1 narrow end, 2 narrow span, 4 wide span, 6/7 wide ends), which the engine addresses by type id.
    /// </summary>
    private static BuilderStats BuilderOf(Builder builder)
    {
        var rules = GameAssets.Rules;
        BridgePieces? bridge = null;
        if (rules.Find(builder.BridgeId) is { } first)
        {
            string Piece(int n) => rules.FindByTypeId(first.TypeId + (uint)(n - 1))?.Name ?? first.Name;
            bridge = new BridgePieces(Piece(1), Piece(2), Piece(4), Piece(6), Piece(7));
        }

        return new BuilderStats
        {
            Wall = string.IsNullOrEmpty(builder.WallId) ? null : builder.WallId, Bridge = bridge,
            // Tunnels it digs: profile id (Tunnels.atd) and work per cell.
            TunnelId = builder.TunnelNumber > 0 ? builder.TunnelNumber : -1, TunnelTicks = Math.Max(builder.TunnelBuildTime, 1),
            // Terraforming: work per levelled / dug trench cell.
            FlattenTicks = Math.Max(builder.FlatBuildTime, 1), TrenchTicks = Math.Max(builder.TrenchBuildTime, 1),
        };
    }

    /// <summary>
    /// Building rules. Tunnel entrances come in pairs that follow each other in the rules: EDBEN1/UCSBEN1 stand on the
    /// surface, EDBEN2/UCSBEN2 below; BuildingTunnelNumber is the profile of the room under them. Production buildings
    /// take their exit from the mesh: every original one has a PR slot (where the unit is made, inside) and an MV slot
    /// one or two cells ahead of it along the model's +X, in front of the door (e.g. EDBFA PR (1, 1), MV (2, 1)).
    /// </summary>
    private static StructureStats Structure(Building b, ParEntity entity, MeshInfo? mesh, DomeTicks? dome)
    {
        var role = b.BuildingType.ToString() switch
        {
            "Mine" => StructureRole.Mine,
            "Refinery" or "ResourceTransportBase" => StructureRole.Refinery,
            // LC's skirmish mine (LCBMR, "Recycler") extracts and refines in place like the campaign mining refinery.
            "MinningRefinery" or "Recycler" => StructureRole.MiningRefinery,
            "ResearchCenter" => StructureRole.ResearchCenter,
            // LC's main base (LCBBF) produces LC units.
            "Base" or "Factory" or "WaterBase" or "MinningResourceTransportBase" => StructureRole.Factory,
            "TunnelEntrance" => StructureRole.TunnelEntrance,
            "SupplyCenter" => StructureRole.SupplyCenter,
            // UCSBTE: vehicles on its pad come out at the teleporter it is connected to (SimWorld.Teleport).
            "Teleport" => StructureRole.Teleporter,
            // The two-world campaign (SimWorld.Transport): landing zones fly units between the worlds, space ports launch credits.
            "TransportCenter" => StructureRole.LandingZone,
            "SpaceStation" => StructureRole.SpacePort,
            // Power plants, LC's solar power plant included (its power comes from its solar cells, SimWorld.AddOns); the
            // add-ons themselves (reactors, solar cells) give their power through their plant.
            "PowerPlant" or "SolarPower" => StructureRole.PowerPlant,
            "Generator" or "SolarBattery" => StructureRole.None,
            _ when PowerOf(b) > 0 => StructureRole.PowerPlant,
            _ => StructureRole.None,
        };
        return new StructureStats
        {
            Role = role,
            Footprint = LevelLoader.ShapeOf(entity.Name),
            BuildsAlone = dome != null,
            DomeClosingTicks = dome?.Closing ?? 0,
            DomeOpeningTicks = dome?.Opening ?? 0,
            Shipyard = b.BuildingType.ToString() == "WaterBase",
            TicksPerContainer = Math.Max(b.TickPerContainer, 0),
            SmeltTicks = Math.Max(b.ContainerSmeltingTicks, 1),
            // The crane that runs a container out of a mine or into a refinery: class B of the mesh, one frame a tick.
            CraneTicks = HandlesContainers(b) ? mesh?.AnimationLengths[1] ?? 0 : 0,
            Sluice = role == StructureRole.Refinery && !HandlesContainers(b),
            PowerProduced = PowerOf(b),
            PowerNeeded = Math.Max(b.NeedPower, 0),
            TunnelId = role == StructureRole.TunnelEntrance ? b.BuildingTunnelNumber : -1,
            LowerEntrance = role == StructureRole.TunnelEntrance &&
                            GameAssets.Rules.FindByTypeId(entity.TypeId + 1) is { Model: Building { BuildingType: var next } } lower &&
                            next.ToString() == "TunnelEntrance"
                ? lower.Name
                : null,
            Exit = role is StructureRole.Factory or StructureRole.Teleporter or StructureRole.TunnelEntrance ? ExitOf(mesh) : null,
            // A teleporter's pad: the PR slot (the original's entrance point, attachment 0x2E); vehicles come out at MV.
            Entry = role == StructureRole.Teleporter ? EntryOf(mesh) : null,
            Landing = role is StructureRole.LandingZone or StructureRole.SupplyCenter ? SlotOf(mesh, MeshInfo.Landing) : null,
            // Loading points only where containers come in or go out (input or output container, input sluice).
            Loading1 = TakesContainers(role, b) ? SlotOf(mesh, MeshInfo.Loading1) : null,
            Loading2 = TakesContainers(role, b) ? SlotOf(mesh, MeshInfo.Loading2) : null,
            LoadingAir = TakesContainers(role, b) ? SlotOf(mesh, MeshInfo.LoadingAir) : null,
            Loading1Heading = HeadingOf(mesh, MeshInfo.Loading1),
            Loading2Heading = HeadingOf(mesh, MeshInfo.Loading2),
            LoadingAirHeading = HeadingOf(mesh, MeshInfo.LoadingAir),
            ShipmentSize = Math.Max(b.ResourcesPerTransport, 0),
            // Output through a transport sluice: transport bases (EDBTC, UCSBTB) and LC's mining refinery (LCBSR).
            ShipsResources = b.BuildingType.ToString() is "ResourceTransportBase" or "MinningRefinery" &&
                             b.ResourceInputOutput.ToString().Contains("OutputTransportSluice", StringComparison.Ordinal),
            Transporter = role == StructureRole.LandingZone && !string.IsNullOrWhiteSpace(b.TransporterId) ? b.TransporterId.Trim() : null,
            // LC buildings come down from the sky under their building transporter (SimWorld.LcDelivery).
            DeliveredBy = !Legacy && !string.IsNullOrWhiteSpace(b.BuildLCTransporterId) &&
                          GameAssets.Rules.Find(b.BuildLCTransporterId.Trim())?.Model is BuildingTransporter
                ? b.BuildLCTransporterId.Trim()
                : null,
            BodyHeight = mesh?.Footprint is { } boxes ? boxes.Heights.Max() : 0,
            // Add-ons (SimWorld.AddOns): what a master takes, and whether this is one; LC's battery (LCBBA) stores
            // FullEnergyPowerInDay for one day at the set length of day (the stat is for the original's day, SimWorld.BatteryCapacityOf).
            AddOn = AddOnOf(b),
            MaxAddOns = AddOnOf(b) != null ? b.MaxSubBuildingCount : 0,
            IsAddOn = IsAddOnType(entity.Name),
            BatteryCapacity = b.BuildingType.ToString() == "EnergyBattery" && b.FullEnergyPowerInDay > 0
                ? (int)Math.Min((long)b.FullEnergyPowerInDay * SimWorld.TicksPerDay, int.MaxValue)
                : 0,
            // Missile control and silos, plasma control and cannons, weather control (RulesAdapter.SuperWeapons).
            Super = Legacy ? null : SuperOf(b),
            // Solar cells (and solar plants with power of their own) give less under clouds (SimWorld.Weather).
            Solar = b.BuildingType.ToString() is "SolarBattery" or "SolarPower",
            // Power networks (SimWorld.Power): the reach of plants and transmitters, and which building carries one on.
            PowerRange = Math.Max(b.PowerTransmitterRange, 0),
            ConnectRange = Math.Max(b.ConnectTransmitterRange, 0),
            Transmitter = b.BuildingType.ToString() == "EnergyTransmitter",
            Headquarters = b.BuildingType.ToString() == "Headquater",
        };
    }

    /// <summary>
    /// The add-on a master building takes (its SlaveBuildingId, when MaxSubBuildingCount allows any and the rules have it),
    /// as a blueprint with its built-in equipment: LC's solar cell LCBSB carries its panel LCCSB (InitCannonId1), which the
    /// simulation's AddOnCommand places with it like a level's or the starting kit's cells (before 2026-12-02 the command
    /// placed the bare LCBSB, its stands without the panel).
    /// </summary>
    private static string? AddOnOf(Building b) =>
        b.MaxSubBuildingCount > 0 && !string.IsNullOrWhiteSpace(b.SlaveBuildingId) && GameAssets.Rules.Find(b.SlaveBuildingId.Trim())?.Model is Building
            ? BuildingBlueprint(b.SlaveBuildingId.Trim(), [])
            : null;

    private static HashSet<string>? _addOnTypes;

    /// <summary>Whether some master building takes this type as its add-on (LCBSB, UCSBPR, EDBSI, UCSBPC).</summary>
    public static bool IsAddOnType(string type)
    {
        // AddOnOf gives the blueprint with its equipment ("LCBSB # LCCSB"): the set holds the type alone.
        _addOnTypes ??= GameAssets.Rules.Entities.Select(e => e.Model as Building).OfType<Building>().Select(AddOnOf).OfType<string>()
            .Select(a => a.Split('#')[0].Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _addOnTypes.Contains(type.Split('#')[0].Trim());
    }

    /// <summary>
    /// The MV slot as a cell offset in model space (x ahead, y to the right; Godot X/Z, see GameSpace), or null without one.
    /// </summary>
    private static (int X, int Y)? ExitOf(MeshInfo? mesh) => SlotOf(mesh, MeshInfo.Move);

    /// <summary>The PR slot as a cell offset in model space like <see cref="ExitOf"/> (a teleporter's pad, UCSBTE (1, 1)).</summary>
    private static (int X, int Y)? EntryOf(MeshInfo? mesh) => SlotOf(mesh, MeshInfo.Production);

    /// <summary>
    /// An attachment slot as a cell offset in model space like <see cref="ExitOf"/>. No building's MV, PR, LN or TR slot
    /// lies on a half cell (FootprintTests), so the rounding gives the original's cell at every heading.
    /// </summary>
    private static (int X, int Y)? SlotOf(MeshInfo? mesh, int slot) =>
        mesh?.Attachments.ElementAtOrDefault(slot) is { } a ? ((int)MathF.Round(a.Position.X), (int)MathF.Round(a.Position.Z)) : null;

    /// <summary>A mine, refinery or transport base whose rules let containers in or out (ResourceInputOutput &amp; 0x31).</summary>
    private static bool TakesContainers(StructureRole role, Building b) =>
        role is StructureRole.Mine or StructureRole.Refinery or StructureRole.MiningRefinery && ((int)b.ResourceInputOutput & 0x31) != 0;

    /// <summary>An attachment slot's heading in the simulation's units (65,536 per turn; the mesh has 256).</summary>
    private static int HeadingOf(MeshInfo? mesh, int slot) => (mesh?.Attachments.ElementAtOrDefault(slot)?.Heading ?? 0) << 8;

    /// <summary>A building with a container input or output (ResourceInputOutput &amp; 0x11; the original's own test, 0x423850): ED's.</summary>
    private static bool HandlesContainers(Building b) => ((int)b.ResourceInputOutput & 0x11) != 0;

    private const int MinShootDelay = 5;

    /// <summary>
    /// Ammunition weapons (NeedExternal 1) are refilled by supply (SimWorld.Support). This is the old stand-in's refill
    /// time, used only with CombatTuning.AmmoFallback, and by valuations (AI, balance) as a typical resupply cycle.
    /// </summary>
    public const int AmmoResupplyTicks = 30 * SimWorld.TicksPerSecond;

    /// <summary>
    /// DEBUG/balance experiments only (set before the first <see cref="ForBlueprint"/>): how energy weapons' MaxAmmo and
    /// ReloadDelay are read. Charge (default): a battery of MaxAmmo charges, one recharged per ReloadDelay ticks.
    /// Magazine: MaxAmmo shots, then the whole battery recharges in ReloadDelay ticks (the earlier conversion).
    /// </summary>
    public static string EnergyAmmoModel { get; set; } = "charge";

    /// <summary>
    /// DEBUG/balance comparisons only (set before the first <see cref="ForBlueprint"/>): the conversion before the
    /// combat-model review (one projectile per shot, energy magazines, every hit is hull damage, no shields, no HP
    /// regeneration, ammunition never runs out).
    /// </summary>
    public static bool Legacy { get; set; }

    /// <summary>
    /// The chassis' shield generator line (ShieldGeneratorId names its faction's SMALLGEN*, the line continues with
    /// MEDIUMGEN* and BIGGEN*) up to MaxShieldUpgrade (0 small, 1 medium, 2 big, none otherwise).
    /// </summary>
    private static IReadOnlyList<ShieldStats> ShieldOptions(ParEntity? chassis)
    {
        if (chassis?.Model is not EarthTool.PAR.Models.Abstracts.EquipableEntity equipable || string.IsNullOrEmpty(equipable.ShieldGeneratorId))
            return [];
        var max = (uint)equipable.MaxShieldUpgrade;
        if (max > 2)
            return [];
        var id = equipable.ShieldGeneratorId;
        var gen = id.IndexOf("GEN", StringComparison.OrdinalIgnoreCase);
        if (gen < 0)
            return [];
        var suffix = id[(gen + 3)..];
        var options = new List<ShieldStats>();
        string[] sizes = ["SMALLGEN", "MEDIUMGEN", "BIGGEN"];
        for (var level = 0; level <= max; level++)
        {
            if (GameAssets.Rules.Find(sizes[level] + suffix) is not { Model: ShieldGenerator generator } entity || generator.ShieldValue <= 0)
                continue;
            options.Add(new ShieldStats
            {
                Id = entity.Name, Level = level, Max = generator.ShieldValue, RegenTicks = Math.Max(generator.ReloadTime, 1),
                Cost = Math.Max(generator.ShieldCost, 0), RequiredResearch = entity.RequiredResearch.ToArray(),
            });
        }

        return options;
    }

    /// <summary>
    /// Ammunition upgrades of a missile: the following members of its PAR group (e.g. MIS_CH1 → MIS_CH2..4), each
    /// unlocked by its own research (type Ammo). Guided rockets (RocketType Guided50/75/100) home on their target.
    /// Each brings its own PlusRangeOfFire, guidance and blast radius (SimWorld.AmmoFor).
    /// </summary>
    private static IReadOnlyList<AmmoUpgrade> AmmoUpgrades(ParDatabase rules, string ammoId, int plusDamage)
    {
        if (rules.Find(ammoId) is not { Model: Missile } first)
            return [];
        var upgrades = new List<AmmoUpgrade>();
        for (var next = first.TypeId + 1; rules.FindByTypeId(next) is { Model: Missile missile } entity && entity.GroupIndex == first.GroupIndex; next++)
        {
            if (entity.RequiredResearch.Count == 0)
                break;
            upgrades.Add(new AmmoUpgrade
            {
                Id = entity.Name, RequiredResearch = entity.RequiredResearch.ToArray(), Damage = Math.Max(missile.Damage + plusDamage, 1),
                GuidanceTicks = GuidanceOf(missile),
                PlusRange = Math.Max(missile.PlusRangeOfFire, 0),
                AreaRadius = missile.HitType.ToString().Contains("Area", StringComparison.OrdinalIgnoreCase) ? Fix.FromInt(Math.Max(missile.HitRange, 1)) : Fix.Zero,
                RoundCost = Math.Max(missile.Cost, 0),
            });
        }

        return upgrades;
    }

    /// <summary>
    /// Repair equipment (EDREPAIR1/2, UCSREPAIR1/2): RepairHPPerTick hit points and RepairElectronicsPerTick ticks of
    /// disabling every TicksPerRepair ticks (5/5/4, UPG1 10/10/4), RepairerCapabilities 0x1 units, 0x2 buildings, 0x4/0x8
    /// take-over of units/buildings, 0x10 repaint, 0x20 upgrade. The EFTBP record's work times are its raw fields 23-25
    /// (Earth2150.exe repairer params +0x5C take-over, +0x60 repaint, +0x64 upgrade: 50/50/100, UPG1 25/20/70); the TMP
    /// names EarthTool gives them do not fit EFTBP, so they are read raw (see docs/formats/PAR.md).
    /// </summary>
    private static RepairStats RepairOf(string id, Repairer repairer)
    {
        var caps = (int)repairer.RepairerCapabilities;
        var raw = GameAssets.Rules.Find(id)?.Fields;
        int Raw(int field, int fallback) => raw is { Count: 44 } && !raw[field].IsString ? Math.Max(raw[field].Int, 1) : Math.Max(fallback, 1);
        return new RepairStats
        {
            Id = id,
            HpPerStep = Math.Max(repairer.RepairHPPerTick, 1),
            ElectronicsPerStep = Math.Max(repairer.RepairElectronicsPerTick, 0),
            TicksPerStep = Math.Max(repairer.TicksPerRepair, 1),
            RepairsUnits = (caps & 0x1) != 0,
            RepairsBuildings = (caps & 0x2) != 0,
            CapturesUnits = (caps & 0x4) != 0,
            CapturesBuildings = (caps & 0x8) != 0,
            Repaints = (caps & 0x10) != 0,
            Upgrades = (caps & 0x20) != 0,
            CaptureTicks = Raw(23, repairer.ConvertTankTime),
            RepaintTicks = Raw(24, repairer.RepaintTankTime),
            UpgradeTicks = Raw(25, repairer.UpgradeTankTime),
        };
    }

    private static readonly Dictionary<string, PartInfo?> Parts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Refitting rules of a chassis, building, weapon or equipment (SimWorld.PartResolver): its upgrade line (the members
    /// of its PAR group in order, e.g. EDUST1-3, EDWCA1-2; Earth2150.exe looks up the best researched member of the group,
    /// 0x52C0D0/0x52C1A0), research, price, build time (TimeOfBuild in ticks), hard points or plug, and a building's
    /// upgrade copulas (UpgradeCopulaSmallId/BigId).
    /// </summary>
    public static PartInfo? PartOf(string id)
    {
        if (Parts.TryGetValue(id, out var cached))
            return cached;
        var rules = GameAssets.Rules;
        PartInfo? info = null;
        if (rules.Find(id) is { } entity)
        {
            var line = rules.Groups.ElementAtOrDefault(entity.GroupIndex) is { } group && group.Entities.Any(e => e.Name == entity.Name)
                ? group.Entities.Select(e => e.Name).ToArray()
                : [entity.Name];
            var building = entity.Model as Building;
            info = new PartInfo
            {
                Id = entity.Name,
                Line = line,
                RequiredResearch = entity.RequiredResearch.ToArray(),
                Cost = Math.Max(entity.Cost ?? 0, 0),
                BuildTicks = Math.Max(entity.BuildTime ?? 0, 0),
                PlugType = entity.PlugType ?? 0,
                Slots = entity.Slots.ToArray(),
                SmallCopula = building != null && !string.IsNullOrEmpty(building.UpgradeCopulaSmallId) ? building.UpgradeCopulaSmallId : null,
                BigCopula = building != null && !string.IsNullOrEmpty(building.UpgradeCopulaBigId) ? building.UpgradeCopulaBigId : null,
                IsWeapon = entity.As<Weapon>() != null,
            };
        }

        Parts[id] = info;
        return info;
    }

    /// <summary>Supply transporter: AmmoCapacity rounds; handing over takes the AnimSupplyDown frames (one per tick, assumed).</summary>
    private static SupplyStats SupplyOf(SupplyTransporter transporter)
    {
        var put = Math.Clamp(Math.Abs(transporter.AnimSupplyDownEnd - transporter.AnimSupplyDownStart) + 1, 10, 200);
        return new SupplyStats { Capacity = Math.Max(transporter.AmmoCapacity, 1), PutTicks = put, LoadTicks = put };
    }

    /// <summary>Projectiles per shot: FireType Single fires one barrel, Full all of them, Half half of them.</summary>
    private static int Projectiles(Weapon weapon) => weapon.FireType.ToString() switch
    {
        "Full" => Math.Max(weapon.BarrelCount, 1),
        "Half" => Math.Max(weapon.BarrelCount / 2, 1),
        _ => 1,
    };

    /// <summary>
    /// Effect of a missile type: lasers heat the target, ion balls disable it, electro bolts damage and jam it (and
    /// cannot be dodged); everything else damages the hull.
    /// </summary>
    private static WeaponEffect EffectOf(Missile? missile) => missile?.Type.ToString() switch
    {
        "Laser" => WeaponEffect.Heat,
        "Ion" => WeaponEffect.Disable,
        "Electric" => WeaponEffect.DamageAndDisable,
        _ => WeaponEffect.Damage,
    };

    /// <summary>
    /// Power output: the rules' PowerLevel. LC solar power plants (LCBPP) have none of their own; their solar cells
    /// (LCBSB, 100 each, up to 10) give it while attached, like the UCS nuclear plant's reactors (UCSBPR, 200 each, up
    /// to 4, on top of the plant's 400). See SimWorld.AddOns.
    /// </summary>
    private static int PowerOf(Building b) => Math.Max(b.PowerLevel, 0);

    /// <summary>A weapon part's stats as the simulation uses them (unmounted), or null when the part is no weapon.</summary>
    public static WeaponStats? WeaponOf(string name) =>
        GameAssets.Rules.Find(name)?.As<Weapon>() is { } weapon ? Weapon(name, weapon, GameAssets.Rules, null, 0, Fix.Zero) : null;

    /// <summary>
    /// The weapon's missile type (its AmmoType, the engine's +0x68): 1 laser, 2 SDI laser, 3 electro, 4 chain gun and
    /// cannon, 6 rocket, 7 artillery, 8 sonic, 9 anti-rocket, 10 grenade, 11 bomb, 12 ion, 13 plasma, 14 plasma artillery.
    /// </summary>
    private const int SonicType = 8, BombType = 11, LaserType = 1, ElectroType = 3;

    /// <summary>
    /// Whether the weapon turns to its target again after the shooter or the target moved a quarter cell (the weapon
    /// flag 0x40, set when the weapon is made, Earth2150.exe 0x44C9C7-0x44CA1D): for missile types 1, 3, 4, 5, 6, 9, 12
    /// and 13 (table 0x44CA94), not for SDI, artillery, sonic, grenades and bombs, and never with an animated (1) or fixed
    /// (2) barrel (BarrelBetaType, the weapon's +0x54).
    /// </summary>
    private static bool ReAimsOnMove(Weapon weapon) =>
        weapon.AmmoType is 1 or 3 or 4 or 5 or 6 or 9 or 12 or 13 && (int)weapon.BarrelBetaType is not (1 or 2);

    /// <summary>
    /// How the missile flies (Earth2150.exe 0x49BDA0 picks the missile's tick by its Type; docs/formats/PAR.md "Projectile
    /// flight"). Types with no shot of a unit's weapon (SDI 2, anti-rocket 9, weather 15-16) keep the legacy flight.
    /// </summary>
    private static ShotFlight FlightOf(Missile? missile) => (int?)missile?.Type switch
    {
        1 or 3 => ShotFlight.Beam,
        4 or 5 => ShotFlight.Instant,
        6 => ShotFlight.Rocket,
        7 or 14 => ShotFlight.Ballistic,
        8 => ShotFlight.Sonic,
        10 => ShotFlight.Grenade,
        11 => ShotFlight.Bomb,
        12 or 13 => ShotFlight.Straight,
        _ => ShotFlight.Legacy,
    };

    /// <summary>
    /// A rocket's guidance interval (0x49F280 takes the target's aim point again every 8, 4 or 1 ticks for Guided50, 75,
    /// 100, and every tick for RocketType 0); 0 = unguided or no rocket.
    /// </summary>
    private static int GuidanceOf(Missile? missile) => missile is { } rocket && (int)rocket.Type == 6 ? rocket.RocketType switch
    {
        RocketType.Unguided => 0,
        RocketType.Guided50 => 8,
        RocketType.Guided75 => 4,
        _ => 1,
    } : 0;

    /// <summary>
    /// Types whose shots the original traces in a straight line from the barrel and holds when the ground is in the way
    /// (0x453BF0 sends them to the trace 0x44DC40): laser, electro, chain gun and cannon (and the unused 5), ion, plasma.
    /// </summary>
    private static bool TracesLineOfFire(int ammoType) => ammoType is 1 or 3 or 4 or 5 or 12 or 13;

    /// <summary>
    /// Range in cells as the original reads it (0x4554C0): RangeOfFire (× 256 position units), three quarters of it for
    /// sonic weapons. The experience bonus and the ammunition's PlusRangeOfFire come on top in SimWorld.RangeOf.
    /// </summary>
    private static Fix RangeOf(Weapon weapon) =>
        weapon.AmmoType == SonicType ? Fix.FromRatio(Math.Max(weapon.RangeOfFire, 1) * 3, 4) : Fix.FromInt(Math.Max(weapon.RangeOfFire, 1));

    private static WeaponStats Weapon(string id, Weapon weapon, ParDatabase rules, MeshAttachment? mount, int slot, Fix mountHeight)
    {
        if (Legacy)
            return LegacyWeapon(id, weapon, rules, mount, slot);
        var missile = rules.Find(weapon.AmmoId)?.As<Missile>();
        var area = missile != null && missile.HitType.ToString().Contains("Area", StringComparison.OrdinalIgnoreCase);
        return new WeaponStats
        {
            Id = id,
            Slot = slot,
            Range = RangeOf(weapon),
            MountHeight = mountHeight,
            LineOfFire = TracesLineOfFire(weapon.AmmoType),
            // Bombs and sonic waves measure their range on the ground (0x45384B).
            FlatRange = weapon.AmmoType is SonicType or BombType,
            AmmoType = weapon.AmmoType, // the unit scripts' GetCannonType (idle artillery, ion targets; Simulation.SimWorld.Behaviour)
            Damage = Math.Max((missile?.Damage ?? 10) + weapon.PlusDamage, 1),
            // The port's own cooldown after a shot (ConsumeShot) and what weapon ratings read: max(ShootDelay, TimeOfShoot, 5). The
            // pace of a shot comes from Combat.WeaponPace below (the beam's TimeOfShoot + 1 ticks, then the rules' delay, then the
            // look every 11 ticks); ED lasers store shootDelay 0 / reload 1 / 16 charges (an energy battery).
            ShootDelay = Math.Max(Math.Max(weapon.ShootDelay, missile?.TimeOfShoot ?? 0), MinShootDelay),
            // What experience shortens: the rules' ShootDelay, never below the beam (SimWorld.ExperiencedDelay).
            BaseShootDelay = Math.Max(weapon.ShootDelay, 0),
            BeamTicks = Math.Max(missile?.TimeOfShoot ?? 0, 0),
            RatedCycle = Math.Max(weapon.ShootDelay, 0) + Math.Max(missile?.TimeOfShoot ?? 0, 0),
            // The original's pace (Simulation.Combat.WeaponPace, docs/formats/PAR.md "Weapon pace"): a look every 11 ticks,
            // a turn after a quarter cell's move, a held beam. SDI is one of the original's beam weapons, but the port's
            // anti-missile loop (SimWorld.UpdateMissileDefence, issue #84) does not use the pace or the held beam yet.
            RecheckTicks = WeaponPace.OriginalRecheckTicks,
            ReAimsOnMove = ReAimsOnMove(weapon),
            HoldsBeam = weapon.AmmoType is LaserType or SdiType or ElectroType,
            // Energy weapons (NeedExternal 0): MaxAmmo charges, one recharged per ReloadDelay ticks. Ammunition weapons:
            // MaxAmmo rounds that supply refills (SimWorld.Support).
            Regenerates = weapon.NeedExternal == 0 && weapon.MaxAmmo > 0 && weapon.ReloadDelay > 0 && EnergyAmmoModel != "magazine",
            ReloadDelay = weapon.NeedExternal == 0 ? Math.Max(weapon.ReloadDelay, 0) : weapon.MaxAmmo > 0 ? AmmoResupplyTicks : 0,
            MagazineSize = Math.Max(weapon.MaxAmmo, 1),
            // Rounds are refilled by supply transporters and supply centres only (SimWorld.Support); a round costs its missile's price.
            NeedsSupply = weapon.NeedExternal != 0 && weapon.MaxAmmo > 0,
            RoundCost = Math.Max(missile?.Cost ?? 0, 0),
            Projectiles = Projectiles(weapon),
            Effect = EffectOf(missile),
            Flight = FlightOf(missile),
            MissileSpeed = Math.Max(missile?.Speed ?? 0, 0),
            BarrelPitch = weapon.BarrelBetaAngle,
            PlusRange = Math.Max(missile?.PlusRangeOfFire ?? 0, 0),
            GuidanceTicks = GuidanceOf(missile),
            AmmoUpgrades = AmmoUpgrades(rules, weapon.AmmoId, weapon.PlusDamage),
            // The port's earlier flight (legacy shots only, also those restored from snapshots before version 9): Speed/64 cells a tick.
            ProjectileSpeed = missile == null || missile.Speed <= 0 ? Fix.Zero : Fix.FromRatio(missile.Speed, 64),
            // HitRange is in cells: the original's area hit reaches HitRange × 256 position units (Earth2150.exe 0x49DACC).
            AreaRadius = area ? Fix.FromInt(Math.Max(missile!.HitRange, 1)) : Fix.Zero,
            // TargetType 1 (EarthTool calls it "Ground") = can also engage aircraft: chain guns, rockets, SDI.
            CanTargetAir = (int)weapon.TargetType == 1,
            // SDI lasers (2) and anti-rocket launchers (9) shoot missiles down (Earth2150.exe 0x44C95B); rockets and
            // artillery shells (IsAntiRocketTarget) can be shot down (SimWorld.SuperWeapons).
            AntiMissile = weapon.AmmoType is SdiType or AntiRocketType,
            Interceptable = missile is { IsAntiRocketTarget: not 0 },
            // DamageFlags: 1 NoArmour (lasers, electro, sonic, plasma), 2 NoShield (bullets, rockets), 4 KillShield.
            Energy = missile != null && ((int)missile.TypeOfDamage & 1) != 0,
            ShieldPiercing = missile == null || ((int)missile.TypeOfDamage & 2) != 0,
            TurnRate = Math.Clamp(weapon.MaxAlphaPerTick * 256, 256, 8192),
            MountYaw = (mount?.Heading ?? 0) * 256,
            YawHalfRange = mount is { } m && m.YawHalfRange < 128 ? m.YawHalfRange * 256 : 32768,
        };
    }

    private static WeaponStats LegacyWeapon(string id, Weapon weapon, ParDatabase rules, MeshAttachment? mount, int slot)
    {
        var missile = rules.Find(weapon.AmmoId)?.As<Missile>();
        var area = missile != null && missile.HitType.ToString().Contains("Area", StringComparison.OrdinalIgnoreCase);
        return new WeaponStats
        {
            Id = id, Slot = slot, Range = Fix.FromInt(Math.Max(weapon.RangeOfFire, 1)),
            Damage = Math.Max((missile?.Damage ?? 10) + weapon.PlusDamage, 1),
            ShootDelay = Math.Max(Math.Max(weapon.ShootDelay, missile?.TimeOfShoot ?? 0), MinShootDelay),
            ReloadDelay = weapon.ReloadDelay <= 1 ? 0 : weapon.ReloadDelay,
            MagazineSize = Math.Max(weapon.MaxAmmo, 1),
            ProjectileSpeed = missile == null || missile.Speed <= 0 ? Fix.Zero : Fix.FromRatio(missile.Speed, 64),
            AreaRadius = area ? Fix.FromRatio(Math.Max(missile!.HitRange, 1), 4) : Fix.Zero,
            CanTargetAir = (int)weapon.TargetType == 1,
            Energy = missile != null && ((int)missile.TypeOfDamage & 1) != 0,
            ShieldPiercing = true,
            TurnRate = Math.Clamp(weapon.MaxAlphaPerTick * 256, 256, 8192),
            MountYaw = (mount?.Heading ?? 0) * 256,
            YawHalfRange = mount is { } m && m.YawHalfRange < 128 ? m.YawHalfRange * 256 : 32768,
        };
    }

    /// <summary>
    /// Movement class from the vehicle's object-type flags (0x20 aircraft, 0x10 naval, 0x08 hover/amphibious) and
    /// movement delays (aircraft fly; ships only have water delays).
    /// </summary>
    private static MovementClass MovementOf(ParMovement? m)
    {
        if (m == null)
            return MovementClass.Ground;
        if ((m.ObjectTypeFlags & 0x20) != 0 || (m.IsAircraft && m.Soil >= 19))
            return MovementClass.Air;
        if ((m.ObjectTypeFlags & 0x10) != 0 || (m.Soil == 0 && m.Road == 0 && (m.Water > 0 || m.DeepWater > 0)))
            return MovementClass.Naval;
        if ((m.ObjectTypeFlags & 0x08) != 0 || (m.Water > 0 && m.Soil > 0))
            return MovementClass.Hover;
        return MovementClass.Ground;
    }

    /// <summary>Cells per second from the movement delays (lowest non-zero of soil/road/air/water; ships only have water).</summary>
    private static Fix Speed(ParMovement? movement)
    {
        if (movement == null)
            return Fix.FromInt(2);
        var delays = new[] { movement.Soil, movement.Road, movement.Air, movement.Water, movement.DeepWater }.Where(d => d > 0).ToArray();
        return delays.Length == 0 ? Fix.Zero : Fix.FromRatio(SimWorld.TicksPerSecond, delays.Min());
    }

    /// <summary>The movement delay <see cref="Speed"/> comes from (ticks per cell), 0 when unknown.</summary>
    private static int MoveDelay(ParMovement? movement)
    {
        if (movement == null)
            return 0;
        var delays = new[] { movement.Soil, movement.Road, movement.Air, movement.Water, movement.DeepWater }.Where(d => d > 0).ToArray();
        return delays.Length == 0 ? 0 : delays.Min();
    }

    // ------------------------------------------------------------------ experience, banners, mines

    /// <summary>
    /// What each experience level gives: the rules' EXPERIENCE_PARAM0-8 (six ints each, see
    /// <see cref="Simulation.Units.ExperienceBonus"/>); the defaults where an install lacks them.
    /// </summary>
    public static IReadOnlyList<ExperienceBonus> ExperienceTable()
    {
        var table = new List<ExperienceBonus>();
        for (var level = 0; level <= Simulation.Units.Experience.MaxLevel; level++)
        {
            var values = GameAssets.Rules?.Find($"EXPERIENCE_PARAM{level}")?.Fields.Where(f => !f.IsString).Select(f => f.Int).ToArray();
            if (values is not { Length: >= 6 })
                return Simulation.Units.Experience.DefaultTable;
            table.Add(new ExperienceBonus(values[0], values[1], values[2], values[3], values[4], values[5]));
        }

        return table;
    }

    /// <summary>
    /// A minelayer chassis (Sapper): its MineId's mine (MineDamage, MineTypeOfDamage, the mine's Cost and mesh),
    /// MaxMinesCount, MinesLookRange and the put animation: the mine is laid two ticks after the down frames
    /// (AnimDownStart..End) and the arm is up again after the up frames (Earth2150.exe 0x5323C3).
    /// </summary>
    private static SapperStats SapperOf(Sapper sapper)
    {
        var entity = GameAssets.Rules.Find(sapper.MineId);
        var mine = entity?.Model as EarthTool.PAR.Models.Mine;
        var flags = mine?.MineTypeOfDamage ?? 2;
        var stats = new MineStats(entity?.Name ?? (sapper.MineId is { Length: > 0 } id ? id : "EDMINE"), Math.Max(mine?.MineDamage ?? 1000, 1),
            ShieldPiercing: (flags & 2) != 0, Energy: (flags & 1) != 0, Cost: Math.Max(entity?.Cost ?? 0, 0), Mesh: entity?.Mesh ?? "");
        return new SapperStats(stats, Math.Max(sapper.MaxMinesCount, 0), Math.Max(sapper.MinesLookRange, 0),
            DownTicks: Math.Max(sapper.AnimDownEnd - sapper.AnimDownStart, 0) + 2, UpTicks: Math.Max(sapper.AnimUpEnd - sapper.AnimUpStart, 0) + 1);
    }
}
