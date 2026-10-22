namespace Earth2150.Scripting;

/// <summary>
/// The engine side of the script runtime. Every non-helper native call made by a script ends up in
/// <see cref="CallNative"/>; the return value is placed in <c>eax</c>. Object arguments and results are opaque
/// 32-bit handles chosen by the host (0 = null); the runtime never interprets them.
/// </summary>
public interface IScriptHost
{
    /// <summary>
    /// Executes a native. Use <see cref="NativeCall.This"/>, <see cref="NativeCall.Arg"/> and
    /// <see cref="NativeCall.GetString"/> to read arguments; return strings via <see cref="NativeCall.ReturnString"/>.
    /// The call view is only valid during this method. Re-entrant calls into scripts (events, commands) are allowed.
    /// </summary>
    int CallNative(in NativeCall call);

    /// <summary>A script stored a new reference to <paramref name="handle"/> in a variable (type: unit, player, unitex, punit).</summary>
    void OnAddReference(ScriptInstance instance, string type, int handle)
    {
    }

    /// <summary>A script dropped a reference it held (overwritten variable, released local, or the release slot).</summary>
    void OnReleaseReference(ScriptInstance instance, string type, int handle)
    {
    }
}

/// <summary>View of one native call's arguments on the script stack. Valid only during <see cref="IScriptHost.CallNative"/>.</summary>
public readonly struct NativeCall
{
    private readonly uint _args;

    internal NativeCall(ScriptInstance instance, NativeFunction function, uint argsAddress)
    {
        Instance = instance;
        Function = function;
        _args = argsAddress;
    }

    public ScriptInstance Instance { get; }
    public NativeFunction Function { get; }
    public int Id => Function.Id;
    public string Name => Function.Name;
    /// <summary>Number of declared (explicit) arguments.</summary>
    public int ArgumentCount => Function.ArgumentCount;

    /// <summary>
    /// Object the method was called on: the script owner (the compiler pushes <c>ebx</c>) or an explicit receiver
    /// such as a player variable. 0 for static natives.
    /// </summary>
    public int This => Function.HasThis ? Instance.ReadInt32((int)_args) : 0;

    /// <summary>True when the method was called on the script's own owner object (implicit <c>this</c>).</summary>
    public bool IsSelfCall => Function.HasThis && This == Instance.OwnerHandle;

    /// <summary>Explicit argument <paramref name="index"/> (0-based, in declaration order).</summary>
    public int Arg(int index)
    {
        if ((uint)index >= (uint)ArgumentCount)
            throw new ArgumentOutOfRangeException(nameof(index), $"{Name} takes {ArgumentCount} argument(s)");
        return Instance.ReadInt32((int)(_args + 4u * (uint)(index + (Function.HasThis ? 1 : 0))));
    }

    /// <summary>
    /// Reads argument <paramref name="index"/> as a pointer to a NUL-terminated string. Scripts pass <c>null</c> (0)
    /// for optional strings (e.g. no AI script); that reads as an empty string here, see <see cref="GetStringOrNull"/>.
    /// </summary>
    public string GetString(int index) => GetStringOrNull(index) ?? string.Empty;

    /// <summary>Like <see cref="GetString"/> but returns null for a null pointer.</summary>
    public string? GetStringOrNull(int index)
    {
        var address = Arg(index);
        return address == 0 ? null : Instance.ReadString(address);
    }

    /// <summary>
    /// Tries to read argument <paramref name="index"/> as a string pointer. Useful for the text-format natives
    /// (AddBriefing, RegisterGoal, SetConsoleText...) whose extra arguments may be ints or strings.
    /// </summary>
    public bool TryGetString(int index, out string value) => Instance.TryReadString(Arg(index), out value);

    /// <summary>Copies a string into the instance's string arena and returns its address (use as the native's return value).</summary>
    public int ReturnString(string value) => Instance.AllocString(value);

    public override string ToString()
    {
        var parts = new List<string>();
        for (var i = 0; i < ArgumentCount; i++)
            parts.Add(Function.Parameters[i].IsString && TryGetString(i, out var s) ? $"\"{s}\"" : Arg(i).ToString());
        var recv = Function.HasThis ? $"[{This}]." : string.Empty;
        return $"{recv}{Name}({string.Join(", ", parts)})";
    }
}
