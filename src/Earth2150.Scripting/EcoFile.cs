using System.Buffers.Binary;
using System.Text;

namespace Earth2150.Scripting;

/// <summary>Native import: the <c>call rel32</c> whose operand starts at <see cref="Site"/> calls native <see cref="NativeId"/>.</summary>
public readonly record struct EcoImport(int Site, int NativeId);

/// <summary>Entry of the command table. <see cref="CodeOffset"/> 0 = slot not implemented.</summary>
public readonly record struct EcoCommandSlot(int CodeOffset, int DescriptorOffset)
{
    public bool IsImplemented => CodeOffset != 0;
}

/// <summary>UI button of a command (from the read-only data).</summary>
public sealed record CommandButton(
    int Priority,
    bool Hotkey,
    bool Hidden,
    string? Description,
    IReadOnlyList<string?> Labels,
    int EnumItemCount,
    int EnumMemberOffset);

/// <summary>
/// A parsed compiled EarthC script (.eco, format version 1). Immutable; share one instance between all
/// <see cref="ScriptInstance"/>s running the same script.
/// </summary>
public sealed class EcoFile
{
    private static readonly byte[] Magic = "ECO\0"u8.ToArray();
    private EcoProgram? _program;

    public string Name { get; }
    public int Version { get; }
    /// <summary>Bytes of per-instance variables, including the two system slots (state, loop budget).</summary>
    public int DataSize { get; }
    public byte[] ReadOnlyData { get; }
    /// <summary>Code offsets of <c>imm32</c> operands holding a read-only data offset.</summary>
    public IReadOnlyList<int> StringRelocations { get; }
    public IReadOnlyList<EcoImport> Imports { get; }
    /// <summary>Code offset per state; the index is the state number, state 0 runs first.</summary>
    public IReadOnlyList<int> States { get; }
    public IReadOnlyList<EcoCommandSlot> Commands { get; }
    /// <summary>Code offset per event slot (0 = not handled).</summary>
    public IReadOnlyList<int> Events { get; }
    public byte[] Code { get; }
    /// <summary>Script class from the WD resource type, or <see cref="ScriptClass.Unknown"/>.</summary>
    public ScriptClass Class { get; }
    public SlotLayout Layout { get; }

    private EcoFile(string name, int version, int dataSize, byte[] ro, int[] strRel, EcoImport[] imports, int[] states,
        EcoCommandSlot[] commands, int[] events, byte[] code, ScriptClass cls)
    {
        Name = name;
        Version = version;
        DataSize = dataSize;
        ReadOnlyData = ro;
        StringRelocations = strRel;
        Imports = imports;
        States = states;
        Commands = commands;
        Events = events;
        Code = code;
        Class = cls;
        Layout = cls != ScriptClass.Unknown ? ScriptSlots.LayoutOf(cls) : ScriptSlots.GuessLayout(commands.Length, events.Length);
    }

    /// <summary>Decoded and linked program (built on first use, thread-safe).</summary>
    public EcoProgram Program => _program ?? Interlocked.CompareExchange(ref _program, new EcoProgram(this), null) ?? _program!;

