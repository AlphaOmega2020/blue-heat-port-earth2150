namespace Earth2150.Simulation.Navigation;

/// <summary>
/// Deterministic 8-neighbour A* on a <see cref="NavGrid"/>, over the steps the grid leaves open (<see cref="NavGrid.CanStep"/>).
/// Two kinds of start may take steps the terrain closes (<see cref="StepsFrom"/>): a unit on a closed cell leaves it straight to any open
/// neighbour, and one in a pocket (a region of fewer than <see cref="SimWorld.OpenAreaCells"/> cells) that does not hold its goal leaves
/// it straight into the region beside it.
/// Ties are broken by insertion order, so every peer computes the same path.
/// If the goal is unreachable the path leads to the reachable cell closest to it (RTS behaviour for "move there").
/// <para>Performance: per-node state lives in one struct array (one cache line per node), cell costs per movement class
/// are cached until the grid changes (<see cref="NavGrid.Version"/>), and the open list is a reused heap keyed by
/// (f, insertion order). Neighbours are visited and queued in the fixed order E, W, S, N, SE, SW, NE, NW, so the
/// paths are exactly those of the straightforward implementation (see PathfinderEquivalenceTests).</para>
/// <para>Unreachable goals: such a search explores the whole reachable area (up to <see cref="SearchLimit"/>) and returns
/// the path to the first expanded cell with the smallest heuristic. After <see cref="ShortcutAfter"/> expansions without
/// reaching the goal, the search checks reachability with connected regions (a flood fill over the open steps, cached per
/// grid version). If the goal is unreachable, the smallest heuristic of any reachable cell is known, and the search stops as soon as it expands a
/// cell with that value: no later cell can replace it, and its parent chain is final once it is expanded. The result is
/// the same path, found without exploring the rest of the area.</para>
/// </summary>
public sealed class Pathfinder
{
    private const int StraightCost = 10;
    private const int DiagonalCost = 14;

    private struct Node
    {
        public int G;
        public int From;
        public int Stamp;       // == _stamp: visited in the current search
        public int ClosedStamp; // == _stamp: expanded in the current search
    }

    private readonly NavGrid _grid;
    private Node[]? _nodes; // allocated by the first search (a pathfinder used only for regions and costs needs none)
    private readonly NodeHeap _open = new();
    private readonly byte[]?[] _costs = new byte[4][];
    private readonly int[] _costVersions = [-1, -1, -1, -1];
    private int _stamp;

    public Pathfinder(NavGrid grid)
    {
        _grid = grid;
    }

    /// <summary>The grid's cell costs for a movement class (cached until the grid changes; do not modify).</summary>
    internal byte[] CostMap(MovementClass movement) => CostsFor(movement);

    /// <summary>The grid's connected regions for a movement class (see <see cref="Region"/>; cached until the grid changes).</summary>
    internal int[] RegionMap(MovementClass movement) => RegionsFor(movement, CostsFor(movement));

    /// <summary>Max nodes expanded per search (keeps worst cases bounded).</summary>
    public int SearchLimit { get; set; } = 40_000;

    /// <summary>
    /// A cell (index y × width + x) the searches treat as closed though the grid has it open, or -1: a unit that cannot be pushed,
    /// to plan a way round it without changing the grid and so without dropping the cached costs and regions.
    /// </summary>
    public int ClosedCell { get; set; } = -1;

    /// <summary>
    /// What holds each cell for the search (null: nothing), as the original's route search sees units (Earth2150.exe 0x566D40): 0 nobody,
    /// 1 a moving unit, 2 a standing one, 3 one that cannot be pushed. Entering such a cell costs <see cref="UnitPrices"/> on top of the
    /// terrain. Units change every tick, so they are not part of the cached costs.
    /// </summary>
    public byte[]? UnitKinds { get; set; }

    /// <summary>What entering a cell held by a moving, a standing and an immovable unit adds (in the search's cost units, 10 a straight step).</summary>
    public (int Moving, int Standing, int Locked) UnitPrices { get; set; }

    /// <summary>Nodes expanded by all searches so far (profiling).</summary>
    public long TotalExpanded { get; private set; }

    /// <summary>Expansions after which a search that has not reached its goal checks whether the goal is reachable at all.</summary>
    public int ShortcutAfter { get; set; } = 64;

