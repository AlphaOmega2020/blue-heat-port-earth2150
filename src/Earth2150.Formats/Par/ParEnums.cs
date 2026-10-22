namespace Earth2150.Formats.Par;

/// <summary>Owner side of a PAR group or research entry (int stored in the file).</summary>
public enum ParFaction
{
    Neutral = 0,
    UCS = 1,
    ED = 2,
    LC = 3,
}

/// <summary>Group type stored in the group header. Decides whether entities carry a class id.</summary>
public enum ParGroupType
{
    Unknown = 0,
    Vehicle = 1,
    Cannon = 2,
    Missile = 3,
    Building = 4,
    Special = 5,
    Equipment = 6,

    // The following groups are "typeless": their entities have no class id field.
    ShieldGenerator = 7,
    SoundPack = 8,
    SpecialUpdatesLink = 9,
    Parameter = 10,
}

/// <summary>
/// Concrete kind of a PAR entity. For typed groups this is the class id (see <see cref="ParClassIds"/>),
/// for typeless groups it follows from the group type (and name prefix for sound packs).
/// </summary>
public enum ParEntityKind
{
    Unknown,

    // Units (group Vehicle, plus vertical transporters from group Special)
    Vehicle,
    Builder,
    Harvester,
    Sapper,
    SupplyTransporter,
    BuildingTransporter,
    ResourceTransporter,
    UnitTransporter,

    Building,

    // Turret weapons (group Cannon) and attachable equipment (group Equipment)
    Weapon,
    Equipment,
    Repairer,
    ContainerTransporter,
    OmnidirectionalEquipment,
    UpgradeCopula,
    TransporterHook,
    ShieldGenerator,

    // Projectiles
    Missile,
    Mine,

    // Visual effects
    Explosion,
    ExplosionEx,
    MultiExplosion,
    Smoke,
    FlyingWaste,
    WallLaser,
    BuilderLine,

    // Map objects
    Passive,
    BuildPassive,
    TransientPassive,
    Artifact,

    // Markers / logical objects
    Platoon,
    StartingPosition,

    // Audio
    SoundPack,
    TalkPack,
    PlayerTalkPack,

    // Configuration
    SpecialUpdateLink,
    Parameter,
}

/// <summary>Coarse grouping of <see cref="ParEntityKind"/> for game logic.</summary>
public enum ParCategory
{
    Unknown,
    Unit,
    Building,
    Weapon,
    Equipment,
    Projectile,
    Effect,
    MapObject,
    Marker,
    Audio,
    Config,
}

/// <summary>Research category (int in the research table). Names from EarthTool; EFTBP data agrees for 0 and 1.</summary>
public enum ParResearchType
{
    Chassis = 0,
    Weapon = 1,
    Ammo = 2,
    Special = 3,
}

/// <summary>Raw class ids (first field of every typed entity). Same values as EarthTool's <c>EntityClassType</c>.</summary>
public static class ParClassIds
{
    public const uint Building = 0x00010101;
    public const uint Platoon = 0x00020101;
    public const uint StartingPositionMark = 0x00080101;
    public const uint BuildingTransporter = 0x01040101;
    public const uint ResourceTransporter = 0x02040101;
    public const uint UnitTransporter = 0x04040101;
    public const uint Vehicle = 0x00C00101;
    public const uint SupplyTransporter = 0x01C00101;
    public const uint Builder = 0x02C00101;
    public const uint Harvester = 0x04C00101;
    public const uint Sapper = 0x08C00101;
    public const uint Passive = 0x00000201;
    public const uint Mine = 0x00000801;
    public const uint BuildPassive = 0x00010201;
    public const uint Missile = 0x00010401;
    public const uint TransientPassive = 0x00020201;
    public const uint Artifact = 0x01020201;
    public const uint Explosion = 0x00020401;
    public const uint ExplosionEx = 0x01020401;
    public const uint FlyingWaste = 0x00040401;
    public const uint Smoke = 0x00080401;
    public const uint WallLaser = 0x01100401;
    public const uint BuilderLine = 0x02100401;
    public const uint Equipment = 0x00000002;
    public const uint Cannon = 0x00000102;
    public const uint Repairer = 0x00000202;
    public const uint ContainerTransporter = 0x00000402;
    public const uint OmnidirectionalEquipment = 0x00000802;
    public const uint UpgradeCopula = 0x00001002;
    public const uint TransporterHook = 0x00002002;
    public const uint MultiExplosion = 0x00010004;

    public static bool IsTypedGroup(ParGroupType group) => group is >= ParGroupType.Vehicle and <= ParGroupType.Equipment;

