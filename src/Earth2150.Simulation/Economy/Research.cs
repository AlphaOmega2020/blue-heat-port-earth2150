namespace Earth2150.Simulation.Economy;

/// <summary>One research topic (from the original rules; injected by the game layer).</summary>
/// <param name="Ticks">Research time in ticks with one powered research centre.</param>
/// <param name="Gate">Game-mode gate that can never be researched (e.g. campaign-only content).</param>
public sealed record ResearchDef(int Id, string Name, int Cost, int Ticks, IReadOnlyList<int> Requires, bool Gate = false);

/// <summary>
/// A queued topic, as the original's 44-byte queue entry (Earth2150.exe 0x46E880): its price, its time left and its whole
/// time (both in ticks at the research centres' speed, rescaled when their number changes, 0x46EF20), and what it has
/// been paid, in all and by each world (refunded to each world when it is cancelled, 0x46EA90).
/// </summary>
public sealed class ResearchEntry
{
    /// <summary>Worlds a campaign player's research is paid from (the original's four world slots).</summary>
    public const int Worlds = 4;

    public int Price { get; internal set; }
    public int TimeLeft { get; internal set; }
    public int TimeTotal { get; internal set; }
    public int Paid { get; internal set; }
    internal int[] PaidBy { get; } = new int[Worlds];

    /// <summary>What a world slot has paid for the topic.</summary>
    public int PaidByWorld(int slot) => PaidBy[slot];

    /// <summary>Whether research on the topic has begun: something paid or some time done.</summary>
    public bool Started => Paid > 0 || TimeLeft < TimeTotal;

    internal ResearchEntry Clone()
    {
        var copy = new ResearchEntry { Price = Price, TimeLeft = TimeLeft, TimeTotal = TimeTotal, Paid = Paid };
        PaidBy.CopyTo(copy.PaidBy, 0);
        return copy;
    }
}

/// <summary>
/// Per-player research state: one queue, researched one topic at a time. As in the original (Earth2150.exe 0x46F0F0),
/// the topic researched is the first queued one that is not paused and whose prerequisites are researched
/// (<see cref="Current"/>); every queued topic keeps what it has done, so a paused one goes on where it stopped. The
/// payment state (0x46F200) belongs to the player too: in a campaign the home base and the mission area share one state
/// (<see cref="SharedResearch"/>).
/// </summary>
public sealed class ResearchState
{
    internal HashSet<int> CompletedInternal { get; } = [];
    internal List<int> QueueInternal { get; } = [];
    internal HashSet<int> PausedInternal { get; } = [];
    /// <summary>The entry of every queued topic (see <see cref="ResearchEntry"/>).</summary>
    internal Dictionary<int, ResearchEntry> EntriesInternal { get; } = new();

    // The payment (the original's player object +0x128 … +0x154, SimWorld.ResearchPayment):
    /// <summary>The topic the payment runs for (-1: none; it starts again when <see cref="Current"/> changes).</summary>
    internal int Running { get; set; } = -1;

    /// <summary>
    /// The payment stops running (a topic completed or cancelled, no centres, nothing to research). Its countdown, part and
    /// wait are set afresh when a topic starts (0x46F0F0), so they are cleared with it and a state that pays nothing hashes
    /// and snapshots as one. <see cref="Ascending"/> stays: it is the worlds' order, which persists.
    /// </summary>
    internal void StopPayment()
    {
        Running = -1;
        PayCountdown = 0;
        PartSize = 0;
        Starved = false;
    }

    /// <summary>Ticks to the next payment (0: pay on the next research tick).</summary>
    internal int PayCountdown { get; set; }
    /// <summary>The credits paid each time.</summary>
    internal int PartSize { get; set; }
    /// <summary>The last payment fell short: research waits for the next one.</summary>
    internal bool Starved { get; set; }
    /// <summary>Which way round the worlds pay first (flips with every payment).</summary>
    internal bool Ascending { get; set; }
    /// <summary>Research centres per world slot and in all, as last counted.</summary>
    internal int[] CentresBy { get; } = new int[ResearchEntry.Worlds];
    internal int CentresTotal { get; set; }
    /// <summary>Refunds of a cancel issued in another world, paid by <see cref="SharedResearch"/> at the end of the tick.</summary>
    internal int[] PendingRefunds { get; } = new int[ResearchEntry.Worlds];

