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

    /// <summary>A factory that assembles itself slowly, so a builder sent to it from afar still has work left (<see cref="PutUpSite"/>).</summary>
    private static readonly UnitStats SlowFactory = new()
    {
        MaxHp = 2000, Cost = 100, BuildTicks = 400, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.Rect(3, 3, 1, 1) },
    };

    /// <summary>Three cells of a 2×2 block, the south-east one missing: (0, 0), (1, 0), (0, 1).</summary>
    private static readonly UnitStats Notched = new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 40, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.FromNative([(0, 0), (1, 0), (0, 1)]) },
    };

    /// <summary>A depot with a loading point beside its east side (straight ahead at heading 0).</summary>
    private static readonly UnitStats LoadingDepot = new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 40, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Rect(3, 3, 1, 1), Loading1 = (2, 0) },
    };

    /// <summary>A landing zone whose pad lies beside its east side (straight ahead at heading 0).</summary>
    private static readonly UnitStats LandingZone = new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 40, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.LandingZone, Footprint = FootprintShape.Rect(3, 3, 1, 1), Landing = (2, 0) },
    };

    private static readonly UnitStats Wall = new()
    {
        MaxHp = 300, Armor = 50, Cost = 10, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.Wall,
    };

    private static readonly UnitStats Builder = new()
    {
        MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3), Builder = new BuilderStats { Wall = "WALL" },
    };

    private static readonly BridgePieces Pieces = new("BR1", "BR2", "BR4", "BR6", "BR7");

    private static readonly UnitStats BridgeBuilder = new()
    {
        MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(4), Builder = new BuilderStats { Wall = "WALL", Bridge = Pieces },
    };

    private static readonly UnitStats BridgePiece = new()
    {
        MaxHp = 100, Cost = 50, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.Bridge,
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
                "NOTCHED" => Notched,
                "LOADING" => LoadingDepot,
                "LANDING" => LandingZone,
                "WALL" => Wall,
                "BUILDER" => Builder,
                _ => Tank,
            },
        };
        world.SetMoney(1, 100_000);
        return world;
    }

    /// <summary>A world whose nav grid follows <paramref name="height"/> (raw 8.8 units per vertex) like a loaded level.</summary>
    private static SimWorld TerrainWorld(Func<int, int, int> height)
    {
        var world = World();
        const int vertices = 49;
        var heights = new int[vertices * vertices];
        for (var y = 0; y < vertices; y++)
        {
            for (var x = 0; x < vertices; x++)
                heights[y * vertices + x] = height(x, y);
        }

        world.Heights = new TerrainHeights(vertices, vertices, heights);
        for (var y = 0; y < 48; y++)
        {
            for (var x = 0; x < 48; x++)
                world.Nav.SetTerrainCost(x, y, world.Heights.CellRule(x, y).Cost);
        }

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

    /// <summary>Steps until a unit that matches is on the map (a builder puts its site up when it gets there); fails if it takes too long.</summary>
    private static Unit RunUntilSite(SimWorld world, Func<Unit, bool> match, int seconds = 30)
    {
        for (var i = 0; i < seconds * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            var site = world.Units.FirstOrDefault(match);
            if (site != null)
                return site;
        }

        throw new Xunit.Sdk.XunitException($"No site went up in {seconds} s.");
    }

    /// <summary>
    /// An unfinished site that is up already, for builders sent to assist it. A builder ordered to put up a building drives
    /// over the cells it will take (they are open until the site stands), so a pocket whose only way in is through them counts as
    /// reachable for it; a builder sent to a site that is up does not reach it. With a <paramref name="decoyCell"/> (beside the
    /// site) a decoy builder puts the site up and is sent off before it works; without, the site is ordered without builders and
    /// assembles itself (slowly, <see cref="SlowFactory"/>).
    /// </summary>
    private static Unit PutUpSite(SimWorld world, string blueprint, int x, int y, int heading, (int X, int Y)? decoyCell = null)
    {
        if (decoyCell is not { } cell)
        {
            world.Issue(new BuildCommand(1, [], blueprint, x, y, heading));
            world.Step();
            return world.Units.Single(u => u.UnderConstruction);
        }

        var decoy = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(cell.X, cell.Y), stats: Builder);
        world.Issue(new BuildCommand(1, [decoy.Id], blueprint, x, y, heading));
        var site = RunUntilSite(world, u => u.UnderConstruction);
        world.Issue(new MoveCommand(1, [decoy.Id], 45, 45));
        return site;
    }

    /// <summary>
    /// Runs the world until every site is finished (and no builder still heads for one that is not up) or the time is up;
    /// returns the cells the builders stood on whenever a site made progress, and fails if any of them was not beside that
    /// site along a side.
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

            if (!world.Units.Any(u => u.UnderConstruction || u.PlannedBuild != null))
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
        // The builder never gets to a cell beside a side, so the site is never put up (and never paid): it keeps the plan.
        Assert.DoesNotContain(world.Units, u => u.Stats == Depot);
        Assert.NotNull(builder.PlannedBuild);
        Assert.Equal(100_000, world.Player(1).Money);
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
        var site = RunUntilSite(world, u => u.Stats == Factory);
        var exit = world.ExitCell(site);
        Assert.Equal((21, 23), exit); // the side cell straight ahead of the builder
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.False(site.UnderConstruction);
        Assert.DoesNotContain(exit, worked);
    }

    [Theory]
    [InlineData("LOADING")]   // a loading point
    [InlineData("LANDING")]   // a landing zone's pad
    public void A_builder_does_not_build_from_a_service_cell_of_the_site(string blueprint)
    {
        var world = World();
        // The service cell (23, 21) beside the east side is the side cell nearest to the builder.
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(27, 21), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], blueprint, 21, 21, 0));
        var site = RunUntilSite(world, u => u.UnderConstruction);
        Span<ServiceCell> cells = stackalloc ServiceCell[SimWorld.MaxServiceCells];
        var count = SimWorld.ServiceCells(site.Stats, site.Position.Cell, site.Heading, site.Footprint, cells);
        Assert.Equal(1, count);
        Assert.Equal((23, 21), (cells[0].X, cells[0].Y));
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.False(site.UnderConstruction);
        Assert.NotEmpty(worked);
        Assert.DoesNotContain((23, 21), worked);
    }

    [Fact]
    public void A_builder_standing_on_the_exit_when_ordered_drives_to_its_cell_before_it_works()
    {
        var world = World();
        // Facing east on the exit of the site it is ordered to put up: the first step to the chosen cell needs a turn.
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(21, 23), heading: 0, stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "FACTORY", 21, 21, South));
        var site = RunUntilSite(world, u => u.Stats == Factory);
        var exit = world.ExitCell(site);
        Assert.Equal((21, 23), exit);
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.False(site.UnderConstruction);
        Assert.NotEmpty(worked);
        Assert.DoesNotContain(exit, worked);
    }

    [Fact]
    public void A_builder_underground_goes_up_the_lift_and_builds_on_the_surface()
    {
        // Open ground down there too, so a path planned on the wrong layer would end under the site, never on the surface.
        var underground = new NavGrid(48, 48);
        var world = new SimWorld(new NavGrid(48, 48), seed: 5)
        {
            StatsResolver = blueprint => blueprint == "DEPOT" ? Depot : Builder,
        };
        world.SetUnderground(underground);
        world.SetMoney(1, 100_000);
        var entrance = new UnitStats { MaxHp = 750, Structure = new StructureStats { Role = StructureRole.TunnelEntrance } };
        world.SpawnStructure("EDBEN1", 1, (6, 20), 0, entrance, []);
        world.SpawnStructure("EDBEN2", 1, (6, 20), 0, entrance, [], SimWorld.UndergroundLayer);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(12, 20), stats: Builder, layer: SimWorld.UndergroundLayer);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 10, 30, 0));
        var worked = RunAndCheckWorkCells(world, [builder], 60);
        Assert.False(world.Units.Single(u => u.Stats == Depot).UnderConstruction);
        Assert.Equal(SimWorld.SurfaceLayer, builder.Layer);
        Assert.NotEmpty(worked);
    }

    [Fact]
    public void A_builder_underground_does_not_choose_a_surface_pocket_it_cannot_get_to()
    {
        var surface = new NavGrid(48, 48);
        // The side cell (12, 30) east of the depot's cells 9..11 x 29..31 is a pocket: the cells round it are cliffs.
        Block(surface, (12, 29), (12, 31), (13, 29), (13, 30), (13, 31));
        var underground = new NavGrid(48, 48);
        var world = new SimWorld(surface, seed: 5)
        {
            StatsResolver = blueprint => blueprint == "DEPOT" ? Depot : Builder,
        };
        world.SetUnderground(underground);
        world.SetMoney(1, 100_000);
        var entrance = new UnitStats { MaxHp = 750, Structure = new StructureStats { Role = StructureRole.TunnelEntrance } };
        world.SpawnStructure("EDBEN1", 1, (6, 30), 0, entrance, []);
        world.SpawnStructure("EDBEN2", 1, (6, 30), 0, entrance, [], SimWorld.UndergroundLayer);
        // Right under the pocket: the nearest side cell, but the lift leads to the open surface only.
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(12, 30), stats: Builder, layer: SimWorld.UndergroundLayer);
        var site = PutUpSite(world, "DEPOT", 10, 30, 0, (10, 32));
        world.Issue(new AssistBuildCommand(1, [builder.Id], site.Id));
        var worked = RunAndCheckWorkCells(world, [builder], 60);
        Assert.False(world.Units.Single(u => u.Stats == Depot).UnderConstruction);
        Assert.Equal(SimWorld.SurfaceLayer, builder.Layer);
        Assert.NotEmpty(worked);
        Assert.DoesNotContain((12, 30), worked);
    }

    [Fact]
    public void A_builder_works_from_the_exit_when_the_only_other_side_cell_is_a_pocket_it_cannot_get_to()
    {
        var world = World();
        // The factory's cells are 20..22 x 20..22, heading south: the exit is (21, 23). Every other cell beside its sides is a
        // cliff but (21, 19), a pocket closed off by cliffs (and by the site itself) from the rest of the map.
        for (var i = 20; i <= 22; i++)
            Block(world.Nav, (19, i), (23, i), (i, 19), (i, 23));
        Block(world.Nav, (20, 18), (21, 18), (22, 18));
        world.Nav.SetTerrainCost(21, 19, NavGrid.Normal);
        world.Nav.SetTerrainCost(21, 23, NavGrid.Normal);
        world.StatsResolver = blueprint => blueprint == "FACTORY" ? SlowFactory : Builder;
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(21, 28), stats: Builder);
        var site = PutUpSite(world, "FACTORY", 21, 21, South);
        world.Issue(new AssistBuildCommand(1, [builder.Id], site.Id));
        Assert.Equal((21, 23), world.ExitCell(site));
        // The pocket cannot be reached, so WorkCell falls back to the site's own service cell it can reach, the exit, and the
        // check accepts it as a cell beside the site.
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.False(site.UnderConstruction);
        Assert.Equal([(21, 23)], worked.Distinct());
    }

    [Fact]
    public void A_builder_ordered_beside_a_pocket_its_site_will_close_puts_it_up_from_the_exit()
    {
        var world = World();
        // As above, but the builder is given the order: before the site is up the pocket (21, 19) can be reached over the
        // site's cells. It is out of reach all the same (the site will close it, and a builder there would keep it off).
        for (var i = 20; i <= 22; i++)
            Block(world.Nav, (19, i), (23, i), (i, 19), (i, 23));
        Block(world.Nav, (20, 18), (21, 18), (22, 18));
        world.Nav.SetTerrainCost(21, 19, NavGrid.Normal);
        world.Nav.SetTerrainCost(21, 23, NavGrid.Normal);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(21, 28), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "FACTORY", 21, 21, South));
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        var site = world.Units.Single(u => u.Stats == Factory);
        Assert.False(site.UnderConstruction);
        Assert.Equal([(21, 23)], worked.Distinct());
    }

    [Fact]
    public void A_builder_underground_right_below_the_site_goes_up_to_the_exit_when_the_only_other_side_cell_is_a_pocket()
    {
        // The factory's cells are 20..22 x 20..22, heading south: the exit is (21, 23). Every other cell beside its sides is a
        // cliff but (21, 19), a pocket closed off from the rest of the surface.
        var surface = new NavGrid(48, 48);
        for (var i = 20; i <= 22; i++)
            Block(surface, (19, i), (23, i), (i, 19), (i, 23));
        Block(surface, (20, 18), (21, 18), (22, 18));
        surface.SetTerrainCost(21, 19, NavGrid.Normal);
        surface.SetTerrainCost(21, 23, NavGrid.Normal);
        var world = new SimWorld(surface, seed: 5)
        {
            StatsResolver = blueprint => blueprint == "FACTORY" ? SlowFactory : Builder,
        };
        world.SetUnderground(new NavGrid(48, 48));
        world.SetMoney(1, 100_000);
        // The lift leads to the open surface round the exit.
        var entrance = new UnitStats { MaxHp = 750, Structure = new StructureStats { Role = StructureRole.TunnelEntrance } };
        world.SpawnStructure("EDBEN1", 1, (21, 27), 0, entrance, []);
        world.SpawnStructure("EDBEN2", 1, (21, 27), 0, entrance, [], SimWorld.UndergroundLayer);
        // Right under the factory's anchor: the nearest cell to the site it can get to underground is the one it stands on.
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(21, 21), stats: Builder, layer: SimWorld.UndergroundLayer);
        var site = PutUpSite(world, "FACTORY", 21, 21, South);
        world.Issue(new AssistBuildCommand(1, [builder.Id], site.Id));
        Assert.Equal((21, 23), world.ExitCell(site));
        var worked = RunAndCheckWorkCells(world, [builder], 60);
        Assert.False(site.UnderConstruction);
        Assert.Equal(SimWorld.SurfaceLayer, builder.Layer);
        Assert.Equal([(21, 23)], worked.Distinct());
    }

    [Fact]
    public void A_builder_underground_chooses_a_surface_cell_a_chain_of_lifts_leads_to_over_a_nearer_pocket()
    {
        // The depot's cells are 9..11 x 29..31. Its only open side cells: (12, 30), a pocket nearer to the builder, and
        // (10, 32), in the open part of the surface. The builder gets to the open surface only through three lifts: up at
        // (6, 20) into a fenced yard of the surface, down at (8, 20) into a corridor underground, along it and up at (20, 20).
        // The reachability follows any number of lifts, so the cell at the end of the chain is chosen, not the pocket.
        var surface = new NavGrid(48, 48);
        for (var i = 9; i <= 11; i++)
            Block(surface, (i, 28), (i, 32));
        Block(surface, (8, 29), (8, 30), (8, 31), (12, 29), (12, 31), (13, 29), (13, 30), (13, 31));
        surface.SetTerrainCost(10, 32, NavGrid.Normal);
        // The yard on the surface, (5..9, 19..21), closed by cliffs round it.
        for (var x = 4; x <= 10; x++)
            Block(surface, (x, 18), (x, 22));
        for (var y = 19; y <= 21; y++)
            Block(surface, (4, y), (10, y));
        // The corridor underground, (8..20, 20), walled in. Under the depot is solid rock, so that the nearest cell to the site
        // the builder can get to underground is farther from it than the open side cell on the surface.
        var underground = new NavGrid(48, 48);
        for (var x = 7; x <= 21; x++)
            Block(underground, (x, 19), (x, 21));
        Block(underground, (7, 20), (21, 20));
        for (var y = 28; y <= 32; y++)
        {
            for (var x = 8; x <= 12; x++)
                Block(underground, (x, y));
        }
        var world = new SimWorld(surface, seed: 5)
        {
            StatsResolver = blueprint => blueprint == "DEPOT" ? Depot : Builder,
        };
        world.SetUnderground(underground);
        world.SetMoney(1, 100_000);
        var entrance = new UnitStats { MaxHp = 750, Structure = new StructureStats { Role = StructureRole.TunnelEntrance } };
        foreach (var cell in new[] { (6, 20), (8, 20), (20, 20) })
        {
            world.SpawnStructure("EDBEN1", 1, cell, 0, entrance, []);
            world.SpawnStructure("EDBEN2", 1, cell, 0, entrance, [], SimWorld.UndergroundLayer);
        }

        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(14, 30), stats: Builder, layer: SimWorld.UndergroundLayer);
        var site = PutUpSite(world, "DEPOT", 10, 30, 0, (10, 32));
        world.Issue(new AssistBuildCommand(1, [builder.Id], site.Id));
        var worked = RunAndCheckWorkCells(world, [builder], 120);
        Assert.False(world.Units.Single(u => u.Stats == Depot).UnderConstruction);
        Assert.Equal([(10, 32)], worked.Distinct());
    }

    [Fact]
    public void A_surface_builder_works_on_a_plateau_it_reaches_down_one_lift_and_up_another()
    {
        // A fenced yard on the surface, (6..14, 26..34) inside cliffs, holds the depot's cells 9..11 x 29..31. Its only way in
        // is the lift at (7, 27); the builder stands outside and gets to the lift at (7, 10) in the open. Underground all is
        // open, so the cells under the site are open too: a way that ends as near to the site as it can would end there.
        var surface = new NavGrid(48, 48);
        for (var i = 5; i <= 15; i++)
            Block(surface, (i, 25), (i, 35), (5, i + 20), (15, i + 20));
        var world = new SimWorld(surface, seed: 5)
        {
            StatsResolver = blueprint => blueprint == "DEPOT" ? Depot : Builder,
        };
        world.SetUnderground(new NavGrid(48, 48));
        world.SetMoney(1, 100_000);
        var entrance = new UnitStats { MaxHp = 750, Structure = new StructureStats { Role = StructureRole.TunnelEntrance } };
        foreach (var cell in new[] { (7, 10), (7, 27) })
        {
            world.SpawnStructure("EDBEN1", 1, cell, 0, entrance, []);
            world.SpawnStructure("EDBEN2", 1, cell, 0, entrance, [], SimWorld.UndergroundLayer);
        }

        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(12, 10), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 10, 30, 0));
        var worked = RunAndCheckWorkCells(world, [builder], 120);
        Assert.False(world.Units.Single(u => u.Stats == Depot).UnderConstruction);
        Assert.Equal(SimWorld.SurfaceLayer, builder.Layer);
        Assert.NotEmpty(worked);
    }

    [Fact]
    public void A_surface_builder_works_on_a_plateau_only_a_chain_of_lifts_leads_to()
    {
        // Two fenced yards on the surface: the plateau (6..14, 26..34) with the depot's cells 9..11 x 29..31, and a yard
        // (1..3, 26..34) west of it. The builder stands in the open east. Its way: down at (20, 30) into the corridor along
        // y = 30, which runs right under the site and ends at (2, 30); up at (2, 27) into the yard; down at (2, 33) into
        // the corridor along y = 33; up at (7, 33) onto the plateau. All the rest underground is rock. The cell nearest to
        // the site the builder can get to is the corridor cell under it, on the first corridor, whose one lift leads to the
        // yard only: a builder that ends there sends itself there again and waits for ever.
        var surface = new NavGrid(48, 48);
        for (var i = 0; i <= 15; i++)
            Block(surface, (i, 25), (i, 35));
        for (var y = 26; y <= 34; y++)
            Block(surface, (0, y), (4, y), (5, y), (15, y));
        var underground = new NavGrid(48, 48);
        for (var y = 0; y < 48; y++)
        {
            for (var x = 0; x < 48; x++)
                Block(underground, (x, y));
        }

        for (var x = 2; x <= 20; x++)
            underground.SetTerrainCost(x, 30, NavGrid.Normal);
        for (var y = 27; y <= 30; y++)
            underground.SetTerrainCost(2, y, NavGrid.Normal);
        for (var x = 2; x <= 7; x++)
            underground.SetTerrainCost(x, 33, NavGrid.Normal);
        var world = new SimWorld(surface, seed: 5)
        {
            StatsResolver = blueprint => blueprint == "DEPOT" ? Depot : Builder,
        };
        world.SetUnderground(underground);
        world.SetMoney(1, 100_000);
        var entrance = new UnitStats { MaxHp = 750, Structure = new StructureStats { Role = StructureRole.TunnelEntrance } };
        foreach (var cell in new[] { (20, 30), (2, 27), (2, 33), (7, 33) })
        {
            world.SpawnStructure("EDBEN1", 1, cell, 0, entrance, []);
            world.SpawnStructure("EDBEN2", 1, cell, 0, entrance, [], SimWorld.UndergroundLayer);
        }

        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(24, 20), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 10, 30, 0));
        var worked = RunAndCheckWorkCells(world, [builder], 240);
        Assert.False(world.Units.Single(u => u.Stats == Depot).UnderConstruction);
        Assert.Equal(SimWorld.SurfaceLayer, builder.Layer);
        Assert.NotEmpty(worked);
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

    [Fact]
    public void A_wall_piece_whose_only_side_cell_is_the_next_piece_is_built_from_that_cell()
    {
        var world = World();
        // The first segment (10, 10) is closed on its north, south and west sides: its only side cell is the next segment.
        Block(world.Nav, (10, 9), (10, 11), (9, 10));
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(13, 10), stats: Builder);
        world.Issue(new BuildWallCommand(1, [builder.Id], (10, 10), (12, 10)));
        var worked = RunAndCheckWorkCells(world, [builder], 60);
        Assert.Equal(3, world.Units.Count(u => u.Stats == Wall));
        Assert.DoesNotContain(world.Units, u => u.Stats == Wall && u.UnderConstruction);
        Assert.Contains((11, 10), worked);
    }

    [Fact]
    public void A_wall_along_a_corridor_one_cell_wide_is_built_piece_by_piece_from_the_next_piece()
    {
        var world = World();
        // A corridor along y = 10 between cliffs, the wall (10..14, 10) in it, the builder east of it. A builder sent round
        // to (9, 10) for the first piece would shut itself off from the rest of the line once that piece stands.
        for (var x = 6; x <= 20; x++)
            Block(world.Nav, (x, 9), (x, 11));
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(16, 10), stats: Builder);
        world.Issue(new BuildWallCommand(1, [builder.Id], (10, 10), (14, 10)));
        var worked = RunAndCheckWorkCells(world, [builder], 120);
        Assert.Equal(5, world.Units.Count(u => u.Stats == Wall));
        Assert.DoesNotContain(world.Units, u => u.Stats == Wall && u.UnderConstruction);
        Assert.DoesNotContain((9, 10), worked);
    }

    [Fact]
    public void A_wall_of_another_order_is_not_a_work_cell_while_another_side_cell_is_left()
    {
        var world = World();
        // Two orders: the first wall piece (10, 10), then the second order's piece (11, 10) next to it on the builder's side.
        var other = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(30, 30), stats: Builder);
        world.Issue(new BuildWallCommand(1, [other.Id], (11, 10), (11, 10)));
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(14, 10), stats: Builder);
        world.Issue(new BuildWallCommand(1, [builder.Id], (10, 10), (10, 10)));
        world.Step();
        var first = world.Units.Single(u => u.Stats == Wall && u.Position.Cell == (10, 10));
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond && first.UnderConstruction; i++)
        {
            world.Step();
            if (first.BuildProgress > Fix.Zero)
                Assert.NotEqual((11, 10), builder.Position.Cell);
        }

        Assert.False(first.UnderConstruction);
    }

    [Fact]
    public void A_builder_works_on_a_wall_piece_facing_straight_at_it()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(14, 10), heading: 16384, stats: Builder);
        world.Issue(new BuildWallCommand(1, [builder.Id], (10, 10), (10, 10)));
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.Equal([(11, 10)], worked.Distinct());
        Assert.Equal(32768, builder.Heading); // west, at the piece (the builder's BuildFacing is 0)
    }

    [Fact]
    public void Bridge_pieces_are_built_from_a_cell_beside_them_along_a_side_also_from_the_finished_deck()
    {
        // A river 6 cells wide runs north-south at x 20..25; the bridge across it has two lanes (y 20 and 21).
        var nav = new NavGrid(48, 48);
        for (var y = 0; y < 48; y++)
        {
            for (var x = 20; x <= 25; x++)
            {
                nav.SetWater(x, y, true);
                nav.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        var world = new SimWorld(nav, seed: 5)
        {
            StatsResolver = blueprint => blueprint switch
            {
                "BUILDER" => BridgeBuilder,
                _ when blueprint.StartsWith("BR") => BridgePiece,
                _ => Tank,
            },
        };
        world.SetMoney(1, 100_000);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(15, 20), stats: BridgeBuilder);
        world.Issue(new BuildBridgeCommand(1, [builder.Id], (19, 20), (26, 20)));
        var worked = RunAndCheckWorkCells(world, [builder], 120);
        var pieces = world.Units.Where(u => u.Stats.Works == WorksKind.Bridge).ToList();
        Assert.Equal(16, pieces.Count);
        Assert.All(pieces, p => Assert.False(p.UnderConstruction));
        Assert.All(Enumerable.Range(20, 6), x => Assert.True(world.Nav.IsPassable(x, 20) && world.Nav.IsPassable(x, 21)));
        Assert.NotEmpty(worked);
        // Over the water the builder stands on the deck it has finished.
        Assert.Contains(worked, c => c.X is >= 20 and <= 25);
    }

    [Theory]
    [InlineData(17, 21, 0, 0)]                // west of the site: faces east, straight at the cell beside it
    [InlineData(21, 25, 0, 49152)]            // south: faces north
    [InlineData(25, 20, 0, 32768)]            // east, off the centre row: faces west, not at the centre
    [InlineData(20, 17, 128 * 256, 49152)]    // north, the crane at the back (half a turn): faces north, away from the site
    [InlineData(17, 21, 64 * 256, 49152)]     // west, a quarter turn subtracted: east less 90° is north
    [InlineData(17, 21, 0x50 * 256, 40960)]   // west, 0x50 subtracted: east less 112.5° rounded down to an eighth, north-west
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
        // The site goes up only once the builder has turned, so the turning takes place before there is a site.
        var turning = 0;
        Unit? site = null;
        for (var i = 0; i < 4 * SimWorld.TicksPerSecond && site == null; i++)
        {
            world.Step();
            site = world.Units.FirstOrDefault(u => u.Stats == Depot);
            if (site == null)
                turning++;
        }

        Assert.NotNull(site);
        Assert.Equal(16384, builder.Heading);
        Assert.True(turning > 0, "put the site up before turning");
        Assert.Equal(Fix.Zero, site.BuildProgress);

        for (var i = 0; i < 4 * SimWorld.TicksPerSecond && site.BuildProgress == Fix.Zero; i++)
            world.Step();
        Assert.True(site.BuildProgress > Fix.Zero);
        Assert.Equal(16384, builder.Heading);
    }

    [Fact]
    public void A_builder_stops_working_on_a_site_that_changes_owner()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(21, 19), heading: 0, stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var site = RunUntilSite(world, u => u.Stats == Depot, 4);
        for (var i = 0; i < 4 * SimWorld.TicksPerSecond && site.BuildProgress == Fix.Zero; i++)
            world.Step();
        Assert.True(site.BuildProgress > Fix.Zero);

        // An owner change in place through the public API (the game's capture refuses sites under construction) keeps the id
        // and the progress; the old owner's builder has no business on the site any more.
        world.Capture(site, 2);
        Assert.True(site.UnderConstruction);
        var progress = site.BuildProgress;
        for (var i = 0; i < 2 * SimWorld.TicksPerSecond; i++)
            world.Step();
        Assert.Equal(UnitOrder.Idle, builder.Order);
        Assert.Equal(progress, site.BuildProgress);
    }

    [Fact]
    public void A_builder_moves_on_from_a_wall_piece_that_changes_owner_instead_of_planning_to_it_again()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(10, 8), heading: 0, stats: Builder);
        world.Issue(new BuildWallCommand(1, [builder.Id], (10, 10), (16, 10)));
        Unit? piece = null;
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond && piece == null; i++)
        {
            world.Step();
            piece = world.Units.FirstOrDefault(u => u.Stats == Wall && u.UnderConstruction && u.BuildProgress > Fix.Zero);
        }

        Assert.NotNull(piece);
        // The piece changes owner in place (only a direct SimWorld.Capture call can do it): it is no longer the builder's.
        world.Capture(piece, 2);
        var progress = piece.BuildProgress;
        var planned = 0;
        for (var i = 0; i < 2 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            if (builder.Order == UnitOrder.Build && builder.BuildSiteId == piece.Id)
                planned++;
        }

        Assert.Equal(progress, piece.BuildProgress);
        Assert.Equal(0, planned);

        // The job goes on: the builder builds the other pieces of the order, and the piece that changed owner stays as it was.
        for (var i = 0; i < 60 * SimWorld.TicksPerSecond && world.Units.Any(u => u.Stats == Wall && u.UnderConstruction && u.Owner == 1); i++)
            world.Step();
        Assert.Equal([piece], world.Units.Where(u => u.Stats == Wall && u.UnderConstruction));
        Assert.Equal(progress, piece.BuildProgress);
        Assert.Equal(7, world.Units.Count(u => u.Stats == Wall));
    }

    [Fact]
    public void A_builder_skips_a_wall_piece_that_changed_owner_and_builds_the_others()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(10, 8), heading: 0, stats: Builder);
        world.Issue(new BuildWallCommand(1, [builder.Id], (10, 10), (16, 10)));
        Unit? first = null;
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond && first == null; i++)
        {
            world.Step();
            first = world.Units.FirstOrDefault(u => u.Stats == Wall && u.UnderConstruction && u.BuildProgress > Fix.Zero);
        }

        Assert.NotNull(first);
        // A piece further on changes owner in place (only a direct SimWorld.Capture call can do it) before the builder gets to it.
        var taken = world.Units.Single(u => u.Stats == Wall && u.Position.Cell == (13, 10));
        Assert.NotSame(first, taken);
        world.Capture(taken, 2);
        for (var i = 0; i < 60 * SimWorld.TicksPerSecond && world.Units.Count(u => u.Stats == Wall && u.UnderConstruction) > 1; i++)
            world.Step();
        Assert.Equal([taken], world.Units.Where(u => u.Stats == Wall && u.UnderConstruction));
        Assert.Equal(Fix.Zero, taken.BuildProgress);
    }

    [Fact]
    public void A_cell_held_by_a_unit_that_cannot_be_pushed_is_not_chosen_while_one_held_by_a_pushable_unit_is()
    {
        var world = World();
        // Only the cells west and east of the site's cells 20..22 are open beside its sides.
        for (var i = 20; i <= 22; i++)
            Block(world.Nav, (i, 19), (i, 23));
        Block(world.Nav, (19, 20), (19, 22));
        // West, the side nearest the builder: a unit that cannot move. East: an idle tank, which steps aside (the other two
        // cells there are held by units that cannot move, so it is the cell between them that is chosen).
        var immobile = new UnitStats { MaxHp = 200, Speed = Fix.Zero };
        var stuck = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(19, 21), stats: immobile);
        world.SpawnUnit("TANK", 1, FixVec2.CellCenter(23, 20), stats: immobile);
        world.SpawnUnit("TANK", 1, FixVec2.CellCenter(23, 22), stats: immobile);
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(23, 21), stats: Tank);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(14, 21), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.False(world.Units.Single(u => u.Stats == Depot).UnderConstruction);
        Assert.Equal((19, 21), stuck.Position.Cell);
        Assert.NotEmpty(worked);
        Assert.DoesNotContain((19, 21), worked);
    }

    /// <summary>
    /// The builder works from the flattest cell beside the site (0x54AD70): a spread of the corner heights from 32 up counts,
    /// under it the cell is as flat as any and the nearest wins.
    /// </summary>
    [Theory]
    [InlineData(64, 0, 23)]    // the nearest side cell (west) is steep: the builder goes round to the flat one (east)
    [InlineData(32, 0, 23)]    // a spread of exactly 32 already counts: the flat cell wins over the nearer one
    [InlineData(31, 0, 19)]    // a spread under 32 counts as flat: the nearest cell stays the choice
    [InlineData(64, 64, 23)]   // the east cell's two vertices on the site's cells stand higher, but they take the site's height: it stays flat
    public void A_builder_works_from_the_flattest_cell_beside_the_site(int raise, int eastRaise, int expectedX)
    {
        // The vertex at the outer corner of the west cell (19, 21), away from the site, stands higher; the cell stays passable.
        // The vertices (23, 21) and (23, 22) are corners of the site's cells, so they count at the site's height whatever the ground is.
        var world = TerrainWorld((x, y) => x == 19 && y == 21 ? 1000 + raise : x == 23 && y is 21 or 22 ? 1000 + eastRaise : 1000);
        for (var i = 20; i <= 22; i++)
            Block(world.Nav, (i, 19), (i, 23));
        Block(world.Nav, (23, 20), (23, 22), (19, 20), (19, 22));
        Assert.True(world.Nav.IsPassable(19, 21));
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(14, 21), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.False(world.Units.Single(u => u.Stats == Depot).UnderConstruction);
        Assert.Equal([(expectedX, 21)], worked.Distinct());
    }

    [Fact]
    public void The_corners_on_the_site_count_at_the_sites_level_and_not_at_the_height_of_its_anchor_vertex()
    {
        // The site's vertices (20 to 23) stand at 1064 but its anchor vertex (21, 21) at 1000: the level, their mean, is 1060 (SiteGround).
        // The west cell's two outer vertices stand at that level, the east cell's at 1000: at the level the west cell is flat and the
        // east one 60 uneven (at the anchor vertex's height it would be the other way round). The builder starts east of the site.
        var world = TerrainWorld((x, y) => x is >= 20 and <= 23 && y is >= 20 and <= 23 ? (x == 21 && y == 21 ? 1000 : 1064) : x == 19 && y is 21 or 22 ? 1060 : 1000);
        for (var i = 20; i <= 22; i++)
            Block(world.Nav, (i, 19), (i, 23));
        Block(world.Nav, (23, 20), (23, 22), (19, 20), (19, 22));
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(30, 21), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var worked = RunAndCheckWorkCells(world, [builder], 40);
        var site = world.Units.Single(u => u.Stats == Depot);
        Assert.False(site.UnderConstruction);
        Assert.Equal(1060, site.GroundLevel);
        Assert.Equal([(19, 21)], worked.Distinct());
    }

    [Fact]
    public void A_cell_in_a_notch_of_the_site_keeps_the_ground_height_at_its_outer_corner()
    {
        // The site's cells (21, 21), (22, 21) and (21, 22); the notch (22, 22) is the side cell nearest to the builder. Its
        // outer corner (23, 23) is no corner of the site's cells and stands higher, so the notch is not flat.
        var world = TerrainWorld((x, y) => x == 23 && y == 23 ? 1064 : 1000);
        Assert.True(world.Nav.IsPassable(22, 22));
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(25, 25), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "NOTCHED", 21, 21, 0));
        var site = RunUntilSite(world, u => u.Stats == Notched);
        Assert.Equal([(21, 21), (22, 21), (21, 22)], site.Footprint.OrderBy(c => c.Y).ThenBy(c => c.X));
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.False(site.UnderConstruction);
        Assert.NotEmpty(worked);
        Assert.DoesNotContain((22, 22), worked);
    }

    [Fact]
    public void Open_water_is_the_worst_work_cell_for_a_builder_that_can_enter_it()
    {
        var hoverBuilder = new UnitStats
        {
            MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3), Builder = new BuilderStats { Wall = "WALL" },
            Movement = MovementClass.Hover,
        };
        // The vertex at the outer corner of the east cell (23, 21), away from the site, stands higher: steep, but dry.
        var world = TerrainWorld((x, y) => x == 24 && y == 21 ? 1064 : 1000);
        world.StatsResolver = blueprint => blueprint == "DEPOT" ? Depot : hoverBuilder;
        for (var i = 20; i <= 22; i++)
            Block(world.Nav, (i, 19), (i, 23));
        Block(world.Nav, (23, 20), (23, 22), (19, 20), (19, 22));
        // The west cell, the nearest to the builder and flat, is water: a hover unit may stand on it, still it comes last.
        world.Nav.SetWater(19, 21, true);
        Assert.True(world.Nav.IsPassable(19, 21, MovementClass.Hover));
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(14, 21), stats: hoverBuilder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.False(world.Units.Single(u => u.Stats == Depot).UnderConstruction);
        Assert.Equal([(23, 21)], worked.Distinct());
    }

    [Fact]
    public void Open_water_is_the_worst_work_cell_also_on_a_world_without_heights()
    {
        var hoverBuilder = new UnitStats
        {
            MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3), Builder = new BuilderStats { Wall = "WALL" },
            Movement = MovementClass.Hover,
        };
        var world = World();
        world.StatsResolver = blueprint => blueprint == "DEPOT" ? Depot : hoverBuilder;
        for (var i = 20; i <= 22; i++)
            Block(world.Nav, (i, 19), (i, 23));
        Block(world.Nav, (23, 20), (23, 22), (19, 20), (19, 22));
        // The west cell, the nearest to the builder, is water: the dry east cell comes first although there are no heights.
        world.Nav.SetWater(19, 21, true);
        Assert.True(world.Nav.IsPassable(19, 21, MovementClass.Hover));
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(14, 21), stats: hoverBuilder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.False(world.Units.Single(u => u.Stats == Depot).UnderConstruction);
        Assert.Equal([(23, 21)], worked.Distinct());
    }

    [Fact]
    public void A_bridge_deck_is_not_open_water_for_the_choice_of_a_work_cell()
    {
        var hoverBuilder = new UnitStats
        {
            MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3), Builder = new BuilderStats { Wall = "WALL" },
            Movement = MovementClass.Hover,
        };
        // As above, but the flat west cell carries a finished bridge deck: it keeps the water flag and still is not water.
        var world = TerrainWorld((x, y) => x == 24 && y == 21 ? 1064 : 1000);
        world.StatsResolver = blueprint => blueprint == "DEPOT" ? Depot : hoverBuilder;
        for (var i = 20; i <= 22; i++)
            Block(world.Nav, (i, 19), (i, 23));
        Block(world.Nav, (23, 20), (23, 22), (19, 20), (19, 22));
        world.Nav.SetWater(19, 21, true);
        world.Nav.SetDeck(19, 21, true);
        Assert.True(world.Nav.IsPassable(19, 21, MovementClass.Hover));
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(14, 21), stats: hoverBuilder);
        world.Issue(new BuildCommand(1, [builder.Id], "DEPOT", 21, 21, 0));
        var worked = RunAndCheckWorkCells(world, [builder], 30);
        Assert.False(world.Units.Single(u => u.Stats == Depot).UnderConstruction);
        Assert.Equal([(19, 21)], worked.Distinct());
    }

    [Fact]
    public void A_builder_with_knocked_out_electronics_neither_turns_nor_works_until_it_recovers()
    {
        // A single ion hit of 30 (300 electronics) on a builder with a resistance of 200: disabled for about 100 ticks.
        var resistant = new UnitStats
        {
            MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3), Builder = new BuilderStats { Wall = "WALL" }, DisableResist = 200,
        };
        var world = new SimWorld(new NavGrid(48, 48), seed: 5)
        {
            StatsResolver = blueprint => blueprint == "DEPOT" ? Depot : resistant,
        };
        world.SetMoney(2, 100_000);
        // On the cell north of the site, facing east: it has to turn to face south before it works.
        var builder = world.SpawnUnit("BUILDER", 2, FixVec2.CellCenter(21, 19), heading: 0, stats: resistant);
        var ion = new WeaponStats { Id = "ION", Range = Fix.FromInt(6), Damage = 30, ShootDelay = 100000, Energy = true, Effect = WeaponEffect.Disable };
        var shooter = world.SpawnUnit("IONGUN", 1, FixVec2.CellCenter(21, 16), heading: South, stats: new UnitStats { MaxHp = 100000, Weapons = [ion] });
        world.Issue(new BuildCommand(2, [builder.Id], "DEPOT", 21, 21, 0));
        for (var i = 0; i < 3; i++)
            world.Step();
        world.ScriptKillUnit(shooter.Id);
        Assert.True(builder.IsDisabled);
        // The site goes up (and is paid) only once the builder has turned, so none is up while it is knocked out.
        Assert.DoesNotContain(world.Units, u => u.Stats == Depot);
        var heading = builder.Heading;
        for (var i = 0; i < 60; i++)
        {
            world.Step();
            Assert.Equal(heading, builder.Heading);
            Assert.DoesNotContain(world.Units, u => u.Stats == Depot);
            Assert.Equal(100_000, world.Player(2).Money);
        }

        Assert.True(builder.IsDisabled);
        var site = RunUntilSite(world, u => u.Stats == Depot);
        Assert.False(builder.IsDisabled);
        Assert.Equal(16384, builder.Heading);
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond && site.UnderConstruction; i++)
            world.Step();
        Assert.False(site.UnderConstruction);
        Assert.Equal(16384, builder.Heading);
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
