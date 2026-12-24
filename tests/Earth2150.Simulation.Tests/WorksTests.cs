using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

public class WorksTests
{
    private static readonly BridgePieces Pieces = new("BR1", "BR2", "BR4", "BR6", "BR7");

    private static readonly UnitStats Builder = new()
    {
        MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(4),
        Builder = new BuilderStats { Wall = "WALL", Bridge = Pieces },
    };

    private static readonly UnitStats Wall = new()
    {
        MaxHp = 300, Armor = 50, Cost = 10, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.Wall,
    };

    private static readonly UnitStats BridgePiece = new()
    {
        MaxHp = 100, Cost = 50, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.Bridge,
    };

    private static readonly UnitStats Tower = new()
    {
        MaxHp = 100, Cost = 100, BuildTicks = 40, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.LaserWall,
    };

    private static readonly UnitStats Tank = new()
    {
        MaxHp = 200, Speed = Fix.FromInt(4),
        Weapons = [new WeaponStats { Id = "GUN", Range = Fix.FromInt(5), Damage = 200, ShootDelay = 5 }],
    };

    private static readonly UnitStats Truck = new() { MaxHp = 200, Speed = Fix.FromInt(4) };

    /// <summary>48×48 open ground; with <paramref name="river"/> a 6-cell wide river runs north-south at x 20..25.</summary>
    private static SimWorld World(bool river = false)
    {
        var nav = new NavGrid(48, 48);
        if (river)
        {
            for (var y = 0; y < 48; y++)
            {
                for (var x = 20; x <= 25; x++)
                {
                    nav.SetWater(x, y, true);
                    nav.SetTerrainCost(x, y, NavGrid.Blocked);
                }
            }
        }

        var world = new SimWorld(nav, seed: 11)
        {
            StatsResolver = blueprint => blueprint switch
            {
                "BUILDER" => Builder,
                "WALL" => Wall,
                "TOWER" => Tower,
                "TANK" => Tank,
                "TRUCK" => Truck,
                _ when blueprint.StartsWith("BR") => BridgePiece,
                _ => new UnitStats { MaxHp = 100 },
            },
        };
        world.SetMoney(1, 2000);
        return world;
    }

