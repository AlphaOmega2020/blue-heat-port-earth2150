using System.Buffers.Binary;

namespace Earth2150.Scripting;

/// <summary>
/// Decoder for the x86-32 subset used by compiled EarthC scripts. It accepts the opcode families the compiler emits
/// (mov/lea/push/pop, add/or/and/sub/xor/cmp, test, inc/dec, the F7 group, cdq, call/jmp/jcc, ret) with
/// <c>[reg+disp]</c> or register operands. Anything else (SIB addressing, adc/sbb, FPU, prefixes, ...) decodes to
/// <see cref="Op.Invalid"/> with size 1.
/// </summary>
public static class X86Decoder
{
    private static readonly string[] RegNames = ["eax", "ecx", "edx", "ebx", "esp", "ebp", "esi", "edi"];
    private static readonly string[] CondNames = ["jo", "jno", "jb", "jae", "je", "jne", "jbe", "ja", "js", "jns", "jp", "jnp", "jl", "jge", "jle", "jg"];
    private static readonly string[] AluNames = ["add", "or", "adc", "sbb", "and", "sub", "xor", "cmp"];
    private static readonly string[] Group3Names = ["test", "?", "not", "neg", "mul", "imul", "div", "idiv"];

    public static string RegName(Reg r) => r == Reg.None ? "" : RegNames[(int)r];

    /// <summary>Decodes one instruction at <paramref name="offset"/>.</summary>
    public static Instruction Decode(ReadOnlySpan<byte> code, int offset)
    {
        var ins = new Instruction { Offset = offset, Size = 1, Op = Op.Invalid, Base = Reg.None, Target = -1 };
        if ((uint)offset >= (uint)code.Length)
            return ins;
        try
        {
            DecodeCore(code, offset, ref ins);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            ins = new Instruction { Offset = offset, Size = 1, Op = Op.Invalid, Base = Reg.None, Target = -1 };
        }

        ins.Form = InstructionForms.Intern(FormName(ins));
        return ins;
    }

    private static int I32(ReadOnlySpan<byte> c, int p) => BinaryPrimitives.ReadInt32LittleEndian(c.Slice(p, 4));

