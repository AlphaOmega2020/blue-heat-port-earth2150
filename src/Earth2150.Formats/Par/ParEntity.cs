using EarthTool.PAR.Models;
using EarthTool.PAR.Models.Abstracts;

namespace Earth2150.Formats.Par;

/// <summary>
/// Movement parameters of a vehicle. Values are movement delays (higher = slower; upgraded chassis have lower
/// values, roads are lower than soil); 0 means the terrain cannot be entered. Unit is unknown (probably game ticks per
/// terrain cell). <see cref="ObjectTypeFlags"/>: 1 Mech (UCS walkers), 2 Rotor, 4 Engine (jet), 8 Amphibia/hover,
/// 0x10 Naval, 0x20 Aircraft (EarthTool names, consistent with EFTBP data).
/// </summary>
public sealed record ParMovement(int Soil, int Road, int Sand, int Bank, int Water, int DeepWater, int Air, uint ObjectTypeFlags)
{
    public bool IsAircraft => Air > 0;
}

/// <summary>
/// One entity definition (unit, building, weapon, projectile, effect, map object, sound pack, parameter, ...).
/// Three access levels:
/// <list type="bullet">
/// <item>common game stats as nullable properties (<see cref="HitPoints"/>, <see cref="Cost"/>, ...),</item>
/// <item>the full typed EarthTool.PAR model via <see cref="Model"/> / <see cref="As{T}"/>,</item>
/// <item>the raw field list <see cref="Fields"/> (always available, schema-free).</item>
/// </list>
/// </summary>
public sealed class ParEntity
{
    internal ParEntity(string name, int groupIndex, int indexInGroup, ParGroupType groupType, ParFaction faction,
        IReadOnlyList<int> requiredResearch, IReadOnlyList<ParValue> fields)
    {
        Name = name;
        GroupIndex = groupIndex;
        IndexInGroup = indexInGroup;
        GroupType = groupType;
        Faction = faction;
        RequiredResearch = requiredResearch;
        Fields = fields;
        ClassId = ParClassIds.IsTypedGroup(groupType) && fields.Count > 0 && !fields[0].IsString ? fields[0].AsUInt : 0;
        Kind = ParClassIds.ToKind(groupType, ClassId, name);

        var result = EarthToolBridge.TryCreate(groupType, ClassId, name, requiredResearch, fields);
        Model = result.Model;
        ModelStatus = result.Status;
        ModelMessage = result.Message;
    }

    /// <summary>Unique identifier, e.g. EDUST1, UCSBHQ, MIS_SR1. Referenced by other entities and by level files.</summary>
    public string Name { get; }

    /// <summary>
    /// Numeric type id <c>(GroupIndex &lt;&lt; 16) | IndexInGroup</c>, matching Parameters\updNum.txt
    /// (e.g. EDUST2 = 0x50001).
    /// </summary>
    public uint TypeId => ((uint)GroupIndex << 16) | (uint)IndexInGroup;

    public int GroupIndex { get; }
    public int IndexInGroup { get; }
    public ParGroupType GroupType { get; }
    public ParFaction Faction { get; }

    /// <summary>Raw class id (first field of typed entities, see <see cref="ParClassIds"/>); 0 for typeless groups.</summary>
    public uint ClassId { get; }

    public ParEntityKind Kind { get; }
    public ParCategory Category => ParClassIds.ToCategory(Kind);

    /// <summary>Research ids (<see cref="ParResearch.Id"/>) that must all be completed before this entity is available.</summary>
    public IReadOnlyList<int> RequiredResearch { get; }

    /// <summary>Raw fields in file order. For typed groups <c>Fields[0]</c> is the class id.</summary>
    public IReadOnlyList<ParValue> Fields { get; }

    /// <summary>Typed EarthTool.PAR model (property names from The Moon Project), or null if the layout is unknown.</summary>
    public Entity? Model { get; }

    public ParModelStatus ModelStatus { get; }

    /// <summary>Why the model is unavailable, or what was adapted.</summary>
    public string? ModelMessage { get; }

    public T? As<T>() where T : Entity => Model as T;

    // ---- Common stats (null when not applicable to this kind) ----

    /// <summary>Main mesh name without path/extension (look up as <c>meshes\{Mesh}.msh</c>).</summary>
    public string? Mesh => NullIfEmpty(Model switch
    {
        InteractableEntity i => i.Mesh,
        ShieldGenerator s => s.ShieldMeshName,
        _ => null,
    });

