using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;

namespace Earth2150.AI;

/// <summary>An area of ore cells close to each other (one mine or refinery can serve it).</summary>
public sealed class OreCluster
{
    public required int Id { get; init; }
    public required IReadOnlyList<(int X, int Y)> Cells { get; init; }
    /// <summary>Ore cell nearest to the ore-weighted centroid.</summary>
    public (int X, int Y) Center { get; set; }
    /// <summary>Ore left (refreshed by <see cref="AiMap.Refresh"/>).</summary>
    public int Ore { get; set; }
}

/// <summary>
/// Read-only map analysis for one AI: ore clusters and connected regions per movement class (which cells a ground
/// or hover unit can reach from where). Recomputed from the live simulation state on demand; never mutates it.
/// </summary>
public sealed class AiMap
{
    private readonly SimWorld _world;
    private readonly int[] _ground;
    private readonly int[] _hover;
    private readonly int[] _naval;
    /// <summary>Cells per naval region (index = region id), for telling seas from ponds.</summary>
    private int[] _navalSizes = [0];
    private readonly Queue<int> _queue = new();

    public IReadOnlyList<OreCluster> Clusters { get; }
    public int Width => _world.Nav.Width;
    public int Height => _world.Nav.Height;

    public AiMap(SimWorld world)
    {
        _world = world;
        _ground = new int[Width * Height];
        _hover = new int[Width * Height];
        _naval = new int[Width * Height];
        Clusters = FindClusters();
        Refresh();
    }

    /// <summary>Recomputes remaining ore and the connected regions (buildings change them).</summary>
    public void Refresh()
    {
        foreach (var cluster in Clusters)
            cluster.Ore = cluster.Cells.Sum(c => _world.Resources[c.X, c.Y]);

        // The regions depend only on the navigation grid: unchanged since the last labelling (NavGrid.Version), they
        // are kept; labelled by another computer player at this version, they are copied (same result as a flood fill).
        var nav = _world.Nav;
        if (_labelledVersion == nav.Version)
            return;
        _labelledVersion = nav.Version;
        var shared = SharedLabels.GetValue(nav, _ => new LabelCache());
        if (shared.Version == nav.Version && shared.Ground.Length == _ground.Length)
        {
            Array.Copy(shared.Ground, _ground, _ground.Length);
            Array.Copy(shared.Hover, _hover, _hover.Length);
            Array.Copy(shared.Naval, _naval, _naval.Length);
            _navalSizes = shared.NavalSizes;
            return;
        }

        Label(_ground, MovementClass.Ground);
        Label(_hover, MovementClass.Hover);
        _navalSizes = Label(_naval, MovementClass.Naval);
        shared.Ground = (int[])_ground.Clone();
        shared.Hover = (int[])_hover.Clone();
        shared.Naval = (int[])_naval.Clone();
        shared.NavalSizes = _navalSizes;
        shared.Version = nav.Version;
    }

    private int _labelledVersion = -1;

    /// <summary>Region labels per navigation grid at one grid version, shared by all computer players of a world.</summary>
    private sealed class LabelCache
    {
        public int Version = -1;
        public int[] Ground = [];
        public int[] Hover = [];
        public int[] Naval = [];
        public int[] NavalSizes = [0];
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NavGrid, LabelCache> SharedLabels = new();

    /// <summary>Region id of a cell for a movement class (0 = impassable; air reaches everything = 1).</summary>
    public int Region(MovementClass movement, int x, int y)
    {
        if (!_world.Nav.InBounds(x, y))
            return 0;
        return movement switch
        {
            MovementClass.Air => 1,
            MovementClass.Hover => _hover[y * Width + x],
            MovementClass.Naval => _naval[y * Width + x],
            _ => _ground[y * Width + x],
        };
    }

    /// <summary>
    /// Whether a unit of <paramref name="movement"/> standing in <paramref name="region"/> can get within
    /// <paramref name="reach"/> cells of any of <paramref name="cells"/> (e.g. a building footprint).
    /// </summary>
    public bool CanReach(MovementClass movement, int region, IEnumerable<(int X, int Y)> cells, int reach)
    {
        if (movement == MovementClass.Air)
            return true;
        if (region == 0)
            return false;
        foreach (var (cx, cy) in cells)
        {
            for (var dy = -reach; dy <= reach; dy++)
            {
                for (var dx = -reach; dx <= reach; dx++)
                {
                    if (Region(movement, cx + dx, cy + dy) == region)
                        return true;
                }
            }
        }

        return false;
    }