    private static void DecodeCore(ReadOnlySpan<byte> c, int off, ref Instruction ins)
    {
        var p = off;
        var b = c[p++];
        switch (b)
        {
            case >= 0x50 and <= 0x57:
                Set(ref ins, Op.Push, 1).R = (Reg)(b - 0x50);
                return;
            case >= 0x58 and <= 0x5F:
                Set(ref ins, Op.Pop, 1).R = (Reg)(b - 0x58);
                return;
            case >= 0x40 and <= 0x47:
                Set(ref ins, Op.Inc, 1).R = (Reg)(b - 0x40);
                return;
            case >= 0x48 and <= 0x4F:
                Set(ref ins, Op.Dec, 1).R = (Reg)(b - 0x48);
                return;
            case >= 0xB8 and <= 0xBF:
                Set(ref ins, Op.MovRegImm, 5).R = (Reg)(b - 0xB8);
                ins.Imm = I32(c, p);
                return;
            case 0x99:
                Set(ref ins, Op.Cdq, 1);
                return;
            case 0x90:
                Set(ref ins, Op.Nop, 1);
                return;
            case 0xC3:
                Set(ref ins, Op.Ret, 1).Imm = 0;
                return;
            case 0xC2:
                Set(ref ins, Op.Ret, 3).Imm = BinaryPrimitives.ReadUInt16LittleEndian(c.Slice(p, 2));
                return;
            case 0xE8:
                Set(ref ins, Op.CallLocal, 5).TargetOffset = off + 5 + I32(c, p);
                return;
            case 0xE9:
                Set(ref ins, Op.Jmp, 5).TargetOffset = off + 5 + I32(c, p);
                return;
            case 0xEB:
                Set(ref ins, Op.Jmp, 2).TargetOffset = off + 2 + (sbyte)c[p];
                return;
            case >= 0x70 and <= 0x7F:
                Set(ref ins, Op.Jcc, 2).TargetOffset = off + 2 + (sbyte)c[p];
                ins.Sub = (byte)(b - 0x70);
                return;
            case 0x0F when c[p] is >= 0x80 and <= 0x8F:
                Set(ref ins, Op.Jcc, 6).TargetOffset = off + 6 + I32(c, p + 1);
                ins.Sub = (byte)(c[p] - 0x80);
                return;
            case 0x05 or 0x0D or 0x25 or 0x2D or 0x35 or 0x3D:
                Set(ref ins, Op.AluRmImm, 5).Sub = (byte)(b >> 3);
                ins.Rm = Reg.Eax;
                ins.Imm = I32(c, p);
                return;
            case 0x01 or 0x09 or 0x21 or 0x29 or 0x31 or 0x39:
                ModRm(c, ref p, ref ins);
                Set(ref ins, Op.AluRmReg, p - off).Sub = (byte)(b >> 3);
                return;
            case 0x03 or 0x0B or 0x23 or 0x2B or 0x33 or 0x3B:
                ModRm(c, ref p, ref ins);
                Set(ref ins, Op.AluRegRm, p - off).Sub = (byte)(b >> 3);
                return;
            case 0x85:
                ModRm(c, ref p, ref ins);
                Set(ref ins, Op.TestRmReg, p - off);
                return;
            case 0x89:
                ModRm(c, ref p, ref ins);
                Set(ref ins, Op.MovRmReg, p - off);
                return;
            case 0x8B:
                ModRm(c, ref p, ref ins);
                Set(ref ins, Op.MovRegRm, p - off);
                return;
            case 0x8D:
                ModRm(c, ref p, ref ins);
                if (!ins.RmIsMemory)
                    return; // lea with a register operand is undefined
                Set(ref ins, Op.Lea, p - off);
                return;
            case 0x81 or 0x83:
            {
                ModRm(c, ref p, ref ins);
                var alu = (byte)ins.R;
                if (alu is (byte)AluOp.Adc or (byte)AluOp.Sbb)
                    return;
                ins.Imm = b == 0x83 ? (sbyte)c[p] : I32(c, p);
                p += b == 0x83 ? 1 : 4;
                Set(ref ins, Op.AluRmImm, p - off).Sub = alu;
                return;
            }
            case 0xF7:
            {
                ModRm(c, ref p, ref ins);
                var g = (byte)ins.R;
                if (g == 1)
                    return;
                if (g == 0)
                {
                    ins.Imm = I32(c, p);
                    p += 4;
                }

                Set(ref ins, Op.Group3, p - off).Sub = g;
                return;
            }
        }
    }

    private static ref Instruction Set(ref Instruction ins, Op op, int size)
    {
        ins.Op = op;
        ins.Size = (byte)size;
        return ref ins;
    }

    /// <summary>Reads ModRM (+disp). Leaves <see cref="Instruction.Op"/> invalid on SIB addressing.</summary>
    private static void ModRm(ReadOnlySpan<byte> c, ref int p, ref Instruction ins)
    {
        var m = c[p++];
        int mod = m >> 6, reg = (m >> 3) & 7, rm = m & 7;
        ins.R = (Reg)reg;
        if (mod == 3)
        {
            ins.Rm = (Reg)rm;
            ins.RmIsMemory = false;
            return;
        }

        if (rm == 4)
            throw new ArgumentOutOfRangeException(nameof(c), "SIB addressing is not part of the EarthC subset");
        ins.RmIsMemory = true;
        if (mod == 0 && rm == 5)
        {
            ins.Base = Reg.None;
            ins.Disp = I32(c, p);
            p += 4;
            return;
        }

        ins.Base = (Reg)rm;
        ins.Disp = mod switch { 1 => (sbyte)c[p], 2 => I32(c, p), _ => 0 };
        p += mod switch { 1 => 1, 2 => 4, _ => 0 };
    }

