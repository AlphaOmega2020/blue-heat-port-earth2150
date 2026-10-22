using System.Buffers.Binary;
using System.Text;

namespace Earth2150.Scripting;

/// <summary>A variable slot of the instance data block and its EarthC type, as reported by the compiler's serialize slot.</summary>
public readonly record struct ScriptMemberInfo(int Offset, string Type);

/// <summary>
/// One running script (one per unit, platoon, computer player, mission or campaign), executing the original
/// x86 code of an <see cref="EcoFile"/> in an isolated 32-bit address space:
/// <list type="bullet">
/// <item><c>0x00010000</c>: data block = 12-byte header (owner handle, state countdown, program cookie) + variables.
/// <c>esi</c> points at the variables (<c>[esi+0]</c> state, <c>[esi+4]</c> loop budget, <c>[esi+8..]</c> members).</item>
/// <item><c>0x00100000</c>: stack (grows down from the top).</item>
/// <item><c>0x00300000</c>: string arena for strings returned by natives (reset per top-level invocation).</item>
/// <item><c>0x40000000</c>: read-only data (string literals); string relocations point here.</item>
/// </list>
/// Object references are opaque host handles; no host pointer ever enters script memory. Not thread-safe:
/// drive each instance from one thread (re-entrant calls from natives on the same thread are fine).
/// </summary>
public sealed class ScriptInstance
{
    public const uint DataBase = 0x0001_0000;
    public const uint StackBase = 0x0010_0000;
    public const uint ArenaBase = 0x0030_0000;
    public const uint ReadOnlyBase = 0x4000_0000;
    /// <summary>Bytes before the variables: owner handle (-12), countdown (-8), program cookie (-4).</summary>
    public const int HeaderSize = 12;

    private const uint ReturnTag = 0x7000_0000;
    private const uint ReturnSentinel = 0x7FFF_FFFF;
    private const int MaxStringLength = 8192;
    private const int Eax = 0, Ecx = 1, Edx = 2, Esp = 4, Edi = 7;

    private readonly EcoProgram _program;
    private readonly byte[] _data;
    private readonly byte[] _stack;
    private readonly byte[] _arena;
    private readonly byte[] _ro;
    private readonly uint[] _r = new uint[8];
    private bool _zf, _sf, _cf, _of;
    private int _arenaUsed;
    private int _depth;
    private long _steps;
    private int _curOffset = -1;
    private Action<string, int>? _serializer;

    public EcoFile File { get; }
    public IScriptHost Host { get; }
    public ScriptOptions Options { get; }
    /// <summary>Total instructions executed by this instance.</summary>
    public long InstructionsExecuted { get; private set; }
    /// <summary>Divide errors that were absorbed because of <see cref="DivideErrorBehavior.ReturnZero"/>.</summary>
    public int DivideErrors { get; private set; }
    /// <summary>Free-form host data (e.g. the owning entity).</summary>
    public object? Tag { get; set; }

    private ScriptInstance(EcoFile file, IScriptHost host, int ownerHandle, ScriptOptions options)
    {
        File = file;
        Host = host;
        Options = options;
        _program = file.Program;
        _ro = file.ReadOnlyData;
        _data = new byte[HeaderSize + file.DataSize];
        _stack = new byte[Math.Max(1024, options.StackSize & ~3)];
        _arena = new byte[Math.Max(256, options.StringArenaSize)];
        WriteData(0, ownerHandle);
        WriteData(8, file.GetHashCode());
        LoopBudget = options.LoopBudget;
        _r[Esp] = StackBase + (uint)_stack.Length;
    }

    /// <summary>Creates an instance in its initial state (state 0, countdown 0). Call <see cref="Initialize"/> next for unit and mission scripts.</summary>
    public static ScriptInstance Create(EcoFile file, IScriptHost host, int ownerHandle, ScriptOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(host);
        return new ScriptInstance(file, host, ownerHandle, options ?? ScriptOptions.Default);
    }

    // ------------------------------------------------------------------------------------------------ state

    /// <summary>Host handle of the owner object; passed as <c>this</c> to the script's own method calls.</summary>
    public int OwnerHandle => ReadData(0);

    /// <summary>Ticks left before the current state runs again (<c>[esi-8]</c>).</summary>
    public int Countdown
    {
        get => ReadData(4);
        set => WriteData(4, value);
    }

    /// <summary>Current state index (<c>[esi+0]</c>); index into <see cref="EcoFile.States"/>.</summary>
    public int State
    {
        get => GetVariable(0);
        set => SetVariable(0, value);
    }

