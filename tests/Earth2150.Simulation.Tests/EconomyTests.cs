using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

public class EconomyTests
{
    private const int Size = 48;

    /// <summary>World with a 5x5 ore field (100 ore per cell) centred on (10, 10).</summary>
    private static SimWorld World()
    {
        var ore = new int[Size * Size];
        for (var y = 8; y <= 12; y++)
        {
            for (var x = 8; x <= 12; x++)
                ore[y * Size + x] = 100;
        }

        return new SimWorld(new NavGrid(Size, Size), seed: 3, new ResourceField(Size, Size, ore));
    }

    private static UnitStats Building(StructureRole role, int ticksPerContainer = 0, int smelt = 0, int power = 0, int need = 0) => new()
    {
        MaxHp = 1000,
        Speed = Fix.Zero,
        Structure = new StructureStats { Role = role, TicksPerContainer = ticksPerContainer, SmeltTicks = smelt, PowerProduced = power, PowerNeeded = need },
    };

    private static List<(int X, int Y)> Square(int x, int y, int size = 2) =>
        Enumerable.Range(0, size * size).Select(i => (x + i % size, y + i / size)).ToList();

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    [Fact]
    public void A_carrier_queueing_at_a_mine_out_of_reach_sets_out_again_a_second_later_at_the_soonest()
    {
        // The third carrier stops short of the two waiting at the mine, three cells from it, out of reach. It planned its trip again
        // every other tick; now it sets out about once a second, and does set out again (a wait that never ended would leave the
        // three first searches).
        var (world, profiler, _, last) = MineQueue();
        Run(world, 30 * SimWorld.TicksPerSecond);
        Assert.Equal((7, 10), last.Position.Cell);
        Assert.InRange(profiler.PathSearches, 20, 45); // 29 in 600 ticks, not one every other tick (292)
    }

    [Fact]
    public void A_carrier_waiting_in_a_queue_sets_out_at_once_when_the_mine_is_destroyed()
    {
        var (world, _, mine, last) = MineQueue();
        RunUntilStoppedShort(world, last);
        world.ScriptKillUnit(mine.Id);
        world.Step();
        Assert.Equal(UnitOrder.Idle, last.Order); // it looked for another mine (there is none) instead of waiting out its second
    }

    [Fact]
    public void A_carrier_waiting_in_a_queue_sets_out_at_once_on_a_new_harvest_order()
    {
        var (world, profiler, _, last) = MineQueue();
        RunUntilStoppedShort(world, last);
        var searches = profiler.PathSearches;
        world.Issue(new HarvestCommand(1, [last.Id]));
        world.Step();
        Assert.Equal(searches + 1, profiler.PathSearches);
    }

