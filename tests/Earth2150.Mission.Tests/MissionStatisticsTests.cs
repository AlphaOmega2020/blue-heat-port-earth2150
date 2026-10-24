using Earth2150.Mission.Campaigns;
using Earth2150.Simulation;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The debriefing's statistics (MissionStatistics) read the simulation's counters (SimWorld.StatisticsOf) from the moment
/// they were created: a world that ran before only shows what happened since. Needs no game install.
/// </summary>
public class MissionStatisticsTests
{
    private static readonly UnitStats Tank = new() { MaxHp = 200, Cost = 500, BuildTicks = 100 };

    private static readonly UnitStats Factory = new()
    {
        MaxHp = 2000, Cost = 1000, BuildTicks = 200, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.Factory },
    };

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    [Fact]
    public void Mission_statistics_count_from_their_start_on()
    {
        var world = new SimWorld(new NavGrid(40, 40), seed: 4) { StatsResolver = bp => bp == "FACTORY" ? Factory : Tank };
        world.SetMoney(1, 5000);
        var cells = Enumerable.Range(0, 9).Select(i => (20 + i % 3, 20 + i / 3)).ToList();
        var factory = world.SpawnStructure("FACTORY", 1, (20, 20), 0, Factory, cells);
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        Run(world, 130);
        Assert.Equal(1, world.StatisticsOf(1).UnitsBuilt);

        var mission = new MissionStatistics(world, 1);
        Assert.Equal(0, mission.UnitsBuilt);
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        Run(world, 130);
        Assert.Equal(1, mission.UnitsBuilt); // only the one built since
        Assert.Equal(2, mission.Counters.UnitsBuilt); // the window shows the world's whole game
        Assert.Equal(2, mission.Score);
        Assert.Equal(PlayerStatistics.ComputeScore(2, 0, 0, 0, 0, 0, 0), mission.Counters.Score);
    }
}
