using Earth2150.Simulation.Navigation;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The step rules of the searches written out cell by cell, for the reference pathfinders (<see cref="PathfinderEquivalenceTests"/>,
/// <see cref="LayeredPathfinderEquivalenceTests"/>): no masks, no cached costs or regions. The test grids have no buildings with open corners.
/// </summary>
internal static class ReferenceSteps
{
    /// <summary>Whether a unit may step to a neighbour: passable; in a grid with terrain steps the step's own bit and nothing standing beside a diagonal, else both cells beside it passable.</summary>
    public static bool Open(NavGrid grid, int x, int y, int dx, int dy, MovementClass movement)
    {
        if (!grid.IsPassable(x + dx, y + dy, movement))
            return false;
        var diagonal = dx != 0 && dy != 0;
        if (!grid.HasSteps || movement == MovementClass.Air)
            return !diagonal || (grid.IsPassable(x + dx, y, movement) && grid.IsPassable(x, y + dy, movement));
        return grid.StepOpen(x, y, dx, dy) && (!diagonal || (!grid.IsOccupied(x + dx, y) && !grid.IsOccupied(x, y + dy)));
    }

    /// <summary>The cells a unit gets to from an open cell by open steps, the cell included (at most <paramref name="limit"/> and a few more); empty for a closed one.</summary>
    public static HashSet<(int X, int Y)> Area(NavGrid grid, (int X, int Y) cell, MovementClass movement, int limit = int.MaxValue)
    {
        var area = new HashSet<(int X, int Y)>();
        if (!grid.IsPassable(cell.X, cell.Y, movement))
            return area;
        area.Add(cell);
        var open = new Queue<(int X, int Y)>();
        open.Enqueue(cell);
        while (area.Count < limit && open.TryDequeue(out var c))
        {
            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    if ((dx != 0 || dy != 0) && !area.Contains((c.X + dx, c.Y + dy)) && Open(grid, c.X, c.Y, dx, dy, movement))
                    {
                        area.Add((c.X + dx, c.Y + dy));
                        open.Enqueue((c.X + dx, c.Y + dy));
                    }
                }
            }
        }

        return area;
    }

    /// <summary>
    /// The step rule of one search: <see cref="Open"/>; from a closed start in a grid with terrain steps straight to any open neighbour;
    /// with <paramref name="leavePockets"/> also straight out of an area of fewer than <see cref="SimWorld.OpenAreaCells"/> cells.
    /// </summary>
    public sealed class Rule(NavGrid grid, (int X, int Y)? start, MovementClass movement, bool leavePockets)
    {
        private readonly Dictionary<(int X, int Y), HashSet<(int X, int Y)>> _areas = [];

        public bool Allows(int x, int y, int dx, int dy)
        {
            var straight = dx == 0 || dy == 0;
            if (grid.HasSteps && start == (x, y) && !grid.IsPassable(x, y, movement))
                return straight && grid.IsPassable(x + dx, y + dy, movement);
            if (Open(grid, x, y, dx, dy, movement))
                return true;
            if (!leavePockets || !straight || !grid.IsPassable(x + dx, y + dy, movement))
                return false;
            if (!_areas.TryGetValue((x, y), out var area))
                _areas[(x, y)] = area = Area(grid, (x, y), movement, SimWorld.OpenAreaCells);
            return area.Count < SimWorld.OpenAreaCells && !area.Contains((x + dx, y + dy));
        }
    }

    /// <summary>Whether a search that did not reach its goal is repeated with the ways out of pockets: only from inside one, on terrain with steps.</summary>
    public static bool InPocket(NavGrid grid, (int X, int Y) start, MovementClass movement) =>
        grid.HasSteps && movement != MovementClass.Air && grid.IsPassable(start.X, start.Y, movement) && Area(grid, start, movement, SimWorld.OpenAreaCells).Count < SimWorld.OpenAreaCells;

    /// <summary>The open cells of the grid from which a unit gets to fewer than <see cref="SimWorld.OpenAreaCells"/> cells.</summary>
    public static List<(int X, int Y)> PocketCells(NavGrid grid, MovementClass movement)
    {
        var cells = new List<(int X, int Y)>();
        var seen = new HashSet<(int X, int Y)>();
        for (var y = 0; y < grid.Height; y++)
        {
            for (var x = 0; x < grid.Width; x++)
            {
                if (seen.Contains((x, y)) || !grid.IsPassable(x, y, movement))
                    continue;
                var area = Area(grid, (x, y), movement);
                seen.UnionWith(area);
                if (area.Count < SimWorld.OpenAreaCells)
                    cells.AddRange(area.OrderBy(c => c.Y).ThenBy(c => c.X));
            }
        }

        return cells;
    }

    /// <summary>A baked grid of rough random ground with lakes: closed steps, closed cells, banks and pockets.</summary>
    public static NavGrid RandomTerrain(Random random, int size)
    {
        var vertices = size + 1;
        var heights = new int[vertices * vertices];
        var water = new int[heights.Length];
        for (var i = 0; i < heights.Length; i++)
            heights[i] = 1000 + random.Next(110) + (random.Next(10) == 0 ? 80 : 0);
        // Small plateaus on level ground: open cells whose steps bend too much, so pockets that only the rule for them opens.
        for (var plateau = 0; plateau < size / 6; plateau++)
        {
            int x0 = random.Next(1, size - 6), y0 = random.Next(1, size - 6), w = random.Next(2, 5), h = random.Next(2, 5);
            for (var y = y0 - 1; y <= y0 + h; y++)
            {
                for (var x = x0 - 1; x <= x0 + w; x++)
                    heights[y * vertices + x] = x >= x0 && y >= y0 && x < x0 + w && y < y0 + h ? 1165 : 1000;
            }
        }

        for (var lake = 0; lake < size / 12; lake++)
        {
            int x0 = random.Next(size - 6), y0 = random.Next(size - 6), w = random.Next(2, 7), h = random.Next(2, 7);
            for (var y = y0; y < y0 + h; y++)
            {
                for (var x = x0; x < x0 + w; x++)
                    water[y * vertices + x] = 1200;
            }
        }

        return TerrainBake.CreateGrid(new TerrainHeights(vertices, vertices, heights, water));
    }
}
