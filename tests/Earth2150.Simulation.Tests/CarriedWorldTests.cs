using System.Text.Json;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// A world carried in a snapshot (a campaign's home base between the base phase and the missions, WorldSnapshot version
/// 3) goes on exactly where it was: a busy base captured in the middle of everything, sent through JSON and restored onto
/// the level as loaded steps on with the same state hash, tick by tick, as the base that was never carried.
/// </summary>
public class CarriedWorldTests
{
    private const int Size = 64;

    private static readonly WeaponStats Gun = new()
    {
        Id = "GUN", Range = Fix.FromInt(6), Damage = 30, ShootDelay = 12, ProjectileSpeed = Fix.FromRatio(1, 2),
    };

    private static readonly WeaponStats Shells = new()
    {
        Id = "SHELLS", Range = Fix.FromInt(7), Damage = 20, ShootDelay = 10, MagazineSize = 12, NeedsSupply = true, ProjectileSpeed = Fix.FromRatio(1, 3),
    };

    private static readonly UnitStats Tank = new() { MaxHp = 400, Cost = 300, BuildTicks = 160, Speed = Fix.FromInt(3), Weapons = [Gun] };
    private static readonly UnitStats Howitzer = new() { MaxHp = 500, Cost = 300, BuildTicks = 160, Speed = Fix.FromInt(2), Weapons = [Shells] };
    private static readonly UnitStats Truck = new() { MaxHp = 200, Speed = Fix.FromInt(3) };

