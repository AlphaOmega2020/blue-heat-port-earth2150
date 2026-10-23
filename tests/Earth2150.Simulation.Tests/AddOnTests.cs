using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The original's economy rules (SimWorld.AddOns, SimWorld.UnitLimit, the production loop): add-ons with power only on
/// their plant, batteries, self-destruction with the refund of a cancelled site, the loop, and the military unit limit as
/// a credit budget behind its launch setting.
/// </summary>
public class AddOnTests
{
    private static readonly UnitStats SolarCell = new()
    {
        MaxHp = 600, Cost = 100, BuildTicks = 50, Speed = Fix.Zero,
        Structure = new StructureStats { PowerProduced = 100, IsAddOn = true },
    };

    private static readonly UnitStats SolarPlant = new()
    {
        MaxHp = 3000, Cost = 700, BuildTicks = 100, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.PowerPlant, AddOn = "CELL", MaxAddOns = 3, PowerRange = 500, ConnectRange = 500 },
    };

    private static readonly UnitStats Reactor = new()
    {
        MaxHp = 1800, Cost = 500, BuildTicks = 50, Speed = Fix.Zero,
        Structure = new StructureStats { PowerProduced = 200, IsAddOn = true },
    };

    private static readonly UnitStats NuclearPlant = new()
    {
        MaxHp = 3000, Cost = 1500, BuildTicks = 100, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.PowerPlant, PowerProduced = 400, AddOn = "REACTOR", MaxAddOns = 4, PowerRange = 500, ConnectRange = 500 },
    };

    private static readonly UnitStats Battery = new()
    {
        MaxHp = 3000, Cost = 700, BuildTicks = 100, Speed = Fix.Zero,
        Structure = new StructureStats { BatteryCapacity = 1000 },
    };

    private static readonly UnitStats Consumer = new()
    {
        MaxHp = 2000, Cost = 1000, BuildTicks = 200, Speed = Fix.Zero,
        Structure = new StructureStats { PowerNeeded = 250 },
    };

    private static readonly UnitStats BigSite = new()
    {
        MaxHp = 2000, Cost = 1000, BuildTicks = 1000, Speed = Fix.Zero,
        Structure = new StructureStats(),
    };

    private static readonly UnitStats Factory = new()
    {
        MaxHp = 2000, Cost = 1000, BuildTicks = 200, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.Factory },
    };

    private static readonly UnitStats Tank = new() { MaxHp = 200, Cost = 500, BuildTicks = 20, Military = true };
    private static readonly UnitStats Harvester = new() { MaxHp = 200, Cost = 400, BuildTicks = 20 };

    private static SimWorld World()
    {
        var world = new SimWorld(new NavGrid(48, 48), seed: 5)
        {
            StatsResolver = blueprint => blueprint switch
            {
                "CELL" => SolarCell,
                "PLANT" => SolarPlant,
                "REACTOR" => Reactor,
                "NUCLEAR" => NuclearPlant,
                "BATTERY" => Battery,
                "CONSUMER" => Consumer,
                "BIGSITE" => BigSite,
                "FACTORY" => Factory,
                "HARVESTER" => Harvester,
                _ => Tank,
            },
        };
        world.SetMoney(1, 5000);
        return world;
    }

    private static List<(int X, int Y)> Square(int x, int y, int size = 2) =>
        Enumerable.Range(0, size * size).Select(i => (x + i % size, y + i / size)).ToList();

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    private static Unit Spawn(SimWorld world, string type, UnitStats stats, int x, int y, int size = 2, int owner = 1) =>
        world.SpawnStructure(type, owner, (x, y), 0, stats, Square(x, y, size));

    [Fact]
    public void Solar_cells_give_power_only_attached_to_their_plant()
    {
        var world = World();
        var plant = Spawn(world, "PLANT", SolarPlant, 20, 20, 3);
        var orphan = Spawn(world, "CELL", SolarCell, 30, 30, 1);
        Run(world, 1);
        Assert.Equal(0, world.Player(1).PowerProduced); // the plant gives nothing of its own, a lone cell nothing either

        // Placed next to the plant (cell (23, 20) touches its footprint 20..22): paid, it assembles itself.
        world.Issue(new AddOnCommand(1, plant.Id, 23, 20, 0, [(23, 20)]));
        Run(world, 1);
        var cell = world.Units.Single(u => u.TypeId == "CELL" && u.Id != orphan.Id);
        Assert.Equal(plant.Id, cell.AddOnOf);
        Assert.True(cell.UnderConstruction);
        Assert.Equal(4900, world.Player(1).Money);
        Run(world, 60);
        Assert.False(cell.UnderConstruction);
        Assert.Equal(100, world.Player(1).PowerProduced);
        Assert.Equal(100, world.PlantOutput(plant));

        // Without its plant the cell gives nothing.
        world.ScriptKillUnit(plant.Id);
        Run(world, 2);
        Assert.Equal(0, world.Player(1).PowerProduced);
    }

    [Fact]
    public void Add_ons_must_touch_their_building_and_respect_its_room()
    {
        var world = World();
        var plant = Spawn(world, "PLANT", SolarPlant, 20, 20, 3);
        world.Issue(new AddOnCommand(1, plant.Id, 26, 20, 0, [(26, 20)])); // two cells away: refused
        Run(world, 1);
        Assert.Contains(world.Events, e => e is CommandRejected { Reason: "add-on must touch its building" });
        Assert.DoesNotContain(world.Units, u => u.TypeId == "CELL");

        // A chain: the second touches the first cell, the third the second.
        world.Issue(new AddOnCommand(1, plant.Id, 23, 20, 0, [(23, 20)]));
        Run(world, 1);
        world.Issue(new AddOnCommand(1, plant.Id, 24, 20, 0, [(24, 20)]));
        Run(world, 1);
        world.Issue(new AddOnCommand(1, plant.Id, 25, 20, 0, [(25, 20)]));
        Run(world, 1);
        Assert.Equal(3, world.AddOnsOf(plant).Count());
        Assert.Equal(0, world.AddOnRoom(plant));
        world.Issue(new AddOnCommand(1, plant.Id, 20, 23, 0, [(20, 23)])); // a fourth: no room
        Run(world, 1);
        Assert.Contains(world.Events, e => e is CommandRejected { Reason: "no room for add-ons" });
        Assert.Equal(5000 - 3 * 100, world.Player(1).Money);
    }

    [Fact]
    public void Reactors_add_to_the_nuclear_plant()
    {
        var world = World();
        var plant = Spawn(world, "NUCLEAR", NuclearPlant, 20, 20, 3);
        var reactor = Spawn(world, "REACTOR", Reactor, 20, 23, 2);
        Run(world, 1);
        Assert.Equal(400, world.Player(1).PowerProduced); // a reactor of nobody's
        Assert.True(world.AttachAddOn(reactor.Id, plant.Id)); // as a level's link does
        Run(world, 1);
        Assert.Equal(600, world.Player(1).PowerProduced);
        Assert.Equal(3, world.AddOnRoom(plant));
        Assert.False(world.AttachAddOn(reactor.Id, reactor.Id)); // not a master
    }

    [Fact]
    public void Batteries_store_surplus_and_cover_a_shortfall()
    {
        var world = World();
        var plant = Spawn(world, "NUCLEAR", NuclearPlant, 10, 10, 3);
        var battery = Spawn(world, "BATTERY", Battery, 20, 20, 2);
        var consumer = Spawn(world, "CONSUMER", Consumer, 30, 30, 2);
        Run(world, 2);
        // 400 produced, 250 needed: 150 a tick into the battery (capacity 1000).
        Assert.Equal(300, battery.StoredEnergy);
        Assert.Equal(150, battery.BatteryFlow);
        Run(world, 10);
        Assert.Equal(1000, battery.StoredEnergy); // full

        // A second consumer (500 needed of 400): the battery's charge lets it join and covers the 100 until it is empty.
        var second = Spawn(world, "CONSUMER", Consumer, 30, 34, 2);
        Run(world, 2);
        Assert.True(second.HasPower);
        Assert.Equal(500, world.Player(1).PowerProduced);
        Assert.Equal(Fix.One, world.Player(1).PowerRatio);
        Assert.Equal(1000 - 2 * 100, battery.StoredEnergy);
        Assert.Equal(100, world.Player(1).BatteryPower);
        Run(world, 8);
        Assert.Equal(0, battery.StoredEnergy);
        Run(world, 1);
        Assert.False(consumer.HasPower); // empty: the network drops the consumer that joined first
        Assert.True(second.HasPower);
        Assert.Equal(400, world.Player(1).PowerProduced);

        // Without its plant the network is gone: a battery cannot found one (SimWorld.Power).
        world.ScriptKillUnit(plant.Id);
        Run(world, 3);
        Assert.Equal(0, battery.PowerNetwork);
        Assert.False(second.HasPower);
        Assert.Equal(0, world.Player(1).PowerProduced);
    }

    [Fact]
    public void Self_destruction_counts_down_and_can_be_stopped()
    {
        var world = World();
        var building = Spawn(world, "CONSUMER", Consumer, 20, 20);
        world.Issue(new SelfDestructCommand(1, building.Id, true));
        Run(world, 1);
        Assert.Equal(SimWorld.SelfDestructTicks - 1, building.SelfDestructTicks);
        world.Issue(new SelfDestructCommand(1, building.Id, false));
        Run(world, 1);
        Assert.Equal(0, building.SelfDestructTicks);
        Run(world, 300);
        Assert.True(building.IsAlive);

        world.Issue(new SelfDestructCommand(1, building.Id, true));
        Run(world, SimWorld.SelfDestructTicks);
        Assert.DoesNotContain(building, world.Units); // destroyed after 10 seconds, no refund
        Assert.Equal(5000, world.Player(1).Money);
        Assert.Equal(200, SimWorld.SelfDestructTicks);
    }

    [Fact]
    public void Cancelling_a_site_returns_the_credits_of_the_unbuilt_part()
    {
        var world = World();
        world.Issue(new BuildCommand(1, [], "BIGSITE", 20, 20, 0, Square(20, 20)));
        Run(world, 100); // it assembles itself: 100 of 1000 ticks built
        var site = world.Units.Single(u => u.TypeId == "BIGSITE");
        Assert.Equal(4000, world.Player(1).Money);
        Assert.Equal(100, site.BuildProgress.FloorToInt());
        Assert.Equal(900, SimWorld.UnusedCredits(site));
        world.Issue(new SelfDestructCommand(1, site.Id, true));
        var refund = 0;
        for (var i = 0; i < SimWorld.SelfDestructTicks; i++)
        {
            world.Step();
            refund += world.Events.OfType<ConstructionCancelled>().Sum(e => e.Refund);
        }

        // The countdown runs before construction each tick: 299 ticks built when it ends, 701 of 1000 ticks unbuilt.
        Assert.DoesNotContain(site, world.Units);
        Assert.Equal(701, refund);
        Assert.Equal(4701, world.Player(1).Money);
    }

    [Fact]
    public void Finished_buildings_return_nothing()
    {
        var world = World();
        var building = Spawn(world, "BIGSITE", BigSite, 20, 20);
        Assert.Equal(0, SimWorld.UnusedCredits(building));
    }

    [Fact]
    public void Production_loop_repeats_the_queue()
    {
        var world = World();
        var factory = Spawn(world, "FACTORY", Factory, 20, 20, 3);
        world.SetMoney(1, 100000);
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        world.Issue(new ProduceCommand(1, factory.Id, "HARVESTER"));
        world.Issue(new SetProductionLoopCommand(1, factory.Id, true));
        Run(world, 200);
        Assert.True(factory.ProductionLoop);
        Assert.Equal(2, factory.ProductionQueue.Count); // the queue stays
        Assert.True(world.Units.Count(u => u.TypeId == "TANK") >= 3);
        Assert.True(world.Units.Count(u => u.TypeId == "HARVESTER") >= 3);

        world.Issue(new SetProductionLoopCommand(1, factory.Id, false));
        Run(world, 200);
        Assert.Empty(factory.ProductionQueue);
    }

    [Fact]
    public void Without_the_option_nothing_limits_the_army()
    {
        var world = World();
        world.SetMoney(1, 100000);
        world.Scripting.Player(1).MilitaryUnitsLimit = 1000;
        var factory = Spawn(world, "FACTORY", Factory, 20, 20, 3);
        for (var i = 0; i < 5; i++)
            world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        Run(world, 200);
        Assert.Equal(5, world.Units.Count(u => u.TypeId == "TANK"));
        Assert.Null(world.MilitaryLimitLeft(1));
        Assert.Equal(0, world.MilitaryLimitUsed(1));
    }

    [Fact]
    public void The_original_unit_limit_is_a_credit_budget()
    {
        var world = World();
        world.OriginalUnitLimit = true;
        world.SetMoney(1, 100000);
        Assert.Equal(150000, world.MilitaryLimitLeft(1)); // the engine's default
        world.Scripting.Player(1).MilitaryUnitsLimit = 1200;
        var factory = Spawn(world, "FACTORY", Factory, 20, 20, 3);
        for (var i = 0; i < 3; i++)
            world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        world.Issue(new ProduceCommand(1, factory.Id, "HARVESTER")); // not military: never waits
        Run(world, 150);

        // Two tanks of 500 fit into 1200; the third waits (and so does everything queued behind it).
        var tanks = world.Units.Where(u => u.TypeId == "TANK").ToList();
        Assert.Equal(2, tanks.Count);
        Assert.All(tanks, t => Assert.Equal(500, t.LimitValue));
        Assert.Equal(200, world.MilitaryLimitLeft(1));
        Assert.True(world.WaitsForUnitLimit(factory));
        Assert.Equal(100000 - 1000, world.Player(1).Money); // the waiting tank is not paid

        // A destroyed tank frees its credits: the third starts.
        world.ScriptKillUnit(tanks[0].Id);
        Run(world, 100);
        Assert.Equal(2, world.Units.Count(u => u.TypeId == "TANK"));
        Assert.Single(world.Units, u => u.TypeId == "HARVESTER");
        Assert.Equal(200, world.MilitaryLimitLeft(1));

        // A disabled limit (the skirmish AI scripts) does not apply.
        world.Scripting.Player(1).MilitaryUnitsLimitEnabled = false;
        Assert.Null(world.MilitaryLimitLeft(1));
    }

    [Fact]
    public void Cancelling_a_reserved_item_frees_the_limit()
    {
        var world = World();
        world.OriginalUnitLimit = true;
        world.Scripting.Player(1).MilitaryUnitsLimit = 600;
        var factory = Spawn(world, "FACTORY", Factory, 20, 20, 3);
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        Run(world, 2);
        Assert.Equal(500, factory.LimitReserved);
        Assert.Equal(100, world.MilitaryLimitLeft(1));
        world.Issue(new CancelProductionCommand(1, factory.Id, 0));
        Run(world, 1);
        Assert.Equal(0, factory.LimitReserved);
        Assert.Equal(600, world.MilitaryLimitLeft(1));
    }

    [Fact]
    public void New_state_is_hashed_and_survives_a_world_snapshot()
    {
        var world = World();
        world.OriginalUnitLimit = true;
        var plant = Spawn(world, "NUCLEAR", NuclearPlant, 10, 10, 3);
        var reactor = Spawn(world, "REACTOR", Reactor, 10, 13, 2);
        world.AttachAddOn(reactor.Id, plant.Id);
        var battery = Spawn(world, "BATTERY", Battery, 20, 20, 2);
        var factory = Spawn(world, "FACTORY", Factory, 30, 30, 3);
        world.Issue(new SetProductionLoopCommand(1, factory.Id, true));
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        world.Issue(new SelfDestructCommand(1, battery.Id, true));
        Run(world, 30);

        var snapshot = world.CaptureSnapshot();
        var copy = World();
        copy.OriginalUnitLimit = true;
        copy.ApplySnapshot(snapshot);
        Assert.Equal(world.StateHash(), copy.StateHash());
        var restored = copy.Find(reactor.Id)!;
        Assert.Equal(plant.Id, restored.AddOnOf);
        Assert.True(copy.Find(factory.Id)!.ProductionLoop);
        Assert.Equal(battery.SelfDestructTicks, copy.Find(battery.Id)!.SelfDestructTicks);
        Run(world, 40);
        Run(copy, 40);
        Assert.Equal(world.StateHash(), copy.StateHash());

        // The launch setting is part of the hash.
        var other = World();
        var plain = World();
        other.OriginalUnitLimit = true;
        Assert.NotEqual(plain.StateHash(), other.StateHash());
    }
}
