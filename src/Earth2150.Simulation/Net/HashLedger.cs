using Earth2150.Simulation.Replay;

namespace Earth2150.Simulation.Net;

/// <summary>Peers reported different state hashes for the same tick.</summary>
public sealed record HashMismatch(int Tick, IReadOnlyDictionary<int, ulong> Hashes)
{
    /// <summary>Players whose hash differs from the most common one (with a tie, everyone but the lowest player's group).</summary>
    public IReadOnlyList<int> Deviating
    {
        get
        {
            var majority = Hashes.GroupBy(h => h.Value).OrderByDescending(g => g.Count()).ThenBy(g => g.Min(h => h.Key)).First().Key;
            return Hashes.Where(h => h.Value != majority).Select(h => h.Key).OrderBy(p => p).ToList();
        }
    }

    public override string ToString() =>
        $"desync at tick {Tick} ({Tick / (double)SimWorld.TicksPerSecond:0.#} s): " +
        string.Join(", ", Hashes.OrderBy(h => h.Key).Select(h => $"player {h.Key} {CommandLog.Hex(h.Value)}")) +
        $"; deviating: {string.Join(", ", Deviating)}";
}

/// <summary>
/// Collects <see cref="SimWorld.StateHash"/> reports of every lockstep peer per tick and compares them once all playing
/// peers have reported a tick (desync detection). A player who left is no longer waited for.
/// </summary>
public sealed class HashLedger(IEnumerable<int> players)
{
    private readonly SortedSet<int> _players = new(players);
    private readonly SortedDictionary<int, Dictionary<int, ulong>> _reports = new();

    /// <summary>Ticks whose hashes were compared and matched.</summary>
    public int Matched { get; private set; }

    /// <summary>Last tick compared (matched or not), -1 if none.</summary>
    public int LastCompared { get; private set; } = -1;

    /// <summary>The first mismatch, if any.</summary>
    public HashMismatch? FirstMismatch { get; private set; }

    /// <summary>Records a report. Returns a mismatch when this report completes a tick whose hashes differ.</summary>
    public HashMismatch? Record(int player, int tick, ulong hash)
    {
        if (!_players.Contains(player) || tick <= LastCompared && !_reports.ContainsKey(tick))
            return null;
        if (!_reports.TryGetValue(tick, out var reports))
            _reports[tick] = reports = new Dictionary<int, ulong>();
        reports[player] = hash;
        return TryCompare(tick);
    }

    /// <summary>The hash a player reported for a tick still being collected (tests, final reports).</summary>
    public ulong? Reported(int player, int tick) =>
        _reports.TryGetValue(tick, out var reports) && reports.TryGetValue(player, out var hash) ? hash : null;

    /// <summary>A player left: their reports are no longer waited for (pending ticks are compared without them).</summary>
    public HashMismatch? Remove(int player)
    {
        if (!_players.Remove(player))
            return null;
        HashMismatch? first = null;
        foreach (var tick in _reports.Keys.ToList())
        {
            _reports[tick].Remove(player);
            first ??= TryCompare(tick);
        }

        return first;
    }

    private HashMismatch? TryCompare(int tick)
    {
        var reports = _reports[tick];
        if (!_players.All(reports.ContainsKey))
            return null;
        _reports.Remove(tick);
        LastCompared = System.Math.Max(LastCompared, tick);
        if (reports.Values.Distinct().Count() <= 1)
        {
            Matched++;
            return null;
        }

        var mismatch = new HashMismatch(tick, reports);
        FirstMismatch ??= mismatch;
        return mismatch;
    }
}
