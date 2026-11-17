using Earth2150.Simulation.Economy;

namespace Earth2150.Simulation;

/// <summary>
/// Paying for research, as the original's player object does it each tick (Earth2150.exe, read 2026-11-12):
/// <list type="bullet">
/// <item>a topic's time and its time left are counted in ticks at the research centres' speed: queueing it takes its time
/// × the factor for the centres there are (0x46E880 with 0x46F0D0), and a change in their number rescales every queued
/// topic by the new factor over the old (0x46EF20). The factors are the floats 1.0, 1.0, 0.85, 0.7 (0x7455A4); the
/// products are truncated, so a little is lost with every change (<see cref="ScaleResearchTime"/>);</item>
/// <item>when a topic starts (0x46F0F0) the first payment is due at once and the part paid each time is set: the rest of
/// the price at most 20 ticks before the end, otherwise the rest over the time left in 20-tick steps, which the original
/// rounds in its own way (<see cref="StartPart"/>); a change in the centres makes the next payment due at once too, with
/// a part one credit larger (<see cref="ChangedPart"/>);</item>
/// <item>a payment is due every 21st tick (a countdown from 20). It flips the order the worlds pay in, pays the part (no
/// more than is left) and, when less than 19 ticks are left, the whole rest straight away (0x46F200). A payment that
/// falls short keeps what it got and holds the research until the next one;</item>
/// <item>the time left goes down a tick per tick while the topic is paid up to date; the topic is done when it goes below
/// zero and the price is paid in full, otherwise it waits at zero for the rest;</item>
/// <item>each world with research centres pays its share of what is due (0x46F5C0): what is due × its centres / all
/// centres, at least 1 credit; a world short of credits pays what it has, and what is still due is shared again, up to ten
/// rounds while any world could pay its whole share.</item>
/// </list>
/// The original computes the rescaling on the x87 FPU; the port takes it in the single precision Direct3D sets the FPU to
/// [port: the Glide renderer kept double precision, which differs by a tick in rare cases] and reproduces that rounding
/// with integers, so the simulation stays free of floating point.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks between payments: the countdown restarts at this (one payment every 21 ticks).</summary>
    public const int ResearchPaymentTicks = 20;
    /// <summary>A payment with less time than this left pays the whole rest (0x46F200: the countdown restarts at 20, less one).</summary>
    public const int ResearchTopUpTicks = ResearchPaymentTicks - 1;
    /// <summary>Rounds in which the worlds share a payment (0x46F5C0).</summary>
    private const int ResearchPaymentRounds = 10;

    /// <summary>The factor table at 0x7455A4 (1.0, 1.0, 0.85, 0.7 as floats), as their 24-bit mantissas over 2^24.</summary>
    private static readonly long[] ResearchFactors = [16_777_216, 16_777_216, 14_260_634, 11_744_051];

    private static long ResearchFactor(int centres) => ResearchFactors[System.Math.Clamp(centres, 0, ResearchFactors.Length - 1)];

    /// <summary>
    /// A research time at <paramref name="toCentres"/> research centres from one at <paramref name="fromCentres"/>, as the
    /// original computes it: the factors' ratio and its product with the time, each rounded to single precision, then
    /// truncated. From 0 or 1 centre this is also the time a topic takes when queued (0x46F0D0).
    /// </summary>
    public static int ScaleResearchTime(int ticks, int fromCentres, int toCentres)
    {
        if (ticks <= 0)
            return ticks;
        var from = ResearchFactor(fromCentres);
        var to = ResearchFactor(toCentres);
        if (from == to)
            return ticks;
        var (ratio, shift) = RoundToSingle((UInt128)to, (UInt128)from);
        var (product, productShift) = RoundToSingle((UInt128)ticks * ratio, UInt128.One << shift);
        return (int)(productShift >= 0 ? product >> productShift : product << -productShift);
    }

    /// <summary>
    /// The positive rational <paramref name="numerator"/> / <paramref name="denominator"/> rounded to a single-precision
    /// float (24-bit mantissa, to nearest, ties to even): the mantissa and the power of two it is divided by.
    /// </summary>
    private static (ulong Mantissa, int Shift) RoundToSingle(UInt128 numerator, UInt128 denominator)
    {
        var shift = 0;
        while (numerator >= denominator << 24)
        {
            denominator <<= 1;
            shift--;
        }

        while (numerator < denominator << 23)
        {
            numerator <<= 1;
            shift++;
        }

        var mantissa = numerator / denominator;
        var twice = (numerator - mantissa * denominator) << 1;
        if (twice > denominator || (twice == denominator && (mantissa & 1) == 1))
            mantissa++;
        if (mantissa == UInt128.One << 24)
        {
            mantissa >>= 1;
            shift--;
        }

        return ((ulong)mantissa, shift);
    }

    /// <summary>The part paid each time when a topic starts (0x46F0F0, its odd rounding included).</summary>
    private static int StartPart(ResearchEntry entry, int centres) => StartPart(entry.Price, entry.Paid, entry.TimeLeft, centres);

    /// <summary>
    /// The first payment of a topic that has not started yet, as <see cref="TickResearch"/> makes it when the topic starts
    /// (its start part, or the whole rest with less than <see cref="ResearchTopUpTicks"/> ticks left). Given by the topic's
    /// figures: its price, what is paid, its time left and the research centres in all worlds (at least 1). What
    /// <see cref="ResearchState.NextPayment"/> and the HUD expect of such a topic.
    /// </summary>
    public static int ResearchFirstPayment(int price, int paid, int timeLeft, int centres)
    {
        var rest = price - paid;
        if (rest <= 0)
            return 0;
        return timeLeft < ResearchTopUpTicks ? rest : System.Math.Min(StartPart(price, paid, timeLeft, System.Math.Max(centres, 1)), rest);
    }

    private static int StartPart(int price, int paid, int timeLeft, int centres)
    {
        var rest = price - paid;
        if (timeLeft <= ResearchPaymentTicks)
            return rest;
        var part = rest / (timeLeft / ResearchPaymentTicks);
        return part % centres != 0 ? part / centres + centres : part;
    }

    /// <summary>The part paid each time after the research centres changed (0x46EF20).</summary>
    private static int ChangedPart(ResearchEntry entry) =>
        entry.TimeLeft <= ResearchPaymentTicks ? entry.Price - entry.Paid : (entry.Price - entry.Paid) / (entry.TimeLeft / ResearchPaymentTicks) + 1;

    /// <summary>
    /// Takes every queued topic of the player that is researched already (a script or another world granted it while it was
    /// queued) out of the queue, its entry and its pause, like a cancelled one: what each world slot paid for it goes back to
    /// the world in that slot (a slot without a world gets nothing, 0x46EA90), so it is not researched, paid and announced
    /// again and does not hold a queue slot. The payment stops when it ran for one of them or the topic researched changes.
    /// Walks the queue backwards without allocating.
    /// </summary>
    internal static void DropCompletedResearch(SimWorld lead, int player, ResearchState state, SimWorld?[] worlds)
    {
        var before = state.Current;
        var dropped = false;
        for (var i = state.QueueInternal.Count - 1; i >= 0; i--)
        {
            var id = state.QueueInternal[i];
            if (!state.CompletedInternal.Contains(id))
                continue;
            dropped = true;
            if (state.EntriesInternal.Remove(id, out var entry))
            {
                for (var slot = 0; slot < ResearchEntry.Worlds; slot++)
                {
                    var refund = entry.PaidByWorld(slot);
                    if (refund <= 0 || worlds[slot] is not { } world)
                        continue;
                    world.Player(player).Money += refund;
                    world.CountSpending(player, Spending.Research, -refund); // SimWorld.Statistics
                }
            }

            state.PausedInternal.Remove(id);
            state.QueueInternal.RemoveAt(i);
            if (id == state.Running)
                state.StopPayment();
        }

        if (!dropped)
            return;
        state.Current = lead.FindCurrentResearch(state);
        if (state.Current != before)
            state.StopPayment();
    }

    /// <summary>
    /// A research tick of one player (0x46F200) over the worlds that pay for it, by world slot (null: no such world;
    /// <paramref name="centres"/> are their research centres now). <paramref name="lead"/> provides the research rules.
    /// Completion events go to every world, straight away or (between steps, <paramref name="deferred"/>) with the next
    /// step's events.
    /// </summary>
    internal static void TickResearch(SimWorld lead, int player, ResearchState state, SimWorld?[] worlds, int[] centres, bool deferred)
    {
        DropCompletedResearch(lead, player, state, worlds);
        var total = 0;
        var changed = false;
        for (var slot = 0; slot < ResearchEntry.Worlds; slot++)
        {
            total += centres[slot];
            changed |= centres[slot] != state.CentresBy[slot];
        }

        if (changed)
        {
            // A centre came or went (0x46EF20): every queued topic's times at the new speed, the next payment due at once. The
            // original runs it once per centre registered or lost, truncating at each step, so several in one tick (3 to 0)
            // are rescaled one centre at a time (a step between equal factors changes nothing).
            // [port] The centres are compared per world once per research tick, so a centre lost and another gained within one
            // tick (in either world) is seen only as the net change; the original reacts to each registration and removal
            // (0x46E2F0, 0x46E680 -> 0x46EF20), rescaling and making a payment due each time.
            for (var from = state.CentresTotal; from != total;)
            {
                var next = from < total ? from + 1 : from - 1;
                foreach (var queuedId in state.QueueInternal)
                {
                    if (!state.EntriesInternal.TryGetValue(queuedId, out var queued))
                        continue;
                    queued.TimeLeft = ScaleResearchTime(queued.TimeLeft, from, next);
                    queued.TimeTotal = ScaleResearchTime(queued.TimeTotal, from, next);
                }

                from = next;
            }

            for (var slot = 0; slot < ResearchEntry.Worlds; slot++)
                state.CentresBy[slot] = centres[slot];
            state.CentresTotal = total;
            if (total == 0)
                state.StopPayment();
            else if (state.Running >= 0 && state.EntriesInternal.TryGetValue(state.Running, out var running))
            {
                state.PayCountdown = 0;
                state.PartSize = ChangedPart(running);
            }
        }

        state.Current = lead.FindCurrentResearch(state);
        if (total == 0 || state.Current < 0)
        {
            state.StopPayment();
            return;
        }

        if (!state.EntriesInternal.TryGetValue(state.Current, out var entry))
            return; // queued before entries existed and not restored: nothing to research (a broken input)
        if (state.Running != state.Current)
        {
            // A topic starts, or another one takes over (0x46F0F0).
            state.Running = state.Current;
            state.PayCountdown = 0;
            state.PartSize = StartPart(entry, total);
        }

        var countdown = state.PayCountdown;
        state.PayCountdown = countdown - 1;
        if (countdown > 0)
        {
            if (state.Starved)
                return;
        }
        else
        {
            state.Ascending = !state.Ascending;
            state.PayCountdown = ResearchPaymentTicks;
            if (entry.Paid < entry.Price)
            {
                var part = System.Math.Min(state.PartSize, entry.Price - entry.Paid);
                var paid = PayResearch(player, state, entry, worlds, centres, total, part);
                // Less than 19 ticks left: the rest goes with it.
                if (paid && entry.TimeLeft < ResearchTopUpTicks && entry.Price - entry.Paid > 0)
                    paid = PayResearch(player, state, entry, worlds, centres, total, entry.Price - entry.Paid);
                if (!paid)
                {
                    state.Starved = true;
                    return;
                }
            }

            state.Starved = false;
        }

        entry.TimeLeft--;
        if (entry.TimeLeft >= 0)
            return;
        if (entry.Paid < entry.Price)
        {
            entry.TimeLeft = 0; // done but not paid for: it waits for the rest
            return;
        }

        var id = state.Current;
        state.CompletedInternal.Add(id);
        state.QueueInternal.Remove(id);
        state.EntriesInternal.Remove(id);
        state.PausedInternal.Remove(id);
        state.StopPayment();
        state.Current = lead.FindCurrentResearch(state);
        foreach (var world in worlds)
        {
            if (world == null)
                continue;
            var done = new ResearchCompleted(world.Tick, player, id);
            if (deferred)
                world._deferredEvents.Add(done);
            else
                world._events.Add(done);
        }
    }

    /// <summary>
    /// The player's completions waiting in <see cref="_deferredEvents"/> for the next step, by topic name (null: none), for a
    /// snapshot taken between the shared tick and the step (SimWorld.Snapshot).
    /// </summary>
    private List<string>? CaptureResearchAnnounced(int player)
    {
        List<string>? names = null;
        foreach (var e in _deferredEvents)
        {
            if (e is ResearchCompleted done && done.Player == player && NameOfResearch(done.ResearchId) is { } name)
                (names ??= []).Add(name);
        }

        return names;
    }

    /// <summary>
    /// A player's queue entries and payment from a snapshot (SimWorld.Snapshot). A snapshot before version 6 (or a topic without its
    /// entry) gets its entry from the rules: its time with one centre (the centres are counted again on the next tick and
    /// rescale it), and a topic begun then, paid in full by this world, goes on from its progress.
    /// </summary>
    private void RestoreResearchPayment(ResearchState research, PlayerSnapshot p)
    {
        research.EntriesInternal.Clear();
        research.Running = -1;
        research.PayCountdown = research.PartSize = research.CentresTotal = 0;
        research.Starved = research.Ascending = false;
        System.Array.Clear(research.CentresBy);
        System.Array.Clear(research.PendingRefunds);
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var text in p.ResearchEntries ?? [])
        {
            var parts = text.Split(':');
            if (parts.Length != 8 || ResearchIdOf(parts[0]) is not { } id || !research.QueueInternal.Contains(id))
                continue;
            var values = new int[7];
            var ok = true;
            for (var i = 0; i < values.Length; i++)
                ok &= int.TryParse(parts[i + 1], System.Globalization.NumberStyles.Integer, invariant, out values[i]);
            if (!ok)
                continue;
            var entry = new ResearchEntry { Price = values[0], TimeLeft = values[1], TimeTotal = values[2] };
            for (var slot = 0; slot < ResearchEntry.Worlds; slot++)
            {
                entry.PaidBy[slot] = values[3 + slot];
                entry.Paid += values[3 + slot];
            }

            research.EntriesInternal[id] = entry;
        }

        if (p.ResearchPayment is { Count: 4 + 2 * ResearchEntry.Worlds } payment)
        {
            research.PayCountdown = payment[0];
            research.PartSize = payment[1];
            research.Starved = payment[2] != 0;
            research.Ascending = payment[3] != 0;
            for (var slot = 0; slot < ResearchEntry.Worlds; slot++)
            {
                research.CentresBy[slot] = payment[4 + slot];
                research.CentresTotal += payment[4 + slot];
                research.PendingRefunds[slot] = payment[4 + ResearchEntry.Worlds + slot];
            }
        }

        if (p.ResearchRunning != null && ResearchIdOf(p.ResearchRunning) is { } running && research.EntriesInternal.ContainsKey(running))
            research.Running = running;

        // Version 5 and before: progress in base ticks of every topic paid ("NAME:progress"), or only the current topic's
        // (before pausing existed the current topic was the first queued one).
        var begun = new Dictionary<int, long>();
        if (p.ResearchStarted != null)
        {
            foreach (var text in p.ResearchStarted)
            {
                var colon = text.LastIndexOf(':');
                if (colon > 0 && ResearchIdOf(text[..colon]) is { } id &&
                    long.TryParse(text[(colon + 1)..], System.Globalization.NumberStyles.Integer, invariant, out var raw))
                    begun[id] = raw;
            }
        }
        else if (research.QueueInternal.Count > 0 && p.ResearchPaid)
            begun[LegacyCurrentResearch(research) is var current and >= 0 ? current : research.QueueInternal[0]] = p.ResearchProgress;

        var own = ResearchSlot;
        foreach (var id in research.QueueInternal)
        {
            if (research.EntriesInternal.ContainsKey(id) || !ResearchCatalog.TryGetValue(id, out var def))
                continue;
            var time = ScaleResearchTime(System.Math.Max(ResearchTicks(def), 1), 0, research.CentresTotal);
            var entry = new ResearchEntry { Price = ResearchCost(def), TimeLeft = time, TimeTotal = time };
            if (begun.TryGetValue(id, out var progress))
            {
                entry.TimeLeft = (int)System.Math.Clamp(time - (progress >> 16), 0, time); // 48.16 fixed point, whole ticks done
                entry.Paid = entry.PaidBy[own] = entry.Price;
            }

            research.EntriesInternal[id] = entry;
        }
    }

    /// <summary>
    /// The topic whose progress and payment a snapshot before version 6 kept in <see cref="PlayerSnapshot.ResearchProgress"/>
    /// and <see cref="PlayerSnapshot.ResearchPaid"/>: the current topic as the port chose it then, the first queued one not
    /// paused with its prerequisites researched. A topic granted while queued stayed in the queue then and could be that
    /// topic; <see cref="FindCurrentResearch"/> skips it now, which would give its payment and progress to the next one. It
    /// leaves the queue on the next research tick with what it paid given back (<see cref="DropCompletedResearch"/>).
    /// </summary>
    private int LegacyCurrentResearch(ResearchState state)
    {
        foreach (var id in state.QueueInternal)
        {
            if (!state.PausedInternal.Contains(id) && ResearchCatalog.TryGetValue(id, out var def) && state.HasAll(def.Requires))
                return id;
        }

        return -1;
    }

    /// <summary>
    /// Pays <paramref name="amount"/> for a topic from the worlds with research centres by their share (0x46F5C0); true
    /// when all of it was paid. What a world pays is booked in its statistics.
    /// </summary>
    private static bool PayResearch(int player, ResearchState state, ResearchEntry entry, SimWorld?[] worlds, int[] centres, int total, int amount)
    {
        var due = amount;
        for (var round = 0; round < ResearchPaymentRounds; round++)
        {
            var share = due; // every world's share comes from what was due when the round began
            var someonePaidInFull = false;
            for (var i = 0; i < ResearchEntry.Worlds && due > 0; i++)
            {
                var slot = state.Ascending ? i : ResearchEntry.Worlds - 1 - i;
                if (centres[slot] <= 0 || worlds[slot] is not { } world)
                    continue;
                // [port] No more than is still due: with three or more paying worlds the shares rounded up to 1 credit could
                // add up to more than the payment (1 + 1 + 3 of 4 at centres 1:1:8). With two worlds they never do.
                var portion = System.Math.Min(System.Math.Max((int)((long)share * centres[slot] / total), 1), due);
                var payer = world.Player(player);
                if (payer.Money < portion)
                    portion = System.Math.Max(payer.Money, 0); // all it has (the original then tells the player, 0x4CB420); [port: the original would book the debt as a payment]
                else
                    someonePaidInFull = true;
                payer.Money -= portion;
                world.CountSpending(player, Spending.Research, portion);
                entry.Paid += portion;
                entry.PaidBy[slot] += portion;
                due -= portion;
            }

            if (due <= 0 || !someonePaidInFull)
                break;
        }

        return due == 0;
    }
}
