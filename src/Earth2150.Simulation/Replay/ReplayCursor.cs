namespace Earth2150.Simulation.Replay;

/// <summary>The first checkpoint whose state hash differs from the recording.</summary>
public sealed record Desync(int Tick, ulong Expected, ulong Actual)
{
    public override string ToString() =>
        $"desync at tick {Tick} ({Tick / (double)SimWorld.TicksPerSecond:0.#} s): expected {CommandLog.Hex(Expected)}, got {CommandLog.Hex(Actual)}";
}

/// <summary>
/// Plays a <see cref="CommandLog"/> back into a world rebuilt from the same launch. Per tick, before the step:
/// <see cref="Feed"/> issues the inputs recorded for the world's tick, then <see cref="Verify"/> compares the state
/// hash with the recorded checkpoint. Computer players and mission scripts are not in the log; they run on the same
/// tick hooks as in the recorded game and reproduce their own commands.
/// </summary>
public sealed class ReplayCursor(CommandLog log)
{
    private int _next;

    public CommandLog Log => log;

    /// <summary>True while <see cref="Feed"/> issues recorded commands (a command gate lets these through).</summary>
    public bool Feeding { get; private set; }

    /// <summary>
    /// Worlds stepped in lockstep with the main one (a campaign mission's home base): entries with a
    /// <see cref="LogEntry.World"/> other than 0 are issued there. Without a resolver (or an unknown world) they are skipped.
    /// </summary>
    public Func<int, SimWorld?>? LinkedWorld { get; set; }

    /// <summary>Recorded inputs not yet fed.</summary>
    public int Remaining => log.Entries.Count - _next;

    /// <summary>Whether the world reached the end of the recording.</summary>
    public bool AtEnd(SimWorld world) => world.Tick >= log.EndTick;

    /// <summary>
    /// Issues the commands recorded for the world's current tick (and any earlier ones not fed yet) in their recorded
    /// order; markers go to <paramref name="onMarker"/>. Returns the number of entries fed.
    /// </summary>
    public int Feed(SimWorld world, Action<LogEntry>? onMarker = null)
    {
        var fed = 0;
        Feeding = true;
        try
        {
            while (_next < log.Entries.Count && log.Entries[_next].Tick <= world.Tick)
            {
                var entry = log.Entries[_next++];
                fed++;
                if (entry.Command != null)
                    (entry.World == 0 ? world : LinkedWorld?.Invoke(entry.World))?.Issue(entry.Command);
                if (entry.Marker != null)
                    onMarker?.Invoke(entry);
            }
        }
        finally
        {
            Feeding = false;
        }

        return fed;
    }

    /// <summary>
    /// Compares the world with the recording at its current tick: the checkpoint of that tick, and the end hash at
    /// <see cref="CommandLog.EndTick"/>. Returns the mismatch, or null (also when there is nothing to compare).
    /// </summary>
    public Desync? Verify(SimWorld world)
    {
        var hasCheckpoint = log.Checkpoints.TryGetValue(world.Tick, out var expected);
        var atEnd = world.Tick == log.EndTick && log.EndHash != 0;
        if (!hasCheckpoint && !atEnd)
            return null;
        var actual = world.StateHash();
        if (hasCheckpoint && actual != expected)
            return new Desync(world.Tick, expected, actual);
        if (atEnd && actual != log.EndHash)
            return new Desync(world.Tick, log.EndHash, actual);
        return null;
    }

    /// <summary>
    /// Sim-only playback up to <paramref name="toTick"/>: per tick feed, verify, step, then <paramref name="afterStep"/>
    /// (where computer players and scripts would run). Feeds and verifies <paramref name="toTick"/> itself without
    /// stepping it. Returns the first desync, or null.
    /// </summary>
    public Desync? PlayTo(SimWorld world, int toTick, Action? afterStep = null, Action<LogEntry>? onMarker = null)
    {
        while (true)
        {
            Feed(world, onMarker);
            if (Verify(world) is { } desync)
                return desync;
            if (world.Tick >= toTick)
                return null;
            world.Step();
            afterStep?.Invoke();
        }
    }
}

/// <summary>
/// Records the live inputs of a game into a <see cref="CommandLog"/> through <see cref="SimWorld.CommandGate"/>.
/// <see cref="IsLiveInput"/> tells live input (human players, recorded) from commands the simulation side issues
/// itself during its tick hooks (computer players, mission scripts: regenerated on replay, not recorded). Call
/// <see cref="BeginTick"/> right before each step to take checkpoints.
/// </summary>
public sealed class CommandRecorder
{
    public CommandRecorder(CommandLog? log = null) => Log = log ?? new CommandLog();

    public CommandLog Log { get; }

    /// <summary>Whether a command issued right now is live input (default: everything).</summary>
    public Func<bool> IsLiveInput { get; set; } = () => true;

    /// <summary>
    /// Whether a live command is recorded (default: all). The game records only its human players' commands: a computer
    /// player that issued commands outside the tick hooks regenerates them on replay and must not be recorded twice.
    /// </summary>
    public Func<Command, bool> IsRecorded { get; set; } = _ => true;

    /// <summary>Replay being fed into the same world: its commands pass the gate without being recorded again.</summary>
    public ReplayCursor? Feeder { get; set; }

    /// <summary>Drops live input instead of recording it (watching a replay).</summary>
    public bool BlockLiveInput { get; set; }

    /// <summary>Paused recording (e.g. while a debug setup issues commands).</summary>
    public bool Suspended { get; set; }

    /// <summary>Live commands recorded so far.</summary>
    public int Recorded { get; private set; }

    /// <summary>Commands let through without recording (issued by the simulation side: scripts, computer players).</summary>
    public int NotRecorded { get; private set; }

    public void Attach(SimWorld world) => world.CommandGate = command => Gate(world, command, 0);

    /// <summary>
    /// Records the live input of a world that steps in lockstep with <paramref name="clock"/> (the main world): its
    /// commands go into the same log, at the main world's tick, tagged with <paramref name="worldIndex"/>.
    /// </summary>
    public void AttachLinked(SimWorld linked, int worldIndex, SimWorld clock) => linked.CommandGate = command => Gate(clock, command, worldIndex);

    public static void Detach(SimWorld world) => world.CommandGate = null;

    private bool Gate(SimWorld world, Command command, int worldIndex)
    {
        if (Feeder?.Feeding == true || Suspended)
            return true;
        if (!IsLiveInput() || !IsRecorded(command))
        {
            NotRecorded++;
            return true;
        }

        if (BlockLiveInput)
            return false;
        Log.Record(world.Tick, command, worldIndex);
        Recorded++;
        return true;
    }

    /// <summary>Records a non-command input (handled by the game on replay).</summary>
    public void Marker(SimWorld world, string marker, string? data = null)
    {
        if (!Suspended && !BlockLiveInput && Feeder?.Feeding != true)
            Log.RecordMarker(world.Tick, marker, data);
    }

    /// <summary>Takes the checkpoint of the world's tick when one is due. Call right before each step.</summary>
    public void BeginTick(SimWorld world)
    {
        if (Log.IsCheckpointTick(world.Tick) && !Log.Checkpoints.ContainsKey(world.Tick))
            Log.Checkpoint(world.Tick, world.StateHash());
    }

    /// <summary>A copy of the log ending at the world's current tick, with its state hash (for writing a save).</summary>
    public CommandLog Snapshot(SimWorld world)
    {
        var copy = Log.Clone();
        copy.EndTick = world.Tick;
        copy.EndHash = world.StateHash();
        return copy;
    }
}
