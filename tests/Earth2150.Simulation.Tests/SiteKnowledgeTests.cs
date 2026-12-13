using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The placement previews' view of the map (<see cref="SiteKnowledge"/>, docs/roadmap/interface.md "Building placement"): the site
/// and line rules judge by what the player has seen, and by the map itself where everything is in sight.
/// </summary>
public class SiteKnowledgeTests
{
    private const int Me = 1, Enemy = 2, Size = 48;

    private static UnitStats Building(StructureStats structure, WorksKind works = WorksKind.None) =>
        new() { MaxHp = 1000, Cost = 100, BuildTicks = 20, Speed = Fix.Zero, Structure = structure, Works = works };

    private static readonly (int X, int Y)[] Square = [(0, 0), (1, 0), (0, 1), (1, 1)];
    private static readonly (int X, int Y)[] Tall = [(0, 0), (1, 0), (0, 1), (1, 1), (0, 2), (1, 2)];
    private static readonly UnitStats House = Building(new StructureStats { Footprint = FootprintShape.Single });
    private static readonly UnitStats Hall = Building(new StructureStats { Footprint = FootprintShape.FromNative(Square) });
    private static readonly UnitStats Factory = Building(new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.FromNative(Square), Exit = (2, 1) });
    private static readonly UnitStats Shipyard = Building(new StructureStats { Role = StructureRole.Factory, Shipyard = true, Footprint = FootprintShape.FromNative(Square), Exit = (2, 1) });
    private static readonly UnitStats Zone = Building(new StructureStats { Role = StructureRole.LandingZone, Landing = (1, 0) });
    private static readonly UnitStats Teleporter = Building(new StructureStats { Role = StructureRole.Teleporter, Footprint = FootprintShape.FromNative(Tall), Entry = (1, 1), Exit = (2, 1) });
    private static readonly UnitStats Entrance = Building(new StructureStats { Role = StructureRole.TunnelEntrance, Footprint = FootprintShape.Single, Exit = (1, 0) });
    private static readonly UnitStats Wall = Building(new StructureStats(), WorksKind.Wall);
    private static readonly UnitStats Piece = Building(new StructureStats(), WorksKind.Bridge);
    private static readonly UnitStats Tower = Building(new StructureStats(), WorksKind.LaserWall);
    private static readonly UnitStats Tank = new() { MaxHp = 200, Speed = Fix.Zero };
    private static readonly BridgePieces Pieces = new("BR1", "BR2", "BR4", "BR6", "BR7");
    private static readonly UnitStats Builder = new()
    {
        MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(4), Builder = new BuilderStats { Wall = "WALL", Bridge = Pieces },
    };

    /// <summary>48×48 cells, with a river at x 40..45; heights only with <paramref name="heights"/> (flat at 1000, the river's bed wet).</summary>
    private static SimWorld World(bool heights = false)
    {
        var nav = new NavGrid(Size, Size);
        for (var y = 0; y < Size; y++)
        {
            for (var x = 40; x <= 45; x++)
            {
                nav.SetWater(x, y, true);
                nav.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        var world = new SimWorld(nav, seed: 7)
        {
            StatsResolver = blueprint => blueprint switch { "WALL" => Wall, "TOWER" => Tower, "TANK" => Tank, "BUILDER" => Builder, _ when blueprint.StartsWith("BR", StringComparison.Ordinal) => Piece, _ => House },
        };
        if (heights)
        {
            var ground = new int[(Size + 1) * (Size + 1)];
            Array.Fill(ground, 1000);
            world.Heights = new TerrainHeights(Size + 1, Size + 1, ground);
        }

        return world;
    }

    private static void Look(SimWorld world, int x, int y, int radius, int ticks = 10) => world.ScriptShowArea(1 << Me, x, y, radius, ticks);

    /// <summary>An enemy builder at the river and its order for a bridge across it at y 20; money for that and more.</summary>
    private static void Bridge(SimWorld world)
    {
        world.SetMoney(Enemy, 100_000);
        var builder = world.SpawnUnit("BUILDER", Enemy, FixVec2.CellCenter(38, 20), stats: Builder);
        world.Issue(new BuildBridgeCommand(Enemy, [builder.Id], (39, 20), (46, 20), Wide: false));
    }

    private static void Step(SimWorld world, SiteKnowledge known, int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            known.Follow(world, Me);
        }
    }

    private static string? Site(SimWorld world, UnitStats stats, int x, int y, SiteKnowledge? known) =>
        world.SiteProblem(stats, SimWorld.FootprintOf(stats, (x, y), 0), 0, (x, y), known);

    private static string Line(WorksPlan plan) => string.Concat(plan.Pieces.Select(p => p.Valid ? '.' : 'X'));

    [Fact]
    public void A_building_put_up_out_of_sight_does_not_show_until_its_place_is_seen()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 8);
        Step(world, known, 30);
        Assert.True(world.IsExplored(Me, 20, 20));
        Assert.False(world.IsCellVisible(Me, 20, 20));

        var house = world.SpawnStructure("HOUSE", Enemy, (20, 20), 0, House, [(20, 20)]);
        Step(world, known, 10);
        Assert.Equal("site blocked", Site(world, House, 20, 20, null)); // the order's own rule
        Assert.Null(Site(world, House, 20, 20, known));
        Assert.False(world.SiteCellBlocked(House, 20, 20, known));
        Assert.Equal("..X..", Line(world.PlanWall(Me, (18, 20), (22, 20), "WALL")));
        Assert.Equal(".....", Line(world.PlanWall(Me, (18, 20), (22, 20), "WALL", known)));

        // Seen, it stays known out of sight, and as it was when it goes.
        Look(world, 20, 20, 3);
        Step(world, known, 30);
        Assert.Equal("site blocked", Site(world, House, 20, 20, known));
        Assert.True(world.SiteCellBlocked(House, 20, 20, known));
        world.ScriptRemoveUnit(house.Id);
        Step(world, known, 10);
        Assert.Null(Site(world, House, 20, 20, null));
        Assert.Equal("site blocked", Site(world, House, 20, 20, known));
        Assert.Equal("..X..", Line(world.PlanWall(Me, (18, 20), (22, 20), "WALL", known)));

        Look(world, 20, 20, 3);
        Step(world, known, 10);
        Assert.Null(Site(world, House, 20, 20, known));
        Assert.Equal(0, known.BuildingCount);
    }

    [Fact]
    public void Land_never_explored_takes_nothing()
    {
        var world = World(heights: true);
        var known = new SiteKnowledge();
        Look(world, 20, 20, 6);
        Step(world, known, 10);
        Assert.Null(Site(world, Hall, 8, 8, null));
        Assert.Equal("unexplored", Site(world, Hall, 8, 8, known));
        Assert.True(world.SiteCellBlocked(Hall, 8, 8, known));
        Assert.Equal("unexplored", Site(world, Hall, 26, 20, known)); // its second column lies in the mist
        Assert.Null(Site(world, Hall, 20, 20, known));
        Assert.Equal("site blocked", world.SiteProblem(House, [(-1, 4)], known: known)); // off the map is no land

        Assert.Equal("unexplored", world.PlanWall(Me, (4, 8), (8, 8), "WALL", known).Problem);
        Assert.Equal("...XX", Line(world.PlanWall(Me, (24, 20), (28, 20), "WALL", known)));
        Assert.Null(world.PlanWall(Me, (24, 20), (28, 20), "WALL", known).Problem);
        Assert.Equal("unexplored", world.PlanFlatten(Me, (8, 8), (10, 10), known).Problem);
        Assert.Equal("unexplored", world.PlanTrench(Me, (8, 8), (12, 8), known).Problem);
        Assert.Equal("unexplored", world.PlanBridge(Me, (39, 8), (46, 8), Pieces, wide: false, known).Problem);
        Assert.Null(world.PlanBridge(Me, (39, 8), (46, 8), Pieces, wide: false).Problem);
    }

    [Fact]
    public void A_unit_counts_only_while_the_player_sees_it()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 5);
        Step(world, known, 30);
        world.SpawnUnit("TANK", Enemy, FixVec2.CellCenter(20, 20), stats: Tank);
        Step(world, known, 2);
        Assert.Equal("site blocked", Site(world, House, 20, 20, null));
        Assert.Null(Site(world, House, 20, 20, known));
        Look(world, 20, 20, 5);
        Step(world, known, 8);
        Assert.Equal("site blocked", Site(world, House, 20, 20, known));
        Step(world, known, 30);
        Assert.Null(Site(world, House, 20, 20, known)); // out of sight again: units are not remembered
    }

    [Fact]
    public void Walls_bridges_beams_and_a_buildings_access_stay_as_last_seen()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 30, 24, 40);
        Step(world, known, 30);

        world.Issue(new BuildWallCommand(Enemy, [], (10, 10), (12, 10), "WALL"));
        world.Issue(new BuildWallCommand(Enemy, [], (10, 14), (14, 14), "TOWER"));
        Bridge(world);
        var zone = world.SpawnStructure("ZONE", Enemy, (20, 30), 0, Zone);
        Step(world, known, 400);
        Assert.Contains(world.LaserLinks, l => l.Active);
        Assert.True(world.Nav.IsDeck(42, 20));

        Assert.Equal("XXX", Line(world.PlanWall(Me, (10, 10), (12, 10), "WALL")));
        Assert.Equal("...", Line(world.PlanWall(Me, (10, 10), (12, 10), "WALL", known)));
        Assert.Equal("site blocked", Site(world, House, 12, 14, null)); // under the beam
        Assert.Null(Site(world, House, 12, 14, known));
        Assert.Equal("site blocked", world.PlanBridge(Me, (42, 16), (42, 24), Pieces, wide: false).Problem);
        Assert.True(world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false, known).CanBuild);
        Assert.Equal("keep a building's access clear", Site(world, House, 21, 30, null));
        Assert.Null(Site(world, House, 21, 30, known));

        // One look at it all, then everything is torn down out of sight: the previews keep what was seen.
        Look(world, 30, 24, 40);
        Step(world, known, 30);
        foreach (var unit in world.Units.Where(u => u.Owner == Enemy).ToList())
            world.ScriptKillUnit(unit.Id);
        Step(world, known, 10);
        Assert.Empty(world.Units);
        Assert.False(world.Nav.IsDeck(42, 20));
        Assert.Null(Site(world, House, 12, 14, null));
        Assert.Equal("XXX", Line(world.PlanWall(Me, (10, 10), (12, 10), "WALL", known)));
        Assert.Equal("site blocked", Site(world, House, 12, 14, known));
        Assert.Equal("site blocked", world.PlanBridge(Me, (39, 20), (46, 20), Pieces, wide: false, known).Problem);
        Assert.Equal("keep a building's access clear", Site(world, House, zone.Position.Cell.X + 1, 30, known));

        Look(world, 30, 24, 40);
        Step(world, known, 10);
        AssertAsTheMap(world, known);
        Assert.Equal(0, known.BuildingCount);
    }

    [Fact]
    public void A_wall_joins_only_the_walls_the_player_knows_of()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 12, 10, 8);
        Step(world, known, 30);
        world.SetMoney(Enemy, 10_000);
        world.Issue(new BuildWallCommand(Enemy, [], (10, 10), (12, 10), "WALL"));
        Step(world, known, 100);
        Assert.True(world.WallStandsAt(12, 10, "WALL", null));
        Assert.False(world.WallStandsAt(12, 10, "TOWER", null));
        Assert.False(world.WallStandsAt(12, 10, "WALL", known));
        Look(world, 12, 10, 8);
        Step(world, known, 30);
        Assert.True(world.WallStandsAt(12, 10, "WALL", known));
        Assert.False(world.WallStandsAt(12, 10, "TOWER", known));
        foreach (var unit in world.Units.ToList())
            world.ScriptKillUnit(unit.Id);
        Step(world, known, 10);
        Assert.False(world.WallStandsAt(12, 10, "WALL", null));
        Assert.True(world.WallStandsAt(12, 10, "WALL", known));
    }

    [Fact]
    public void A_building_under_the_radar_goes_at_once_when_it_is_destroyed()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 24, 24, 48);
        Step(world, known, 30);
        world.SpawnUnit("RADAR", Me, FixVec2.CellCenter(10, 20), stats: new UnitStats
        {
            MaxHp = 100, Speed = Fix.Zero, SightRadius = 2, Sensor = new SensorStats(15, 0, 0),
        });
        var house = world.SpawnStructure("HOUSE", Enemy, (20, 20), 0, House, [(20, 20)]);
        Step(world, known, 40);
        Assert.False(world.IsCellVisible(Me, 20, 20));
        Assert.True(world.IsVisibleTo(Me, house));
        Assert.Equal("site blocked", Site(world, House, 20, 20, known));
        world.ScriptRemoveUnit(house.Id);
        Step(world, known, 1);
        Assert.Null(Site(world, House, 20, 20, known)); // its model is gone from the screen as well
    }

    [Fact]
    public void A_trench_only_ordered_counts_when_the_order_is_the_players_own()
    {
        var world = World(heights: true);
        var known = new SiteKnowledge();
        Look(world, 24, 24, 48);
        Step(world, known, 30);
        world.SpawnUnit("BUILDER", Me, FixVec2.CellCenter(4, 4), stats: Builder);
        var enemy = world.SpawnUnit("BUILDER", Enemy, FixVec2.CellCenter(4, 40), stats: Builder);
        world.Issue(new DigTrenchCommand(Me, [world.Units[0].Id], (25, 10), (28, 10)));
        world.Issue(new DigTrenchCommand(Enemy, [enemy.Id], (25, 34), (28, 34)));
        Step(world, known, 2);
        Assert.Equal("XXXX", Line(world.PlanTrench(Me, (25, 10), (28, 10), known)));
        Assert.Equal("XXXX", Line(world.PlanTrench(Me, (25, 34), (28, 34))));
        Assert.Equal("....", Line(world.PlanTrench(Me, (25, 34), (28, 34), known)));

        // The own order dropped out of sight gives its cells back.
        world.Issue(new StopCommand(Me, [world.Units[0].Id]));
        Step(world, known, 3);
        Assert.Equal("....", Line(world.PlanTrench(Me, (25, 10), (28, 10))));
        Assert.Equal("....", Line(world.PlanTrench(Me, (25, 10), (28, 10), known)));
    }

    [Fact]
    public void Below_a_tunnel_entrance_the_player_knows_only_what_it_saw()
    {
        var world = World();
        world.SetUnderground(new NavGrid(Size, Size));
        var known = new SiteKnowledge();
        Look(world, 24, 24, 48);
        Step(world, known, 30);
        var below = world.SpawnStructure("HOUSE", Enemy, (20, 20), 0, House, [(20, 20)], layer: SimWorld.UndergroundLayer);
        Step(world, known, 10);
        Assert.NotNull(Site(world, Entrance, 20, 20, null));
        Assert.Null(Site(world, Entrance, 20, 20, known));
        world.ScriptShowArea(1 << Me, 20, 20, 3, 10, SimWorld.UndergroundLayer);
        Step(world, known, 30);
        Assert.Equal(Site(world, Entrance, 20, 20, null), Site(world, Entrance, 20, 20, known));
        world.ScriptRemoveUnit(below.Id);
        Step(world, known, 10);
        Assert.Null(Site(world, Entrance, 20, 20, null));
        Assert.NotNull(Site(world, Entrance, 20, 20, known));
    }

    [Fact]
    public void A_building_that_changes_hands_is_known_once()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 8, 200);
        var hall = world.SpawnStructure("HALL", Enemy, (20, 20), 0, Hall);
        Step(world, known, 10);
        Assert.Equal(1, known.BuildingCount);
        world.ScriptRemoveUnit(hall.Id);
        world.SpawnStructure("HALL", 3, (20, 20), 0, Hall);
        Step(world, known, 10);
        Assert.Equal(1, known.BuildingCount);
        AssertAsTheMap(world, known, explored: false);
    }

    [Fact]
    public void Where_everything_is_in_sight_the_previews_give_the_orders_answers()
    {
        var random = new Random(150);
        UnitStats[] kinds = [House, Hall, Factory, Shipyard, Zone, Teleporter, Entrance];
        for (var round = 0; round < 6; round++)
        {
            var world = World(heights: round % 2 == 1);
            var known = new SiteKnowledge();
            for (var i = 0; i < 14; i++)
            {
                var stats = kinds[random.Next(kinds.Length)];
                int x = random.Next(4, 42), y = random.Next(4, 42);
                if (Site(world, stats, x, y, null) == null)
                    world.SpawnStructure("HALL", random.Next(1, 4), (x, y), 0, stats);
            }

            world.Issue(new BuildWallCommand(Enemy, [], (5, 5), (15, 5), "WALL"));
            world.Issue(new BuildWallCommand(Enemy, [], (6, 33), (16, 33), "TOWER"));
            Bridge(world);
            for (var i = 0; i < 20; i++)
                world.SpawnUnit("TANK", random.Next(1, 4), FixVec2.CellCenter(random.Next(2, 39), random.Next(2, 46)), stats: Tank);

            // Followed from the start in sight, and begun late over a world already built (a copy begun then must split what stands).
            Look(world, 24, 24, 48, 800);
            Step(world, known, 400);
            AssertAsTheMap(world, known);
            var late = new SiteKnowledge();
            late.Follow(world, Me);
            AssertAsTheMap(world, late);

            // Some of it destroyed in sight.
            foreach (var unit in world.Units.Where(_ => random.Next(3) == 0).ToList())
                world.ScriptKillUnit(unit.Id);
            world.Step();
            known.Follow(world, Me);
            AssertAsTheMap(world, known);
        }
    }

    [Fact]
    public void Following_and_asking_changes_no_state_and_allocates_nothing_while_nothing_changes()
    {
        var world = World(heights: true);
        var twin = World(heights: true);
        var known = new SiteKnowledge();
        foreach (var w in new[] { world, twin })
        {
            w.SpawnStructure("HALL", Enemy, (20, 20), 0, Factory);
            w.SpawnUnit("TANK", Enemy, FixVec2.CellCenter(25, 25), stats: Tank);
            Look(w, 24, 24, 30, 400);
        }

        var footprint = SimWorld.FootprintOf(Factory, (28, 28), 0);
        for (var i = 0; i < 40; i++)
        {
            world.Step();
            twin.Step();
            known.Follow(world, Me);
            world.SiteProblem(Factory, footprint, 0, (28, 28), known);
            world.PlanWall(Me, (18, 20), (24, 20), "WALL", known);
        }

        Assert.Equal(twin.StateHash(), world.StateHash());
        world.SiteProblem(Factory, footprint, 0, (28, 28), known);
        long allocated = 0;
        for (var i = 0; i < 40; i++)
        {
            world.Step();
            var before = GC.GetAllocatedBytesForCurrentThread();
            known.Follow(world, Me); // the tick, and every few ticks the vision, changed: the cells in sight are copied again
            world.SiteProblem(Factory, footprint, 0, (28, 28), known);
            world.SiteCellBlocked(Factory, 28, 28, known);
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Another_player_or_world_starts_over_and_nobody_is_followed_after_forget()
    {
        var world = World();
        var known = new SiteKnowledge();
        Look(world, 20, 20, 8);
        world.SpawnStructure("HALL", Enemy, (20, 20), 0, Hall);
        Step(world, known, 30);
        Assert.Equal(1, known.BuildingCount);
        known.Follow(world, 3);
        Assert.Equal((3, 0), (known.Player, known.BuildingCount));
        Assert.Equal("unexplored", Site(world, House, 20, 20, known));
        known.Follow(world, Enemy);
        Assert.Equal(1, known.BuildingCount);
        known.Follow(World(), Enemy);
        Assert.Equal(0, known.BuildingCount);
        known.Forget();
        Assert.Equal(-1, known.Player);
        known.Follow(world, 99);
        Assert.Equal(-1, known.Player);
    }

    /// <summary>Every site and line of the map judged by the player's knowledge as by the map itself.</summary>
    private static void AssertAsTheMap(SimWorld world, SiteKnowledge known, bool explored = true)
    {
        UnitStats[] kinds = [House, Hall, Factory, Shipyard, Zone, Teleporter, Entrance];
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (!world.IsCellVisible(Me, x, y) && !explored)
                    continue;
                foreach (var stats in kinds)
                {
                    var footprint = SimWorld.FootprintOf(stats, (x, y), 0);
                    if (!explored && footprint.Any(c => !world.IsCellVisible(Me, c.X, c.Y)))
                        continue;
                    Assert.Equal(world.SiteProblem(stats, footprint, 0, (x, y)), world.SiteProblem(stats, footprint, 0, (x, y), known));
                    Assert.Equal(world.SiteCellBlocked(stats, x, y), world.SiteCellBlocked(stats, x, y, known));
                }

                if (!explored)
                    continue;
                Assert.Equal(Line(world.PlanWall(Me, (x, y), (x, y), "WALL")), Line(world.PlanWall(Me, (x, y), (x, y), "WALL", known)));
                Assert.Equal(Line(world.PlanBridge(Me, (x, y), (x + 3, y), Pieces, false)), Line(world.PlanBridge(Me, (x, y), (x + 3, y), Pieces, false, known)));
                Assert.Equal(Line(world.PlanFlatten(Me, (x, y), (x + 1, y + 1))), Line(world.PlanFlatten(Me, (x, y), (x + 1, y + 1), known)));
                Assert.Equal(Line(world.PlanTrench(Me, (x, y), (x + 1, y))), Line(world.PlanTrench(Me, (x, y), (x + 1, y), known)));
            }
        }
    }
}
