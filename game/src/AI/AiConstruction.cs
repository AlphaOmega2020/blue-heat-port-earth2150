using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// The computer player's rules for its construction sites, engine-free so tests can run them (tests/Earth2150.Mission.Tests links
/// this file): how many it has at once and which one its idle builder goes to. See <see cref="AiPlayer"/> (AiPlayer.Economy.cs)
/// for when they apply.
/// </summary>
public static class AiConstruction
{
    /// <summary>
    /// How many sites the computer player has under way at once: a side that builds with builders (ED, UCS) has no limit (the price
    /// at the start and the count of unfinished buildings hold it back); a self-assembling side (LC) one at Easy, two at Normal,
    /// three at Hard and Expert.
    /// </summary>
    public static int SitesAtOnce(bool selfAssembling, AiDifficulty difficulty) =>
        selfAssembling ? 1 + Math.Min((int)difficulty, (int)AiDifficulty.Hard) : int.MaxValue;

    /// <summary>
    /// The site to help: among the sites that take help (SimWorld.TakesHelp: a building that builds itself, UCS, takes none),
    /// the stalled one with the lowest id (its builder is lost), otherwise the one with the most work left, then the lowest id.
    /// Null when no site takes help.
    /// </summary>
    public static Unit? SiteToHelp(IReadOnlyList<Unit> structures, ISet<int> stalled)
    {
        Unit? stalledSite = null;
        Unit? mostWork = null;
        long mostWorkLeft = 0;
        for (var i = 0; i < structures.Count; i++)
        {
            var site = structures[i];
            if (!SimWorld.TakesHelp(site))
                continue;
            if (stalled.Contains(site.Id) && (stalledSite == null || site.Id < stalledSite.Id))
                stalledSite = site;
            var left = site.BuildProgress.Raw - (long)site.Stats.BuildTicks * Fix.OneRaw;
            if (mostWork == null || left < mostWorkLeft || (left == mostWorkLeft && site.Id < mostWork.Id))
            {
                mostWork = site;
                mostWorkLeft = left;
            }
        }

        return stalledSite ?? mostWork;
    }
}
