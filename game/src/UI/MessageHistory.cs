using System.Globalization;
using System.Text.Json;
using Godot;

namespace Earth2150.UI;

/// <summary>What an entry of the message history is.</summary>
public enum HistoryKind
{
    /// <summary>A message from command (a mission briefing or message box): its whole text can be read again.</summary>
    Message,
    /// <summary>A console line of the mission script.</summary>
    Console,
    /// <summary>An alert: attack, loss, enemy sighted, a unit calling for help.</summary>
    Alert,
    /// <summary>An advisor note: unit or building ready, research done, shortages, transporters.</summary>
    Note,
}

/// <summary>The world of a two-world campaign game an entry came from (None: the game has one world).</summary>
public enum HistoryWorld
{
    None,
    Mission,
    Base,
}

/// <summary>Colour of an entry (the HUD's feedback colours).</summary>
public enum HistoryTone
{
    Info,
    Good,
    Warn,
    Bad,
    Power,
    Credits,
}

/// <summary>
/// One entry: its kind, the game time it came at (ticks, as the HUD clock counts them; negative: unknown), the line shown
/// in the list, the world, the sender and whole text of a message from command, and the place an alert happened at
/// (Godot world coordinates).
/// </summary>
public sealed record HistoryEntry(HistoryKind Kind, long GameTicks, string Line, HistoryWorld World = HistoryWorld.None, string? Title = null,
    string? Text = null, Vector3? At = null, HistoryTone Tone = HistoryTone.Info)
{
    /// <summary>Number of the entry within its history (grows with every entry; given by <see cref="MessageHistory.Add"/>).</summary>
    public long Id { get; init; }

    /// <summary>Whether there is more to read than the line (the whole message).</summary>
    public bool HasText => !string.IsNullOrWhiteSpace(Text) && Text.Trim() != Line;

    public bool HasLocation => At != null;
}

/// <summary>
/// The message history of a game (<see cref="HudMessageLog"/> shows it): the last <see cref="Capacity"/> entries, newest
/// first, a count of those not read yet, and a JSON form for save games. Engine-free (tests link it); presentation only.
/// </summary>
public sealed class MessageHistory
{
    /// <summary>How many entries are kept: the oldest goes when a new one comes.</summary>
    public const int DefaultCapacity = 50;

    private readonly List<HistoryEntry> _entries = []; // oldest first
    private long _nextId = 1;

    public MessageHistory(int capacity = DefaultCapacity) => Capacity = Math.Max(1, capacity);

    public int Capacity { get; }

    public int Count => _entries.Count;

    /// <summary>Entries added since the history was last read (<see cref="MarkRead"/>), at most <see cref="Count"/>.</summary>
    public int Unread { get; private set; }

    /// <summary>Grows with every change (for the panel to rebuild its rows).</summary>
    public int Version { get; private set; }

    /// <summary>The entries, newest first.</summary>
    public IReadOnlyList<HistoryEntry> NewestFirst
    {
        get
        {
            var list = new List<HistoryEntry>(_entries.Count);
            for (var i = _entries.Count - 1; i >= 0; i--)
                list.Add(_entries[i]);
            return list;
        }
    }

    /// <summary>The newest entry, or null.</summary>
    public HistoryEntry? Newest => _entries.Count > 0 ? _entries[^1] : null;

    /// <summary>Adds an entry (numbered); the oldest goes when the history is full. Returns the entry as stored.</summary>
    public HistoryEntry Add(HistoryEntry entry)
    {
        var stored = entry with { Id = _nextId++ };
        _entries.Add(stored);
        if (_entries.Count > Capacity)
            _entries.RemoveRange(0, _entries.Count - Capacity);
        Unread = Math.Min(Unread + 1, _entries.Count);
        Version++;
        return stored;
    }

    public void MarkRead()
    {
        if (Unread == 0)
            return;
        Unread = 0;
        Version++;
    }

    public void Clear()
    {
        _entries.Clear();
        Unread = 0;
        Version++;
    }

    // ------------------------------------------------------------------ save games

    /// <summary>The entries as a JSON array, oldest first (save games: <c>"messages"</c>).</summary>
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartArray();
            foreach (var e in _entries)
            {
                w.WriteStartObject();
                w.WriteString("kind", Name(e.Kind));
                w.WriteNumber("ticks", e.GameTicks);
                w.WriteString("line", e.Line);
                if (e.World != HistoryWorld.None)
                    w.WriteString("world", Name(e.World));
                if (e.Tone != HistoryTone.Info)
                    w.WriteString("tone", Name(e.Tone));
                if (e.Title != null)
                    w.WriteString("title", e.Title);
                if (e.Text != null)
                    w.WriteString("text", e.Text);
                if (e.At is { } at)
                {
                    w.WriteStartArray("at");
                    w.WriteNumberValue(Math.Round(at.X, 3));
                    w.WriteNumberValue(Math.Round(at.Y, 3));
                    w.WriteNumberValue(Math.Round(at.Z, 3));
                    w.WriteEndArray();
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Replaces the entries with those of <paramref name="json"/> (from <see cref="ToJson"/>), all read. Returns false and
    /// keeps the history as it was when the text is not such an array; entries it cannot read are skipped.
    /// </summary>
    public bool Restore(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return false;
        List<HistoryEntry> read = [];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return false;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                try
                {
                    if (ReadEntry(item) is { } entry)
                        read.Add(entry);
                }
                catch (InvalidOperationException)
                {
                    // System.Text.Json reports a lone surrogate escaped in a string or a property name this way: skip the entry.
                }
            }
        }
        catch (JsonException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            // Raw text that is no valid UTF-16 (a lone surrogate): JsonDocument.Parse fails when it transcodes the string.
            return false;
        }

        _entries.Clear();
        foreach (var entry in read.Skip(Math.Max(0, read.Count - Capacity)))
            _entries.Add(entry with { Id = _nextId++ });
        Unread = 0;
        Version++;
        return true;
    }

    private static HistoryEntry? ReadEntry(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || Text(item, "line") is not { Length: > 0 } line ||
            !Enum.TryParse<HistoryKind>(Text(item, "kind"), ignoreCase: true, out var kind))
            return null;
        var ticks = item.TryGetProperty("ticks", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt64(out var value) ? value : -1;
        var world = Enum.TryParse<HistoryWorld>(Text(item, "world"), ignoreCase: true, out var w) ? w : HistoryWorld.None;
        var tone = Enum.TryParse<HistoryTone>(Text(item, "tone"), ignoreCase: true, out var c) ? c : HistoryTone.Info;
        Vector3? at = null;
        if (item.TryGetProperty("at", out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() == 3 &&
            Coordinate(a[0], out var x) && Coordinate(a[1], out var y) && Coordinate(a[2], out var z))
            at = new Vector3(x, y, z);
        return new HistoryEntry(kind, ticks, line, world, Text(item, "title"), Text(item, "text"), at, tone);
    }

    // A number that is finite as a float: one beyond the float range would become an infinity, which ToJson cannot write.
    private static bool Coordinate(JsonElement element, out float value)
    {
        value = 0;
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out var d) || !float.IsFinite((float)d))
            return false;
        value = (float)d;
        return true;
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Name<T>(T value) where T : struct, Enum => value.ToString().ToLower(CultureInfo.InvariantCulture);
}
