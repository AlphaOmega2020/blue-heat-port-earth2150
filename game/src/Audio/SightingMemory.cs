using System.Text.Json;

namespace Earth2150.Audio;

/// <summary>
/// What the local player has seen of one world, so that <see cref="VoicePresenter"/> does not report it again: the enemy
/// units, the enemies whose main base was found, and the artefacts. Kept in save games, since the replayed inputs do not
/// tell which world of a campaign was shown. Engine-free (tests link it); presentation only.
/// </summary>
public sealed class SightingMemory
{
    /// <summary>The tick an enemy unit was last in sight, by unit id.</summary>
    public Dictionary<int, int> Units { get; } = [];

    /// <summary>The players whose main base was found.</summary>
    public HashSet<int> MainBases { get; } = [];

    /// <summary>The ids of the artefacts found.</summary>
    public HashSet<int> Artefacts { get; } = [];

    /// <summary>The memory of <paramref name="player"/> as a JSON object, without the units last seen before <paramref name="oldestTick"/>.</summary>
    public string ToJson(int player, int oldestTick)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("player", player);
            w.WriteStartArray("units"); // id, tick, id, tick, ...
            foreach (var (id, tick) in Units.Where(u => u.Value >= oldestTick).OrderBy(u => u.Key))
            {
                w.WriteNumberValue(id);
                w.WriteNumberValue(tick);
            }

            w.WriteEndArray();
            Write(w, "bases", MainBases);
            Write(w, "artefacts", Artefacts);
            w.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Replaces the memory with that of <paramref name="json"/> (from <see cref="ToJson"/>). Returns false and keeps it as
    /// it was when the text is not such an object (saves from before it was kept have none) or another player's than
    /// <paramref name="player"/> (<c>--player</c> loads a save as another one). Units seen at no
    /// possible tick, after <paramref name="now"/> or before 0 (a damaged file), are left out: they would not be reported
    /// when they come into sight.
    /// </summary>
    public bool Restore(string? json, int player, int now)
    {
        if (string.IsNullOrWhiteSpace(json))
            return false;
        List<int> units, bases, artefacts;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (Read(document.RootElement, "units") is not { } u || u.Count % 2 != 0 || Read(document.RootElement, "bases") is not { } b ||
                Read(document.RootElement, "artefacts") is not { } a || !document.RootElement.TryGetProperty("player", out var of) ||
                of.ValueKind != JsonValueKind.Number || !of.TryGetInt32(out var id) || id != player)
                return false;
            (units, bases, artefacts) = (u, b, a);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) // the latter: a name that is no valid text
        {
            return false;
        }

        Units.Clear();
        for (var i = 0; i < units.Count; i += 2)
        {
            if (units[i + 1] >= 0 && units[i + 1] <= now)
                Units[units[i]] = units[i + 1];
        }

        MainBases.Clear();
        MainBases.UnionWith(bases);
        Artefacts.Clear();
        Artefacts.UnionWith(artefacts);
        return true;
    }

    private static void Write(Utf8JsonWriter w, string name, HashSet<int> values)
    {
        w.WriteStartArray(name);
        foreach (var value in values.Order())
            w.WriteNumberValue(value);
        w.WriteEndArray();
    }

    private static List<int>? Read(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
            return null;
        List<int> values = [];
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var value))
                return null;
            values.Add(value);
        }

        return values;
    }
}