    /// <summary>Loop budget (<c>[esi+4]</c>): iterations allowed per loop-containing function invocation.</summary>
    public int LoopBudget
    {
        get => GetVariable(4);
        set => SetVariable(4, value);
    }

    /// <summary>Reads a variable by its offset from <c>esi</c> (0 = state, 4 = loop budget, 8.. = members).</summary>
    public int GetVariable(int offset) => ReadData(HeaderSize + CheckVar(offset));

    public void SetVariable(int offset, int value) => WriteData(HeaderSize + CheckVar(offset), value);

    private int CheckVar(int offset) =>
        offset >= 0 && offset % 4 == 0 && offset + 4 <= File.DataSize
            ? offset
            : throw new ArgumentOutOfRangeException(nameof(offset), $"variable offset {offset} outside 0..{File.DataSize - 4}");

    private int ReadData(int o) => BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(o));

    private void WriteData(int o, int v) => BinaryPrimitives.WriteInt32LittleEndian(_data.AsSpan(o), v);

    // ------------------------------------------------------------------------------------------------ scheduling

    /// <summary>
    /// One game tick (20 per second at normal speed), as the engine does it: if the countdown is positive it is
    /// decremented; otherwise the current state function runs and its return value becomes the new countdown.
    /// A state returning d therefore runs again after d+1 ticks.
    /// </summary>
    public void Tick()
    {
        var c = Countdown;
        if (c > 0)
        {
            Countdown = c - 1;
            return;
        }

        var s = State;
        if ((uint)s >= (uint)File.States.Count)
            return; // the engine skips a state without code
        Countdown = Invoke(File.States[s], [], $"state {s}");
    }

    /// <summary>Runs state function <paramref name="index"/> immediately and stores its result as the countdown.</summary>
    public int RunState(int index)
    {
        if ((uint)index >= (uint)File.States.Count)
            throw Fault(ScriptFaultKind.InvalidCall, -1, $"state {index} does not exist ({File.States.Count} states)");
        var delay = Invoke(File.States[index], [], $"state {index}");
        Countdown = delay;
        return delay;
    }

    public bool HasCommand(int slot) => (uint)slot < (uint)File.Commands.Count && File.Commands[slot].IsImplemented;

    public bool HasEvent(int slot) => (uint)slot < (uint)File.Events.Count && File.Events[slot] != 0;

    /// <summary>Number of arguments the command in <paramref name="slot"/> expects, or -1 if not implemented.</summary>
    public int CommandArgumentCount(int slot) => HasCommand(slot) ? _program.EntryArgumentCount(File.Commands[slot].CodeOffset) : -1;

    /// <summary>Number of arguments the event handler in <paramref name="slot"/> expects, or -1 if not implemented.</summary>
    public int EventArgumentCount(int slot) => HasEvent(slot) ? _program.EntryArgumentCount(File.Events[slot]) : -1;

    /// <summary>Runs a command (order or UI button). Returns the script's result, or null if the slot is not implemented.</summary>
    public int? ExecuteCommand(int slot, params int[] args) =>
        HasCommand(slot) ? Invoke(File.Commands[slot].CodeOffset, args, $"command slot {slot}") : null;

    /// <summary>Runs a command by name (see <see cref="ScriptSlots"/>).</summary>
    public int? ExecuteCommand(string name, params int[] args) => ExecuteCommand(Slot(File.CommandSlot(name), name), args);

    /// <summary>Raises an event. Returns the handler's result (usually true/false), or null if the script does not handle it.</summary>
    public int? RaiseEvent(int slot, params int[] args) =>
        HasEvent(slot) ? Invoke(File.Events[slot], args, $"event slot {slot}") : null;

    public int? RaiseEvent(string name, params int[] args) => RaiseEvent(Slot(File.EventSlot(name), name), args);

    /// <summary>Runs the <c>Initialize</c> command if the script has one (unit, platoon and mission scripts).</summary>
    public int? Initialize()
    {
        var slot = ScriptSlots.InitializeSlot(File.Layout);
        return slot >= 0 ? ExecuteCommand(slot) : null;
    }

    /// <summary>Runs the <c>Uninitialize</c> command if present (before death, script change, entering a transporter).</summary>
    public int? Uninitialize()
    {
        var slot = ScriptSlots.UninitializeSlot(File.Layout);
        return slot >= 0 ? ExecuteCommand(slot) : null;
    }

    /// <summary>Runs the compiler-generated slot 0, which releases every object reference held in members.</summary>
    public void ReleaseReferences() => ExecuteCommand(ScriptSlots.ReleaseReferencesSlot);

    /// <summary>Lists every variable slot with its type by running the compiler-generated serialize slot (slot 1).</summary>
    public IReadOnlyList<ScriptMemberInfo> DescribeMembers()
    {
        var list = new List<ScriptMemberInfo>();
        if (!HasCommand(ScriptSlots.SerializeSlot))
            return list;
        _serializer = (type, offset) => list.Add(new ScriptMemberInfo(offset, type));
        try
        {
            Invoke(File.Commands[ScriptSlots.SerializeSlot].CodeOffset, [], "serialize slot");
        }
        finally
        {
            _serializer = null;
        }

        return list;
    }

    /// <summary>Snapshot of the countdown and all variables (object handles are stored as-is).</summary>
    public byte[] SaveState()
    {
        var result = new byte[4 + File.DataSize];
        _data.AsSpan(4, 4).CopyTo(result);
        _data.AsSpan(HeaderSize).CopyTo(result.AsSpan(4));
        return result;
    }

    public void LoadState(ReadOnlySpan<byte> state)
    {
        if (state.Length != 4 + File.DataSize)
            throw new ArgumentException($"state is {state.Length} bytes, expected {4 + File.DataSize}", nameof(state));
        state[..4].CopyTo(_data.AsSpan(4));
        state[4..].CopyTo(_data.AsSpan(HeaderSize));
    }

    private int Slot(int slot, string name) =>
        slot >= 0 ? slot : throw Fault(ScriptFaultKind.InvalidCall, -1, $"'{name}' is not a slot of a {File.Layout} script");

    // ------------------------------------------------------------------------------------------------ memory API

    /// <summary>Reads a 32-bit value from script memory (faults on unmapped addresses).</summary>
    public int ReadInt32(int address) => (int)Read32((uint)address);

    /// <summary>Writes a 32-bit value to script memory (data block, stack or string arena).</summary>
    public void WriteInt32(int address, int value) => Write32((uint)address, (uint)value);

    /// <summary>Reads a NUL-terminated string from script memory.</summary>
    public string ReadString(int address) =>
        TryReadString(address, out var s) ? s : throw Fault(ScriptFaultKind.MemoryViolation, _curOffset, $"no string at 0x{(uint)address:X8}");

    /// <summary>Reads a NUL-terminated string if <paramref name="address"/> points into mapped memory.</summary>
    public bool TryReadString(int address, out string value)
    {
        value = string.Empty;
        if (!Region((uint)address, out var mem, out var o))
            return false;
        var end = Array.IndexOf(mem, (byte)0, o, Math.Min(MaxStringLength, mem.Length - o));
        if (end < 0)
            return false;
        value = Encoding.Latin1.GetString(mem, o, end - o);
        return true;
    }

    /// <summary>Copies a string into the arena and returns its script address (valid until the top-level invocation ends).</summary>
    public int AllocString(string value)
    {
        var bytes = Encoding.Latin1.GetBytes(value);
        var size = (bytes.Length + 1 + 3) & ~3;
        if (_arenaUsed + size > _arena.Length)
            throw Fault(ScriptFaultKind.InvalidCall, _curOffset, "string arena exhausted");
        var addr = ArenaBase + (uint)_arenaUsed;
        bytes.CopyTo(_arena, _arenaUsed);
        _arena[_arenaUsed + bytes.Length] = 0;
        _arenaUsed += size;
        return (int)addr;
    }

    private bool Region(uint addr, out byte[] mem, out int offset)
    {
        uint o;
        if ((o = addr - StackBase) < (uint)_stack.Length)
            mem = _stack;
        else if ((o = addr - DataBase) < (uint)_data.Length)
            mem = _data;
        else if ((o = addr - ReadOnlyBase) < (uint)_ro.Length)
            mem = _ro;
        else if ((o = addr - ArenaBase) < (uint)_arena.Length)
            mem = _arena;
        else
        {
            mem = [];
            offset = 0;
            return false;
        }

        offset = (int)o;
        return true;
    }

    private uint Read32(uint addr)
    {
        if (!Region(addr, out var mem, out var o) || o > mem.Length - 4)
            throw Fault(ScriptFaultKind.MemoryViolation, _curOffset, $"read of unmapped address 0x{addr:X8}");
        return BinaryPrimitives.ReadUInt32LittleEndian(mem.AsSpan(o));
    }

    private void Write32(uint addr, uint value)
    {
        if (!Region(addr, out var mem, out var o) || o > mem.Length - 4 || ReferenceEquals(mem, _ro))
            throw Fault(ScriptFaultKind.MemoryViolation, _curOffset, $"write to {(ReferenceEquals(mem, _ro) ? "read-only" : "unmapped")} address 0x{addr:X8}");
        BinaryPrimitives.WriteUInt32LittleEndian(mem.AsSpan(o), value);
    }

    // ------------------------------------------------------------------------------------------------ interpreter

    private ScriptFaultException Fault(ScriptFaultKind kind, int codeOffset, string detail) =>
        new(kind, File.Name, codeOffset, codeOffset >= 0 ? _program.BytesAt(codeOffset) : string.Empty, detail);

    /// <summary>Calls an entry point with the engine's convention: args right-to-left, data pointer, return address.</summary>
    private int Invoke(int codeOffset, ReadOnlySpan<int> args, string what)
    {
        var idx = _program.IndexOf(codeOffset);
        if (idx < 0)
            throw Fault(ScriptFaultKind.BadBranchTarget, -1, $"{what}: entry 0x{codeOffset:X} is not an instruction boundary");
        var expected = _program.EntryArgumentCount(codeOffset);
        if (expected >= 0 && expected != args.Length)
            throw Fault(ScriptFaultKind.InvalidCall, -1, $"{what} takes {expected} argument(s), {args.Length} given");

        Span<uint> saved = stackalloc uint[8];
        _r.CopyTo(saved);
        bool zf = _zf, sf = _sf, cf = _cf, of = _of;
        var savedOffset = _curOffset;
        var top = _depth == 0;
        if (top)
        {
            _arenaUsed = 0;
            _steps = 0;
        }

        _depth++;
        try
        {
            var esp0 = _r[Esp];
            for (var k = args.Length - 1; k >= 0; k--)
                Push((uint)args[k]);
            Push(DataBase + HeaderSize);
            Push(ReturnSentinel);
            if (Options.LoadLoopBudgetOnEntry)
                _r[Edi] = (uint)LoopBudget;
            var result = Run(idx);
            if (_r[Esp] != esp0)
                throw Fault(ScriptFaultKind.StackImbalance, codeOffset,
                    $"{what}: esp is 0x{_r[Esp]:X8} after return, expected 0x{esp0:X8}");
            return result;
        }
        finally
        {
            _depth--;
            saved.CopyTo(_r);
            (_zf, _sf, _cf, _of) = (zf, sf, cf, of);
            _curOffset = savedOffset;
        }
    }

    private void Push(uint value)
    {
        var esp = _r[Esp] - 4;
        if (esp < StackBase || esp - StackBase > (uint)_stack.Length - 4)
            throw Fault(ScriptFaultKind.StackOverflow, _curOffset, $"stack pointer 0x{esp:X8} outside the stack");
        BinaryPrimitives.WriteUInt32LittleEndian(_stack.AsSpan((int)(esp - StackBase)), value);
        _r[Esp] = esp;
    }

    private uint Pop()
    {
        var v = Read32(_r[Esp]);
        _r[Esp] += 4;
        return v;
    }

    private uint Ea(in Instruction i) => i.Base == Reg.None ? (uint)i.Disp : _r[(int)i.Base] + (uint)i.Disp;

    private uint ReadRm(in Instruction i) => i.RmIsMemory ? Read32(Ea(i)) : _r[(int)i.Rm];

    private void WriteRm(in Instruction i, uint value)
    {
        if (i.RmIsMemory)
            Write32(Ea(i), value);
        else
            _r[(int)i.Rm] = value;
    }

    private void SetZs(uint r)
    {
        _zf = r == 0;
        _sf = (int)r < 0;
    }

    private uint Alu(AluOp op, uint a, uint b)
    {
        uint r;
        switch (op)
        {
            case AluOp.Add:
                r = a + b;
                _cf = r < a;
                _of = ((a ^ r) & (b ^ r)) >> 31 != 0;
                break;
            case AluOp.Sub:
            case AluOp.Cmp:
                r = a - b;
                _cf = a < b;
                _of = ((a ^ b) & (a ^ r)) >> 31 != 0;
                break;
            case AluOp.And:
                r = a & b;
                _cf = _of = false;
                break;
            case AluOp.Or:
                r = a | b;
                _cf = _of = false;
                break;
            case AluOp.Xor:
                r = a ^ b;
                _cf = _of = false;
                break;
            default:
                throw Fault(ScriptFaultKind.UnknownInstruction, _curOffset, $"ALU operation {op} is not supported");
        }

        SetZs(r);
        return r;
    }

    private bool Condition(Cond c) => c switch
    {
        Cond.O => _of,
        Cond.NO => !_of,
        Cond.B => _cf,
        Cond.AE => !_cf,
        Cond.E => _zf,
        Cond.NE => !_zf,
        Cond.BE => _cf || _zf,
        Cond.A => !_cf && !_zf,
        Cond.S => _sf,
        Cond.NS => !_sf,
        Cond.L => _sf != _of,
        Cond.GE => _sf == _of,
        Cond.LE => _zf || _sf != _of,
        Cond.G => !_zf && _sf == _of,
        _ => throw Fault(ScriptFaultKind.UnknownInstruction, _curOffset, $"parity condition {c} is not supported"),
    };

    private int Run(int ip)
    {
        var code = _program.Instructions;
        var coverage = Options.Coverage;
        var limit = Options.InstructionLimit;
        while (true)
        {
            if ((uint)ip >= (uint)code.Length)
                throw Fault(ScriptFaultKind.BadBranchTarget, _curOffset, "execution ran past the end of the code");
            ref readonly var i = ref code[ip];
            _curOffset = i.Offset;
            if (++_steps > limit)
                throw Fault(ScriptFaultKind.InstructionLimit, i.Offset, $"more than {limit} instructions in one invocation");
            InstructionsExecuted++;
            coverage?.Form(i.Form);

            switch (i.Op)
            {
                case Op.MovRegImm:
                    _r[(int)i.R] = i.ImmIsString ? ReadOnlyBase + (uint)i.Imm : (uint)i.Imm;
                    break;
                case Op.MovRegRm:
                    _r[(int)i.R] = ReadRm(i);
                    break;
                case Op.MovRmReg:
                    WriteRm(i, _r[(int)i.R]);
                    break;
                case Op.Lea:
                    _r[(int)i.R] = Ea(i);
                    break;
                case Op.Push:
                    Push(_r[(int)i.R]);
                    break;
                case Op.Pop:
                {
                    var v = Pop();
                    _r[(int)i.R] = v;
                    break;
                }
                case Op.AluRmImm:
                {
                    var op = (AluOp)i.Sub;
                    var r = Alu(op, ReadRm(i), (uint)i.Imm);
                    if (op != AluOp.Cmp)
                        WriteRm(i, r);
                    break;
                }
                case Op.AluRegRm:
                {
                    var op = (AluOp)i.Sub;
                    var r = Alu(op, _r[(int)i.R], ReadRm(i));
                    if (op != AluOp.Cmp)
                        _r[(int)i.R] = r;
                    break;
                }
                case Op.AluRmReg:
                {
                    var op = (AluOp)i.Sub;
                    var r = Alu(op, ReadRm(i), _r[(int)i.R]);
                    if (op != AluOp.Cmp)
                        WriteRm(i, r);
                    break;
                }
                case Op.TestRmReg:
                    Alu(AluOp.And, ReadRm(i), _r[(int)i.R]);
                    break;
                case Op.Inc:
                case Op.Dec:
                {
                    var a = _r[(int)i.R];
                    var cf = _cf;
                    _r[(int)i.R] = Alu(i.Op == Op.Inc ? AluOp.Add : AluOp.Sub, a, 1);
                    _cf = cf;
                    break;
                }
                case Op.Group3:
                    Group3(i);
                    break;
                case Op.Cdq:
                    _r[Edx] = (_r[Eax] & 0x8000_0000) != 0 ? 0xFFFF_FFFFu : 0;
                    break;
                case Op.CallNative:
                    CallNative(i);
                    break;
                case Op.CallLocal:
                    if (i.Target < 0)
                        throw Fault(ScriptFaultKind.BadBranchTarget, i.Offset, $"call target 0x{i.TargetOffset:X} is not an instruction");
                    Push(ReturnTag | (uint)(ip + 1));
                    ip = i.Target;
                    continue;
                case Op.Jmp:
                    if (i.Target < 0)
                        throw Fault(ScriptFaultKind.BadBranchTarget, i.Offset, $"jump target 0x{i.TargetOffset:X} is not an instruction");
                    ip = i.Target;
                    continue;
                case Op.Jcc:
                    if (Condition((Cond)i.Sub))
                    {
                        if (i.Target < 0)
                            throw Fault(ScriptFaultKind.BadBranchTarget, i.Offset, $"jump target 0x{i.TargetOffset:X} is not an instruction");
                        ip = i.Target;
                        continue;
                    }

                    break;
                case Op.Ret:
                {
                    var ra = Pop();
                    _r[Esp] += (uint)i.Imm;
                    if (ra == ReturnSentinel)
                        return (int)_r[Eax];
                    if ((ra & 0xF000_0000) != ReturnTag)
                        throw Fault(ScriptFaultKind.CorruptReturnAddress, i.Offset, $"ret popped 0x{ra:X8}");
                    ip = (int)(ra & 0x0FFF_FFFF);
                    continue;
                }
                case Op.Nop:
                    break;
                default:
                    throw Fault(ScriptFaultKind.UnknownInstruction, i.Offset, "instruction not supported by the EarthC subset");
            }

            ip++;
        }
    }

    private void Group3(in Instruction i)
    {
        var src = ReadRm(i);
        switch ((Group3Op)i.Sub)
        {
            case Group3Op.Test:
                Alu(AluOp.And, src, (uint)i.Imm);
                return;
            case Group3Op.Not:
                WriteRm(i, ~src);
                return;
            case Group3Op.Neg:
            {
                var r = 0u - src;
                _cf = src != 0;
                _of = src == 0x8000_0000;
                SetZs(r);
                WriteRm(i, r);
                return;
            }
            case Group3Op.Mul:
            {
                var p = (ulong)_r[Eax] * src;
                _r[Eax] = (uint)p;
                _r[Edx] = (uint)(p >> 32);
                _cf = _of = _r[Edx] != 0;
                return;
            }
            case Group3Op.IMul:
            {
                var p = (long)(int)_r[Eax] * (int)src;
                _r[Eax] = (uint)p;
                _r[Edx] = (uint)((ulong)p >> 32);
                _cf = _of = p != (int)p;
                return;
            }
            case Group3Op.Div:
            {
                var n = ((ulong)_r[Edx] << 32) | _r[Eax];
                if (src == 0 || n / src > uint.MaxValue)
                {
                    DivideError(i, $"unsigned divide 0x{n:X} / {src}");
                    return;
                }

                _r[Eax] = (uint)(n / src);
                _r[Edx] = (uint)(n % src);
                return;
            }
            case Group3Op.IDiv:
            {
                var n = (long)(((ulong)_r[Edx] << 32) | _r[Eax]);
                var d = (long)(int)src;
                if (d == 0 || (n == long.MinValue && d == -1) || n / d is < int.MinValue or > int.MaxValue)
                {
                    DivideError(i, $"signed divide {n} / {d}");
                    return;
                }

                _r[Eax] = (uint)(int)(n / d);
                _r[Edx] = (uint)(int)(n % d);
                return;
            }
            default:
                throw Fault(ScriptFaultKind.UnknownInstruction, i.Offset, $"group-3 operation {i.Sub} is not supported");
        }
    }

    private void DivideError(in Instruction i, string detail)
    {
        if (Options.DivideError == DivideErrorBehavior.Fault)
            throw Fault(ScriptFaultKind.DivideError, i.Offset, detail);
        DivideErrors++;
        _r[Eax] = 0;
        _r[Edx] = 0;
    }

    private void CallNative(in Instruction i)
    {
        if (!NativeFunctions.TryGet(i.NativeId, out var f))
            throw Fault(ScriptFaultKind.UnknownNative, i.Offset, $"native id {i.NativeId} has no known arity");
        var args = _r[Esp];
        Options.Coverage?.Native(f.Id);
        int result;
        if (f.Form == NativeForm.Helper)
        {
            Helper(f, args);
            result = (int)_r[Eax];
        }
        else
        {
            result = Host.CallNative(new NativeCall(this, f, args));
        }

        _r[Eax] = (uint)result;
        _r[Esp] = args + 4u * (uint)f.StackArgumentCount;
    }

    private void Helper(NativeFunction f, uint args)
    {
        var arg = (int)Read32(args);
        switch (f.HelperKind)
        {
            case NativeHelperKind.Serialize:
                _serializer?.Invoke(f.HelperType!, (int)((uint)arg - (DataBase + HeaderSize)));
                break;
            case NativeHelperKind.AddRef when arg != 0:
                Host.OnAddReference(this, f.HelperType!, arg);
                break;
            case NativeHelperKind.Release when arg != 0:
                Host.OnReleaseReference(this, f.HelperType!, arg);
                break;
        }
    }

    public override string ToString() => $"{File.Name} owner={OwnerHandle} state={State} countdown={Countdown}";
}
