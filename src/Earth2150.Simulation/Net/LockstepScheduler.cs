namespace Earth2150.Simulation.Net;

/// <summary>One peer's commands for one turn (possibly none: empty batches are sent too, so peers know a turn is complete).</summary>
public sealed record TurnBatch(int Player, int Turn, IReadOnlyList<Command> Commands);

/// <summary>
/// Deterministic lockstep turn scheduling (see docs/ROADMAP.md, M9). Every peer runs the same simulation; only the human
/// players' commands travel. Time is cut into turns of <see cref="TurnTicks"/> ticks. A command the local player gives
/// is not applied at once: it goes into the local outbox (<see cref="Submit"/>), and <see cref="Flush"/> closes it into
/// the batch for a turn <c>delay</c> turns ahead of the local simulation, which is sent to every peer. Each peer sends
/// a contiguous stream of batches (turn 0, 1, 2, ..., empty ones included), so a turn is complete once every playing
/// peer's batch for it is known (<see cref="IsComplete"/>). The simulation may only step the ticks of complete turns
/// (<see cref="StepLimit"/>), and at the first tick of a turn all of its commands are issued in a canonical order:
/// player id ascending, then each batch's own order (<see cref="TakeTurn"/>). Computer players and mission scripts are
/// not part of this: they run on every peer and issue the same commands there.
/// <para>The delay may change while playing (adaptive to the measured round trip): <see cref="Flush"/> always continues
/// the contiguous stream from the last sent turn, so a longer delay sends a few extra (empty) batches at once and a
/// shorter one waits until the turn catches up.</para>
/// <para>A player who leaves (<see cref="MarkLeft"/>) has no batches from the given turn on; that turn and later ones do
/// not wait for them. Peers must agree on that turn (the host decides it from what it has received and announces it).</para>
/// </summary>
public sealed class LockstepScheduler
{
    /// <summary>Ticks per turn: 2 ticks = 100 ms at 20 Hz.</summary>
    public const int DefaultTurnTicks = 2;
    /// <summary>Highest allowed input delay in turns.</summary>
    public const int MaxDelay = 10;

    private readonly SortedSet<int> _players;
    private readonly Dictionary<int, Dictionary<int, IReadOnlyList<Command>>> _batches = new();
    private readonly Dictionary<int, int> _contiguous = new(); // player -> highest turn up to which all batches arrived
    private readonly Dictionary<int, int> _leftFrom = new();
    private readonly List<Command> _outbox = [];
    private int _lastSent = -1;
    private int _taken = -1;

    public LockstepScheduler(IEnumerable<int> players, int localPlayer, int turnTicks = DefaultTurnTicks)
    {
        if (turnTicks < 1)
            throw new ArgumentOutOfRangeException(nameof(turnTicks));
        _players = new SortedSet<int>(players) { localPlayer };
        LocalPlayer = localPlayer;
        TurnTicks = turnTicks;
        foreach (var player in _players)
        {
            _batches[player] = new Dictionary<int, IReadOnlyList<Command>>();
            _contiguous[player] = -1;
        }
    }

    public int TurnTicks { get; }
    public int LocalPlayer { get; }

    /// <summary>The human players in the lockstep, ascending (the canonical order).</summary>
    public IReadOnlyCollection<int> Players => _players;

    /// <summary>Last turn the local player has sent a batch for (-1: none yet).</summary>
    public int LastSentTurn => _lastSent;

    /// <summary>Local commands waiting for their batch.</summary>
    public int Outbox => _outbox.Count;

    /// <summary>Commands executed so far (all players).</summary>
    public int Executed { get; private set; }

    public int TurnOf(int tick) => tick / TurnTicks;

    public bool IsTurnStart(int tick) => tick % TurnTicks == 0;

    public bool HasLeft(int player) => _leftFrom.ContainsKey(player);

    /// <summary>Whether <paramref name="player"/> still sends batches for <paramref name="turn"/>.</summary>
    public bool Plays(int player, int turn) => _players.Contains(player) && (!_leftFrom.TryGetValue(player, out var from) || turn < from);

    /// <summary>A local command for a later turn (the next <see cref="Flush"/> puts it into a batch).</summary>
    public void Submit(Command command)
    {
        if (command.Player != LocalPlayer)
            throw new ArgumentException($"command of player {command.Player} submitted by player {LocalPlayer}");
        _outbox.Add(command);
    }