    private static string Mem(in Instruction i) =>
        i.Base == Reg.None ? "[abs]" : i.Disp == 0 ? $"[{RegName(i.Base)}]" : i.Disp > 0 ? $"[{RegName(i.Base)}+d]" : $"[{RegName(i.Base)}-d]";

    private static string RmText(in Instruction i) => i.RmIsMemory ? Mem(i) : RegName(i.Rm);

    /// <summary>Canonical form name used for coverage statistics.</summary>
    public static string FormName(in Instruction i) => i.Op switch
    {
        Op.MovRegImm => $"mov {RegName(i.R)},imm",
        Op.MovRegRm => $"mov {RegName(i.R)},{RmText(i)}",
        Op.MovRmReg => $"mov {RmText(i)},{RegName(i.R)}",
        Op.Lea => $"lea {RegName(i.R)},{Mem(i)}",
        Op.Push => $"push {RegName(i.R)}",
        Op.Pop => $"pop {RegName(i.R)}",
        Op.AluRmImm => $"{AluNames[i.Sub]} {RmText(i)},imm",
        Op.AluRegRm => $"{AluNames[i.Sub]} {RegName(i.R)},{RmText(i)}",
        Op.AluRmReg => $"{AluNames[i.Sub]} {RmText(i)},{RegName(i.R)}",
        Op.TestRmReg => $"test {RmText(i)},{RegName(i.R)}",
        Op.Inc => $"inc {RegName(i.R)}",
        Op.Dec => $"dec {RegName(i.R)}",
        Op.Group3 => i.Sub == 0 ? $"test {RmText(i)},imm" : $"{Group3Names[i.Sub]} {RmText(i)}",
        Op.Cdq => "cdq",
        Op.CallNative => "call native",
        Op.CallLocal => "call local",
        Op.Jmp => "jmp",
        Op.Jcc => CondNames[i.Sub],
        Op.Ret => i.Imm == 0 ? "ret" : "ret imm16",
        Op.Nop => "nop",
        _ => "invalid",
    };

    /// <summary>Human-readable disassembly of one instruction (for diagnostics).</summary>
    public static string Format(in Instruction ins)
    {
        var i = ins;
        string MemFull() => i.Base == Reg.None ? $"[0x{i.Disp:X}]" : i.Disp == 0 ? $"[{RegName(i.Base)}]" : $"[{RegName(i.Base)}{(i.Disp < 0 ? "-" : "+")}0x{Math.Abs((long)i.Disp):X}]";
        string Rm() => i.RmIsMemory ? MemFull() : RegName(i.Rm);
        return i.Op switch
        {
            Op.MovRegImm => $"mov {RegName(i.R)}, 0x{i.Imm:X}",
            Op.MovRegRm => $"mov {RegName(i.R)}, {Rm()}",
            Op.MovRmReg => $"mov {Rm()}, {RegName(i.R)}",
            Op.Lea => $"lea {RegName(i.R)}, {MemFull()}",
            Op.AluRmImm => $"{AluNames[i.Sub]} {Rm()}, 0x{i.Imm:X}",
            Op.AluRegRm => $"{AluNames[i.Sub]} {RegName(i.R)}, {Rm()}",
            Op.AluRmReg => $"{AluNames[i.Sub]} {Rm()}, {RegName(i.R)}",
            Op.TestRmReg => $"test {Rm()}, {RegName(i.R)}",
            Op.Group3 => i.Sub == 0 ? $"test {Rm()}, 0x{i.Imm:X}" : $"{Group3Names[i.Sub]} {Rm()}",
            Op.CallNative => $"call native#{i.NativeId}",
            Op.CallLocal or Op.Jmp => $"{(i.Op == Op.Jmp ? "jmp" : "call")} 0x{i.TargetOffset:X}",
            Op.Jcc => $"{CondNames[i.Sub]} 0x{i.TargetOffset:X}",
            Op.Ret => i.Imm == 0 ? "ret" : $"ret {i.Imm}",
            _ => FormName(i),
        };
    }
}
