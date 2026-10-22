using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Xunit;

namespace Earth2150.Simulation.Tests;

public class SimulationTests
{
    /// <summary>40x40 map with a vertical wall at x = 20 that has a single gap at y = 35.</summary>
    private static NavGrid WalledGrid()
    {
        var grid = new NavGrid(40, 40);
        for (var y = 0; y < 40; y++)
        {
            if (y != 35)
                grid.SetTerrainCost(20, y, NavGrid.Blocked);
        }

        return grid;
    }

    [Fact]
    public void Path_goes_through_the_gap_without_cutting_corners()
    {
        var path = new Pathfinder(WalledGrid()).FindPath((5, 5), (35, 5));
        Assert.Equal((35, 5), path[^1]);
        Assert.Contains((20, 35), path);
        Assert.DoesNotContain(path, c => c.X == 20 && c.Y != 35);
    }

    [Fact]
    public void Unreachable_goal_leads_to_the_closest_reachable_cell()
    {
        var grid = new NavGrid(20, 20);
        for (var i = 0; i < 20; i++)
            grid.SetTerrainCost(10, i, NavGrid.Blocked);
        var path = new Pathfinder(grid).FindPath((2, 10), (15, 10));
        Assert.Equal((9, 10), path[^1]);
    }

    [Fact]
    public void Units_reach_their_targets_and_spread_out()
    {
        var world = new SimWorld(WalledGrid(), seed: 1);
        var ids = Enumerable.Range(0, 6).Select(i => world.SpawnUnit("TEST", 1, FixVec2.CellCenter(3 + i, 3)).Id).ToList();
        world.Issue(new MoveCommand(1, ids, 30, 10));
        world.Step();
        Assert.All(world.Units, u => Assert.True(u.IsMoving));
        for (var i = 0; i < 120 * SimWorld.TicksPerSecond && world.Units.Any(u => u.IsMoving); i++)
            world.Step();

        Assert.All(world.Units, u => Assert.False(u.IsMoving));
        Assert.All(world.Units, u => Assert.True(u.Position.Cell.X >= 28));
        Assert.Equal(6, world.Units.Select(u => u.Position.Cell).Distinct().Count());
    }

    [Fact]
    public void Movement_classes_use_their_own_passability()
    {
        // A lake (x 10..19) across the map except a land bridge at y = 38, and a cliff wall at x = 30 with no gap.
        var grid = new NavGrid(40, 40);
        for (var y = 0; y < 40; y++)
        {
            for (var x = 10; x < 20 && y != 38; x++)
            {
                grid.SetTerrainCost(x, y, NavGrid.Blocked);
                grid.SetWater(x, y, true);
            }

            grid.SetTerrainCost(30, y, NavGrid.Blocked);
        }

        var finder = new Pathfinder(grid);
        var ground = finder.FindPath((2, 5), (25, 5), MovementClass.Ground);
        var hover = finder.FindPath((2, 5), (25, 5), MovementClass.Hover);
        var air = finder.FindPath((2, 5), (35, 5), MovementClass.Air);
        var groundOverCliff = finder.FindPath((25, 5), (35, 5), MovementClass.Ground);

        Assert.Contains(ground, c => c.Y == 38); // detour over the land bridge
        Assert.True(hover.Count < 30); // straight across the water
        Assert.Equal((35, 5), air[^1]); // flies over the cliff
        Assert.NotEqual((35, 5), groundOverCliff.LastOrDefault()); // ground cannot pass the wall
    }

    [Fact]
    public void Stacked_units_spread_apart()
    {
        var world = new SimWorld(new NavGrid(20, 20), seed: 1);
        for (var i = 0; i < 8; i++)
            world.SpawnUnit("TEST", 1, FixVec2.CellCenter(10, 10));
        for (var i = 0; i < 200; i++)
            world.Step();

        var units = world.Units.ToList();
        var minimum = Fix.MaxValue;
        for (var i = 0; i < units.Count; i++)
        {
            for (var j = i + 1; j < units.Count; j++)
                minimum = Fix.Min(minimum, (units[i].Position - units[j].Position).Length);
        }

        Assert.True(minimum > Fix.FromRatio(55, 100), $"closest pair {minimum}");
    }

    [Fact]
    public void Commands_from_other_players_are_ignored()
    {
        var world = new SimWorld(new NavGrid(10, 10), seed: 1);
        var unit = world.SpawnUnit("TEST", owner: 1, FixVec2.CellCenter(1, 1));
        world.Issue(new MoveCommand(2, [unit.Id], 8, 8));
        world.Step();
        Assert.False(unit.IsMoving);
    }

    [Fact]
    public void Identical_command_streams_produce_identical_state()
    {
        ulong Run()
        {
            var world = new SimWorld(WalledGrid(), seed: 42);
            var ids = Enumerable.Range(0, 10).Select(i => world.SpawnUnit("TEST", 1, FixVec2.CellCenter(2 + i % 5, 2 + i / 5)).Id).ToList();
            for (var tick = 0; tick < 1200; tick++)
            {
                if (tick == 0) world.Issue(new MoveCommand(1, ids, 36, 30));
                if (tick == 300) world.Issue(new MoveCommand(1, ids.Take(5).ToList(), 5, 38));
                if (tick == 500) world.Issue(new StopCommand(1, ids.Skip(8).ToList()));
                world.Step();
            }

            return world.StateHash();
        }

        Assert.Equal(Run(), Run());
    }
}
