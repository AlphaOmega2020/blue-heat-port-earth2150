namespace Earth2150.Simulation.Navigation;

/// <summary>
/// Deterministic 8-neighbour A* over two stacked <see cref="NavGrid"/>s of the same size: layer 0 (surface) and layer 1
/// (underground). Inside a layer it moves exactly like <see cref="Pathfinder"/>; at entrance cells it may also change
/// layer in place for <see cref="TransferCost"/>. Ties are broken by insertion order. If the goal is unreachable the path
/// leads to the reachable cell closest to it (on either layer; on a tie the one on the goal's layer).
/// <para>Performance (same paths as the straightforward implementation, see LayeredPathfinderEquivalenceTests): per-node
/// state in one struct array, the cell costs and connected regions of each layer from <see cref="Pathfinder"/> (cached
/// per grid version), and a reused heap keyed by (f, insertion order). Unreachable goals: after
/// <see cref="ShortcutAfter"/> expansions the search works out which regions it can reach at all (the start's, and
/// across every entrance whose cell is open on both layers, the other layer's region there, until nothing is added). If
/// the goal is not among them, the smallest heuristic of any reachable cell is known, and the search stops as soon as it
/// expands a cell with that value: nothing later can replace it, and its parent chain is final once it is expanded.</para>
/// </summary>
public sealed class LayeredPathfinder
{
    /// <summary>Cost of riding an entrance's lift, in the same units as one straight step (10).</summary>
    public const int TransferCost = 40;

    private const int StraightCost = 10;
    private const int DiagonalCost = 14;

    private struct Node
    {
        public int G;
        public int From;
        public int Stamp;       // == _stamp: visited in the current search
        public int ClosedStamp; // == _stamp: expanded in the current search
    }

    private readonly NavGrid[] _layers;
    private readonly Pathfinder[] _maps; // cell costs and connected regions of each layer
    private readonly int _cells;
    private Node[]? _nodes;
    private int[] _entranceStamp = [];
    private readonly NodeHeap _open = new();
    private readonly List<int>[] _reachable = [[], []];
    private int _stamp;

    public LayeredPathfinder(NavGrid surface, NavGrid underground)
        : this(surface, underground, new Pathfinder(surface), new Pathfinder(underground))
    {
    }

    /// <summary>
    /// With the layers' own pathfinders, whose cost and region caches are then shared (they must be built on
    /// <paramref name="surface"/> and <paramref name="underground"/>).
    /// </summary>
    internal LayeredPathfinder(NavGrid surface, NavGrid underground, Pathfinder surfaceMaps, Pathfinder undergroundMaps)
    {
        if (surface.Width != underground.Width || surface.Height != underground.Height)
            throw new ArgumentException("Both layers must have the same size.", nameof(underground));
        _layers = [surface, underground];
        _maps = [surfaceMaps, undergroundMaps];
        _cells = surface.Width * surface.Height;
    }

    /// <summary>Max nodes expanded per search (keeps worst cases bounded).</summary>
    public int SearchLimit { get; set; } = 40_000;

    /// <summary>A cell the searches treat as closed though the grid has it open (layer × cells + y × width + x), or -1 (see <see cref="Pathfinder.ClosedCell"/>).</summary>
    public int ClosedNode { get; set; } = -1;

    /// <summary>What holds each cell of the surface and the underground (see <see cref="Pathfinder.UnitKinds"/>); null entries: nothing.</summary>
    public byte[]?[] UnitKinds { get; } = new byte[2][];

    /// <summary>What entering a cell held by a moving, a standing and an immovable unit adds (see <see cref="Pathfinder.UnitPrices"/>).</summary>
    public (int Moving, int Standing, int Locked) UnitPrices { get; set; }

    /// <summary>Expansions after which a search that has not reached its goal checks whether the goal is reachable at all.</summary>
    public int ShortcutAfter { get; set; } = 64;

    /// <summary>Nodes expanded by all searches so far (profiling).</summary>
    public long TotalExpanded { get; private set; }