    /// <summary>
    /// A one-cell lane along y = 10 leading to a mine at (10, 10) whose only free side is (9, 10). Two carriers wait there for a
    /// container (the mine makes none in time); the third, starting at (3, 10), stops short of them three cells from the mine.
    /// </summary>
    private static (SimWorld World, Diagnostics.SimProfiler Profiler, Unit Mine, Unit Last) MineQueue()
    {
        var (world, profiler) = Lane();
        var mine = world.SpawnStructure("MINE", 1, (10, 10), 0, Building(StructureRole.Mine, ticksPerContainer: 1_000_000), [(10, 10)]);
        var carrier = new UnitStats
        {
            MaxHp = 100, Speed = Fix.FromInt(4),
            Harvest = new HarvestStats { Mode = HarvestMode.Carry, Capacity = 2, TicksPerContainer = 10 },
        };
        world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(9, 10), stats: carrier);
        world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(8, 10), stats: carrier);
        var last = world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(3, 10), stats: carrier);
        return (world, profiler, mine, last);
    }

    [Fact]
    public void A_digger_waiting_in_a_queue_sets_out_at_once_for_its_new_owner()
    {
        // The countdown of a wait belongs to the harvest order it was waiting under: given away, the digger sets out for its new
        // owner in the step that hands it over, not when the old countdown has run out.
        var (world, profiler, last) = DigQueue();
        world.SetMoney(2, 0);
        world.Issue(new RequestAllianceCommand(1, 2));
        world.Step();
        world.Issue(new AnswerAllianceCommand(2, 1, Accept: true));
        world.Step();
        Assert.True(world.AreAllied(1, 2));
        RunUntilStoppedShort(world, last);
        Assert.Equal((8, 10), last.Position.Cell);
        var searches = profiler.PathSearches;
        world.Issue(new GiveUnitsCommand(1, 2, [last.Id]));
        world.Step();
        Assert.Equal(2, last.Owner);
        Assert.Equal(searches + 1, profiler.PathSearches);
    }

    [Fact]
    public void A_digger_waiting_in_a_queue_sets_out_at_once_when_its_ore_is_gone()
    {
        var (world, _, last) = DigQueue();
        RunUntilStoppedShort(world, last);
        world.ScriptRemoveResources();
        world.Step();
        Assert.Equal(UnitOrder.Idle, last.Order); // it looked for other ore (there is none) instead of waiting out its second
    }

    /// <summary>
    /// The same lane with its one ore cell at (10, 10) and diggers: one digs on the cell, one next to it at (9, 10) (neither
    /// finishes a container in time); the third, starting at (3, 10), stops short of them two cells from the ore, out of reach.
    /// </summary>
    private static (SimWorld World, Diagnostics.SimProfiler Profiler, Unit Last) DigQueue()
    {
        var (world, profiler) = Lane();
        var digger = new UnitStats
        {
            MaxHp = 100, Speed = Fix.FromInt(4),
            Harvest = new HarvestStats { Mode = HarvestMode.Dig, Capacity = 2, TicksPerContainer = 1_000_000 },
        };
        world.SpawnUnit("DIGGER", 1, FixVec2.CellCenter(10, 10), stats: digger);
        world.SpawnUnit("DIGGER", 1, FixVec2.CellCenter(9, 10), stats: digger);
        var last = world.SpawnUnit("DIGGER", 1, FixVec2.CellCenter(3, 10), stats: digger);
        return (world, profiler, last);
    }

    /// <summary>A one-cell lane along y = 10 from the map's edge, closed at (11, 10), with 100 ore on (10, 10) only.</summary>
    private static (SimWorld World, Diagnostics.SimProfiler Profiler) Lane()
    {
        var ore = new int[Size * Size];
        ore[10 * Size + 10] = 100;
        var nav = new NavGrid(Size, Size);
        for (var x = 0; x <= 12; x++)
        {
            nav.SetTerrainCost(x, 9, NavGrid.Blocked);
            nav.SetTerrainCost(x, 11, NavGrid.Blocked);
        }

        nav.SetTerrainCost(11, 10, NavGrid.Blocked);
        var profiler = new Diagnostics.SimProfiler();
        return (new SimWorld(nav, seed: 3, new ResourceField(Size, Size, ore)) { Profiler = profiler }, profiler);
    }

    /// <summary>Runs until <paramref name="unit"/>'s trip to its source ends short (the tick its wait begins).</summary>
    private static void RunUntilStoppedShort(SimWorld world, Unit unit)
    {
        var before = unit.Harvest;
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            if (before == HarvestState.ToSource && unit.Harvest == HarvestState.Idle)
                return;
            before = unit.Harvest;
        }

        Assert.Fail("The harvester never stopped short.");
    }

    [Fact]
    public void Mine_transporter_and_refinery_turn_ore_into_credits()
    {
        var world = World();
        world.SpawnStructure("MINE", 1, (10, 10), 0, Building(StructureRole.Mine, ticksPerContainer: 40), Square(10, 10));
        world.SpawnStructure("REFINERY", 1, (30, 10), 0, Building(StructureRole.Refinery, smelt: 20), Square(30, 10, 3));
        world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(20, 20), stats: new UnitStats
        {
            MaxHp = 100,
            Speed = Fix.FromInt(4),
            Harvest = new HarvestStats { Mode = HarvestMode.Carry, Capacity = 2, TicksPerContainer = 10 },
        });

        var oreBefore = world.Resources.Total;
        Run(world, 90 * SimWorld.TicksPerSecond);

        Assert.True(world.Player(1).Money >= 3 * SimWorld.CreditsPerContainer, $"money {world.Player(1).Money}");
        Assert.True(world.Resources.Total < oreBefore);
    }

    [Fact]
    public void Transporter_leaves_a_mined_out_mine_for_one_that_still_produces()
    {
        // Ore only around the far mine; the near one is mined out (no ore within its radius).
        var ore = new int[Size * Size];
        for (var y = 28; y <= 32; y++)
        {
            for (var x = 28; x <= 32; x++)
                ore[y * Size + x] = 100;
        }

        var world = new SimWorld(new NavGrid(Size, Size), seed: 3, new ResourceField(Size, Size, ore));
        world.SpawnStructure("MINE", 1, (6, 6), 0, Building(StructureRole.Mine, ticksPerContainer: 40), Square(6, 6));
        world.SpawnStructure("MINE", 1, (30, 30), 0, Building(StructureRole.Mine, ticksPerContainer: 40), Square(30, 30));
        world.SpawnStructure("REFINERY", 1, (18, 18), 0, Building(StructureRole.Refinery, smelt: 20), Square(18, 18, 3));
        world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(8, 9), stats: new UnitStats
        {
            MaxHp = 100,
            Speed = Fix.FromInt(4),
            Harvest = new HarvestStats { Mode = HarvestMode.Carry, Capacity = 2, TicksPerContainer = 10 },
        });

        Run(world, 120 * SimWorld.TicksPerSecond);

        Assert.True(world.Player(1).Money >= 2 * SimWorld.CreditsPerContainer, $"money {world.Player(1).Money}");
    }

    [Fact]
    public void Digging_harvester_gathers_from_the_field_directly()
    {
        var world = World();
        world.SpawnStructure("REFINERY", 1, (30, 30), 0, Building(StructureRole.Refinery, smelt: 20), Square(30, 30, 3));
        world.SpawnUnit("HARVESTER", 1, FixVec2.CellCenter(25, 25), stats: new UnitStats
        {
            MaxHp = 100,
            Speed = Fix.FromInt(4),
            Harvest = new HarvestStats { Mode = HarvestMode.Dig, Capacity = 4, TicksPerContainer = 20 },
        });

        Run(world, 60 * SimWorld.TicksPerSecond);
        Assert.True(world.Player(1).Money >= 4 * SimWorld.CreditsPerContainer, $"money {world.Player(1).Money}");
    }

    [Fact]
    public void A_building_its_network_cannot_supply_does_not_work()
    {
        // The original's power is all or nothing per building (SimWorld.Power): a network takes a consumer only with
        // power to spare, and a building without power does not work at all.
        int MoneyAfter(int powerProduced, int range = 500)
        {
            var world = World();
            world.SpawnStructure("PLANT", 1, (40, 40), 0, new UnitStats
            {
                MaxHp = 1000, Speed = Fix.Zero,
                Structure = new StructureStats { Role = StructureRole.PowerPlant, PowerProduced = powerProduced, PowerRange = range, ConnectRange = range },
            }, Square(40, 40));
            world.SpawnStructure("LCREF", 1, (10, 10), 0, Building(StructureRole.MiningRefinery, ticksPerContainer: 40, need: 100), Square(10, 10));
            Run(world, 30 * SimWorld.TicksPerSecond);
            return world.Player(1).Money;
        }

        Assert.True(MoneyAfter(100) > 0);
        Assert.Equal(0, MoneyAfter(50)); // not enough to spare: it never connects
        Assert.Equal(0, MoneyAfter(100, range: 20)); // out of the plant's reach (45 cells)
    }

    [Fact]
    public void Move_order_stops_harvesting_until_resumed()
    {
        var world = World();
        world.SpawnStructure("REFINERY", 1, (30, 30), 0, Building(StructureRole.Refinery, smelt: 20), Square(30, 30, 3));
        var harvester = world.SpawnUnit("HARVESTER", 1, FixVec2.CellCenter(25, 25), stats: new UnitStats
        {
            MaxHp = 100,
            Speed = Fix.FromInt(4),
            Harvest = new HarvestStats { Mode = HarvestMode.Dig, Capacity = 2, TicksPerContainer = 10 },
        });

        world.Issue(new MoveCommand(1, [harvester.Id], 40, 40));
        Run(world, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(0, world.Player(1).Money);
        Assert.Equal((40, 40), harvester.Position.Cell);

        world.Issue(new HarvestCommand(1, [harvester.Id]));
        Run(world, 60 * SimWorld.TicksPerSecond);
        Assert.True(world.Player(1).Money > 0);
    }

    [Fact]
    public void Selling_refunds_half_and_frees_the_footprint()
    {
        var world = World();
        var plant = world.SpawnStructure("PLANT", 1, (20, 20), 0, new UnitStats
        {
            MaxHp = 1000, Cost = 1000, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.PowerPlant },
        }, Square(20, 20));
        world.Issue(new SellCommand(1, plant.Id));
        world.Step();
        Assert.Equal(500, world.Player(1).Money);
        Assert.Null(world.Find(plant.Id));
        Assert.True(world.Nav.IsPassable(20, 20));
        Assert.DoesNotContain(world.Events, e => e is UnitDestroyed);
        Assert.Contains(world.Events, e => e is StructureSold { Refund: 500 });
    }

    [Fact]
    public void Digging_harvester_ignores_ore_it_cannot_reach()
    {
        var world = World();
        // Wall the ore field off completely; a second, reachable field lies further away at (40, 40).
        for (var i = 6; i <= 14; i++)
        {
            foreach (var (x, y) in new[] { (i, 6), (i, 14), (6, i), (14, i) })
                world.Nav.SetTerrainCost(x, y, NavGrid.Blocked);
        }

        world.SpawnStructure("REFINERY", 1, (30, 30), 0, Building(StructureRole.Refinery, smelt: 20), Square(30, 30, 3));
        var harvester = world.SpawnUnit("HARVESTER", 1, FixVec2.CellCenter(20, 20), stats: new UnitStats
        {
            MaxHp = 100,
            Speed = Fix.FromInt(4),
            Harvest = new HarvestStats { Mode = HarvestMode.Dig, Capacity = 2, TicksPerContainer = 10 },
        });

        var before = world.Resources.Total;
        Run(world, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(before, world.Resources.Total); // nothing dug through the wall
        Assert.Equal(0, harvester.Containers);
    }

    [Fact]
    public void Destroyed_buildings_free_their_footprint()
    {
        var world = World();
        var tower = world.SpawnStructure("TOWER", 2, (20, 20), 0, Building(StructureRole.None), Square(20, 20));
        Assert.False(world.Nav.IsPassable(20, 20));

        world.SpawnUnit("TANK", 1, FixVec2.CellCenter(16, 20), stats: new UnitStats
        {
            MaxHp = 300,
            Weapons = [new WeaponStats { Id = "GUN", Range = Fix.FromInt(6), Damage = 200, ShootDelay = 5 }],
        });
        Run(world, 20 * SimWorld.TicksPerSecond);

        Assert.Null(world.Find(tower.Id));
        Assert.True(world.Nav.IsPassable(20, 20));
    }
}
