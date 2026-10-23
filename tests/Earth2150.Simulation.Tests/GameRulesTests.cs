using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The rules game types change (SimWorld.GameRules): ResourcesPerContainer (ore a container takes; the credits it pays
/// stay), the research time and price dividers, and per-player outcomes decided by the script.
/// </summary>
public class GameRulesTests
{
    private const int Size = 32;

    private static SimWorld OreWorld()
    {
        var ore = new int[Size * Size];
        for (var y = 8; y <= 12; y++)
        {
            for (var x = 8; x <= 12; x++)
                ore[y * Size + x] = 1000;
        }

        return new SimWorld(new NavGrid(Size, Size), seed: 3, new ResourceField(Size, Size, ore));
    }

    /// <summary>Ore and credits after a mining refinery (LC) worked for a while with the given ResourcesPerContainer.</summary>
    private static (int Ore, int Money) Mine(int resourcesPerContainer)
    {
        var world = OreWorld();
        world.ResourcesPerContainer = resourcesPerContainer;
        world.SpawnStructure("LCBMR", 1, (10, 10), 0, new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero,
            Structure = new StructureStats { Role = StructureRole.MiningRefinery, TicksPerContainer = 20 },
        }, [(10, 10), (11, 10), (10, 11), (11, 11)]);
        var before = world.Resources.Total;
        for (var i = 0; i < 20 * 10; i++)
            world.Step();
        return (before - world.Resources.Total, world.Player(1).Money);
    }

    [Fact]
    public void Resources_per_container_changes_the_ore_a_container_takes_not_its_credits()
    {
        var normal = Mine(SimWorld.DefaultResourcesPerContainer);
        var low = Mine(16);
        var veryHigh = Mine(2);
        Assert.True(normal.Money > 0);
        // Same containers, same credits; "wenig" (16) takes twice the ore, "sehr viele" (2) a quarter.
        Assert.Equal(normal.Money, low.Money);
        Assert.Equal(normal.Money, veryHigh.Money);
        Assert.Equal(normal.Ore * 2, low.Ore);
        Assert.Equal(normal.Ore / 4, veryHigh.Ore);
        Assert.Equal(SimWorld.OrePerContainer, new SimWorld(new NavGrid(4, 4), 1).OreTakenPerContainer);
    }

    [Fact]
    public void Research_time_and_price_dividers_apply_and_ignore_values_below_one()
    {
        var world = new SimWorld(new NavGrid(Size, Size), seed: 3)
        {
            ResearchCatalog = new Dictionary<int, ResearchDef> { [1] = new(1, "RES_TEST", 3000, 4 * 1200, []) },
        };
        world.SetResearchTimeDivider(4);
        world.SetResearchPriceDivider(3);
        world.SetResearchTimeDivider(0);  // ignored, as the original's native does (n > 0 only)
        world.SetResearchPriceDivider(-2);
        Assert.Equal(4, world.ResearchTimeDivider);
        Assert.Equal(3, world.ResearchPriceDivider);

        world.SetMoney(1, 5000);
        world.SpawnStructure("CENTRE", 1, (5, 5), 0, new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.ResearchCenter },
        }, [(5, 5)]);
        world.Issue(new ResearchCommand(1, 1));
        var done = -1;
        for (var i = 0; i < 4 * 1200 && done < 0; i++)
        {
            world.Step();
            if (world.Events.OfType<ResearchCompleted>().Any())
                done = world.Tick;
        }

        Assert.Equal(5000 - 1000, world.Player(1).Money);
        Assert.InRange(done, 1200 - 2, 1200 + 2); // 4 minutes / 4
    }

    [Fact]
    public void A_scripted_outcome_is_decided_per_player_once_and_the_world_declares_nobody_by_itself()
    {
        var world = new SimWorld(new NavGrid(Size, Size), seed: 3) { ScriptedOutcome = true };
        world.SpawnUnit("TANK", 1, FixVec2.CellCenter(3, 3));
        world.SpawnUnit("TANK", 2, FixVec2.CellCenter(20, 20));
        world.SpawnUnit("TANK", 3, FixVec2.CellCenter(25, 3));
        var events = new List<SimEvent>();
        void Step(int ticks)
        {
            for (var i = 0; i < ticks; i++)
            {
                world.Step();
                events.AddRange(world.Events);
            }
        }

        // Player 3's last unit dies: without the script nobody is defeated (Arena brings new units).
        world.ScriptKillUnit(world.Units.First(u => u.Owner == 3).Id);
        Step(3 * SimWorld.TicksPerSecond);
        Assert.DoesNotContain(events, e => e is PlayerDefeated or PlayerWon);

        Assert.True(world.DeclareOutcome(2, won: false));
        Assert.True(world.DeclareOutcome(1, won: true));
        Assert.False(world.DeclareOutcome(1, won: false)); // the first decision counts
        Assert.False(world.DeclareOutcome(2, won: true));
        Step(1);
        Assert.Contains(events, e => e is PlayerDefeated { Player: 2 });
        Assert.Contains(events, e => e is PlayerWon { Player: 1 });
        Assert.Equal([1], world.Winners);
        Assert.True(world.Player(2).Defeated);
        Assert.False(world.Player(3).Defeated);
    }
}
