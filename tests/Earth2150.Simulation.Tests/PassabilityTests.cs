using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The original's passability (issue #108; docs/roadmap/simulation.md "Passability"): every limit just below and just above it, on a level
/// that loads and after work on the ground; bridges, pockets, the closed border, aircraft at it, and what a snapshot carries.
/// </summary>
public class PassabilityTests
{
    private const int Size = 48, Vertices = Size + 1, Ground = 1000;

    private static readonly BridgePieces Pieces = new("BR1", "BR2", "BR4", "BR6", "BR7");
    private static readonly UnitStats Builder = new()
    {
        MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(4), Builder = new BuilderStats { Wall = "WALL", Bridge = Pieces, FlattenTicks = 5, TrenchTicks = 5 },
    };
    private static readonly UnitStats Hall = new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 36, Speed = Fix.Zero, Structure = new StructureStats { Footprint = FootprintShape.Rect(2, 2) },
    };
    private static readonly UnitStats BridgePiece = new() { MaxHp = 100, Cost = 10, BuildTicks = 5, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.Bridge };
    private static readonly UnitStats Wall = new() { MaxHp = 300, Cost = 10, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.Wall };
    private static readonly UnitStats Tank = new() { MaxHp = 200, Speed = Fix.FromInt(4) };
    private static readonly UnitStats Hovercraft = new() { MaxHp = 200, Speed = Fix.FromInt(4), Movement = MovementClass.Hover };

    private static readonly UnitStats Carrier = new() { MaxHp = 600, Movement = MovementClass.Air, VehicleSpeed = 5, Speed = Fix.Zero };
    private static readonly UnitStats Delivered = new()
    {
        MaxHp = 600, Cost = 100, BuildTicks = 500, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Single, DeliveredBy = "LCUBU", BodyHeight = 256 },
    };

    private static UnitStats Aircraft(int range = 5) => new()
    {
        MaxHp = 200, Speed = Fix.FromInt(4), Movement = MovementClass.Air,
        Weapons = [new WeaponStats { Id = "GUN", Range = Fix.FromInt(range), Damage = 1, ShootDelay = 5, AmmoType = SimWorld.ArtilleryAmmoType }],
    };

    private static TerrainHeights Terrain(Func<int, int, int> height, Func<int, int, int>? water = null, Func<int, int, byte>? material = null,
        int margin = TerrainHeights.NoMargin, bool lava = false)
    {
        var heights = new int[Vertices * Vertices];
        var levels = new int[heights.Length];
        var materials = new byte[heights.Length];
        for (var i = 0; i < heights.Length; i++)
        {
            int x = i % Vertices, y = i / Vertices;
            heights[i] = height(x, y);
            levels[i] = water?.Invoke(x, y) ?? 0;
            materials[i] = material?.Invoke(x, y) ?? 0;
        }

        return new TerrainHeights(Vertices, Vertices, heights, levels, materials, margin, lava);
    }

    /// <summary>A world on a terrain, baked as the level loader does.</summary>
    private static SimWorld World(TerrainHeights terrain)
    {
        var world = new SimWorld(TerrainBake.CreateGrid(terrain), seed: 7)
        {
            Heights = terrain,
            StatsResolver = blueprint => blueprint switch
            {
                "HALL" => Hall,
                "BUILDER" => Builder,
                "WALL" => Wall,
                "LCTALL" => Delivered,
                "LCUBU" => Carrier,
                _ when blueprint.StartsWith("BR", StringComparison.Ordinal) => BridgePiece,
                _ => Tank,
            },
        };
        world.SetMoney(1, 100_000);
        return world;
    }

    private static TerrainHeights HeightsOf(SimWorld world) => world.Heights ?? throw new InvalidOperationException("The test factory always gives a world heights.");

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    private static Unit Spawn(SimWorld world, string type, int x, int y, UnitStats stats, int player = 1) =>
        world.SpawnUnit(type, player, FixVec2.CellCenter(x, y), stats: stats);

    private static List<(int X, int Y)> Cells(int x, int y) => [(x, y), (x + 1, y), (x, y + 1), (x + 1, y + 1)];

    /// <summary>The surface as it stands is what a bake of the whole map gives now (cost, class, water, steps of every cell).</summary>
    private static void AssertLikeAWholeBake(SimWorld world)
    {
        var whole = TerrainBake.CreateGrid(HeightsOf(world));
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
                Assert.Equal((x, y, State(whole, x, y)), (x, y, State(world.Nav, x, y)));
        }
    }

    private static (int Cost, int Class, bool Water, bool Submerged, int Steps) State(NavGrid nav, int x, int y) =>
        (nav.GroundCostAt(x, y), nav.GroundClassAt(x, y), nav.IsWater(x, y), nav.IsSubmerged(x, y), nav.GroundStepsAt(x, y));

    private static void Finish(SimWorld world)
    {
        for (var i = 0; i < 2000 && (i == 0 || world.TerraformJobs.Any()); i++)
            world.Step();
        Assert.Empty(world.TerraformJobs);
    }

    // ---------------------------------------------------------------- limits, at load and after work on the ground

    /// <summary>Ground whose vertices (20..21, 20..21) lie at <see cref="Ground"/>: the corners of the cell the jobs work on; and what it must give.</summary>
    private sealed record LimitCase(Func<int, int, int> Height, Func<NavGrid, bool> Verdict, bool Open, Func<int, int, int>? Water = null);

    private static Func<int, int, int> At(params (int X, int Y, int Rise)[] raised) => (x, y) => Ground + raised.FirstOrDefault(r => r.X == x && r.Y == y).Rise;

    private static bool Cell(NavGrid nav) => nav.IsPassable(21, 20, MovementClass.Ground);

    /// <summary>A step both ways, by the units' rule; both its cells must be open, so that only the step can close it.</summary>
    private static Func<NavGrid, bool> Step(int x, int y, int dx, int dy) => nav =>
    {
        Assert.True(nav.IsPassable(x, y) && nav.IsPassable(x + dx, y + dy));
        var open = SimWorld.CanStepTo(nav, MovementClass.Ground, (x, y), x + dx, y + dy);
        Assert.Equal(open, SimWorld.CanStepTo(nav, MovementClass.Ground, (x + dx, y + dy), x, y));
        return open;
    };

    private static readonly Dictionary<string, LimitCase> Limits = new()
    {
        ["spread 179"] = new((x, _) => x >= 22 ? Ground + 179 : Ground, Cell, true),
        ["spread 180"] = new((x, _) => x >= 22 ? Ground + 180 : Ground, Cell, false),
        ["twist -160"] = new(At((22, 20, 162), (22, 21, 2)), Cell, true),
        ["twist -161"] = new(At((22, 20, 162), (22, 21, 1)), Cell, false),
        ["twist of one corner by 161 rounds to 160"] = new(At((22, 20, 161)), Cell, true),
        ["twist over the other diagonal -160"] = new(At((22, 21, 162), (22, 20, 2)), Cell, true),
        ["twist over the other diagonal -161"] = new(At((22, 21, 162), (22, 20, 1)), Cell, false),
        ["bank spread 179"] = new((x, _) => x == 22 ? Ground - 179 : Ground, Cell, true, (x, _) => x == 22 ? Ground - 1 : 0),
        ["bank spread 180"] = new((x, _) => x == 22 ? Ground - 180 : Ground, Cell, false, (x, _) => x == 22 ? Ground - 1 : 0),
        ["bend west 160"] = new((x, _) => x >= 23 ? Ground + 160 : Ground, Step(22, 20, -1, 0), true),
        ["bend west 161"] = new((x, _) => x >= 23 ? Ground + 161 : Ground, Step(22, 20, -1, 0), false),
        ["bend west downhill 160"] = new((x, _) => x >= 23 ? Ground - 160 : Ground, Step(22, 20, -1, 0), true),
        ["bend west downhill 161"] = new((x, _) => x >= 23 ? Ground - 161 : Ground, Step(22, 20, -1, 0), false),
        ["bend east 160"] = new((x, _) => x <= 18 ? Ground + 160 : Ground, Step(18, 20, 1, 0), true),
        ["bend east 161"] = new((x, _) => x <= 18 ? Ground + 161 : Ground, Step(18, 20, 1, 0), false),
        ["bend north 160"] = new((_, y) => y >= 23 ? Ground + 160 : Ground, Step(20, 22, 0, -1), true),
        ["bend north 161"] = new((_, y) => y >= 23 ? Ground + 161 : Ground, Step(20, 22, 0, -1), false),
        ["bend north-west 160"] = new(At((23, 23, 160)), Step(22, 22, -1, -1), true),
        ["bend north-west 161"] = new(At((23, 23, 161)), Step(22, 22, -1, -1), false),
        ["bend north-east 160"] = new(At((18, 23, 160)), Step(18, 22, 1, -1), true),
        ["bend north-east 161"] = new(At((18, 23, 161)), Step(18, 22, 1, -1), false),
        // Half of a constant ramp: rises, but no bend.
        ["ramp of 179 a cell"] = new((x, _) => Ground + 179 * System.Math.Clamp(x - 21, 0, 4), Step(24, 20, -1, 0), true),
    };

    public static TheoryData<string> LimitNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Limits.Keys)
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(LimitNames))]
    public void A_limit_holds_when_the_level_loads(string name)
    {
        var limit = Limits[name];
        Assert.Equal(limit.Open, limit.Verdict(TerrainBake.CreateGrid(Terrain(limit.Height, limit.Water))));
    }

    [Theory]
    [MemberData(nameof(LimitNames))]
    public void The_same_limit_holds_after_levelling_and_after_a_trench(string name)
    {
        var limit = Limits[name];
        foreach (var trench in new[] { false, true })
        {
            // The corners of cell (20, 20) before the work: 20 up and down (their mean is the level) or the trench's depth higher.
            var world = World(Terrain((x, y) => limit.Height(x, y) + (x is 20 or 21 && y is 20 or 21 ? trench ? SimWorld.TrenchDepth : x == y ? 20 : -20 : 0), limit.Water));
            Assert.NotEqual(Ground, HeightsOf(world)[21, 20]);
            var builder = Spawn(world, "BUILDER", 18, 20, Builder);
            world.Issue(trench ? new DigTrenchCommand(1, [builder.Id], (20, 20), (20, 20)) : new FlattenCommand(1, [builder.Id], (20, 20), (20, 20)));
            Finish(world);
            Assert.All(new[] { (20, 20), (21, 20), (20, 21), (21, 21) }, v => Assert.Equal(Ground, HeightsOf(world)[v.Item1, v.Item2])); // the work was done
            Assert.Equal(limit.Open, limit.Verdict(world.Nav));
            AssertLikeAWholeBake(world);
        }
    }

    [Fact]
    public void A_wider_area_levelled_on_rough_ground_leaves_what_a_whole_bake_gives()
    {
        var random = new Random(4);
        var rough = Enumerable.Range(0, Vertices * Vertices).Select(_ => Ground + random.Next(140)).ToArray();
        var world = World(Terrain((x, y) => rough[y * Vertices + x]));
        var builder = Spawn(world, "BUILDER", 17, 20, Builder);
        var before = HeightsOf(world).Revision;
        world.Issue(new FlattenCommand(1, [builder.Id], (18, 18), (22, 22)));
        Finish(world);
        Assert.NotEqual(before, HeightsOf(world).Revision);
        AssertLikeAWholeBake(world);
    }

    // ---------------------------------------------------------------- rock, water, lava, the border

    [Fact]
    public void Four_corners_of_cliff_rock_close_a_cell_and_three_do_not()
    {
        var four = TerrainBake.CreateGrid(Terrain((_, _) => Ground, material: (x, y) => x is 20 or 21 && y is 20 or 21 ? TerrainHeights.MaterialRock : (byte)0));
        var three = TerrainBake.CreateGrid(Terrain((_, _) => Ground, material: (x, y) => x is 20 or 21 && y is 20 or 21 && (x, y) != (21, 21) ? TerrainHeights.MaterialRock : (byte)0));
        Assert.False(four.IsPassable(20, 20));
        Assert.True(three.IsPassable(20, 20));
        // Terrain does not close the diagonals past it; the same corner of a grid without terrain steps (the tunnels) is closed.
        Assert.True(SimWorld.CanStepTo(four, MovementClass.Ground, (19, 20), 20, 19));
        var tunnels = new NavGrid(Size, Size);
        tunnels.SetTerrainCost(20, 20, NavGrid.Blocked);
        Assert.False(SimWorld.CanStepTo(tunnels, MovementClass.Ground, (19, 20), 20, 19));
        Assert.Equal((20, 19), Assert.Single(new Pathfinder(four).FindPath((19, 20), (20, 19))));
        Assert.Equal(2, new Pathfinder(tunnels).FindPath((19, 20), (20, 19)).Count);
    }

    [Theory]
    // The most frequent material of the four corners decides; two against two others go to the runner-up (0x6ABBD0): the lower number of the
    // two when it is at most 2, else the higher.
    [InlineData(0, 0, 0, 0, false)]
    [InlineData(3, 3, 3, 3, false)]
    [InlineData(5, 5, 5, 5, true)]
    [InlineData(6, 6, 6, 6, true)]
    [InlineData(5, 5, 5, 0, true)]
    [InlineData(0, 0, 0, 5, false)]
    [InlineData(5, 5, 6, 0, true)]
    [InlineData(5, 5, 0, 0, false)] // a tie between sand and soil: the soil's lower number wins
    [InlineData(5, 5, 2, 2, false)] // the runner-up's number 2 is still "at most 2"
    [InlineData(5, 5, 3, 3, true)] // 3 is not: the higher number, the sand, wins
    [InlineData(6, 6, 4, 4, true)]
    [InlineData(5, 5, 1, 2, false)] // two soils and a sand pair: the last of the others, 2
    [InlineData(6, 6, 1, 2, false)]
    [InlineData(6, 6, 3, 4, true)]
    [InlineData(3, 4, 5, 6, false)] // four different ones: the lowest number, no runner-up
    public void A_cell_is_sand_by_the_most_frequent_material_of_its_corners_and_a_tie_goes_to_the_runner_up(int a, int b, int c, int d, bool sand)
    {
        byte Material(int x, int y) => (x, y) switch { (20, 20) => (byte)a, (21, 20) => (byte)b, (20, 21) => (byte)c, (21, 21) => (byte)d, _ => (byte)0 };
        var nav = TerrainBake.CreateGrid(Terrain((_, _) => Ground, material: Material));
        Assert.Equal(sand ? NavGrid.ClassSand : NavGrid.ClassSoil, nav.ClassAt(20, 20));
        Assert.Equal(NavGrid.ClassSoil, nav.ClassAt(10, 10)); // the rest of the map is soil
    }

    [Fact]
    public void A_wholly_submerged_cell_is_deep_water_from_a_depth_of_one_cell_at_its_shallowest_corner()
    {
        // The lake's bed lies at the depth given, the vertex (22, 22) at its own.
        NavGrid Sea(int depth, int corner) => TerrainBake.CreateGrid(Terrain((x, y) => !InLake(x, y) ? Ground : (x, y) == (22, 22) ? Ground - 1 - corner : Ground - 1 - depth,
            (x, y) => InLake(x, y) ? Ground - 1 : 0));
        Assert.Equal(NavGrid.ClassDeepWater, Sea(256, 256).ClassAt(21, 21));
        Assert.Equal(NavGrid.ClassWater, Sea(255, 255).ClassAt(21, 21));
        var mixed = Sea(256, 99);
        Assert.Equal(NavGrid.ClassWater, mixed.ClassAt(21, 21)); // one corner above a cell deep
        Assert.Equal(NavGrid.ClassDeepWater, mixed.ClassAt(20, 20)); // none of its corners is
        Assert.True(mixed.IsSubmerged(21, 21) && mixed.IsSubmerged(20, 20));
    }

    [Fact]
    public void Sand_that_is_levelled_turns_to_soil_with_the_speeds_of_soil()
    {
        var world = World(Terrain((_, _) => Ground, material: (_, _) => 5));
        Assert.Equal(NavGrid.ClassSand, world.Nav.ClassAt(20, 20));
        var builder = Spawn(world, "BUILDER", 18, 20, Builder);
        world.Issue(new FlattenCommand(1, [builder.Id], (20, 20), (20, 20)));
        Finish(world);
        Assert.Equal(Ground, HeightsOf(world)[21, 21]); // no height moved: the paint alone changed the class
        Assert.Equal(NavGrid.ClassSoil, world.Nav.ClassAt(20, 20));
        Assert.NotEqual(NavGrid.DelayFieldOf(NavGrid.ClassSand), NavGrid.DelayFieldOf(world.Nav.ClassAt(20, 20)));
        Assert.Equal(NavGrid.ClassSand, world.Nav.ClassAt(30, 30)); // the sand elsewhere is left
        AssertLikeAWholeBake(world);
    }

    /// <summary>A lake on the vertices 20..23 of both axes, its bed <paramref name="bed"/> lower than the ground: cells 19 and 23 are banks, 20 to 22 submerged.</summary>
    private static TerrainHeights Lake(int bed, bool lava = false, int extra = 0) =>
        Terrain((x, y) => InLake(x, y) ? Ground - bed - (x == 21 && y == 21 ? extra : 0) : Ground, (x, y) => InLake(x, y) ? Ground - 1 : 0, lava: lava);

    private static bool InLake(int x, int y) => x is >= 20 and <= 23 && y is >= 20 and <= 23;

    [Fact]
    public void Vehicles_drive_on_banks_hover_units_also_on_submerged_cells_and_ships_only_there()
    {
        // The middle of the bed is far steeper than dry land may be: under water that closes nothing.
        var nav = TerrainBake.CreateGrid(Lake(100, extra: 700));
        (bool, bool, bool) Who(int x, int y) => (nav.IsPassable(x, y, MovementClass.Ground), nav.IsPassable(x, y, MovementClass.Hover), nav.IsPassable(x, y, MovementClass.Naval));
        Assert.Equal((true, true, false), Who(18, 21)); // land
        Assert.Equal((true, true, false), Who(19, 21)); // bank: two corners wet
        Assert.Equal((true, true, false), Who(19, 19)); // bank: one corner wet
        Assert.Equal((false, true, true), Who(20, 21)); // submerged
        Assert.Equal(NavGrid.ClassBank, nav.ClassAt(19, 21));
        Assert.True(nav.IsWater(19, 21) && !nav.IsSubmerged(19, 21) && nav.IsSubmerged(20, 21));
        Assert.True(SimWorld.CanStepTo(nav, MovementClass.Naval, (20, 20), 21, 21)); // over the hole in the bed
        // Ships need no depth: a lake of 9 raw units (a quarter of a cell is 64) and one of a single unit carry them as the deepest does.
        foreach (var depth in new[] { 10, 2 })
        {
            var shallow = TerrainBake.CreateGrid(Lake(depth));
            Assert.True(shallow.IsSubmerged(21, 21) && shallow.IsPassable(21, 21, MovementClass.Naval) && shallow.IsPassable(20, 20, MovementClass.Naval));
            Assert.True(SimWorld.CanStepTo(shallow, MovementClass.Naval, (20, 20), 21, 21));
        }
    }

    [Fact]
    public void Nothing_crosses_lava_or_its_banks()
    {
        var nav = TerrainBake.CreateGrid(Lake(50, lava: true));
        var water = TerrainBake.CreateGrid(Lake(50));
        Assert.True(water.IsPassable(19, 21, MovementClass.Ground) && water.IsPassable(19, 21, MovementClass.Hover)); // the same lake with water
        Assert.True(SimWorld.CanStepTo(water, MovementClass.Hover, (21, 21), 20, 21));
        Assert.False(nav.IsPassable(19, 21, MovementClass.Ground) || nav.IsPassable(19, 21, MovementClass.Hover));
        Assert.False(SimWorld.CanStepTo(nav, MovementClass.Hover, (21, 21), 20, 21));
        Assert.True(nav.IsPassable(18, 21));
        // Nor does anything stand on the lava itself: a wholly submerged cell is open to hover units and ships with water, closed with lava.
        Assert.True(water.IsPassable(21, 21, MovementClass.Hover) && water.IsPassable(21, 21, MovementClass.Naval));
        Assert.False(nav.IsPassable(21, 21, MovementClass.Ground) || nav.IsPassable(21, 21, MovementClass.Hover) || nav.IsPassable(21, 21, MovementClass.Naval));
        Assert.True(nav.IsWater(21, 21)); // still liquid: a bridge may cross it (PlanBridge)
    }

    [Theory]
    [InlineData(0, -1)]
    [InlineData(-1, 0)]
    [InlineData(-1, -1)]
    [InlineData(1, -1)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(-1, 1)]
    public void The_step_from_a_submerged_cell_to_a_bank_is_free_where_the_submerged_cell_holds_it_and_bends_where_the_bank_does(int dx, int dy)
    {
        // One submerged cell (24, 24) in dry land: every neighbour is a bank. Its far side, away from the neighbour, lies deep.
        NavGrid Pool(int far)
        {
            bool Wet(int x, int y) => x is 24 or 25 && y is 24 or 25;
            bool Far(int x, int y) => (dx == 0 || x == (dx > 0 ? 24 : 25)) && (dy == 0 || y == (dy > 0 ? 24 : 25));
            return TerrainBake.CreateGrid(Terrain((x, y) => !Wet(x, y) ? Ground : Far(x, y) ? Ground - far : Ground - 50, (x, y) => Wet(x, y) ? Ground - 10 : 0));
        }

        (int X, int Y) bank = (24 + dx, 24 + dy);
        NavGrid gentle = Pool(50), deep = Pool(500);
        foreach (var nav in new[] { gentle, deep })
            Assert.True(nav.IsSubmerged(24, 24) && nav.IsBank(bank.X, bank.Y) && nav.IsPassable(bank.X, bank.Y, MovementClass.Hover));
        Assert.True(SimWorld.CanStepTo(gentle, MovementClass.Hover, (24, 24), bank.X, bank.Y));
        // The northern cell of a pair (the western one of a west-east pair) does not hold the step.
        var submergedHolds = dy < 0 || (dy == 0 && dx < 0);
        Assert.Equal(submergedHolds, SimWorld.CanStepTo(deep, MovementClass.Hover, (24, 24), bank.X, bank.Y));
        Assert.Equal(submergedHolds, SimWorld.CanStepTo(deep, MovementClass.Hover, bank, 24, 24));
    }

    [Fact]
    public void A_bank_holding_the_step_is_closed_towards_a_bed_too_steep_for_dry_land_though_the_line_between_them_is_straight()
    {
        // Submerged cell (24, 24), bank (25, 24): the step's line is vertex row 24, the hole in the bed lies on row 25.
        NavGrid Pool(int hole) => TerrainBake.CreateGrid(Terrain((x, y) => (x, y) == (24, 25) ? Ground - 50 - hole : x is 24 or 25 && y is 24 or 25 ? Ground - 50 : Ground,
            (x, y) => x is 24 or 25 && y is 24 or 25 ? Ground - 10 : 0));
        NavGrid flat = Pool(0), steep = Pool(300);
        Assert.True(flat.IsPassable(25, 24, MovementClass.Hover) && steep.IsPassable(25, 24, MovementClass.Hover) && steep.IsSubmerged(24, 24));
        Assert.True(SimWorld.CanStepTo(flat, MovementClass.Hover, (24, 24), 25, 24));
        Assert.False(SimWorld.CanStepTo(steep, MovementClass.Hover, (24, 24), 25, 24));
    }

    [Fact]
    public void The_open_submerged_column_of_the_border_is_entered_by_its_own_steps_only()
    {
        // Margin 4: vertices from 44 on are wet, so cell 43 is a bank and 44, the border's innermost column, submerged and open.
        var nav = TerrainBake.CreateGrid(Terrain((x, _) => x >= 44 ? Ground - 50 : Ground, (x, _) => x >= 44 ? Ground - 10 : 0, margin: 4));
        Assert.True(nav.IsBank(43, 24) && nav.IsPassable(43, 24) && nav.IsPassable(44, 24, MovementClass.Hover));
        Assert.True(SimWorld.CanStepTo(nav, MovementClass.Hover, (43, 24), 44, 24)); // held by the submerged cell
        Assert.False(SimWorld.CanStepTo(nav, MovementClass.Hover, (43, 24), 44, 23)); // held by the bank
    }

    [Fact]
    public void The_border_is_closed_as_the_original_bakes_it()
    {
        const int margin = 4;
        var dry = TerrainBake.CreateGrid(Terrain((_, _) => Ground, margin: margin));
        var sea = TerrainBake.CreateGrid(Terrain((_, _) => Ground, (_, _) => Ground + 300, margin: margin));
        for (var i = 0; i < Size; i++)
        {
            // 49 vertices: dry cells are open from 5 to 43, submerged ones to 44.
            Assert.Equal(i is >= 5 and <= 43, dry.IsPassable(i, 24));
            Assert.Equal(i is >= 5 and <= 43, dry.IsPassable(24, i));
            Assert.Equal(i is >= 5 and <= 44, sea.IsPassable(i, 24, MovementClass.Naval));
            Assert.Equal(i is >= 5 and <= 44, sea.IsPassable(24, i, MovementClass.Hover));
        }
    }

    [Fact]
    public void Nothing_is_built_or_worked_on_in_the_border()
    {
        var world = World(Terrain((x, y) => Ground + (x + y) % 2, margin: 4));
        Assert.Null(world.SiteProblem(Hall, Cells(5, 20), 0, (5, 20)));
        Assert.NotNull(world.SiteProblem(Hall, Cells(4, 20), 0, (4, 20)));
        Assert.Equal([false, true], world.PlanFlatten(1, (4, 20), (5, 20)).Pieces.Select(p => p.Valid));
        Assert.Equal([false, true], world.PlanTrench(1, (4, 20), (5, 20)).Pieces.Select(p => p.Valid));
        Assert.Equal([false, true], world.PlanWall(1, (4, 20), (5, 20), "WALL").Pieces.Select(p => p.Valid));
    }

    [Fact]
    public void No_bridge_piece_is_planned_in_the_border()
    {
        // Margin 4: cells 0 to 4 and 44 to 47 are closed. A lake at the vertices 8 to 12 in the west and 37 to 41 in the east, dry ground around it.
        bool Lake(int x) => x is >= 8 and <= 12 or >= 37 and <= 41;
        var world = World(Terrain((x, _) => Lake(x) ? Ground - 100 : Ground, (x, _) => Lake(x) ? Ground - 50 : 0, margin: 4));
        // The same lines with their ends one cell further in (the cell beyond an end must be open too) are planned whole: the border is the only difference.
        var west = world.PlanBridge(1, (6, 20), (13, 20), Pieces, false);
        var east = world.PlanBridge(1, (35, 20), (42, 20), Pieces, false);
        Assert.All(west.Pieces.Concat(east.Pieces), p => Assert.True(p.Valid, $"({p.X}, {p.Y})"));
        Assert.Null(west.Problem);
        Assert.Null(east.Problem);
        var westEdge = world.PlanBridge(1, (4, 20), (13, 20), Pieces, false);
        var eastEdge = world.PlanBridge(1, (35, 20), (44, 20), Pieces, false);
        Assert.Equal((4, 20), (westEdge.Pieces[0].X, westEdge.Pieces[0].Y));
        Assert.Equal((44, 20), (eastEdge.Pieces[^1].X, eastEdge.Pieces[^1].Y));
        Assert.Equal([0], westEdge.Pieces.Select((p, i) => (p, i)).Where(t => !t.p.Valid).Select(t => t.i)); // the piece in the border, and it alone
        Assert.Equal([eastEdge.Pieces.Count - 1], eastEdge.Pieces.Select((p, i) => (p, i)).Where(t => !t.p.Valid).Select(t => t.i));
        Assert.NotNull(westEdge.Problem);
        Assert.NotNull(eastEdge.Problem);
    }

    [Fact]
    public void No_shipyard_stands_in_the_border_though_its_water_and_shore_cells_are_free()
    {
        var yard = new UnitStats
        {
            MaxHp = 3000, Cost = 1500, BuildTicks = 100, Speed = Fix.Zero,
            Structure = new StructureStats { Role = StructureRole.Factory, Shipyard = true, Footprint = FootprintShape.Rect(4, 3, 1, 1) },
        };
        // A sea in the west up to vertex 12 (cell 12 a bank, land from 13 on); the dock at cells 11 to 14.
        SimWorld Coast(int margin) => World(Terrain((x, _) => x <= 12 ? Ground - 100 : Ground, (x, _) => x <= 12 ? Ground - 50 : 0, margin: margin));
        List<(int X, int Y)> Dock() => Enumerable.Range(0, 12).Select(i => (11 + i % 4, 10 + i / 4)).ToList();
        var open = Coast(TerrainHeights.NoMargin);
        Assert.Null(open.SiteProblem(yard, Dock()));
        var closed = Coast(12); // cells 0 to 12 lie in the border: the sea and its bank
        Assert.True(closed.Nav.IsWater(11, 11) && closed.Nav.IsWater(12, 11) && !closed.Nav.IsWater(13, 11));
        Assert.Equal("site blocked", closed.SiteProblem(yard, Dock()));
        // The cells themselves are refused too, as the placing display asks for them one by one.
        Assert.True(open.ShipyardCellFree(11, 11) && open.ShipyardCellFree(12, 11));
        Assert.False(closed.ShipyardCellFree(11, 11) || closed.ShipyardCellFree(12, 11));
    }

    [Fact]
    public void A_unit_put_down_in_the_border_appears_on_the_nearest_open_cell_past_it()
    {
        // Margin 16 as on the levels: 17 cells on the left are closed, so the nearest open one is the 18th.
        var world = World(Terrain((_, _) => Ground, margin: 16));
        Assert.False(world.Nav.IsPassable(16, 24));
        Assert.True(world.Nav.IsPassable(17, 24));
        Assert.Equal((17, 24), world.ScriptSpawnUnit("TANK", 1, 0, 24).Position.Cell);
        Assert.Equal((31, 24), world.ScriptSpawnUnit("TANK", 1, 47, 24).Position.Cell); // 16 on the right
    }

    // ---------------------------------------------------------------- units

    /// <summary>A plateau of one cell (24, 24), <paramref name="rise"/> above the ground.</summary>
    private static TerrainHeights Plateau(int rise) => Terrain((x, y) => x is 24 or 25 && y is 24 or 25 ? Ground + rise : Ground);

    [Fact]
    public void A_unit_in_a_pocket_leaves_it_straight_and_no_unit_drives_in()
    {
        var world = World(Plateau(161));
        Assert.True(world.Nav.IsPassable(24, 24));
        new Pathfinder(world.Nav).Region(24, 24, MovementClass.Ground, out var size);
        Assert.Equal(1, size); // open, and every step to it is closed
        var inside = Spawn(world, "TANK", 24, 24, Tank);
        var outside = Spawn(world, "TANK", 10, 24, Tank);
        world.Issue(new MoveCommand(1, [inside.Id], 34, 24));
        var cells = new List<(int X, int Y)>();
        for (var i = 0; i < 400; i++)
        {
            world.Step();
            if (cells.Count == 0 || cells[^1] != inside.Position.Cell)
                cells.Add(inside.Position.Cell);
        }

        Assert.Equal((34, 24), inside.Position.Cell);
        Assert.Contains(cells[1], new[] { (23, 24), (25, 24), (24, 23), (24, 25) });

        world.Issue(new MoveCommand(1, [outside.Id], 24, 24));
        for (var i = 0; i < 400; i++)
        {
            world.Step();
            Assert.NotEqual((24, 24), outside.Position.Cell);
        }

        Assert.InRange(SimWorld.ScriptDistance(outside.Position.Cell, (24, 24)), 1, 2); // it came as close as it gets
    }

    [Fact]
    public void A_unit_on_a_closed_cell_gets_out_and_the_way_in_stays_closed()
    {
        // One cell of cliff rock: nothing but the cell itself is closed.
        var world = World(Terrain((_, _) => Ground, material: (x, y) => x is 24 or 25 && y is 24 or 25 ? TerrainHeights.MaterialRock : (byte)0));
        Assert.False(world.Nav.IsPassable(24, 24));
        var tank = Spawn(world, "TANK", 24, 24, Tank);
        world.Issue(new MoveCommand(1, [tank.Id], 34, 24));
        Run(world, 400);
        Assert.Equal((34, 24), tank.Position.Cell);
        world.Issue(new MoveCommand(1, [tank.Id], 14, 24));
        for (var i = 0; i < 600; i++)
        {
            world.Step();
            Assert.NotEqual((24, 24), tank.Position.Cell);
        }

        Assert.Equal((14, 24), tank.Position.Cell);
    }

    [Fact]
    public void A_way_over_a_step_that_a_buildings_levelling_closes_is_planned_again()
    {
        // The hall at (20, 20) lifts the vertices of column 20 from 61 to 174: cell (19, y) stays open, its step from the west closes.
        var world = World(Terrain((x, _) => Ground + (x <= 19 ? 0 : x == 20 ? 61 : 231)));
        var tank = Spawn(world, "TANK", 10, 21, new UnitStats { MaxHp = 200, Speed = Fix.FromRatio(1, 4) });
        world.Issue(new MoveCommand(1, [tank.Id], 19, 21));
        Run(world, 5);
        Assert.Contains((18, 21), tank.CurrentPath);
        Assert.Equal((19, 21), tank.CurrentPath[^1]);
        Assert.True(world.Nav.StepOpen(19, 21, -1, 0));

        world.LevelBuildingGround(world.SpawnStructure("HALL", 1, (20, 20), 0, Hall, Cells(20, 20)));
        Assert.True(world.Nav.IsPassable(19, 21)); // the trigger: the step closed, no cell of the way did
        Assert.False(world.Nav.StepOpen(19, 21, -1, 0));
        Assert.Equal((19, 21), tank.CurrentPath[^1]);
        Assert.True(tank.Position.Cell.X < 17); // all of the way there still lies ahead
        var from = tank.CurrentPath[0];
        foreach (var to in tank.CurrentPath.Skip(1))
        {
            Assert.True(SimWorld.CanStepTo(world.Nav, MovementClass.Ground, from, to.X, to.Y), $"{from} to {to}");
            from = to;
        }
    }

    [Fact]
    public void A_building_put_beside_the_only_way_between_two_grounds_stops_the_unit_that_is_on_it()
    {
        // Rock closes column 23 down to row 19 and column 24 from row 20 on: the one way across is the diagonal from (23, 20) to (24, 19).
        var world = World(Terrain((_, _) => Ground, material: (x, y) => (y <= 20 && x is (23 or 24)) || (y >= 20 && x is (24 or 25)) ? TerrainHeights.MaterialRock : (byte)0));
        Assert.True(SimWorld.CanStepTo(world.Nav, MovementClass.Ground, (23, 20), 24, 19));
        var tank = Spawn(world, "TANK", 15, 20, Tank);
        world.Issue(new MoveCommand(1, [tank.Id], 35, 20));
        for (var i = 0; i < 500 && tank.Position.Cell.X < 20; i++)
            world.Step();
        Assert.Equal(20, tank.Position.Cell.X);
        Assert.Contains((24, 19), tank.CurrentPath);
        world.SpawnStructure("POST", 1, (24, 20), 0, Wall, [(24, 20)]);
        Assert.False(SimWorld.CanStepTo(world.Nav, MovementClass.Ground, (23, 20), 24, 19)); // past the building's corner
        for (var i = 0; i < 1000; i++)
        {
            world.Step();
            Assert.InRange(tank.Position.Cell.X, 0, 23);
        }
    }

    [Fact]
    public void A_trench_across_the_route_of_a_unit_sends_it_round()
    {
        var world = World(Terrain((_, _) => Ground));
        var tank = Spawn(world, "TANK", 5, 24, new UnitStats { MaxHp = 200, Speed = Fix.FromInt(1) });
        var builder = Spawn(world, "BUILDER", 30, 20, Builder);
        world.Issue(new MoveCommand(1, [tank.Id], 40, 24));
        world.Issue(new DigTrenchCommand(1, [builder.Id], (28, 22), (28, 26)));
        Run(world, 2);
        Assert.Contains((28, 24), tank.CurrentPath);
        Finish(world);
        Assert.False(world.Nav.IsPassable(27, 24) || world.Nav.IsPassable(29, 24)); // its banks; the floor between them is flat
        Assert.True(tank.Position.Cell.X < 26); // still on its way to it
        for (var i = 0; i < 1500; i++)
        {
            world.Step();
            Assert.True(world.Nav.IsPassable(tank.Position.Cell.X, tank.Position.Cell.Y), $"on closed ground at {tank.Position.Cell}");
        }

        Assert.Equal((40, 24), tank.Position.Cell);
    }

    [Fact]
    public void A_building_closes_the_diagonals_past_it_and_the_terrains_steps_are_back_once_it_is_gone()
    {
        // The diagonal from (23, 23) to (22, 22) bends too much; the one from (22, 24) to (21, 23), past a hall's corner, does not.
        var world = World(Terrain(At((24, 24, 161))));
        bool Free() => SimWorld.CanStepTo(world.Nav, MovementClass.Ground, (19, 20), 20, 19);
        bool Bent() => SimWorld.CanStepTo(world.Nav, MovementClass.Ground, (23, 23), 22, 22);
        Assert.True(Free());
        Assert.False(Bent());
        var hall = world.SpawnStructure("HALL", 1, (20, 20), 0, Hall, Cells(20, 20));
        world.LevelBuildingGround(hall);
        Assert.False(Free());
        Assert.False(Bent());
        Assert.True(world.ScriptRemoveUnit(hall.Id));
        Assert.True(world.Nav.IsPassable(20, 20));
        Assert.True(Free());
        Assert.False(Bent());
        AssertLikeAWholeBake(world);
    }

    // ---------------------------------------------------------------- aircraft at the border

    [Fact]
    public void A_group_of_aircraft_sent_into_the_corner_of_the_map_spreads_out_inside_the_margin()
    {
        const int margin = 6;
        var world = World(Terrain((_, _) => Ground, margin: margin));
        var group = Enumerable.Range(0, 6).Select(i => Spawn(world, "HELI", 20 + i, 20, Aircraft())).ToList();
        world.Issue(new MoveCommand(1, group.Select(u => u.Id).ToList(), 0, 0));
        Run(world, 600);
        Assert.All(group, u => Assert.True(u.Position.Cell is { X: >= margin, Y: >= margin }, $"at {u.Position.Cell}"));
        Assert.Contains(group, u => u.Position.Cell == (margin, margin));
        Assert.Equal(6, group.Select(u => u.Position.Cell).Distinct().Count());
    }

    [Fact]
    public void Aircraft_shelling_a_point_in_the_border_or_escorting_a_unit_beside_it_fly_to_the_nearest_cell_inside_the_margin_and_stay()
    {
        const int margin = 6;
        var world = World(Terrain((_, _) => Ground, margin: margin));
        var gunship = Spawn(world, "HELI", 20, 20, Aircraft(range: 2));
        var convoy = Spawn(world, "TANK", 7, 30, Tank);
        var guard = Spawn(world, "HELI", 5, 30, Aircraft());
        world.Issue(new FireAtPointCommand(1, [gunship.Id], 0, 20));
        world.Issue(new EscortCommand(1, [guard.Id], convoy.Id)); // its place: two cells west of the convoy, in the margin
        var furthest = 0;
        for (var i = 0; i < 600; i++)
        {
            world.Step();
            furthest = System.Math.Max(furthest, gunship.CurrentPath.ToList().IndexOf(gunship.Position.Cell)); // a way planned anew every cycle starts over
        }

        Assert.Equal(UnitOrder.FireAtPoint, gunship.Order);
        Assert.Equal((margin, 20), gunship.Position.Cell);
        Assert.True(furthest >= 10, $"it got as far as step {furthest} of one way");
        Assert.Equal((-2, 0), guard.Behaviour.EscortOffset);
        Assert.Equal((margin, 30), guard.Position.Cell);
        Assert.False(guard.IsMoving);
    }

    [Fact]
    public void A_group_of_aircraft_sent_into_the_south_east_corner_stops_at_the_last_cell_the_original_lets_them_have()
    {
        // 49 vertices, margin 6: the original refuses a cell from x >= 49 - 6 on, so 42 is the last cell inside (48 cells less 6 would end at 41).
        const int margin = 6;
        var world = World(Terrain((_, _) => Ground, margin: margin));
        var group = Enumerable.Range(0, 6).Select(i => Spawn(world, "HELI", 20 + i, 20, Aircraft())).ToList();
        world.Issue(new MoveCommand(1, group.Select(u => u.Id).ToList(), 47, 47));
        Run(world, 600);
        Assert.All(group, u => Assert.True(u.Position.Cell is { X: <= 42, Y: <= 42 }, $"at {u.Position.Cell}"));
        Assert.Contains(group, u => u.Position.Cell == (42, 42));
        Assert.Equal(6, group.Select(u => u.Position.Cell).Distinct().Count());
    }

    [Theory]
    [InlineData(37, 42)] // five cells east is 42, the last one inside
    [InlineData(38, 33)] // 43 lies in the margin
    [InlineData(39, 34)]
    public void Aircraft_below_a_building_coming_down_at_the_margin_are_sent_west_where_five_cells_east_lie_in_it(int x, int expected)
    {
        const int margin = 6;
        var world = World(Terrain((_, _) => Ground, margin: margin));
        var aircraft = Spawn(world, "HELI", x, 20, Aircraft(), player: 2);
        world.Issue(new BuildCommand(1, [], "LCTALL", x, 20, 0));
        for (var i = 0; i < 2000 && aircraft.IsAlive && aircraft.Position.Cell.X == x; i++)
            world.Step();
        Assert.True(aircraft.IsAlive);
        Run(world, 200);
        Assert.Equal((expected, 20), aircraft.Position.Cell);
    }

    // ---------------------------------------------------------------- bridges

    /// <summary>A river with a gentle bed: cells 20 to 24 submerged, 19 and 25 banks; the ground around it uneven by a unit or two.</summary>
    private static TerrainHeights River() =>
        Terrain((x, y) => x is >= 20 and <= 25 ? Ground - 100 : Ground + (x < 18 ? 2 * (x % 2) + 2 * (y % 2) : 0), (x, _) => x is >= 20 and <= 25 ? Ground - 50 : 0);

    /// <summary>The same world with a finished bridge from (18, 20) to (26, 20), or a wide one down to row 21.</summary>
    private static SimWorld Bridged(bool wide = false, TerrainHeights? terrain = null)
    {
        var world = World(terrain ?? River());
        var builder = Spawn(world, "BUILDER", 14, 20, Builder);
        world.Issue(new BuildBridgeCommand(1, [builder.Id], (18, 20), (26, 20), wide));
        for (var i = 0; i < 4000 && !world.Nav.IsDeck(26, wide ? 21 : 20); i++)
            world.Step();
        Run(world, 200);
        var pieces = world.Units.Where(u => u.Stats.Works == WorksKind.Bridge).ToList();
        Assert.Equal(wide ? 18 : 9, pieces.Count);
        Assert.All(pieces, p => Assert.False(p.UnderConstruction));
        return world;
    }

    private static bool Hover(SimWorld world, int x, int y, int dx, int dy) => SimWorld.CanStepTo(world.Nav, MovementClass.Hover, (x, y), x + dx, y + dy);

    /// <summary>The narrow bridge's steps: along it and out of its ends, nowhere sideways, though every cell beside it is open to a hover unit.</summary>
    private static void AssertBridgeSteps(SimWorld world)
    {
        for (var x = 17; x <= 26; x++)
            Assert.True(Hover(world, x, 20, 1, 0), $"along the bridge at {x}");
        for (var x = 18; x <= 26; x++)
        {
            foreach (var (dx, dy) in new[] { (0, -1), (0, 1), (-1, -1), (1, -1), (-1, 1), (1, 1) })
            {
                Assert.True(world.Nav.IsPassable(x + dx, 20 + dy, MovementClass.Hover));
                Assert.False(Hover(world, x, 20, dx, dy), $"off the bridge at {x} by ({dx}, {dy})");
            }
        }

        Assert.True(Hover(world, 21, 19, 1, 0)); // beside it nothing changes
    }

    [Fact]
    public void A_bridge_is_left_at_its_ends_only()
    {
        AssertBridgeSteps(Bridged());

        var wide = Bridged(wide: true);
        for (var x = 18; x < 26; x++)
        {
            Assert.True(Hover(wide, x, 20, 1, 1) && Hover(wide, x, 21, 1, -1) && Hover(wide, x, 20, 0, 1)); // from lane to lane
            Assert.False(Hover(wide, x, 20, 0, -1) || Hover(wide, x, 21, 0, 1));
        }
    }

    /// <summary>The river of <see cref="River"/> turned to run along x: cells 20 to 24 submerged in y, 19 and 25 banks.</summary>
    private static TerrainHeights RiverAlongX() =>
        Terrain((x, y) => y is >= 20 and <= 25 ? Ground - 100 : Ground + (y < 18 ? 2 * (x % 2) + 2 * (y % 2) : 0), (_, y) => y is >= 20 and <= 25 ? Ground - 50 : 0);

    /// <summary>The world of <see cref="RiverAlongX"/> with a finished bridge from (20, 18) to (20, 26).</summary>
    private static SimWorld BridgedAlongY()
    {
        var world = World(RiverAlongX());
        var builder = Spawn(world, "BUILDER", 20, 14, Builder);
        world.Issue(new BuildBridgeCommand(1, [builder.Id], (20, 18), (20, 26), false));
        for (var i = 0; i < 4000 && !world.Nav.IsDeck(20, 26); i++)
            world.Step();
        Run(world, 200);
        var pieces = world.Units.Where(u => u.Stats.Works == WorksKind.Bridge).ToList();
        Assert.Equal(9, pieces.Count);
        Assert.All(pieces, p => Assert.False(p.UnderConstruction));
        return world;
    }

    [Fact]
    public void A_bridge_along_y_is_left_at_both_ends_and_a_vehicle_drives_over_it_both_ways()
    {
        var world = BridgedAlongY();
        var nav = world.Nav;
        Assert.True(nav.IsDeck(20, 18) && nav.IsDeck(20, 26));
        Assert.True(nav.StepOpen(20, 18, 0, -1), "out of the north end");
        Assert.True(nav.StepOpen(20, 26, 0, 1), "out of the south end");
        Assert.True(nav.StepOpen(20, 18, 0, 1) && nav.StepOpen(20, 26, 0, -1)); // and along the deck, into the span
        foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (-1, -1), (1, -1), (-1, 1), (1, 1) })
            Assert.False(nav.StepOpen(20, 18, dx, dy) || nav.StepOpen(20, 26, dx, dy), $"off an end by ({dx}, {dy})");

        var tank = Spawn(world, "TANK", 20, 16, Tank);
        foreach (var goal in new[] { (X: 20, Y: 28), (X: 20, Y: 16) })
        {
            world.Issue(new MoveCommand(1, [tank.Id], goal.X, goal.Y));
            for (var i = 0; i < 3000 && tank.Position.Cell != goal; i++)
                world.Step();
            Assert.Equal(goal, tank.Position.Cell);
        }
    }

    [Theory]
    [InlineData(17)] // beyond the west end
    [InlineData(27)] // beyond the east end
    public void A_bridge_is_refused_where_no_lane_of_an_end_leads_out_onto_ground_a_ground_unit_can_stand_on_and_nothing_is_paid(int rockX)
    {
        // Cliff rock on the corners of the cells (rockX, 20) and, with lastRow 21, (rockX, 21) too: the cells beyond the end are closed, the
        // ones beside the end piece are open. An end piece opens outwards only, so a builder could finish it but nothing could drive on.
        TerrainHeights Rock(int lastRow) => Terrain((x, y) => x is >= 20 and <= 25 ? Ground - 100 : Ground + (x < 18 ? 2 * (x % 2) + 2 * (y % 2) : 0),
            (x, _) => x is >= 20 and <= 25 ? Ground - 50 : 0, (x, y) => (byte)((x == rockX || x == rockX + 1) && y >= 20 && y <= lastRow + 1 ? TerrainHeights.MaterialRock : 0));
        int end = rockX < 20 ? 18 : 26;
        Assert.Null(World(River()).PlanBridge(1, (18, 20), (26, 20), Pieces, false).Problem); // the same line over open ground

        var one = World(Rock(20));
        Assert.False(one.Nav.IsPassable(rockX, 20));
        Assert.True(one.Nav.IsPassable(rockX, 21) && one.Nav.IsPassable(end, 19) && one.Nav.IsPassable(end, 21)); // the cell beside it, and the end's own sides
        var narrow = one.PlanBridge(1, (18, 20), (26, 20), Pieces, false);
        Assert.Equal("site blocked", narrow.Problem);
        Assert.Equal([(end, 20)], narrow.Pieces.Where(p => !p.Valid).Select(p => (p.X, p.Y)));
        Assert.Null(one.PlanBridge(1, (18, 20), (26, 20), Pieces, true).Problem); // the second lane leads out

        var both = World(Rock(21));
        Assert.False(both.Nav.IsPassable(rockX, 20) || both.Nav.IsPassable(rockX, 21));
        var wide = both.PlanBridge(1, (18, 20), (26, 20), Pieces, true);
        Assert.Equal("site blocked", wide.Problem);
        Assert.Equal([(end, 20), (end, 21)], wide.Pieces.Where(p => !p.Valid).Select(p => (p.X, p.Y)).Order());

        // The order is refused whole.
        var money = both.Player(1).Money;
        var builder = Spawn(both, "BUILDER", 14, 20, Builder);
        both.Issue(new BuildBridgeCommand(1, [builder.Id], (18, 20), (26, 20), true));
        Run(both, 400);
        Assert.DoesNotContain(both.Units, u => u.Stats.Works == WorksKind.Bridge);
        Assert.Equal(money, both.Player(1).Money);
    }

    [Fact]
    public void A_bridge_may_continue_from_a_deck_or_start_beside_a_building()
    {
        // Beyond the west end: a level's end piece (a deck), then a building on the cell instead (the ground is open under both).
        var deck = World(River());
        deck.Nav.SetDeck(17, 20, true, 1100, NavGrid.EndWest);
        Assert.Null(deck.PlanBridge(1, (18, 20), (26, 20), Pieces, false).Problem);

        var built = World(River());
        built.Nav.Occupy(17, 20, true);
        Assert.False(built.Nav.IsPassable(17, 20));
        Assert.Null(built.PlanBridge(1, (18, 20), (26, 20), Pieces, false).Problem);
    }

    [Theory]
    [InlineData("ground", true, true)] // a vehicle sinks with the piece
    [InlineData("hover", true, true)] // so does a hover unit over lava, which it cannot stand on
    [InlineData("hover", false, false)] // over water it floats
    [InlineData("air", true, false)]
    public void A_piece_lost_sinks_the_units_on_it_that_cannot_stand_on_the_ground_below(string kind, bool lava, bool sinks)
    {
        var world = Bridged(terrain: Terrain((x, y) => x is >= 20 and <= 25 ? Ground - 100 : Ground + (x < 18 ? 2 * (x % 2) + 2 * (y % 2) : 0), (x, _) => x is >= 20 and <= 25 ? Ground - 50 : 0, lava: lava));
        var unit = Spawn(world, "UNIT", 22, 20, kind switch { "ground" => Tank, "hover" => Hovercraft, _ => Aircraft() });
        var piece = world.WorksAt(22, 20);
        Assert.NotNull(piece);
        world.ScriptKillUnit(piece.Id);
        Run(world, 2);
        Assert.False(world.Nav.IsDeck(22, 20));
        Assert.Equal(!lava, world.Nav.IsPassable(22, 20, MovementClass.Hover)); // what the case says of the liquid below
        Assert.Equal(!sinks, unit.IsAlive);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_piece_lost_leaves_a_vehicle_in_a_tunnel_below_it_alone(bool lava)
    {
        var world = Bridged(terrain: Terrain((x, _) => x is >= 20 and <= 25 ? Ground - 100 : Ground, (x, _) => x is >= 20 and <= 25 ? Ground - 50 : 0, lava: lava));
        world.SetUnderground(new NavGrid(Size, Size));
        var above = Spawn(world, "TANK", 22, 20, Tank);
        var below = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(22, 20), stats: Tank, layer: SimWorld.UndergroundLayer);
        var piece = world.WorksAt(22, 20);
        Assert.NotNull(piece);
        world.ScriptKillUnit(piece.Id);
        Run(world, 2);
        Assert.False(above.IsAlive);
        Assert.True(below.IsAlive);
    }

    [Theory]
    [InlineData(18, 26, 18)] // the end piece's own dry cell
    [InlineData(18, 26, 26)]
    [InlineData(16, 26, 17)] // a span's dry cell
    public void A_bridge_is_not_planned_over_a_level_bridges_pieces_and_its_deck_stays_as_the_level_laid_it(int fromX, int toX, int deckX)
    {
        var free = World(River());
        var plan = free.PlanBridge(1, (fromX, 20), (toX, 20), Pieces, false);
        Assert.Null(plan.Problem); // the same line is planned whole without the level's piece
        Assert.All(plan.Pieces, p => Assert.True(p.Valid));

        // A level's piece on dry ground (LevelLoader lays it as the MIS gives it, without a unit).
        var world = World(River());
        world.Nav.SetDeck(deckX, 20, true, 1100, deckX < 22 ? NavGrid.EndWest : NavGrid.EndEast);
        var blocked = world.PlanBridge(1, (fromX, 20), (toX, 20), Pieces, false);
        Assert.NotNull(blocked.Problem);
        Assert.Equal([deckX], blocked.Pieces.Where(p => !p.Valid).Select(p => p.X));

        // The order is refused whole: nothing is paid or laid, and the level's piece keeps its height and its way out.
        var money = world.Player(1).Money;
        var builder = Spawn(world, "BUILDER", 14, 20, Builder);
        world.Issue(new BuildBridgeCommand(1, [builder.Id], (fromX, 20), (toX, 20), false));
        Run(world, 400);
        Assert.DoesNotContain(world.Units, u => u.Stats.Works == WorksKind.Bridge);
        Assert.Equal(money, world.Player(1).Money);
        Assert.True(world.Nav.IsDeck(deckX, 20));
        Assert.Equal(1100, world.Nav.DeckHeightAt(deckX, 20));
        Assert.True(world.Nav.StepOpen(deckX, 20, deckX < 22 ? -1 : 1, 0)); // out of its end, which the level opened
    }

    [Fact]
    public void Two_decks_side_by_side_are_joined_only_at_one_height()
    {
        // A level's bridges (LevelLoader): two rows of spans, the second at the height given.
        NavGrid Decks(int second)
        {
            var nav = TerrainBake.CreateGrid(River());
            for (var x = 20; x <= 24; x++)
            {
                nav.SetDeck(x, 20, true, 1100);
                nav.SetDeck(x, 21, true, second);
            }

            return nav;
        }

        bool Joined(NavGrid nav, int dx) => SimWorld.CanStepTo(nav, MovementClass.Ground, (22, 20), 22 + dx, 21);
        NavGrid level = Decks(1100), apart = Decks(1101);
        Assert.True(Joined(level, 0) && Joined(level, -1) && Joined(level, 1));
        Assert.False(Joined(apart, 0) || Joined(apart, -1) || Joined(apart, 1));
        Assert.True(SimWorld.CanStepTo(apart, MovementClass.Ground, (22, 21), 23, 21)); // along each of them
    }

    [Fact]
    public void A_deck_closes_the_diagonals_of_the_ground_past_it()
    {
        var nav = TerrainBake.CreateGrid(Terrain((_, _) => Ground));
        bool Past(int x, int y, int dx, int dy) => SimWorld.CanStepTo(nav, MovementClass.Hover, (x, y), x + dx, y + dy);
        bool[] All() => [Past(19, 20, 1, -1), Past(20, 19, 1, 1), Past(21, 20, -1, 1), Past(20, 21, -1, -1)];
        Assert.All(All(), Assert.True);
        nav.SetDeck(20, 20, true, Ground);
        Assert.All(All(), Assert.False);
        Assert.True(Past(19, 19, 1, 0) && Past(19, 19, 0, 1)); // the straight steps beside it stay
    }

    [Fact]
    public void A_vehicle_crosses_a_bridge_and_a_hover_unit_goes_round_it()
    {
        var world = Bridged();
        var tank = Spawn(world, "TANK", 12, 20, Tank);
        var craft = Spawn(world, "CRAFT", 22, 18, Hovercraft);
        world.Issue(new MoveCommand(1, [tank.Id], 32, 20));
        world.Issue(new MoveCommand(1, [craft.Id], 22, 22));
        for (var i = 0; i < 800; i++)
        {
            world.Step();
            Assert.False(craft.Position.Cell is { X: >= 18 and <= 26, Y: 20 }, "the hover unit crossed the bridge sideways");
        }

        Assert.Equal((32, 20), tank.Position.Cell);
        Assert.Equal((22, 22), craft.Position.Cell);
    }

    [Fact]
    public void A_bridge_keeps_its_steps_when_the_ground_beside_it_is_baked_again_and_when_the_game_is_loaded()
    {
        var world = Bridged();
        var revision = HeightsOf(world).Revision;
        var builder = Spawn(world, "BUILDER", 15, 24, Builder);
        world.Issue(new FlattenCommand(1, [builder.Id], (16, 18), (17, 22))); // next to the end piece
        Finish(world);
        Assert.NotEqual(revision, HeightsOf(world).Revision);
        AssertBridgeSteps(world);
        AssertLikeAWholeBake(world); // and the ground under it is as baked

        var restored = World(River());
        restored.ApplySnapshot(Reread(world.CaptureSnapshot()));
        AssertBridgeSteps(restored);
        AssertSameGround(world, restored);
        Assert.Equal(world.StateHash(), restored.StateHash());
    }

    [Fact]
    public void A_piece_lost_leaves_the_water_free_and_the_other_pieces_their_steps()
    {
        var world = Bridged();
        var piece = world.WorksAt(22, 20);
        Assert.NotNull(piece);
        world.ScriptKillUnit(piece.Id);
        Run(world, 2);
        Assert.False(world.Nav.IsDeck(22, 20));
        Assert.True(world.Nav.IsDeck(21, 20) && world.Nav.IsDeck(23, 20));
        Assert.True(Hover(world, 22, 20, 0, -1) && Hover(world, 22, 20, 0, 1)); // through the gap
        Assert.False(Hover(world, 22, 20, 1, 0) || Hover(world, 22, 20, -1, 0)); // not onto the pieces left
        Assert.False(Hover(world, 21, 20, 0, 1) || Hover(world, 22, 19, -1, 1)); // which are as closed as before
        Assert.True(Hover(world, 20, 20, 1, 0));
        AssertLikeAWholeBake(world);
    }

    [Fact]
    public void The_ground_under_a_bridge_follows_a_building_beside_it_and_counts_once_the_bridge_is_gone()
    {
        // The hall at (16, 20) takes the vertices of column 18, the end piece's western corners, from 1000 down to 840; column 19 lies at 1030.
        var terrain = Terrain((x, _) => x is >= 20 and <= 25 ? 900 : x switch { 16 => 680, 17 => 840, 18 => 1000, 19 => 1030, _ => x < 16 ? 680 : 1000 }, (x, _) => x is >= 20 and <= 25 ? 950 : 0);
        var world = Bridged(terrain: terrain);
        Assert.Equal(NavGrid.Normal, world.Nav.GroundCostAt(18, 20));
        world.LevelBuildingGround(world.SpawnStructure("HALL", 1, (16, 20), 0, Hall, Cells(16, 20)));
        Assert.Equal(840, HeightsOf(world)[18, 20]);
        Assert.True(world.Nav.IsPassable(18, 20)); // the deck
        Assert.Equal(NavGrid.Blocked, world.Nav.GroundCostAt(18, 20)); // under it 190 of spread
        var end = world.WorksAt(18, 20);
        Assert.NotNull(end);
        world.ScriptKillUnit(end.Id);
        Run(world, 2);
        Assert.False(world.Nav.IsDeck(18, 20));
        Assert.False(world.Nav.IsPassable(18, 20));
        AssertLikeAWholeBake(world);
    }

    [Fact]
    public void A_piece_lost_beside_a_site_whose_ground_still_moves_bakes_the_ground_as_it_is_then()
    {
        // As above with a site: its ground sinks at column 18 while column 19 stays at 1070, and no bake follows before it is done.
        var world = Bridged(terrain: Terrain((x, _) => x is >= 20 and <= 25 ? 900 : x switch { 16 => 680, 17 => 840, 18 => 1000, 19 => 1070, _ => x < 16 ? 680 : 1000 },
            (x, _) => x is >= 20 and <= 25 ? 950 : 0));
        world.Issue(new BuildCommand(1, [], "HALL", 16, 20, 0));
        for (var i = 0; i < 100 && HeightsOf(world)[18, 20] > 1070 - TerrainBake.SpreadLimit - 1; i++)
            world.Step();
        var site = world.Units.Single(u => u.TypeId == "HALL");
        Assert.True(site.UnderConstruction);
        Assert.Equal(NavGrid.Normal, world.Nav.GroundCostAt(18, 20)); // the ground runs ahead of the passability
        var end = world.WorksAt(18, 20);
        Assert.NotNull(end);
        world.ScriptKillUnit(end.Id);
        world.Step();
        Assert.True(site.UnderConstruction);
        Assert.False(world.Nav.IsDeck(18, 20));
        Assert.False(world.Nav.IsPassable(18, 20));
    }

    // ---------------------------------------------------------------- snapshots

    private static WorldSnapshot Reread(WorldSnapshot snapshot) =>
        JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot)) ?? throw new InvalidOperationException("The snapshot JSON read back as null.");

    private static void AssertSameGround(SimWorld expected, SimWorld actual)
    {
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                Assert.Equal((x, y, State(expected.Nav, x, y), expected.Nav.StepsAt(x, y), expected.Nav.DeckHeightAt(x, y)),
                    (x, y, State(actual.Nav, x, y), actual.Nav.StepsAt(x, y), actual.Nav.DeckHeightAt(x, y)));
            }
        }
    }

    /// <summary>A slope whose hall at (20, 20) lifts column 20 from 100 to 173, one or two a tick: the step from (18, y) to (19, y) closes before it is done. A hump and a hole at (18, 21) and (17, 21), water at the northern edge.</summary>
    private static TerrainHeights Slope() =>
        Terrain((x, y) => Ground + (x <= 19 ? 0 : x == 20 ? 100 : 210) + ((x, y) == (18, 21) ? 200 : (x, y) == (17, 21) ? -200 : 0), (x, y) => y <= 3 && x <= 10 ? Ground + 50 : 0);

    /// <summary>Hump and hole levelled (cells baked since the load), then a hall's site at (20, 20) under construction whose ground has moved, but not its passability yet.</summary>
    private static SimWorld MidConstruction()
    {
        var world = World(Slope());
        var builder = Spawn(world, "BUILDER", 14, 21, Builder);
        world.Issue(new FlattenCommand(1, [builder.Id], (17, 20), (18, 21)));
        Finish(world);
        world.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        var whole = world.Nav;
        for (var i = 0; i < 36 && whole.GroundStepsAt(19, 21) == world.Nav.GroundStepsAt(19, 21); i++)
        {
            world.Step();
            whole = TerrainBake.CreateGrid(HeightsOf(world));
        }

        Assert.True(world.Units.Single(u => u.TypeId == "HALL").UnderConstruction);
        Assert.NotEqual(whole.GroundStepsAt(19, 21), world.Nav.GroundStepsAt(19, 21)); // the ground runs ahead of the passability
        return world;
    }

    [Fact]
    public void A_game_loaded_in_mid_construction_has_the_passability_it_was_saved_with_and_goes_on_alike()
    {
        var live = MidConstruction();
        var restored = World(Slope());
        restored.ApplySnapshot(Reread(live.CaptureSnapshot()));
        AssertSameGround(live, restored);
        Assert.Equal(live.StateHash(), restored.StateHash());
        for (var i = 0; i < 60; i++)
        {
            live.Step();
            restored.Step();
            Assert.Equal(live.StateHash(), restored.StateHash());
        }

        Assert.All(live.Units, u => Assert.False(u.UnderConstruction));
        AssertSameGround(live, restored);
    }

    [Theory]
    [InlineData(1)] // the ground cost
    [InlineData(2)] // the class
    [InlineData(3)] // the water flags
    [InlineData(4)] // the steps
    public void A_cell_baked_after_the_load_is_in_the_state_hash_with_each_of_its_values(int field)
    {
        // The heights are those of the saved world in every copy: only what the bake made of one cell differs.
        var live = MidConstruction();
        var same = World(Slope());
        same.ApplySnapshot(Reread(live.CaptureSnapshot()));
        Assert.Equal(live.StateHash(), same.StateHash());

        var snapshot = Reread(live.CaptureSnapshot());
        var entry = snapshot.GroundCosts.First(g => g.Length == 5);
        entry[field] = field switch
        {
            1 => entry[1] == NavGrid.Normal ? TerrainBake.SteepCost : NavGrid.Normal,
            2 => entry[2] == NavGrid.ClassSoil ? NavGrid.ClassSand : NavGrid.ClassSoil,
            3 => (entry[3] + 1) % 3,
            _ => entry[4] ^ NavGrid.StepNorth,
        };
        var other = World(Slope());
        other.ApplySnapshot(snapshot);
        int x = entry[0] % Size, y = entry[0] / Size;
        Assert.NotEqual(State(live.Nav, x, y), State(other.Nav, x, y)); // the one cell differs, in the one value
        Assert.Equal(HeightsOf(live).Revision, HeightsOf(other).Revision);
        Assert.NotEqual(live.StateHash(), other.StateHash());
    }

    [Fact]
    public void A_snapshot_with_water_or_steps_the_bake_never_gives_leaves_the_cell_as_the_level_had_it()
    {
        var live = MidConstruction();
        var fresh = World(Slope());
        var snapshot = Reread(live.CaptureSnapshot());
        var entry = snapshot.GroundCosts.First(g => g.Length == 5);
        int x = entry[0] % Size, y = entry[0] / Size;
        Assert.False(fresh.Nav.IsWater(x, y)); // so that a water flag taken as it stands would show
        (entry[3], entry[4]) = (7, 99);
        var other = snapshot.GroundCosts.First(g => g.Length == 5 && g[0] != entry[0]);
        (other[3], other[4]) = (-1, -1);
        var wrong = new[] { Enumerable.Range(0, Size * Size).First(c => snapshot.GroundCosts.All(g => g[0] != c)), 77, 0, 0, 0 }; // a cost the bake never gives: the whole entry is skipped
        snapshot.GroundCosts.Add(wrong);

        var restored = World(Slope());
        restored.ApplySnapshot(snapshot);
        foreach (var cell in new[] { entry[0], other[0], wrong[0] })
        {
            int cx = cell % Size, cy = cell / Size;
            Assert.Equal((fresh.Nav.IsWater(cx, cy), fresh.Nav.IsSubmerged(cx, cy), fresh.Nav.GroundStepsAt(cx, cy)),
                (restored.Nav.IsWater(cx, cy), restored.Nav.IsSubmerged(cx, cy), restored.Nav.GroundStepsAt(cx, cy)));
        }

        Assert.Equal(entry[1], restored.Nav.GroundCostAt(x, y)); // what is valid in the entry is taken
        Assert.NotEqual(77, restored.Nav.GroundCostAt(wrong[0] % Size, wrong[0] / Size));
    }

    [Fact]
    public void A_snapshot_with_a_broken_bridge_piece_entry_gives_the_deck_the_height_its_cell_has_and_no_way_out()
    {
        var live = Bridged();
        var clean = World(River());
        clean.ApplySnapshot(Reread(live.CaptureSnapshot()));
        Assert.True(clean.Nav.StepOpen(18, 20, -1, 0) && clean.Nav.StepOpen(26, 20, 1, 0)); // what the entries give

        var snapshot = Reread(live.CaptureSnapshot());
        Assert.Equal(9, snapshot.BridgePieces.Count);
        snapshot.BridgePieces = snapshot.BridgePieces.Select((e, i) => (i % 3) switch
        {
            0 => new[] { e[0], -5, e[2] }, // a height below the ground
            1 => new[] { e[0], e[1], 9 }, // an end that is none of the four
            _ => new[] { e[0] }, // too short
        }).ToList();
        var restored = World(River());
        restored.ApplySnapshot(snapshot);
        for (var x = 18; x <= 26; x++)
        {
            Assert.True(restored.Nav.IsDeck(x, 20), $"{x}");
            Assert.True(restored.Nav.DeckHeightAt(x, 20) >= 0, $"{x}");
        }

        Assert.False(restored.Nav.StepOpen(18, 20, -1, 0) || restored.Nav.StepOpen(26, 20, 1, 0)); // an end piece without its end number has no way out
        Assert.Equal(9, Reread(restored.CaptureSnapshot()).BridgePieces.Count); // the heights worked out are kept for the next save

        // A broken entry is as good as none: the world is the one restored from entries all of which are left out, in its hash too.
        var none = Reread(live.CaptureSnapshot());
        none.BridgePieces = none.BridgePieces.Select(e => new[] { e[0] }).ToList();
        var left = World(River());
        left.ApplySnapshot(none);
        Assert.Equal(left.StateHash(), restored.StateHash());
        Assert.NotEqual(clean.StateHash(), restored.StateHash()); // the entries as they were do make a difference
    }

    [Fact]
    public void An_older_snapshots_ground_is_baked_by_the_new_rules_and_its_bridges_get_their_decks()
    {
        var live = Bridged();
        var builder = Spawn(live, "BUILDER", 11, 30, Builder);
        live.Issue(new DigTrenchCommand(1, [builder.Id], (13, 30), (13, 33)));
        Finish(live);
        var snapshot = Reread(live.CaptureSnapshot());
        Assert.NotEmpty(snapshot.GroundCosts);
        Assert.Contains(snapshot.GroundCosts, g => g[1] == NavGrid.Blocked);

        // As version 12 wrote it: cost and class alone, the port's own limits (here: everything open), no paint, no deck heights.
        snapshot.Version = 12;
        snapshot.GroundCosts = snapshot.GroundCosts.Select(g => new[] { g[0], NavGrid.Normal, g[2] }).ToList();
        snapshot.PaintedVertices = [];
        snapshot.BridgePieces = [];
        snapshot.BridgeDecks = snapshot.BridgeDecks.Select(d => new[] { d[0], 0 }).ToList();
        var restored = World(River());
        restored.ApplySnapshot(snapshot);
        AssertLikeAWholeBake(restored);
        AssertSameGround(live, restored);
        AssertBridgeSteps(restored);
        Assert.False(restored.Nav.IsPassable(12, 31)); // a bank of the trench
    }

    [Theory]
    [InlineData(false, 26, 20, 1, 0)] // the east end of a bridge along x
    [InlineData(false, 18, 20, -1, 0)] // the west end
    [InlineData(true, 20, 26, 0, 1)] // the south end of a bridge along y
    [InlineData(true, 20, 18, 0, -1)] // the north end
    public void The_lone_end_of_a_bridge_in_a_snapshot_from_before_version_13_is_left_in_the_direction_it_faces(bool alongY, int x, int y, int dx, int dy)
    {
        var live = alongY ? BridgedAlongY() : Bridged();
        var end = live.Units.Single(u => u.Stats.Works == WorksKind.Bridge && u.Position.Cell == (x, y));
        var snapshot = Reread(live.CaptureSnapshot());

        // As version 12 wrote it, with nothing of the bridge left but one end piece: no deck heights or ends, the other pieces gone.
        snapshot.Version = 12;
        snapshot.Entities = snapshot.Entities.Where(e => e.Id == end.Id || !e.Type.StartsWith("BR", StringComparison.Ordinal)).ToList();
        var kept = snapshot.Entities.FindIndex(e => e.Id == end.Id);
        Assert.True(kept >= 0);
        snapshot.WorksJobs = [[snapshot.WorksJobs[0][0], snapshot.WorksJobs[0][1], kept]];
        snapshot.BridgeDecks = [[kept, 0]];
        snapshot.BridgePieces = [];
        var restored = World(alongY ? RiverAlongX() : River());
        restored.ApplySnapshot(snapshot);

        Assert.Equal(1, Enumerable.Range(0, Size * Size).Count(c => restored.Nav.IsDeck(c % Size, c / Size))); // the trigger: this end alone
        Assert.True(restored.Nav.IsDeck(x, y));
        Assert.True(restored.Nav.StepOpen(x, y, dx, dy), "out of the end, the way it faces");
        Assert.False(restored.Nav.StepOpen(x, y, -dx, -dy), "and not the other way");
    }

    [Theory]
    [InlineData(false, 27, 20, 1, 0)] // along x a span faces east, as the east end does
    [InlineData(true, 20, 17, 0, -1)] // along y it faces north, as the north end does
    public void A_dry_span_left_outermost_on_a_narrow_bridge_in_a_snapshot_from_before_version_13_has_no_way_out(bool alongY, int x, int y, int dx, int dy)
    {
        // A narrow bridge with dry spans beside the end that is lost (x 26 and 27 east of the river, y 17 to 19 north of it); the end piece is gone.
        var live = World(alongY ? RiverAlongX() : River());
        var builder = alongY ? Spawn(live, "BUILDER", 20, 14, Builder) : Spawn(live, "BUILDER", 14, 20, Builder);
        (int X, int Y) from = alongY ? (20, 16) : (18, 20), to = alongY ? (20, 26) : (28, 20);
        live.Issue(new BuildBridgeCommand(1, [builder.Id], from, to, false));
        for (var i = 0; i < 4000 && !live.Nav.IsDeck(to.X, to.Y); i++)
            live.Step();
        Run(live, 200);
        var span = live.Units.Single(u => u.Stats.Works == WorksKind.Bridge && u.Position.Cell == (x, y));
        Assert.False(live.Nav.IsWater(x, y)); // dry, where a way out is not ruled out by the water
        Assert.Equal(alongY ? 0xC000 : 0, FootprintShape.Quarter(span.Heading)); // the trigger: it faces the way an end piece of that side does

        var kept = live.Units.Where(u => u.Stats.Works == WorksKind.Bridge && (alongY ? u.Position.Cell.Y >= 17 : u.Position.Cell.X <= 27)).Select(u => u.Id).ToHashSet();
        Assert.Equal(10, kept.Count);
        var snapshot = Reread(live.CaptureSnapshot());
        snapshot.Version = 12;
        snapshot.Entities = snapshot.Entities.Where(e => kept.Contains(e.Id) || !e.Type.StartsWith("BR", StringComparison.Ordinal)).ToList();
        var indices = snapshot.Entities.Select((e, i) => (e, i)).Where(p => kept.Contains(p.e.Id)).Select(p => p.i).ToArray();
        Assert.Equal(10, indices.Length);
        snapshot.WorksJobs = [[snapshot.WorksJobs[0][0], snapshot.WorksJobs[0][1], .. indices]];
        snapshot.BridgeDecks = indices.Select(i => new[] { i, 0 }).ToList();
        snapshot.BridgePieces = [];
        var restored = World(alongY ? RiverAlongX() : River());
        restored.ApplySnapshot(snapshot);

        Assert.True(restored.Nav.IsDeck(x, y));
        Assert.False(restored.Nav.StepOpen(x, y, dx, dy), "a span has no way out, whichever way it faces");
    }

    [Fact]
    public void A_whole_bridge_in_a_snapshot_from_before_version_13_keeps_its_ways_out_though_no_builder_is_left()
    {
        var live = World(River());
        var builder = Spawn(live, "BUILDER", 14, 20, Builder);
        live.Issue(new BuildBridgeCommand(1, [builder.Id], (18, 20), (28, 20), false));
        for (var i = 0; i < 4000 && !live.Nav.IsDeck(28, 20); i++)
            live.Step();
        Run(live, 200);

        var pieces = live.Units.Where(u => u.Stats.Works == WorksKind.Bridge).Select(u => u.Id).ToHashSet();
        Assert.Equal(11, pieces.Count);
        var snapshot = Reread(live.CaptureSnapshot());
        snapshot.Version = 12;
        snapshot.Entities = snapshot.Entities.Where(e => pieces.Contains(e.Id)).ToList(); // the builder was lost before the save
        var indices = snapshot.Entities.Select((e, i) => i).ToArray();
        snapshot.WorksJobs = [[snapshot.WorksJobs[0][0], snapshot.WorksJobs[0][1], .. indices]];
        snapshot.BuilderJobs = [];
        snapshot.BridgeDecks = indices.Select(i => new[] { i, 0 }).ToList();
        snapshot.BridgePieces = [];
        var restored = World(River());
        restored.ApplySnapshot(snapshot);

        Assert.DoesNotContain(restored.Units, u => u.Stats.Builder != null);
        Assert.True(restored.Nav.StepOpen(18, 20, -1, 0));
        Assert.True(restored.Nav.StepOpen(28, 20, 1, 0));
    }

    [Fact]
    public void A_middle_span_on_dry_ground_of_a_wide_bridge_in_a_snapshot_from_before_version_13_has_no_way_out_sideways()
    {
        // A wide bridge along y, two lanes of x 20 and 21. Its second lane's spans face east, onto their railing.
        var live = World(RiverAlongX());
        var builder = Spawn(live, "BUILDER", 20, 14, Builder);
        live.Issue(new BuildBridgeCommand(1, [builder.Id], (20, 16), (20, 26), true));
        for (var i = 0; i < 4000 && !live.Nav.IsDeck(21, 26); i++)
            live.Step();
        Run(live, 200);
        var span = live.Units.Single(u => u.Stats.Works == WorksKind.Bridge && u.Position.Cell == (21, 17));
        Assert.Equal(0, FootprintShape.Quarter(span.Heading)); // the trigger: it faces east
        Assert.False(live.Nav.IsWater(21, 17)); // and lies on dry ground, where a way out is not ruled out by the water

        // As version 12 wrote it with only the rows 16 to 18 left (three long, two wide): the span is a middle one, on the second lane.
        var kept = live.Units.Where(u => u.Stats.Works == WorksKind.Bridge && u.Position.Cell.Y <= 18).Select(u => u.Id).ToHashSet();
        Assert.Equal(6, kept.Count);
        var snapshot = Reread(live.CaptureSnapshot());
        snapshot.Version = 12;
        snapshot.Entities = snapshot.Entities.Where(e => kept.Contains(e.Id) || !e.Type.StartsWith("BR", StringComparison.Ordinal)).ToList();
        var indices = snapshot.Entities.Select((e, i) => (e, i)).Where(p => kept.Contains(p.e.Id)).Select(p => p.i).ToArray();
        Assert.Equal(6, indices.Length);
        snapshot.WorksJobs = [[snapshot.WorksJobs[0][0], snapshot.WorksJobs[0][1], .. indices]];
        snapshot.BridgeDecks = indices.Select(i => new[] { i, 0 }).ToList();
        snapshot.BridgePieces = [];
        var restored = World(RiverAlongX());
        restored.ApplySnapshot(snapshot);

        Assert.True(restored.Nav.IsDeck(21, 17));
        Assert.False(restored.Nav.StepOpen(21, 17, 1, 0), "off the deck onto its railing");
        Assert.False(restored.Nav.StepOpen(21, 17, 1, -1) || restored.Nav.StepOpen(21, 17, 1, 1));
    }

    [Fact]
    public void A_bridge_piece_a_script_gives_to_another_player_keeps_its_deck_height_and_its_way_out()
    {
        var world = Bridged();
        var end = world.Units.Single(u => u.Stats.Works == WorksKind.Bridge && u.Position.Cell == (26, 20));
        var height = world.Nav.DeckHeightAt(26, 20);
        Assert.True(world.Nav.StepOpen(26, 20, 1, 0)); // the trigger: it has a way out to lose

        var given = world.ScriptTransferUnit(end.Id, 2);
        Assert.NotNull(given);
        Assert.NotEqual(end.Id, given.Id);
        Run(world, 5);
        Assert.Equal(height, world.Nav.DeckHeightAt(26, 20));
        Assert.True(world.Nav.IsDeck(26, 20));
        Assert.True(world.Nav.StepOpen(26, 20, 1, 0));
        Assert.Equal(given.Id, world.WorksAt(26, 20)?.Id); // and the piece is still the one that stands on its cell
    }

    [Fact]
    public void On_a_map_two_margins_and_a_vertex_wide_the_airspace_is_the_one_cell_the_original_leaves()
    {
        // 49 vertices, margin 24: the original refuses a cell below 24 and from x >= 49 - 24 = 25 on, so only (24, 24) is left; counted in
        // cells (48) the margin would not be less than the map and the whole field would open.
        var world = World(Terrain((_, _) => Ground, margin: 24));
        var aircraft = Spawn(world, "HELI", 30, 30, Aircraft());
        world.Issue(new MoveCommand(1, [aircraft.Id], 0, 0));
        Run(world, 600);
        Assert.Equal((24, 24), aircraft.Position.Cell);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_building_paints_the_rock_under_it_when_its_site_goes_up_and_when_it_is_put_down_complete(bool complete)
    {
        var world = World(Rock());
        Assert.False(world.Nav.IsPassable(19, 20));
        if (complete)
        {
            world.LevelBuildingGround(world.SpawnStructure("HALL", 1, (20, 20), 0, Hall, Cells(20, 20)));
        }
        else
        {
            // Given up half way: what the site painted at its start stays, and the cells around it are baked again.
            world.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
            Run(world, 5);
            var site = world.Units.Single(u => u.TypeId == "HALL");
            Assert.True(site.UnderConstruction);
            Assert.False(world.Nav.IsPassable(19, 20)); // not before that bake
            Assert.True(world.ScriptRemoveUnit(site.Id));
            Run(world, 2);
        }

        Assert.Equal(TerrainHeights.MaterialDug, HeightsOf(world).MaterialAt(20, 20));
        Assert.True(world.Nav.IsPassable(19, 20));
        AssertLikeAWholeBake(world);
    }

    /// <summary>Flat rock on the vertices 19..22 but (21, 21): a hall's four cells at (20, 20) have a soil corner each, the cells around them are rock.</summary>
    private static TerrainHeights Rock() => Terrain((x, y) => Ground + (x == 18 ? y % 2 * 2 : 0),
        material: (x, y) => x is >= 19 and <= 22 && y is >= 19 and <= 22 && (x, y) != (21, 21) ? TerrainHeights.MaterialRock : (byte)0);

    [Fact]
    public void Rock_painted_by_a_building_stays_soil_through_a_save_though_no_height_changed()
    {
        var live = World(Rock());
        Assert.False(live.Nav.IsPassable(19, 20));
        live.Issue(new BuildCommand(1, [], "HALL", 20, 20, 0));
        for (var i = 0; i < 100 && (i == 0 || live.Units.Any(u => u.UnderConstruction)); i++)
            live.Step();
        Assert.Contains(live.Units, u => u.TypeId == "HALL" && !u.UnderConstruction);
        Assert.Empty(HeightsOf(live).Changes); // the trigger: paint alone
        Assert.True(live.Nav.IsPassable(19, 20));

        var restored = World(Rock());
        restored.ApplySnapshot(Reread(live.CaptureSnapshot()));
        Assert.Equal(live.StateHash(), restored.StateHash());
        foreach (var world in new[] { live, restored })
        {
            Assert.True(world.Nav.IsPassable(19, 20));
            // Work beside it bakes the cell again, from the materials the world has now.
            var before = HeightsOf(world).Revision;
            var builder = Spawn(world, "BUILDER", 15, 20, Builder);
            world.Issue(new FlattenCommand(1, [builder.Id], (18, 20), (18, 20)));
            Finish(world);
            Assert.NotEqual(before, HeightsOf(world).Revision);
            Assert.True(world.Nav.IsPassable(19, 20));
            AssertLikeAWholeBake(world);
        }
    }

    [Fact]
    public void An_older_snapshots_changed_vertices_count_as_painted()
    {
        // The hall levels the vertex (20, 20), a corner of the rock cell (19, 20); version 12 knew the new height, but no paint.
        TerrainHeights Bump() => Terrain((x, y) => Ground + ((x, y) == (20, 20) ? 4 : 0),
            material: (x, y) => x is >= 19 and <= 22 && y is >= 19 and <= 22 && (x, y) != (21, 21) ? TerrainHeights.MaterialRock : (byte)0);
        var live = World(Bump());
        Assert.False(live.Nav.IsPassable(19, 20));
        live.LevelBuildingGround(live.SpawnStructure("HALL", 1, (20, 20), 0, Hall, Cells(20, 20)));
        Assert.True(live.Nav.IsPassable(19, 20));
        Assert.NotEmpty(HeightsOf(live).Changes);
        var snapshot = Reread(live.CaptureSnapshot());
        Assert.NotEmpty(snapshot.GroundCosts);
        snapshot.Version = 12;
        snapshot.GroundCosts = snapshot.GroundCosts.Select(g => new[] { g[0], NavGrid.Normal, g[2] }).ToList();
        snapshot.PaintedVertices = [];
        var restored = World(Bump());
        restored.ApplySnapshot(snapshot);
        Assert.Equal(TerrainHeights.MaterialDug, HeightsOf(restored).MaterialAt(20, 20));
        Assert.True(restored.Nav.IsPassable(19, 20));
    }

    // ---------------------------------------------------------------- what the previews know

    [Fact]
    public void A_step_whose_other_cell_is_out_of_sight_is_not_copied_with_the_cell_in_sight()
    {
        // The plateau of the test below turned: its ramp leads north, so its own cells hold the steps onto the ramp.
        var world = World(Terrain((x, y) => x is >= 20 and <= 26 && y is >= 20 and <= 26 && (y >= 22 || x <= 24) ? Ground + 175 : y == 19 && x is 22 or 23 ? Ground + 90 : Ground));
        var factory = new UnitStats { MaxHp = 1000, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.Rect(2, 2), Exit = (2, 1) } };
        string? Problem(SiteKnowledge? known) => world.SiteProblem(factory, Cells(21, 22), 0, (21, 22), known);
        var known = new SiteKnowledge();
        void Follow(int ticks)
        {
            for (var i = 0; i < ticks; i++)
            {
                world.Step();
                known.Follow(world, 1);
            }
        }

        world.ScriptShowArea(1 << 1, 23, 22, 16, 10);
        Follow(70);
        Assert.Null(Problem(null));
        Assert.Null(Problem(known));
        var builder = Spawn(world, "BUILDER", 28, 15, Builder, player: 2);
        world.Issue(new FlattenCommand(2, [builder.Id], (22, 11), (22, 18)));
        for (var i = 0; i < 2000 && (i == 0 || world.TerraformJobs.Any()); i++)
            Follow(1);
        Assert.NotNull(Problem(null)); // the way down is closed

        world.ScriptShowArea(1 << 1, 22, 28, 8, 30);
        Follow(10);
        foreach (var x in new[] { 21, 22, 23 })
        {
            Assert.Equal((x, true, false), (x, world.IsCellVisible(1, x, 20), world.IsCellVisible(1, x, 19)));
            Assert.False(world.Nav.StepOpen(x, 20, 22 - x, -1)); // held by the cell in sight, closed on the map
        }

        Assert.Null(Problem(known));
        world.ScriptShowArea(1 << 1, 23, 22, 16, 30);
        Follow(10);
        Assert.NotNull(Problem(known)); // seen whole
    }

    [Fact]
    public void A_step_changed_with_one_of_its_cells_out_of_sight_stays_as_last_seen_in_the_placement_preview()
    {
        // A plateau of 32 cells, 175 above the ground (a square of 6 without its south-eastern corner), with a ramp on its eastern side at
        // the vertices (27, 22) and (27, 23). A factory on it needs the ramp: without it the way out of its door is a pocket.
        var world = World(Terrain((x, y) => x is >= 20 and <= 26 && y is >= 20 and <= 26 && (x <= 24 || y <= 24) ? Ground + 175 : x == 27 && y is 22 or 23 ? Ground + 90 : Ground));
        var factory = new UnitStats { MaxHp = 1000, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.Rect(2, 2), Exit = (2, 1) } };
        string? Problem(SiteKnowledge? known) => world.SiteProblem(factory, Cells(21, 21), 0, (21, 21), known);
        var known = new SiteKnowledge();
        void Look(int x, int y, int radius)
        {
            world.ScriptShowArea(1 << 1, x, y, radius, 10);
            for (var i = 0; i < 10; i++)
            {
                world.Step();
                known.Follow(world, 1);
            }
        }

        void Wait()
        {
            for (var i = 0; i < 60; i++)
            {
                world.Step();
                known.Follow(world, 1);
            }
        }

        Look(24, 23, 16);
        Assert.Null(Problem(null));
        Assert.Null(Problem(known));
        Wait();
        Assert.False(world.IsCellVisible(1, 26, 22));

        // The other player levels the foot of the ramp: its steps close.
        var builder = Spawn(world, "BUILDER", 30, 28, Builder, player: 2);
        world.Issue(new FlattenCommand(2, [builder.Id], (27, 22), (34, 22)));
        for (var i = 0; i < 2000 && (i == 0 || world.TerraformJobs.Any()); i++)
        {
            world.Step();
            known.Follow(world, 1);
        }

        Assert.False(world.Nav.StepOpen(27, 22, -1, 0) || world.Nav.StepOpen(26, 22, -1, 0));
        Assert.NotNull(Problem(null)); // the order's rule
        Assert.Null(Problem(known));

        // The eastern cell of the closed step in sight, the western one not.
        world.ScriptShowArea(1 << 1, 31, 22, 4, 10);
        var seen = false;
        for (var i = 0; i < 10; i++)
        {
            world.Step();
            known.Follow(world, 1);
            seen |= world.IsCellVisible(1, 27, 22);
            Assert.False(world.IsCellVisible(1, 26, 22));
        }

        Assert.True(seen);
        Assert.Null(Problem(known));
        Look(24, 23, 16);
        Assert.NotNull(Problem(known)); // seen whole, it counts
    }
}
