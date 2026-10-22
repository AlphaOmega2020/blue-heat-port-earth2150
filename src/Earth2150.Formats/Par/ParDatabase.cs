using System.Text;
using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Par;

/// <summary>A group of entities sharing faction and group type (index = high 16 bits of <see cref="ParEntity.TypeId"/>).</summary>
public sealed record ParGroup(int Index, ParFaction Faction, ParGroupType Type, IReadOnlyList<ParEntity> Entities);

/// <summary>A mesh name referenced by an entity or research entry.</summary>
public sealed record ParMeshReference(string Mesh, string Owner, bool IsResearch);

/// <summary>
/// Game rules from <c>Parameters\EARTH2150.par</c>: all entity definitions (units, buildings, weapons, projectiles,
/// effects, map objects, sound packs, parameters) and the research tree.
/// <para>
/// File layout (little endian): optional WD info header (FF A1 D0, flags, resource type 0x99, GUID);
/// "PAR\0" + int32 0x99; int64 group count; groups; int64 research count; research entries.
/// Group: int32 faction, int32 group type, int32 entity count, entities.
/// Entity: string name, int32 n + n research ids, int32 m + m bools (field is string), m fields (string or int32).
/// Strings are int32 length + bytes (ASCII in EFTBP; decoded as Latin-1).
/// Research: int32 id, faction, campaignCost, skirmishCost, campaignTime, skirmishTime, string name, string video,
/// int32 type, string mesh, int32 meshParamsIndex, int32 n + n required research ids.
/// </para>
/// </summary>
public sealed class ParDatabase
{
    public const string DefaultPath = @"Parameters\EARTH2150.par";

    private static readonly byte[] Magic = "PAR\0"u8.ToArray();
    private static readonly byte[] InfoSignature = [0xFF, 0xA1, 0xD0];

    private readonly Dictionary<string, ParEntity> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, ParEntity> _byTypeId = [];
    private readonly Dictionary<int, ParResearch> _researchById = [];
    private readonly Dictionary<string, ParResearch> _researchByName = new(StringComparer.OrdinalIgnoreCase);

    private ParDatabase(IReadOnlyList<ParGroup> groups, IReadOnlyList<ParResearch> research, int version)
    {
        Groups = groups;
        Research = research;
        Version = version;
        Entities = groups.SelectMany(g => g.Entities).ToArray();
        foreach (var e in Entities)
        {
            _byName.TryAdd(e.Name, e);
            _byTypeId[e.TypeId] = e;
        }

        foreach (var r in research)
        {
            _researchById.TryAdd(r.Id, r);
            _researchByName.TryAdd(r.Name, r);
        }
    }

    /// <summary>Int32 after the "PAR\0" magic (0x99 in EFTBP, same as the WD resource type).</summary>
    public int Version { get; }

    public IReadOnlyList<ParGroup> Groups { get; }
    public IReadOnlyList<ParEntity> Entities { get; }
    public IReadOnlyList<ParResearch> Research { get; }

    /// <summary>Loads the (patched) parameter file from the mounted game archives.</summary>
    public static ParDatabase Load(GameFileSystem fs, string path = DefaultPath) => Parse(fs.Read(path));

