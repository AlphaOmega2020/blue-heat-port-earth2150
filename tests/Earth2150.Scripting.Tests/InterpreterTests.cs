using Xunit;

namespace Earth2150.Scripting.Tests;

public class InterpreterTests
{
    private const int TraceInt = 7;        // static void TraceD(int)
    private const int TraceString = 9;     // static void TraceD(string)
    private const int CallMoveToPoint = 72; // unit method, 3 args
    private const int GetName = 443;       // player method returning string
    private const int Owner = 4242;

    private static List<int> Traced(RecordingHost host) =>
        host.Raw.Where(r => r.Id == TraceInt).Select(r => r.Args[0]).ToList();

    [Fact]
    public void State_switch_and_delay_follow_the_engine_countdown()
    {
        var asm = new EcoAssembler();
        asm.States.Add(asm.Position);
        asm.Prologue().MovEax(100).PushEax().CallNative(TraceInt)
            .MovEax(1).MovMemberEax(0).MovEax(3).Jmp("e0").MovEax(20).Label("e0").Epilogue();
        asm.States.Add(asm.Position);
        asm.Prologue().MovEax(200).PushEax().CallNative(TraceInt)
            .MovEax(1).MovMemberEax(0).MovEax(0).Jmp("e1").MovEax(20).Label("e1").Epilogue();
        var host = new RecordingHost();
        var s = ScriptInstance.Create(asm.Parse(), host, Owner);

        var ranAt = new List<(int Tick, int Value)>();
        for (var tick = 1; tick <= 8; tick++)
        {
            var before = host.Raw.Count;
            s.Tick();
            if (host.Raw.Count > before)
                ranAt.Add((tick, host.Raw[^1].Args[0]));
        }

        // state 0 on tick 1 returns 3 -> runs again 3+1 ticks later; state 1 returns 0 -> every tick
        Assert.Equal([(1, 100), (5, 200), (6, 200), (7, 200), (8, 200)], ranAt);
        Assert.Equal(1, s.State);
        Assert.Equal(200, s.LoopBudget);
        Assert.Equal(Owner, s.OwnerHandle);
    }

    [Fact]
    public void Methods_get_the_owner_as_this_and_arguments_in_declaration_order()
    {
        var asm = new EcoAssembler();
        asm.States.Add(0);
        asm.Prologue()
            .MovEax(3).PushEax().MovEax(2).PushEax().MovEax(1).PushEax().PushEbx().CallNative(CallMoveToPoint)
            .MovEaxString("hello").PushEax().CallNative(TraceString)
            .MovEax(20).Epilogue();
        var host = new RecordingHost();
        var s = ScriptInstance.Create(asm.Parse(), host, Owner);
        s.Tick();
        Assert.Equal(CallMoveToPoint, host.Raw[0].Id);
        Assert.Equal(Owner, host.Raw[0].This);
        Assert.Equal([1, 2, 3], host.Raw[0].Args);
        Assert.Equal("[4242].CallMoveToPoint(1, 2, 3)", host.Calls[0]);
        Assert.Equal("TraceD(\"hello\")", host.Calls[1]);
        Assert.Equal(20, s.Countdown);
    }

    [Fact]
    public void Native_results_land_in_eax_including_strings()
    {
        var asm = new EcoAssembler { DataSize = 12 };
        asm.States.Add(0);
        asm.Prologue()
            .MovEaxMember(8).PushEax().CallNative(GetName) // m_08.GetName() with a receiver
            .PushEax().CallNative(TraceString)
            .MovEax(20).Epilogue();
        var host = new RecordingHost();
        host.Handlers[GetName] = (in NativeCall c) => c.ReturnString($"player{c.This}");
        var s = ScriptInstance.Create(asm.Parse(), host, Owner);
        s.SetVariable(8, 555);
        s.Tick();
        Assert.Equal(555, host.Raw[0].This);
        Assert.Equal("TraceD(\"player555\")", host.Calls[1]);
    }

