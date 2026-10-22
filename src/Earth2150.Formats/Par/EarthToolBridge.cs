using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using EarthTool.PAR.Enums;
using EarthTool.PAR.Factories;
using EarthTool.PAR.Models;
using EarthTool.PAR.Models.Abstracts;

namespace Earth2150.Formats.Par;

/// <summary>How the typed EarthTool model of an entity was obtained.</summary>
public enum ParModelStatus
{
    /// <summary>No typed model: the field layout does not match any EarthTool class. Raw fields are still available.</summary>
    Unavailable,

    /// <summary>The on-disk layout matches EarthTool's (The Moon Project) layout exactly.</summary>
    Exact,

    /// <summary>EFTBP-specific layout converted to EarthTool's layout (see <see cref="ParEntity.ModelMessage"/>).</summary>
    Adapted,
}

/// <summary>
/// Builds EarthTool.PAR typed models from raw PAR fields. EarthTool's reader targets The Moon Project / Lost Souls and
/// cannot parse a whole EFTBP file (Repairer has 44 fields in EFTBP vs. 48 in TMP, which desynchronises the stream).
/// Here every entity is parsed generically first; then, per entity, the field layout is checked against the EarthTool
/// class before EarthTool's <see cref="EntityFactory"/> is fed a re-encoded copy. The check matters because EarthTool
/// asserts on reference markers with <c>Debug.Assert</c>, which terminates a .NET process when it fails.
/// </summary>
internal static class EarthToolBridge
{
    private const int Sentinel = 0x5A5A5A5A;
    private static readonly Encoding Latin1 = Encoding.Latin1;
    private static readonly ConcurrentDictionary<Type, Layout?> Layouts = new();

    /// <summary>Field layout of an EarthTool class: which fields are strings and which ints are reference markers (-1).</summary>
    private sealed record Layout(bool[] IsString, bool[] IsMarker);

    internal readonly record struct Result(Entity? Model, ParModelStatus Status, string? Message);

    public static Result TryCreate(ParGroupType group, uint classId, string name, IReadOnlyList<int> requiredResearch,
        IReadOnlyList<ParValue> fields)
    {
        var type = ResolveType(group, classId, name);
        if (type is null)
            return new(null, ParModelStatus.Unavailable, $"No EarthTool class for group {group} / class 0x{classId:X8}.");

        var status = ParModelStatus.Exact;
        string? message = null;
        if (type == typeof(Repairer) && fields.Count == EftbpRepairerFieldCount)
        {
            fields = AdaptEftbpRepairer(fields);
            status = ParModelStatus.Adapted;
            message = "EFTBP repairer (44 fields) mapped to TMP layout (48): ConvertHealthyTank/Building, RepaintBuilding and UpgradeTank times set to 0; "
                      + "EFTBP field 25 mapped to RepaintTankTime (medium confidence).";
        }

        if (type != typeof(Parameter))
        {
            var layout = GetLayout(type);
            if (layout is null)
                return new(null, ParModelStatus.Unavailable, $"Could not determine EarthTool layout of {type.Name}.");
            if (layout.IsString.Length != fields.Count)
                return new(null, ParModelStatus.Unavailable, $"{type.Name}: file has {fields.Count} fields, EarthTool expects {layout.IsString.Length}.");
            for (var i = 0; i < fields.Count; i++)
            {
                if (layout.IsString[i] != fields[i].IsString)
                    return new(null, ParModelStatus.Unavailable, $"{type.Name}: field {i} type differs from EarthTool layout.");
                if (layout.IsMarker[i] && fields[i].Int != -1)
                    return new(null, ParModelStatus.Unavailable, $"{type.Name}: field {i} should be reference marker -1 but is {fields[i].Int}.");
            }
        }

        try
        {
            var bytes = Encode(name, requiredResearch, fields);
            using var reader = new BinaryReader(new MemoryStream(bytes), Latin1);
            var entity = new EntityFactory().CreateEntity(reader, (EntityGroupType)(int)group);
            if (reader.BaseStream.Position != reader.BaseStream.Length)
                return new(null, ParModelStatus.Unavailable, $"{type.Name}: EarthTool consumed {reader.BaseStream.Position} of {bytes.Length} bytes.");
            return new(entity, status, message);
        }
        catch (Exception ex)
        {
            return new(null, ParModelStatus.Unavailable, $"{type.Name}: EarthTool failed: {ex.Message}");
        }
    }

    private const int EftbpRepairerFieldCount = 44;

    /// <summary>
    /// EFTBP repairer after the 19 Equipment fields: capabilities, repairHP, repairElectronics, ticksPerRepair,
    /// convertTank, convertBuilding, X, then 18 animation frames (repair/convert/repaint start/work/end pairs).
    /// TMP inserts convertHealthyTank/Building after convertBuilding and has repaintTank, repaintBuilding, upgradeTank.
    /// </summary>
    private static List<ParValue> AdaptEftbpRepairer(IReadOnlyList<ParValue> f)
    {
        var zero = ParValue.FromInt(0);
        var list = new List<ParValue>(48);
        for (var i = 0; i <= 24; i++) list.Add(f[i]);
        list.Add(zero); // ConvertHealthyTankTime
        list.Add(zero); // ConvertHealthyBuildingTime
        list.Add(f[25]); // RepaintTankTime (best guess; could be UpgradeTankTime)
        list.Add(zero); // RepaintBuildingTime
        list.Add(zero); // UpgradeTankTime
        for (var i = 26; i < f.Count; i++) list.Add(f[i]);
        return list;
    }