    public static ParEntityKind ToKind(ParGroupType group, uint classId, string name) => group switch
    {
        ParGroupType.ShieldGenerator => ParEntityKind.ShieldGenerator,
        ParGroupType.SoundPack when name.StartsWith("PLAYERTALK_", StringComparison.Ordinal) => ParEntityKind.PlayerTalkPack,
        ParGroupType.SoundPack when name.StartsWith("TALK_", StringComparison.Ordinal) => ParEntityKind.TalkPack,
        ParGroupType.SoundPack => ParEntityKind.SoundPack,
        ParGroupType.SpecialUpdatesLink => ParEntityKind.SpecialUpdateLink,
        ParGroupType.Parameter => ParEntityKind.Parameter,
        _ => classId switch
        {
            Building => ParEntityKind.Building,
            Platoon => ParEntityKind.Platoon,
            StartingPositionMark => ParEntityKind.StartingPosition,
            BuildingTransporter => ParEntityKind.BuildingTransporter,
            ResourceTransporter => ParEntityKind.ResourceTransporter,
            UnitTransporter => ParEntityKind.UnitTransporter,
            Vehicle => ParEntityKind.Vehicle,
            SupplyTransporter => ParEntityKind.SupplyTransporter,
            Builder => ParEntityKind.Builder,
            Harvester => ParEntityKind.Harvester,
            Sapper => ParEntityKind.Sapper,
            Passive => ParEntityKind.Passive,
            Mine => ParEntityKind.Mine,
            BuildPassive => ParEntityKind.BuildPassive,
            Missile => ParEntityKind.Missile,
            TransientPassive => ParEntityKind.TransientPassive,
            Artifact => ParEntityKind.Artifact,
            Explosion => ParEntityKind.Explosion,
            ExplosionEx => ParEntityKind.ExplosionEx,
            FlyingWaste => ParEntityKind.FlyingWaste,
            Smoke => ParEntityKind.Smoke,
            WallLaser => ParEntityKind.WallLaser,
            BuilderLine => ParEntityKind.BuilderLine,
            Equipment => ParEntityKind.Equipment,
            Cannon => ParEntityKind.Weapon,
            Repairer => ParEntityKind.Repairer,
            ContainerTransporter => ParEntityKind.ContainerTransporter,
            OmnidirectionalEquipment => ParEntityKind.OmnidirectionalEquipment,
            UpgradeCopula => ParEntityKind.UpgradeCopula,
            TransporterHook => ParEntityKind.TransporterHook,
            MultiExplosion => ParEntityKind.MultiExplosion,
            _ => ParEntityKind.Unknown,
        },
    };

    public static ParCategory ToCategory(ParEntityKind kind) => kind switch
    {
        ParEntityKind.Vehicle or ParEntityKind.Builder or ParEntityKind.Harvester or ParEntityKind.Sapper
            or ParEntityKind.SupplyTransporter or ParEntityKind.BuildingTransporter or ParEntityKind.ResourceTransporter
            or ParEntityKind.UnitTransporter => ParCategory.Unit,
        ParEntityKind.Building => ParCategory.Building,
        ParEntityKind.Weapon => ParCategory.Weapon,
        ParEntityKind.Equipment or ParEntityKind.Repairer or ParEntityKind.ContainerTransporter
            or ParEntityKind.OmnidirectionalEquipment or ParEntityKind.UpgradeCopula or ParEntityKind.TransporterHook
            or ParEntityKind.ShieldGenerator => ParCategory.Equipment,
        ParEntityKind.Missile or ParEntityKind.Mine => ParCategory.Projectile,
        ParEntityKind.Explosion or ParEntityKind.ExplosionEx or ParEntityKind.MultiExplosion or ParEntityKind.Smoke
            or ParEntityKind.FlyingWaste or ParEntityKind.WallLaser or ParEntityKind.BuilderLine => ParCategory.Effect,
        ParEntityKind.Passive or ParEntityKind.BuildPassive or ParEntityKind.TransientPassive
            or ParEntityKind.Artifact => ParCategory.MapObject,
        ParEntityKind.Platoon or ParEntityKind.StartingPosition => ParCategory.Marker,
        ParEntityKind.SoundPack or ParEntityKind.TalkPack or ParEntityKind.PlayerTalkPack => ParCategory.Audio,
        ParEntityKind.SpecialUpdateLink or ParEntityKind.Parameter => ParCategory.Config,
        _ => ParCategory.Unknown,
    };
}

/// <summary>
/// Connector (slot/plug) bit masks. A weapon or equipment fits a slot when <c>(plug &amp; slot) != 0</c>.
/// Bit names in EarthTool's <c>ConnectorType</c> come from The Moon Project and do not describe EFTBP well
/// (e.g. 0x800 is the common small-turret connector of ED/UCS tanks), so game logic should only use the bit test.
/// </summary>
public static class ParConnector
{
    public static bool Fits(uint plugType, uint slotType) => (plugType & slotType) != 0;
}
