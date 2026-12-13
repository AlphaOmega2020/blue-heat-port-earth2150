using Earth2150.Simulation;
using Earth2150.World;

namespace Earth2150.UI;

/// <summary>
/// What the player knows of the map for the placement previews (Simulation.SiteKnowledge): the building being placed, the lines and
/// areas of the works orders, the planned buildings and the shipyard spots are judged by it while the fog of war is on, so none of
/// them tells what stands out of sight (a port decision; docs/roadmap/interface.md, "Building placement"). The orders are not.
/// </summary>
public partial class GameHud
{
    private readonly SiteKnowledge _siteKnowledge = new();

    /// <summary>What the previews judge by: the knowledge of the player the fog shows, or null (the map as it is) while the fog is off or shows nobody.</summary>
    public SiteKnowledge? KnownSites => FogOfWar.Enabled && _siteKnowledge.Player >= 0 ? _siteKnowledge : null;

    /// <summary>
    /// Per frame, before the previews: the copy follows the player the fog shows, whether the fog is on or not (as the screen remembers
    /// buildings seen without it), and is dropped while a load's fast-forward holds the view (see UpdateEdgeGrid).
    /// </summary>
    private void UpdateKnownSites()
    {
        if (View.Hold || View.Leader?.Hold == true || View.Fog is not { } fog)
            _siteKnowledge.Forget();
        else
            _siteKnowledge.Follow(World, fog.Player);
    }
}
