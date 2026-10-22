namespace Earth2150.Simulation.Economy;

/// <summary>One research topic (from the original rules; injected by the game layer).</summary>
/// <param name="Ticks">Research time in ticks with one powered research centre.</param>
/// <param name="Gate">Game-mode gate that can never be researched (e.g. campaign-only content).</param>
public sealed record ResearchDef(int Id, string Name, int Cost, int Ticks, IReadOnlyList<int> Requires, bool Gate = false);

/// <summary>Per-player research state.</summary>
public sealed class ResearchState
{
    internal HashSet<int> CompletedInternal { get; } = [];
    internal List<int> QueueInternal { get; } = [];

    public IReadOnlyCollection<int> Completed => CompletedInternal;
    /// <summary>Topics waiting; the first is being researched.</summary>
    public IReadOnlyList<int> Queue => QueueInternal;
    public Math.Fix Progress { get; internal set; }
    public bool Paid { get; internal set; }

    /// <summary>Topics a mission has disabled (skirmish: none).</summary>
    internal HashSet<int> Disabled { get; } = [];

    public bool Has(int id) => CompletedInternal.Contains(id);

    public bool HasAll(IEnumerable<int> ids) => ids.All(CompletedInternal.Contains);
}
