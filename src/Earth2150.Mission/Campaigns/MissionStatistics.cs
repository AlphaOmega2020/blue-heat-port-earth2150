using Earth2150.Simulation;
using Earth2150.Simulation.Economy;

namespace Earth2150.Mission.Campaigns;

/// <summary>
/// End-of-mission statistics of one player: what the simulation counted (<see cref="SimWorld.StatisticsOf"/>, the
/// original's statistics counters) since the statistics were created, so a world that ran before (a base world opened as
/// a mission) only shows this mission. <see cref="Observe"/> (once per tick, after <c>world.Step()</c>) only collects the
/// names of the topics researched for the debriefing; the numbers need no observing. Deterministic and engine-agnostic.
/// </summary>
public sealed class MissionStatistics
{
    private readonly PlayerStatistics _start;
    private readonly List<string> _research = [];

    public MissionStatistics(SimWorld world, int player)
    {
        World = world;
        Player = player;
        _start = world.StatisticsOf(player).Clone();
    }

    public SimWorld World { get; }
    public int Player { get; }

    /// <summary>The player's whole statistics now (every tab of the statistics window; the world's, not only this mission's).</summary>
    public PlayerStatistics Counters => World.StatisticsOf(Player);

    public int UnitsBuilt => Counters.UnitsBuilt - _start.UnitsBuilt;
    public int BuildingsBuilt => Counters.BuildingsBuilt - _start.BuildingsBuilt;
    public int UnitsLost => Counters.UnitsLost - _start.UnitsLost;
    public int BuildingsLost => Counters.BuildingsLost - _start.BuildingsLost;

    /// <summary>Units of other players the player destroyed (as the original's score counts them: any other player).</summary>
    public int EnemyUnitsDestroyed => Others(Counters.UnitsDestroyedTotal, Counters.UnitsDestroyedOf(Player)) -
                                      Others(_start.UnitsDestroyedTotal, _start.UnitsDestroyedOf(Player));

    /// <summary>Buildings of other players the player destroyed.</summary>
    public int EnemyBuildingsDestroyed => Others(Counters.BuildingsDestroyedTotal, Counters.BuildingsDestroyedOf(Player)) -
                                          Others(_start.BuildingsDestroyedTotal, _start.BuildingsDestroyedOf(Player));

    /// <summary>Research topics completed during the mission.</summary>
    public int Researches => Counters.Researches - _start.Researches;

    /// <summary>Credits refined and sent to base (the statistics window's "Rohstoffe").</summary>
    public long CreditsEarned => Counters.HarvestedMoney - _start.HarvestedMoney;

    /// <summary>The original's score (<see cref="PlayerStatistics.Score"/>) gained during the mission.</summary>
    public int Score => Counters.Score - _start.Score;

    /// <summary>Names of the topics completed during the mission (collected by <see cref="Observe"/>).</summary>
    public IReadOnlyList<string> Research => _research;

    /// <summary>Collects the names of the topics researched in the step that just ran.</summary>
    public void Observe()
    {
        foreach (var e in World.Events)
        {
            if (e is ResearchCompleted r && r.Player == Player)
                _research.Add(World.ResearchCatalog.TryGetValue(r.ResearchId, out var def) ? def.Name : r.ResearchId.ToString());
        }
    }

    private static int Others(int total, int own) => total - own;
}
