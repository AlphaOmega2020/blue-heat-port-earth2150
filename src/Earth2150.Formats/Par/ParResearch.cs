namespace Earth2150.Formats.Par;

/// <summary>
/// One entry of the research table that follows the entity groups.
/// <see cref="ParEntity.RequiredResearch"/> and <see cref="RequiredResearch"/> hold research <see cref="Id"/>s.
/// </summary>
/// <param name="Id">Research id (equals the index in the table for EFTBP).</param>
/// <param name="CampaignCost">Credits in campaign mode.</param>
/// <param name="SkirmishCost">Credits in skirmish/multiplayer.</param>
/// <param name="CampaignTime">Research duration in campaign mode (unit unknown, small numbers such as 5 or 10).</param>
/// <param name="SkirmishTime">Research duration in skirmish/multiplayer.</param>
/// <param name="Name">Identifier, e.g. RES_ED_UST2. Display text comes from the language files.</param>
/// <param name="Video">Optional video played on completion (e.g. CS207), empty if none.</param>
/// <param name="Mesh">Mesh shown in the research panel (name without extension), may be empty.</param>
/// <param name="MeshParamsIndex">View parameter index for that mesh (0/1 in EFTBP).</param>
public sealed record ParResearch(
    int Id,
    ParFaction Faction,
    int CampaignCost,
    int SkirmishCost,
    int CampaignTime,
    int SkirmishTime,
    string Name,
    string Video,
    ParResearchType Type,
    string Mesh,
    int MeshParamsIndex,
    IReadOnlyList<int> RequiredResearch)
{
    /// <summary>
    /// True when the entry requires itself, so it can never be researched by the player. EFTBP uses this for
    /// game-mode gates (RES_CAMPAIGN_ONLY / RES_SINGLE_ONLY / RES_NETWORK_ONLY / RES_SKIRMISH_ONLY, presumably granted
    /// by the engine per mode; their names are listed by the NAME_*_RES parameters), for RES_ED/LC/UCS_NOT_FOR_BUILD
    /// (marks unbuildable entities: wreck/copula helpers, mission-only units) and for a few disabled technologies
    /// (RES_LC_WSR1, RES_LC_SHR3, RES_UCS_WSG1, RES_UCS_U4L1, RES_UCS_USS1). Missions may still grant them by script.
    /// </summary>
    public bool IsSelfReferencing => RequiredResearch.Contains(Id);

    /// <summary>True for the four RES_*_ONLY game-mode gates.</summary>
    public bool IsGameModeGate => IsSelfReferencing && Name.EndsWith("_ONLY", StringComparison.Ordinal);
}