    // Connected regions per movement class (flood fill over the open steps), valid for one grid version, and
    // the number of cells of each region (index = region id; 0 = impassable).
    private readonly int[]?[] _regions = new int[4][];
    private readonly List<int>?[] _regionSizes = new List<int>[4];
    private readonly int[] _regionVersions = [-1, -1, -1, -1];
    private int[] _fill = [];

    /// <summary>
    /// Connected region of a cell for a movement class: 0 for impassable cells, otherwise an id shared by exactly the
    /// cells a unit of that class can reach from it (every step is open both ways or closed both ways). Cached until the
    /// grid changes. <paramref name="size"/> is the region's number of cells.
    /// </summary>
    public int Region(int x, int y, MovementClass movement, out int size)
    {
        size = 0;
        if (!_grid.InBounds(x, y))
            return 0;
        var regions = RegionsFor(movement, CostsFor(movement));
        var region = regions[y * _grid.Width + x];
        if (region != 0)
            size = _regionSizes[(int)movement & 3]![region];
        return region;
    }

    /// <summary>Copies the regions of a movement class (<see cref="Region"/>) cell by cell, and their sizes by id.</summary>
    internal void CopyRegions(MovementClass movement, int[] regions, List<int> sizes)
    {
        RegionsFor(movement, CostsFor(movement)).CopyTo(regions, 0);
        sizes.Clear();
        sizes.AddRange(_regionSizes[(int)movement & 3]!); // set by RegionsFor
    }

    private int[] RegionsFor(MovementClass movement, byte[] cost)
    {
        var index = (int)movement & 3;
        var regions = _regions[index] ??= new int[cost.Length];
        var sizes = _regionSizes[index] ??= [];
        if (_regionVersions[index] == _grid.Version)
            return regions;
        _regionVersions[index] = _grid.Version;
        Array.Clear(regions);
        sizes.Clear();
        sizes.Add(0);
        if (_fill.Length < cost.Length)
            _fill = new int[cost.Length];
        int width = _grid.Width, next = 0;
        for (var seed = 0; seed < cost.Length; seed++)
        {
            if (regions[seed] != 0 || cost[seed] == NavGrid.Blocked)
                continue;
            regions[seed] = ++next;
            int head = 0, tail = 0;
            _fill[tail++] = seed;
            while (head < tail)
            {
                var i = _fill[head++];
                var y = i / width;
                var x = i - y * width;
                var steps = _grid.OpenSteps(cost, i, x, y, movement != MovementClass.Air);
                for (var d = 0; d < 8; d++)
                {
                    if ((steps & (1 << d)) == 0)
                        continue;
                    var j = i + DirectionY[d] * width + DirectionX[d];
                    if (regions[j] != 0)
                        continue;
                    regions[j] = next;
                    _fill[tail++] = j;
                }
            }

            sizes.Add(tail);
        }

        return regions;
    }

    // The directions in the order of NavGrid.OpenSteps' bits, the order in which the searches visit the neighbours.
    internal static readonly int[] DirectionX = [1, -1, 0, 0, 1, -1, 1, -1];
    internal static readonly int[] DirectionY = [0, 0, 1, -1, 1, 1, -1, -1];

    private readonly List<int> _pocketWay = [];
    // PocketWay's visit stamps: per cell visited, per region listed (== _pocketStamp: in this call's way).
    private int[] _pocketSeen = [];
    private int[] _pocketMark = [];
    private int _pocketStamp;