    private static void Run(SimWorld world, int ticks, List<SimEvent>? log = null)
    {
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            log?.AddRange(world.Events);
        }
    }

    [Fact]
    public void Lines_snap_to_eight_directions()
    {
        Assert.Equal([(0, 0), (1, 0), (2, 0), (3, 0), (4, 0), (5, 0)], SimWorld.WorksLine((0, 0), (5, 2), axisOnly: false, 32));
        Assert.Equal([(0, 0), (1, 1), (2, 2), (3, 3), (4, 4), (5, 5)], SimWorld.WorksLine((0, 0), (5, 4), axisOnly: false, 32));
        Assert.Equal([(3, 3), (2, 2), (1, 1)], SimWorld.WorksLine((3, 3), (2, 1), axisOnly: false, 32)); // 63° is closer to the diagonal
        Assert.Equal([(3, 3), (3, 2), (3, 1), (3, 0)], SimWorld.WorksLine((3, 3), (2, 0), axisOnly: false, 32));
        Assert.Equal([(0, 0), (1, 0), (2, 0), (3, 0)], SimWorld.WorksLine((0, 0), (3, 3), axisOnly: true, 32));
        Assert.Equal(4, SimWorld.WorksLine((0, 0), (40, 0), axisOnly: false, 4).Count);
    }

    [Fact]
    public void Builders_put_up_a_wall_segment_by_segment_and_it_blocks_once_built()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(10, 14), stats: Builder);
        world.Issue(new BuildWallCommand(1, [builder.Id], (10, 10), (14, 10)));
        Run(world, 1);

        var segments = world.Units.Where(u => u.Stats.Works == WorksKind.Wall).OrderBy(u => u.Id).ToList();
        Assert.Equal(5, segments.Count);
        Assert.Equal(1950, world.Player(1).Money); // 5 × 10 paid when placed
        Assert.All(segments, s => Assert.True(s.UnderConstruction));
        Assert.True(world.Nav.IsPassable(12, 10)); // sites don't block yet
        Assert.Same(segments[2], world.WorksAt(12, 10));

        // In order: the first segment is finished while the last has not started.
        for (var i = 0; i < 400 && segments[0].UnderConstruction; i++)
            world.Step();
        Assert.False(segments[0].UnderConstruction);
        Assert.Equal(Fix.Zero, segments[4].BuildProgress);
        Assert.False(world.Nav.IsPassable(10, 10));

        Run(world, 400);
        Assert.All(segments, s => Assert.False(s.UnderConstruction));
        Assert.All(Enumerable.Range(10, 5), x => Assert.False(world.Nav.IsPassable(x, 10)));
        Assert.Equal(UnitOrder.Idle, builder.Order);
        Assert.NotEqual(10, builder.Position.Cell.Y); // never walled in on a segment cell
    }

    [Fact]
    public void Queued_wall_lines_are_built_one_after_another()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(10, 14), stats: Builder);
        world.Issue(new BuildWallCommand(1, [builder.Id], (10, 10), (14, 10)));
        world.Issue(new BuildWallCommand(1, [builder.Id], (14, 10), (14, 6), Queue: true)); // corner at (14, 10)
        Run(world, 1);
        Assert.Equal(9, world.Units.Count(u => u.Stats.Works == WorksKind.Wall));

        Run(world, 1200);
        Assert.All(world.Units.Where(u => u.Stats.Works == WorksKind.Wall), s => Assert.False(s.UnderConstruction));
        Assert.Equal(UnitOrder.Idle, builder.Order);

        // Without Queue a new order replaces the current one: the rest of the first line waits for builders.
        world.Issue(new BuildWallCommand(1, [builder.Id], (20, 20), (24, 20)));
        Run(world, 5);
        world.Issue(new BuildWallCommand(1, [builder.Id], (20, 30), (22, 30)));
        Run(world, 600);
        Assert.Contains(world.Units, u => u.Stats.Works == WorksKind.Wall && u.Position.Cell.Y == 20 && u.UnderConstruction);
        Assert.All(world.Units.Where(u => u.Position.Cell.Y == 30 && u.Stats.Works == WorksKind.Wall), s => Assert.False(s.UnderConstruction));
    }

    [Fact]
    public void A_script_giving_away_the_piece_under_construction_leaves_the_builder_the_rest_of_its_orders()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(10, 14), stats: Builder);
        world.Issue(new BuildWallCommand(1, [builder.Id], (10, 10), (14, 10)));
        world.Issue(new BuildWallCommand(1, [builder.Id], (30, 10), (32, 10), Queue: true));
        Run(world, 1);
        var first = world.Units.Where(u => u.Stats.Works == WorksKind.Wall && u.Position.Cell.Y == 10 && u.Position.Cell.X <= 14).OrderBy(u => u.Id).ToList();
        Assert.Equal(5, first.Count);

        // The trigger: the builder is working on the second piece when the script gives it away.
        for (var i = 0; i < 400 && !(builder.BuildSiteId == first[1].Id && first[1].BuildProgress > Fix.Zero); i++)
            world.Step();
        Assert.Equal(first[1].Id, builder.BuildSiteId);
        Assert.Equal(UnitOrder.Build, builder.Order);
        var given = world.ScriptTransferUnit(first[1].Id, 2);
        Assert.NotNull(given);

        Run(world, 2000);
        var mine = world.Units.Where(u => u.Stats.Works == WorksKind.Wall && u.Owner == 1).ToList();
        Assert.Equal(7, mine.Count); // the other four pieces of the first line and the three of the queued one
        Assert.All(mine, s => Assert.False(s.UnderConstruction));
        Assert.Equal(UnitOrder.Idle, builder.Order);
        Assert.True(given.UnderConstruction); // nobody builds the piece that was given away
    }

    [Fact]
    public void A_script_giving_away_the_first_piece_of_a_bridge_leaves_the_builder_the_other_pieces()
    {
        var world = World(river: true);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(15, 20), stats: Builder);
        world.Issue(new BuildBridgeCommand(1, [builder.Id], (19, 20), (26, 20), Wide: false));
        Run(world, 1);
        var pieces = world.Units.Where(u => u.Stats.Works == WorksKind.Bridge).OrderBy(u => u.Id).ToList();
        Assert.Equal(8, pieces.Count);
        Assert.Equal(pieces[0].Id, builder.BuildSiteId); // the trigger: it is on its way to the first piece
        var given = world.ScriptTransferUnit(pieces[0].Id, 2);
        Assert.NotNull(given);

        Run(world, 2000);
        var mine = world.Units.Where(u => u.Stats.Works == WorksKind.Bridge && u.Owner == 1).ToList();
        Assert.Equal(7, mine.Count);
        Assert.All(mine, p => Assert.False(p.UnderConstruction));
        Assert.True(given.UnderConstruction);
    }

    [Fact]
    public void Wall_lines_skip_blocked_cells_and_need_credits()
    {
        var world = World();
        world.Nav.SetTerrainCost(12, 10, NavGrid.Blocked);
        var plan = world.PlanWall(1, (10, 10), (14, 10), "WALL");
        Assert.True(plan.CanBuild);
        Assert.Equal(4, plan.Pieces.Count(p => p.Valid));
        Assert.Equal(40, plan.Cost);

        var log = new List<SimEvent>();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(10, 14), stats: Builder);
        world.SetMoney(1, 30);
        world.Issue(new BuildWallCommand(1, [builder.Id], (10, 10), (14, 10)));
        world.Issue(new BuildWallCommand(1, [builder.Id], (12, 10), (12, 10)));
        Run(world, 1, log);
        Assert.Equal(["not enough credits", "site blocked"], log.OfType<CommandRejected>().Select(r => r.Reason));
        Assert.DoesNotContain(world.Units, u => u.Stats.Works == WorksKind.Wall);
        Assert.Equal(30, world.Player(1).Money);
    }

    [Fact]
    public void Walls_are_not_attacked_automatically_but_can_be_destroyed_on_order()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(10, 12), stats: Builder);
        world.Issue(new BuildWallCommand(1, [builder.Id], (10, 10), (10, 10)));
        Run(world, 200);
        var wall = world.WorksAt(10, 10)!;
        Assert.False(wall.UnderConstruction);
        world.Issue(new MoveCommand(1, [builder.Id], 40, 40));

        var hp = wall.Hp;
        var tank = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(10, 6), stats: Tank);
        Run(world, 100);
        Assert.Equal(hp, wall.Hp);

        world.Issue(new AttackCommand(2, [tank.Id], wall.Id));
        Run(world, 200);
        Assert.Null(world.Find(wall.Id));
        Assert.True(world.Nav.IsPassable(10, 10));
        Assert.Null(world.WorksAt(10, 10));
    }

    [Fact]
    public void Bridges_are_built_across_the_water_and_collapse_when_destroyed()
    {
        var world = World(river: true);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(15, 20), stats: Builder);
        var plan = world.PlanBridge(1, (19, 20), (26, 21), Pieces, wide: true);
        Assert.True(plan.CanBuild);
        Assert.Equal(16, plan.Pieces.Count); // 8 cells × 2 lanes, snapped to the x axis
        Assert.Equal(["BR7", "BR6"], plan.Pieces.Take(2).Select(p => p.Blueprint)); // west end: right lane is the north one
        Assert.Equal(49152, plan.Pieces[2].Heading); // north lane span faces north
        Assert.Equal("bridge needs water", world.PlanBridge(1, (10, 20), (15, 20), Pieces, wide: false).Problem);
        Assert.Equal("site blocked", world.PlanBridge(1, (21, 20), (26, 20), Pieces, wide: false).Problem); // starts in the water

        world.Issue(new BuildBridgeCommand(1, [builder.Id], (19, 20), (26, 20)));
        Run(world, 1);
        Assert.Equal(2000 - 16 * 50, world.Player(1).Money);
        Run(world, 2000);
        var pieces = world.Units.Where(u => u.Stats.Works == WorksKind.Bridge).ToList();
        Assert.Equal(16, pieces.Count);
        Assert.All(pieces, p => Assert.False(p.UnderConstruction));
        Assert.All(Enumerable.Range(20, 6), x => Assert.True(world.Nav.IsPassable(x, 20) && world.Nav.IsPassable(x, 21)));

        // A truck drives across; then a span piece is shot away under another one.
        var truck = world.SpawnUnit("TRUCK", 1, FixVec2.CellCenter(15, 21), stats: Truck);
        world.Issue(new MoveCommand(1, [truck.Id], 30, 21));
        Run(world, 200);
        Assert.Equal((30, 21), truck.Position.Cell);

        var victim = world.SpawnUnit("TRUCK", 1, FixVec2.CellCenter(23, 20), stats: Truck);
        var tank = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(23, 15), stats: Tank);
        Run(world, SimWorld.VisionInterval); // let vision catch up (orders only target what the side can see)
        var log = new List<SimEvent>();
        world.Issue(new AttackCommand(2, [tank.Id], world.WorksAt(23, 20)!.Id));
        Run(world, 200, log);
        Assert.Contains(log, e => e is BridgeCollapsed { X: 23, Y: 20 });
        Assert.False(world.Nav.IsPassable(23, 20));
        Assert.True(world.Nav.IsWater(23, 20));
        Assert.True(world.Nav.IsPassable(23, 21));
        Assert.Null(world.Find(victim.Id));
    }

    [Fact]
    public void Laser_fences_raise_posts_and_beams_block_until_a_post_falls()
    {
        var world = World();
        Assert.Equal([10, 15, 20], world.PlanWall(1, (10, 10), (20, 10), "TOWER").Pieces.Select(p => p.X)); // posts at most 5 cells apart
        Assert.Equal([10, 13, 16], world.PlanWall(1, (10, 10), (16, 16), "TOWER").Pieces.Select(p => p.X)); // diagonal: every 3
        var plan = world.PlanWall(1, (10, 10), (22, 10), "TOWER");
        Assert.Equal([10, 14, 18, 22], plan.Pieces.Select(p => p.X));
        Assert.Equal(400, plan.Cost);

        world.Issue(new BuildWallCommand(1, [], (10, 10), (22, 10), "TOWER"));
        Run(world, 1);
        var towers = world.Units.Where(u => u.Stats.Works == WorksKind.LaserWall).OrderBy(u => u.Position.X.Raw).ToList();
        Assert.Equal(4, towers.Count);
        Assert.Equal(3, world.LaserLinks.Count);
        Assert.False(world.Nav.IsPassable(10, 10)); // posts occupy their cell from the start, like other sites
        Assert.True(world.Nav.IsPassable(12, 10));

        Run(world, 60);
        Assert.All(world.LaserLinks, l => Assert.True(l.Active));
        Assert.All(new[] { 11, 12, 13, 15, 16, 17, 19, 20, 21 }, x => Assert.False(world.Nav.IsPassable(x, 10)));
        Assert.True(world.Nav.IsPassable(15, 11));

        // Extending from an existing post reuses it.
        Assert.Equal(22, world.PlanWall(1, (22, 10), (22, 14), "TOWER").Pieces[0].X);
        Assert.Equal(towers[3].Id, world.PlanWall(1, (22, 10), (22, 14), "TOWER").Pieces[0].Existing);

        var tank = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(14, 6), stats: Tank);
        Run(world, SimWorld.VisionInterval); // let vision catch up (orders only target what the side can see)
        world.Issue(new AttackCommand(2, [tank.Id], towers[1].Id));
        for (var i = 0; i < 200 && world.Find(towers[1].Id) != null; i++)
            world.Step();
        Assert.Null(world.Find(towers[1].Id));
        Assert.Single(world.LaserLinks);
        Assert.Equal((towers[2].Id, towers[3].Id), (world.LaserLinks[0].TowerA, world.LaserLinks[0].TowerB));
        Assert.All(new[] { 11, 12, 13, 14, 15, 16, 17 }, x => Assert.True(world.Nav.IsPassable(x, 10)));
        Assert.All(new[] { 19, 20, 21 }, x => Assert.False(world.Nav.IsPassable(x, 10)));
    }

    [Fact]
    public void A_link_between_posts_side_by_side_counts_when_it_switches()
    {
        var world = World();
        var a = world.SpawnUnit("TOWER", 1, FixVec2.CellCenter(10, 10), stats: Tower);
        var b = world.SpawnUnit("TOWER", 1, FixVec2.CellCenter(11, 10), stats: Tower);
        world.LinkLaserTowers(a.Id, b.Id);
        Assert.Empty(world.LaserLinks[0].Cells); // no cell between the posts: the nav grid never changes
        var version = world.LaserLinksVersion;
        Run(world, 1);
        Assert.True(world.LaserLinks[0].Active);
        Assert.NotEqual(version, world.LaserLinksVersion);

        version = world.LaserLinksVersion;
        world.ScriptKillUnit(b.Id);
        Run(world, 1);
        Assert.Empty(world.LaserLinks);
        Assert.NotEqual(version, world.LaserLinksVersion);
    }

    [Fact]
    public void Units_on_a_wall_cell_step_aside_when_it_is_finished()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(8, 10), stats: Builder);
        var parked = world.SpawnUnit("TRUCK", 1, FixVec2.CellCenter(11, 10), stats: Truck);
        world.Issue(new BuildWallCommand(1, [builder.Id], (10, 10), (12, 10)));
        Run(world, 600);
        Assert.All(new[] { 10, 11, 12 }, x => Assert.False(world.Nav.IsPassable(x, 10)));
        Assert.NotEqual((11, 10), parked.Position.Cell);
        Assert.True(world.Nav.IsPassable(parked.Position.Cell.X, parked.Position.Cell.Y));
    }

    [Fact]
    public void Works_are_deterministic()
    {
        ulong Play()
        {
            var world = World(river: true);
            var a = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(15, 20), stats: Builder);
            var b = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(15, 24), stats: Builder);
            world.Issue(new BuildBridgeCommand(1, [a.Id], (19, 20), (26, 20), Wide: false));
            world.Issue(new BuildWallCommand(1, [b.Id], (10, 30), (16, 36)));
            world.Issue(new BuildWallCommand(1, [], (5, 5), (12, 5), "TOWER"));
            Run(world, 1500);
            return world.StateHash();
        }

        Assert.Equal(Play(), Play());
    }

    // ---------------------------------------------------------------- terraforming

    /// <summary>A world whose nav grid follows <paramref name="height"/> (raw 8.8 units per vertex) like a loaded level.</summary>
    private static SimWorld TerrainWorld(Func<int, int, int> height, Func<int, int, int>? water = null)
    {
        var world = World();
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
        TerrainBake.Bake(world.Heights, world.Nav); // as the level loader does

        return world;
    }

    [Fact]
    public void A_laser_post_built_through_a_works_order_levels_its_ground_like_any_building()
    {
        // A gentle slope of 10 per vertex column: the post at (10, 10) takes the mean of its 2 × 2 vertices (100, 110), the one at
        // (14, 10) that of (140, 150). No builders: the posts assemble themselves (no DeliveredBy: the legacy and mod rules).
        var world = TerrainWorld((x, _) => 10 * x);
        world.Issue(new BuildWallCommand(1, [], (10, 10), (14, 10), "TOWER"));
        Run(world, 1);
        var posts = world.Units.Where(u => u.Stats.Works == WorksKind.LaserWall).OrderBy(u => u.Position.X.Raw).ToList();
        Assert.Equal(2, posts.Count);
        Assert.Equal(105, posts[0].GroundLevel);
        Assert.Equal(145, posts[1].GroundLevel);
        Run(world, 80);
        Assert.All(posts, p => Assert.False(p.UnderConstruction));
        var heights = world.Heights ?? throw new InvalidOperationException("TerrainWorld always gives a world heights.");
        foreach (var (x, level) in new[] { (10, 105), (14, 145) })
        {
            Assert.Equal(level, heights[x, 10]);
            Assert.Equal(level, heights[x + 1, 10]);
            Assert.Equal(level, heights[x, 11]);
            Assert.Equal(level, heights[x + 1, 11]);
        }

        Assert.Equal(120, heights[12, 10]); // the ground between the posts stays as it was
    }

    [Fact]
    public void Flattening_levels_an_area_and_makes_steep_ground_passable()
    {
        // A ridge: vertex column x = 22 stands 2 cells above the plain, so the cells beside it are too steep to enter.
        var world = TerrainWorld((x, _) => x == 22 ? 1000 + 512 : 1000);
        Assert.False(world.Nav.IsPassable(21, 20));
        Assert.False(world.Nav.IsPassable(22, 20));

        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(16, 20), stats: Builder);
        Assert.Equal(16, world.PlanFlatten(1, (20, 19), (23, 22)).Pieces.Count(p => p.Valid));
        var log = new List<SimEvent>();
        world.Issue(new FlattenCommand(1, [builder.Id], (20, 19), (23, 22)));
        Run(world, 1, log);
        Assert.Equal(UnitOrder.Terraform, builder.Order);

        Run(world, 2000, log);
        Assert.Equal(UnitOrder.Idle, builder.Order);
        Assert.Equal(16, log.OfType<TerrainChanged>().Count());
        Assert.Empty(world.TerraformJobs);
        // All 25 corners take the mean of 20 at 1000 and 5 at 1512.
        var level = (20 * 1000 + 5 * 1512) / 25;
        for (var y = 19; y <= 23; y++)
        {
            for (var x = 20; x <= 24; x++)
                Assert.Equal(level, (world.Heights ?? throw new InvalidOperationException("TerrainWorld always gives heights."))[x, y]);
        }

        Assert.True(world.Nav.IsPassable(21, 20));
        Assert.True(world.Nav.IsPassable(22, 21));
        Assert.False(world.Nav.IsPassable(21, 25)); // outside the area the ridge stays
    }

    [Fact]
    public void Trenches_stop_ground_units_and_stay_above_water()
    {
        var world = TerrainWorld((_, _) => 1000, (x, _) => x >= 40 ? 900 : 0);
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(14, 8), stats: Builder);
        Assert.Equal("site blocked", world.PlanTrench(1, (41, 10), (41, 14)).Problem); // it would flood
        world.Issue(new DigTrenchCommand(1, [builder.Id], (12, 10), (12, 16)));
        Run(world, 1500);

        Assert.Equal(UnitOrder.Idle, builder.Order);
        Assert.True(world.Nav.IsPassable(builder.Position.Cell.X, builder.Position.Cell.Y)); // dug from off the banks
        Assert.All(Enumerable.Range(10, 8), y => Assert.Equal(1000 - SimWorld.TrenchDepth, (world.Heights ?? throw new InvalidOperationException("TerrainWorld always gives heights."))[12, y]));
        Assert.All(Enumerable.Range(10, 8), y => Assert.Equal(1000 - SimWorld.TrenchDepth, (world.Heights ?? throw new InvalidOperationException("TerrainWorld always gives heights."))[13, y]));
        Assert.All(Enumerable.Range(10, 7), y => Assert.False(world.Nav.IsPassable(11, y) || world.Nav.IsPassable(13, y)));
        Assert.True(world.Nav.IsPassable(12, 13)); // the bottom itself is flat
        Assert.Equal("site blocked", world.PlanTrench(1, (12, 10), (12, 16)).Problem); // dug already

        // A truck has to drive around the end of the trench.
        var truck = world.SpawnUnit("TRUCK", 1, FixVec2.CellCenter(8, 13), stats: Truck);
        world.Issue(new MoveCommand(1, [truck.Id], 18, 13));
        Run(world, 1);
        Assert.Contains(truck.CurrentPath, c => c.Y is < 9 or > 17);
        Run(world, 400);
        Assert.Equal((18, 13), truck.Position.Cell);
    }

    /// <summary>Gives the dry cells the soil or slope class their slope gives, like a loaded level (TerrainBake).</summary>
    private static void SetSlopeClasses(SimWorld world)
    {
        var heights = world.Heights ?? throw new InvalidOperationException("TerrainWorld always gives a world heights.");
        for (var y = 0; y < 48; y++)
        {
            for (var x = 0; x < 48; x++)
                world.Nav.SetClass(x, y, heights.Slope(x, y) >= TerrainBake.SlopeClassLimit ? NavGrid.ClassSlope : NavGrid.ClassSoil);
        }
    }

    [Fact]
    public void A_snapshot_skips_flatten_targets_outside_the_heights_range()
    {
        var live = TerrainWorld((x, _) => 1000 + 10 * x);
        var builder = live.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(16, 20), stats: Builder);
        live.Issue(new FlattenCommand(1, [builder.Id], (20, 19), (23, 22)));
        Run(live, 30);
        var snapshot = live.CaptureSnapshot();
        var job = Assert.Single(snapshot.TerraformJobs);
        // A damaged save: every target of the order out of the heights' range (u16).
        job.Targets = string.Join(';', job.Targets.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select((t, i) => string.Join(',', t.Split(',').Take(2).Append(i % 2 == 0 ? "-1" : "65536"))));
        var restored = TerrainWorld((x, _) => 1000 + 10 * x);
        restored.ApplySnapshot(snapshot);
        Run(restored, 2000);
        Assert.Empty(restored.TerraformJobs); // the order was worked to its end, so every cell's targets were applied or skipped
        var heights = restored.Heights ?? throw new InvalidOperationException("TerrainWorld always gives heights.");
        for (var y = 18; y <= 24; y++)
        {
            for (var x = 19; x <= 25; x++)
                Assert.InRange(heights[x, y], 0, 0xFFFF);
        }
    }

    [Fact]
    public void Flatten_and_trench_orders_derive_the_soil_and_slope_class_of_the_cells_around_again()
    {
        // Flatten (issue #34): the ridge's cells are of the slope class until the area is level, then soil; outside it they stay.
        var ridge = TerrainWorld((x, _) => x == 22 ? 1000 + 512 : 1000);
        SetSlopeClasses(ridge);
        Assert.Equal(NavGrid.ClassSlope, ridge.Nav.ClassAt(21, 20));
        // A level's bridge deck on the ridge just below the area (its cost forced, as LevelLoader does) shares the area's last
        // vertex row; it keeps its cost, though its slope alone would block it.
        ridge.Nav.SetTerrainCost(22, 23, NavGrid.Normal);
        ridge.Nav.SetDeck(22, 23, true);
        var builder = ridge.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(16, 20), stats: Builder);
        ridge.Issue(new FlattenCommand(1, [builder.Id], (20, 19), (23, 22)));
        Run(ridge, 2000);
        Assert.Equal(UnitOrder.Idle, builder.Order);
        Assert.Equal(NavGrid.ClassSoil, ridge.Nav.ClassAt(21, 20));
        Assert.Equal(NavGrid.ClassSoil, ridge.Nav.ClassAt(22, 21));
        Assert.Equal(NavGrid.ClassSlope, ridge.Nav.ClassAt(21, 25));
        Assert.Equal(NavGrid.Normal, ridge.Nav.TerrainCost(22, 23));

        // Trench: the banks beside the lowered line turn from soil to the slope class, its flat bottom stays soil.
        var plain = TerrainWorld((_, _) => 1000);
        SetSlopeClasses(plain);
        Assert.Equal(NavGrid.ClassSoil, plain.Nav.ClassAt(11, 13));
        var digger = plain.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(14, 8), stats: Builder);
        plain.Issue(new DigTrenchCommand(1, [digger.Id], (12, 10), (12, 16)));
        Run(plain, 1500);
        Assert.Equal(UnitOrder.Idle, digger.Order);
        Assert.Equal(NavGrid.ClassSlope, plain.Nav.ClassAt(11, 13));
        Assert.Equal(NavGrid.ClassSoil, plain.Nav.ClassAt(12, 13));
        Assert.Equal(NavGrid.ClassSoil, plain.Nav.ClassAt(9, 13)); // not beside the trench
    }
}