    /// <summary>Whether a movement class can ride entrance lifts (air units and ships never go underground).</summary>
    public static bool CanTransfer(MovementClass movement) => movement is MovementClass.Ground or MovementClass.Hover;

    /// <summary>
    /// Returns the steps from start (exclusive) to goal (inclusive) as cells with their layer, or an empty list. A layer
    /// change appears as two consecutive steps on the same cell. <paramref name="entrances"/> holds the cell indices
    /// (y * width + x) where the layers connect.
    /// </summary>
    public List<(int X, int Y, int Layer)> FindPath((int X, int Y) start, int startLayer, (int X, int Y) goal, int goalLayer,
        MovementClass movement, IReadOnlySet<int> entrances)
    {
        var path = new List<(int X, int Y, int Layer)>();
        var width = _layers[0].Width;
        var height = _layers[0].Height;
        if (!_layers[0].InBounds(start.X, start.Y) || !_layers[0].InBounds(goal.X, goal.Y) || (start == goal && startLayer == goalLayer))
            return path;
        startLayer &= 1;
        goalLayer &= 1;
        var cells = _cells;
        var transfers = CanTransfer(movement) && entrances.Count > 0;

        var stamp = ++_stamp;
        var closed = ClosedNode;
        var kinds0 = UnitKinds[0] is { } k0 && k0.Length == cells ? k0 : null;
        var kinds1 = UnitKinds[1] is { } k1 && k1.Length == cells ? k1 : null;
        var (moving, standing, locked) = UnitPrices;
        var nodes = _nodes ??= new Node[cells * 2];
        if (transfers)
        {
            if (_entranceStamp.Length != cells)
                _entranceStamp = new int[cells];
            foreach (var entrance in entrances)
            {
                if ((uint)entrance < (uint)cells)
                    _entranceStamp[entrance] = stamp;
            }
        }

        byte[] cost0 = _maps[0].CostMap(movement), cost1 = _maps[1].CostMap(movement);
        int goalX = goal.X, goalY = goal.Y;
        var startIndex = startLayer * cells + start.Y * width + start.X;
        var goalIndex = goalLayer * cells + goalY * width + goalX;
        var open = _open;
        open.Clear();
        long order = 0;
        ref var startNode = ref nodes[startIndex];
        startNode.Stamp = stamp;
        startNode.G = 0;
        startNode.From = -1;
        open.Push(startIndex, NodeHeap.Key(Heuristic(start.X, start.Y, goalX, goalY), order++));

        var best = startIndex;
        var bestH = Heuristic(start.X, start.Y, goalX, goalY) + (startLayer == goalLayer ? 0 : 1);
        var expanded = 0;
        var limit = SearchLimit;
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

            var layer = current >= cells ? 1 : 0;
            var cell = current - layer * cells;
            var cy = cell / width;
            var cx = cell - cy * width;
            // Closest fallback: by distance, preferring the goal's layer on ties.
            var h = Heuristic(cx, cy, goalX, goalY) + (layer == goalLayer ? 0 : 1);
            if (h < bestH)
            {
                bestH = h;
                best = current;
                if (bestH == floorH)
                    break; // the goal is unreachable and nothing reachable is closer: the result is final
            }

            if (expanded == checkAt)
            {
                floorH = SmallestReachableHeuristic(startLayer, startIndex - startLayer * cells, goalX, goalY, goalLayer, movement, transfers, entrances);
                if (bestH == floorH)
                    break;
            }

            var cost = layer == 0 ? cost0 : cost1;
            var g0 = node.G;
            bool east = cx + 1 < width, west = cx > 0, south = cy + 1 < height, north = cy > 0;
            int costE = east ? cost[cell + 1] : NavGrid.Blocked;
            int costW = west ? cost[cell - 1] : NavGrid.Blocked;
            int costS = south ? cost[cell + width] : NavGrid.Blocked;
            int costN = north ? cost[cell - width] : NavGrid.Blocked;

            // Same order as the neighbour table (1,0) (-1,0) (0,1) (0,-1) (1,1) (-1,1) (1,-1) (-1,-1).
            if (costE != NavGrid.Blocked)
                Relax(current + 1, cx + 1, cy, g0 + StraightCost * costE / NavGrid.Normal);
            if (costW != NavGrid.Blocked)
                Relax(current - 1, cx - 1, cy, g0 + StraightCost * costW / NavGrid.Normal);
            if (costS != NavGrid.Blocked)
                Relax(current + width, cx, cy + 1, g0 + StraightCost * costS / NavGrid.Normal);
            if (costN != NavGrid.Blocked)
                Relax(current - width, cx, cy - 1, g0 + StraightCost * costN / NavGrid.Normal);
            // Diagonals need both orthogonal cells passable (no corner cutting), except past the corner of a building whose mesh keeps it open.
            var grid = _layers[layer];
            var corners = grid.HasOpenCorners;
            if (east && south && cost[cell + width + 1] is var costSE && costSE != NavGrid.Blocked &&
                ((costE != NavGrid.Blocked && costS != NavGrid.Blocked) || (corners && grid.OpenCornerDiagonal(cx, cy, 1, 1, costE == NavGrid.Blocked, costS == NavGrid.Blocked))))
                Relax(current + width + 1, cx + 1, cy + 1, g0 + DiagonalCost * costSE / NavGrid.Normal);
            if (west && south && cost[cell + width - 1] is var costSW && costSW != NavGrid.Blocked &&
                ((costW != NavGrid.Blocked && costS != NavGrid.Blocked) || (corners && grid.OpenCornerDiagonal(cx, cy, -1, 1, costW == NavGrid.Blocked, costS == NavGrid.Blocked))))
                Relax(current + width - 1, cx - 1, cy + 1, g0 + DiagonalCost * costSW / NavGrid.Normal);
            if (east && north && cost[cell - width + 1] is var costNE && costNE != NavGrid.Blocked &&
                ((costE != NavGrid.Blocked && costN != NavGrid.Blocked) || (corners && grid.OpenCornerDiagonal(cx, cy, 1, -1, costE == NavGrid.Blocked, costN == NavGrid.Blocked))))
                Relax(current - width + 1, cx + 1, cy - 1, g0 + DiagonalCost * costNE / NavGrid.Normal);
            if (west && north && cost[cell - width - 1] is var costNW && costNW != NavGrid.Blocked &&
                ((costW != NavGrid.Blocked && costN != NavGrid.Blocked) || (corners && grid.OpenCornerDiagonal(cx, cy, -1, -1, costW == NavGrid.Blocked, costN == NavGrid.Blocked))))
                Relax(current - width - 1, cx - 1, cy - 1, g0 + DiagonalCost * costNW / NavGrid.Normal);

            // The lift to the other layer.
            if (transfers && _entranceStamp[cell] == stamp && (layer == 0 ? cost1 : cost0)[cell] != NavGrid.Blocked)
                Relax((1 - layer) * cells + cell, cx, cy, g0 + TransferCost);

            void Relax(int next, int nx, int ny, int g)
            {
                if (next == closed)
                    return;
                var kinds = next < cells ? kinds0 : kinds1;
                var kind = kinds != null && next != goalIndex ? kinds[next < cells ? next : next - cells] : 0; // the goal is not priced (Pathfinder)
                if (kind != 0)
                    g += kind == 1 ? moving : kind == 2 ? standing : locked;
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
                open.Push(next, NodeHeap.Key(g + Heuristic(nx, ny, goalX, goalY), order++));
            }
        }