    /// <summary>
    /// For a start in a pocket (an open cell whose region has fewer than <see cref="SimWorld.OpenAreaCells"/> cells): the regions a unit
    /// gets into by leaving it, and every further pocket on its way, straight across steps the terrain closes; the start's own region
    /// first. Null when there is nothing to leave or nowhere to go. Only a grid with terrain steps has such steps. The list is reused by
    /// the next call.
    /// </summary>
    internal List<int>? PocketWay(int start, MovementClass movement)
    {
        if (!_grid.HasSteps || movement == MovementClass.Air)
            return null;
        var cost = CostsFor(movement);
        var regions = RegionsFor(movement, cost);
        var sizes = _regionSizes[(int)movement & 3]!; // set by RegionsFor
        if (regions[start] == 0 || sizes[regions[start]] >= SimWorld.OpenAreaCells)
            return null;
        var width = _grid.Width;
        // A visit stamp per cell and a mark per region (this call's stamp), so a long chain of pockets costs no more than its cells.
        if (_pocketSeen.Length != cost.Length)
            _pocketSeen = new int[cost.Length];
        if (_pocketMark.Length < sizes.Count)
            _pocketMark = new int[System.Math.Max(sizes.Count, _pocketMark.Length * 2)]; // with headroom: the region count grows with the ground
        if (_pocketStamp == int.MaxValue)
        {
            Array.Clear(_pocketSeen);
            Array.Clear(_pocketMark);
            _pocketStamp = 0;
        }

        var stamp = ++_pocketStamp;
        _pocketWay.Clear();
        _pocketWay.Add(regions[start]);
        _pocketMark[regions[start]] = stamp;
        int head = 0, tail = 0;
        _fill[tail++] = start;
        _pocketSeen[start] = stamp;
        while (head < tail)
        {
            var i = _fill[head++];
            int y = i / width, x = i - y * width;
            var steps = _grid.OpenSteps(cost, i, x, y, true) | _grid.OpenStraight(cost, i, x, y);
            for (var d = 0; d < 8; d++)
            {
                if ((steps & (1 << d)) == 0)
                    continue;
                var j = i + DirectionY[d] * width + DirectionX[d];
                if (_pocketMark[regions[j]] != stamp)
                {
                    _pocketMark[regions[j]] = stamp;
                    _pocketWay.Add(regions[j]);
                }

                if (sizes[regions[j]] < SimWorld.OpenAreaCells && _pocketSeen[j] != stamp)
                {
                    _pocketSeen[j] = stamp;
                    _fill[tail++] = j;
                }
            }
        }

        return _pocketWay.Count > 1 ? _pocketWay : null;
    }

    /// <summary>
    /// The steps a search from <paramref name="start"/> may take from the cell <paramref name="i"/>, as a mask of
    /// <see cref="NavGrid.East"/> …: the open ones; from a closed start in a grid with terrain steps straight to any open neighbour;
    /// with <paramref name="pocket"/> (what this pathfinder's last <see cref="PocketWay"/> returned) also straight out of its pockets into another region.
    /// </summary>
    internal int StepsFrom(byte[] cost, int i, int x, int y, int start, MovementClass movement, List<int>? pocket)
    {
        if (i == start && cost[i] == NavGrid.Blocked && _grid.HasSteps)
            return _grid.OpenStraight(cost, i, x, y);
        var steps = _grid.OpenSteps(cost, i, x, y, movement != MovementClass.Air);
        if (pocket == null)
            return steps;
        var index = (int)movement & 3;
        int[] regions = _regions[index]!; // set by PocketWay
        if (_regionSizes[index]![regions[i]] >= SimWorld.OpenAreaCells || _pocketMark[regions[i]] != _pocketStamp) // the regions of pocket
            return steps;
        var straight = _grid.OpenStraight(cost, i, x, y) & ~steps;
        for (var d = 0; d < 4; d++)
        {
            if ((straight & (1 << d)) != 0 && regions[i + DirectionY[d] * _grid.Width + DirectionX[d]] != regions[i])
                steps |= 1 << d;
        }

        return steps;
    }

    private readonly List<int> _reachable = [];

    /// <summary>
    /// Adds the regions a search from <paramref name="start"/> can enter to <paramref name="reachable"/>: the start's own, from a closed
    /// start its straight neighbours', from a pocket left behind those of <paramref name="pocket"/>.
    /// </summary>
    internal void ReachableRegions(int start, int[] regions, List<int>? pocket, List<int> reachable)
    {
        if (pocket != null)
        {
            reachable.AddRange(pocket); // each region once (PocketWay), so no lookup; the callers clear the list first
            return;
        }

        if (regions[start] != 0)
        {
            Add(regions[start]);
            return;
        }

        int width = _grid.Width, y = start / width, x = start - y * width;
        if (x + 1 < width)
            Add(regions[start + 1]);
        if (x > 0)
            Add(regions[start - 1]);
        if (y + 1 < _grid.Height)
            Add(regions[start + width]);
        if (y > 0)
            Add(regions[start - width]);

        void Add(int region)
        {
            if (region != 0 && !reachable.Contains(region))
                reachable.Add(region);
        }
    }

