namespace Earth2150.Scripting;

/// <summary>Why a script stopped with a fault.</summary>
public enum ScriptFaultKind
{
    /// <summary>The bytes at the instruction pointer are not part of the supported x86 subset.</summary>
    UnknownInstruction,
    /// <summary>A jump or call lands outside the code or inside an instruction.</summary>
    BadBranchTarget,
    /// <summary>A read or write outside the mapped regions, a write to read-only data, or an unaligned access.</summary>
    MemoryViolation,
    /// <summary>The script stack overflowed its region.</summary>
    StackOverflow,
    /// <summary>After an entry point returned, the stack pointer was not where the calling convention requires.</summary>
    StackImbalance,
    /// <summary>A <c>ret</c> popped something that is not a return address pushed by the interpreter.</summary>
    CorruptReturnAddress,
    /// <summary>A native id without a known arity was called.</summary>
    UnknownNative,
    /// <summary>Integer division by zero or overflow (<c>int.MinValue / -1</c>); the original game crashes here.</summary>
    DivideError,
    /// <summary>The per-invocation instruction limit was exceeded (runaway script).</summary>
    InstructionLimit,
    /// <summary>The host or caller used the API incorrectly (wrong argument count, missing slot, ...).</summary>
    InvalidCall,
}

/// <summary>A script stopped because of an interpreter-level fault. Carries the script name, code offset and bytes.</summary>
public sealed class ScriptFaultException : Exception
{
    public ScriptFaultKind Kind { get; }
    public string ScriptName { get; }
    /// <summary>Offset into the script's code section, or -1 when the fault is not tied to an instruction.</summary>
    public int CodeOffset { get; }
    /// <summary>Hex dump of the instruction bytes at <see cref="CodeOffset"/> (may be empty).</summary>
    public string Bytes { get; }

    public ScriptFaultException(ScriptFaultKind kind, string scriptName, int codeOffset, string bytes, string detail)
        : base(Format(kind, scriptName, codeOffset, bytes, detail))
    {
        Kind = kind;
        ScriptName = scriptName;
        CodeOffset = codeOffset;
        Bytes = bytes;
    }

    private static string Format(ScriptFaultKind kind, string name, int offset, string bytes, string detail) =>
        offset >= 0
            ? $"{kind} in script '{name}' at code offset 0x{offset:X4} [{bytes}]: {detail}"
            : $"{kind} in script '{name}': {detail}";
}

/// <summary>The .eco file is malformed (bad magic, unsupported version, truncated tables).</summary>
public sealed class EcoFormatException(string message) : Exception(message);
