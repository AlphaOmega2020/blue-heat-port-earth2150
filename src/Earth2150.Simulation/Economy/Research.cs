namespace Earth2150.Simulation.Economy;

/// <summary>One research topic (from the original rules; injected by the game layer).</summary>
/// <param name="Ticks">Research time in ticks with one powered research centre.</param>
/// <param name="Gate">Game-mode gate that can never be researched (e.g. campaign-only content).</param>
public sealed record ResearchDef(int Id, string Name, int Cost, int Ticks, IReadOnlyList<int> Requires, bool Gate = false);

/// <summary>
/// Per-player research state: one queue, researched one topic at a time. As in the original (Earth2150.exe 0x46F0F0),
/// the topic researched is the first queued one that is not paused and whose prerequisites are researched
/// (<see cref="Current"/>); every queued topic keeps what it has done, so a paused one goes on where it stopped.
/// </summary>
public sealed class ResearchState
{
    internal HashSet<int> CompletedInternal { get; } = [];
    internal List<int> QueueInternal { get; } = [];
    internal HashSet<int> PausedInternal { get; } = [];
    /// <summary>Queued topics already paid for, with their progress in base ticks (see SimWorld.Research).</summary>
    internal Dictionary<int, Math.Fix> StartedInternal { get; } = new();

    public IReadOnlyCollection<int> Completed => CompletedInternal;
    /// <summary>Topics waiting, in order; <see cref="Current"/> is the one being researched.</summary>
    public IReadOnlyList<int> Queue => QueueInternal;
    /// <summary>Queued topics on hold (the original's "Status: Pause").</summary>
    public IReadOnlyCollection<int> Paused => PausedInternal;

    /// <summary>The topic researched now: the first queued one not paused with its prerequisites researched; -1 none.</summary>
    public int Current { get; internal set; } = -1;

    /// <summary>Progress of <see cref="Current"/> in base ticks (see SimWorld.ResearchTicks); zero until it is paid.</summary>
    public Math.Fix Progress => Current >= 0 && StartedInternal.TryGetValue(Current, out var progress) ? progress : Math.Fix.Zero;

    /// <summary>Whether <see cref="Current"/> has been paid for.</summary>
    public bool Paid => Current >= 0 && StartedInternal.ContainsKey(Current);

    /// <summary>Progress of a queued topic (zero while unpaid or not queued).</summary>
    public Math.Fix ProgressOf(int id) => StartedInternal.TryGetValue(id, out var progress) ? progress : Math.Fix.Zero;

    /// <summary>Whether a queued topic has been paid for (it is refunded when cancelled).</summary>
    public bool IsStarted(int id) => StartedInternal.ContainsKey(id);

    public bool IsPaused(int id) => PausedInternal.Contains(id);

    /// <summary>Topics a mission has disabled (skirmish: none).</summary>
    internal HashSet<int> Disabled { get; } = [];

    public bool Has(int id) => CompletedInternal.Contains(id);

    public bool HasAll(IEnumerable<int> ids) => ids.All(CompletedInternal.Contains);

    public bool IsQueued(int id) => QueueInternal.Contains(id);

    /// <summary>A copy (SimWorld.PreviewResearch: what queued commands will make of the state).</summary>
    internal ResearchState Clone()
    {
        var copy = new ResearchState { Current = Current };
        copy.CompletedInternal.UnionWith(CompletedInternal);
        copy.QueueInternal.AddRange(QueueInternal);
        copy.PausedInternal.UnionWith(PausedInternal);
        foreach (var (id, progress) in StartedInternal)
            copy.StartedInternal[id] = progress;
        copy.Disabled.UnionWith(Disabled);
        return copy;
    }
}
