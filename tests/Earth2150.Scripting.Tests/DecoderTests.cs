using Xunit;

namespace Earth2150.Scripting.Tests;

public class DecoderTests
{
    [Theory]
    [InlineData("B801000000", "mov eax, 0x1", 5)]
    [InlineData("B9FF3F0000", "mov ecx, 0x3FFF", 5)]
    [InlineData("8B4608", "mov eax, [esi+0x8]", 3)]
    [InlineData("8B06", "mov eax, [esi]", 2)]
    [InlineData("8B45FC", "mov eax, [ebp-0x4]", 3)]
    [InlineData("8B7508", "mov esi, [ebp+0x8]", 3)]
    [InlineData("8B5EF4", "mov ebx, [esi-0xC]", 3)]
    [InlineData("8B7E04", "mov edi, [esi+0x4]", 3)]
    [InlineData("894608", "mov [esi+0x8], eax", 3)]
    [InlineData("8945FC", "mov [ebp-0x4], eax", 3)]
    [InlineData("89E5", "mov ebp, esp", 2)]
    [InlineData("89EC", "mov esp, ebp", 2)]
    [InlineData("89D0", "mov eax, edx", 2)]
    [InlineData("8D4604", "lea eax, [esi+0x4]", 3)]
    [InlineData("8D06", "lea eax, [esi]", 2)]
    [InlineData("0514000000", "add eax, 0x14", 5)]
    [InlineData("2D02000000", "sub eax, 0x2", 5)]
    [InlineData("0D04000000", "or eax, 0x4", 5)]
    [InlineData("2501000000", "and eax, 0x1", 5)]
    [InlineData("3D06000000", "cmp eax, 0x6", 5)]
    [InlineData("0345FC", "add eax, [ebp-0x4]", 3)]
    [InlineData("2B4614", "sub eax, [esi+0x14]", 3)]
    [InlineData("3B4608", "cmp eax, [esi+0x8]", 3)]
    [InlineData("21C0", "and eax, eax", 2)]
    [InlineData("31C0", "xor eax, eax", 2)]
    [InlineData("31D2", "xor edx, edx", 2)]
    [InlineData("83EC14", "sub esp, 0x14", 3)]
    [InlineData("83EF01", "sub edi, 0x1", 3)]
    [InlineData("F7D8", "neg eax", 2)]
    [InlineData("F7EA", "imul edx", 2)]
    [InlineData("F7E2", "mul edx", 2)]
    [InlineData("F7F9", "idiv ecx", 2)]
    [InlineData("F7F1", "div ecx", 2)]
    [InlineData("F76DF8", "imul [ebp-0x8]", 3)]
    [InlineData("F77DE8", "idiv [ebp-0x18]", 3)]
    [InlineData("99", "cdq", 1)]
    [InlineData("50", "push eax", 1)]
    [InlineData("5F", "pop edi", 1)]
    [InlineData("C20800", "ret 8", 3)]
    [InlineData("C3", "ret", 1)]
    [InlineData("E9FBFFFFFF", "jmp 0x0", 5)]
    [InlineData("0F84F7FFFFFF", "je 0xFFFFFFFD", 6)]
    [InlineData("0F8E08000000", "jle 0xE", 6)]
    public void Decodes_compiler_forms(string hex, string expected, int size)
    {
        var ins = X86Decoder.Decode(Convert.FromHexString(hex), 0);
        Assert.NotEqual(Op.Invalid, ins.Op);
        Assert.Equal(size, ins.Size);
        Assert.Equal(expected, X86Decoder.Format(ins));
    }

    [Theory]
    [InlineData("D9E8")]       // fld1
    [InlineData("8B0424")]     // SIB addressing
    [InlineData("1501000000")] // adc eax, imm32
    [InlineData("8DC0")]       // lea with a register operand
    [InlineData("F7C8")]       // F7 /1
    [InlineData("B801")]       // truncated imm32
    [InlineData("CC")]         // int3
    public void Rejects_bytes_outside_the_subset(string hex)
    {
        var ins = X86Decoder.Decode(Convert.FromHexString(hex), 0);
        Assert.Equal(Op.Invalid, ins.Op);
        Assert.Equal(1, ins.Size);
    }