    /// <summary>
    /// Closes the local batches up to turn <paramref name="currentTurn"/> + <paramref name="delay"/>: every turn after
    /// the last sent one gets a batch (empty except the last, which takes the outbox). Returns them for sending; they are
    /// also kept as the local player's own batches. Returns nothing while the stream is already that far ahead (the
    /// outbox then waits).
    /// </summary>
    public IReadOnlyList<TurnBatch> Flush(int currentTurn, int delay)
    {
        delay = System.Math.Clamp(delay, 1, MaxDelay);
        var target = currentTurn + delay;
        if (target <= _lastSent || HasLeft(LocalPlayer))
            return [];
        var batches = new List<TurnBatch>(target - _lastSent);
        for (var turn = System.Math.Max(_lastSent + 1, _taken + 1); turn <= target; turn++)
        {
            IReadOnlyList<Command> commands = turn == target && _outbox.Count > 0 ? _outbox.ToArray() : [];
            var batch = new TurnBatch(LocalPlayer, turn, commands);
            Store(batch);
            batches.Add(batch);
        }

        _outbox.Clear();
        _lastSent = target;
        return batches;
    }

    /// <summary>
    /// A peer's batch. Returns false if it is ignored: unknown player, a turn already executed or after the player left,
    /// or a duplicate. Commands of other players in it are dropped (a peer only commands its own player).
    /// </summary>
    public bool Receive(TurnBatch batch)
    {
        if (batch.Player == LocalPlayer || !_players.Contains(batch.Player) || batch.Turn <= _taken || !Plays(batch.Player, batch.Turn))
            return false;
        if (_batches[batch.Player].ContainsKey(batch.Turn))
            return false;
        var commands = batch.Commands.All(c => c.Player == batch.Player) ? batch.Commands : batch.Commands.Where(c => c.Player == batch.Player).ToArray();
        Store(batch with { Commands = commands });
        return true;
    }

    private void Store(TurnBatch batch)
    {
        _batches[batch.Player][batch.Turn] = batch.Commands;
        var contiguous = _contiguous[batch.Player];
        while (_batches[batch.Player].ContainsKey(contiguous + 1) || contiguous + 1 <= _taken)
            contiguous++;
        _contiguous[batch.Player] = contiguous;
    }

    /// <summary>Highest turn up to which every batch of <paramref name="player"/> is known (the host's cut-off when they leave).</summary>
    public int ReceivedThrough(int player) => _contiguous.GetValueOrDefault(player, -1);

    /// <summary>Whether every playing peer's batch for <paramref name="turn"/> is known.</summary>
    public bool IsComplete(int turn)
    {
        if (turn <= _taken)
            return true;
        foreach (var player in _players)
        {
            if (Plays(player, turn) && !_batches[player].ContainsKey(turn))
                return false;
        }

        return true;
    }

    /// <summary>The players whose batch for <paramref name="turn"/> is missing ("waiting for ...").</summary>
    public IReadOnlyList<int> Missing(int turn) =>
        turn <= _taken ? [] : _players.Where(p => Plays(p, turn) && !_batches[p].ContainsKey(turn)).ToList();

    /// <summary>
    /// The first tick the simulation may not step yet, seen from <paramref name="tick"/>: the first tick of the first
    /// incomplete turn. Equal to <paramref name="tick"/> means stalled.
    /// </summary>
    public int StepLimit(int tick)
    {
        var turn = TurnOf(tick);
        while (IsComplete(turn))
            turn++;
        return System.Math.Max(tick, turn * TurnTicks);
    }

    /// <summary>
    /// The commands of a complete turn in canonical order (player ascending, then batch order), forgetting the turn.
    /// Turns must be taken in order. Throws if the turn is incomplete (the caller stepped past <see cref="StepLimit"/>).
    /// </summary>
    public IReadOnlyList<Command> TakeTurn(int turn)
    {
        if (turn != _taken + 1)
            throw new InvalidOperationException($"turn {turn} taken out of order (last {_taken})");
        if (!IsComplete(turn))
            throw new InvalidOperationException($"turn {turn} is incomplete: waiting for {string.Join(", ", Missing(turn))}");
        var commands = new List<Command>();
        foreach (var player in _players)
        {
            if (_batches[player].Remove(turn, out var batch) && Plays(player, turn))
                commands.AddRange(batch);
        }

        _taken = turn;
        Executed += commands.Count;
        return commands;
    }

    /// <summary>Last turn taken (-1: none).</summary>
    public int TakenTurn => _taken;

    /// <summary>
    /// <paramref name="player"/> left: batches from <paramref name="fromTurn"/> on are not waited for (and dropped).
    /// Every peer must use the same turn. Ignored for turns already taken (too late to agree; the caller's bug).
    /// </summary>
    public void MarkLeft(int player, int fromTurn)
    {
        if (!_players.Contains(player))
            return;
        fromTurn = System.Math.Max(fromTurn, _taken + 1);
        if (_leftFrom.TryGetValue(player, out var known) && known <= fromTurn)
            return;
        _leftFrom[player] = fromTurn;
        foreach (var turn in _batches[player].Keys.Where(t => t >= fromTurn).ToList())
            _batches[player].Remove(turn);
        if (player == LocalPlayer)
            _outbox.Clear();
    }

    /// <summary>The turn from which <paramref name="player"/> has left, or null.</summary>
    public int? LeftFrom(int player) => _leftFrom.TryGetValue(player, out var from) ? from : null;
}