    private static EcoFile LoopScript()
    {
        // while (true) TraceD(1);  -- with the compiler's loop watchdog
        var asm = new EcoAssembler();
        asm.States.Add(0);
        asm.Prologue().Raw(0x57, 0x8B, 0x7E, 0x04) // push edi; mov edi,[esi+4]
            .Label("loop").Raw(0x83, 0xEF, 0x01).Je("end")
            .MovEax(1).PushEax().CallNative(TraceInt).Jmp("loop")
            .Label("end").Raw(0x5F).Epilogue();
        return asm.Parse();
    }

    [Fact]
    public void Loop_watchdog_leaves_the_function_when_the_budget_is_used_up()
    {
        var host = new RecordingHost();
        ScriptInstance.Create(LoopScript(), host, Owner).Tick();
        Assert.Equal(199, host.Raw.Count);

        var host2 = new RecordingHost();
        ScriptInstance.Create(LoopScript(), host2, Owner, new ScriptOptions { LoopBudget = 10 }).Tick();
        Assert.Equal(9, host2.Raw.Count);
    }

    [Fact]
    public void Signed_and_unsigned_arithmetic_match_x86()
    {
        var asm = new EcoAssembler();
        asm.States.Add(0);
        asm.Prologue()
            .MovEax(-7).Raw(0x99).MovEcx(2).Raw(0xF7, 0xF9)          // idiv: -3 rem -1
            .PushEax().CallNative(TraceInt).Raw(0x89, 0xD0).PushEax().CallNative(TraceInt)
            .MovEax(7).Raw(0x31, 0xD2).MovEcx(2).Raw(0xF7, 0xF1)       // div: 3
            .PushEax().CallNative(TraceInt)
            .MovEax(-1).MovEdx(2).Raw(0xF7, 0xEA)                       // imul: -2
            .PushEax().CallNative(TraceInt)
            .MovEax(int.MaxValue).AddEax(1).PushEax().CallNative(TraceInt) // wraps
            .MovEax(5).Raw(0xF7, 0xD8).PushEax().CallNative(TraceInt)  // neg
            .MovEax(20).Epilogue();
        var host = new RecordingHost();
        ScriptInstance.Create(asm.Parse(), host, Owner).Tick();
        Assert.Equal([-3, -1, 3, -2, int.MinValue, -5], Traced(host));
    }

    [Fact]
    public void Conditional_jumps_use_signed_compares()
    {
        var asm = new EcoAssembler();
        asm.States.Add(0);
        asm.Prologue()
            .MovEax(-1).CmpEax(1).Jge("skip").MovEax(1).PushEax().CallNative(TraceInt).Label("skip")
            .MovEax(5).CmpEax(5).Jne("skip2").MovEax(2).PushEax().CallNative(TraceInt).Label("skip2")
            .MovEax(0).Raw(0x21, 0xC0).Je("zero").MovEax(99).PushEax().CallNative(TraceInt).Label("zero")
            .MovEax(20).Epilogue();
        var host = new RecordingHost();
        ScriptInstance.Create(asm.Parse(), host, Owner).Tick();
        Assert.Equal([1, 2], Traced(host));
    }

    [Fact]
    public void Divide_by_zero_faults_or_returns_zero()
    {
        var asm = new EcoAssembler();
        asm.States.Add(0);
        asm.Prologue().MovEax(7).Raw(0x99).MovEcx(0).Raw(0xF7, 0xF9).PushEax().CallNative(TraceInt).MovEax(20).Epilogue();
        var file = asm.Parse("div.eco");
        var ex = Assert.Throws<ScriptFaultException>(() => ScriptInstance.Create(file, new RecordingHost(), Owner).Tick());
        Assert.Equal(ScriptFaultKind.DivideError, ex.Kind);

        var host = new RecordingHost();
        var s = ScriptInstance.Create(file, host, Owner, new ScriptOptions { DivideError = DivideErrorBehavior.ReturnZero });
        s.Tick();
        Assert.Equal([0], Traced(host));
        Assert.Equal(1, s.DivideErrors);
    }

