using Earth2150.Simulation;
using Earth2150.World;

namespace Earth2150.UI;

/// <summary>
/// What the player knows of the map for the placement previews (Simulation.SiteKnowledge): the building being placed, the lines and
/// areas of the works orders, the planned buildings, the shipyard spots, and the mine preview with the check of its click are judged
/// by it while the fog of war is on, so none of them tells what stands out of sight (a port decision; docs/roadmap/interface.md,
/// "Building placement"). The orders are not.
/// </summary>
public partial class GameHud
{
    private readonly SiteKnowledge _siteKnowledge = new();

    /// <summary>What the previews judge by: the knowledge of the player the fog shows, or null (the map as it is) while the fog is off or shows nobody.</summary>
    public SiteKnowledge? KnownSites => FogOfWar.Enabled && _siteKnowledge.Player >= 0 ? _siteKnowledge : null;

    /// <summary>
    /// Each frame before the previews, and after every tick the view steps (<see cref="OnViewStepped"/>): the copy follows the player the
    /// fog shows, whether the fog is on or not (as the screen remembers buildings seen without it), and is dropped while a load's
    /// fast-forward holds the view (see UpdateEdgeGrid). In the shown game the screen remembers per frame, so in a frame that runs
    /// several ticks the copy can know a building the screen never drew.
    /// </summary>
    private void UpdateKnownSites()
    {
        if (View.Hold || View.Leader?.Hold == true || View.Fog is not { } fog)
            _siteKnowledge.Forget();
        else
            _siteKnowledge.Follow(World, fog.Player);
    }

    /// <summary>
    /// After every tick the view steps (<see cref="SimulationView.Stepped"/>), shown or not, so that the copy holds every building the
    /// screen remembers: the screen remembers per tick while its world is not shown (SimulationView.RememberTick), and the frames
    /// of a HUD that is disabled with its hidden campaign world do not run. A fast-forward step (a load) drops the copy, as the frames
    /// do while the view holds, so that it starts from what the player sees then.
    /// </summary>
    private void OnViewStepped(bool headless)
    {
        if (headless)
            _siteKnowledge.Forget();
        else
            UpdateKnownSites();
    }
}
