using Earth2150.Campaigns;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Mission.Campaigns;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// What the globe shows for the level being played: for a campaign level, the campaign's missions where the campaign
/// script registered them (longitude and latitude), coloured by state, with the level being played highlighted; the
/// chapter picks which of the original's seven Earth models is shown. Skirmish maps have no place on the globe.
/// </summary>
public sealed class WorldMap
{
    public required string LevelId { get; init; }
    public ParFaction Faction { get; init; }
    public int Chapter { get; init; } = 1;
    public IReadOnlyList<GlobeMarker> Markers { get; init; } = [];
    /// <summary>The marker of the level being played, or null (skirmish, or a level the campaign doesn't register).</summary>
    public GlobeMarker? Here { get; init; }
    public bool IsCampaign => Here != null;

    public static readonly Color Completed = new(0.45f, 0.95f, 0.5f);
    public static readonly Color Available = new(1f, 0.82f, 0.35f);
    public static readonly Color Upcoming = new(0.6f, 0.75f, 0.9f);
    public static readonly Color Failed = new(1f, 0.4f, 0.35f);
    public static readonly Color Base = new(0.85f, 0.9f, 1f);

    /// <summary>Builds the globe's contents for a level and the local player's faction.</summary>
    public static WorldMap For(string levelId, ParFaction playerFaction)
    {
        var info = LevelCatalog.All.FirstOrDefault(m => m.Id.Equals(levelId, StringComparison.OrdinalIgnoreCase));
        var faction = info?.CampaignFaction ?? playerFaction;
        if (info is not { IsCampaign: true } || StateFor(faction) is not { } state)
            return new WorldMap { LevelId = levelId, Faction = faction };

        var markers = MarkersOf(state, faction, levelId, here: true);
        var chapter = info.MissionNumber is { } n ? n / 10 % 10 : state.Missions.Where(m => state.StatusOf(m) == CampaignMissionStatus.Available).Select(m => m.Chapter).DefaultIfEmpty(1).Max();
        return new WorldMap
        {
            LevelId = levelId, Faction = faction, Chapter = Math.Clamp(chapter, 1, 7), Markers = markers,
            Here = markers.FirstOrDefault(m => m.Highlight),
        };
    }

    /// <summary>
    /// The campaign's opened missions and base worlds as globe markers, coloured by state. <paramref name="highlight"/>
    /// marks one level: as the place being played (<paramref name="here"/>, in the faction's colour) or as the selection.
    /// </summary>
    public static List<GlobeMarker> MarkersOf(CampaignState state, ParFaction faction, string? highlight, bool here = false)
    {
        var markers = new List<GlobeMarker>();
        foreach (var mission in state.Missions)
        {
            var isHighlight = highlight != null && mission.Level.Equals(highlight, StringComparison.OrdinalIgnoreCase);
            var status = state.StatusOf(mission);
            if (!isHighlight && !mission.IsBase && status == CampaignMissionStatus.Locked)
                continue; // the original's globe only showed missions the campaign had opened
            var color = isHighlight && here ? HudStyle.FactionAccent(faction).Lightened(0.25f)
                : mission.IsBase ? Base
                : status switch
                {
                    CampaignMissionStatus.Completed => Completed,
                    CampaignMissionStatus.Failed => Failed,
                    CampaignMissionStatus.Upcoming => Upcoming,
                    CampaignMissionStatus.Locked => Upcoming.Darkened(0.4f),
                    _ => Available,
                };
            // A home base's name already says "Hauptbasis …" (NameOf): no status after it.
            var label = isHighlight && here ? mission.IsBase ? NameOf(mission.Level) : UiText.F("{0}  ·  Einsatzgebiet", NameOf(mission.Level))
                : LevelCatalog.Find(mission.Level)?.IsBase == true ? NameOf(mission.Level)
                : $"{NameOf(mission.Level)}  ·  {StatusText(mission, status)}";
            markers.Add(new GlobeMarker(mission.Level, mission.Longitude, mission.Latitude, color, label, isHighlight,
                mission.Number, status == CampaignMissionStatus.Available && !(isHighlight && here)));
        }

        return markers;
    }

    /// <summary>
    /// Starts an available campaign mission from the globe: in the campaign's home base it loads next to the running base
    /// (<see cref="CampaignWorlds.StartMission"/>); during a mission the choice is closed, as in the original; elsewhere
    /// (free play, direct starts) the campaign goes on from its saved state into the mission. Campaign videos come first.
    /// </summary>
    public static bool StartMission(Node anyNode, ParFaction faction, GlobeMarker marker)
    {
        if (marker is not { Available: true, MissionNumber: { } number })
            return false;
        if (CampaignWorlds.Current is { } worlds)
            return !worlds.HasMission && worlds.StartMission(number);
        try
        {
            var difficulty = CampaignSession.Get(faction)?.Difficulty ?? 1;
            var context = CampaignSession.StartMission(faction, number, difficulty);
            var tree = anyNode.GetTree();
            Campaigns.CutsceneSequence.Play(anyNode, context.VideosBefore, () => GameLaunch.Start(tree, context.Launch));
            return true;
        }
        catch (Exception e)
        {
            GD.PushWarning($"Globe: cannot start {marker.Id}: {e.Message}");
            return false;
        }
    }

    /// <summary>"60° N  ·  60° O" for a place (German compass letters).</summary>
    public static string Coordinates(int longitude, int latitude) =>
        $"{Math.Abs(latitude)}° {(latitude >= 0 ? "N" : "S")}  ·  {Math.Abs(longitude)}° {(longitude >= 0 ? "O" : "W")}";

    public static string NameOf(string levelId)
    {
        var info = LevelCatalog.All.FirstOrDefault(m => m.Id.Equals(levelId, StringComparison.OrdinalIgnoreCase));
        if (info == null)
            return levelId;
        if (info.IsBase)
            return UiText.F("Hauptbasis {0}", info.CampaignFaction);
        return info.Code.Length > 0 ? $"{info.Code} {info.Name}" : info.Name;
    }

    private static string StatusText(CampaignMissionState mission, CampaignMissionStatus status) => mission.IsBase ? UiText.L("Hauptbasis") : status switch
    {
        CampaignMissionStatus.Completed => UiText.L("erfüllt"),
        CampaignMissionStatus.Failed => UiText.L("gescheitert"),
        CampaignMissionStatus.Upcoming => UiText.L("später"),
        CampaignMissionStatus.Available => UiText.L("verfügbar"),
        _ => UiText.L("gesperrt"),
    };

    /// <summary>The campaign being played (started from the campaign page), else the faction's saved or a fresh one.</summary>
    private static CampaignState? StateFor(ParFaction faction)
    {
        if (CampaignSession.Active is { Faction: var active, Runtime: { } runtime } && active == faction)
            return runtime.State;
        try
        {
            return CampaignSession.Get(faction) ?? CampaignSession.Preview(faction);
        }
        catch (Exception e)
        {
            GD.PushWarning($"Globe: no campaign data for {faction}: {e.Message}");
            return null;
        }
    }
}