        TotalExpanded += expanded;
        for (var node = best; node != startIndex && node >= 0; node = nodes[node].From)
        {
            var layer = node >= cells ? 1 : 0;
            var cell = node - layer * cells;
            var y = cell / width;
            path.Add((cell - y * width, y, layer));
        }

        path.Reverse();
        CleanUp();
        return path;
    }

    /// <summary>
    /// For a search from <paramref name="startCell"/> on <paramref name="startLayer"/>: the smallest fallback heuristic
    /// (distance plus 1 off the goal's layer) over every cell the search can expand, or -1 if the goal is among them.
    /// Reachable: the start, the regions of its passable orthogonal neighbours, and across entrances open on both layers
    /// (expanded on one, entered on the other) the other layer's region there, repeated until nothing is added.
    /// </summary>
    private int SmallestReachableHeuristic(int startLayer, int startCell, int goalX, int goalY, int goalLayer, MovementClass movement, bool transfers,
        IReadOnlySet<int> entrances)
    {
        int width = _layers[0].Width, height = _layers[0].Height;
        int[] regions0 = _maps[0].RegionMap(movement), regions1 = _maps[1].RegionMap(movement);
        byte[] cost0 = _maps[0].CostMap(movement), cost1 = _maps[1].CostMap(movement);
        var reachable = _reachable;
        reachable[0].Clear();
        reachable[1].Clear();

        void Add(int layer, int region)
        {
            if (region != 0 && !reachable[layer].Contains(region))
                reachable[layer].Add(region);
        }

        bool Reachable(int layer, int region) => region != 0 && reachable[layer].Contains(region);

        var startRegions = startLayer == 0 ? regions0 : regions1;
        var sy = startCell / width;
        var sx = startCell - sy * width;
        Add(startLayer, startRegions[startCell]);
        if (sx + 1 < width)
            Add(startLayer, startRegions[startCell + 1]);
        if (sx > 0)
            Add(startLayer, startRegions[startCell - 1]);
        if (sy + 1 < height)
            Add(startLayer, startRegions[startCell + width]);
        if (sy > 0)
            Add(startLayer, startRegions[startCell - width]);
        if (transfers)
        {
            // The start itself is expanded even where it is blocked: it may ride a lift straight away.
            if (entrances.Contains(startCell) && (startLayer == 0 ? cost1 : cost0)[startCell] != NavGrid.Blocked)
                Add(1 - startLayer, (startLayer == 0 ? regions1 : regions0)[startCell]);
            for (var added = true; added;)
            {
                added = false;
                foreach (var entrance in entrances)
                {
                    if ((uint)entrance >= (uint)_cells || cost0[entrance] == NavGrid.Blocked || cost1[entrance] == NavGrid.Blocked)
                        continue;
                    int r0 = regions0[entrance], r1 = regions1[entrance];
                    if (Reachable(0, r0) != Reachable(1, r1))
                    {
                        Add(0, r0);
                        Add(1, r1);
                        added = true;
                    }
                }
            }
        }

        if (Reachable(goalLayer, (goalLayer == 0 ? regions0 : regions1)[goalY * width + goalX]))
            return -1;

        // Rings around the goal: a cell at ring r has a heuristic of at least 10 r, so the search ends once that bound
        // passes the best value found.
        var best = Heuristic(sx, sy, goalX, goalY) + (startLayer == goalLayer ? 0 : 1);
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
                    if ((uint)x >= (uint)width)
                        continue;
                    var i = y * width + x;
                    for (var layer = 0; layer < 2; layer++)
                    {
                        if (!Reachable(layer, (layer == 0 ? regions0 : regions1)[i]))
                            continue;
                        var h = Heuristic(x, y, goalX, goalY) + (layer == goalLayer ? 0 : 1);
                        if (h < best)
                            best = h;
                    }
                }
            }
        }

        // The goal's own cell on the other layer (ring 0) when it is reachable there.
        var goalCell = goalY * width + goalX;
        if (Reachable(1 - goalLayer, (goalLayer == 0 ? regions1 : regions0)[goalCell]) && 1 < best)
            best = 1;
        return best;
    }

    private void CleanUp()
    {
        // Visited/closed marks are stamps of the search; clear them only when the stamp wraps.
        if (_stamp == int.MaxValue)
        {
            _stamp = 0;
            Array.Clear(_nodes!);
            Array.Clear(_entranceStamp);
        }
    }

    /// <summary>Octile distance (admissible: changing layer never shortens the way).</summary>
    private static int Heuristic(int x, int y, int goalX, int goalY)
    {
        int dx = System.Math.Abs(goalX - x), dy = System.Math.Abs(goalY - y);
        return StraightCost * (dx + dy) + (DiagonalCost - 2 * StraightCost) * System.Math.Min(dx, dy);
    }
}
