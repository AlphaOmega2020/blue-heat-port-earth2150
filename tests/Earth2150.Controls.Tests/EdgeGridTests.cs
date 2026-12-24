using Earth2150.Controls;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Godot;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>
/// The original's edge grid: its key (Earth2150.exe's table: translateShortcutShowEdgeGrid on Alt+G) and the arrows each cell
/// shows, which must be exactly the steps a ground unit takes; with the fog on, the player's copy of the grid: every cell as the
/// player last saw it, nothing where a cell of the step was never seen.
/// </summary>
public class EdgeGridTests
{
    [Fact]
    public void Edge_grid_is_on_the_original_alt_g_without_taking_g_or_ctrl_g()
    {
        var map = new KeyBindingMap(KeyActions.All);
        Assert.Equal(new KeyChord(Key.G, KeyMods.Alt), map.Primary(KeyActions.EdgeGrid));
        Assert.True(map.Matches(KeyActions.EdgeGrid, Key.G, KeyMods.Alt));
        Assert.False(map.Matches(KeyActions.EdgeGrid, Key.G, KeyMods.None));
        Assert.False(map.Matches(KeyActions.Designer, Key.G, KeyMods.Alt));
        Assert.False(map.Matches(KeyActions.Escort, Key.G, KeyMods.Alt));
        Assert.Equal("translateShortcutShowEdgeGrid", KeyActions.All.Single(a => a.Id == KeyActions.EdgeGrid).Lan);
    }

    [Fact]
    public void The_held_edge_grid_follows_the_modifier_rule_of_a_key_press_including_a_shift_chord_bound_elsewhere()
    {
        // The HUD asks KeyBindingMap.ModsMatch every frame while the key is down (GameHud.EdgeGrid.Held); Matches uses the same rule.
        var map = new KeyBindingMap(KeyActions.All);
        var altG = new KeyChord(Key.G, KeyMods.Alt);
        Assert.True(map.ModsMatch(altG, KeyMods.Alt));
        Assert.True(map.ModsMatch(altG, KeyMods.Alt | KeyMods.Shift)); // Shift is ignored while no other action has Alt+Shift+G
        Assert.False(map.ModsMatch(altG, KeyMods.None));
        Assert.False(map.ModsMatch(altG, KeyMods.Alt | KeyMods.Ctrl));
        Assert.False(map.ModsMatch(altG, KeyMods.Ctrl));
        // Another action takes Alt+Shift+G: holding Alt+Shift+G is that action's, not the grid's; Alt+G still is the grid's.
        map.Set(KeyActions.Designer, 0, new KeyChord(Key.G, KeyMods.Alt | KeyMods.Shift));
        Assert.False(map.ModsMatch(altG, KeyMods.Alt | KeyMods.Shift));
        Assert.True(map.ModsMatch(altG, KeyMods.Alt));
        Assert.Equal(map.Matches(KeyActions.EdgeGrid, Key.G, KeyMods.Alt | KeyMods.Shift), map.ModsMatch(altG, KeyMods.Alt | KeyMods.Shift));
        Assert.True(map.ModsMatch(map.Primary(KeyActions.Designer), KeyMods.Alt | KeyMods.Shift));
        Assert.False(map.ModsMatch(map.Primary(KeyActions.Designer), KeyMods.Alt)); // a chord with Shift needs it
    }

    [Fact]
    public void Open_ground_shows_every_arrow_and_the_map_edge_none_outwards()
    {
        var nav = new NavGrid(5, 5);
        Assert.Equal(15, EdgeGridMasks.North(nav, 2, 2));
        Assert.Equal(15, EdgeGridMasks.South(nav, 2, 2));
        Assert.Equal(0, EdgeGridMasks.North(nav, 0, 0)); // nothing north or west of the corner
        Assert.Equal(1 | 2 | 4, EdgeGridMasks.South(nav, 0, 0)); // south, east, south-east; not south-west
    }

    [Fact]
    public void A_closed_cell_shows_nothing_and_closes_the_diagonals_past_it()
    {
        var nav = new NavGrid(5, 5);
        nav.SetTerrainCost(2, 1, NavGrid.Blocked);
        Assert.Equal(0, EdgeGridMasks.North(nav, 2, 1));
        Assert.Equal(0, EdgeGridMasks.South(nav, 2, 1));
        // From (2, 2): north closed, and both upper diagonals pass the closed cell's side; west stays.
        Assert.Equal(2, EdgeGridMasks.North(nav, 2, 2));
        Assert.Equal(15, EdgeGridMasks.South(nav, 2, 2));
    }

    [Fact]
    public void A_building_corner_the_mesh_keeps_open_shows_its_diagonal()
    {
        var nav = new NavGrid(5, 5);
        nav.Occupy(2, 1, true);
        nav.SetOpenCorners(2, 1, 8); // its south-west corner
        Assert.Equal(2 | 4, EdgeGridMasks.North(nav, 2, 2)); // west, and north-west past the open corner; not north-east
    }

