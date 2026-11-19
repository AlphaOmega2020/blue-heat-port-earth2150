using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The ground under buildings (SimWorld.SiteGround, issue #34; docs/roadmap/simulation.md "Ground under buildings"): the
/// level, the site check, the gradual levelling of a site and its terminal states, buildings put down complete,
/// shipyards, LC deliveries, snapshots and determinism.
/// </summary>
public class SiteGroundTests
{
    private static readonly UnitStats Hall = new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats { Footprint = FootprintShape.Rect(2, 2) },
    };

    private static readonly UnitStats Shipyard = new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats { Footprint = FootprintShape.Rect(4, 2), Shipyard = true },
    };

    private static readonly UnitStats Carrier = new() { MaxHp = 600, Movement = MovementClass.Air, VehicleSpeed = 5, Speed = Fix.Zero };

    private static readonly UnitStats LcHall = new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 20, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Rect(2, 2), DeliveredBy = "LCUBU" },
    };

    private static readonly UnitStats Tank = new() { MaxHp = 200, Speed = Fix.FromInt(4) };

    /// <summary>A 48×48 world whose nav grid follows <paramref name="height"/> (raw 8.8 units per vertex) like a loaded level.</summary>
    private static SimWorld World(Func<int, int, int> height, Func<int, int, int>? water = null)
    {
        var world = new SimWorld(new NavGrid(48, 48), seed: 7)
        {
            StatsResolver = blueprint => blueprint switch
            {
                "HALL" => Hall,
                "YARD" => Shipyard,
                "LCUBU" => Carrier,
                "LCHALL" => LcHall,
                _ => Tank,
            },
        };
        world.SetMoney(1, 5000);
        const int vertices = 49;
        var heights = new int[vertices * vertices];
        var levels = new int[vertices * vertices];
        for (var y = 0; y < vertices; y++)
        {
            for (var x = 0; x < vertices; x++)
            {
                heights[y * vertices + x] = height(x, y);
                levels[y * vertices + x] = water?.Invoke(x, y) ?? 0;
            }
        }

        world.Heights = new TerrainHeights(vertices, vertices, heights, levels);
        for (var y = 0; y < 48; y++)
        {
            for (var x = 0; x < 48; x++)
            {
                var (cost, wet) = world.Heights.CellRule(x, y);
                world.Nav.SetTerrainCost(x, y, cost);
                world.Nav.SetWater(x, y, wet);
            }
        }

        return world;
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    private static List<(int X, int Y)> Cells(int x, int y, int width = 2, int height = 2) =>
        Enumerable.Range(0, width * height).Select(i => (x + i % width, y + i / width)).ToList();

    private static IEnumerable<int> Rect(SimWorld world, int x0, int y0, int x1, int y1)
    {
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
                yield return world.Heights![x, y];
        }
    }

    private static Unit Site(SimWorld world) => world.Units.Single(u => u.IsStructure && u.TypeId == "HALL");

    [Fact]
    public void A_site_on_a_slope_levels_its_ground_step_by_step_to_the_mean_of_its_rectangle()
    {
        var world = World((x, _) => 10 * x);
        world.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0)); // no builders: it assembles itself, one unit of work a tick
        Run(world, 1);
        var site = Site(world);
        // Vertices 20..22 across: (200 + 210 + 220) / 3.
        Assert.Equal(210, site.GroundLevel);
        Run(world, 1);
        Assert.Contains(Rect(world, 20, 20, 22, 22), h => h != 210); // one unit of work moves each vertex a step only
        Run(world, 25);
        Assert.False(site.UnderConstruction);
        Assert.All(Rect(world, 20, 20, 22, 22), h => Assert.Equal(210, h));
        Assert.Equal(190, world.Heights![19, 20]); // the ground around stays as it was
    }

    [Fact]
    public void The_step_is_the_largest_difference_over_the_build_time_and_at_least_one()
    {
        var world = World((x, _) => 10 * x);
        world.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(world, 2);
        // Largest difference 10 over 20 units of work: a step of 1 (never 0), so vertices 200 and 220 moved by one a unit.
        var work = Site(world).BuildProgress.FloorToInt();
        Assert.InRange(work, 1, 9);
        Assert.Equal(200 + work, world.Heights![20, 21]);
        Assert.Equal(220 - work, world.Heights![22, 21]);
    }

    [Fact]
    public void Ground_the_sides_do_not_allow_refuses_the_site_while_a_gentle_slope_is_accepted()
    {
        // A pit: the site's vertices at 0, everything around 170 above (the step from the outer row is more than 160).
        var pit = World((x, y) => x is >= 20 and <= 22 && y is >= 20 and <= 22 ? 0 : 170);
        Assert.Equal("site blocked", pit.SiteProblem(Hall, Cells(20, 20), 0, (20, 20)));

        var slope = World((x, _) => 30 * x);
        Assert.Null(slope.SiteProblem(Hall, Cells(20, 20), 0, (20, 20)));
    }

    [Fact]
    public void A_site_needs_two_vertex_rows_of_map_before_it_and_three_after_it()
    {
        var world = World((_, _) => 100);
        Assert.Equal("site blocked", world.SiteProblem(Hall, Cells(1, 20), 0, (1, 20)));
        Assert.Null(world.SiteProblem(Hall, Cells(2, 20), 0, (2, 20)));
        Assert.Equal("site blocked", world.SiteProblem(Hall, Cells(44, 20), 0, (44, 20)));
        Assert.Null(world.SiteProblem(Hall, Cells(43, 20), 0, (43, 20)));
    }

    [Theory]
    [InlineData(27, true)] // neighbour at 17 × 27 = 459, the site's mean (459 + 513 + 540) / 3 = 504: 45 apart
    [InlineData(30, false)] // neighbour at 510, the site's mean 560: 50 apart, more than 48
    public void A_building_next_to_the_site_must_stand_within_48_of_its_level(int slope, bool accepted)
    {
        var world = World((x, _) => slope * x);
        var neighbour = world.SpawnStructure("HALL", 1, (16, 20), 0, Hall, Cells(16, 20));
        world.LevelBuildingGround(neighbour);
        var problem = world.SiteProblem(Hall, Cells(18, 20), 0, (18, 20));
        Assert.Equal(accepted, problem == null);
    }

    [Fact]
    public void Service_corners_spread_at_most_179_and_twist_at_most_160()
    {
        Assert.True(SimWorld.ServiceCornersFit(0, 0, 0, 0));
        Assert.True(SimWorld.ServiceCornersFit(0, 179, 179, 0));
        Assert.False(SimWorld.ServiceCornersFit(0, 180, 180, 0));
        // One corner up: the twist over the other diagonal is that corner's height.
        Assert.True(SimWorld.ServiceCornersFit(0, 160, 0, 0));
        Assert.False(SimWorld.ServiceCornersFit(0, 170, 0, 0));
    }

    [Fact]
    public void A_building_put_down_complete_levels_its_ground_at_once_and_stands_at_the_level()
    {
        var world = World((x, y) => 10 * x + 5 * y);
        var hall = world.SpawnStructure("HALL", 1, (20, 20), 0, Hall, Cells(20, 20));
        var rect = world.LevelBuildingGround(hall);
        Assert.Equal((20, 20, 22, 22), rect);
        // Mean of 10x + 5y over x, y in 20..22: 210 + 105.
        Assert.Equal(315, hall.GroundLevel);
        Assert.All(Rect(world, 20, 20, 22, 22), h => Assert.Equal(315, h));
        Assert.Contains(world.Events, e => e is TerrainChanged);
    }

    [Fact]
    public void A_shipyard_leaves_its_wet_vertices_alone()
    {
        // Land at 300 west of x = 22, sea floor at 0 under water at 200 from x = 22 on.
        var world = World((x, _) => x < 22 ? 300 : 0, (x, _) => x < 22 ? 0 : 200);
        var yard = world.SpawnStructure("YARD", 1, (20, 20), 0, Shipyard, Cells(20, 20, 4, 2));
        world.LevelBuildingGround(yard);
        // Mean over vertices 20..24: (300 + 300 + 0 + 0 + 0) / 5 = 120, below the water + 32.
        Assert.Equal(120, yard.GroundLevel);
        Assert.Equal(120, world.Heights![20, 21]);
        Assert.Equal(120, world.Heights![21, 21]);
        Assert.Equal(0, world.Heights![22, 21]);
        Assert.Equal(0, world.Heights![24, 21]);
    }

    [Fact]
    public void A_site_removed_half_way_leaves_its_ground_as_far_as_it_got()
    {
        var world = World((x, _) => 10 * x);
        world.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(world, 5);
        var site = Site(world);
        var before = Rect(world, 20, 20, 22, 22).ToList();
        Assert.True(world.ScriptRemoveUnit(site.Id));
        Run(world, 5);
        Assert.Equal(before, Rect(world, 20, 20, 22, 22).ToList());
        Assert.NotEqual(200, world.Heights![20, 20]);
        Assert.NotEqual(210, world.Heights![20, 20]);
    }

    [Fact]
    public void A_site_given_to_another_player_goes_on_levelling()
    {
        var world = World((x, _) => 10 * x);
        world.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(world, 5);
        var given = world.ScriptTransferUnit(Site(world).Id, 2)!;
        Assert.Equal(210, given.GroundLevel);
        Run(world, 30); // it keeps assembling itself
        Assert.False(given.UnderConstruction);
        Assert.All(Rect(world, 20, 20, 22, 22), h => Assert.Equal(210, h));
    }

    [Fact]
    public void A_snapshot_mid_levelling_restores_the_level_and_the_step_and_goes_on_hash_for_hash()
    {
        var live = World((x, _) => 10 * x);
        live.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(live, 5);
        var json = JsonSerializer.Serialize(live.CaptureSnapshot());
        var restored = World((x, _) => 10 * x);
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(live.StateHash(), restored.StateHash());
        Assert.Equal(210, Site(restored).GroundLevel);
        for (var i = 0; i < 30; i++)
        {
            live.Step();
            restored.Step();
            Assert.Equal(live.StateHash(), restored.StateHash());
        }

        Assert.All(Rect(restored, 20, 20, 22, 22), h => Assert.Equal(210, h));
    }

    [Fact]
    public void Two_runs_level_the_same_ground_and_hash_alike()
    {
        ulong Play()
        {
            var world = World((x, y) => 7 * x + 3 * y);
            world.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
            world.Issue(new BuildCommand(1, [], "HALL", 26, 20, 0));
            Run(world, 40);
            return world.StateHash();
        }

        Assert.Equal(Play(), Play());
    }

    [Fact]
    public void An_lc_building_comes_down_to_its_level_and_levels_its_ground_on_touchdown()
    {
        var world = World((x, _) => 10 * x);
        world.Issue(new BuildCommand(1, [], "LCHALL", 20, 20, 0));
        Run(world, 1);
        var flight = Assert.Single(world.DeliveryFlights);
        Assert.Equal(210, flight.Foundation); // the level, not the anchor vertex (200)
        var building = world.Units.Single(u => u.TypeId == "LCHALL");
        for (var i = 0; i < 2000 && building.InDelivery; i++)
            world.Step();
        Assert.False(building.InDelivery);
        Assert.Equal(210, building.GroundLevel);
        Assert.All(Rect(world, 20, 20, 22, 22), h => Assert.Equal(210, h));
    }

    [Fact]
    public void Without_terrain_heights_nothing_is_levelled_or_refused()
    {
        var world = new SimWorld(new NavGrid(48, 48), seed: 7) { StatsResolver = _ => Hall };
        world.SetMoney(1, 5000);
        Assert.Null(world.SiteProblem(Hall, Cells(1, 20), 0, (1, 20)));
        world.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(world, 30);
        Assert.Equal(SimWorld.NoGroundLevel, world.Units.Single(u => u.IsStructure).GroundLevel);
    }
}