    private static readonly UnitStats Builder = new()
    {
        MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3),
        Builder = new BuilderStats { Wall = "WALL", TunnelId = 36, TunnelTicks = 20, FlattenTicks = 20, TrenchTicks = 20 },
    };

    private static readonly UnitStats Carrier = new()
    {
        MaxHp = 200, Speed = Fix.FromInt(3), Harvest = new HarvestStats { Mode = HarvestMode.Carry, Capacity = 2, TicksPerContainer = 10 },
    };

    private static readonly UnitStats Digger = new()
    {
        MaxHp = 200, Speed = Fix.FromInt(3), Harvest = new HarvestStats { Mode = HarvestMode.Dig, Capacity = 2, TicksPerContainer = 20 },
    };

    private static readonly UnitStats Repairer = new()
    {
        MaxHp = 300, Speed = Fix.FromInt(2), Repair = new RepairStats { Id = "REPAIR", HpPerStep = 2, TicksPerStep = 4 },
    };

    private static readonly UnitStats Supplier = new()
    {
        MaxHp = 300, Speed = Fix.FromInt(4), Movement = MovementClass.Air, Supply = new SupplyStats { Capacity = 60, PutTicks = 32, LoadTicks = 32 },
    };

    private static readonly UnitStats Craft = new() { MaxHp = 1500, Speed = Fix.Zero, Movement = MovementClass.Air, TransportCapacity = 10 };

    private static UnitStats Building(StructureRole role, int buildTicks = 200, int ticksPerContainer = 0, int smelt = 0, string? transporter = null, FootprintShape? footprint = null) => new()
    {
        MaxHp = 2000, Cost = 500, BuildTicks = buildTicks, Speed = Fix.Zero,
        Structure = new StructureStats { Role = role, TicksPerContainer = ticksPerContainer, SmeltTicks = smelt, Transporter = transporter, Footprint = footprint },
    };

    private static readonly UnitStats Factory = Building(StructureRole.Factory);
    private static readonly UnitStats Lab = Building(StructureRole.ResearchCenter);
    private static readonly UnitStats Mine = Building(StructureRole.Mine, ticksPerContainer: 40);
    private static readonly UnitStats Refinery = Building(StructureRole.Refinery, smelt: 20);
    private static readonly UnitStats Depot = Building(StructureRole.SupplyCenter);
    private static readonly UnitStats Zone = Building(StructureRole.LandingZone, transporter: "CRAFT");
    private static readonly UnitStats Headquarters = Building(StructureRole.None, buildTicks: 1800, footprint: FootprintShape.Rect(3, 3));
    private static readonly UnitStats Entrance = new() { MaxHp = 750, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.TunnelEntrance } };
    private static readonly UnitStats Wall = new() { MaxHp = 300, Cost = 10, BuildTicks = 60, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.Wall };

    private static UnitStats Stats(string blueprint) => blueprint switch
    {
        "TANK" => Tank, "HOWITZER" => Howitzer, "TRUCK" => Truck, "BUILDER" => Builder, "CARRIER" => Carrier, "DIGGER" => Digger,
        "REPAIR" => Repairer, "SUPPLIER" => Supplier, "CRAFT" => Craft, "FACTORY" => Factory, "LAB" => Lab, "MINE" => Mine,
        "REFINERY" => Refinery, "DEPOT" => Depot, "ZONE" => Zone, "HQ" => Headquarters, "EN1" or "EN2" => Entrance, "WALL" => Wall,
        _ => Tank,
    };

    private static List<(int X, int Y)> Square(int x, int y, int size) =>
        Enumerable.Range(0, size * size).Select(i => (x + i % size, y + i / size)).ToList();

    private static Unit Place(SimWorld world, string type, int owner, int x, int y, int size) =>
        world.SpawnStructure(type, owner, (x, y), 0, Stats(type), Square(x, y, size));

    /// <summary>
    /// The base level as loaded: a plain with a ridge along vertex column 4, two ore fields, tunnels under an entrance
    /// pair at (6, 20), player 1's buildings, builders, harvesters, tanks, a repair unit, a supply transporter with a
    /// howitzer low on shells, two trucks by the landing zone, and player 2's tanks to the east.
    /// </summary>
    private static SimWorld Level()
    {
        const int vertices = Size + 1;
        var heights = new int[vertices * vertices];
        for (var y = 0; y < vertices; y++)
        {
            for (var x = 0; x < vertices; x++)
                heights[y * vertices + x] = x == 4 ? 1512 : 1000;
        }

        var ore = new int[Size * Size];
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
                ore[y * Size + x] = (x is >= 48 and <= 53 && y is >= 48 and <= 53) || (x is >= 44 and <= 48 && y is >= 4 and <= 8) ? 100 : 0;
        }

        var nav = new NavGrid(Size, Size);
        var world = new SimWorld(nav, 2150, new ResourceField(Size, Size, ore))
        {
            StatsResolver = Stats, Heights = new TerrainHeights(vertices, vertices, heights),
            ResearchCatalog = new Dictionary<int, ResearchDef>
            {
                [1] = new(1, "RES_ARMOUR", 400, 900, []),
                [2] = new(2, "RES_SHELLS", 300, 700, [1]),
            },
            TransportMode = TransportMode.Original, WorldNumber = 2, CanTravelTo = (_, _) => false,
        };
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
                nav.SetTerrainCost(x, y, world.Heights.CellRule(x, y).Cost);
        }

        var underground = new NavGrid(Size, Size, NavGrid.Blocked);
        var plane = Enumerable.Repeat((byte)0x40, Size * Size).ToArray();
        void Open(int x, int y)
        {
            underground.SetTerrainCost(x, y, NavGrid.Normal);
            plane[y * Size + x] = 8;
        }

        for (var x = 5; x <= 12; x++)
            Open(x, 20);
        foreach (var (x, y) in Square(5, 19, 3))
            Open(x, y);
        world.SetUnderground(underground, plane);
        world.SpawnStructure("EN1", 1, (6, 20), 0, Entrance, []);
        world.SpawnStructure("EN2", 1, (6, 20), 0, Entrance, [], SimWorld.UndergroundLayer);

        world.SetMoney(1, 30000);
        world.SetMoney(2, 5000);
        Place(world, "FACTORY", 1, 20, 6, 3);
        var lab = Place(world, "LAB", 1, 26, 6, 2);
        world.ScriptDamageUnit(lab.Id, 1200); // the repair unit takes care of it
        Place(world, "MINE", 1, 50, 50, 2);
        Place(world, "REFINERY", 1, 40, 50, 3);
        Place(world, "DEPOT", 1, 30, 30, 2);
        Place(world, "ZONE", 1, 34, 14, 1);
        for (var i = 0; i < 4; i++)
            world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(10 + 2 * i, 14), 0, Builder);
        world.SpawnUnit("CARRIER", 1, FixVec2.CellCenter(46, 46), 0, Carrier);
        world.SpawnUnit("DIGGER", 1, FixVec2.CellCenter(40, 10), 0, Digger);
        for (var i = 0; i < 4; i++)
            world.SpawnUnit("TANK", 1, FixVec2.CellCenter(14 + i, 30), 0, Tank);
        world.SpawnUnit("REPAIR", 1, FixVec2.CellCenter(28, 10), 0, Repairer);
        world.SpawnUnit("SUPPLIER", 1, FixVec2.CellCenter(32, 33), 0, Supplier);
        var howitzer = world.SpawnUnit("HOWITZER", 1, FixVec2.CellCenter(36, 36), 0, Howitzer);
        world.ScriptSetAmmo(howitzer.Id, 25);
        for (var i = 0; i < 2; i++)
            world.SpawnUnit("TRUCK", 1, FixVec2.CellCenter(30 + i, 18), 0, Truck);
        for (var i = 0; i < 3; i++)
            world.SpawnUnit("TANK", 2, FixVec2.CellCenter(58, 28 + 2 * i), 32768, Tank);
        return world;
    }

    private static List<int> Ids(SimWorld world, string type, int owner = 1) =>
        world.Units.Where(u => u.TypeId == type && u.Owner == owner && u.IsAlive).Select(u => u.Id).ToList();

    /// <summary>Everything at once: construction, a wall line, levelling, a tunnel, production, research, harvesting, moving, a fight and the transporter.</summary>
    private static void GetBusy(SimWorld world)
    {
        var builders = Ids(world, "BUILDER");
        world.Issue(new BuildCommand(1, [builders[0]], "HQ", 16, 22, 0));
        world.Issue(new BuildWallCommand(1, [builders[1]], (12, 40), (24, 40)));
        world.Issue(new FlattenCommand(1, [builders[2]], (2, 30), (6, 34)));
        world.Issue(new DigTunnelCommand(1, [builders[3]], (6, 21), (6, 30)));
        var factory = Ids(world, "FACTORY")[0];
        for (var i = 0; i < 3; i++)
            world.Issue(new ProduceCommand(1, factory, "TANK"));
        world.Issue(new SetRallyPointCommand(1, factory, 24, 16));
        world.Issue(new ResearchCommand(1, 1));
        world.Issue(new ResearchCommand(1, 2));
        var tanks = Ids(world, "TANK");
        world.Issue(new MoveCommand(1, tanks.Take(2).ToList(), 58, 4));
        world.Issue(new AttackMoveCommand(1, tanks.Skip(2).ToList(), 56, 30));
        Assert.NotNull(world.CreateTransporter(1, docked: true));
        world.Issue(new TravelCommand(1, Ids(world, "TRUCK"), 0));
    }

    private static string Json(WorldSnapshot snapshot) => JsonSerializer.Serialize(snapshot);

    [Fact]
    public void A_busy_base_carried_mid_activity_goes_on_exactly_as_if_it_had_never_been_carried()
    {
        var live = Level();
        GetBusy(live);
        // Into the thick of it: the trucks board, the transporter starts unloading them again, shots fly.
        for (var i = 0; i < 260; i++)
            live.Step();
        var craft = live.TransporterOf(1)!;
        Assert.Equal(2, craft.Cargo.Count);
        live.Issue(new TransporterUnloadCommand(1, craft.UnitId));
        for (var i = 0; i < 12; i++)
            live.Step();
        for (var i = 0; i < 400 && live.Projectiles.Count == 0; i++)
            live.Step();

        // What is going on at the moment it is carried.
        var builders = Ids(live, "BUILDER").Select(live.Find).ToList();
        Assert.Contains(builders, b => b!.Order == UnitOrder.Build && live.Find(b.BuildSiteId) is { UnderConstruction: true, TypeId: "HQ" });
        Assert.Contains(builders, b => b!.Order == UnitOrder.Terraform);
        Assert.Contains(builders, b => b!.Order == UnitOrder.Dig);
        Assert.NotEmpty(live.TerraformJobs);
        var factory = live.Find(Ids(live, "FACTORY")[0])!;
        Assert.True(factory.ProductionQueue.Count > 0 && factory.ProductionProgress > Fix.Zero, $"queue {factory.ProductionQueue.Count}");
        Assert.True(live.Player(1).Research is { Started: true, Queue.Count: > 0 } research && research.DoneOf(research.Current) > 0);
        Assert.Contains(live.Units, u => u.Stats.Harvest != null && u.Order == UnitOrder.Harvest && u.Harvest != HarvestState.Idle);
        Assert.Contains(live.Units, u => u is { Owner: 1, IsStructure: false, Order: UnitOrder.Move or UnitOrder.Attack, IsMoving: true });
        Assert.NotEmpty(live.Projectiles);
        Assert.NotEqual(TransporterPhase.Docked, live.TransporterOf(1)!.Phase);

        // Carried through JSON (the campaign state) and restored onto the level as loaded.
        var json = Json(live.CaptureSnapshot());
        var restored = Level();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(live.Tick, restored.Tick);
        Assert.Equal(live.StateHash(), restored.StateHash());
        Assert.Equal(json, Json(restored.CaptureSnapshot())); // carried again unchanged

        // Both go on the same, tick by tick: construction, works, terraforming and digging, production, research,
        // harvesting, repair and supply, the fight and the transporter.
        for (var i = 0; i < 2400; i++)
        {
            live.Step();
            restored.Step();
            Assert.True(live.StateHash() == restored.StateHash(), $"diverged at tick {live.Tick}");
        }

        Assert.Equal(Json(live.CaptureSnapshot()), Json(restored.CaptureSnapshot()));
        // And they did go on: the headquarters stands, the research finished, the trucks are out of the transporter.
        Assert.Contains(restored.Units, u => u is { TypeId: "HQ", UnderConstruction: false });
        Assert.Contains(1, restored.Player(1).Research.Completed);
        Assert.Equal(2, Ids(restored, "TRUCK").Count);
        Assert.Empty(restored.TransporterOf(1)!.Cargo);
    }

    [Fact]
    public void A_version_2_snapshot_still_loads_with_its_units_idle()
    {
        var live = Level();
        GetBusy(live);
        for (var i = 0; i < 200; i++)
            live.Step();
        var snapshot = live.CaptureSnapshot();
        // As written before the orders were carried: no ids, activities, tick or anything in progress.
        snapshot.Version = 2;
        foreach (var e in snapshot.Entities)
        {
            e.Id = 0;
            e.Activity = null;
        }

        var restored = Level();
        var entities = restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(Json(snapshot))!);
        Assert.Equal(snapshot.Entities.Count, entities.Count);
        Assert.Equal(0, restored.Tick);
        Assert.All(entities, u => Assert.Equal(UnitOrder.Idle, u.Order));
        Assert.Empty(restored.TerraformJobs);
        Assert.Equal(live.Player(1).Money, restored.Player(1).Money);
        for (var i = 0; i < 100; i++)
            restored.Step();
    }
}
