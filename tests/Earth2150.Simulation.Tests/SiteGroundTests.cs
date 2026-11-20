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

    private static UnitStats Placed(StructureStats structure) => new() { MaxHp = 1000, Cost = 100, BuildTicks = 20, Speed = Fix.Zero, Structure = structure };

    // Buildings with a service cell two cells east of the anchor (facing east): an exit, a landing pad, a loading point.
    private static readonly UnitStats ExitFactory = Placed(new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.Rect(2, 2), Exit = (2, 0) });
    private static readonly UnitStats PadZone = Placed(new StructureStats { Role = StructureRole.LandingZone, Footprint = FootprintShape.Rect(2, 2), Landing = (2, 0) });
    private static readonly UnitStats LoadingMine = Placed(new StructureStats { Role = StructureRole.Mine, Footprint = FootprintShape.Rect(2, 2), Loading1 = (2, 0) });

    /// <summary>Vertex columns 0 to 19 at 0, column 20 at 100, from 21 on at 300: for a site at (20, 20) cell (19, y) beside it is gentle (slope 100), cell (20, y) inside it steep (200).</summary>
    private static int Terrace(int x, int y) => x <= 19 ? 0 : x == 20 ? 100 : 300;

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
                // The classes of the level loader (LevelLoader.CellClass): all four corners under water a water cell, some the
                // bank, a dry cell the slope class from the slope limit on.
                var wetCorners = (world.Heights.IsWet(x, y) ? 1 : 0) + (world.Heights.IsWet(x + 1, y) ? 1 : 0) +
                                 (world.Heights.IsWet(x, y + 1) ? 1 : 0) + (world.Heights.IsWet(x + 1, y + 1) ? 1 : 0);
                if (wetCorners == 4)
                    world.Nav.SetClass(x, y, NavGrid.ClassWater);
                else if (wetCorners > 0)
                    world.Nav.SetClass(x, y, NavGrid.ClassBank);
                else if (world.Heights.Slope(x, y) >= TerrainHeights.SlopeClassLimit)
                    world.Nav.SetClass(x, y, NavGrid.ClassSlope);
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

    /// <summary>The world's heights: the test factory always gives it some.</summary>
    private static TerrainHeights HeightsOf(SimWorld world) =>
        world.Heights ?? throw new InvalidOperationException("The test factory always gives a world heights.");

    /// <summary>A snapshot read back from its JSON (never null for one the world wrote).</summary>
    private static WorldSnapshot ReadSnapshot(string json) =>
        JsonSerializer.Deserialize<WorldSnapshot>(json) ?? throw new InvalidOperationException("The snapshot JSON read back as null.");

    private static IEnumerable<int> Rect(SimWorld world, int x0, int y0, int x1, int y1)
    {
        var heights = world.Heights ?? throw new InvalidOperationException("The test factory always gives a world heights.");
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
                yield return heights[x, y];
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
        Assert.Equal(190, HeightsOf(world)[19, 20]); // the ground around stays as it was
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
        Assert.Equal(200 + work, HeightsOf(world)[20, 21]);
        Assert.Equal(220 - work, HeightsOf(world)[22, 21]);
    }

    [Fact]
    public void A_step_above_one_is_the_largest_difference_divided_by_the_build_time()
    {
        // Vertex columns 20 to 22 at 100, 200, 300 (rows alike): the level is 200, the largest difference 100 over 20 units of work: a step of 5.
        var world = World((x, _) => x == 21 ? 200 : x == 22 ? 300 : 100);
        world.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(world, 2);
        var site = Site(world);
        Assert.Equal(200, site.GroundLevel);
        var work = site.BuildProgress.FloorToInt();
        Assert.InRange(work, 1, 9);
        Assert.Equal(100 + 5 * work, HeightsOf(world)[20, 21]);
        Assert.Equal(300 - 5 * work, HeightsOf(world)[22, 21]);
        Assert.Equal(200, HeightsOf(world)[21, 21]); // already at the level
    }

    [Fact]
    public void A_site_on_a_bridge_deck_is_refused()
    {
        var world = World((_, _) => 100);
        Assert.Null(world.SiteProblem(Hall, Cells(20, 20), 0, (20, 20)));
        world.Nav.SetDeck(21, 21, true); // a level's bridge: the deck cell is passable, no works entry
        Assert.False(world.SiteCellBlocked(Hall, 20, 20));
        Assert.True(world.SiteCellBlocked(Hall, 21, 21));
        Assert.Equal("site blocked", world.SiteProblem(Hall, Cells(20, 20), 0, (20, 20)));
        Assert.False(world.SiteCellBlocked(Shipyard, 20, 20));
        Assert.True(world.SiteCellBlocked(Shipyard, 21, 21));
        Assert.Equal("site blocked", world.SiteProblem(Shipyard, Cells(20, 20, 4, 2), 0, (20, 20)));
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
    public void A_shipyard_leaves_the_vertices_of_its_water_cells_alone()
    {
        // Land at 300 west of x = 22, sea floor at 0 under water at 200 from x = 22 on.
        var world = World((x, _) => x < 22 ? 300 : 0, (x, _) => x < 22 ? 0 : 200);
        var yard = world.SpawnStructure("YARD", 1, (20, 20), 0, Shipyard, Cells(20, 20, 4, 2));
        world.LevelBuildingGround(yard);
        // Mean over vertices 20..24: (300 + 300 + 0 + 0 + 0) / 5 = 120, below the water (200): the yard stands at the water.
        Assert.Equal(200, yard.GroundLevel);
        Assert.Equal(200, HeightsOf(world)[20, 21]);
        Assert.Equal(200, HeightsOf(world)[21, 21]);
        Assert.Equal(0, HeightsOf(world)[22, 21]);
        Assert.Equal(0, HeightsOf(world)[24, 21]);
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
        Assert.NotEqual(200, HeightsOf(world)[20, 20]);
        Assert.NotEqual(210, HeightsOf(world)[20, 20]);
    }

    [Fact]
    public void A_site_given_to_another_player_goes_on_levelling()
    {
        var world = World((x, _) => 10 * x);
        world.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(world, 5);
        var given = world.ScriptTransferUnit(Site(world).Id, 2);
        Assert.NotNull(given);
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
        restored.ApplySnapshot(ReadSnapshot(json));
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

    // ---------------------------------------------------------------- service cells, terminal states, snapshots, shipyards

    public static TheoryData<string, UnitStats, string> ServiceCases => new()
    {
        { "factory", ExitFactory, "exit blocked" },
        { "landing zone", PadZone, "landing pad blocked" },
        { "mine", LoadingMine, "loading point blocked" },
    };

    // The site's vertices are columns 20 to 22 (rows 20 to 22): 0, 0 and 240, so its level is their mean, 80. The service cell (22, 20)
    // beside it has its two near corners (column 22) on the site, where the level stands in for the map's 240, and its two far corners
    // (column 23) off it. Rough: the far corners at 270, so the spread with the level is 190 (refused), while read from the map it
    // would be 30 (accepted). Tame: the far corners at 0, so the spread with the level is 80 (accepted), while read from the map it
    // would be 240 (refused). Either way the cells of the site itself (slope 240) stay passable.
    private static int RoughService(int x, int _) => x < 22 ? 0 : x == 22 ? 240 : 270;

    private static int TameService(int x, int _) => x < 22 ? 0 : x == 22 ? 240 : 0;

    [Theory]
    [MemberData(nameof(ServiceCases))]
    public void A_service_cell_whose_corners_spread_over_179_with_the_level_put_in_refuses_the_site(string name, UnitStats stats, string problem)
    {
        var footprint = SimWorld.FootprintOf(stats, (20, 20), 0);
        Assert.Equal(problem, World(RoughService).SiteProblem(stats, footprint, 0, (20, 20)));
        // The corners on the site count at the level: the same site on ground whose far corners are near it stands.
        Assert.True(World(TameService).SiteProblem(stats, footprint, 0, (20, 20)) == null, name);
    }

    [Theory]
    [MemberData(nameof(ServiceCases))]
    public void The_service_cell_the_ground_refuses_is_reported_for_the_placement_plan(string name, UnitStats stats, string problem)
    {
        var footprint = SimWorld.FootprintOf(stats, (20, 20), 0);
        Span<ServiceCell> cells = stackalloc ServiceCell[SimWorld.MaxServiceCells];
        var count = SimWorld.ServiceCells(stats, (20, 20), 0, footprint, cells);
        var rough = World(RoughService);
        var tame = World(TameService);
        var roughBlocked = 0;
        for (var i = 0; i < count; i++)
        {
            Assert.False(tame.ServiceCellGroundBlocked(stats, footprint, cells[i]), name);
            if (rough.ServiceCellGroundBlocked(stats, footprint, cells[i]))
                roughBlocked++;
        }

        Assert.Equal(1, roughBlocked); // the one cell whose refusal SiteProblem names
        Assert.Equal(problem, rough.SiteProblem(stats, footprint, 0, (20, 20)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_outer_rows_a_side_reads_are_two_and_three_vertices_out_on_the_right_and_bottom(bool right)
    {
        // The site's vertices (20 to 22 across, rows alike) are 100, so its level is 100. The top, left and (right: bottom) side are
        // refused by an outer row at 400 with 100 beyond it (a step of 300), so only the far side can accept the site. The original
        // reads it at two and three vertices out (columns 24 and 25): a ridge in column 23, one out, is skipped, one in column 24 is not.
        int Ground(int x, int y, int ridge)
        {
            var (a, b) = right ? (x, y) : (y, x); // the bottom case is the right case turned over the diagonal
            if (a is >= 20 and <= 22 && b is >= 20 and <= 22)
                return 100;
            if (b is >= 20 and <= 22 && a == 19 || a is >= 20 and <= 22 && (b == 19 || b == 24))
                return 400;
            return a == ridge ? 1000 : 100;
        }

        var footprint = Cells(20, 20);
        Assert.Null(World((x, y) => Ground(x, y, 23)).SiteProblem(Hall, footprint, 0, (20, 20)));
        Assert.Equal("site blocked", World((x, y) => Ground(x, y, 24)).SiteProblem(Hall, footprint, 0, (20, 20)));
    }

    [Fact]
    public void A_level_bridge_deck_on_a_dry_ring_cell_keeps_its_forced_cost_when_a_building_levels_the_ground_beside_it()
    {
        var world = World(Terrace);
        // The cell (19, 21) beside the site is gentle now and steep once the site's ground is level (233); a deck forces it to normal.
        world.Nav.SetTerrainCost(19, 21, NavGrid.Normal);
        world.Nav.SetDeck(19, 21, true);
        var hall = world.SpawnStructure("HALL", 1, (20, 20), 0, Hall, Cells(20, 20));
        world.LevelBuildingGround(hall);
        Assert.Equal(233, hall.GroundLevel);
        Assert.Equal(NavGrid.Normal, world.Nav.TerrainCost(19, 21));
        Assert.Equal(TerrainHeights.SteepCost, world.Nav.TerrainCost(19, 20)); // the cell beside it without a deck is derived again
    }

    [Theory]
    [InlineData(27, true)] // neighbour at 17 × 27 = 459, the site's mean (459 + 513 + 540) / 3 = 504: 45 apart
    [InlineData(30, false)] // neighbour at 510, the site's mean 560: 50 apart, more than 48
    public void A_neutral_building_levelled_through_LevelGroundUnder_counts_as_a_neighbour_of_the_site(int slope, bool accepted)
    {
        var world = World((x, _) => slope * x);
        Assert.NotNull(world.LevelGroundUnder(Cells(16, 20), (16, 20)));
        Assert.Equal(accepted, world.SiteProblem(Hall, Cells(18, 20), 0, (18, 20)) == null);
        Assert.Null(world.SiteProblem(Hall, Cells(30, 20), 0, (30, 20))); // far from it nothing is compared
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_site_sold_or_destroyed_half_way_leaves_its_ground_as_far_as_it_got_and_derives_the_costs_around_it_again(bool sold)
    {
        var world = World(Terrace);
        world.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(world, 5);
        var site = Site(world);
        var before = Rect(world, 20, 20, 22, 22).ToList();
        Assert.Equal(TerrainHeights.SteepCost, world.Nav.TerrainCost(20, 21)); // steep until the ground is final
        if (sold)
            world.Issue(new SellCommand(1, site.Id));
        else
            world.ScriptKillUnit(site.Id);
        Run(world, 2);
        Assert.DoesNotContain(world.Units, u => u.Id == site.Id);
        Assert.Equal(before, Rect(world, 20, 20, 22, 22).ToList()); // the ground stays as far as it got
        Assert.NotEqual(233, HeightsOf(world)[20, 20]);
        // The vertices have moved a few steps towards each other: the cell between them is no longer steep.
        Assert.Equal(NavGrid.Normal, world.Nav.TerrainCost(20, 21));
        Assert.Equal(NavGrid.ClassSlope, world.Nav.ClassAt(20, 21)); // still 94 or more across it
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_finished_building_going_away_derives_the_classes_around_it_again_over_what_a_neighbouring_site_changed(bool removed)
    {
        // The layout of the mid-levelling snapshot test below: building A (20, 20) finishes at 233, the cells east of it (column 22)
        // span 233 to 333 and are of the slope class. Site B (23, 20) then moves their shared column 23 down: the heights say soil
        // (under 94), but no site derives the class again until one ends or goes away.
        int Height(int x, int y) => x <= 19 ? 0 : x == 20 ? 100 : x <= 22 ? 300 : x == 23 ? 333 : x == 24 ? 200 : 100;
        var world = World(Height);
        world.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(world, 30);
        var finished = world.Units.Single(u => u.IsStructure && !u.UnderConstruction);
        Assert.Equal(233, finished.GroundLevel);
        world.Issue(new BuildCommand(1, [], "HALL", 23, 20, 0));
        Run(world, 5);
        Assert.Contains(world.Units, u => u.IsStructure && u.UnderConstruction);
        Assert.True(HeightsOf(world).Slope(22, 21) < TerrainHeights.SlopeClassLimit);
        Assert.Equal(NavGrid.ClassSlope, world.Nav.ClassAt(22, 21)); // stale

        // The finished building goes: the rectangle around it is baked again, as the original does when a building goes away.
        if (removed)
        {
            Assert.True(world.ScriptRemoveUnit(finished.Id));
        }
        else
        {
            world.ScriptKillUnit(finished.Id);
            Run(world, 1);
        }

        Assert.DoesNotContain(world.Units, u => u.Id == finished.Id);
        Assert.Equal(NavGrid.ClassSoil, world.Nav.ClassAt(22, 21));
    }

    [Fact]
    public void An_lc_building_lost_on_its_way_down_leaves_the_ground_untouched()
    {
        var world = World((x, _) => 10 * x);
        world.Issue(new BuildCommand(1, [], "LCHALL", 20, 20, 0));
        Run(world, 50);
        var building = world.Units.Single(u => u.TypeId == "LCHALL");
        Assert.True(building.InDelivery);
        world.ScriptKillUnit(building.Id); // shot: it falls, and is destroyed on the ground
        for (var i = 0; i < 500 && world.Find(building.Id) != null; i++)
            world.Step();
        Assert.Null(world.Find(building.Id));
        Assert.Empty(HeightsOf(world).Changes);
    }

    [Fact]
    public void The_ground_costs_and_classes_around_a_finished_site_are_derived_again_and_a_snapshot_carries_them()
    {
        var live = World(Terrace);
        Assert.Equal(TerrainHeights.SteepCost, live.Nav.TerrainCost(20, 21));
        Assert.Equal(NavGrid.Normal, live.Nav.TerrainCost(19, 21));
        Assert.Equal(NavGrid.ClassSlope, live.Nav.ClassAt(20, 21));
        live.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(live, 30);
        Assert.False(Site(live).UnderConstruction);
        // The rectangle is level at 233 now: the cell inside it is flat, the one beside it on the west spans 0 to 233.
        Assert.Equal(NavGrid.Normal, live.Nav.TerrainCost(20, 21));
        Assert.Equal(TerrainHeights.SteepCost, live.Nav.TerrainCost(19, 21));
        Assert.Equal(NavGrid.ClassSoil, live.Nav.ClassAt(20, 21));
        Assert.Equal(NavGrid.ClassSlope, live.Nav.ClassAt(19, 21));

        var snapshot = live.CaptureSnapshot();
        Assert.Contains(snapshot.GroundCosts, e => e is [var cell, var cost, var cls] && cell == 21 * 48 + 20 && cost == NavGrid.Normal && cls == NavGrid.ClassSoil);
        Assert.Contains(snapshot.GroundCosts, e => e is [var cell, var cost, var cls] && cell == 21 * 48 + 19 && cost == TerrainHeights.SteepCost && cls == NavGrid.ClassSlope);
        var restored = World(Terrace);
        restored.ApplySnapshot(ReadSnapshot(JsonSerializer.Serialize(snapshot)));
        for (var y = 19; y <= 22; y++)
        {
            for (var x = 19; x <= 22; x++)
            {
                Assert.Equal(live.Nav.TerrainCost(x, y), restored.Nav.TerrainCost(x, y));
                Assert.Equal(live.Nav.ClassAt(x, y), restored.Nav.ClassAt(x, y));
            }
        }
    }

    [Theory]
    [InlineData(0, 20, 20, 23, 22)] // facing east, the pad east of the anchor: one more column
    [InlineData(16384, 19, 20, 21, 23)] // facing south, the pad south of it: one more row (the footprint turns to columns 19 and 20)
    [InlineData(32768, 18, 19, 21, 21)] // facing west, the pad west of it: one more column on the left (the footprint is columns 19 and 20, rows 19 and 20)
    [InlineData(49152, 20, 18, 22, 21)] // facing north, the pad north of it: one more row on top (the footprint is columns 20 and 21, rows 19 and 20)
    public void A_landing_zones_written_rectangle_reaches_one_row_further_towards_its_pad(int heading, int x0, int y0, int x1, int y1)
    {
        var world = World((x, y) => 10 * x + 10 * y);
        var zone = world.SpawnStructure("ZONE", 1, (20, 20), heading, PadZone, SimWorld.FootprintOf(PadZone, (20, 20), heading));
        Assert.Equal((x0, y0, x1, y1), world.LevelBuildingGround(zone));
        Assert.All(Rect(world, x0, y0, x1, y1), h => Assert.Equal(zone.GroundLevel, h));
        // The vertices past the written rectangle keep the ground's own height.
        var heights = world.Heights ?? throw new InvalidOperationException("The test factory always gives a world heights.");
        Assert.Equal(10 * (x1 + 1) + 10 * y0, heights[x1 + 1, y0]);
        Assert.Equal(10 * x0 + 10 * (y1 + 1), heights[x0, y1 + 1]);
        Assert.Equal(10 * (x0 - 1) + 10 * y0, heights[x0 - 1, y0]);
        Assert.Equal(10 * x0 + 10 * (y0 - 1), heights[x0, y0 - 1]);
    }

    [Theory]
    [InlineData(300, 210)] // the anchor vertex 90 above the foundation: kept
    [InlineData(600, 254)] // 390 above: the level is taken again from the ground (the mean over the rectangle, the anchor vertex now 600)
    public void An_lc_building_touching_down_keeps_a_foundation_within_256_of_its_anchor_vertex_and_takes_the_level_again_beyond(int anchorHeight, int expected)
    {
        var live = World((x, _) => 10 * x);
        live.Issue(new BuildCommand(1, [], "LCHALL", 20, 20, 0));
        Run(live, 5);
        var snapshot = live.CaptureSnapshot();
        snapshot.Heights.Add([20 * 49 + 20, anchorHeight]); // the ground changed under the hanging hull
        var world = World((x, _) => 10 * x);
        world.ApplySnapshot(snapshot);
        var building = world.Units.Single(u => u.TypeId == "LCHALL");
        Assert.Equal(210, building.GroundLevel);
        for (var i = 0; i < 2000 && building.InDelivery; i++)
            world.Step();
        Assert.False(building.InDelivery);
        Assert.Equal(expected, building.GroundLevel);
        Assert.All(Rect(world, 20, 20, 22, 22), h => Assert.Equal(expected, h));
    }

    [Fact]
    public void A_building_with_a_cell_off_the_map_is_refused_and_levels_nothing()
    {
        var world = World((x, _) => 10 * x);
        var footprints = new List<(int X, int Y)>[]
        {
            [(int.MaxValue, 20)], [(-5, 20), (20, 20)], [(48, 20)], [(20, int.MaxValue - 1), (21, int.MaxValue)], [(int.MinValue, int.MinValue)],
        };
        foreach (var cells in footprints)
        {
            Assert.Equal("site blocked", world.GroundProblem(Hall, cells, 0, (20, 20)));
            var building = world.SpawnStructure("HALL", 1, (20, 20), 0, Hall, cells);
            Assert.Null(world.LevelBuildingGround(building));
            Assert.Equal(SimWorld.NoGroundLevel, building.GroundLevel);
        }

        Assert.Null(world.SiteGroundLevel(Hall, [], (20, 20), 0));

        Assert.Empty(HeightsOf(world).Changes);
    }

    [Fact]
    public void A_snapshot_with_a_step_but_no_level_or_a_level_out_of_range_does_no_harm()
    {
        var live = World((x, _) => 10 * x);
        live.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(live, 5);
        foreach (var (level, step) in new (int?, int)[] { (null, 1), (int.MaxValue, 5), (int.MinValue + 1, -3), (int.MinValue, 2), (-1, 1) })
        {
            var snapshot = live.CaptureSnapshot();
            var entity = snapshot.Entities.Single(e => e.Type == "HALL");
            entity.GroundLevel = level;
            entity.LevelStep = step;
            var restored = World((x, _) => 10 * x);
            restored.ApplySnapshot(snapshot);
            var site = Site(restored);
            var before = Rect(restored, 20, 20, 22, 22).ToList();
            if (level == null)
                Assert.Equal(SimWorld.NoGroundLevel, site.GroundLevel);
            else
                Assert.InRange(site.GroundLevel, 0, 0xFFFF);
            Run(restored, 40);
            Assert.False(site.UnderConstruction);
            Assert.All(Rect(restored, 20, 20, 22, 22), h => Assert.InRange(h, 0, 0xFFFF));
            if (level == null)
                Assert.Equal(before, Rect(restored, 20, 20, 22, 22).ToList()); // no level: nothing is moved
        }
    }

    [Fact]
    public void A_snapshot_with_heights_out_of_range_skips_them()
    {
        var live = World((x, _) => 10 * x);
        live.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(live, 5);
        var snapshot = live.CaptureSnapshot();
        var vertex = 21 * 49 + 20;
        var kept = HeightsOf(live)[20, 21];
        foreach (var bad in new[] { int.MinValue + 100, int.MinValue, int.MaxValue, -1, 0x10000 })
            snapshot.Heights.Add([vertex, bad]);
        var restored = World((x, _) => 10 * x);
        restored.ApplySnapshot(snapshot);
        Assert.Equal(kept, HeightsOf(restored)[20, 21]); // the bad entries after the captured one changed nothing
        Run(restored, 40);
        Assert.False(Site(restored).UnderConstruction);
        Assert.All(Rect(restored, 20, 20, 22, 22), h => Assert.InRange(h, 0, 0xFFFF));
    }

    [Fact]
    public void A_snapshot_mid_levelling_next_to_a_finished_site_restores_the_classes_the_live_world_has()
    {
        // Site A (20, 20) finishes at the level 233 (the terrace); the cells east of it (column 22) span 233 to 333 and become slope.
        // Site B (23, 20) levels vertices 23 to 25 (mean 211) and has moved the shared column 23 down by the time of the snapshot,
        // under the slope limit now; the live cells keep the class from A, which only a site or terraform order derives again.
        int Height(int x, int y) => x <= 19 ? 0 : x == 20 ? 100 : x <= 22 ? 300 : x == 23 ? 333 : x == 24 ? 200 : 100;
        var live = World(Height);
        live.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(live, 30);
        live.Issue(new BuildCommand(1, [], "HALL", 23, 20, 0));
        Run(live, 5);
        Assert.Equal(2, live.Units.Count(u => u.IsStructure));
        Assert.Contains(live.Units, u => u.IsStructure && u.UnderConstruction);
        Assert.Equal(NavGrid.ClassSlope, live.Nav.ClassAt(22, 21));
        Assert.True(HeightsOf(live).Slope(22, 21) < TerrainHeights.SlopeClassLimit); // the heights alone would say soil

        var restored = World(Height);
        restored.ApplySnapshot(ReadSnapshot(JsonSerializer.Serialize(live.CaptureSnapshot())));
        for (var y = 19; y <= 22; y++)
        {
            for (var x = 19; x <= 25; x++)
                Assert.Equal(live.Nav.ClassAt(x, y), restored.Nav.ClassAt(x, y));
        }

        Assert.Equal(live.StateHash(), restored.StateHash());
        for (var i = 0; i < 40; i++)
        {
            live.Step();
            restored.Step();
            Assert.Equal(live.StateHash(), restored.StateHash());
        }

        for (var y = 19; y <= 22; y++)
        {
            for (var x = 19; x <= 25; x++)
                Assert.Equal(live.Nav.ClassAt(x, y), restored.Nav.ClassAt(x, y));
        }
    }

    [Fact]
    public void A_snapshot_ground_entry_without_a_class_or_with_an_unknown_one_keeps_the_class_of_the_loaded_level()
    {
        var live = World(Terrace);
        live.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(live, 30);
        var snapshot = live.CaptureSnapshot();
        var cell = 21 * 48 + 20;
        Assert.Contains(snapshot.GroundCosts, e => e is [var c, _, var cls] && c == cell && cls == NavGrid.ClassSoil);
        foreach (var entry in new[] { new[] { cell, NavGrid.Normal }, [cell, NavGrid.Normal, 77], [cell, NavGrid.Normal, NavGrid.ClassBridge] })
        {
            var older = live.CaptureSnapshot();
            older.GroundCosts.Clear();
            older.GroundCosts.Add(entry);
            var restored = World(Terrace);
            restored.ApplySnapshot(older);
            Assert.Equal(NavGrid.ClassSlope, restored.Nav.ClassAt(20, 21)); // the loaded level's class
        }
    }

    [Fact]
    public void A_snapshot_with_null_ground_or_height_entries_skips_them()
    {
        var live = World(Terrace);
        live.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(live, 30);
        var snapshot = live.CaptureSnapshot();
        snapshot.GroundCosts.Insert(0, null!); // a corrupted save (JSON null in the list)
        snapshot.Heights.Insert(0, null!);
        var restored = World(Terrace);
        restored.ApplySnapshot(ReadSnapshot(JsonSerializer.Serialize(snapshot)));
        Assert.Equal(live.Nav.TerrainCost(19, 21), restored.Nav.TerrainCost(19, 21));
        Assert.Equal(HeightsOf(live)[20, 21], HeightsOf(restored)[20, 21]);
        Assert.Equal(live.StateHash(), restored.StateHash());
    }

    [Fact]
    public void A_snapshot_with_a_null_footprint_list_or_a_null_or_short_entry_skips_them_and_keeps_cells_a_little_off_the_grid()
    {
        var live = World((x, _) => 10 * x);
        live.Issue(new BuildCommand(1, [], "HALL", 2, 20, 0)); // at the map's west edge
        Run(live, 5);
        // `null!`: a corrupted save's null entry, put in on purpose. A live building keeps cells a few past the map's edge (a level's
        // building at the edge is not clipped). A cell is kept within FootprintReach (16) of the anchor (2, 20) and of the 48 × 48
        // grid, once: farther ones no live building holds (a builder's search box spans the footprint, so cells spread over the
        // map, or one at a billion, would make it walk that far).
        int[][] far = [[999, 999], [1_000_000_000, 20], [2, -1_000_000_000], [int.MinValue, int.MaxValue], [19, 20], [-15, 20], [2, 37], [30, 30]];
        foreach (var footprint in new List<int[]>?[]
                 {
                     null,
                     [null!, [2], [2, 20], [-1, 20], [3, 20, 7], [2, 20], [18, 20], [-14, 4], .. far],
                 })
        {
            var snapshot = live.CaptureSnapshot();
            snapshot.Entities.Single(e => e.Type == "HALL").Footprint = footprint!;
            var restored = World((x, _) => 10 * x);
            restored.ApplySnapshot(snapshot);
            var site = Site(restored);
            if (footprint == null)
                Assert.Empty(site.Footprint);
            else
                Assert.Equal(new[] { (2, 20), (-1, 20), (3, 20), (18, 20), (-14, 4) }, site.Footprint); // as a live building keeps them
            Run(restored, 40); // does no harm: off-grid cells are neither occupied nor levelled
        }
    }

    [Fact]
    public void A_snapshot_keeps_at_most_1024_distinct_footprint_cells_and_a_level_only_for_a_structure()
    {
        var live = World((x, _) => 10 * x);
        live.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        live.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank);
        Run(live, 5);
        var snapshot = live.CaptureSnapshot();
        // A crafted save: 5,000 repeats of one cell, then every cell of the 33 × 33 box around the anchor (1,089 of them).
        var box = Enumerable.Range(0, 33 * 33).Select(i => new[] { 4 + i % 33, 4 + i / 33 });
        snapshot.Entities.Single(e => e.Type == "HALL").Footprint = Enumerable.Repeat(new[] { 20, 20 }, 5000).Concat(box).ToList();
        snapshot.Entities.Single(e => e.Type == "TANK").GroundLevel = 300; // a crafted save: a unit holds no level
        var restored = World((x, _) => 10 * x);
        restored.ApplySnapshot(snapshot);
        var footprint = Site(restored).Footprint;
        Assert.Equal(1024, footprint.Count);
        Assert.Equal(1024, footprint.Distinct().Count());
        Assert.All(footprint, c => Assert.True(System.Math.Abs(c.X - 20) <= 16 && System.Math.Abs(c.Y - 20) <= 16));
        Assert.Equal(SimWorld.NoGroundLevel, restored.Units.Single(u => u.TypeId == "TANK").GroundLevel);
        Run(restored, 40);
    }

    [Fact]
    public void A_snapshot_with_null_ground_lists_restores_and_an_entry_with_a_cost_the_rules_never_give_is_skipped()
    {
        var live = World(Terrace);
        live.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(live, 30);
        // `null!`: a corrupted save's JSON null for a list, put in on purpose.
        var snapshot = live.CaptureSnapshot();
        snapshot.Heights = null!;
        snapshot.GroundCosts = null!;
        var restored = World(Terrace);
        restored.ApplySnapshot(ReadSnapshot(JsonSerializer.Serialize(snapshot)));
        Assert.Equal(TerrainHeights.SteepCost, restored.Nav.TerrainCost(20, 21)); // the fresh level's cost

        // A cast to byte would make 256 blocked, -1 255 and 266 normal; none is a cost the rules give, so the entry (and its class) is skipped.
        var cell = 21 * 48 + 20;
        foreach (var bad in new[] { 256, -1, 266, 1, 11, 255, int.MinValue, int.MaxValue })
        {
            var corrupted = live.CaptureSnapshot();
            corrupted.GroundCosts.Clear();
            corrupted.GroundCosts.Add([cell, bad, NavGrid.ClassSoil]);
            var world = World(Terrace);
            world.ApplySnapshot(corrupted);
            Assert.Equal(TerrainHeights.SteepCost, world.Nav.TerrainCost(20, 21));
            Assert.Equal(NavGrid.ClassSlope, world.Nav.ClassAt(20, 21));
        }

        foreach (var good in new[] { NavGrid.Blocked, NavGrid.Normal, TerrainHeights.SteepCost })
        {
            var valid = live.CaptureSnapshot();
            valid.GroundCosts.Clear();
            valid.GroundCosts.Add([cell, good, NavGrid.ClassSoil]);
            var world = World(Terrace);
            world.ApplySnapshot(valid);
            Assert.Equal(good, world.Nav.TerrainCost(20, 21));
            Assert.Equal(NavGrid.ClassSoil, world.Nav.ClassAt(20, 21));
        }
    }

    [Fact]
    public void A_building_with_cells_in_opposite_corners_is_not_levelled_and_its_snapshot_keeps_the_cells_near_its_anchor()
    {
        // No level or player places such a building (a mask spans 4 cells from its anchor); a crafted one is not levelled, and a
        // snapshot of it keeps only the cells within 16 of its anchor.
        var world = World((x, _) => 10 * x);
        List<(int X, int Y)> cells = [(2, 2), (45, 45)];
        Assert.Null(world.SiteGroundLevel(Hall, cells, (2, 2), 0));
        var hall = world.SpawnStructure("HALL", 1, (2, 2), 0, Hall, cells);
        Assert.Null(world.LevelBuildingGround(hall));
        Assert.Equal(SimWorld.NoGroundLevel, hall.GroundLevel);
        var restored = World((x, _) => 10 * x);
        restored.ApplySnapshot(ReadSnapshot(JsonSerializer.Serialize(world.CaptureSnapshot())));
        Assert.Equal([(2, 2)], Site(restored).Footprint);
        Assert.Equal(SimWorld.NoGroundLevel, Site(restored).GroundLevel);
        Run(restored, 10);
        Assert.Empty(HeightsOf(restored).Changes);
    }

    [Fact]
    public void A_site_restored_into_a_world_without_heights_finishes_without_levelling()
    {
        var live = World((x, _) => 10 * x);
        live.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        Run(live, 5);
        var bare = new SimWorld(new NavGrid(48, 48), seed: 7) { StatsResolver = _ => Hall };
        bare.ApplySnapshot(live.CaptureSnapshot());
        Run(bare, 40);
        Assert.False(Site(bare).UnderConstruction);
    }

    [Fact]
    public void A_shipyard_site_levels_its_shore_vertices_down_to_the_lake_and_not_under_it_and_leaves_its_water_cells_alone()
    {
        // Land at 300 west of column 22 with the lake's level (150) on its dry vertices (docs/formats/LND.md), the sea floor at 0
        // east of it under the same level. The mean (120) lies under the lake, so the yard stands at the lake: the shore
        // vertices come down to 150 and stay dry, the cells beside them keep their ground rules rightly.
        var world = World((x, _) => x < 22 ? 300 : 0, (_, _) => 150);
        world.Issue(new BuildCommand(1, [], "YARD", 20, 20, 0));
        Run(world, 30);
        var yard = world.Units.Single(u => u.TypeId == "YARD");
        Assert.False(yard.UnderConstruction);
        Assert.Equal(150, yard.GroundLevel);
        Assert.Equal(150, HeightsOf(world)[20, 21]);
        Assert.Equal(150, HeightsOf(world)[21, 21]);
        Assert.False(HeightsOf(world).IsWet(20, 21));
        Assert.Equal(0, HeightsOf(world)[22, 21]);
        Assert.Equal(0, HeightsOf(world)[24, 21]);
    }
}
