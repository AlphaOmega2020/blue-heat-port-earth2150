using Earth2150.UI;
using Godot;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>
/// The research window and the interface tabs: their default keys against the original's table (Earth2150.exe 0x7422A8:
/// Research F2, SelectSelectedTab Alt+Z, SelectBuildTab Alt+B, SelectBuildingsTab Alt+X, SelectUnitsTab Alt+V,
/// NextPanelTab Num 7) without clashes, and the research tree's layout.
/// </summary>
public class ResearchPanelTests
{
    private static KeyBindingMap NewMap() => new(KeyActions.All);

    [Fact]
    public void Research_window_and_panel_tabs_have_the_original_keys_where_free()
    {
        var map = NewMap();
        // F2 repairs here (as F5 and F6, the original's alliance keys, save and reload here): the research window on Ctrl+F2.
        Assert.Equal(new KeyChord(Key.F2), map.Primary(KeyActions.Repair));
        Assert.Equal(new KeyChord(Key.F2, KeyMods.Ctrl), map.Primary(KeyActions.ResearchTree));
        Assert.True(map.Matches(KeyActions.ResearchTree, Key.F2, KeyMods.Ctrl));
        Assert.False(map.Matches(KeyActions.ResearchTree, Key.F2, KeyMods.None));
        Assert.False(map.Matches(KeyActions.Repair, Key.F2, KeyMods.Ctrl));

        // The interface tabs on the original's own keys.
        Assert.Equal(new KeyChord(Key.Z, KeyMods.Alt), map.Primary(KeyActions.PanelSelected));
        Assert.Equal(new KeyChord(Key.B, KeyMods.Alt), map.Primary(KeyActions.PanelBuild));
        Assert.Equal(new KeyChord(Key.X, KeyMods.Alt), map.Primary(KeyActions.PanelBuildings));
        Assert.Equal(new KeyChord(Key.V, KeyMods.Alt), map.Primary(KeyActions.PanelUnits));
        Assert.Equal(new KeyChord(Key.Kp7), map.Primary(KeyActions.PanelNext));
        // Alt makes them other chords than Stop, Build, Attack and the rally point.
        Assert.False(map.Matches(KeyActions.Stop, Key.Z, KeyMods.Alt));
        Assert.False(map.Matches(KeyActions.Attack, Key.X, KeyMods.Alt));
        Assert.False(map.Matches(KeyActions.PanelBuildings, Key.X, KeyMods.None));

        Assert.Empty(map.AllConflicts());
        foreach (var id in new[] { KeyActions.ResearchTree, KeyActions.PanelSelected, KeyActions.PanelBuild, KeyActions.PanelBuildings, KeyActions.PanelUnits,
                     KeyActions.PanelNext })
        {
            var def = map.Def(id);
            Assert.Equal(KeyScope.Commands, def.Scope); // the live HUD's (not while watching a replay)
            Assert.NotNull(def.Lan); // the install's name of the same shortcut
            Assert.False(string.IsNullOrWhiteSpace(def.Hint), id);
            Assert.Empty(map.FindConflicts(id, def.Primary));
        }
    }

    private static ResearchTreeLayout.Topic T(int id, params int[] requires) => new(id, requires);

    [Fact]
    public void Research_tree_lays_lines_along_rows_and_branches_below()
    {
        // 1 → 2 → 3, 2 → 4 (a branch), 5 alone, 6 needs 1 and a topic of another tab (99), 7 needs 99 only.
        var places = ResearchTreeLayout.Arrange([T(1), T(2, 1), T(3, 2), T(4, 2), T(5), T(6, 1, 99), T(7, 99)]);
        Assert.Equal(new ResearchTreeLayout.Place(0, 0, -1), places[1]);
        Assert.Equal(new ResearchTreeLayout.Place(1, 0, 1), places[2]);
        Assert.Equal(new ResearchTreeLayout.Place(2, 0, 2), places[3]); // the line goes on along the row
        Assert.Equal(new ResearchTreeLayout.Place(2, 1, 2), places[4]); // the branch below it
        Assert.Equal(new ResearchTreeLayout.Place(1, 2, 1), places[6]); // second child of 1, its other prerequisite on another tab
        Assert.Equal(new ResearchTreeLayout.Place(0, 3, -1), places[5]);
        Assert.Equal(new ResearchTreeLayout.Place(0, 4, -1), places[7]); // a root here: its prerequisite is on another tab
        Assert.Equal(5, ResearchTreeLayout.RowCount(places));
        Assert.Equal(3, ResearchTreeLayout.ColumnCount(places));
        // Every topic has a place of its own.
        Assert.Equal(places.Count, places.Values.Select(p => (p.Column, p.Row)).Distinct().Count());
    }

    [Fact]
    public void Research_tree_survives_loops_and_self_references()
    {
        // The rules' game-mode gates require themselves (RES_CAMPAIGN_ONLY needs RES_CAMPAIGN_ONLY); a loop through two.
        var places = ResearchTreeLayout.Arrange([T(1, 1), T(2, 3), T(3, 2), T(4, 3)]);
        Assert.Equal(4, places.Count);
        Assert.Equal(-1, places[1].Parent);
        Assert.Equal(places.Count, places.Values.Select(p => (p.Column, p.Row)).Distinct().Count());
        Assert.Empty(ResearchTreeLayout.Arrange([]));
    }
}
