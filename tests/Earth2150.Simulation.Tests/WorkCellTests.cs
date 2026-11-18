using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Builders work on a site only from a cell beside it along a side, never from its corners (SimWorld.WorkCells, issue #56):
/// the original's builder drives to the location its building type picks and works only once it stands on such a cell.
/// </summary>
public class WorkCellTests
{
    private static readonly UnitStats Tank = new() { MaxHp = 200, Speed = Fix.FromInt(3) };

    private static readonly UnitStats Depot = new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 40, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Rect(3, 3, 1, 1) },
    };

    private static readonly UnitStats Factory = new()
    {
        MaxHp = 2000, Cost = 100, BuildTicks = 40, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.Rect(3, 3, 1, 1) },
    };

    private static readonly UnitStats Wall = new()
    {
        MaxHp = 300, Armor = 50, Cost = 10, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.Wall,
    };

    private static readonly UnitStats Builder = new()
    {
        MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3), Builder = new BuilderStats { Wall = "WALL" },
    };

    /// <summary>Heading of a building whose door faces +Y (south).</summary>
    private const int South = 16384;

    private static SimWorld World(NavGrid? grid = null)
    {
        var world = new SimWorld(grid ?? new NavGrid(48, 48), seed: 5)
        {
            StatsResolver = blueprint => blueprint switch
            {
                "DEPOT" => Depot,
                "FACTORY" => Factory,
                "WALL" => Wall,
                "BUILDER" => Builder,
                _ => Tank,
            },
        };
        world.SetMoney(1, 100_000);
        return world;
    }

    private static void Block(NavGrid grid, params (int X, int Y)[] cells)
    {
        foreach (var (x, y) in cells)
            grid.SetTerrainCost(x, y, NavGrid.Blocked);
    }

    private static bool BesideAlongSide((int X, int Y) cell, Unit site)
    {
        var footprint = site.Footprint.Count > 0 ? site.Footprint : [site.Position.Cell];
        return !footprint.Contains(cell) && footprint.Any(c => System.Math.Abs(c.X - cell.X) + System.Math.Abs(c.Y - cell.Y) == 1);
    }

    /// <summary>
    /// Runs the world until every site is finished or the time is up; returns the cells the builders stood on whenever a
    /// site made progress, and fails if any of them was not beside that site along a side.
    /// </summary>
    private static List<(int X, int Y)> RunAndCheckWorkCells(SimWorld world, IReadOnlyList<Unit> builders, int seconds)
    {
        var worked = new List<(int X, int Y)>();
        var progress = new Dictionary<int, Fix>();
        var lastWork = builders.ToDictionary(b => b.Id, b => b.LastWorkTick);
        for (var i = 0; i < seconds * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            var advanced = new List<Unit>();
            foreach (var site in world.Units.Where(u => u.UnderConstruction || progress.ContainsKey(u.Id)).ToList())
            {
                var before = progress.GetValueOrDefault(site.Id);
                progress[site.Id] = site.BuildProgress;
                if (site.BuildProgress > before)
                    advanced.Add(site);
            }

            foreach (var builder in builders)
            {
                if (builder.LastWorkTick == lastWork[builder.Id])
                    continue;
                lastWork[builder.Id] = builder.LastWorkTick;
                Assert.True(advanced.Any(site => BesideAlongSide(builder.Position.Cell, site)),
                    $"builder {builder.Id} worked from {builder.Position.Cell}, not beside a site along a side");
                worked.Add(builder.Position.Cell);
            }

            if (!world.Units.Any(u => u.UnderConstruction))
                break;
        }

        return worked;
    }

    [Fact]
    public void A_builder_at_the_corner_of_a_site_moves_to_a_side_to_build()
    {
        var world = World();
        // Diagonally off the south-east corner of the site's cells 20..22.
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(23, 23), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        var site = world.Units.Single(u => u.Stats == Depot);
        Assert.False(site.UnderConstruction);
        Assert.NotEmpty(worked);
        Assert.DoesNotContain((23, 23), worked);
    }

    [Fact]
    public void A_site_open_only_at_its_corners_is_not_built()
    {
        var grid = new NavGrid(48, 48);
        // Every cell beside the sides of the site's cells 20..22 is a cliff; the corners stay open.
        for (var i = 20; i <= 22; i++)
            Block(grid, (19, i), (23, i), (i, 19), (i, 23));
        var world = World(grid);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(25, 25), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond; i++)
            world.Step();
        var site = world.Units.Single(u => u.Stats == Depot);
        Assert.True(site.UnderConstruction);
        Assert.Equal(Fix.Zero, site.BuildProgress);
    }

    [Fact]
    public void A_free_cell_beside_the_site_comes_before_one_a_unit_stands_on()
    {
        var world = World();
        // East of the site: (23, 21) is the nearest side cell to the builder, but a tank stands on it.
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(23, 21), stats: Tank);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(27, 21), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.False(world.Units.Single(u => u.Stats == Depot).UnderConstruction);
        Assert.Equal((23, 21), tank.Position.Cell);
        Assert.DoesNotContain((23, 21), worked);
    }

    [Fact]
    public void A_builder_does_not_build_from_the_exit_of_the_factory_it_puts_up()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(21, 28), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "FACTORY", 21, 21, South));
        world.Step();
        var site = world.Units.Single(u => u.Stats == Factory);
        var exit = world.ExitCell(site);
        Assert.Equal((21, 23), exit); // the side cell straight ahead of the builder
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.False(site.UnderConstruction);
        Assert.DoesNotContain(exit, worked);
    }

    [Fact]
    public void Two_builders_take_different_cells()
    {
        var world = World();
        var a = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(26, 20), stats: Builder);
        var b = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(26, 22), stats: Builder);
        world.Issue(new BuildCommand(1, [a.Id, b.Id], "DEPOT", 21, 21, 0));
        var worked = RunAndCheckWorkCells(world, [a, b], 30);
        Assert.False(world.Units.Single(u => u.Stats == Depot).UnderConstruction);
        Assert.NotEqual(a.Position.Cell, b.Position.Cell);
        Assert.True(worked.Distinct().Count() >= 2);
    }

    [Fact]
    public void Wall_segments_are_built_from_a_cell_beside_them_along_a_side()
    {
        var world = World();
        // A diagonal wall: every segment has diagonal neighbours on the line, none of them counts.
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(16, 10), stats: Builder);
        world.Issue(new BuildWallCommand(1, [builder.Id], (10, 10), (14, 14)));
        var worked = RunAndCheckWorkCells(world, [builder], 60);
        Assert.DoesNotContain(world.Units, u => u.Stats == Wall && u.UnderConstruction);
        Assert.Equal(5, world.Units.Count(u => u.Stats == Wall));
        Assert.NotEmpty(worked);
    }

    [Theory]
    [InlineData(17, 21, 0, 0)]                // west of the site: faces east, straight at the cell beside it
    [InlineData(21, 25, 0, 49152)]            // south: faces north
    [InlineData(25, 20, 0, 32768)]            // east, off the centre row: faces west, not at the centre
    [InlineData(20, 17, 128 * 256, 49152)]    // north, the crane at the back (half a turn): faces north, away from the site
    public void A_builder_works_facing_straight_along_an_axis(int x, int y, int buildFacing, int heading)
    {
        var builderStats = new UnitStats
        {
            MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3), Builder = new BuilderStats { Wall = "WALL" }, BuildFacing = buildFacing,
        };
        var world = new SimWorld(new NavGrid(48, 48), seed: 5)
        {
            StatsResolver = blueprint => blueprint == "DEPOT" ? Depot : builderStats,
        };
        world.SetMoney(1, 100_000);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(x, y), stats: builderStats);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.NotEmpty(worked);
        Assert.Equal(heading, builder.Heading);
        Assert.Single(worked.Distinct());
    }

    [Fact]
    public void A_builder_starts_work_only_once_it_has_turned()
    {
        var world = World();
        // Facing east, it arrives on the cell north of the site and must turn to face south first.
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(21, 19), heading: 0, stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        world.Step();
        var site = world.Units.Single(u => u.Stats == Depot);
        var turning = 0;
        for (var i = 0; i < 4 * SimWorld.TicksPerSecond && site.BuildProgress == Fix.Zero; i++)
        {
            world.Step();
            if (site.BuildProgress == Fix.Zero)
                turning++;
        }

        Assert.True(site.BuildProgress > Fix.Zero);
        Assert.Equal(16384, builder.Heading);
        Assert.True(turning > 0, "worked before turning");
    }

    [Fact]
    public void Choosing_work_cells_is_deterministic()
    {
        ulong Play()
        {
            var world = World();
            var a = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(26, 20), stats: Builder);
            var b = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(16, 24), stats: Builder);
            world.SpawnUnit("TANK", 1, FixVec2.CellCenter(23, 21), stats: Tank);
            world.Issue(new BuildCommand(1, [a.Id, b.Id], "DEPOT", 21, 21, 0));
            for (var i = 0; i < 400; i++)
                world.Step();
            return world.StateHash();
        }

        Assert.Equal(Play(), Play());
    }
}