    [Fact]
    public void Unknown_opcode_names_file_offset_and_bytes()
    {
        var asm = new EcoAssembler();
        asm.States.Add(0);
        asm.Prologue();
        var at = asm.Position;
        asm.Raw(0xD9, 0xE8).MovEax(20).Epilogue();
        var file = asm.Parse("broken.eco");
        Assert.NotEmpty(file.Program.Problems);
        var ex = Assert.Throws<ScriptFaultException>(() => ScriptInstance.Create(file, new RecordingHost(), Owner).Tick());
        Assert.Equal(ScriptFaultKind.UnknownInstruction, ex.Kind);
        Assert.Equal("broken.eco", ex.ScriptName);
        Assert.Equal(at, ex.CodeOffset);
        Assert.StartsWith("D9", ex.Bytes);
        Assert.Contains("broken.eco", ex.Message);
        Assert.Contains($"0x{at:X4}", ex.Message);
    }

    [Fact]
    public void User_functions_take_stdcall_arguments_and_inherit_registers()
    {
        var asm = new EcoAssembler();
        asm.States.Add(asm.Position);
        asm.Prologue().MovEax(5).PushEax().MovEax(7).PushEax().Call("add").PushEax().CallNative(TraceInt)
            .MovEax(20).Epilogue();
        // int add(a, b) { TraceD(owner-relative call); return a + b; }  -- ebx still holds the owner
        asm.Label("add").Raw(0x55, 0x89, 0xE5)
            .MovEax(9).PushEax().MovEax(8).PushEax().MovEax(7).PushEax().PushEbx().CallNative(CallMoveToPoint)
            .MovEaxFrame(8).Raw(0x03, 0x45, 0x0C) // add eax,[ebp+0xC]
            .Raw(0x5D, 0xC2, 0x08, 0x00);
        var host = new RecordingHost();
        ScriptInstance.Create(asm.Parse(), host, Owner).Tick();
        Assert.Equal(Owner, host.Raw[0].This);
        Assert.Equal([12], Traced(host));
    }

    private static EcoFile UnitScriptWithHandlers()
    {
        var asm = new EcoAssembler { DataSize = 12, Commands = new (int, int)[125], Events = new int[9] };
        asm.States.Add(asm.Position);
        asm.Prologue().MovEaxMember(8).PushEax().CallNative(TraceInt).MovEax(20).Epilogue();
        // event OnCannonFoundTarget(n, target): m_08 = n + target; return 1
        asm.Events[3] = asm.Position;
        asm.Prologue().MovEaxFrame(0x0C).Raw(0x03, 0x45, 0x10).MovMemberEax(8).MovEax(1).Epilogue(2);
        // command Move(x, y, z): return x
        asm.Commands[7] = (asm.Position, 0);
        asm.Prologue().MovEaxFrame(0x0C).Epilogue(3);
        // serialize slot: state, budget, m_08 as a player reference
        asm.Commands[1] = (asm.Position, 0);
        asm.Prologue().LeaEaxMember(0).PushEax().CallNative(5).LeaEaxMember(4).PushEax().CallNative(5)
            .LeaEaxMember(8).PushEax().CallNative(477).Epilogue();
        return asm.Parse("unit.eco", (int)ScriptClass.Tank);
    }

    [Fact]
    public void Events_and_commands_receive_arguments_and_return_values()
    {
        var host = new RecordingHost();
        var s = ScriptInstance.Create(UnitScriptWithHandlers(), host, Owner);
        Assert.Equal(1, s.RaiseEvent("OnCannonFoundTarget", 2, 40));
        Assert.Equal(42, s.GetVariable(8));
        Assert.Equal(2, s.EventArgumentCount(3));
        Assert.Equal(11, s.ExecuteCommand("Move", 11, 12, 13));
        Assert.Null(s.ExecuteCommand("Stop"));
        Assert.Null(s.RaiseEvent("OnHit"));
        var ex = Assert.Throws<ScriptFaultException>(() => s.ExecuteCommand("Move", 1));
        Assert.Equal(ScriptFaultKind.InvalidCall, ex.Kind);
        s.Tick();
        Assert.Equal([42], Traced(host));
    }

    [Fact]
    public void Members_save_load_and_describe()
    {
        var s = ScriptInstance.Create(UnitScriptWithHandlers(), new RecordingHost(), Owner);
        s.SetVariable(8, 123);
        s.Countdown = 9;
        var saved = s.SaveState();
        var t = ScriptInstance.Create(s.File, new RecordingHost(), Owner);
        t.LoadState(saved);
        Assert.Equal(123, t.GetVariable(8));
        Assert.Equal(9, t.Countdown);
        Assert.Equal([new ScriptMemberInfo(0, "int"), new ScriptMemberInfo(4, "int"), new ScriptMemberInfo(8, "player")], t.DescribeMembers());
    }