    /// <summary>The passable cell of <paramref name="region"/> nearest to (x, y) within a radius, or null.</summary>
    public (int X, int Y)? NearestInRegion(MovementClass movement, int region, int x, int y, int maxRadius)
    {
        for (var r = 0; r <= maxRadius; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                for (var dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == r && Region(movement, x + dx, y + dy) == region && region != 0)
                        return (x + dx, y + dy);
                }
            }
        }

        return null;
    }

    /// <summary>Water cells of a naval region (0 for none).</summary>
    public int NavalRegionSize(int region) => region > 0 && region < _navalSizes.Length ? _navalSizes[region] : 0;

    /// <summary>
    /// Flood fill with 4-neighbours (the pathfinder never cuts blocked corners, so this matches reachability).
    /// Returns the number of cells per region (index = region id).
    /// </summary>
    private int[] Label(int[] labels, MovementClass movement)
    {
        Array.Clear(labels);
        var sizes = new List<int> { 0 };
        var nav = _world.Nav;
        var next = 1;
        for (var start = 0; start < labels.Length; start++)
        {
            if (labels[start] != 0 || !nav.IsPassable(start % Width, start / Width, movement))
                continue;
            labels[start] = next;
            _queue.Enqueue(start);
            var size = 0;
            while (_queue.TryDequeue(out var i))
            {
                size++;
                int x = i % Width, y = i / Width;
                Visit(x + 1, y);
                Visit(x - 1, y);
                Visit(x, y + 1);
                Visit(x, y - 1);
            }

            sizes.Add(size);
            next++;
        }

        return sizes.ToArray();

        void Visit(int x, int y)
        {
            if (!nav.InBounds(x, y))
                return;
            var j = y * Width + x;
            if (labels[j] != 0 || !nav.IsPassable(x, y, movement))
                return;
            labels[j] = next;
            _queue.Enqueue(j);
        }
    }

    /// <summary>Groups ore cells that lie within two cells of each other.</summary>
    private List<OreCluster> FindClusters()
    {
        var resources = _world.Resources;
        var seen = new bool[Width * Height];
        var clusters = new List<OreCluster>();
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                if (seen[y * Width + x] || resources[x, y] <= 0)
                    continue;
                var cells = new List<(int X, int Y)>();
                var stack = new Stack<(int X, int Y)>();
                stack.Push((x, y));
                seen[y * Width + x] = true;
                while (stack.TryPop(out var c))
                {
                    cells.Add(c);
                    for (var dy = -2; dy <= 2; dy++)
                    {
                        for (var dx = -2; dx <= 2; dx++)
                        {
                            int nx = c.X + dx, ny = c.Y + dy;
                            if (!_world.Nav.InBounds(nx, ny) || seen[ny * Width + nx] || resources[nx, ny] <= 0)
                                continue;
                            seen[ny * Width + nx] = true;
                            stack.Push((nx, ny));
                        }
                    }
                }

                cells.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
                long total = 0, sx = 0, sy = 0;
                foreach (var (cx, cy) in cells)
                {
                    var ore = resources[cx, cy];
                    total += ore;
                    sx += (long)cx * ore;
                    sy += (long)cy * ore;
                }

                int mx = (int)(sx / Math.Max(total, 1)), my = (int)(sy / Math.Max(total, 1));
                var center = cells.OrderBy(c => (c.X - mx) * (c.X - mx) + (c.Y - my) * (c.Y - my)).First();
                clusters.Add(new OreCluster { Id = clusters.Count, Cells = cells, Center = center, Ore = (int)total });
            }
        }

        return clusters;
    }

    /// <summary>Ore within the square of <paramref name="radius"/> around (x, y) (what a mine anchored there can extract).</summary>
    public int OreAround(int x, int y, int radius)
    {
        var total = 0;
        for (var dy = -radius; dy <= radius; dy++)
        {
            for (var dx = -radius; dx <= radius; dx++)
                total += _world.Resources[x + dx, y + dy];
        }

        return total;
    }

    public static int Distance((int X, int Y) a, (int X, int Y) b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    public static int DistanceSquared((int X, int Y) a, (int X, int Y) b) => (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);
}