    [Fact]
    public void On_baked_terrain_the_grid_shows_exactly_the_steps_a_vehicle_can_take()
    {
        const int size = 40;
        var random = new Random(3);
        var heights = Enumerable.Range(0, (size + 1) * (size + 1)).Select(_ => 1000 + random.Next(110)).ToArray();
        var water = heights.Select((_, i) => i % (size + 1) is > 10 and < 16 && i / (size + 1) is > 10 and < 16 ? 1200 : 0).ToArray();
        var nav = TerrainBake.CreateGrid(new TerrainHeights(size + 1, size + 1, heights, water));
        for (var i = 0; i < 20; i++)
            nav.Occupy(random.Next(size), random.Next(size), true);
        var copy = Copy(nav, null, All(nav));
        int open = 0, closedSteps = 0;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                int north = 0, south = 0;
                if (nav.IsPassable(x, y))
                {
                    bool Can(int dx, int dy) => SimWorld.CanStepTo(nav, MovementClass.Ground, (x, y), x + dx, y + dy);
                    north = (Can(0, -1) ? 1 : 0) | (Can(-1, 0) ? 2 : 0) | (Can(-1, -1) ? 4 : 0) | (Can(1, -1) ? 8 : 0);
                    south = (Can(0, 1) ? 1 : 0) | (Can(1, 0) ? 2 : 0) | (Can(1, 1) ? 4 : 0) | (Can(-1, 1) ? 8 : 0);
                    open++;
                    closedSteps += !nav.StepOpen(x, y, -1, 0) && nav.IsPassable(x - 1, y) ? 1 : 0;
                }

                Assert.Equal((x, y, north, south), (x, y, EdgeGridMasks.North(nav, x, y), EdgeGridMasks.South(nav, x, y)));
                Assert.Equal((x, y, north, south), (x, y, North(copy, nav, x, y), South(copy, nav, x, y)));
            }
        }

        Assert.True(open > 500 && closedSteps > 10, $"open cells {open}, closed steps between open cells {closedSteps}");
    }

    [Fact]
    public void A_step_changed_with_a_cell_of_it_out_of_sight_is_drawn_as_last_seen()
    {
        // A bank down to 1000 at vertex column 7 (columns 5 and 6 at 1265 and 1230): levelled to 1165 under cells 5 and 6, it closes the step from cell 8 to 7.
        const int vertices = 49;
        var heights = Enumerable.Range(0, vertices * vertices).Select(i => (i % vertices) switch { < 5 => 1200, 5 => 1265, 6 => 1230, _ => 1000 }).ToArray();
        var terrain = new TerrainHeights(vertices, vertices, heights);
        var world = new SimWorld(TerrainBake.CreateGrid(terrain), seed: 11) { Heights = terrain };
        var nav = world.Nav;
        var vision = world.VisionFor(SimWorld.SurfaceLayer);
        void Settle()
        {
            for (var i = 0; i < 2 * SimWorld.VisionInterval; i++)
                world.Step();
        }

        world.SpawnUnit("WATCHER", 2, FixVec2.CellCenter(12, 11), stats: Watcher); // sees cell 8 of its row, not 7 (asserted below)
        var second = world.SpawnUnit("WATCHER", 2, FixVec2.CellCenter(9, 11), stats: Watcher);
        Settle();
        Assert.True(vision.IsVisible(2, 7, 11) && vision.IsVisible(2, 8, 11));
        var memory = new EdgeGridMemory(SimWorld.SurfaceLayer);
        memory.Follow(world, 2);
        int West() => EdgeGridMasks.North(memory.Cells, 48, 48, 8, 11) & 2;
        int East() => EdgeGridMasks.South(memory.Cells, 48, 48, 7, 11) & 2;
        Assert.Equal((2, 2), (West(), East()));

        Assert.True(world.ScriptRemoveUnit(second.Id));
        Settle();
        Assert.Equal((false, true), (vision.IsVisible(2, 7, 11), vision.IsVisible(2, 8, 11)));
        world.LevelGroundUnder([(5, 10), (6, 10), (5, 11), (6, 11)], (5, 10));
        Assert.True(nav.IsPassable(7, 11));
        Assert.False(nav.StepOpen(8, 11, -1, 0)); // the trigger: closed on the map
        memory.Follow(world, 2);
        Assert.Equal((2, 2), (West(), East()));

        world.SpawnUnit("WATCHER", 2, FixVec2.CellCenter(9, 11), stats: Watcher);
        Settle();
        memory.Follow(world, 2);
        Assert.Equal((0, 0), (West(), East())); // seen whole
    }

    [Fact]
    public void A_step_whose_cells_were_never_in_sight_together_is_not_drawn()
    {
        var terrain = new TerrainHeights(49, 49, Enumerable.Repeat(1000, 49 * 49).ToArray());
        var world = new SimWorld(TerrainBake.CreateGrid(terrain), seed: 11) { Heights = terrain };
        var vision = world.VisionFor(SimWorld.SurfaceLayer);
        var memory = new EdgeGridMemory(SimWorld.SurfaceLayer);
        (bool Seven, bool Eight) Look(int watcherX)
        {
            var watcher = world.SpawnUnit("WATCHER", 2, FixVec2.CellCenter(watcherX, 11), stats: Watcher);
            for (var i = 0; i < 2 * SimWorld.VisionInterval; i++)
                world.Step();
            memory.Follow(world, 2);
            var seen = (vision.IsVisible(2, 7, 11), vision.IsVisible(2, 8, 11));
            Assert.True(world.ScriptRemoveUnit(watcher.Id));
            return seen;
        }

        int East(int x) => EdgeGridMasks.South(memory.Cells, 48, 48, x, 11) & 2;
        Assert.Equal((false, true), Look(12));
        Assert.Equal((true, false), Look(3));
        Assert.True(world.Nav.StepOpen(8, 11, -1, 0));
        Assert.Equal((2, 0, 2), (East(6), East(7), East(8))); // both cells known, the step between them not
        Assert.Equal((true, true), Look(9));
        Assert.Equal((2, 2, 2), (East(6), East(7), East(8)));
    }

    [Fact]
    public void A_diagonal_a_bridge_out_of_sight_closes_is_drawn_as_last_seen()
    {
        var terrain = new TerrainHeights(49, 49, Enumerable.Repeat(1000, 49 * 49).ToArray());
        var world = new SimWorld(TerrainBake.CreateGrid(terrain), seed: 11) { Heights = terrain };
        var nav = world.Nav;
        world.SpawnUnit("WATCHER", 2, FixVec2.CellCenter(20, 20), stats: Watcher);
        for (var i = 0; i < 2 * SimWorld.VisionInterval; i++)
            world.Step();
        var vision = world.VisionFor(SimWorld.SurfaceLayer);
        // At the rim of its sight: both ends of a diagonal in view and one cell beside it not, the northern or the other one.
        foreach (var (dx, northHidden) in new[] { (-1, false), (-1, true), (1, false), (1, true) })
        {
            var (x, y) = All(nav).First(c => c.X is > 1 and < 46 && c.Y > 1 && vision.IsVisible(2, c.X, c.Y) && vision.IsVisible(2, c.X + dx, c.Y - 1) &&
                                             vision.IsVisible(2, c.X, c.Y - 1) == !northHidden && vision.IsVisible(2, c.X + dx, c.Y) == northHidden);
            var side = northHidden ? (X: x, Y: y - 1) : (X: x + dx, Y: y);
            var bit = dx < 0 ? 4 : 8;
            var cells = Around(x, y);
            foreach (var seenBefore in new[] { true, false })
            {
                var memory = new EdgeGridMemory(SimWorld.SurfaceLayer);
                if (seenBefore)
                {
                    world.ScriptShowArea(1 << 2, x, y, 4, 5);
                    for (var i = 0; i < 2 * SimWorld.VisionInterval && !cells.All(c => vision.IsVisible(2, c.X, c.Y)); i++)
                        world.Step();
                    Assert.All(cells, c => Assert.True(vision.IsVisible(2, c.X, c.Y)));
                    memory.Follow(world, 2);
                    for (var i = 0; i < 20 + 2 * SimWorld.VisionInterval; i++)
                        world.Step();
                }

                Assert.False(vision.IsVisible(2, side.X, side.Y));
                nav.SetDeck(side.X, side.Y, true);
                Assert.False(nav.StepOpen(x, y, dx, -1)); // the trigger
                memory.Follow(world, 2);
                Assert.Equal(seenBefore ? bit : 0, EdgeGridMasks.North(memory.Cells, 48, 48, x, y) & bit); // never seen whole: not drawn
                nav.SetDeck(side.X, side.Y, false);
            }
        }
    }

    /// <summary>The player's copy of the listed cells (<see cref="EdgeGridMasks.Seen"/> of the live grid, with the hidden beams given); the others never seen.</summary>
    private static ushort[] Copy(NavGrid nav, byte[]? beams, params (int X, int Y)[] seen)
    {
        var cells = new ushort[nav.Width * nav.Height];
        foreach (var (x, y) in seen)
            cells[y * nav.Width + x] = EdgeGridMasks.Seen(nav, x, y, beams);
        return cells;
    }

    /// <summary>Every cell of the grid.</summary>
    private static (int X, int Y)[] All(NavGrid nav) =>
        [.. from y in Enumerable.Range(0, nav.Height) from x in Enumerable.Range(0, nav.Width) select (x, y)];

    /// <summary>The cell (<paramref name="cx"/>, <paramref name="cy"/>) and its eight neighbours.</summary>
    private static (int X, int Y)[] Around(int cx, int cy) =>
        [.. from y in Enumerable.Range(cy - 1, 3) from x in Enumerable.Range(cx - 1, 3) select (x, y)];

    private static int North(ushort[] cells, NavGrid nav, int x, int y) => EdgeGridMasks.North(cells, nav.Width, nav.Height, x, y);

    private static int South(ushort[] cells, NavGrid nav, int x, int y) => EdgeGridMasks.South(cells, nav.Width, nav.Height, x, y);

    [Fact]
    public void The_players_copy_draws_a_step_only_where_every_cell_of_it_is_known()
    {
        // Open ground, so only what the player knows decides. A cell never seen is unknown: nothing from it, nothing into it.
        var nav = new NavGrid(5, 5);
        // Only the standing cell known: none of its targets is.
        var copy = Copy(nav, null, (2, 2));
        Assert.Equal(0, North(copy, nav, 2, 2));
        Assert.Equal(0, South(copy, nav, 2, 2));
        // The cell to the north known too: that arrow, no other.
        copy = Copy(nav, null, (2, 2), (2, 1));
        Assert.Equal(1, North(copy, nav, 2, 2));
        Assert.Equal(0, South(copy, nav, 2, 2));
        // The north-west target known, not the two cells beside the diagonal: no diagonal.
        copy = Copy(nav, null, (2, 2), (1, 1));
        Assert.Equal(0, North(copy, nav, 2, 2));
        // One of the two beside it is not enough: the west arrow is drawn, the diagonal is not.
        copy = Copy(nav, null, (2, 2), (1, 1), (1, 2));
        Assert.Equal(2, North(copy, nav, 2, 2));
        // Both beside it known: the diagonal as the simulation has it (north, west, north-west; north-east's target is unknown).
        copy = Copy(nav, null, (2, 2), (1, 1), (1, 2), (2, 1));
        Assert.Equal(1 | 2 | 4, North(copy, nav, 2, 2));
        // The standing cell unknown with every neighbour known: nothing from it, and none of the neighbours' arrows into it.
        copy = Copy(nav, null, Around(2, 2).Where(c => c != (2, 2)).ToArray());
        Assert.Equal(0, North(copy, nav, 2, 2));
        Assert.Equal(0, South(copy, nav, 2, 2));
        Assert.Equal(0, South(copy, nav, 2, 1) & 1);
        Assert.Equal(0, North(copy, nav, 3, 3) & 4);
        Assert.Equal(0, South(copy, nav, 1, 1) & 4);
        // Everything known: the same as the live grid, the simulation's rule alone.
        copy = Copy(nav, null, All(nav));
        for (var y = 0; y < 5; y++)
        {
            for (var x = 0; x < 5; x++)
            {
                Assert.Equal(EdgeGridMasks.North(nav, x, y), North(copy, nav, x, y));
                Assert.Equal(EdgeGridMasks.South(nav, x, y), South(copy, nav, x, y));
            }
        }
    }

    [Fact]
    public void A_remembered_cell_shows_what_it_showed_when_last_seen_not_what_it_is_now()
    {
        var nav = new NavGrid(5, 5);
        var copy = Copy(nav, null, All(nav));
        // A building put up after the player saw the ground: the copy still shows open ground, the live grid does not.
        nav.Occupy(2, 3, true);
        Assert.Equal(15, South(copy, nav, 2, 2));
        Assert.Equal(15, North(copy, nav, 2, 3));
        Assert.Equal(2, EdgeGridMasks.South(nav, 2, 2));
        // Seen with the building: closed, the diagonals south past it too; the building gone since, the copy keeps it closed.
        copy = Copy(nav, null, All(nav));
        nav.Occupy(2, 3, false);
        Assert.Equal(2, South(copy, nav, 2, 2));
        Assert.Equal(0, North(copy, nav, 2, 3));
        Assert.Equal(15, EdgeGridMasks.South(nav, 2, 2));
    }

    [Fact]
    public void A_diagonal_between_two_buildings_is_closed_and_open_with_their_open_corners_but_not_drawn_with_a_side_unknown()
    {
        var nav = new NavGrid(5, 5);
        nav.Occupy(2, 1, true);
        nav.Occupy(1, 2, true);
        var copy = Copy(nav, null, (2, 2), (1, 1), (2, 1), (1, 2));
        Assert.Equal(0, North(copy, nav, 2, 2) & 4); // (1, 1) between the two
        // A building seen keeps its open corner for the diagonal, as the simulation does.
        nav.SetOpenCorners(2, 1, 8);
        nav.SetOpenCorners(1, 2, 2);
        copy = Copy(nav, null, (2, 2), (1, 1), (2, 1), (1, 2));
        Assert.Equal(4, North(copy, nav, 2, 2) & 4);
        // One of the two buildings never seen: the diagonal is not drawn, whatever its corner is.
        Assert.Equal(0, North(Copy(nav, null, (2, 2), (1, 1), (1, 2)), nav, 2, 2) & 4);
        Assert.Equal(0, North(Copy(nav, null, (2, 2), (1, 1), (2, 1)), nav, 2, 2) & 4);
        // A corner marked on a cell nothing occupies counts for nothing (the simulation reads marks only on an occupied cell).
        var bare = new NavGrid(5, 5);
        bare.SetOpenCorners(2, 1, 8);
        Assert.Equal(0, EdgeGridMasks.Seen(bare, 2, 1) >> 4);
    }

    [Fact]
    public void With_every_cell_known_the_arrows_are_exactly_the_simulations_steps()
    {
        var nav = new NavGrid(12, 12);
        var random = new Random(2107);
        for (var i = 0; i < 30; i++)
            nav.SetTerrainCost(random.Next(12), random.Next(12), NavGrid.Blocked);
        for (var i = 0; i < 12; i++)
        {
            int x = random.Next(12), y = random.Next(12);
            nav.Occupy(x, y, true);
            nav.SetOpenCorners(x, y, (byte)random.Next(16));
        }

        var copy = Copy(nav, null, All(nav));
        (int Dx, int Dy, bool South, int Bit)[] arrows =
        [
            (0, -1, false, 1), (-1, 0, false, 2), (-1, -1, false, 4), (1, -1, false, 8),
            (0, 1, true, 1), (1, 0, true, 2), (1, 1, true, 4), (-1, 1, true, 8),
        ];
        for (var y = 0; y < 12; y++)
        {
            for (var x = 0; x < 12; x++)
            {
                foreach (var (dx, dy, south, bit) in arrows)
                {
                    var step = nav.IsPassable(x, y, MovementClass.Ground) && SimWorld.CanStepTo(nav, MovementClass.Ground, (x, y), x + dx, y + dy);
                    var live = south ? EdgeGridMasks.South(nav, x, y) : EdgeGridMasks.North(nav, x, y);
                    var remembered = south ? South(copy, nav, x, y) : North(copy, nav, x, y);
                    Assert.True(step == ((live & bit) != 0), $"live ({x}, {y}) by ({dx}, {dy}): arrow {(live & bit) != 0}, step {step}");
                    Assert.True(step == ((remembered & bit) != 0), $"copy ({x}, {y}) by ({dx}, {dy}): arrow {(remembered & bit) != 0}, step {step}");
                }
            }
        }
    }

    [Fact]
    public void A_bridge_deck_cell_seen_shows_the_simulations_arrows_and_is_marked_as_a_deck()
    {
        // Water at (2, 2) crossed by a deck (a built bridge writes the normal cost and the deck flag, SimWorld.Works).
        var nav = new NavGrid(5, 5);
        nav.SetTerrainCost(2, 2, NavGrid.Blocked); // the water
        nav.SetTerrainCost(2, 2, NavGrid.Normal);
        nav.SetDeck(2, 2, true);
        Assert.True(nav.IsPassable(2, 2, MovementClass.Ground));
        Assert.NotEqual(0, EdgeGridMasks.Seen(nav, 2, 2) & EdgeGridMasks.Deck); // the quads lie flat at the deck's height
        Assert.Equal(0, EdgeGridMasks.Seen(nav, 2, 1) & EdgeGridMasks.Deck);
        // Seen (with its neighbours): the deck is open, the arrows are the simulation's, from it and into it.
        var copy = Copy(nav, null, Around(2, 2));
        Assert.Equal(15, North(copy, nav, 2, 2));
        Assert.Equal(15, South(copy, nav, 2, 2));
        Assert.Equal(1, South(copy, nav, 2, 1) & 1);
        Assert.Equal(4, North(copy, nav, 3, 3) & 4);
        // Never seen (every neighbour seen): no arrow from the deck cell, none into it, and no diagonal past it.
        copy = Copy(nav, null, Around(2, 2).Where(c => c != (2, 2)).ToArray());
        Assert.Equal(0, North(copy, nav, 2, 2));
        Assert.Equal(0, South(copy, nav, 2, 2));
        Assert.Equal(0, South(copy, nav, 2, 1) & 1);
        Assert.Equal(0, North(copy, nav, 3, 3) & 4);
        Assert.Equal(0, North(copy, nav, 3, 2) & 2);
    }

    [Fact]
    public void A_cell_under_a_beam_whose_tower_is_not_seen_counts_without_the_hidden_beam()
    {
        // A beam occupies its cell (SimWorld.Works) without being in either tower's footprint: seeing the cell does not show it.
        var nav = new NavGrid(5, 5);
        nav.Occupy(2, 3, true);
        var beams = new byte[25];
        beams[3 * 5 + 2] = 1;
        Assert.Equal(2, South(Copy(nav, null, Around(2, 3)), nav, 2, 2)); // the beam in view: closed as the simulation has it
        var copy = Copy(nav, beams, Around(2, 3));
        Assert.Equal(15, South(copy, nav, 2, 2)); // hidden: open by the terrain, nothing given away
        Assert.Equal(15, North(copy, nav, 2, 3)); // and the arrows from the cell itself
        // The terrain still counts: a blocked cell under a beam stays closed.
        nav.SetTerrainCost(2, 3, NavGrid.Blocked);
        Assert.Equal(2, South(Copy(nav, beams, Around(2, 3)), nav, 2, 2));
    }

    [Fact]
    public void A_building_under_a_hidden_beam_shows_its_open_corners_and_takes_them_with_it()
    {
        // Player 1's beam from (6, 6) to (14, 14), out of player 2's sight, crosses a building on (10, 10) with every corner open. The
        // grid needs no rule of its own for a mark under a hidden beam: the simulation leaves none once the building is gone (issue #115).
        var world = WorksWorld();
        var nav = world.Nav;
        IReadOnlyList<(int X, int Y)> cell = [(0, 0)];
        IReadOnlyList<byte> corners = [15];
        var post = new UnitStats
        {
            MaxHp = 100, Speed = Fix.Zero,
            Structure = new StructureStats { Footprint = new FootprintShape([cell, cell, cell, cell], [corners, corners, corners, corners]) },
        };
        var building = world.SpawnStructure("POST", 1, (10, 10), 0, post);
        var a = world.SpawnStructure("TOWER", 1, (6, 6), 0, Tower);
        var b = world.SpawnStructure("TOWER", 1, (14, 14), 0, Tower);
        world.LinkLaserTowers(a.Id, b.Id);
        world.Step();
        var marks = Marks(world, 2);
        Assert.Equal(1, marks[10 * 48 + 10]);
        Assert.Equal(2, nav.OccupancyCount(10, 10));
        // From (10, 9): east, and south-east and south-west past the building's two north corners; not south into it.
        Assert.Equal(2 | 4 | 8, South(Copy(nav, marks, All(nav)), nav, 10, 9));

        // The building gone, the beam alone is left on the cell; the ground under it blocked, so that only a mark could open a diagonal.
        Assert.True(world.ScriptRemoveUnit(building.Id));
        Assert.Equal(1, nav.OccupancyCount(10, 10));
        Assert.Equal(0, nav.OpenCorners(10, 10)); // all four corners, not only the two north ones seen from (10, 9)
        nav.SetTerrainCost(10, 10, NavGrid.Blocked);
        Assert.Equal(2, South(Copy(nav, marks, All(nav)), nav, 10, 9)); // the beam hidden: no building there, no diagonal past it
        Assert.Equal(2, South(Copy(nav, null, All(nav)), nav, 10, 9)); // and the same with the beam in view
    }

    [Fact]
    public void A_hidden_beam_takes_only_its_own_share_off_a_cell_seen()
    {
        // Beams add to the cell's occupancy as buildings and walls do (NavGrid.Occupy counts); a cell (2, 3) seen, a hidden beam over it.
        var nav = new NavGrid(5, 5);
        var beams = new byte[25];
        beams[3 * 5 + 2] = 1;
        int SouthOfAbove() => South(Copy(nav, beams, Around(2, 3)), nav, 2, 2) & 1;

        nav.Occupy(2, 3, true); // the hidden beam alone: the cell counts as open ground
        Assert.Equal(1, SouthOfAbove());
        nav.Occupy(2, 3, true); // and a wall or building the player sees on the same cell: closed, as the simulation has it
        Assert.Equal(0, SouthOfAbove());
        Assert.False(nav.IsPassable(2, 3, MovementClass.Ground));
        nav.Occupy(2, 3, false);
        nav.Occupy(2, 3, false);

        // Two hidden beams crossing: both counted, the cell is open; a third thing (a visible beam) keeps it closed.
        beams[3 * 5 + 2] = 2;
        nav.Occupy(2, 3, true);
        nav.Occupy(2, 3, true);
        Assert.Equal(2, nav.OccupancyCount(2, 3));
        Assert.Equal(1, SouthOfAbove());
        nav.Occupy(2, 3, true);
        Assert.Equal(0, SouthOfAbove());
        // The terrain still closes it.
        nav.Occupy(2, 3, false);
        nav.Occupy(2, 3, false);
        nav.Occupy(2, 3, false);
        nav.SetTerrainCost(2, 3, NavGrid.Blocked);
        Assert.Equal(0, SouthOfAbove());
        nav.SetTerrainCost(2, 3, NavGrid.Normal);
        Assert.Equal(0, nav.OccupancyCount(2, 3));
        Assert.Equal(1, SouthOfAbove()); // a count above the occupancy takes it to nothing, not below
    }

    [Fact]
    public void A_hidden_beam_over_a_wall_or_a_beam_in_view_leaves_the_cell_as_the_player_sees_it()
    {
        // A real fence of player 1 over open ground, out of player 2's sight, every cell seen: its beam cells are occupied for the
        // simulation and open for the player; a second occupant of a beam cell (a wall counts in the same occupancy) closes it.
        var world = FenceUp(out _);
        var nav = world.Nav;
        var marks = Marks(world, 2);
        var (bx, by) = world.LaserLinks[0].Cells[1];
        Assert.Equal(1, marks[by * 48 + bx]);
        Assert.Equal(1, nav.OccupancyCount(bx, by));
        Assert.False(nav.IsPassable(bx, by, MovementClass.Ground)); // the simulation: closed
        Assert.Equal(15, North(Copy(nav, marks, All(nav)), nav, bx, by)); // the hidden beam alone: open ground to the player
        nav.Occupy(bx, by, true);
        var copy = Copy(nav, marks, All(nav));
        Assert.Equal(0, North(copy, nav, bx, by));
        Assert.Equal(0, South(copy, nav, bx, by - 1) & 1);
        nav.Occupy(bx, by, false);
        Assert.Equal(15, North(Copy(nav, marks, All(nav)), nav, bx, by));
    }

    [Fact]
    public void The_copy_follows_the_cells_in_sight_and_keeps_the_others_as_last_seen()
    {
        var world = WorksWorld();
        var nav = world.Nav;
        var watcher = world.SpawnUnit("WATCHER", 2, FixVec2.CellCenter(12, 11), stats: Watcher);
        for (var i = 0; i < 2 * SimWorld.VisionInterval; i++)
            world.Step();
        var vision = world.VisionFor(SimWorld.SurfaceLayer);
        Assert.True(vision.IsVisible(2, 13, 11));
        Assert.False(vision.IsVisible(2, 40, 40));

        var memory = new EdgeGridMemory(SimWorld.SurfaceLayer);
        memory.Follow(world, 2);
        Assert.Equal(2, memory.Player);
        Assert.Equal(EdgeGridMasks.Known | EdgeGridMasks.Open, memory.Cells[11 * 48 + 13]);
        Assert.Equal(0, memory.Cells[40 * 48 + 40]); // never seen
        Assert.True(memory.TakeChanged(out var x0, out var y0, out var x1, out var y1));
        Assert.True(x0 <= 13 && x1 >= 13 && y0 <= 11 && y1 >= 11);
        Assert.False(memory.TakeChanged(out _, out _, out _, out _));

        // A building put up out of sight: the copy does not change (a change out of sight is no change of the copy).
        var revision = memory.Revision;
        nav.Occupy(40, 40, true);
        memory.Follow(world, 2);
        Assert.Equal(revision, memory.Revision);
        Assert.Equal(0, memory.Cells[40 * 48 + 40]);
        Assert.False(memory.TakeChanged(out _, out _, out _, out _));

        // One put up in sight: the copy takes it at once (the layer's grid changed), and only that cell changed.
        nav.Occupy(13, 11, true);
        memory.Follow(world, 2);
        Assert.NotEqual(revision, memory.Revision);
        Assert.Equal(EdgeGridMasks.Known, memory.Cells[11 * 48 + 13]);
        Assert.True(memory.TakeChanged(out x0, out y0, out x1, out y1));
        Assert.Equal((13, 11, 13, 11), (x0, y0, x1, y1));

        // The watcher gone: its cells leave sight and keep what they showed; the building torn down unseen changes nothing.
        Assert.True(world.ScriptRemoveUnit(watcher.Id));
        for (var i = 0; i < 2 * SimWorld.VisionInterval; i++)
            world.Step();
        Assert.False(vision.IsVisible(2, 13, 11));
        nav.Occupy(13, 11, false);
        revision = memory.Revision;
        memory.Follow(world, 2);
        Assert.Equal(revision, memory.Revision);
        Assert.Equal(EdgeGridMasks.Known, memory.Cells[11 * 48 + 13]);
        Assert.Equal(0, EdgeGridMasks.North(memory.Cells, 48, 48, 13, 11)); // still drawn as closed

        // Another player starts it over with nothing known; no player keeps nothing.
        memory.Follow(world, 1);
        Assert.Equal(1, memory.Player);
        Assert.Equal(0, memory.Cells[11 * 48 + 13]);
        memory.Follow(world, -1);
        Assert.All(memory.Cells.ToArray(), c => Assert.Equal(0, c));
    }

    [Fact]
    public void A_deck_in_sight_is_copied_with_its_height_and_a_deck_changed_out_of_sight_changes_nothing_in_the_copy()
    {
        var world = WorksWorld();
        var nav = world.Nav;
        var heights = new Dictionary<(int, int), float>();
        var heightsVersion = 0;
        float DeckAt(int x, int y) => heights.TryGetValue((x, y), out var h) ? h : float.NaN;
        int Index(int x, int y) => y * 48 + x;
        void Settle()
        {
            for (var i = 0; i < 2 * SimWorld.VisionInterval; i++)
                world.Step();
        }

        void Follow(EdgeGridMemory copy) => copy.Follow(world, 2, null, null, DeckAt, () => heightsVersion);

        var watcher = world.SpawnUnit("WATCHER", 2, FixVec2.CellCenter(12, 11), stats: Watcher);
        Settle();
        var vision = world.VisionFor(SimWorld.SurfaceLayer);
        Assert.True(vision.IsVisible(2, 13, 11));
        Assert.True(vision.IsVisible(2, 14, 11));
        Assert.False(vision.IsVisible(2, 40, 40));

        // A deck in sight, its height laid: both are copied.
        nav.SetDeck(13, 11, true);
        heights[(13, 11)] = 2.5f;
        heightsVersion++;
        var memory = new EdgeGridMemory(SimWorld.SurfaceLayer);
        Follow(memory);
        Assert.NotEqual(0, memory.Cells[Index(13, 11)] & EdgeGridMasks.Deck);
        Assert.Equal(2.5f, memory.DeckHeights[Index(13, 11)]);
        Assert.True(float.IsNaN(memory.DeckHeights[Index(12, 11)])); // no deck there
        Assert.True(float.IsNaN(memory.DeckHeights[Index(40, 40)])); // never seen

        // The grid marks a cell as a deck a frame before the presentation lays it: the cell is read again when the heights change.
        nav.SetDeck(14, 11, true);
        Follow(memory);
        Assert.NotEqual(0, memory.Cells[Index(14, 11)] & EdgeGridMasks.Deck);
        Assert.True(float.IsNaN(memory.DeckHeights[Index(14, 11)]));
        memory.TakeChanged(out _, out _, out _, out _);
        var revision = memory.Revision;
        heights[(14, 11)] = 1.5f;
        heightsVersion++;
        Follow(memory);
        Assert.Equal(1.5f, memory.DeckHeights[Index(14, 11)]);
        Assert.NotEqual(revision, memory.Revision);
        Assert.True(memory.TakeChanged(out var x0, out var y0, out var x1, out var y1));
        Assert.Equal((14, 11, 14, 11), (x0, y0, x1, y1));

        // The cells leave sight: a deck lowered, one built where none was and one pulled down, all out of sight, change nothing in the copy.
        Assert.True(world.ScriptRemoveUnit(watcher.Id));
        Settle();
        Assert.False(vision.IsVisible(2, 13, 11));
        Follow(memory);
        memory.TakeChanged(out _, out _, out _, out _);
        revision = memory.Revision;
        heights[(13, 11)] = 4f;
        nav.SetDeck(14, 11, false);
        heights.Remove((14, 11));
        nav.SetDeck(40, 40, true);
        heights[(40, 40)] = 3f;
        heightsVersion++;
        Follow(memory);
        Assert.Equal(revision, memory.Revision);
        Assert.False(memory.TakeChanged(out _, out _, out _, out _));
        Assert.Equal(2.5f, memory.DeckHeights[Index(13, 11)]);
        Assert.NotEqual(0, memory.Cells[Index(13, 11)] & EdgeGridMasks.Deck);
        Assert.Equal(1.5f, memory.DeckHeights[Index(14, 11)]);
        Assert.NotEqual(0, memory.Cells[Index(14, 11)] & EdgeGridMasks.Deck);
        Assert.Equal(0, memory.Cells[Index(40, 40)]); // never seen: no deck in the copy
        Assert.True(float.IsNaN(memory.DeckHeights[Index(40, 40)]));

        // Seen again, the copy takes the deck as it is now.
        world.SpawnUnit("WATCHER", 2, FixVec2.CellCenter(12, 11), stats: Watcher);
        Settle();
        Follow(memory);
        Assert.Equal(4f, memory.DeckHeights[Index(13, 11)]);
        Assert.Equal(0, memory.Cells[Index(14, 11)] & EdgeGridMasks.Deck);
        Assert.True(float.IsNaN(memory.DeckHeights[Index(14, 11)]));
    }

    [Fact]
    public void The_copy_starts_over_for_another_world_or_when_forgotten()
    {
        var world = WorksWorld();
        world.SpawnUnit("WATCHER", 2, FixVec2.CellCenter(12, 11), stats: Watcher);
        for (var i = 0; i < 2 * SimWorld.VisionInterval; i++)
            world.Step();
        var memory = new EdgeGridMemory(SimWorld.SurfaceLayer);
        memory.Follow(world, 2);
        Assert.NotEqual(0, memory.Cells[11 * 48 + 13]);

        // Another world of the same size and the same player (a reload): nothing is known of it until it is seen.
        var other = WorksWorld();
        memory.Follow(other, 2);
        Assert.Equal(2, memory.Player);
        Assert.All(memory.Cells.ToArray(), c => Assert.Equal(0, c));

        // Forgotten (the world is stepped behind a loading screen): nothing known, nobody followed, and the next follow starts from sight.
        memory.Follow(world, 2);
        Assert.NotEqual(0, memory.Cells[11 * 48 + 13]);
        var revision = memory.Revision;
        memory.Forget();
        Assert.Equal(-1, memory.Player);
        Assert.NotEqual(revision, memory.Revision);
        Assert.All(memory.Cells.ToArray(), c => Assert.Equal(0, c));
        revision = memory.Revision;
        memory.Forget(); // nothing followed: nothing to do
        Assert.Equal(revision, memory.Revision);
        memory.Follow(world, 2);
        Assert.NotEqual(0, memory.Cells[11 * 48 + 13]);
    }

    [Fact]
    public void The_copy_reads_the_beams_again_when_what_the_screen_shows_changes()
    {
        // Player 1's fence; a watcher of player 2 sees the beam cells of the middle link (14-18) from (16, 11).
        var world = FenceUp(out _);
        world.SpawnUnit("WATCHER", 2, FixVec2.CellCenter(16, 11), stats: Watcher);
        for (var i = 0; i < 2 * SimWorld.VisionInterval; i++)
            world.Step();
        var link = world.LaserLinks.Single(l => l.Cells.Contains((16, 10)));
        Assert.True(world.VisionFor(SimWorld.SurfaceLayer).IsVisible(2, 16, 10));
        var shown = true;
        var shownVersion = 0;
        var memory = new EdgeGridMemory(SimWorld.SurfaceLayer);
        memory.Follow(world, 2, _ => shown, () => shownVersion);
        Assert.Equal(0, memory.Cells[10 * 48 + 16] & EdgeGridMasks.Open); // the towers on screen: the beam is seen, the cell closed
        // The towers leave the screen without a new vision (radar, a layer switch): read again only when the presentation says so.
        shown = false;
        memory.Follow(world, 2, _ => shown, () => shownVersion);
        Assert.Equal(0, memory.Cells[10 * 48 + 16] & EdgeGridMasks.Open);
        shownVersion++;
        memory.Follow(world, 2, _ => shown, () => shownVersion);
        Assert.Equal(EdgeGridMasks.Open, memory.Cells[10 * 48 + 16] & EdgeGridMasks.Open);
        Assert.All(link.Cells, c => Assert.Equal(1, memory.HiddenBeams[c.Y * 48 + c.X]));
    }

    private static readonly UnitStats Tower = new()
    {
        MaxHp = 100, Cost = 100, BuildTicks = 40, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.LaserWall,
    };

    private static readonly UnitStats Watcher = new() { MaxHp = 200, Speed = Fix.Zero, SightRadius = 4 };

    /// <summary>48 × 48 open ground; player 1 has the money.</summary>
    private static SimWorld WorksWorld()
    {
        var nav = new NavGrid(48, 48);
        var world = new SimWorld(nav, seed: 11)
        {
            StatsResolver = blueprint => blueprint switch
            {
                "TOWER" => Tower,
                "WATCHER" => Watcher,
                _ => new UnitStats { MaxHp = 100 },
            },
        };
        world.SetMoney(1, 2000);
        return world;
    }

    /// <summary>What <see cref="EdgeGridMasks.MarkHiddenBeams"/> finds for the player on the layer (the buffer starts dirty: it is cleared), the towers on the player's screen given by <paramref name="towerShown"/> or, without it, by sight.</summary>
    private static byte[] Marks(SimWorld world, int player, int layer = SimWorld.SurfaceLayer, Func<int, bool>? towerShown = null)
    {
        var nav = world.NavFor(layer);
        var marks = new byte[nav.Width * nav.Height];
        Array.Fill(marks, (byte)0xFF);
        EdgeGridMasks.MarkHiddenBeams(world, nav, layer, player, marks, towerShown);
        return marks;
    }

    private static int Marked(byte[] marks, byte mark) => marks.Count(m => m == mark);

    /// <summary>Player 1's fence of four posts (10, 14, 18, 22 on row 10), its beams active.</summary>
    private static SimWorld FenceUp(out List<Unit> towers)
    {
        var world = WorksWorld();
        world.Issue(new BuildWallCommand(1, [], (10, 10), (22, 10), "TOWER"));
        for (var i = 0; i < 100; i++)
            world.Step();
        towers = world.Units.Where(u => u.Stats.Works == WorksKind.LaserWall).OrderBy(u => u.Position.X.Raw).ToList();
        Assert.Equal(4, towers.Count);
        Assert.Equal(3, world.LaserLinks.Count);
        Assert.All(world.LaserLinks, l => Assert.True(l.Active));
        return world;
    }

    [Fact]
    public void The_beam_cells_of_a_fence_whose_tower_is_not_seen_are_marked_and_not_the_towers_cells()
    {
        var world = FenceUp(out var towers);
        // Another player with no sight of the posts: all three beams.
        var marks = Marks(world, 2);
        Assert.False(world.IsVisibleTo(2, towers[0]));
        var beamCells = world.LaserLinks.SelectMany(l => l.Cells).Select(c => c.Y * 48 + c.X).Order().ToList();
        Assert.Equal(9, beamCells.Count);
        Assert.Equal(beamCells, Enumerable.Range(0, 48 * 48).Where(i => marks[i] == 1).ToList());
        Assert.Equal(9, marks.Count(m => m != 0));
        Assert.All(towers, t => Assert.Equal(0, marks[t.Position.Cell.Y * 48 + t.Position.Cell.X]));
        // The fence's owner and its ally see it all along.
        Assert.All(Marks(world, 1), m => Assert.Equal(0, m));
        world.Scripting.SetRelation(1, 2, Simulation.Scripting.Relation.Ally);
        world.Scripting.SetRelation(2, 1, Simulation.Scripting.Relation.Ally);
        Assert.All(Marks(world, 2), m => Assert.Equal(0, m));
        // On the other layer the fence is no part of the grid.
        Assert.All(Marks(world, 3, SimWorld.UndergroundLayer), m => Assert.Equal(0, m));
    }

    [Fact]
    public void A_beam_whose_tower_is_seen_is_not_marked_and_the_others_still_are()
    {
        var world = FenceUp(out var towers);
        // A watcher of player 2 near the first posts (sight 4): it sees the posts at 10 and 14, not the ones at 18 and 22.
        world.SpawnUnit("WATCHER", 2, FixVec2.CellCenter(12, 11), stats: Watcher);
        for (var i = 0; i < 2 * SimWorld.VisionInterval; i++)
            world.Step();
        Assert.True(world.IsVisibleTo(2, towers[0]));
        Assert.True(world.IsVisibleTo(2, towers[1]));
        Assert.False(world.IsVisibleTo(2, towers[2]));
        Assert.False(world.IsVisibleTo(2, towers[3]));
        var marks = Marks(world, 2);
        var hiddenLinks = 0;
        foreach (var link in world.LaserLinks)
        {
            var tower = world.Find(link.TowerA);
            Assert.NotNull(tower); // an active link's towers stand (a link is dropped with its tower, SimWorld.UpdateLaserBeams)
            var seen = world.IsVisibleTo(2, tower);
            hiddenLinks += seen ? 0 : 1;
            Assert.All(link.Cells, c => Assert.Equal(seen ? 0 : 1, marks[c.Y * 48 + c.X]));
        }

        // Link 18-22 has no tower in sight, so it is hidden whichever of its posts draws it; link 10-14 has both in sight.
        Assert.InRange(hiddenLinks, 1, 2);
        Assert.Equal(3 * hiddenLinks, Marked(marks, 1));
        Assert.Equal(1, marks[10 * 48 + 20]);
        Assert.Equal(0, marks[10 * 48 + 12]);
    }

    [Fact]
    public void A_beam_whose_tower_is_out_of_sight_but_remembered_on_screen_is_not_marked()
    {
        var world = FenceUp(out var towers);
        Assert.False(world.IsVisibleTo(2, towers[0]));
        Assert.False(world.IsVisibleTo(2, towers[1]));
        // The presentation keeps a building seen before on its layer (SimulationView.IsShownOnItsLayer), and its model draws the live
        // beam over every cell in sight: nothing hidden.
        var remembered = new HashSet<int>(towers.Select(t => t.Id));
        Assert.All(Marks(world, 2, towerShown: remembered.Contains), m => Assert.Equal(0, m));
        // Only the towers the screen shows count: link by link, a link is hidden unless both the tower that draws it (TowerA) and the
        // partner its beam is aimed at (TowerB) are shown.
        var shownLink = world.LaserLinks[0];
        bool Shown(int id) => id == shownLink.TowerA || id == shownLink.TowerB;
        var marks = Marks(world, 2, towerShown: Shown);
        bool LinkShown(LaserLink l) => Shown(l.TowerA) && Shown(l.TowerB);
        Assert.All(shownLink.Cells, c => Assert.Equal(world.LaserLinks.Count(l => !LinkShown(l) && l.Cells.Contains(c)), marks[c.Y * 48 + c.X]));
        Assert.Equal(world.LaserLinks.Where(l => !LinkShown(l)).Sum(l => l.Cells.Count), marks.Sum(m => (int)m));
    }

    [Fact]
    public void A_beam_whose_tower_is_not_on_screen_is_marked_whatever_sight_says()
    {
        var world = FenceUp(out var towers);
        var beamCells = world.LaserLinks.SelectMany(l => l.Cells).Select(c => c.Y * 48 + c.X).Order().ToList();
        // Nothing shown: all three beams, the same as for a tower out of sight.
        var marks = Marks(world, 2, towerShown: _ => false);
        Assert.Equal(beamCells, Enumerable.Range(0, 48 * 48).Where(i => marks[i] == 1).ToList());
        Assert.Equal(9, marks.Count(m => m != 0));
        // The presentation's answer decides, not sight: the owner sees its fence, yet with no tower on its screen the beams count as hidden.
        Assert.True(world.IsVisibleTo(1, towers[0]));
        Assert.Equal(9, Marks(world, 1, towerShown: _ => false).Count(m => m != 0));
        Assert.All(Marks(world, 1), m => Assert.Equal(0, m));

        // The model draws no beam to a partner never shown: with TowerA on the screen but TowerB not, the link's cells count as hidden.
        var link = world.LaserLinks[0];
        var linkCells = link.Cells.Select(c => c.Y * 48 + c.X).ToList();
        Assert.All(linkCells, i => Assert.Equal(1, Marks(world, 2, towerShown: id => id == link.TowerA)[i]));
        Assert.All(linkCells, i => Assert.Equal(0, Marks(world, 2, towerShown: id => id == link.TowerA || id == link.TowerB)[i]));
    }

    [Fact]
    public void Every_arrow_is_a_step_the_pathfinder_takes_and_no_other()
    {
        var nav = new NavGrid(12, 12);
        var random = new Random(107);
        for (var i = 0; i < 40; i++)
            nav.SetTerrainCost(random.Next(12), random.Next(12), NavGrid.Blocked);
        nav.Occupy(5, 5, true);
        nav.SetOpenCorners(5, 5, 1 | 4);
        var pathfinder = new Pathfinder(nav);
        (int Dx, int Dy, bool South, int Bit)[] arrows =
        [
            (0, -1, false, 1), (-1, 0, false, 2), (-1, -1, false, 4), (1, -1, false, 8),
            (0, 1, true, 1), (1, 0, true, 2), (1, 1, true, 4), (-1, 1, true, 8),
        ];
        for (var y = 0; y < 12; y++)
        {
            for (var x = 0; x < 12; x++)
            {
                if (!nav.IsPassable(x, y))
                    continue;
                foreach (var (dx, dy, south, bit) in arrows)
                {
                    var mask = south ? EdgeGridMasks.South(nav, x, y) : EdgeGridMasks.North(nav, x, y);
                    var path = nav.InBounds(x + dx, y + dy) ? pathfinder.FindPath((x, y), (x + dx, y + dy)) : [];
                    var oneStep = path.Count == 1 && path[0] == (x + dx, y + dy);
                    Assert.True(oneStep == ((mask & bit) != 0), $"({x}, {y}) by ({dx}, {dy}): arrow {(mask & bit) != 0}, path {string.Join(" ", path)}");
                }
            }
        }
    }
}
