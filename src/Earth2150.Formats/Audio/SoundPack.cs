using System.Buffers.Binary;
using Earth2150.Formats.Text;
using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Audio;

/// <summary>
/// One sound variant of a pack. <see cref="WavePath"/> is relative to the wave root folder (<c>Wave22kH\</c>),
/// e.g. <c>EXPL\Ex_Bild4.wav</c>. <see cref="Volume"/> is 0..100; it is constant within a pack and low for looped
/// engine sounds (10–30) and 100 for speech, so it is read as playback volume in percent (medium confidence).
/// </summary>
public sealed record SoundPackEntry(string WavePath, int Volume)
{
    public float Gain => Math.Clamp(Volume / 100f, 0f, 1f);
}

/// <summary>
/// A WPK "wave pack" (<c>Sounds\*.wpk</c>): a named sound event with its random variants.
/// Layout (little endian): <c>"WPK\0"</c>, int32 reserved (always 0), int32 count0, int32 count1, int32 count2,
/// int32 size of the entry table in bytes; then count0+count1+count2 entries of {int32 volume, NUL-terminated
/// Windows-1252 path}. Only TALK_* packs use three groups: the voice line suffix 1/2/3 (EDUA301 / EDUA312 / EDUA313)
/// matches the group, presumably three speaker variants or moods; every other pack has a single group.
/// </summary>
public sealed class SoundPack
{
    private static ReadOnlySpan<byte> Magic => "WPK\0"u8;
    public const int GroupCount = 3;

    /// <summary>Event name, i.e. the file name without extension (e.g. <c>TALK_EDUA_ATTACK</c>).</summary>
    public string Name { get; }

    public int Reserved { get; }

    /// <summary>All variants in file order (group 0 first).</summary>
    public IReadOnlyList<SoundPackEntry> Entries { get; }

    /// <summary>Always <see cref="GroupCount"/> lists; the second and third are empty except for TALK packs.</summary>
    public IReadOnlyList<IReadOnlyList<SoundPackEntry>> Groups { get; }

    private SoundPack(string name, int reserved, IReadOnlyList<SoundPackEntry> entries, IReadOnlyList<IReadOnlyList<SoundPackEntry>> groups)
    {
        Name = name;
        Reserved = reserved;
        Entries = entries;
        Groups = groups;
    }

    public static bool IsSoundPack(ReadOnlySpan<byte> data) => data.Length >= 24 && data[..4].SequenceEqual(Magic);

    public static SoundPack Parse(ReadOnlySpan<byte> data, string name = "")
    {
        if (!IsSoundPack(data))
            throw new InvalidDataException($"{name}: not a WPK file.");

        var reserved = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        Span<int> counts = stackalloc int[GroupCount];
        for (var g = 0; g < GroupCount; g++)
        {
            counts[g] = BinaryPrimitives.ReadInt32LittleEndian(data[(8 + 4 * g)..]);
            if (counts[g] < 0)
                throw new InvalidDataException($"{name}: invalid WPK group count {counts[g]}.");
        }

        var tableSize = BinaryPrimitives.ReadInt32LittleEndian(data[20..]);
        if (tableSize != data.Length - 24)
            throw new InvalidDataException($"{name}: WPK table size {tableSize} does not match payload {data.Length - 24}.");

        var pos = 24;
        var entries = new List<SoundPackEntry>();
        var groups = new IReadOnlyList<SoundPackEntry>[GroupCount];
        for (var g = 0; g < GroupCount; g++)
        {
            var group = new List<SoundPackEntry>(counts[g]);
            for (var i = 0; i < counts[g]; i++)
            {
                if (pos + 5 > data.Length)
                    throw new InvalidDataException($"{name}: WPK truncated in group {g} entry {i}.");
                var volume = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]);
                pos += 4;
                var end = data[pos..].IndexOf((byte)0);
                if (end < 0)
                    throw new InvalidDataException($"{name}: unterminated wave path in group {g} entry {i}.");
                var entry = new SoundPackEntry(GameEncoding.Default.GetString(data.Slice(pos, end)), volume);
                pos += end + 1;
                group.Add(entry);
                entries.Add(entry);
            }

            groups[g] = group;
        }

        if (pos != data.Length)
            throw new InvalidDataException($"{name}: {data.Length - pos} trailing bytes in WPK.");

        return new SoundPack(name, reserved, entries, groups);
    }

    /// <summary>Loads a pack by path (<c>Sounds\SHT_HE.wpk</c>) or bare event name (<c>SHT_HE</c>).</summary>
    public static SoundPack Load(GameFileSystem fs, string pathOrName)
    {
        var path = pathOrName.Contains('\\') || pathOrName.Contains('/') ? pathOrName : $@"{SoundLibrary.PackDirectory}\{pathOrName}.wpk";
        return Parse(fs.Read(path), System.IO.Path.GetFileNameWithoutExtension(path));
    }

    public override string ToString() => $"{Name} ({Entries.Count} variants)";
}
