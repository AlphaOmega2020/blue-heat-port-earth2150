using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Research, as the original's player object does it (Earth2150.exe, read 2026-10-22):
/// <list type="bullet">
/// <item>one queue per player, researched one topic at a time: the first queued topic that is not paused and whose
/// prerequisites are researched (0x46F0F0's callers), so a waiting topic never blocks an independent one behind it;</item>
/// <item>queueing a topic queues its whole chain (AddResearch, 0x46E880): every prerequisite neither researched nor
/// queued, depth first in the order of its prerequisite list, then the topic (<see cref="ResearchCommand.Chain"/>);</item>
/// <item>cancelling a topic also cancels every queued topic that needs it, all the way down (0x46EA90 with 0x46EE30), and
/// refunds what was paid (<see cref="CancelResearchCommand.ResearchId"/>);</item>
/// <item>pausing keeps a queued topic's progress and lets the next one go first (0x46EC50; "Status: Pause",
/// <see cref="PauseResearchCommand"/>);</item>
/// <item>more research centres research faster, up to three: the topic takes 100 % of its time with one centre, 85 %
/// with two and 70 % with three or more (the factor table at 0x7455A4: 1.0, 1.0, 0.85, 0.7, applied by 0x46EF20 whenever
/// a centre comes or goes, which rescales the time left, so what is done stays done).</item>
/// </list>
/// The price is paid in parts while the topic is researched and, in a campaign, shared between the worlds by their
/// research centres (SimWorld.ResearchPayment, <see cref="SharedResearch"/>). A centre counts while it is finished, alive
/// and powered [port: the original counts a centre from when it is connected to a power network, 0x41FBB0, until it is
/// cut off, 0x41D460].
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Queued topics per player (the original's queue has no limit; this only bounds a broken input).</summary>
    public const int MaxResearchQueue = 100;

    /// <summary>Research topics by id (from the original rules). Empty = research disabled.</summary>
    public IReadOnlyDictionary<int, ResearchDef> ResearchCatalog { get; set; } = new Dictionary<int, ResearchDef>();

    /// <summary>Whether a topic can be queued now: known, not a gate, not done/disabled, prerequisites complete.</summary>
    public bool CanResearch(int player, int id)
    {
        if (!ResearchCatalog.TryGetValue(id, out var def) || def.Gate)
            return false;
        var state = Player(player).Research;
        return !state.Has(id) && !state.Disabled.Contains(id) && state.HasAll(def.Requires);
    }

    /// <summary>Whether a mission script forbids a topic for a player.</summary>
    public bool IsResearchDisabled(int player, int id) => Player(player).Research.Disabled.Contains(id);

    /// <summary>
    /// What queueing <paramref name="id"/> with its chain adds, in queue order (prerequisites first, the topic last):
    /// every topic of the chain that is neither researched nor queued. Empty when the topic is researched or queued
    /// already; null when the chain cannot be researched (an unknown, gated, disabled or circular topic in it).
    /// </summary>
    public IReadOnlyList<int>? ResearchChain(int player, int id) => ResearchChain(Player(player).Research, id);

    /// <summary><see cref="ResearchChain(int, int)"/> for a given state (a preview of it, see <see cref="PreviewResearch"/>).</summary>
    public IReadOnlyList<int>? ResearchChain(ResearchState state, int id)
    {
        var chain = new List<int>();
        var visiting = new HashSet<int>();
        return Visit(id) ? chain : null;

        bool Visit(int topic)
        {
            if (state.Has(topic) || state.QueueInternal.Contains(topic) || chain.Contains(topic))
                return true;
            if (!ResearchCatalog.TryGetValue(topic, out var def) || def.Gate || state.Disabled.Contains(topic) || !visiting.Add(topic))
                return false;
            foreach (var required in def.Requires)
            {
                if (!Visit(required))
                    return false;
            }

            chain.Add(topic);
            return true;
        }
    }

    /// <summary>The share of a topic's time research takes with this many research centres: 100, 85 or 70 (percent).</summary>
    public static int ResearchTimePercent(int centres) => centres switch
    {
        <= 1 => 100,
        2 => 85,
        _ => 70,
    };

    /// <summary>A player's finished research centres (alive; powered or not, the power ratio scales their work).</summary>
    public int ResearchCentres(int player)
    {
        var count = 0;
        foreach (var unit in _units)
        {
            if (unit.Owner == player && unit is { IsAlive: true, UnderConstruction: false } && unit.Stats.Structure?.Role == StructureRole.ResearchCenter)
                count++;
        }

        return count;
    }

    /// <summary>Ticks a topic takes with this many research centres (its time at their speed, as queueing it sets it).</summary>
    public int ResearchTicksWith(ResearchDef def, int centres) => ScaleResearchTime(System.Math.Max(ResearchTicks(def), 1), 0, centres);

    /// <summary>
    /// The player's research centres in every world that pays for its research (this world's alone outside a campaign);
    /// what the research window counts.
    /// </summary>
    public int ResearchCentresEverywhere(int player) =>
        _sharedResearch.TryGetValue(player, out var shared) ? shared.Centres() : ResearchCentres(player);

    /// <summary>
    /// Total price and time (at full power with the player's research centres now, at least one) of a chain
    /// (<see cref="ResearchChain"/>): the original research tree's "Gesamtkosten" and "Gesamtzeit".
    /// </summary>
    public (int Cost, int Ticks) ResearchChainTotals(int player, IEnumerable<int> chain)
    {
        var centres = ResearchCentres(player);
        long cost = 0, ticks = 0;
        foreach (var id in chain)
        {
            if (!ResearchCatalog.TryGetValue(id, out var def))
                continue;
            cost += ResearchCost(def);
            ticks += ResearchTicksWith(def, centres);
        }

        return ((int)System.Math.Min(cost, int.MaxValue), (int)System.Math.Min(ticks, int.MaxValue));
    }

    /// <summary>Whether a player may produce/build something with these requirements.</summary>
    public bool MeetsRequirements(int player, IReadOnlyList<int> requiredResearch) =>
        requiredResearch.Count == 0 || Player(player).Research.HasAll(requiredResearch);

    /// <summary>Marks topics as researched without cost (mission setup, scripts, cheats).</summary>
    public void GrantResearch(int player, int id) => Player(player).Research.CompletedInternal.Add(id);

    /// <summary>Allows or forbids a topic for a player (mission scripts).</summary>
    public void SetResearchEnabled(int player, int id, bool enabled)
    {
        var disabled = Player(player).Research.Disabled;
        if (enabled)
            disabled.Remove(id);
        else
            disabled.Add(id);
    }

    private void ApplyResearch(Command command)
    {
        var player = Player(command.Player);
        if (!ApplyResearchTo(player.Research, command, out var refunds))
        {
            Reject(command.Player, "research not available");
            return;
        }

        // What a cancelled topic had paid comes back to each world that paid it (0x46EA90): this world's share at once; in
        // a campaign the other world's at the end of the tick (SharedResearch), a world that is gone gets nothing.
        var own = ResearchSlotOf(command.Player);
        var shared = _sharedResearch.ContainsKey(command.Player);
        foreach (var entry in refunds)
        {
            for (var slot = 0; slot < ResearchEntry.Worlds; slot++)
            {
                var refund = entry.PaidByWorld(slot);
                if (refund <= 0)
                    continue;
                if (slot == own)
                {
                    player.Money += refund;
                    CountSpending(command.Player, Economy.Spending.Research, -refund); // SimWorld.Statistics
                }
                else if (shared)
                    player.Research.PendingRefunds[slot] += refund;
            }
        }
    }

    /// <summary>
    /// The world slot this world pays a player's research from: its place in the player's <see cref="SharedResearch"/>,
    /// otherwise <see cref="ResearchSlot"/>.
    /// </summary>
    private int ResearchSlotOf(int player) => _sharedResearch.TryGetValue(player, out var shared) ? shared.SlotOf(this) : ResearchSlot;

    /// <summary>
    /// The world slot of a world whose research is its own (0; a campaign's home base takes its world number, so that what
    /// it paid keeps its slot when the mission area joins it, see <see cref="SharedResearch"/>).
    /// </summary>
    public int ResearchSlot { get; set; }

    /// <summary>The campaign players whose research this world shares with another (see <see cref="SharedResearch"/>).</summary>
    private readonly Dictionary<int, SharedResearch> _sharedResearch = new();

    /// <summary>Makes <paramref name="state"/> the player's research here, paid for and run by <paramref name="shared"/>.</summary>
    internal void ShareResearch(int player, ResearchState state, SharedResearch shared)
    {
        Player(player).Research = state;
        _sharedResearch[player] = shared;
    }

    /// <summary>
    /// What a research command does to the queue of <paramref name="state"/>: false when it is refused;
    /// <paramref name="refunds"/> are the entries of the cancelled topics that had been paid for, in queue order.
    /// </summary>
    private bool ApplyResearchTo(ResearchState state, Command command, out List<ResearchEntry> refunds)
    {
        refunds = [];
        switch (command)
        {
            case ResearchCommand { Chain: true } research:
            {
                var chain = ResearchChain(state, research.ResearchId);
                if (chain == null || chain.Count == 0 || state.QueueInternal.Count + chain.Count > MaxResearchQueue)
                    return false;
                foreach (var id in chain)
                    Enqueue(state, id);
                break;
            }

            case ResearchCommand research:
            {
                // Prerequisites may also be satisfied by topics queued earlier.
                var queuedOk = ResearchCatalog.TryGetValue(research.ResearchId, out var def) && !def.Gate &&
                               !state.Has(def.Id) && !state.Disabled.Contains(def.Id) && !state.QueueInternal.Contains(def.Id) &&
                               def.Requires.All(r => state.Has(r) || state.QueueInternal.Contains(r));
                if (!queuedOk || state.QueueInternal.Count >= MaxResearchQueue)
                    return false;
                Enqueue(state, research.ResearchId);
                break;
            }

            case CancelResearchCommand cancel:
            {
                if (state.QueueInternal.Count == 0)
                    return true;
                // Without a topic: the last queued one (the port's first research tray); with one: it and what needs it.
                var id = cancel.ResearchId ?? state.QueueInternal[^1];
                if (!state.QueueInternal.Contains(id))
                    return true;
                foreach (var removed in ResearchDependants(state, id))
                {
                    if (state.EntriesInternal.Remove(removed, out var entry) && entry.Paid > 0)
                        refunds.Add(entry);
                    state.PausedInternal.Remove(removed);
                    state.QueueInternal.Remove(removed);
                }

                break;
            }

            case PauseResearchCommand pause:
            {
                if (!state.QueueInternal.Contains(pause.ResearchId))
                    return true;
                if (pause.Paused)
                    state.PausedInternal.Add(pause.ResearchId);
                else
                    state.PausedInternal.Remove(pause.ResearchId);
                break;
            }
        }

        state.Current = FindCurrentResearch(state);
        return true;
    }

    /// <summary>
    /// Queues a topic with its entry (0x46E880): its price and its time at the speed of the research centres there are.
    /// </summary>
    private void Enqueue(ResearchState state, int id)
    {
        state.QueueInternal.Add(id);
        var def = ResearchCatalog[id];
        var time = ScaleResearchTime(System.Math.Max(ResearchTicks(def), 1), 0, state.CentresTotal);
        state.EntriesInternal[id] = new ResearchEntry { Price = ResearchCost(def), TimeLeft = time, TimeTotal = time };
    }

    /// <summary>
    /// A queued topic and every queued topic needing it, directly or through others, in queue order: what cancelling it
    /// removes (the original's cancel and its dependants, 0x46EA90 / 0x46EE30).
    /// </summary>
    public IReadOnlyList<int> ResearchDependants(ResearchState state, int id)
    {
        var removed = new HashSet<int> { id };
        bool grew;
        do
        {
            grew = false;
            foreach (var queued in state.QueueInternal)
            {
                if (!removed.Contains(queued) && ResearchCatalog.TryGetValue(queued, out var def) && def.Requires.Any(removed.Contains))
                    grew |= removed.Add(queued);
            }
        }
        while (grew);

        return state.QueueInternal.Where(removed.Contains).ToList();
    }

    /// <summary>
    /// The player's research as it will be once these commands (issued, not yet applied: while the game is paused they
    /// wait for the next tick) have run: queue, pauses and the topic researched. Money and progress are not touched. The
    /// HUD shows this, so a click in the research window shows at once, also during a pause.
    /// </summary>
    public ResearchState PreviewResearch(int player, IEnumerable<Command> pending)
    {
        var preview = Player(player).Research.Clone();
        foreach (var command in pending)
        {
            if (command.Player == player && command is ResearchCommand or CancelResearchCommand or PauseResearchCommand)
                ApplyResearchTo(preview, command, out _);
        }

        preview.Current = FindCurrentResearch(preview);
        return preview;
    }

    /// <summary>The first queued topic that is not paused and whose prerequisites are researched, or -1.</summary>
    private int FindCurrentResearch(ResearchState state)
    {
        foreach (var id in state.QueueInternal)
        {
            if (!state.PausedInternal.Contains(id) && ResearchCatalog.TryGetValue(id, out var def) && state.HasAll(def.Requires))
                return id;
        }

        return -1;
    }

    private void UpdateResearch()
    {
        // Every player whose research is this world's own, in id order (a campaign player's shared research is run by its
        // SharedResearch after both worlds stepped). Buffers are reused: this runs every tick.
        _researchPlayers.Clear();
        foreach (var player in _players.Values)
        {
            if (!_sharedResearch.ContainsKey(player.Id))
                _researchPlayers.Add(player);
        }

        _researchPlayers.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        var slot = System.Math.Clamp(ResearchSlot, 0, ResearchEntry.Worlds - 1);
        System.Array.Clear(_researchWorlds);
        _researchWorlds[slot] = this;
        foreach (var player in _researchPlayers)
        {
            System.Array.Clear(_researchCentres);
            _researchCentres[slot] = ResearchCentresPowered(player.Id);
            TickResearch(this, player.Id, player.Research, _researchWorlds, _researchCentres, deferred: false);
        }
    }

    private readonly List<PlayerState> _researchPlayers = [];
    private readonly SimWorld?[] _researchWorlds = new SimWorld?[ResearchEntry.Worlds];
    private readonly int[] _researchCentres = new int[ResearchEntry.Worlds];

    /// <summary>
    /// A player's research centres that work: finished, alive and powered (a centre outside a power network does not work,
    /// SimWorld.Power).
    /// </summary>
    internal int ResearchCentresPowered(int player)
    {
        var count = 0;
        foreach (var unit in _units)
        {
            if (unit.Owner == player && unit is { IsAlive: true, UnderConstruction: false, HasPower: true } &&
                unit.Stats.Structure?.Role == StructureRole.ResearchCenter)
                count++;
        }

        return count;
    }

    /// <summary>
    /// The research of every player with a queue or refunds due (see StateHash; a campaign player's shared research counts
    /// in both worlds). Zero while nobody researches, so such games hash as before.
    /// </summary>
    private ulong ResearchQueueHash()
    {
        ulong hash = 0;
        foreach (var player in _players.Values.OrderBy(p => p.Id))
        {
            var state = player.Research;
            if (state.QueueInternal.Count == 0 && System.Array.TrueForAll(state.PendingRefunds, r => r == 0))
                continue;
            hash = hash * 1_000_003UL + (ulong)player.Id;
            hash = hash * 1_000_003UL + ResearchHash(state);
        }

        return hash;
    }

    /// <summary>A player's research: completed topics, the queue with its entries, pauses and the payment.</summary>
    private static ulong ResearchHash(ResearchState state)
    {
        ulong hash = (ulong)state.CompletedInternal.Count;
        void Mix(long value) => hash = hash * 1_000_003UL + (ulong)value;
        foreach (var id in state.QueueInternal)
        {
            Mix(id);
            Mix(state.PausedInternal.Contains(id) ? 1 : 0);
            if (!state.EntriesInternal.TryGetValue(id, out var entry))
                continue;
            Mix(entry.Price);
            Mix(entry.TimeLeft);
            Mix(entry.TimeTotal);
            for (var slot = 0; slot < ResearchEntry.Worlds; slot++)
                Mix(entry.PaidBy[slot]);
        }

        Mix(state.Current);
        Mix(state.Running);
        Mix(state.PayCountdown);
        Mix(state.PartSize);
        Mix(state.Starved ? 1 : 0);
        Mix(state.Ascending ? 1 : 0);
        for (var slot = 0; slot < ResearchEntry.Worlds; slot++)
        {
            Mix(state.CentresBy[slot]);
            Mix(state.PendingRefunds[slot]);
        }

        return hash;
    }
}
