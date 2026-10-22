namespace Earth2150.Scripting;

/// <summary>Handler for one native. Read arguments from <paramref name="call"/>; return the value for <c>eax</c>.</summary>
public delegate int NativeHandler(in NativeCall call);

/// <summary>
/// <see cref="IScriptHost"/> that dispatches natives to registered delegates by id or by name. Unregistered natives
/// go to <see cref="Fallback"/>, or throw <see cref="NotSupportedException"/> when there is none.
/// </summary>
public sealed class DelegateScriptHost : IScriptHost
{
    private readonly Dictionary<int, NativeHandler> _handlers = [];

    /// <summary>Called for natives without a registered handler.</summary>
    public NativeHandler? Fallback { get; set; }

    public Action<ScriptInstance, string, int>? AddReference { get; set; }
    public Action<ScriptInstance, string, int>? ReleaseReference { get; set; }

    /// <summary>Registers a handler for one native id.</summary>
    public DelegateScriptHost Register(int id, NativeHandler handler)
    {
        _handlers[id] = handler;
        return this;
    }

    /// <summary>Registers a handler for every native with this name (all overloads and classes).</summary>
    public DelegateScriptHost Register(string name, NativeHandler handler)
    {
        var any = false;
        foreach (var f in NativeFunctions.ByName(name))
        {
            _handlers[f.Id] = handler;
            any = true;
        }

        return any ? this : throw new ArgumentException($"no native named '{name}'", nameof(name));
    }

    public bool IsRegistered(int id) => _handlers.ContainsKey(id);

    public int CallNative(in NativeCall call)
    {
        if (_handlers.TryGetValue(call.Id, out var handler))
            return handler(call);
        if (Fallback is { } fallback)
            return fallback(call);
        throw new NotSupportedException($"Native {call.Function} is not implemented by the host (script '{call.Instance.File.Name}').");
    }

    public void OnAddReference(ScriptInstance instance, string type, int handle) => AddReference?.Invoke(instance, type, handle);

    public void OnReleaseReference(ScriptInstance instance, string type, int handle) => ReleaseReference?.Invoke(instance, type, handle);
}