    /// <summary>Every mesh name this entity references (main mesh, smoke meshes, shield mesh).</summary>
    public IEnumerable<string> MeshNames
    {
        get
        {
            var names = Model switch
            {
                Smoke s => new[] { s.Mesh, s.Mesh1, s.Mesh2, s.Mesh3 },
                InteractableEntity i => new[] { i.Mesh },
                ShieldGenerator g => new[] { g.ShieldMeshName },
                _ => [],
            };
            return names.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Price in credits.</summary>
    public int? Cost => (Model as InteractableEntity)?.Cost;

    /// <summary>Build/production time (unit unknown; e.g. 600 for light tanks, 500 for buildings).</summary>
    public int? BuildTime => (Model as InteractableEntity)?.TimeOfBuild;

    /// <summary>Index into the MSHB_P_* / MSHB_C_* parameter lists (camera for the 3D build-panel icon).</summary>
    public int? ViewParamsIndex => (Model as InteractableEntity)?.ViewParamsIndex;

    public int? HitPoints => (Model as DestructibleEntity)?.HP;
    public int? HpRegeneration => (Model as DestructibleEntity)?.HpRegeneration;

    /// <summary>Armour; EFTBP only uses 0/25/50/75, most likely % reduction of physical damage (missile damage type 2).</summary>
    public int? Armor => (Model as DestructibleEntity)?.Armor;

    /// <summary>
    /// Sight range. EFTBP uses only 2 (ED ground units, all buildings) and 4 (UCS/LC units, aircraft), so the unit is
    /// not cells; weapon ranges (<see cref="RangeOfFire"/>, 4..10) are separate.
    /// </summary>
    public int? SightRange => Model switch
    {
        EquipableEntity e => e.SightRange,
        Weapon w => w.RangeOfSight,
        Equipment q => q.RangeOfSight,
        _ => null,
    };

    /// <summary>The four hard-point connector masks of a unit/building; 0 = no slot. Empty for other kinds.</summary>
    public IReadOnlyList<uint> Slots => Model is EquipableEntity e
        ? [(uint)e.Slot1Type, (uint)e.Slot2Type, (uint)e.Slot3Type, (uint)e.Slot4Type]
        : [];

    /// <summary>Connector mask of a weapon/equipment (fits a slot when the masks share a bit).</summary>
    public uint? PlugType => Model switch
    {
        Weapon w => (uint)w.PlugType,
        Equipment q => (uint)q.PlugType,
        _ => null,
    };

    /// <summary>Mask of the sub-slot on top of a weapon/equipment (e.g. EDWHC2 carries EDBANNER or EDWSR2), 0 if none.</summary>
    public uint? SubSlotType => Model switch
    {
        Weapon w => (uint)w.SlotType,
        Equipment q => (uint)q.SlotType,
        _ => null,
    };

    /// <summary>Weapons pre-installed in a building's slots (towers), empty strings removed.</summary>
    public IReadOnlyList<string> InitialWeapons => Model is Building b
        ? new[] { b.InitCannonId1, b.InitCannonId2, b.InitCannonId3, b.InitCannonId4 }.Where(s => !string.IsNullOrEmpty(s)).ToArray()
        : [];

    public ParMovement? Movement => Model switch
    {
        Vehicle v => new ParMovement(v.SoilSpeed, v.RoadSpeed, v.SandSpeed, v.BankSpeed, v.WaterSpeed, v.DeepWaterSpeed, v.AirSpeed, (uint)v.ObjectType),
        VerticalTransporter t => new ParMovement(0, 0, 0, 0, 0, 0, t.VehicleSpeed, 0),
        _ => null,
    };

    /// <summary>Shield generator entity name (e.g. SMALLGENED) a unit/building can carry, null if none.</summary>
    public string? ShieldGeneratorId => NullIfEmpty((Model as EquipableEntity)?.ShieldGeneratorId);

    /// <summary>Wreck/destroyed-state entity (e.g. NEXEDUST), null if none.</summary>
    public string? Destructed => NullIfEmpty((Model as InteractableEntity)?.DestructedId);

    /// <summary>Explosion entity spawned on death (e.g. EXP_UNIT_S), null if none.</summary>
    public string? KillExplosion => NullIfEmpty((Model as InteractableEntity)?.KillExplosionId);

    /// <summary>For weapons: projectile entity name (e.g. MIS_SR1).</summary>
    public string? Ammo => NullIfEmpty((Model as Weapon)?.AmmoId);

    /// <summary>For weapons: firing range; for missiles: <c>PlusRangeOfFire</c> is added on top (see <see cref="As{T}"/>).</summary>
    public int? RangeOfFire => (Model as Weapon)?.RangeOfFire;

    /// <summary>For missiles and mines: damage per hit.</summary>
    public int? Damage => Model switch
    {
        Missile m => m.Damage,
        Mine m => m.MineDamage,
        _ => null,
    };

    /// <summary>All non-empty string field values (most are references to other entities by name).</summary>
    public IEnumerable<string> StringValues => Fields.Where(f => f.IsString && f.String.Length > 0).Select(f => f.String);

    public override string ToString() => $"{Name} ({Faction} {Kind}, 0x{TypeId:X})";

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}