    [Fact]
    public void Reference_helpers_reach_the_host()
    {
        // m_08 = 77 with the compiler's AddRef/Release sequence
        var asm = new EcoAssembler { DataSize = 12 };
        asm.States.Add(0);
        asm.Prologue().MovEax(77).PushEax().PushEax().CallNative(478).MovEaxMember(8).PushEax().CallNative(479)
            .PopEax().MovMemberEax(8).MovEax(20).Epilogue();
        var host = new RecordingHost();
        var s = ScriptInstance.Create(asm.Parse(), host, Owner);
        s.SetVariable(8, 5);
        s.Tick();
        Assert.Equal(77, s.GetVariable(8));
        Assert.Equal([("player", 77)], host.AddRefs);
        Assert.Equal([("player", 5)], host.Releases);
        Assert.Empty(host.Raw); // helpers never reach CallNative
    }

    [Fact]
    public void Natives_may_reenter_the_same_instance()
    {
        var asm = new EcoAssembler { DataSize = 12, Commands = new (int, int)[125], Events = new int[9] };
        asm.States.Add(asm.Position);
        // push 1234 (kept on the stack across the native), call native, then trace m_08 and the saved value
        asm.Prologue().MovEax(1234).PushEax().PushEbx().CallNative(14 /* InPlatoon */)
            .MovEaxMember(8).PushEax().CallNative(TraceInt).PopEax().PushEax().CallNative(TraceInt)
            .MovEax(20).Epilogue();
        asm.Events[0] = asm.Position; // OnHit: m_08 = 5
        asm.Prologue().MovEax(5).MovMemberEax(8).MovEax(1).Epilogue();
        var host = new RecordingHost();
        host.Handlers[14] = (in NativeCall c) => c.Instance.RaiseEvent("OnHit")!.Value;
        var s = ScriptInstance.Create(asm.Parse(resourceType: 2), host, Owner);
        s.Tick();
        Assert.Equal([5, 1234], Traced(host));
    }

    [Fact]
    public void Corrupted_stack_is_reported()
    {
        var asm = new EcoAssembler();
        asm.States.Add(0);
        asm.Prologue().PushEax().MovEax(20).Epilogue(); // leaves an extra value on the stack
        var ex = Assert.Throws<ScriptFaultException>(() => ScriptInstance.Create(asm.Parse(), new RecordingHost(), Owner).Tick());
        Assert.Equal(ScriptFaultKind.CorruptReturnAddress, ex.Kind);
    }

    [Fact]
    public void Unknown_native_faults()
    {
        var asm = new EcoAssembler();
        asm.States.Add(0);
        asm.Prologue().CallNative(1999).MovEax(20).Epilogue();
        var file = asm.Parse();
        Assert.Contains(file.Program.Problems, p => p.Contains("1999"));
        var ex = Assert.Throws<ScriptFaultException>(() => ScriptInstance.Create(file, new RecordingHost(), Owner).Tick());
        Assert.Equal(ScriptFaultKind.UnknownNative, ex.Kind);
    }

    [Fact]
    public void Delegate_host_dispatches_by_name()
    {
        var asm = new EcoAssembler();
        asm.States.Add(0);
        asm.Prologue().MovEax(3).PushEax().CallNative(TraceInt).MovEaxString("x").PushEax().CallNative(TraceString)
            .MovEax(20).Epilogue();
        var seen = new List<string>();
        var host = new DelegateScriptHost()
            .Register("TraceD", (in NativeCall c) =>
            {
                seen.Add(c.Function.Parameters[0].IsString ? c.GetString(0) : c.Arg(0).ToString());
                return 0;
            });
        ScriptInstance.Create(asm.Parse(), host, Owner).Tick();
        Assert.Equal(["3", "x"], seen);

        var strict = new DelegateScriptHost();
        Assert.Throws<NotSupportedException>(() => ScriptInstance.Create(asm.Parse(), strict, Owner).Tick());
    }
}
