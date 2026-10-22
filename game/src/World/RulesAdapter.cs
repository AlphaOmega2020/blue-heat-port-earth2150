using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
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
public static class RulesAdapter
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
        for (var slot = 0; slot < mounts.Length && slot < 4; slot++)
        {
            foreach (var name in mounts[slot].Split('@'))
            {
                var part = rules.Find(name);
                if (part?.Model is ContainerTransporter)
                    harvest = new HarvestStats { Mode = HarvestMode.Carry, Capacity = CarrierCapacity, TicksPerContainer = CarrierLoadTicks };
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
                weapons.Add(Weapon(name, weapon, rules, mount, slot));
            }
        }

        if (chassis?.Model is Harvester harvester)
            harvest = new HarvestStats { Mode = HarvestMode.Dig, Capacity = Math.Max(harvester.ContainerCount, 1), TicksPerContainer = Math.Max(harvester.TicksPerContainer, 1) };

        var building = chassis?.Model as Building;
        var works = WorksOf(chassis);
        // Price and build time: chassis plus every mounted part.
        var partNames = mounts.SelectMany(m => m.Split('@'));
        var cost = (chassis?.Cost ?? 0) + partNames.Sum(n => rules.Find(n)?.Cost ?? 0);
        var buildTicks = (chassis?.BuildTime ?? 200) + partNames.Sum(n => rules.Find(n)?.BuildTime ?? 0);
        var stats = new UnitStats
        {
            MaxHp = Math.Max(chassis?.HitPoints ?? 100, 1),
            Cost = Math.Max(cost, 0),
            BuildTicks = Math.Max(buildTicks, 1),
            CanBuild = chassis?.Model is Builder,
            // Rules angles are 256 per turn; the sim uses binary angles (65536 per turn).
            BuildFacing = chassis?.Model is Builder facing ? (facing.BuildObjectAnimationAngle * 256) & 0xFFFF : 0,
            RequiredResearch = (chassis?.RequiredResearch ?? []).Concat(partNames.SelectMany(n => rules.Find(n)?.RequiredResearch ?? []))
                .Distinct().OrderBy(id => id).ToArray(),
            // The campaign's unit transporters (EDUTA1, UCSUTA1, LCUTA1) hover; their movement delays give only air.
            Movement = chassis?.Model is UnitTransporter ? MovementClass.Air : MovementOf(chassis?.Movement),
            Armor = Math.Clamp(chassis?.Armor ?? 0, 0, 90),
            Speed = building != null || works != WorksKind.None ? Fix.Zero : Speed(chassis?.Movement),
            TurnRate = 32768,
            SightRadius = SightRadius(chassis, partNames, MovementOf(chassis?.Movement)),
            Weapons = weapons,
            Harvest = harvest,
            // Wall segments and bridge pieces are passive objects in the rules but immobile sites in the simulation.
            Structure = building != null ? Structure(building, chassis!, info) : works != WorksKind.None ? new StructureStats() : null,
            Builder = chassis?.Model is Builder builder ? BuilderOf(builder) : null,
            Works = works,
            CalorificCapacity = Legacy ? 0 : Math.Max((chassis?.Model as EarthTool.PAR.Models.Abstracts.DestructibleEntity)?.CalorificCapacity ?? 0, 0),
            DisableResist = Math.Max((chassis?.Model as EarthTool.PAR.Models.Abstracts.DestructibleEntity)?.DisableResist ?? 0, 0),
            // StoreableFlags bit 1 (every LC entity): electronics recover even from the cap (Earth2150.exe 0x40C179).
            ElectronicsRecover = ((int)((chassis?.Model as EarthTool.PAR.Models.Abstracts.DestructibleEntity)?.StoreableFlags ?? 0) & 1) != 0,
            HpRegeneration = Legacy ? 0 : Math.Max(chassis?.HpRegeneration ?? 0, 0),
            ShieldOptions = building == null && !Legacy ? ShieldOptions(chassis) : [],
            Repair = repair,
            Regenerator = regenerator,
            Supply = chassis?.Model is SupplyTransporter transporter && !Legacy ? SupplyOf(transporter) : null,
            TransportCapacity = chassis?.Model is UnitTransporter carrier ? Math.Max(carrier.UnitsCount, 1) : 0,
        };
        Cache[blueprint] = stats;
        return stats;
    }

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
    private static int SightRadius(ParEntity? chassis, IEnumerable<string> parts, MovementClass movement)
    {
        var rules = GameAssets.Rules;
        var level = Math.Max(chassis?.SightRange ?? 0, parts.Select(n => rules.Find(n)?.SightRange ?? 0).DefaultIfEmpty(0).Max());
        var cells = Math.Max(level, MinSightLevel) * Simulation.Vision.VisionGrid.CellsPerSightLevel;
        return movement == MovementClass.Air ? cells + AirSightBonus : cells;
    }

    /// <summary>Container transporter capacity and per-container loading time (not in the parameters; assumed).</summary>
    private const int CarrierCapacity = 2;
    private const int CarrierLoadTicks = 20;

    /// <summary>
    /// Blueprint of a building as placed by a level: explicit add-ons (banners, turrets) if given, otherwise its
    /// built-in tower weapons (InitCannonId1-4) on cannon slots 1-4.
    /// </summary>
    public static string BuildingBlueprint(string type, IReadOnlyList<string> addons)
    {
        if (addons.Count > 0)
            return $"{type} # {string.Join(' ', addons)}";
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
    private static StructureStats Structure(Building b, ParEntity entity, MeshInfo? mesh)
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
            // The two-world campaign (SimWorld.Transport): landing zones fly units between the worlds, space ports launch credits.
            "TransportCenter" => StructureRole.LandingZone,
            "SpaceStation" => StructureRole.SpacePort,
            _ when PowerOf(b) > 0 => StructureRole.PowerPlant,
            _ => StructureRole.None,
        };
        return new StructureStats
        {
            Role = role,
            Shipyard = b.BuildingType.ToString() == "WaterBase",
            TicksPerContainer = Math.Max(b.TickPerContainer, 0),
            SmeltTicks = Math.Max(b.ContainerSmeltingTicks, 1),
            PowerProduced = PowerOf(b),
            PowerNeeded = Math.Max(b.NeedPower, 0),
            TunnelId = role == StructureRole.TunnelEntrance ? b.BuildingTunnelNumber : -1,
            LowerEntrance = role == StructureRole.TunnelEntrance &&
                            GameAssets.Rules.FindByTypeId(entity.TypeId + 1) is { Model: Building { BuildingType: var next } } lower &&
                            next.ToString() == "TunnelEntrance"
                ? lower.Name
                : null,
            Exit = role == StructureRole.Factory ? ExitOf(mesh) : null,
            ShipmentSize = Math.Max(b.ResourcesPerTransport, 0),
            // Output through a transport sluice: transport bases (EDBTC, UCSBTB) and LC's mining refinery (LCBSR).
            ShipsResources = b.BuildingType.ToString() is "ResourceTransportBase" or "MinningRefinery" &&
                             b.ResourceInputOutput.ToString().Contains("OutputTransportSluice", StringComparison.Ordinal),
            Transporter = role == StructureRole.LandingZone && !string.IsNullOrWhiteSpace(b.TransporterId) ? b.TransporterId.Trim() : null,
        };
    }

    /// <summary>
    /// The MV slot as a cell offset in model space (x ahead, y to the right; Godot X/Z, see GameSpace), or null without one.
    /// </summary>
    private static (int X, int Y)? ExitOf(MeshInfo? mesh) =>
        mesh?.Attachments.ElementAtOrDefault(MeshInfo.Move) is { } move ? ((int)MathF.Round(move.Position.X), (int)MathF.Round(move.Position.Z)) : null;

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
    /// Their PlusRangeOfFire is not applied yet.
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
                Homing = missile.RocketType.ToString().StartsWith("Guided", StringComparison.OrdinalIgnoreCase),
                RoundCost = Math.Max(missile.Cost, 0),
            });
        }

        return upgrades;
    }

    /// <summary>
    /// Repair equipment (EDREPAIR1/2, UCSREPAIR1/2): RepairHPPerTick hit points and RepairElectronicsPerTick ticks of
    /// disabling every TicksPerRepair ticks (5/5/4, UPG1 10/10/4), RepairerCapabilities 0x1 units, 0x2 buildings.
    /// </summary>
    private static RepairStats RepairOf(string id, Repairer repairer) => new()
    {
        Id = id,
        HpPerStep = Math.Max(repairer.RepairHPPerTick, 1),
        ElectronicsPerStep = Math.Max(repairer.RepairElectronicsPerTick, 0),
        TicksPerStep = Math.Max(repairer.TicksPerRepair, 1),
        RepairsUnits = ((int)repairer.RepairerCapabilities & 0x1) != 0,
        RepairsBuildings = ((int)repairer.RepairerCapabilities & 0x2) != 0,
    };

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
    /// Power output. LC solar power plants (LCBPP) have PowerLevel 0 and grow slave solar batteries (LCBSB, not
    /// buildable on their own) up to MaxSubBuildingCount; count that full battery field as the plant's output.
    /// </summary>
    private static int PowerOf(Building b)
    {
        if (b.PowerLevel > 0)
            return b.PowerLevel;
        if (string.IsNullOrEmpty(b.SlaveBuildingId) || b.MaxSubBuildingCount <= 0)
            return 0;
        var slave = GameAssets.Rules.Find(b.SlaveBuildingId)?.Model as Building;
        return Math.Max(slave?.PowerLevel ?? 0, 0) * b.MaxSubBuildingCount;
    }

    /// <summary>A weapon part's stats as the simulation uses them (unmounted), or null when the part is no weapon.</summary>
    public static WeaponStats? WeaponOf(string name) =>
        GameAssets.Rules.Find(name)?.As<Weapon>() is { } weapon ? Weapon(name, weapon, GameAssets.Rules, null, 0) : null;

    private static WeaponStats Weapon(string id, Weapon weapon, ParDatabase rules, MeshAttachment? mount, int slot)
    {
        if (Legacy)
            return LegacyWeapon(id, weapon, rules, mount, slot);
        var missile = rules.Find(weapon.AmmoId)?.As<Missile>();
        var area = missile != null && missile.HitType.ToString().Contains("Area", StringComparison.OrdinalIgnoreCase);
        return new WeaponStats
        {
            Id = id,
            Slot = slot,
            Range = Fix.FromInt(Math.Max(weapon.RangeOfFire, 1)),
            Damage = Math.Max((missile?.Damage ?? 10) + weapon.PlusDamage, 1),
            // ED lasers store shootDelay 0 / reload 1 / 16 charges (an energy battery); their real cadence is the beam
            // duration (missile TimeOfShoot). Never fire faster than the beam lasts, nor faster than every 5 ticks.
            ShootDelay = Math.Max(Math.Max(weapon.ShootDelay, missile?.TimeOfShoot ?? 0), MinShootDelay),
            RatedCycle = Math.Max(weapon.ShootDelay, 0) + Math.Max(missile?.TimeOfShoot ?? 0, 0),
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
            Homing = missile != null && missile.Type.ToString() == "Electric",
            AmmoUpgrades = AmmoUpgrades(rules, weapon.AmmoId, weapon.PlusDamage),
            ProjectileSpeed = missile == null || missile.Speed <= 0 ? Fix.Zero : Fix.FromRatio(missile.Speed, 64),
            // HitRange is in cells: the original's area hit reaches HitRange × 256 position units (Earth2150.exe 0x49DACC).
            AreaRadius = area ? Fix.FromInt(Math.Max(missile!.HitRange, 1)) : Fix.Zero,
            // TargetType 1 (EarthTool calls it "Ground") = can also engage aircraft: chain guns, rockets, SDI.
            CanTargetAir = (int)weapon.TargetType == 1,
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
}
