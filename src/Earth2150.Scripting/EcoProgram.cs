namespace Earth2150.Scripting;

/// <summary>
/// The decoded and linked code of an <see cref="EcoFile"/>: a linear-sweep instruction array, native call sites
/// resolved from the import table, string immediates marked from the relocation table and branch targets resolved
/// to instruction indices. Decoding never throws; problems are collected in <see cref="Problems"/> and an
/// instruction that cannot be executed faults when (and only when) it is reached.
/// </summary>
public sealed class EcoProgram
{
    private readonly int[] _indexOfOffset;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, int> _retBytes = new();

    public EcoFile File { get; }
    public Instruction[] Instructions { get; }
    /// <summary>Static problems found while linking (undecodable bytes, bad branch targets, unknown natives).</summary>
    public IReadOnlyList<string> Problems { get; }

    internal EcoProgram(EcoFile file)
    {
        File = file;
        var code = file.Code;
        var imports = new Dictionary<int, int>();
        foreach (var imp in file.Imports)
            imports[imp.Site] = imp.NativeId;
        var strings = new HashSet<int>(file.StringRelocations);
        var problems = new List<string>();

        var list = new List<Instruction>(code.Length / 3);
        _indexOfOffset = new int[code.Length + 1];
        Array.Fill(_indexOfOffset, -1);
        for (var p = 0; p < code.Length;)
        {
            var ins = X86Decoder.Decode(code, p);
            if (ins.Op == Op.Invalid)
                problems.Add($"undecodable byte 0x{code[p]:X2} at 0x{p:X}");
            if (ins.Op == Op.CallLocal && imports.TryGetValue(p + 1, out var nid))
            {
                ins.Op = Op.CallNative;
                ins.NativeId = nid;
                ins.Form = InstructionForms.Intern(X86Decoder.FormName(ins));
                if (!NativeFunctions.TryGet(nid, out _))
                    problems.Add($"native id {nid} at 0x{p:X} is not in the native table (arity unknown)");
            }

            if (ins.Op == Op.MovRegImm && strings.Contains(p + 1))
                ins.ImmIsString = true;
            _indexOfOffset[p] = list.Count;
            list.Add(ins);
            p += ins.Size;
        }

        var arr = list.ToArray();
        for (var i = 0; i < arr.Length; i++)
        {
            ref var ins = ref arr[i];
            if (ins.Op is Op.CallLocal or Op.Jmp or Op.Jcc)
            {
                ins.Target = IndexOf(ins.TargetOffset);
                if (ins.Target < 0)
                    problems.Add($"branch at 0x{ins.Offset:X} to 0x{ins.TargetOffset:X} is not an instruction boundary");
            }
        }

        foreach (var site in file.StringRelocations)
        {
            var idx = IndexOf(site - 1);
            if (idx < 0 || !arr[idx].ImmIsString)
                problems.Add($"string relocation 0x{site:X} is not on a mov r32, imm32");
        }

        foreach (var imp in file.Imports)
        {
            var idx = IndexOf(imp.Site - 1);
            if (idx < 0 || arr[idx].Op != Op.CallNative)
                problems.Add($"import site 0x{imp.Site:X} is not a call operand");
        }

        Instructions = arr;
        Problems = problems;
    }

    /// <summary>Instruction index at a code offset, or -1 if the offset is not an instruction boundary.</summary>
    public int IndexOf(int offset) => (uint)offset < (uint)_indexOfOffset.Length ? _indexOfOffset[offset] : -1;

    /// <summary>
    /// Number of script-visible arguments of the function starting at <paramref name="offset"/>, derived from its
    /// closing <c>ret n</c>. Entry points (states, events, commands) also receive the data pointer, which is not
    /// counted. Returns -1 if no <c>ret</c> is found.
    /// </summary>
    public int EntryArgumentCount(int offset)
    {
        var bytes = RetBytes(offset);
        return bytes < 0 ? -1 : bytes / 4 - 1;
    }

    /// <summary>Byte count popped by the first <c>ret</c> at or after <paramref name="offset"/> (functions are contiguous and end with their only <c>ret</c>).</summary>
    public int RetBytes(int offset) => _retBytes.GetOrAdd(offset, ScanRetBytes);

    private int ScanRetBytes(int offset)
    {
        var i = IndexOf(offset);
        if (i < 0)
            return -1;
        for (; i < Instructions.Length; i++)
        {
            if (Instructions[i].Op == Op.Ret)
                return Instructions[i].Imm;
        }

        return -1;
    }

    /// <summary>Hex dump of the bytes of the instruction at an index (or of the raw code when out of range).</summary>
    public string BytesAt(int codeOffset, int count = 8)
    {
        var code = File.Code;
        if ((uint)codeOffset >= (uint)code.Length)
            return string.Empty;
        var idx = IndexOf(codeOffset);
        var n = idx >= 0 && Instructions[idx].Op != Op.Invalid ? Instructions[idx].Size : count;
        n = Math.Min(n, code.Length - codeOffset);
        return Convert.ToHexString(code, codeOffset, n);
    }
}
