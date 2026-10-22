using System.Text.RegularExpressions;
using Earth2150.Core;
using Earth2150.Formats.Lnd;
using Earth2150.Formats.Mis;
using Earth2150.Formats.Par;
using Earth2150.World;
using Godot;

namespace Earth2150.Menu;

/// <summary>Menu-facing summary of one original level (Levels\{id}.lnd + .mis).</summary>
public sealed class MapInfo
{
    public required string Id { get; init; }
    /// <summary>Translated name without the "( 4) " player-count prefix of skirmish maps.</summary>
    public required string Name { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int TileSet { get; init; }
    /// <summary>Active start positions (MIS players with the active flag), in player order.</summary>
    public required IReadOnlyList<MisPlayer> StartPositions { get; init; }

    public bool IsSkirmish => Id.StartsWith("_Skirmish", StringComparison.OrdinalIgnoreCase);
    public bool IsCampaign => Id.StartsWith('!');
    public bool IsTutorial => Id.StartsWith("!Tutorial", StringComparison.OrdinalIgnoreCase);
    public bool IsBase => Id.StartsWith("!Base", StringComparison.OrdinalIgnoreCase);

    /// <summary>Campaign missions "!FCM": F faction (1 UCS, 2 ED, 3 LC), C chapter, M mission. Null otherwise.</summary>
    public int? MissionNumber => Id.Length == 4 && Id[0] == '!' && int.TryParse(Id[1..], out var n) ? n : null;

    /// <summary>"2.1" style label for campaign missions (chapter.mission), else empty.</summary>
    public string Code => MissionNumber is { } n ? $"{n / 10 % 10}.{n % 10}" : "";

    /// <summary>Faction of a campaign level (from its id), or null for skirmish maps.</summary>
    public ParFaction? CampaignFaction
    {
        get
        {
            if (MissionNumber is { } n)
                return (n / 100) switch { 1 => ParFaction.UCS, 2 => ParFaction.ED, 3 => ParFaction.LC, _ => null };
            if (!IsCampaign)
                return null;
            if (Id.EndsWith("UCS", StringComparison.OrdinalIgnoreCase)) return ParFaction.UCS;
            if (Id.EndsWith("ED", StringComparison.OrdinalIgnoreCase)) return ParFaction.ED;
            if (Id.EndsWith("LC", StringComparison.OrdinalIgnoreCase)) return ParFaction.LC;
            return null;
        }
    }

    /// <summary>The start position campaign players take: the first slot of the campaign's faction.</summary>
    public MisPlayer? CampaignPlayer => CampaignFaction is { } f
        ? StartPositions.FirstOrDefault(p => p.Race == (int)f) ?? StartPositions.FirstOrDefault()
        : null;

    /// <summary>
    /// Briefing of a campaign mission: the sender line (translateBriefingShort{n}, unless it is just "BEFEHLE:") and
    /// the paragraphs translateBriefing{n}, {n}a, {n}b, ... (ids have gaps; LC missions often have no letter).
    /// </summary>
    public string Briefing
    {
        get
        {
            if (MissionNumber is not { } n)
                return "";
            var body = Collect($"translateBriefing{n}", "\n\n");
            var sender = MenuText.T($"translateBriefingShort{n}", "", raw: true).Trim();
            return sender.Length > 0 && !sender.EndsWith(':') && body.Length > 0 ? sender + "\n\n" + body : body;
        }
    }

    /// <summary>Mission goals (translateGoal{n}, {n}a, {n}b, ...).</summary>
    public IReadOnlyList<string> Goals => MissionNumber is { } n
        ? Collect($"translateGoal{n}", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
        : [];

    private static string Collect(string prefix, string separator)
    {
        var parts = new List<string>();
        foreach (var id in new[] { prefix }.Concat(Enumerable.Range('a', 26).Select(c => prefix + (char)c)))
        {
            var text = MenuText.T(id, "", raw: true).Replace("\r", "").Trim();
            if (text.Length > 0)
                parts.Add(text);
        }

        return string.Join(separator, parts);
    }
}

/// <summary>
/// Catalogue of the installation's levels for the menus (names, sizes, start positions), parsed once (~0.3 s for
/// all 109) and cached, plus cached terrain grids for previews and the background.
/// </summary>
public static partial class LevelCatalog
{
    private static List<MapInfo>? _all;
    private static readonly Dictionary<string, TerrainGrid> Terrains = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<int, Formats.Lnd.TileSet> TileSets = new();

    public static IReadOnlyList<MapInfo> All => _all ??= Scan();

    /// <summary>Skirmish maps, by player count then name.</summary>
    public static IReadOnlyList<MapInfo> Skirmish =>
        All.Where(m => m.IsSkirmish && m.StartPositions.Count >= 2)
            .OrderBy(m => m.StartPositions.Count).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Campaign levels of one faction: tutorial, home base, then the missions in id order.</summary>
    public static IReadOnlyList<MapInfo> Campaign(ParFaction faction) =>
        All.Where(m => m.IsCampaign && m.CampaignFaction == faction)
            .OrderBy(m => m.IsTutorial ? 0 : m.IsBase ? 1 : 2).ThenBy(m => m.MissionNumber ?? 0).ToList();

    public static MapInfo? Find(string id) => All.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Drops cached terrain (e.g. before loading a level).</summary>
    public static void ClearTerrainCache() => Terrains.Clear();

    /// <summary>Heights, tiles and water of a level (auto-tiled like the game), cached.</summary>
    public static TerrainGrid Terrain(string id)
    {
        if (Terrains.TryGetValue(id, out var cached))
            return cached;
        var fs = GameAssets.RequireFiles();
        var land = LndFile.Load(fs, id);
        if (!TileSets.TryGetValue(land.TileSet, out var tiles))
            TileSets[land.TileSet] = tiles = Formats.Lnd.TileSet.Load(fs, land.TileSet);
        var grid = LevelTerrain.Build(land, tiles);
        if (Terrains.Count > 24)
            Terrains.Clear();
        Terrains[id] = grid;
        return grid;
    }

    private static List<MapInfo> Scan()
    {
        var result = new List<MapInfo>();
        if (GameAssets.Files == null)
            return result;
        var fs = GameAssets.Files;
        foreach (var id in LevelLoader.AvailableLevels())
        {
            try
            {
                var land = LndFile.Load(fs, id);
                var mission = MisFile.Load(fs, id);
                result.Add(new MapInfo
                {
                    Id = id,
                    Name = DisplayName(id, land.Name),
                    Width = land.Width,
                    Height = land.Height,
                    TileSet = land.TileSet,
                    StartPositions = mission.Players.Where(p => p.Active).OrderBy(p => p.Index).ToList(),
                });
            }
            catch (Exception e)
            {
                GD.PushWarning($"Menu: level {id} skipped: {e.Message}");
            }
        }

        return result;
    }

    private static string DisplayName(string id, string raw)
    {
        var name = MenuText.T(raw, raw, stripColon: false);
        if (name.StartsWith("translate", StringComparison.OrdinalIgnoreCase))
        {
            // Unresolved in the install's texts (the ED tutorial's "translateTutorialED"): the menu's own word for
            // tutorials, else the level id.
            name = id.StartsWith("!Tutorial", StringComparison.OrdinalIgnoreCase)
                ? MenuText.T("translateGameMenuTutorial", "Tutorial")
                : id.TrimStart('!', '_');
        }
        name = PlayerCountPrefix().Replace(name, "").Trim();
        return name.Length == 0 ? id : name;
    }

    [GeneratedRegex(@"^\(\s*\d+\)\s*")]
    private static partial Regex PlayerCountPrefix();
}
