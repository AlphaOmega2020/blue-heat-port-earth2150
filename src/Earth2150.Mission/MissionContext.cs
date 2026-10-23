using Earth2150.Formats.Par;
using Earth2150.Formats.Text;

namespace Earth2150.Mission;

/// <summary>How a mission started directly (without its campaign) gets its starting technology.</summary>
public enum ResearchBootstrap
{
    /// <summary>Only what the mission script grants itself.</summary>
    None,
    /// <summary>
    /// Every topic the mission enables during its first tick gets its prerequisites granted (what the campaign would
    /// have researched to get there), plus the campaign/single-player mode gates.
    /// </summary>
    PrerequisitesOfEnabled,
}

/// <summary>Settings for <see cref="MissionRuntime.Create"/>. Everything is optional.</summary>
public sealed class MissionContext
{
    /// <summary>0 easy, 1 medium, 2 hard (GetDifficultyLevel).</summary>
    public int Difficulty { get; init; } = 1;

    /// <summary>Local player override. Default: the campaign's local player, else the first active MIS slot.</summary>
    public int? LocalPlayer { get; init; }

    /// <summary>Localization table; loaded from the installation when null.</summary>
    public LanguageFile? Language { get; init; }

    /// <summary>Original rules (building types, race default units); loaded from the installation when null.</summary>
    public ParDatabase? Rules { get; init; }

    /// <summary>Level → script mapping; built from the campaign scripts when null (cache and reuse it).</summary>
    public MissionCatalog? Catalog { get; init; }

    /// <summary>
    /// Campaign the level is played in (campaign script name, e.g. <c>CampaignUCS</c>). Only needed for the base worlds,
    /// which each campaign registers with its own script; null takes the first registration.
    /// </summary>
    public string? Campaign { get; init; }

    /// <summary>Explicit mission script (game path), bypassing the catalog.</summary>
    public string? ScriptPath { get; init; }

    /// <summary>
    /// Game type for non-campaign levels (<see cref="Mission.GameType.Name"/>): <c>Single\HarvestAndKill</c> in a
    /// single-player skirmish, <c>Arena</c> in multiplayer, run from Scripts\Gametypes\{name}.eco. Null: no script for
    /// skirmish levels.
    /// </summary>
    public string? GameType { get; init; }

    /// <summary>The game type's setup choices, one per <see cref="Mission.GameType.Options"/> entry (null: the script's defaults).</summary>
    public IReadOnlyList<int>? GameTypeOptions { get; init; }

    /// <summary>
    /// The players of the game (game types): GetPlayer returns null for any other slot, as the original's does for
    /// slots nobody plays. Null: every slot 0..15 answers (campaign missions).
    /// </summary>
    public IReadOnlyCollection<int>? Players { get; init; }

    /// <summary>Each player's race (1 UCS, 2 ED, 3 LC) as the setup chose it (game types; GetRace, CreateDefaultUnit).</summary>
    public IReadOnlyDictionary<int, int>? PlayerRaces { get; init; }

    /// <summary>Campaign defaults for a directly started campaign mission (players, AI slots, mode gates).</summary>
    public bool BootstrapCampaign { get; init; } = true;

    public ResearchBootstrap Research { get; init; } = ResearchBootstrap.PrerequisitesOfEnabled;

    /// <summary>
    /// Stand-in for the transporter flights from the home base (the base world is not simulated): campaign missions
    /// whose landing zone arrives empty get the home base's starting units, missions without a builder get one, and LC
    /// missions that ask for the hero get him at the landing zone (see <see cref="MissionRuntime.Delivered"/>).
    /// </summary>
    public bool HomeBaseDelivery { get; init; } = true;

    /// <summary>
    /// The world this script runs in (GetWorldNum): 0 for a mission, 1..3 for the UCS, ED and LC base worlds of a campaign
    /// (the campaign script's LoadBase numbers).
    /// </summary>
    public int WorldNumber { get; init; }

    /// <summary>Radius (cells) within which a player's units "locate" a point (IsPointLocated).</summary>
    public int SightRadius { get; init; } = 8;

    /// <summary>Display names per player slot (GetName); default "Player N".</summary>
    public IReadOnlyDictionary<int, string>? PlayerNames { get; init; }

    /// <summary>Diagnostics (TraceD output, unimplemented natives, faults).</summary>
    public Action<string>? Log { get; init; }

    /// <summary>
    /// Campaign play: what the mission inherits from the campaign (research, permissions, script data, evacuation money).
    /// Applied after the campaign bootstrap, before the script's first tick. Null for direct starts.
    /// </summary>
    public Campaigns.CampaignCarryOver? CarryOver { get; init; }
}