    /// <summary>Parses an .eco image. <paramref name="resourceType"/> is the WD entry's resource type (script class).</summary>
    public static EcoFile Parse(ReadOnlySpan<byte> data, string name = "?", int? resourceType = null)
    {
        var p = 0;
        int U32(ReadOnlySpan<byte> d)
        {
            if (p + 4 > d.Length)
                throw new EcoFormatException($"{name}: truncated at offset {p}");
            var v = BinaryPrimitives.ReadInt32LittleEndian(d[p..]);
            p += 4;
            return v;
        }

        int Count(ReadOnlySpan<byte> d, int elementSize)
        {
            var n = U32(d);
            if (n < 0 || (long)n * elementSize > d.Length - p)
                throw new EcoFormatException($"{name}: bad table length {n} at offset {p - 4}");
            return n;
        }

        if (data.Length < 8 || !data[..4].SequenceEqual(Magic))
            throw new EcoFormatException($"{name}: not an ECO file (bad magic)");
        p = 4;
        var version = U32(data);
        if (version != 1)
            throw new EcoFormatException($"{name}: unsupported ECO version {version} (only 1 is known)");
        var dataSize = U32(data);
        if (dataSize < 8 || dataSize % 4 != 0)
            throw new EcoFormatException($"{name}: bad data size {dataSize}");
        var roLen = Count(data, 1);
        var ro = data.Slice(p, roLen).ToArray();
        p += roLen;
        var strRel = new int[Count(data, 4)];
        for (var i = 0; i < strRel.Length; i++)
            strRel[i] = U32(data);
        var imports = new EcoImport[Count(data, 8)];
        for (var i = 0; i < imports.Length; i++)
            imports[i] = new EcoImport(U32(data), U32(data));
        var states = new int[Count(data, 4)];
        for (var i = 0; i < states.Length; i++)
            states[i] = U32(data);
        var commands = new EcoCommandSlot[Count(data, 20)];
        for (var i = 0; i < commands.Length; i++)
        {
            commands[i] = new EcoCommandSlot(U32(data), U32(data));
            p += 12; // three runtime fields, always zero in files
        }

        var events = new int[Count(data, 4)];
        for (var i = 0; i < events.Length; i++)
            events[i] = U32(data);
        var codeLen = Count(data, 1);
        var code = data.Slice(p, codeLen).ToArray();
        p += codeLen;
        if (p != data.Length)
            throw new EcoFormatException($"{name}: {data.Length - p} trailing bytes");

        var cls = resourceType is { } rt && Enum.IsDefined(typeof(ScriptClass), rt) ? (ScriptClass)rt : ScriptClass.Unknown;
        var file = new EcoFile(name, version, dataSize, ro, strRel, imports, states, commands, events, code, cls);
        file.Validate();
        return file;
    }

    private void Validate()
    {
        foreach (var off in States.Concat(Events.Where(e => e != 0)).Concat(Commands.Where(c => c.IsImplemented).Select(c => c.CodeOffset)))
        {
            if (off < 0 || off >= Code.Length)
                throw new EcoFormatException($"{Name}: entry point 0x{off:X} outside code ({Code.Length} bytes)");
        }

        foreach (var site in StringRelocations)
        {
            if (site < 1 || site + 4 > Code.Length)
                throw new EcoFormatException($"{Name}: string relocation 0x{site:X} outside code");
        }

        foreach (var imp in Imports)
        {
            if (imp.Site < 1 || imp.Site + 4 > Code.Length)
                throw new EcoFormatException($"{Name}: import site 0x{imp.Site:X} outside code");
        }
    }

    /// <summary>NUL-terminated string at a read-only data offset (cp1252 approximated as Latin-1).</summary>
    public string ReadString(int offset)
    {
        if ((uint)offset >= (uint)ReadOnlyData.Length)
            return string.Empty;
        var end = Array.IndexOf(ReadOnlyData, (byte)0, offset);
        if (end < 0)
            end = ReadOnlyData.Length;
        return Encoding.Latin1.GetString(ReadOnlyData, offset, end - offset);
    }

    /// <summary>
    /// UI button descriptor of a command slot, or null. Layout: nEnumItems, enumMemberOffset, priority,
    /// flags (1 = hotkey, 2 = hidden), descriptionRef, labelRef[nEnumItems > 0 ? nEnumItems + 1 : 1].
    /// A ref points at a 4-byte header followed by the string.
    /// </summary>
    public CommandButton? GetCommandButton(int slot)
    {
        if ((uint)slot >= (uint)Commands.Count)
            return null;
        var c = Commands[slot];
        if (!c.IsImplemented || c.DescriptorOffset == 0 || c.DescriptorOffset + 24 > ReadOnlyData.Length)
            return null;
        var ro = ReadOnlyData;
        int At(int o) => BinaryPrimitives.ReadInt32LittleEndian(ro.AsSpan(o));
        var d = c.DescriptorOffset;
        var n = At(d);
        var labelCount = n > 0 ? n + 1 : 1;
        if (n < 0 || n > 64 || d + 20 + 4 * labelCount > ro.Length)
            return null;
        string? Ref(int r) => r == 0 ? null : ReadString(r + 4);
        var labels = new string?[labelCount];
        for (var i = 0; i < labelCount; i++)
            labels[i] = Ref(At(d + 20 + 4 * i));
        var flags = At(d + 12);
        return new CommandButton(At(d + 8), (flags & 1) != 0, (flags & 2) != 0, Ref(At(d + 16)), labels, n, At(d + 4));
    }

    public int CommandSlot(string name) => ScriptSlots.CommandSlot(Layout, name);

    public int EventSlot(string name) => ScriptSlots.EventSlot(Layout, name);

    public override string ToString() => $"{Name} ({Class}, {States.Count} states, {Code.Length} bytes of code)";
}
