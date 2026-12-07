using Earth2150.Controls;
using Earth2150.Simulation.Navigation;
using Earth2150.UI;
using Godot;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>
/// The original's edge grid: its key (Earth2150.exe's table: translateShortcutShowEdgeGrid on Alt+G) and the arrows each cell
/// shows, which must be exactly the steps a ground unit takes.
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
