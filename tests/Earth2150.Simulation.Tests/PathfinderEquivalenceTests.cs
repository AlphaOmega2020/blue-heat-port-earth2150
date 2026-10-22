using Earth2150.Simulation.Navigation;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The optimised <see cref="Pathfinder"/> (reused heap, raw grid arrays) must return exactly the paths of the original
/// implementation (PriorityQueue with (f, insertion order) priorities), kept here as the reference.
/// </summary>
public class PathfinderEquivalenceTests
{
    private static List<(int X, int Y)> ReferenceFindPath(NavGrid grid, (int X, int Y) start, (int X, int Y) goal, MovementClass movement, int searchLimit)
    {
        (int Dx, int Dy, int Cost)[] neighbours =
        [
            (1, 0, 10), (-1, 0, 10), (0, 1, 10), (0, -1, 10), (1, 1, 14), (-1, 1, 14), (1, -1, 14), (-1, -1, 14),
        ];
        static int Heuristic(int x, int y, (int X, int Y) goal)
        {
            int dx = System.Math.Abs(goal.X - x), dy = System.Math.Abs(goal.Y - y);
            return 10 * (dx + dy) + (14 - 20) * System.Math.Min(dx, dy);
        }

        var path = new List<(int X, int Y)>();
        if (!grid.InBounds(start.X, start.Y) || !grid.InBounds(goal.X, goal.Y) || start == goal)
            return path;
        var width = grid.Width;
        var cells = grid.Width * grid.Height;
        var gScore = new int[cells];
        var cameFrom = new int[cells];
        var visited = new bool[cells];
        var closed = new bool[cells];
        void Visit(int index, int g, int from)
        {
            if (!visited[index])
            {
                visited[index] = true;
                closed[index] = false;
            }

            gScore[index] = g;
            cameFrom[index] = from;
        }

        var startIndex = start.Y * width + start.X;
        var open = new PriorityQueue<int, (int F, long Order)>();
        long order = 0;
        Visit(startIndex, 0, -1);
        open.Enqueue(startIndex, (Heuristic(start.X, start.Y, goal), order++));
        var best = startIndex;
        var bestH = Heuristic(start.X, start.Y, goal);
        var expanded = 0;
        while (open.TryDequeue(out var current, out _))
        {
            if (closed[current])
                continue;
            closed[current] = true;
            if (++expanded > searchLimit)
                break;
            int cx = current % width, cy = current / width;
            if (cx == goal.X && cy == goal.Y)
            {
                best = current;
                break;
            }

            var h = Heuristic(cx, cy, goal);
            if (h < bestH)
            {
                bestH = h;
                best = current;
            }

            foreach (var (dx, dy, stepCost) in neighbours)
            {
                int nx = cx + dx, ny = cy + dy;
                var cellCost = grid.Cost(nx, ny, movement);
                if (cellCost == NavGrid.Blocked)
                    continue;
                if (dx != 0 && dy != 0 && (!grid.IsPassable(cx + dx, cy, movement) || !grid.IsPassable(cx, cy + dy, movement)))
                    continue;
                var next = ny * width + nx;
                var g = gScore[current] + stepCost * cellCost / NavGrid.Normal;
                if (visited[next] && (g >= gScore[next] || closed[next]))
                    continue;
                Visit(next, g, current);
                open.Enqueue(next, (g + Heuristic(nx, ny, goal), order++));
            }
        }

        for (var node = best; node != startIndex && node >= 0; node = cameFrom[node])
            path.Add((node % width, node / width));
        path.Reverse();
        return path;
    }

