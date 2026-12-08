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
/// shows, which must be exactly the steps a ground unit takes; with the fog on, only where every cell of the step is in sight now.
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

    /// <summary>The 5 × 5 map's visible masks with the given cells (x, y) in sight of player 0 (the cells not listed are not: explored or not).</summary>
    private static ushort[] Visible(params (int X, int Y)[] inSight)
    {
        var visible = new ushort[25];
        foreach (var (x, y) in inSight)
            visible[y * 5 + x] = 1;
        return visible;
    }

    /// <summary>The cell (<paramref name="cx"/>, <paramref name="cy"/>) and its eight neighbours.</summary>
    private static (int X, int Y)[] Around(int cx, int cy) =>
        [.. from y in Enumerable.Range(cy - 1, 3) from x in Enumerable.Range(cx - 1, 3) select (x, y)];

    [Fact]
    public void Fog_of_war_draws_an_arrow_only_where_every_cell_of_the_step_is_in_sight()
    {
        // Open ground, so only the sight decides. A cell explored but not in sight is the same as an unexplored one: it is not in the masks.
        var nav = new NavGrid(5, 5);
        // Only the standing cell in sight: none of its targets is.
        var visible = Visible((2, 2));
        Assert.Equal(0, EdgeGridMasks.North(nav, 2, 2, visible));
        Assert.Equal(0, EdgeGridMasks.South(nav, 2, 2, visible));
        // The cell to the north in sight too: that arrow, no other.
        visible = Visible((2, 2), (2, 1));
        Assert.Equal(1, EdgeGridMasks.North(nav, 2, 2, visible));
        Assert.Equal(0, EdgeGridMasks.South(nav, 2, 2, visible));
        // The north-west target in sight, not the two cells beside the diagonal: no diagonal.
        visible = Visible((2, 2), (1, 1));
        Assert.Equal(0, EdgeGridMasks.North(nav, 2, 2, visible));
        // One of the two beside it is not enough: the west arrow is drawn, the diagonal is not.
        visible = Visible((2, 2), (1, 1), (1, 2));
        Assert.Equal(2, EdgeGridMasks.North(nav, 2, 2, visible));
        // Both beside it in sight: the diagonal as the simulation has it (north, west, north-west; north-east's target is not in sight).
        visible = Visible((2, 2), (1, 1), (1, 2), (2, 1));
        Assert.Equal(1 | 2 | 4, EdgeGridMasks.North(nav, 2, 2, visible));
        // The standing cell out of sight with every neighbour in sight: nothing from it, and none of the neighbours' arrows into it.
        visible = Visible(Around(2, 2).Where(c => c != (2, 2)).ToArray());
        Assert.Equal(0, EdgeGridMasks.North(nav, 2, 2, visible));
        Assert.Equal(0, EdgeGridMasks.South(nav, 2, 2, visible));
        Assert.Equal(0, EdgeGridMasks.South(nav, 2, 1, visible) & 1);
        Assert.Equal(0, EdgeGridMasks.North(nav, 3, 3, visible) & 4);
        Assert.Equal(0, EdgeGridMasks.South(nav, 1, 1, visible) & 4);
        // Everything in sight: the same as no masks at all (fog off), the simulation's rule alone.
        visible = new ushort[25];
        Array.Fill(visible, (ushort)1);
        for (var y = 0; y < 5; y++)
        {
            for (var x = 0; x < 5; x++)
            {
                Assert.Equal(EdgeGridMasks.North(nav, x, y), EdgeGridMasks.North(nav, x, y, visible));
                Assert.Equal(EdgeGridMasks.South(nav, x, y), EdgeGridMasks.South(nav, x, y, visible));
            }
        }
    }

    [Fact]
    public void A_step_into_a_building_in_sight_is_closed_and_a_building_out_of_sight_closes_its_cell_too()
    {
        var nav = new NavGrid(5, 5);
        nav.Occupy(2, 3, true);
        // The building south of (2, 2) is in sight: the arrow into it is closed. Its diagonals south pass it (a cell beside them, in sight
        // and closed): only east stays.
        var visible = Visible(Around(2, 3));
        Assert.Equal(2, EdgeGridMasks.South(nav, 2, 2, visible));
        // The building itself out of sight (its neighbours are in sight): its cell is not drawn into and the diagonals beside it are not drawn.
        visible = Visible(Around(2, 3).Where(c => c != (2, 3)).ToArray());
        Assert.Equal(2, EdgeGridMasks.South(nav, 2, 2, visible));
        Assert.Equal(0, EdgeGridMasks.North(nav, 2, 3, visible));
        // The same building with nothing around (2, 2) in sight but (2, 2): no arrow at all.
        visible = Visible((2, 2));
        Assert.Equal(0, EdgeGridMasks.South(nav, 2, 2, visible));
    }

    [Fact]
    public void A_diagonal_between_two_buildings_in_sight_is_closed_and_open_with_their_open_corners_but_not_drawn_with_a_side_out_of_sight()
    {
        var nav = new NavGrid(5, 5);
        nav.Occupy(2, 1, true);
        nav.Occupy(1, 2, true);
        var visible = Visible((2, 2), (1, 1), (2, 1), (1, 2));
        Assert.Equal(0, EdgeGridMasks.North(nav, 2, 2, visible) & 4); // (1, 1) between the two
        // Only (2, 2) and the target in sight: the cells beside the step are not, so it is not drawn.
        visible = Visible((2, 2), (1, 1));
        Assert.Equal(0, EdgeGridMasks.North(nav, 2, 2, visible));
        // A building in sight keeps its open corner for the diagonal, as the simulation does.
        nav.SetOpenCorners(2, 1, 8);
        nav.SetOpenCorners(1, 2, 2);
        visible = Visible((2, 2), (1, 1), (2, 1), (1, 2));
        Assert.Equal(4, EdgeGridMasks.North(nav, 2, 2, visible) & 4);
        // One of the two buildings out of sight: the diagonal is not drawn, whatever its corner is.
        visible = Visible((2, 2), (1, 1), (1, 2));
        Assert.Equal(0, EdgeGridMasks.North(nav, 2, 2, visible) & 4);
        visible = Visible((2, 2), (1, 1), (2, 1));
        Assert.Equal(0, EdgeGridMasks.North(nav, 2, 2, visible) & 4);
    }

    [Fact]
    public void With_every_cell_in_sight_the_arrows_are_exactly_the_simulations_steps()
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

        var visible = new ushort[144];
        Array.Fill(visible, (ushort)1);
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
                    var mask = south ? EdgeGridMasks.South(nav, x, y, visible, 0) : EdgeGridMasks.North(nav, x, y, visible, 0);
                    var step = nav.IsPassable(x, y, MovementClass.Ground) && SimWorld.CanStepTo(nav, MovementClass.Ground, (x, y), x + dx, y + dy);
                    Assert.True(step == ((mask & bit) != 0), $"({x}, {y}) by ({dx}, {dy}): arrow {(mask & bit) != 0}, step {step}");
                }
            }
        }
    }

    [Fact]
    public void A_bridge_deck_cell_in_sight_shows_the_simulations_arrows_and_one_out_of_sight_shows_none()
    {
        // Water at (2, 2) crossed by a deck (a built bridge writes the normal cost and the deck flag, SimWorld.Works).
        var nav = new NavGrid(5, 5);
        nav.SetTerrainCost(2, 2, NavGrid.Blocked); // the water
        nav.SetTerrainCost(2, 2, NavGrid.Normal);
        nav.SetDeck(2, 2, true);
        Assert.True(nav.IsPassable(2, 2, MovementClass.Ground));
        // In sight (with its neighbours): the deck is open, the arrows are the simulation's, from it and into it.
        var visible = Visible(Around(2, 2));
        Assert.Equal(15, EdgeGridMasks.North(nav, 2, 2, visible));
        Assert.Equal(15, EdgeGridMasks.South(nav, 2, 2, visible));
        Assert.Equal(1, EdgeGridMasks.South(nav, 2, 1, visible) & 1);
        Assert.Equal(4, EdgeGridMasks.North(nav, 3, 3, visible) & 4);
        // Out of sight (every neighbour in sight): no arrow from the deck cell, none into it, and no diagonal past it.
        visible = Visible(Around(2, 2).Where(c => c != (2, 2)).ToArray());
        Assert.Equal(0, EdgeGridMasks.North(nav, 2, 2, visible));
        Assert.Equal(0, EdgeGridMasks.South(nav, 2, 2, visible));
        Assert.Equal(0, EdgeGridMasks.South(nav, 2, 1, visible) & 1);
        Assert.Equal(0, EdgeGridMasks.North(nav, 3, 3, visible) & 4);
        Assert.Equal(0, EdgeGridMasks.North(nav, 3, 2, visible) & 2);
        // A level's own deck on dry ground is no different.
        nav.SetDeck(2, 2, false);
        Assert.Equal(15, EdgeGridMasks.North(nav, 2, 2, Visible(Around(2, 2))));
    }

    [Fact]
    public void A_cell_under_a_beam_whose_tower_is_not_seen_counts_without_the_hidden_beam_even_in_sight()
    {
        // A beam occupies its cell (SimWorld.Works) without being in either tower's footprint: seeing the cell does not show it.
        var nav = new NavGrid(5, 5);
        nav.Occupy(2, 3, true);
        var beams = new byte[25];
        beams[3 * 5 + 2] = 1;
        var visible = Visible(Around(2, 3)); // (2, 2) and everything around the cell
        Assert.Equal(2, EdgeGridMasks.South(nav, 2, 2, visible)); // unmarked, in sight: closed as the simulation has it
        Assert.Equal(15, EdgeGridMasks.South(nav, 2, 2, visible, 0, beams)); // marked: open by the terrain, nothing given away
        Assert.Equal(15, EdgeGridMasks.North(nav, 2, 3, visible, 0, beams)); // and the arrows from the cell itself
        Assert.Equal(0, EdgeGridMasks.North(nav, 2, 3, visible));
        // The terrain still counts: a blocked cell under a beam stays closed.
        nav.SetTerrainCost(2, 3, NavGrid.Blocked);
        Assert.Equal(2, EdgeGridMasks.South(nav, 2, 2, visible, 0, beams));
        nav.SetTerrainCost(2, 3, NavGrid.Normal);
        // Out of sight the beam changes nothing: a cell not in sight is closed anyway.
        Assert.Equal(0, EdgeGridMasks.South(nav, 2, 2, Visible((2, 2)), 0, beams));
        Assert.Equal(0, EdgeGridMasks.North(nav, 2, 3, Visible((2, 2)), 0, beams));
    }

    [Fact]
    public void A_corner_mark_left_by_a_building_gone_opens_no_diagonal_where_only_a_hidden_beam_keeps_its_cell_occupied()
    {
        // (2, 1): blocked terrain under a building with its south-west corner open and a beam; the building is gone, the beam stays,
        // and the corner's mark with it (NavGrid.Occupy clears it only when nothing occupies the cell).
        var nav = new NavGrid(5, 5);
        nav.SetTerrainCost(2, 1, NavGrid.Blocked);
        nav.Occupy(2, 1, true);
        nav.Occupy(2, 1, true);
        nav.SetOpenCorners(2, 1, 8);
        nav.Occupy(2, 1, false);
        Assert.True(SimWorld.CanStepTo(nav, MovementClass.Ground, (2, 2), 1, 1)); // the simulation still cuts the corner

        var visible = Visible(Around(2, 2));
        Assert.Equal(2 | 4, EdgeGridMasks.North(nav, 2, 2, visible, 0)); // the beam in view: as the simulation
        var beams = new byte[25];
        beams[1 * 5 + 2] = 1;
        Assert.Equal(2, EdgeGridMasks.North(nav, 2, 2, visible, 0, beams)); // the beam hidden: no building seen there, no north-west
        nav.Occupy(2, 1, true); // another occupant in view (a beam) besides the hidden one: the mark counts again, as the simulation has it
        Assert.Equal(2 | 4, EdgeGridMasks.North(nav, 2, 2, visible, 0, beams));
    }

    [Fact]
    public void A_hidden_beam_takes_only_its_own_share_off_a_cell_in_sight()
    {
        // Beams add to the cell's occupancy as buildings and walls do (NavGrid.Occupy counts); a cell (2, 3) in sight, a hidden beam over it.
        var nav = new NavGrid(5, 5);
        var beams = new byte[25];
        beams[3 * 5 + 2] = 1;
        var visible = Visible(Around(2, 3));
        int SouthOfAbove() => EdgeGridMasks.South(nav, 2, 2, visible, 0, beams) & 1;

        nav.Occupy(2, 3, true); // the hidden beam alone: the cell counts as open ground
        Assert.Equal(1, SouthOfAbove());
        Assert.Equal(15, EdgeGridMasks.North(nav, 2, 3, visible, 0, beams));
        nav.Occupy(2, 3, true); // and a wall or building the player sees on the same cell: closed, as the simulation has it
        Assert.Equal(0, SouthOfAbove());
        Assert.Equal(0, EdgeGridMasks.North(nav, 2, 3, visible, 0, beams));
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
        // Out of sight a cell is closed, beams or none.
        visible = Visible((2, 2));
        nav.Occupy(2, 3, true);
        Assert.Equal(0, SouthOfAbove());
        beams[3 * 5 + 2] = 0;
        Assert.Equal(0, SouthOfAbove());
    }

    [Fact]
    public void A_hidden_beam_over_a_wall_or_a_beam_in_view_leaves_the_cell_as_the_player_sees_it()
    {
        // A real fence of player 1 over open ground, out of player 2's sight, every cell in sight: its beam cells are occupied for the
        // simulation and open for the player; a second occupant of a beam cell (a wall counts in the same occupancy) closes it.
        var world = FenceUp(out _);
        var nav = world.Nav;
        var visible = new ushort[48 * 48];
        Array.Fill(visible, (ushort)(1 << 2));
        var marks = Marks(world, 2);
        var (bx, by) = world.LaserLinks[0].Cells[1];
        Assert.Equal(1, marks[by * 48 + bx]);
        Assert.Equal(1, nav.OccupancyCount(bx, by));
        Assert.False(nav.IsPassable(bx, by, MovementClass.Ground)); // the simulation: closed
        Assert.Equal(15, EdgeGridMasks.North(nav, bx, by, visible, 2, marks)); // the hidden beam alone: open ground to the player
        nav.Occupy(bx, by, true);
        Assert.Equal(0, EdgeGridMasks.North(nav, bx, by, visible, 2, marks));
        Assert.Equal(0, EdgeGridMasks.South(nav, bx, by - 1, visible, 2, marks) & 1);
        nav.Occupy(bx, by, false);
        Assert.Equal(15, EdgeGridMasks.North(nav, bx, by, visible, 2, marks));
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
        // The presentation keeps a building seen before on screen (SimulationView.IsShown), and its model draws the live beams: nothing hidden.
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
