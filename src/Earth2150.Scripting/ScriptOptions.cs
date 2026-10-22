namespace Earth2150.Scripting;

/// <summary>What to do on integer division by zero or overflow. The original game crashes.</summary>
public enum DivideErrorBehavior
{
    /// <summary>Throw <see cref="ScriptFaultException"/> with <see cref="ScriptFaultKind.DivideError"/>.</summary>
    Fault,
    /// <summary>Set quotient and remainder to 0 and continue (robust mode).</summary>
    ReturnZero,
}

/// <summary>Runtime settings for script instances.</summary>
public sealed class ScriptOptions
{
    public static ScriptOptions Default { get; } = new();

    /// <summary>Initial loop budget stored in every instance (<c>[esi+4]</c>); the engine uses 200.</summary>
    public int LoopBudget { get; init; } = 200;

    /// <summary>
    /// Load <c>edi</c> from the loop budget before every entry-point call. The original engine leaves whatever it had
    /// in <c>edi</c>, which matters for 38 entry points that call looping user functions without loading it themselves.
    /// </summary>
    public bool LoadLoopBudgetOnEntry { get; init; } = true;

    /// <summary>Script stack size in bytes.</summary>
    public int StackSize { get; init; } = 64 * 1024;

    /// <summary>Bytes available for strings returned by natives, reset at each top-level invocation.</summary>
    public int StringArenaSize { get; init; } = 64 * 1024;

    /// <summary>Maximum instructions per top-level invocation before <see cref="ScriptFaultKind.InstructionLimit"/>.</summary>
    public long InstructionLimit { get; init; } = 2_000_000;

    public DivideErrorBehavior DivideError { get; init; } = DivideErrorBehavior.Fault;

    /// <summary>Optional collector of executed instruction forms and native ids (slower; for tests and tools).</summary>
    public ScriptCoverage? Coverage { get; init; }
}

/// <summary>Thread-safe counters of executed instruction forms and called native ids.</summary>
public sealed class ScriptCoverage
{
    private readonly long[] _forms = new long[1024];
    private readonly long[] _natives = new long[4096];

    internal void Form(int form)
    {
        if ((uint)form < (uint)_forms.Length)
            Interlocked.Increment(ref _forms[form]);
    }

    internal void Native(int id)
    {
        if ((uint)id < (uint)_natives.Length)
            Interlocked.Increment(ref _natives[id]);
    }

    /// <summary>Executed instruction forms (see <see cref="InstructionForms"/>) with counts.</summary>
    public IReadOnlyDictionary<string, long> Forms =>
        Enumerable.Range(0, InstructionForms.Count).Where(i => Volatile.Read(ref _forms[i]) > 0)
            .ToDictionary(InstructionForms.Name, i => Volatile.Read(ref _forms[i]));

    /// <summary>Called native ids (helpers included) with counts.</summary>
    public IReadOnlyDictionary<int, long> Natives =>
        Enumerable.Range(0, _natives.Length).Where(i => Volatile.Read(ref _natives[i]) > 0)
            .ToDictionary(i => i, i => Volatile.Read(ref _natives[i]));
}
