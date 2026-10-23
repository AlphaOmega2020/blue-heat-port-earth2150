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
/// The port pays a topic when it starts (the original pays it in parts every 20 ticks, split over the worlds by their
/// research centres, 0x46F5C0) and lets each finished centre count with its owner's power ratio. Progress is kept in base
/// ticks (<see cref="ResearchTicks"/>): a tick adds the power ratio × 100 / <see cref="ResearchTimePercent"/>.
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

    /// <summary>Ticks a topic takes with this many research centres at full power (its time × the centres' share).</summary>
    public int ResearchTicksWith(ResearchDef def, int centres) => (int)((long)System.Math.Max(ResearchTicks(def), 1) * ResearchTimePercent(centres) / 100);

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

        foreach (var id in refunds)
        {
            // What a cancelled topic had paid comes back (SimWorld.GameRules: price divider).
            var refund = ResearchCost(ResearchCatalog[id]);
            player.Money += refund;
            CountSpending(command.Player, Economy.Spending.Research, -refund); // SimWorld.Statistics
        }
    }

    /// <summary>
    /// What a research command does to the queue of <paramref name="state"/>: false when it is refused;
    /// <paramref name="refunds"/> are the cancelled topics that had been paid for, in queue order.
    /// </summary>
    private bool ApplyResearchTo(ResearchState state, Command command, out List<int> refunds)
    {
        refunds = [];
        switch (command)
        {
            case ResearchCommand { Chain: true } research:
            {
                var chain = ResearchChain(state, research.ResearchId);
                if (chain == null || chain.Count == 0 || state.QueueInternal.Count + chain.Count > MaxResearchQueue)
                    return false;
                state.QueueInternal.AddRange(chain);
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
                state.QueueInternal.Add(research.ResearchId);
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
                    if (state.StartedInternal.Remove(removed))
                        refunds.Add(removed);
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
        // Research centres per player (finished, alive and powered: a centre outside a power network does not work,
        // SimWorld.Power), in id order.
        var centres = new Dictionary<int, int>();
        foreach (var unit in _units)
        {
            if (unit is { IsAlive: true, UnderConstruction: false, HasPower: true } && unit.Stats.Structure?.Role == StructureRole.ResearchCenter)
                centres[unit.Owner] = centres.GetValueOrDefault(unit.Owner) + 1;
        }

        foreach (var player in _players.Values.OrderBy(p => p.Id))
        {
            var state = player.Research;
            state.Current = FindCurrentResearch(state);
            if (state.Current < 0 || !centres.TryGetValue(player.Id, out var count))
                continue;

            var def = ResearchCatalog[state.Current];
            if (!state.StartedInternal.TryGetValue(def.Id, out var progress))
            {
                var cost = ResearchCost(def); // the price divided by SetPriceDivider (SimWorld.GameRules)
                if (player.Money < cost)
                    continue;
                player.Money -= cost;
                CountSpending(player.Id, Economy.Spending.Research, cost); // SimWorld.Statistics
                progress = Fix.Zero;
            }

            // One powered centre adds a tick per tick; two and three or more take 85 % and 70 % of the time (rounded up, so
            // a topic takes its time × the share, not a tick more).
            var percent = ResearchTimePercent(count);
            progress += percent == 100 ? Fix.One : Fix.FromRaw((Fix.One.Raw * 100 + percent - 1) / percent);
            if (progress < Fix.FromInt(System.Math.Max(ResearchTicks(def), 1))) // time divided by SetTimeDivider
            {
                state.StartedInternal[def.Id] = progress;
                continue;
            }

            state.CompletedInternal.Add(def.Id);
            state.QueueInternal.Remove(def.Id);
            state.StartedInternal.Remove(def.Id);
            state.PausedInternal.Remove(def.Id);
            state.Current = FindCurrentResearch(state);
            _events.Add(new ResearchCompleted(Tick, player.Id, def.Id));
        }
    }

    /// <summary>Paused topics and paid topics other than the current one (only once there are any; see StateHash).</summary>
    private ulong ResearchQueueHash()
    {
        ulong hash = 0;
        foreach (var player in _players.Values.OrderBy(p => p.Id))
        {
            var state = player.Research;
            foreach (var id in state.QueueInternal)
            {
                var paused = state.PausedInternal.Contains(id);
                var started = id != state.Current && state.StartedInternal.ContainsKey(id);
                if (!paused && !started)
                    continue;
                hash = hash * 1_000_003UL + (ulong)player.Id;
                hash = hash * 1_000_003UL + (ulong)id;
                hash = hash * 1_000_003UL + (paused ? 1UL : 2UL);
                if (started)
                    hash = hash * 1_000_003UL + (ulong)state.StartedInternal[id].Raw;
            }
        }

        return hash;
    }
}