    /// <summary>Parses a PAR file, either the raw WD payload or the on-disk form with the FF A1 D0 info header.</summary>
    public static ParDatabase Parse(byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data, writable: false), Encoding.Latin1);
        SkipInfoHeader(r, data);

        if (!r.ReadBytes(4).AsSpan().SequenceEqual(Magic))
            throw new InvalidDataException("Not a PAR file (missing 'PAR\\0' signature).");
        var version = r.ReadInt32();

        var groupCount = CheckedCount(r.ReadInt64(), r, "group");
        var groups = new List<ParGroup>(groupCount);
        for (var g = 0; g < groupCount; g++)
        {
            var faction = (ParFaction)r.ReadInt32();
            var type = (ParGroupType)r.ReadInt32();
            var count = CheckedCount(r.ReadInt32(), r, "entity");
            var entities = new List<ParEntity>(count);
            for (var i = 0; i < count; i++)
            {
                var name = ReadString(r);
                var required = ReadInts(r);
                var isString = new bool[CheckedCount(r.ReadInt32(), r, "field")];
                for (var f = 0; f < isString.Length; f++)
                    isString[f] = r.ReadBoolean();
                var fields = new ParValue[isString.Length];
                for (var f = 0; f < fields.Length; f++)
                    fields[f] = isString[f] ? ParValue.FromString(ReadString(r)) : ParValue.FromInt(r.ReadInt32());
                entities.Add(new ParEntity(name, g, i, type, faction, required, fields));
            }

            groups.Add(new ParGroup(g, faction, type, entities));
        }

        var researchCount = CheckedCount(r.ReadInt64(), r, "research");
        var research = new List<ParResearch>(researchCount);
        for (var i = 0; i < researchCount; i++)
        {
            var id = r.ReadInt32();
            var faction = (ParFaction)r.ReadInt32();
            var campaignCost = r.ReadInt32();
            var skirmishCost = r.ReadInt32();
            var campaignTime = r.ReadInt32();
            var skirmishTime = r.ReadInt32();
            var name = ReadString(r);
            var video = ReadString(r);
            var type = (ParResearchType)r.ReadInt32();
            var mesh = ReadString(r);
            var meshParams = r.ReadInt32();
            research.Add(new ParResearch(id, faction, campaignCost, skirmishCost, campaignTime, skirmishTime, name, video,
                type, mesh, meshParams, ReadInts(r)));
        }

        if (r.BaseStream.Position != r.BaseStream.Length)
            throw new InvalidDataException($"PAR: {r.BaseStream.Length - r.BaseStream.Position} trailing bytes after research table.");

        return new ParDatabase(groups, research, version);
    }

    // ---- Lookups ----

    public ParEntity? Find(string name) => _byName.GetValueOrDefault(name);

    public ParEntity Get(string name) => Find(name) ?? throw new KeyNotFoundException($"PAR entity '{name}' not found.");

    /// <summary>Looks up an entity by numeric type id (see <see cref="ParEntity.TypeId"/>).</summary>
    public ParEntity? FindByTypeId(uint typeId) => _byTypeId.GetValueOrDefault(typeId);

    public ParResearch? FindResearch(int id) => _researchById.GetValueOrDefault(id);
    public ParResearch? FindResearch(string name) => _researchByName.GetValueOrDefault(name);

    public IEnumerable<ParEntity> OfCategory(ParCategory category, ParFaction? faction = null) =>
        Entities.Where(e => e.Category == category && (faction is null || e.Faction == faction));

    public IEnumerable<ParEntity> OfKind(ParEntityKind kind) => Entities.Where(e => e.Kind == kind);

    /// <summary>Research entries an entity (or research) requires; unknown ids are skipped.</summary>
    public IEnumerable<ParResearch> GetRequiredResearch(IEnumerable<int> researchIds) =>
        researchIds.Select(FindResearch).OfType<ParResearch>();

    public IEnumerable<ParResearch> GetRequiredResearch(ParEntity entity) => GetRequiredResearch(entity.RequiredResearch);

    /// <summary>Entities named by any string field of <paramref name="entity"/> (weapons, ammo, explosions, wrecks, ...).</summary>
    public IEnumerable<ParEntity> GetReferencedEntities(ParEntity entity) =>
        entity.StringValues.Select(Find).OfType<ParEntity>().Distinct();

    /// <summary>
    /// Weapons/equipment whose plug fits at least one slot mask of <paramref name="host"/>. Connector bits are shared
    /// between factions, so by default only parts of the host's faction (or neutral parts) are returned.
    /// </summary>
    public IEnumerable<ParEntity> GetCompatibleEquipment(ParEntity host, bool sameFactionOnly = true)
    {
        var slots = host.Slots;
        return Entities.Where(e => e.PlugType is { } plug && plug != 0 && slots.Any(s => ParConnector.Fits(plug, s))
                                   && (!sameFactionOnly || e.Faction == host.Faction || e.Faction == ParFaction.Neutral));
    }

    /// <summary>
    /// All mesh names referenced by entity definitions and research entries, plus the build-interface meshes listed in
    /// the PLAYER_INTERFACE_SPECIAL_MESHES and SPECIAL_MESH_NEW_OBJECT parameters.
    /// </summary>
    public IEnumerable<ParMeshReference> GetMeshReferences()
    {
        foreach (var e in Entities)
        {
            foreach (var mesh in e.MeshNames)
                yield return new ParMeshReference(mesh, e.Name, false);

            if (e.Kind == ParEntityKind.Parameter && e.Name is "PLAYER_INTERFACE_SPECIAL_MESHES" or "SPECIAL_MESH_NEW_OBJECT")
            {
                foreach (var s in e.StringValues.Distinct(StringComparer.OrdinalIgnoreCase))
                    yield return new ParMeshReference(s, e.Name, false);
            }
        }

        foreach (var r in Research.Where(r => r.Mesh.Length > 0))
            yield return new ParMeshReference(r.Mesh, r.Name, true);
    }

    /// <summary>Re-encodes one entity in on-disk form (name, research ids, field flags, values); useful for diffing.</summary>
    public static byte[] EncodeEntity(ParEntity entity) =>
        EarthToolBridge.Encode(entity.Name, entity.RequiredResearch, entity.Fields);

    // ---- Reading helpers ----

    private static void SkipInfoHeader(BinaryReader r, byte[] data)
    {
        if (data.Length < 4 || !data.AsSpan(0, 3).SequenceEqual(InfoSignature))
            return;
        r.BaseStream.Position = 3;
        var flags = (WdFileFlags)r.ReadByte();
        if (flags.HasFlag(WdFileFlags.Named))
            r.ReadString();
        if (flags.HasFlag(WdFileFlags.Resource))
            r.ReadInt32();
        if (flags.HasFlag(WdFileFlags.Guid))
            r.ReadBytes(16);
    }

    private static string ReadString(BinaryReader r)
    {
        var length = CheckedCount(r.ReadInt32(), r, "string");
        return Encoding.Latin1.GetString(r.ReadBytes(length));
    }

    private static int[] ReadInts(BinaryReader r)
    {
        var values = new int[CheckedCount(r.ReadInt32(), r, "id")];
        for (var i = 0; i < values.Length; i++)
            values[i] = r.ReadInt32();
        return values;
    }

    private static int CheckedCount(long value, BinaryReader r, string what)
    {
        var remaining = r.BaseStream.Length - r.BaseStream.Position;
        if (value < 0 || value > remaining)
            throw new InvalidDataException($"PAR: invalid {what} count {value} at offset 0x{r.BaseStream.Position - 4:X}.");
        return (int)value;
    }
}
