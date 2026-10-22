using System.Text.Json;
using System.Text.Json.Nodes;
using Earth2150.Formats.Par;

namespace Earth2150.UI.Designer;

/// <summary>A player-made unit design from the Konstruktionszentrum.</summary>
public sealed record CustomDesign(ParFaction Faction, string Name, string Blueprint);

/// <summary>
/// JSON form of the custom designs (Godot-free, so tests can check it):
/// <c>{"version":1,"designs":[{"faction":"ED","name":"Kaukasus Laser","blueprint":"EDUHT3 # EDWHL3@EDWSL3"}]}</c>.
/// </summary>
public static class DesignFile
{
    public const int FormatVersion = 1;

    public static string Serialize(IEnumerable<CustomDesign> designs)
    {
        var list = new JsonArray();
        foreach (var d in designs)
            list.Add(new JsonObject { ["faction"] = d.Faction.ToString(), ["name"] = d.Name, ["blueprint"] = d.Blueprint });
        return new JsonObject { ["version"] = FormatVersion, ["designs"] = list }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// Reads designs, skipping malformed entries and repeated blueprints of a faction (each reason goes to
    /// <paramref name="warnings"/>). Legality against the rules is the caller's business.
    /// </summary>
    public static List<CustomDesign> Parse(string json, List<string> warnings)
    {
        var designs = new List<CustomDesign>();
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException e)
        {
            warnings.Add($"not JSON: {e.Message}");
            return designs;
        }

        if (root?["designs"] is not JsonArray entries)
        {
            warnings.Add("no \"designs\" list");
            return designs;
        }

        foreach (var entry in entries)
        {
            var faction = Text(entry, "faction");
            var name = Text(entry, "name")?.Trim();
            var blueprint = Text(entry, "blueprint")?.Trim();
            if (!Enum.TryParse<ParFaction>(faction, ignoreCase: true, out var f) || f == ParFaction.Neutral || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(blueprint))
            {
                warnings.Add($"skipped malformed entry {entry?.ToJsonString()}");
                continue;
            }

            if (designs.Any(d => d.Faction == f && d.Blueprint == blueprint))
            {
                warnings.Add($"skipped repeated design {blueprint}");
                continue;
            }

            designs.Add(new CustomDesign(f, name, blueprint));
        }

        return designs;
    }

    private static string? Text(JsonNode? node, string key) =>
        node is JsonObject o && o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
