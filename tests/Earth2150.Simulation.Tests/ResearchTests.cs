using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

public class ResearchTests
{
    private static readonly UnitStats Lab = new()
    {
        MaxHp = 1000, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.ResearchCenter, PowerNeeded = 0 },
    };

    private static readonly UnitStats Factory = new()
    {
        MaxHp = 1000, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.Factory },
    };

    private static readonly UnitStats AdvancedTank = new() { MaxHp = 300, Cost = 100, BuildTicks = 10, RequiredResearch = [2] };

    private static SimWorld World()
    {
        var world = new SimWorld(new NavGrid(32, 32), seed: 9)
        {
            ResearchCatalog = new Dictionary<int, ResearchDef>
            {
                [1] = new(1, "BASIC", 1000, 100, []),
                [2] = new(2, "ADVANCED", 2000, 200, [1]),
                [3] = new(3, "CAMPAIGN_ONLY", 0, 1, [3], Gate: true),
            },
            StatsResolver = bp => bp == "ADV" ? AdvancedTank : new UnitStats { MaxHp = 100 },
        };
        world.SetMoney(1, 5000);
        return world;
    }

    private static List<(int X, int Y)> Square(int x, int y) => [(x, y), (x + 1, y), (x, y + 1), (x + 1, y + 1)];

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    [Fact]
    public void Research_chain_completes_with_a_lab_and_costs_money()
    {
        var world = World();
        world.SpawnStructure("LAB", 1, (10, 10), 0, Lab, Square(10, 10));
        world.Issue(new ResearchCommand(1, 1));
        world.Issue(new ResearchCommand(1, 2)); // allowed: prerequisite is queued before it
        Run(world, 320);

        var research = world.Player(1).Research;
        Assert.True(research.Has(1));
        Assert.True(research.Has(2));
        Assert.Equal(2000, world.Player(1).Money);
    }

    [Fact]
    public void Two_labs_research_twice_as_fast()
    {
        var world = World();
        world.SpawnStructure("LAB", 1, (10, 10), 0, Lab, Square(10, 10));
        world.SpawnStructure("LAB", 1, (14, 10), 0, Lab, Square(14, 10));
        world.Issue(new ResearchCommand(1, 1));
        Run(world, 55);
        Assert.True(world.Player(1).Research.Has(1));
    }

    [Fact]
    public void Gates_and_missing_prerequisites_are_rejected()
    {
        var world = World();
        world.SpawnStructure("LAB", 1, (10, 10), 0, Lab, Square(10, 10));
        world.Issue(new ResearchCommand(1, 3));
        world.Issue(new ResearchCommand(1, 2));
        world.Step();
        Assert.Equal(2, world.Events.OfType<CommandRejected>().Count());
        Assert.Empty(world.Player(1).Research.Queue);
    }

    [Fact]
    public void Production_requires_research()
    {
        var world = World();
        var factory = world.SpawnStructure("FACTORY", 1, (20, 20), 0, Factory, Square(20, 20));
        world.Issue(new ProduceCommand(1, factory.Id, "ADV"));
        world.Step();
        Assert.Contains(world.Events, e => e is CommandRejected);

        world.GrantResearch(1, 1);
        world.GrantResearch(1, 2);
        world.Issue(new ProduceCommand(1, factory.Id, "ADV"));
        Run(world, 20);
        Assert.Contains(world.Units, u => u.TypeId == "ADV");
    }

    [Fact]
    public void No_lab_no_progress()
    {
        var world = World();
        world.Issue(new ResearchCommand(1, 1));
        Run(world, 300);
        Assert.False(world.Player(1).Research.Has(1));
        Assert.Equal(5000, world.Player(1).Money); // not charged without a lab
    }
}