    /// <summary>
    /// For a search from <paramref name="start"/>: the smallest heuristic towards the goal over every cell the search can
    /// expand (the start and <see cref="ReachableRegions"/>), or -1 if the goal is among them.
    /// </summary>
    private int SmallestReachableHeuristic(int start, int goalX, int goalY, byte[] cost, MovementClass movement, List<int>? pocket)
    {
        var regions = RegionsFor(movement, cost);
        int width = _grid.Width, height = _grid.Height;
        var sy = start / width;
        var sx = start - sy * width;
        var reachable = _reachable;
        reachable.Clear();
        ReachableRegions(start, regions, pocket, reachable);

        bool Reachable(int region) => region != 0 && reachable.Contains(region);

        if (Reachable(regions[goalY * width + goalX]))
            return -1;

        // Rings around the goal: a cell at ring r has a heuristic of at least 10 r, so the search ends once that bound
        // passes the best value found.
        var best = Heuristic(sx, sy, goalX, goalY);
        var maxRing = System.Math.Max(System.Math.Max(goalX, width - 1 - goalX), System.Math.Max(goalY, height - 1 - goalY));
        for (var ring = 1; ring <= maxRing && StraightCost * ring < best; ring++)
        {
            for (var dy = -ring; dy <= ring; dy++)
            {
                var y = goalY + dy;
                if ((uint)y >= (uint)height)
                    continue;
                var stride = dy == -ring || dy == ring ? 1 : 2 * ring;
                for (var dx = -ring; dx <= ring; dx += stride)
                {
                    var x = goalX + dx;
                    if ((uint)x >= (uint)width || !Reachable(regions[y * width + x]))
                        continue;
                    var h = Heuristic(x, y, goalX, goalY);
                    if (h < best)
                        best = h;
                }
            }
        }

        return best;
    }

    /// <summary>Cell costs of the grid for a movement class (cached until the grid changes).</summary>
    private byte[] CostsFor(MovementClass movement)
    {
        var index = (int)movement & 3;
        var costs = _costs[index] ??= new byte[_grid.Width * _grid.Height];
        if (_costVersions[index] != _grid.Version || (int)movement > 3)
        {
            _grid.FillCosts(costs, movement);
            _costVersions[index] = (int)movement > 3 ? -1 : _grid.Version;
        }

        return costs;
    }

    /// <summary>Returns the cell path from start (exclusive) to goal (inclusive), or an empty list.</summary>
    public List<(int X, int Y)> FindPath((int X, int Y) start, (int X, int Y) goal, MovementClass movement = MovementClass.Ground)
    {
        var path = new List<(int X, int Y)>();
        FindPath(start, goal, movement, path);
        return path;
    }

    /// <summary>
    /// Appends the cell path from start (exclusive) to goal (inclusive) to <paramref name="path"/> (nothing if there is none).
    /// <paramref name="weightPercent"/> is the weight of the heuristic in percent: 100 is plain A* (the path above);
    /// more is Weighted A*, which expands far fewer cells by leaning towards the goal and may return a somewhat longer
    /// path (at most the weight times the best one). Searches stay deterministic at any weight.
    /// </summary>
    public void FindPath((int X, int Y) start, (int X, int Y) goal, MovementClass movement, List<(int X, int Y)> path, int weightPercent = 100)
    {
        if (!_grid.InBounds(start.X, start.Y) || !_grid.InBounds(goal.X, goal.Y) || start == goal)
            return;
        var first = path.Count;
        if (Search(start, goal, movement, path, weightPercent, null) || PocketWay(start.Y * _grid.Width + start.X, movement) is not { } pocket)
            return;
        path.RemoveRange(first, path.Count - first);
        Search(start, goal, movement, path, weightPercent, pocket); // the goal is not in the pocket the unit stands in: out of it
    }

