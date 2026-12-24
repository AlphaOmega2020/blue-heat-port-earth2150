using Earth2150.Simulation.Navigation;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The optimised <see cref="LayeredPathfinder"/> (cached cell costs, reused heap, connected regions across the layers for
/// unreachable goals) must return exactly the paths of the original implementation, kept here as the reference.
/// </summary>
public class LayeredPathfinderEquivalenceTests
{
    /// <summary>The original two-layer A* (PriorityQueue with (f, insertion order) priorities, no shortcuts).</summary>
    private sealed class ReferenceLayeredPathfinder
    {
        private const int TransferCost = 40;
        private static readonly (int Dx, int Dy, int Cost)[] Neighbours =
        [
            (1, 0, 10), (-1, 0, 10), (0, 1, 10), (0, -1, 10), (1, 1, 14), (-1, 1, 14), (1, -1, 14), (-1, -1, 14),
        ];

        private readonly NavGrid[] _layers;
        private readonly int _cells;
        private readonly int[] _gScore;
        private readonly int[] _cameFrom;
        private readonly int[] _visitedStamp;
        private readonly bool[] _closed;
        private int _stamp;

        public ReferenceLayeredPathfinder(NavGrid surface, NavGrid underground)
        {
            _layers = [surface, underground];
            _cells = surface.Width * surface.Height;
            _gScore = new int[_cells * 2];
            _cameFrom = new int[_cells * 2];
            _visitedStamp = new int[_cells * 2];
            _closed = new bool[_cells * 2];
        }

        public int SearchLimit { get; set; } = 40_000;

        public List<(int X, int Y, int Layer)> FindPath((int X, int Y) start, int startLayer, (int X, int Y) goal, int goalLayer,
            MovementClass movement, IReadOnlySet<int> entrances)
        {
            startLayer &= 1;
            goalLayer &= 1;
            var path = Search(start, startLayer, goal, goalLayer, movement, entrances, leavePockets: false);
            return (start == goal && startLayer == goalLayer) || (path.Count > 0 && path[^1] == (goal.X, goal.Y, goalLayer)) ||
                   !_layers[0].InBounds(start.X, start.Y) || !ReferenceSteps.InPocket(_layers[startLayer], start, movement)
                ? path
                : Search(start, startLayer, goal, goalLayer, movement, entrances, leavePockets: true);
        }

        private List<(int X, int Y, int Layer)> Search((int X, int Y) start, int startLayer, (int X, int Y) goal, int goalLayer,
            MovementClass movement, IReadOnlySet<int> entrances, bool leavePockets)
        {
            // The start's freedoms hold on its own layer.
            ReferenceSteps.Rule[] rules =
            [
                new(_layers[0], startLayer == 0 ? start : null, movement, leavePockets && startLayer == 0),
                new(_layers[1], startLayer == 1 ? start : null, movement, leavePockets && startLayer == 1),
            ];
            var path = new List<(int X, int Y, int Layer)>();
            var width = _layers[0].Width;
            if (!_layers[0].InBounds(start.X, start.Y) || !_layers[0].InBounds(goal.X, goal.Y) || (start == goal && startLayer == goalLayer))
                return path;
            var transfers = LayeredPathfinder.CanTransfer(movement) && entrances.Count > 0;

            _stamp++;
            var startIndex = startLayer * _cells + start.Y * width + start.X;
            var goalIndex = goalLayer * _cells + goal.Y * width + goal.X;
            var open = new PriorityQueue<int, (int F, long Order)>();
            long order = 0;
            Visit(startIndex, 0, -1);
            open.Enqueue(startIndex, (Heuristic(start.X, start.Y, goal), order++));

            var best = startIndex;
            var bestH = Heuristic(start.X, start.Y, goal) + (startLayer == goalLayer ? 0 : 1);
            var expanded = 0;

            while (open.TryDequeue(out var current, out _))
            {
                if (_closed[current])
                    continue;
                _closed[current] = true;
                if (++expanded > SearchLimit)
                    break;

                if (current == goalIndex)
                {
                    best = current;
                    break;
                }

                var layer = current / _cells;
                var cell = current - layer * _cells;
                int cx = cell % width, cy = cell / width;
                var h = Heuristic(cx, cy, goal) + (layer == goalLayer ? 0 : 1);
                if (h < bestH)
                {
                    bestH = h;
                    best = current;
                }

                var grid = _layers[layer];
                foreach (var (dx, dy, stepCost) in Neighbours)
                {
                    int nx = cx + dx, ny = cy + dy;
                    var cellCost = grid.Cost(nx, ny, movement);
                    if (cellCost == NavGrid.Blocked)
                        continue;
                    if (!rules[layer].Allows(cx, cy, dx, dy))
                        continue;
                    Relax(current, layer * _cells + ny * width + nx, _gScore[current] + stepCost * cellCost / NavGrid.Normal, nx, ny, goal, open, ref order);
                }

                if (transfers && entrances.Contains(cell) && _layers[1 - layer].IsPassable(cx, cy, movement))
                    Relax(current, (1 - layer) * _cells + cell, _gScore[current] + TransferCost, cx, cy, goal, open, ref order);
            }

            for (var node = best; node != startIndex && node >= 0; node = _cameFrom[node])
            {
                var layer = node / _cells;
                var cell = node - layer * _cells;
                path.Add((cell % width, cell / width, layer));
            }

            path.Reverse();
            return path;
        }

        private void Relax(int current, int next, int g, int x, int y, (int X, int Y) goal, PriorityQueue<int, (int F, long Order)> open, ref long order)
        {
            if (_visitedStamp[next] == _stamp && (g >= _gScore[next] || _closed[next]))
                return;
            Visit(next, g, current);
            open.Enqueue(next, (g + Heuristic(x, y, goal), order++));
        }

        private void Visit(int index, int g, int from)
        {
            if (_visitedStamp[index] != _stamp)
            {
                _visitedStamp[index] = _stamp;
                _closed[index] = false;
            }

            _gScore[index] = g;
            _cameFrom[index] = from;
        }

        private static int Heuristic(int x, int y, (int X, int Y) goal)
        {
            int dx = System.Math.Abs(goal.X - x), dy = System.Math.Abs(goal.Y - y);
            return 10 * (dx + dy) - 6 * System.Math.Min(dx, dy);
        }
    }

    /// <summary>
    /// Two random layers: a surface with scattered obstacles, a lake (water: hover units cross) and a cliff wall that cuts
    /// the map in two, and an underground of corridors; <paramref name="entrancePairs"/> random entrance cells.
    /// </summary>
    private static (NavGrid Surface, NavGrid Underground, HashSet<int> Entrances) RandomLayers(Random random, int size, double obstacles, int entrancePairs)
    {
        var surface = new NavGrid(size, size);
        var underground = new NavGrid(size, size, NavGrid.Blocked);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (random.NextDouble() < obstacles)
                    surface.SetTerrainCost(x, y, NavGrid.Blocked);
                else if (random.NextDouble() < 0.1)
                    surface.SetTerrainCost(x, y, 16); // steep
                if (x == size / 2 && y > 2)
                    surface.SetTerrainCost(x, y, NavGrid.Blocked); // the cliff: only the top rows connect the halves
            }
        }

        for (var y = size / 4; y < size / 2; y++)
        {
            for (var x = size / 8; x < size / 3; x++)
            {
                surface.SetWater(x, y, true);
                surface.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        // Corridors: random horizontal and vertical tunnels.
        for (var i = 0; i < size / 6; i++)
        {
            var fixedCoordinate = random.Next(size);
            int from = random.Next(size), to = random.Next(size);
            for (var c = System.Math.Min(from, to); c <= System.Math.Max(from, to); c++)
            {
                if (i % 2 == 0)
                    underground.SetTerrainCost(c, fixedCoordinate, NavGrid.Normal);
                else
                    underground.SetTerrainCost(fixedCoordinate, c, NavGrid.Normal);
            }
        }

        var entrances = new HashSet<int>();
        for (var i = 0; i < entrancePairs; i++)
        {
            // Mostly on open tunnel cells (connected entrances), some anywhere (dead ones).
            for (var attempt = 0; attempt < 50; attempt++)
            {
                var cell = random.Next(size * size);
                if (attempt < 49 && !underground.IsPassable(cell % size, cell / size))
                    continue;
                entrances.Add(cell);
                break;
            }
        }

        return (surface, underground, entrances);
    }

    [Theory]
    [InlineData(1, 48, 0.2, 3)]
    [InlineData(2, 64, 0.3, 6)]
    [InlineData(3, 96, 0.15, 1)]
    [InlineData(4, 40, 0.35, 0)]
    [InlineData(5, 80, 0.25, 12)]
    public void Paths_match_the_reference_implementation(int seed, int size, double obstacles, int entrancePairs)
    {
        var random = new Random(seed);
        var (surface, underground, entrances) = RandomLayers(random, size, obstacles, entrancePairs);
        var reference = new ReferenceLayeredPathfinder(surface, underground);
        var optimised = new LayeredPathfinder(surface, underground);
        var tight = new LayeredPathfinder(surface, underground) { SearchLimit = 500, ShortcutAfter = 1 };
        var tightReference = new ReferenceLayeredPathfinder(surface, underground) { SearchLimit = 500 };
        MovementClass[] classes = [MovementClass.Ground, MovementClass.Hover, MovementClass.Naval, MovementClass.Air];
        int changingLayer = 0, endingShort = 0, reaching = 0;
        for (var i = 0; i < 400; i++)
        {
            if (i % 50 == 25)
            {
                // The world changes between searches (caches must follow): a cell is closed or opened on either layer.
                var cell = random.Next(size * size);
                var grid = random.Next(2) == 0 ? surface : underground;
                grid.SetTerrainCost(cell % size, cell / size, grid.TerrainCost(cell % size, cell / size) == NavGrid.Blocked ? NavGrid.Normal : NavGrid.Blocked);
            }

            (int, int) start = (random.Next(size), random.Next(size)), goal = (random.Next(size), random.Next(size));
            int startLayer = random.Next(2), goalLayer = random.Next(3) == 0 ? 1 - startLayer : startLayer;
            var movement = classes[i % 7 == 0 ? 3 : i % 5 == 0 ? 2 : i % 3 == 0 ? 1 : 0];
            var expected = reference.FindPath(start, startLayer, goal, goalLayer, movement, entrances);
            Assert.Equal(expected, optimised.FindPath(start, startLayer, goal, goalLayer, movement, entrances));
            Assert.Equal(tightReference.FindPath(start, startLayer, goal, goalLayer, movement, entrances),
                tight.FindPath(start, startLayer, goal, goalLayer, movement, entrances));
            if (expected.Count == 0)
                continue;
            if (expected.Any(s => s.Layer != startLayer))
                changingLayer++;
            if (expected[^1] == (goal.Item1, goal.Item2, goalLayer))
                reaching++;
            else
                endingShort++;
        }

        // The cases the shortcuts are about all occur: paths through entrances, reached goals and unreachable ones.
        Assert.True(reaching > 20 && endingShort > 20, $"reaching {reaching}, ending short {endingShort}");
        Assert.True(entrancePairs == 0 || changingLayer >= 3, $"{changingLayer} paths change layer");
    }

    [Fact]
    public void Unreachable_goals_end_at_the_same_cell_with_far_fewer_expansions()
    {
        // A walled-in goal on the surface; the underground reaches near it but has no entrance there.
        var random = new Random(9);
        var (surface, underground, entrances) = RandomLayers(random, 96, 0.1, 4);
        for (var d = -2; d <= 2; d++)
        {
            surface.SetTerrainCost(70 + d, 70 - 2, NavGrid.Blocked);
            surface.SetTerrainCost(70 + d, 70 + 2, NavGrid.Blocked);
            surface.SetTerrainCost(70 - 2, 70 + d, NavGrid.Blocked);
            surface.SetTerrainCost(70 + 2, 70 + d, NavGrid.Blocked);
        }

        surface.SetTerrainCost(70, 70, NavGrid.Normal);
        var reference = new ReferenceLayeredPathfinder(surface, underground);
        var optimised = new LayeredPathfinder(surface, underground);
        var start = (10, 1);
        Assert.Equal(reference.FindPath(start, 0, (70, 70), 0, MovementClass.Ground, entrances),
            optimised.FindPath(start, 0, (70, 70), 0, MovementClass.Ground, entrances));
        Assert.True(optimised.TotalExpanded < 5000, $"{optimised.TotalExpanded} expansions");
    }

    [Theory]
    [InlineData(1, 48, 8)]
    [InlineData(2, 72, 3)]
    [InlineData(3, 64, 0)]
    public void Paths_over_baked_terrain_match_the_reference_implementation(int seed, int size, int entrancePairs)
    {
        var random = new Random(seed);
        var (_, underground, entrances) = RandomLayers(random, size, 0.2, entrancePairs);
        var surface = ReferenceSteps.RandomTerrain(random, size);
        Assert.False(underground.HasSteps); // the tunnels keep their corner rule
        var reference = new ReferenceLayeredPathfinder(surface, underground);
        var optimised = new LayeredPathfinder(surface, underground);
        var tight = new LayeredPathfinder(surface, underground) { SearchLimit = 500, ShortcutAfter = 1 };
        var tightReference = new ReferenceLayeredPathfinder(surface, underground) { SearchLimit = 500 };
        MovementClass[] classes = [MovementClass.Ground, MovementClass.Ground, MovementClass.Hover];
        var pockets = ReferenceSteps.PocketCells(surface, MovementClass.Ground);
        Assert.NotEmpty(pockets);
        int fromClosed = 0, outOfPockets = 0;
        for (var i = 0; i < 300; i++)
        {
            (int X, int Y) start = (random.Next(size), random.Next(size)), goal = (random.Next(size), random.Next(size));
            if (i % 4 == 0)
                start = pockets[random.Next(pockets.Count)];
            int startLayer = random.Next(4) == 0 ? 1 : 0, goalLayer = random.Next(3) == 0 ? 1 - startLayer : startLayer;
            var movement = classes[i % 3];
            var expected = reference.FindPath(start, startLayer, goal, goalLayer, movement, entrances);
            Assert.Equal(expected, optimised.FindPath(start, startLayer, goal, goalLayer, movement, entrances));
            Assert.Equal(tightReference.FindPath(start, startLayer, goal, goalLayer, movement, entrances),
                tight.FindPath(start, startLayer, goal, goalLayer, movement, entrances));
            if (startLayer == 1 || expected.Count == 0)
                continue;
            fromClosed += surface.IsPassable(start.X, start.Y, movement) ? 0 : 1;
            outOfPockets += ReferenceSteps.InPocket(surface, start, movement) && expected.Any(s => s.Layer == 0 && !ReferenceSteps.Area(surface, start, movement).Contains((s.X, s.Y))) ? 1 : 0;
        }

        Assert.True(fromClosed > 3 && outOfPockets > 3, $"from closed cells {fromClosed}, out of pockets {outOfPockets}");
    }
}