    [Fact]
    public void Paths_to_goals_across_a_river_match_the_reference_implementation()
    {
        // A river splits the map (a ford in the middle sometimes open): most goals on the far bank are unreachable for
        // ground units, while hover units cross.
        var random = new Random(5);
        const int size = 120;
        var grid = new NavGrid(size, size);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (random.NextDouble() < 0.12)
                    grid.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        for (var y = 0; y < size; y++)
        {
            for (var x = 58; x <= 61; x++)
            {
                grid.SetTerrainCost(x, y, NavGrid.Blocked);
                grid.SetWater(x, y, true);
            }
        }

        var pathfinders = new[] { new Pathfinder(grid), new Pathfinder(grid) { ShortcutAfter = 1 }, new Pathfinder(grid) { ShortcutAfter = 200, SearchLimit = 3000 } };
        for (var i = 0; i < 300; i++)
        {
            if (i % 60 == 30)
            {
                for (var x = 58; x <= 61; x++)
                    grid.SetTerrainCost(x, 60, i % 120 == 30 ? (byte)NavGrid.Normal : NavGrid.Blocked); // the ford opens and closes
            }

            var start = (random.Next(0, 58), random.Next(size));
            var goal = (random.Next(0, size), random.Next(size));
            var movement = i % 3 == 0 ? MovementClass.Hover : MovementClass.Ground;
            Assert.Equal(ReferenceFindPath(grid, start, goal, movement, 40_000), pathfinders[0].FindPath(start, goal, movement));
            Assert.Equal(ReferenceFindPath(grid, start, goal, movement, 40_000), pathfinders[1].FindPath(start, goal, movement));
            Assert.Equal(ReferenceFindPath(grid, start, goal, movement, 3000), pathfinders[2].FindPath(start, goal, movement));
        }
    }

    [Theory]
    [InlineData(1, 64, 0.25)]
    [InlineData(2, 96, 0.35)]
    [InlineData(3, 128, 0.15)]
    [InlineData(4, 48, 0.45)]
    public void Paths_match_the_reference_implementation(int seed, int size, double obstacles)
    {
        var random = new Random(seed);
        var grid = new NavGrid(size, size);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var r = random.NextDouble();
                if (r < obstacles)
                    grid.SetTerrainCost(x, y, NavGrid.Blocked);
                else if (r < obstacles + 0.1)
                    grid.SetTerrainCost(x, y, (byte)random.Next(11, 40)); // rough ground
                if (random.NextDouble() < 0.12)
                    grid.SetWater(x, y, true);
                if (random.NextDouble() < 0.03)
                    grid.Occupy(x, y, true);
            }
        }

        var pathfinder = new Pathfinder(grid);
        var limited = new Pathfinder(grid) { SearchLimit = 300 };
        // Unreachable-goal early exit checked right away, or after a few expansions (also together with the limit).
        var eager = new Pathfinder(grid) { ShortcutAfter = 1 };
        var early = new Pathfinder(grid) { ShortcutAfter = 37 };
        var earlyLimited = new Pathfinder(grid) { ShortcutAfter = 37, SearchLimit = 300 };
        var movements = Enum.GetValues<MovementClass>();
        for (var i = 0; i < 400; i++)
        {
            var start = (random.Next(-2, size + 2), random.Next(-2, size + 2));
            var goal = (random.Next(-2, size + 2), random.Next(-2, size + 2));
            var movement = movements[i % movements.Length];
            Assert.Equal(ReferenceFindPath(grid, start, goal, movement, 40_000), pathfinder.FindPath(start, goal, movement));
            var reference = ReferenceFindPath(grid, start, goal, movement, 40_000);
            var referenceLimited = ReferenceFindPath(grid, start, goal, movement, 300);
            Assert.Equal(referenceLimited, limited.FindPath(start, goal, movement));
            Assert.Equal(reference, eager.FindPath(start, goal, movement));
            Assert.Equal(reference, early.FindPath(start, goal, movement));
            Assert.Equal(referenceLimited, earlyLimited.FindPath(start, goal, movement));
            if (i % 50 == 0)
                grid.Occupy(random.Next(size), random.Next(size), true); // buildings appear between searches
        }
    }
}