    /// <summary>One search; true when it reached the goal. <paramref name="pocket"/>: the pocket's way out (<see cref="PocketWay"/>), if it is taken.</summary>
    private bool Search((int X, int Y) start, (int X, int Y) goal, MovementClass movement, List<(int X, int Y)> path, int weightPercent, List<int>? pocket)
    {
        var weight = System.Math.Max(weightPercent, 100);
        var first = path.Count;

        var stamp = ++_stamp;
        var width = _grid.Width;
        var cost = CostsFor(movement);
        var nodes = _nodes ??= new Node[cost.Length];
        var open = _open;
        open.Clear();
        int goalX = goal.X, goalY = goal.Y;
        var goalIndex = goalY * width + goalX;
        var startIndex = start.Y * width + start.X;
        long order = 0;
        ref var startNode = ref nodes[startIndex];
        startNode.Stamp = stamp;
        startNode.G = 0;
        startNode.From = -1;
        var startH = Heuristic(start.X, start.Y, goalX, goalY);
        open.Push(startIndex, NodeHeap.Key(startH * weight / 100, order++));

        var best = startIndex;
        var bestH = startH;
        var expanded = 0;
        var limit = SearchLimit;
        var closed = ClosedCell;
        var kinds = UnitKinds is { } k && k.Length == cost.Length ? k : null;
        var (moving, standing, locked) = UnitPrices;
        var checkAt = System.Math.Max(ShortcutAfter, 1);
        var floorH = -1; // smallest heuristic reachable when the goal is unreachable (-1: unknown or reachable)

        while (open.TryPop(out var current))
        {
            ref var node = ref nodes[current];
            if (node.ClosedStamp == stamp)
                continue;
            node.ClosedStamp = stamp;
            if (++expanded > limit)
                break;
            if (current == goalIndex)
            {
                best = current;
                break;
            }

            var cy = current / width;
            var cx = current - cy * width;
            var h = Heuristic(cx, cy, goalX, goalY);
            if (h < bestH)
            {
                bestH = h;
                best = current;
                if (bestH == floorH)
                    break; // the goal is unreachable and nothing reachable is closer: the result is final
            }

            if (expanded == checkAt)
            {
                floorH = SmallestReachableHeuristic(startIndex, goalX, goalY, cost, movement, pocket);
                if (bestH == floorH)
                    break;
            }

            var g0 = node.G;
            var steps = StepsFrom(cost, current, cx, cy, startIndex, movement, pocket);
            for (var d = 0; d < 8; d++) // E, W, S, N, SE, SW, NE, NW
            {
                if ((steps & (1 << d)) == 0)
                    continue;
                int dx = DirectionX[d], dy = DirectionY[d];
                var next = current + dy * width + dx;
                Relax(next, cx + dx, cy + dy, g0 + (d < 4 ? StraightCost : DiagonalCost) * cost[next] / NavGrid.Normal);
            }

            void Relax(int next, int nx, int ny, int g)
            {
                if (next == closed)
                    return;
                // The goal is not priced: every way pays for it alike, and a price there only widens the search.
                if (kinds != null && kinds[next] != 0 && next != goalIndex)
                    g += kinds[next] == 1 ? moving : kinds[next] == 2 ? standing : locked;
                ref var n = ref nodes[next];
                if (n.Stamp == stamp)
                {
                    if (g >= n.G || n.ClosedStamp == stamp)
                        return;
                }
                else
                {
                    n.Stamp = stamp;
                }

                n.G = g;
                n.From = current;
                open.Push(next, NodeHeap.Key(g + Heuristic(nx, ny, goalX, goalY) * weight / 100, order++));
            }
        }

        TotalExpanded += expanded;
        for (var node = best; node != startIndex && node >= 0; node = nodes[node].From)
        {
            var y = node / width;
            path.Add((node - y * width, y));
        }

        path.Reverse(first, path.Count - first);
        CleanUp();
        return best == goalIndex;
    }

    private void CleanUp()
    {
        // Visited/closed marks are stamps of the search; clear them only when the stamp wraps.
        if (_stamp == int.MaxValue)
        {
            _stamp = 0;
            Array.Clear(_nodes!);
        }
    }

    /// <summary>Octile distance.</summary>
    private static int Heuristic(int x, int y, int goalX, int goalY)
    {
        int dx = System.Math.Abs(goalX - x), dy = System.Math.Abs(goalY - y);
        return StraightCost * (dx + dy) + (DiagonalCost - 2 * StraightCost) * System.Math.Min(dx, dy);
    }
}