    [Fact]
    public void Program_links_imports_strings_and_branches()
    {
        var asm = new EcoAssembler();
        asm.States.Add(0);
        asm.Prologue().MovEaxString("hello").PushEax().CallNative(9).Jmp("end").Label("end").MovEax(20).Epilogue();
        var file = asm.Parse();
        var program = file.Program;
        Assert.Empty(program.Problems);
        Assert.Contains(program.Instructions, i => i.Op == Op.CallNative && i.NativeId == 9);
        Assert.Contains(program.Instructions, i => i.Op == Op.MovRegImm && i.ImmIsString);
        var jmp = program.Instructions.Single(i => i.Op == Op.Jmp);
        Assert.Equal(program.IndexOf(jmp.TargetOffset), jmp.Target);
        Assert.Equal(0, program.EntryArgumentCount(0));
    }

    [Fact]
    public void Parse_rejects_bad_header()
    {
        Assert.Throws<EcoFormatException>(() => EcoFile.Parse("ECX\0"u8.ToArray()));
        var asm = new EcoAssembler();
        var data = asm.Build();
        data[4] = 2; // version
        Assert.Throws<EcoFormatException>(() => EcoFile.Parse(data));
        Assert.Throws<EcoFormatException>(() => EcoFile.Parse(asm.Build().Concat(new byte[] { 0 }).ToArray()));
    }

    [Fact]
    public void Command_button_descriptor_is_parsed()
    {
        var asm = new EcoAssembler { Commands = new (int, int)[125], Events = new int[9] };
        var desc = asm.String("\0\0\0\0Desc") - 0; // ref points 4 bytes before the text
        var label = asm.String("\0\0\0\0Label");
        var d = asm.RoBytes(Words(0, 0, 21, 3, desc, label));
        asm.States.Add(0);
        asm.Prologue().MovEax(20).Epilogue();
        var cmd = asm.Position;
        asm.Prologue().MovEax(1).Epilogue(3);
        asm.Commands[7] = (cmd, d);
        var file = asm.Parse(resourceType: 2);
        Assert.Equal(SlotLayout.Unit, file.Layout);
        Assert.Equal(7, file.CommandSlot("Move"));
        var b = file.GetCommandButton(7)!;
        Assert.Equal(21, b.Priority);
        Assert.True(b.Hotkey);
        Assert.True(b.Hidden);
        Assert.Equal("Desc", b.Description);
        Assert.Equal(["Label"], b.Labels);
    }

    private static byte[] Words(params int[] words) => words.SelectMany(BitConverter.GetBytes).ToArray();

    [Fact]
    public void Native_table_is_consistent()
    {
        var all = NativeFunctions.All;
        Assert.Equal(484, all.Count);
        Assert.Equal(364, all.Count(f => f.Confidence == NativeConfidence.Verified));
        Assert.Equal(120, all.Count(f => f.Confidence == NativeConfidence.Inferred)); // 1225 SetPriceDivider from the executable's registration
        Assert.Equal(12, all.Count(f => f.Form == NativeForm.Helper));
        var create = NativeFunctions.Get(374)!;
        Assert.Equal("CreateGamePlayer", create.Name);
        Assert.Equal(4, create.StackArgumentCount);
        Assert.False(create.HasThis);
        var move = NativeFunctions.Get(72)!;
        Assert.Equal("CallMoveToPoint", move.Name);
        Assert.Equal(4, move.StackArgumentCount);
        Assert.True(move.HasThis);
        Assert.Equal(NativeHelperKind.AddRef, NativeFunctions.Get(478)!.HelperKind);
        Assert.Equal("player", NativeFunctions.Get(478)!.HelperType);
        Assert.Equal("string", NativeFunctions.Get(443)!.ReturnType);
    }
}
