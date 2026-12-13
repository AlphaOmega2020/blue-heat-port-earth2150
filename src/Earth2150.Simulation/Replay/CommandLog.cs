using System.Globalization;
using System.Text.Json;

namespace Earth2150.Simulation.Replay;

/// <summary>
/// One recorded input: a command issued at <see cref="Tick"/> (applied by the step that starts at that tick), or a
/// marker for an input that is not a command (e.g. the mission's "end mission" button), handled by the game.
/// <see cref="World"/> addresses the world the command was issued to when a game runs several worlds in lockstep (0 = the
/// main world; a campaign mission's home base is 1, see <see cref="ReplayCursor.LinkedWorld"/>).
/// </summary>
public sealed record LogEntry(int Tick, Command? Command, string? Marker = null, string? Data = null, int World = 0);

/// <summary>
/// The inputs of a game in order, plus <see cref="SimWorld.StateHash"/> checkpoints. Together with the launch
/// settings this is a save game and a replay: the simulation, the mission scripts and the computer players are
/// deterministic, so rebuilding the level and feeding the same inputs at the same ticks reproduces the game.
/// <para>Tick convention (see <see cref="ReplayCursor"/>): before the step that starts at tick T, the inputs recorded at
/// T are applied in order, then the checkpoint of T (the state hash at that point) is taken or verified.</para>
/// </summary>
public sealed class CommandLog
{
    /// <summary>Checkpoint spacing: every 10 s of game time.</summary>
    public const int DefaultCheckpointInterval = 10 * SimWorld.TicksPerSecond;

    private readonly List<LogEntry> _entries = [];
    private readonly SortedDictionary<int, ulong> _checkpoints = new();

    public IReadOnlyList<LogEntry> Entries => _entries;
    public IReadOnlyDictionary<int, ulong> Checkpoints => _checkpoints;
    public int CheckpointInterval { get; init; } = DefaultCheckpointInterval;

    /// <summary>The tick the recording ends at (the world's tick when it was saved).</summary>
    public int EndTick { get; set; }

    /// <summary>State hash at <see cref="EndTick"/> after its inputs (0 = none).</summary>
    public ulong EndHash { get; set; }

    public void Record(int tick, Command command, int world = 0) => Add(new LogEntry(tick, command, World: world));

    public void RecordMarker(int tick, string marker, string? data = null) => Add(new LogEntry(tick, null, marker, data));

    private void Add(LogEntry entry)
    {
        if (_entries.Count > 0 && entry.Tick < _entries[^1].Tick)
            throw new InvalidOperationException($"log entries must be in tick order ({entry.Tick} after {_entries[^1].Tick})");
        _entries.Add(entry);
        EndTick = System.Math.Max(EndTick, entry.Tick);
    }

    public void Checkpoint(int tick, ulong hash)
    {
        _checkpoints[tick] = hash;
        EndTick = System.Math.Max(EndTick, tick);
    }

    public bool IsCheckpointTick(int tick) => tick > 0 && tick % CheckpointInterval == 0;

    /// <summary>A copy of the log (the recorder keeps going while a copy is written to disk).</summary>
    public CommandLog Clone()
    {
        var copy = new CommandLog { CheckpointInterval = CheckpointInterval, EndTick = EndTick, EndHash = EndHash };
        copy._entries.AddRange(_entries);
        foreach (var (tick, hash) in _checkpoints)
            copy._checkpoints[tick] = hash;
        return copy;
    }

    // ------------------------------------------------------------------------------------------------ JSON

    /// <summary>
    /// Writes the log as a JSON object:
    /// <c>{"interval":200,"endTick":N,"endHash":"hex","entries":[{"t":12,"c":{command}},{"t":30,"w":1,"c":{command}},{"t":40,"m":"EndMission"}],"checkpoints":[[200,"hex"],...]}</c>
    /// (<c>"w"</c>: the world of a linked world's command, omitted for the main world).
    /// </summary>
    public void Write(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteNumber("interval", CheckpointInterval);
        writer.WriteNumber("endTick", EndTick);
        writer.WriteString("endHash", Hex(EndHash));
        writer.WriteStartArray("entries");
        foreach (var entry in _entries)
        {
            writer.WriteStartObject();
            writer.WriteNumber("t", entry.Tick);
            if (entry.World != 0)
                writer.WriteNumber("w", entry.World);
            if (entry.Command != null)
            {
                writer.WritePropertyName("c");
                CommandCodec.Write(writer, entry.Command);
            }

            if (entry.Marker != null)
                writer.WriteString("m", entry.Marker);
            if (entry.Data != null)
                writer.WriteString("d", entry.Data);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("checkpoints");
        foreach (var (tick, hash) in _checkpoints)
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(tick);
            writer.WriteStringValue(Hex(hash));
            writer.WriteEndArray();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>
    /// Reads a log written by <see cref="Write"/>. Damaged input (a hand-edited or cut-off save) throws
    /// <see cref="InvalidDataException"/>, <see cref="FormatException"/> or one of the JSON reader's errors
    /// (<see cref="JsonException"/>, <see cref="InvalidOperationException"/>, <see cref="KeyNotFoundException"/>), never an
    /// overflow or an index error, so the save list can skip such a file.
    /// </summary>
    public static CommandLog Read(JsonElement element)
    {
        var log = new CommandLog
        {
            CheckpointInterval = element.TryGetProperty("interval", out var interval) ? interval.GetInt32() : DefaultCheckpointInterval,
        };
        if (log.CheckpointInterval <= 0)
            throw new InvalidDataException($"checkpoint interval {log.CheckpointInterval} is not positive");
        foreach (var item in element.GetProperty("entries").EnumerateArray())
        {
            var tick = item.GetProperty("t").GetInt32();
            var command = item.TryGetProperty("c", out var c) ? CommandCodec.Read(c) : null;
            var marker = item.TryGetProperty("m", out var m) ? m.GetString() : null;
            var data = item.TryGetProperty("d", out var d) ? d.GetString() : null;
            var world = item.TryGetProperty("w", out var w) ? w.GetInt32() : 0;
            log.Add(new LogEntry(tick, command, marker, data, world));
        }

        foreach (var item in element.GetProperty("checkpoints").EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != 2)
                throw new InvalidDataException($"checkpoint {CommandCodec.Clip(item.GetRawText())} is not a [tick, hash] pair");
            log._checkpoints[item[0].GetInt32()] = ParseHex(item[1].GetString());
        }

        log.EndTick = element.TryGetProperty("endTick", out var end) ? end.GetInt32() : log.EndTick;
        log.EndHash = element.TryGetProperty("endHash", out var endHash) ? ParseHex(endHash.GetString()) : 0;
        return log;
    }

    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
            Write(writer);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    public static CommandLog FromJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Read(document.RootElement);
    }

    public static string Hex(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>
    /// Reads a hash written by <see cref="Hex"/> (empty = 0). It accepts what <c>ulong.Parse</c> with <see cref="NumberStyles.HexNumber"/>
    /// accepted (surrounding whitespace, upper case, short values, leading zeros); a value above 64 bits or text that is not hex
    /// throws <see cref="FormatException"/>, where Parse threw an <see cref="OverflowException"/> for the former.
    /// </summary>
    public static ulong ParseHex(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;
        // TryParse rather than Parse: Parse's OverflowException for a value above 64 bits is not what the save list's catch
        // (SaveStore.Read) expects from a damaged file.
        if (!ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
            throw new FormatException($"'{CommandCodec.Clip(text)}' is not a 64-bit hex value");
        return value;
    }
}
