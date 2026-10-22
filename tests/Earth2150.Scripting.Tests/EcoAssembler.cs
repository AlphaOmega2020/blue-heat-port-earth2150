using System.Buffers.Binary;
using System.Text;

namespace Earth2150.Scripting.Tests;

/// <summary>Tiny assembler for hand-written test scripts, emitting exactly the encodings the EarthC compiler uses.</summary>
internal sealed class EcoAssembler
{
    private readonly List<byte> _code = [];
    private readonly Dictionary<string, int> _labels = [];
    private readonly List<(int Pos, string Label)> _fixups = [];
    private readonly List<byte> _ro = [0];
    private readonly List<int> _strRel = [];
    private readonly List<(int Site, int Id)> _imports = [];

    public int DataSize { get; set; } = 8;
    public List<int> States { get; } = [];
    public (int Code, int Descriptor)[] Commands { get; set; } = new (int, int)[3];
    public int[] Events { get; set; } = [];

    public int Position => _code.Count;

    public EcoAssembler Raw(params byte[] bytes)
    {
        _code.AddRange(bytes);
        return this;
    }

    private EcoAssembler Raw32(int v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, v);
        _code.AddRange(b.ToArray());
        return this;
    }

    public EcoAssembler Label(string name)
    {
        _labels[name] = _code.Count;
        return this;
    }

    /// <summary>Adds a NUL-terminated string to the read-only data and returns its offset.</summary>
    public int String(string s)
    {
        var off = _ro.Count;
        _ro.AddRange(Encoding.Latin1.GetBytes(s));
        _ro.Add(0);
        return off;
    }

    /// <summary>Appends raw bytes to the read-only data and returns their offset.</summary>
    public int RoBytes(byte[] bytes)
    {
        var off = _ro.Count;
        _ro.AddRange(bytes);
        return off;
    }

    // entry-point prologue / epilogue exactly as emitted by EarthC
    public EcoAssembler Prologue(int locals = 0)
    {
        Raw(0x55, 0x89, 0xE5);
        if (locals > 0)
            Raw(0x83, 0xEC, (byte)(4 * locals));
        return Raw(0x56, 0x53, 0x51, 0x8B, 0x75, 0x08, 0x8B, 0x5E, 0xF4);
    }

    public EcoAssembler Epilogue(int args = 0, bool locals = false)
    {
        Raw(0x59, 0x5B, 0x5E);
        if (locals)
            Raw(0x89, 0xEC);
        return Raw(0x5D, 0xC2, (byte)(4 + 4 * args), 0x00);
    }

    public EcoAssembler MovEax(int imm) => Raw(0xB8).Raw32(imm);
    public EcoAssembler MovEcx(int imm) => Raw(0xB9).Raw32(imm);
    public EcoAssembler MovEdx(int imm) => Raw(0xBA).Raw32(imm);

    public EcoAssembler MovEaxString(string s)
    {
        var off = String(s);
        _strRel.Add(_code.Count + 1);
        return MovEax(off);
    }

    public EcoAssembler PushEax() => Raw(0x50);
    public EcoAssembler PushEbx() => Raw(0x53);
    public EcoAssembler PopEax() => Raw(0x58);
    public EcoAssembler MovMemberEax(int disp) => disp == 0 ? Raw(0x89, 0x06) : Raw(0x89, 0x46, (byte)disp);
    public EcoAssembler MovEaxMember(int disp) => disp == 0 ? Raw(0x8B, 0x06) : Raw(0x8B, 0x46, (byte)disp);
    public EcoAssembler MovEaxFrame(int disp) => Raw(0x8B, 0x45, (byte)(sbyte)disp);
    public EcoAssembler MovFrameEax(int disp) => Raw(0x89, 0x45, (byte)(sbyte)disp);
    public EcoAssembler LeaEaxMember(int disp) => disp == 0 ? Raw(0x8D, 0x06) : Raw(0x8D, 0x46, (byte)disp);
    public EcoAssembler CmpEax(int imm) => Raw(0x3D).Raw32(imm);
    public EcoAssembler AddEax(int imm) => Raw(0x05).Raw32(imm);

    public EcoAssembler CallNative(int id)
    {
        _imports.Add((_code.Count + 1, id));
        return Raw(0xE8).Raw32(0);
    }

    private EcoAssembler Branch(byte[] opcode, string label)
    {
        Raw(opcode);
        _fixups.Add((_code.Count, label));
        return Raw32(0);
    }

    public EcoAssembler Call(string label) => Branch([0xE8], label);
    public EcoAssembler Jmp(string label) => Branch([0xE9], label);
    public EcoAssembler Je(string label) => Branch([0x0F, 0x84], label);
    public EcoAssembler Jne(string label) => Branch([0x0F, 0x85], label);
    public EcoAssembler Jge(string label) => Branch([0x0F, 0x8D], label);

    /// <summary>Builds the .eco image.</summary>
    public byte[] Build()
    {
        var code = _code.ToArray();
        foreach (var (pos, label) in _fixups)
            BinaryPrimitives.WriteInt32LittleEndian(code.AsSpan(pos), _labels[label] - (pos + 4));

        var o = new List<byte>();
        void U32(int v)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(b, v);
            o.AddRange(b.ToArray());
        }

        o.AddRange("ECO\0"u8.ToArray());
        U32(1);
        U32(DataSize);
        U32(_ro.Count);
        o.AddRange(_ro);
        U32(_strRel.Count);
        _strRel.ForEach(U32);
        U32(_imports.Count);
        foreach (var (site, id) in _imports)
        {
            U32(site);
            U32(id);
        }

        U32(States.Count);
        States.ForEach(U32);
        U32(Commands.Length);
        foreach (var (c, d) in Commands)
        {
            U32(c);
            U32(d);
            U32(0);
            U32(0);
            U32(0);
        }

        U32(Events.Length);
        foreach (var e in Events)
            U32(e);
        U32(code.Length);
        o.AddRange(code);
        return o.ToArray();
    }

    public EcoFile Parse(string name = "test.eco", int? resourceType = null) => EcoFile.Parse(Build(), name, resourceType);
}

/// <summary>Host that records every native call and answers from a per-id table (default 0).</summary>
internal sealed class RecordingHost : IScriptHost
{
    public List<string> Calls { get; } = [];
    public List<(int Id, int This, int[] Args)> Raw { get; } = [];
    public Dictionary<int, NativeHandler> Handlers { get; } = [];
    public List<(string Type, int Handle)> AddRefs { get; } = [];
    public List<(string Type, int Handle)> Releases { get; } = [];

    public int CallNative(in NativeCall call)
    {
        Calls.Add(call.ToString());
        var args = new int[call.ArgumentCount];
        for (var i = 0; i < args.Length; i++)
            args[i] = call.Arg(i);
        Raw.Add((call.Id, call.This, args));
        return Handlers.TryGetValue(call.Id, out var h) ? h(call) : 0;
    }

    public void OnAddReference(ScriptInstance instance, string type, int handle) => AddRefs.Add((type, handle));

    public void OnReleaseReference(ScriptInstance instance, string type, int handle) => Releases.Add((type, handle));
}