    public IReadOnlyCollection<int> Completed => CompletedInternal;
    /// <summary>Topics waiting, in order; <see cref="Current"/> is the one being researched.</summary>
    public IReadOnlyList<int> Queue => QueueInternal;
    /// <summary>Queued topics on hold (the original's "Status: Pause").</summary>
    public IReadOnlyCollection<int> Paused => PausedInternal;

    /// <summary>The topic researched now: the first queued one not paused with its prerequisites researched; -1 none.</summary>
    public int Current { get; internal set; } = -1;

    /// <summary>A queued topic's entry, or null.</summary>
    public ResearchEntry? EntryOf(int id) => EntriesInternal.GetValueOrDefault(id);

    /// <summary>Whether research on <see cref="Current"/> has begun (something paid or some time done).</summary>
    public bool Started => Current >= 0 && IsStarted(Current);

    /// <summary>Whether research on a queued topic has begun (it gives back what it paid when cancelled).</summary>
    public bool IsStarted(int id) => EntriesInternal.TryGetValue(id, out var entry) && entry.Started;

    /// <summary>
    /// How much of a queued topic is done, 0 to 1 (presentation only: the simulation decides on
    /// <see cref="ResearchEntry.TimeLeft"/>).
    /// </summary>
    public double DoneOf(int id) =>
        EntriesInternal.TryGetValue(id, out var entry) && entry.TimeTotal > 0 ? System.Math.Clamp(1 - (double)entry.TimeLeft / entry.TimeTotal, 0, 1) : 0;

    /// <summary>The topic researched has not been paid enough: it waits for credits (the original's payment fell short).</summary>
    public bool WaitingForCredits => Starved && Running >= 0 && Running == Current;

    /// <summary>
    /// What the topic researched pays at its next payment, in all worlds: the part, no more than is left of the price; with
    /// less than <see cref="SimWorld.ResearchTopUpTicks"/> ticks left by then (the time goes on until the payment unless
    /// the research waits for credits) the payment takes the whole rest. For a topic that has just become current, whose
    /// payment starts with the next research tick, its first part as that tick sets it (while research centres are counted).
    /// 0 when nothing is researched, there are no centres to start it or it is paid in full.
    /// </summary>
    public int NextPayment
    {
        get
        {
            if (Current < 0 || !EntriesInternal.TryGetValue(Current, out var entry) || entry.Paid >= entry.Price)
                return 0;
            if (Running != Current)
                return CentresTotal > 0 ? SimWorld.ResearchFirstPayment(entry.Price, entry.Paid, entry.TimeLeft, CentresTotal) : 0;
            return entry.TimeLeft - (Starved ? 0 : System.Math.Max(PayCountdown, 0)) < SimWorld.ResearchTopUpTicks
                ? entry.Price - entry.Paid
                : System.Math.Min(PartSize, entry.Price - entry.Paid);
        }
    }

    public bool IsPaused(int id) => PausedInternal.Contains(id);

    /// <summary>Topics a mission has disabled (skirmish: none).</summary>
    internal HashSet<int> Disabled { get; } = [];

    public bool Has(int id) => CompletedInternal.Contains(id);

    /// <summary>Whether every topic is researched (allocates: per-tick code uses the list overload).</summary>
    public bool HasAll(IEnumerable<int> ids) => ids.All(CompletedInternal.Contains);

    /// <summary>The allocation-free form for lists (this runs every research tick): no delegate, no boxed enumerator.</summary>
    public bool HasAll(IReadOnlyList<int> ids)
    {
        for (var i = 0; i < ids.Count; i++)
        {
            if (!CompletedInternal.Contains(ids[i]))
                return false;
        }

        return true;
    }

    public bool IsQueued(int id) => QueueInternal.Contains(id);

    /// <summary>A copy (SimWorld.PreviewResearch: what queued commands will make of the state).</summary>
    internal ResearchState Clone()
    {
        var copy = new ResearchState
        {
            Current = Current, Running = Running, PayCountdown = PayCountdown, PartSize = PartSize, Starved = Starved,
            Ascending = Ascending, CentresTotal = CentresTotal,
        };
        copy.CompletedInternal.UnionWith(CompletedInternal);
        copy.QueueInternal.AddRange(QueueInternal);
        copy.PausedInternal.UnionWith(PausedInternal);
        foreach (var (id, entry) in EntriesInternal)
            copy.EntriesInternal[id] = entry.Clone();
        CentresBy.CopyTo(copy.CentresBy, 0);
        PendingRefunds.CopyTo(copy.PendingRefunds, 0);
        copy.Disabled.UnionWith(Disabled);
        return copy;
    }
}