    /// <summary>Mirror of EarthTool's <c>EntityFactory.BuildEntity</c> switch, used to pick the layout to verify.</summary>
    private static Type? ResolveType(ParGroupType group, uint classId, string name) => group switch
    {
        ParGroupType.SoundPack when name.StartsWith("TALK_", StringComparison.Ordinal) => typeof(TalkPack),
        ParGroupType.SoundPack when name.StartsWith("PLAYERTALK_", StringComparison.Ordinal) => typeof(PlayerTalkPack),
        ParGroupType.SoundPack => typeof(SoundPack),
        ParGroupType.ShieldGenerator => typeof(ShieldGenerator),
        ParGroupType.Parameter => typeof(Parameter),
        ParGroupType.SpecialUpdatesLink => typeof(SpecialUpdateLink),
        ParGroupType.Building when classId == ParClassIds.Building => typeof(Building),
        ParGroupType.Cannon when classId == ParClassIds.Cannon => typeof(Weapon),
        ParGroupType.Missile when classId == ParClassIds.Missile => typeof(Missile),
        ParGroupType.Equipment => classId switch
        {
            ParClassIds.Equipment => typeof(Equipment),
            ParClassIds.ContainerTransporter => typeof(ContainerTransporter),
            ParClassIds.OmnidirectionalEquipment => typeof(OmnidirectionalEquipment),
            ParClassIds.Repairer => typeof(Repairer),
            ParClassIds.TransporterHook => typeof(TransporterHook),
            _ => null,
        },
        ParGroupType.Vehicle => classId switch
        {
            ParClassIds.Builder => typeof(Builder),
            ParClassIds.Vehicle => typeof(Vehicle),
            ParClassIds.Harvester => typeof(Harvester),
            ParClassIds.Sapper => typeof(Sapper),
            ParClassIds.SupplyTransporter => typeof(SupplyTransporter),
            _ => null,
        },
        ParGroupType.Special => classId switch
        {
            ParClassIds.UnitTransporter => typeof(UnitTransporter),
            ParClassIds.ResourceTransporter => typeof(ResourceTransporter),
            ParClassIds.BuildingTransporter => typeof(BuildingTransporter),
            ParClassIds.UpgradeCopula => typeof(UpgradeCopula),
            ParClassIds.Passive or ParClassIds.TransientPassive or ParClassIds.BuildPassive => typeof(Passive),
            ParClassIds.Artifact => typeof(Artifact),
            ParClassIds.StartingPositionMark => typeof(StartingPosition),
            ParClassIds.MultiExplosion => typeof(MultiExplosion),
            ParClassIds.Explosion or ParClassIds.ExplosionEx => typeof(Explosion),
            ParClassIds.Smoke => typeof(Smoke),
            ParClassIds.FlyingWaste => typeof(FlyingWaste),
            ParClassIds.Mine => typeof(Mine),
            ParClassIds.WallLaser => typeof(WallLaser),
            ParClassIds.BuilderLine => typeof(BuilderLine),
            ParClassIds.Platoon => typeof(Platoon),
            _ => null,
        },
        _ => null,
    };

    /// <summary>
    /// Derives an EarthTool class layout by serialising a probe instance: strings set to "", ints/enums set to a sentinel.
    /// Int fields that come out as -1 are the constant reference markers EarthTool writes after reference strings.
    /// </summary>
    private static Layout? GetLayout(Type type) => Layouts.GetOrAdd(type, static t =>
    {
        try
        {
            var probe = (Entity)Activator.CreateInstance(t)!;
            foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanWrite || p.GetIndexParameters().Length != 0 || p.Name == nameof(Entity.TypeName))
                    continue;
                if (p.PropertyType == typeof(string))
                    p.SetValue(probe, "");
                else if (p.PropertyType == typeof(int))
                    p.SetValue(probe, Sentinel);
                else if (p.PropertyType.IsEnum)
                    p.SetValue(probe, Enum.ToObject(p.PropertyType, Sentinel));
            }

            probe.Name = "X";
            probe.RequiredResearch = [];
            var bytes = probe.ToByteArray(Latin1);
            using var r = new BinaryReader(new MemoryStream(bytes), Latin1);
            r.ReadBytes(r.ReadInt32());
            r.ReadBytes(4 * r.ReadInt32());
            var isString = new bool[r.ReadInt32()];
            for (var i = 0; i < isString.Length; i++)
                isString[i] = r.ReadBoolean();
            var isMarker = new bool[isString.Length];
            for (var i = 0; i < isString.Length; i++)
            {
                if (isString[i])
                    r.ReadBytes(r.ReadInt32());
                else
                    isMarker[i] = r.ReadInt32() == -1 && i > 0 && isString[i - 1];
            }

            return r.BaseStream.Position == r.BaseStream.Length ? new Layout(isString, isMarker) : null;
        }
        catch
        {
            return null;
        }
    });

    /// <summary>Re-encodes an entity in on-disk form (name, research ids, field type flags, values).</summary>
    internal static byte[] Encode(string name, IReadOnlyList<int> requiredResearch, IReadOnlyList<ParValue> fields)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Latin1);
        WriteString(w, name);
        w.Write(requiredResearch.Count);
        foreach (var id in requiredResearch)
            w.Write(id);
        w.Write(fields.Count);
        foreach (var f in fields)
            w.Write(f.IsString);
        foreach (var f in fields)
        {
            if (f.IsString)
                WriteString(w, f.String);
            else
                w.Write(f.Int);
        }

        w.Flush();
        return ms.ToArray();
    }

    private static void WriteString(BinaryWriter w, string s)
    {
        w.Write(s.Length);
        w.Write(Latin1.GetBytes(s));
    }
}
