namespace Earth2150.Scripting;

/// <summary>32-bit general purpose registers in x86 encoding order.</summary>
public enum Reg : byte
{
    Eax = 0, Ecx = 1, Edx = 2, Ebx = 3, Esp = 4, Ebp = 5, Esi = 6, Edi = 7,
    /// <summary>No base register (absolute <c>[disp32]</c> memory operand).</summary>
    None = 0xFF,
}

/// <summary>Operation of a decoded instruction (the subset emitted by the EarthC compiler, plus close relatives).</summary>
public enum Op : byte
{
    Invalid,
    /// <summary><c>mov r32, imm32</c></summary>
    MovRegImm,
    /// <summary><c>mov r32, r/m32</c> (B = source register when the operand is a register)</summary>
    MovRegRm,
    /// <summary><c>mov r/m32, r32</c></summary>
    MovRmReg,
    /// <summary><c>lea r32, m</c></summary>
    Lea,
    Push,
    Pop,
    /// <summary>ALU <c>op r/m32, imm</c> (opcodes 05/0D/25/2D/35/3D, 81, 83).</summary>
    AluRmImm,
    /// <summary>ALU <c>op r32, r/m32</c> (opcodes 03/0B/23/2B/33/3B).</summary>
    AluRegRm,
    /// <summary>ALU <c>op r/m32, r32</c> (opcodes 01/09/21/29/31/39).</summary>
    AluRmReg,
    /// <summary><c>test r/m32, r32</c></summary>
    TestRmReg,
    Inc,
    Dec,
    /// <summary>F7 group: not/neg/mul/imul/div/idiv on r/m32 (sub-operation in <see cref="Instruction.Sub"/>).</summary>
    Group3,
    Cdq,
    CallNative,
    CallLocal,
    Jmp,
    Jcc,
    Ret,
    Nop,
}

/// <summary>ALU sub-operation (x86 /reg numbering of group 1).</summary>
public enum AluOp : byte { Add = 0, Or = 1, Adc = 2, Sbb = 3, And = 4, Sub = 5, Xor = 6, Cmp = 7 }

/// <summary>Group-3 sub-operation (F7 /reg).</summary>
public enum Group3Op : byte { Test = 0, Not = 2, Neg = 3, Mul = 4, IMul = 5, Div = 6, IDiv = 7 }

/// <summary>Condition of a conditional jump (x86 cc numbering).</summary>
public enum Cond : byte { O = 0, NO, B, AE, E, NE, BE, A, S, NS, P, NP, L, GE, LE, G }

/// <summary>
/// One decoded instruction. Memory operands are <c>[Base + Disp]</c>; <see cref="RmIsMemory"/> tells whether the
/// r/m operand is memory (<see cref="Base"/>, <see cref="Disp"/>) or the register <see cref="Rm"/>.
/// </summary>
public struct Instruction
{
    public int Offset;
    public byte Size;
    public Op Op;
    /// <summary>Register operand (destination / source register of ModRM forms, push/pop/inc/dec register).</summary>
    public Reg R;
    /// <summary>r/m operand when it is a register.</summary>
    public Reg Rm;
    public bool RmIsMemory;
    public Reg Base;
    public int Disp;
    public int Imm;
    /// <summary>ALU / group-3 sub-operation, or the condition of a <see cref="Op.Jcc"/>.</summary>
    public byte Sub;
    /// <summary>Branch target as a code offset (calls and jumps).</summary>
    public int TargetOffset;
    /// <summary>Branch target as an instruction index (resolved when linking; -1 = invalid).</summary>
    public int Target;
    /// <summary>Native id of a <see cref="Op.CallNative"/>.</summary>
    public int NativeId;
    /// <summary>The imm32 is a read-only data offset (string relocation).</summary>
    public bool ImmIsString;
    /// <summary>Index into <see cref="InstructionForms"/>.</summary>
    public short Form;
}

/// <summary>Canonical names of instruction forms (mnemonic plus operand shapes), used for coverage statistics.</summary>
public static class InstructionForms
{
    private static readonly object Lock = new();
    private static readonly List<string> Names = [];
    private static readonly Dictionary<string, short> Ids = new(StringComparer.Ordinal);

    public static int Count
    {
        get { lock (Lock) return Names.Count; }
    }

    public static string Name(int form)
    {
        lock (Lock) return (uint)form < (uint)Names.Count ? Names[form] : "?";
    }

    internal static short Intern(string name)
    {
        lock (Lock)
        {
            if (Ids.TryGetValue(name, out var id))
                return id;
            id = (short)Names.Count;
            Names.Add(name);
            Ids[name] = id;
            return id;
        }
    }
}
