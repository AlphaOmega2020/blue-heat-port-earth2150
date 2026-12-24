using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Ships, shipyards and the water rules (SimWorld.Naval).</summary>
public class NavalTests
{
    private static readonly WeaponStats Gun = new() { Id = "SHIPGUN", Range = Fix.FromInt(6), Damage = 40, ShootDelay = 10 };

    private static readonly UnitStats Ship = new()
    {
        MaxHp = 300, Cost = 300, BuildTicks = 60, Speed = Fix.FromInt(2), Movement = MovementClass.Naval, Weapons = [Gun],
    };

    private static readonly UnitStats Tank = new() { MaxHp = 300, Cost = 300, BuildTicks = 60, Speed = Fix.FromInt(2), Weapons = [Gun] };

    private static readonly UnitStats Yard = new()
    {
        MaxHp = 3000, Cost = 1500, BuildTicks = 100, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.Factory, Shipyard = true, Footprint = FootprintShape.Rect(4, 3, 1, 1) },
    };

    private static readonly UnitStats Factory = new()
    {
        MaxHp = 3000, Cost = 1000, BuildTicks = 100, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.Factory },
    };

    /// <summary>Land on x &lt; 20, a sea on x ≥ 20 whose first column is shallow shore; a 2×2 pond at (5..6, 5..6).</summary>
    private static SimWorld World()
    {
        var nav = new NavGrid(48, 48);
        for (var y = 0; y < 48; y++)
        {
            for (var x = 0; x < 48; x++)
            {
                var sea = x >= 20;
                var pond = x is 5 or 6 && y is 5 or 6;
                if (!sea && !pond)
                    continue;
                nav.SetWater(x, y, true);
                nav.SetTerrainCost(x, y, NavGrid.Blocked);
                if (x == 20 || pond)
                    nav.SetBank(x, y, true);
            }
        }

        var world = new SimWorld(nav, seed: 11)
        {
            StatsResolver = blueprint => blueprint switch
            {
                "YARD" => Yard,
                "FACTORY" => Factory,
                "SHIP" => Ship,
                _ => Tank,
            },
        };
        world.SetMoney(1, 20000);
        return world;
    }

    private static List<(int X, int Y)> Rect(int x, int y, int w, int h) =>
        Enumerable.Range(0, w * h).Select(i => (x + i % w, y + i / w)).ToList();

    private static void Run(SimWorld world, int ticks, List<SimEvent>? log = null)
    {
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            log?.AddRange(world.Events);
        }
    }

    [Fact]
    public void Shipyards_stand_on_the_shore_line()
    {
        var world = World();
        Assert.Equal("shipyard needs water", world.SiteProblem(Yard, Rect(10, 10, 3, 3)));
        Assert.Equal("shipyard needs a shore", world.SiteProblem(Yard, Rect(25, 10, 3, 3)));
        Assert.Equal("shipyard needs open water", world.SiteProblem(Yard, Rect(4, 4, 2, 3))); // half over the pond
        Assert.Null(world.SiteProblem(Yard, Rect(18, 10, 4, 3))); // two columns of land, the shallow shore and open water
        // With a heading the dock must face the water (+x here), not the land.
        Assert.Null(world.SiteProblem(Yard, Rect(18, 10, 4, 3), heading: 0));
        Assert.Equal("dock must face the water", world.SiteProblem(Yard, Rect(18, 10, 4, 3), heading: 32768));
        // Ordinary buildings still need dry ground.
        Assert.Equal("site blocked", world.SiteProblem(Factory, Rect(18, 10, 4, 3)));
        Assert.Null(world.SiteProblem(Factory, Rect(10, 10, 3, 3)));

        world.Issue(new BuildCommand(1, [], "YARD", 19, 11, 0));
        world.Issue(new BuildCommand(1, [], "YARD", 10, 30, 0));
        var log = new List<SimEvent>();
        Run(world, 2, log);
        Assert.Single(world.Units, u => u.TypeId == "YARD");
        Assert.Contains(log, e => e is CommandRejected { Reason: "shipyard needs water" });
    }

    [Fact]
    public void Shipyards_build_ships_onto_open_water_and_factories_do_not()
    {
        var world = World();
        var yard = world.SpawnStructure("YARD", 1, (19, 11), 16384, Yard, Rect(18, 10, 4, 3));
        var factory = world.SpawnStructure("FACTORY", 1, (8, 30), 0, Factory, Rect(7, 29, 3, 3));
        var log = new List<SimEvent>();
        world.Issue(new ProduceCommand(1, yard.Id, "TANK"));
        world.Issue(new ProduceCommand(1, factory.Id, "SHIP"));
        world.Issue(new ProduceCommand(1, yard.Id, "SHIP"));
        Run(world, 120, log);
        Assert.Contains(log, e => e is CommandRejected { Reason: "shipyards build ships" });
        Assert.Contains(log, e => e is CommandRejected { Reason: "ships need a shipyard" });
        var ship = Assert.Single(world.Units, u => u.TypeId == "SHIP");
        var (x, y) = ship.Position.Cell;
        Assert.True(world.Nav.IsPassable(x, y, MovementClass.Naval), $"ship at {ship.Position.Cell}");
        Assert.DoesNotContain(world.Units, u => u.TypeId == "TANK");
    }

    [Fact]
    public void Ships_keep_off_shallow_shore_and_bridges_but_hover_units_cross()
    {
        var nav = new NavGrid(30, 10);
        for (var y = 0; y < 10; y++)
        {
            for (var x = 0; x < 30; x++)
            {
                nav.SetWater(x, y, true);
                nav.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        // A bridge across the whole channel at x = 15, a shallow bank along y = 0.
        for (var y = 0; y < 10; y++)
        {
            nav.SetDeck(15, y, true);
            nav.SetTerrainCost(15, y, NavGrid.Normal);
        }

        for (var x = 0; x < 30; x++)
        {
            nav.SetBank(x, 0, true);
            nav.SetTerrainCost(x, 0, NavGrid.Normal);
        }

        var finder = new Pathfinder(nav);
        var ship = finder.FindPath((5, 5), (25, 5), MovementClass.Naval);
        var hover = finder.FindPath((5, 5), (25, 5), MovementClass.Hover);
        Assert.DoesNotContain(ship, c => c.X >= 15); // stops short of the bridge
        Assert.Equal((25, 5), hover[^1]);
        Assert.False(nav.IsPassable(4, 0, MovementClass.Naval));
        Assert.True(nav.IsPassable(4, 0, MovementClass.Hover));
        Assert.True(nav.IsPassable(4, 0, MovementClass.Ground)); // a bank carries vehicles too
        Assert.False(nav.IsPassable(4, 5, MovementClass.Ground));
        Assert.True(nav.IsPassable(15, 5, MovementClass.Ground));
    }

    [Fact]
    public void Ships_shell_the_shore_without_chasing_inland_and_turn_their_guns_to_bear()
    {
        var world = World();
        // A gun that only covers the bow (±45°); the ship lies broadside to the shore.
        var bowGun = new WeaponStats { Id = "BOWGUN", Range = Fix.FromInt(6), Damage = 40, ShootDelay = 10, YawHalfRange = 8192 };
        var gunboat = new UnitStats { MaxHp = 300, Speed = Fix.FromInt(2), Movement = MovementClass.Naval, Weapons = [bowGun] };
        var ship = world.SpawnUnit("SHIP", 1, FixVec2.CellCenter(23, 20), heading: 16384, stats: gunboat);
        var onBeach = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(18, 20), stats: new UnitStats { MaxHp = 300 });
        var inland = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(13, 21), stats: new UnitStats { MaxHp = 300 });
        var log = new List<SimEvent>();
        Run(world, 200, log);
        Assert.True(onBeach.Hp < 300 || !onBeach.IsAlive, "the tank on the beach is shelled");
        Assert.Equal(300, inland.Hp);
        var (x, y) = ship.Position.Cell;
        Assert.True(world.Nav.IsPassable(x, y, MovementClass.Naval));

        // Out of range inland: the ship does not set off after it (it would only beach itself at the shore).
        Run(world, 600, log);
        Assert.NotEqual(UnitOrder.Attack, ship.Order);
        Assert.Equal(300, inland.Hp);
    }
}
