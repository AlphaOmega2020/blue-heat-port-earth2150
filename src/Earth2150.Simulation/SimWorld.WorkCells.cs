using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Where builders stand to work on a building site or a works piece (wall segment, bridge piece), as in the original: the
/// builder's unit script (units\Builder.eco) drives to <c>GetCurrentBuildLocation</c> and works only once it stands still
/// where <c>IsInGoodPointForCurrentBuild</c> says yes, otherwise it asks for the location again. Both allow only the cells
/// that touch the site along a side, never those at its corners (docs/roadmap/simulation.md, "Where builders stand", issue #56).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Spread of a cell's corner heights (8.8 units) the builder's choice still counts as flat (Earth2150.exe 0x54AD70).</summary>
    private const int FlatWorkSlope = 32;

    /// <summary>
    /// Whether a builder stands where it may work on <paramref name="site"/>: at rest on a cell beside one of the site's cells
    /// along a side, not on the site, on the site's layer. The original's check for buildings (0x54A420) takes the site's 4×4
    /// shape, widens every cell of it by a "+" (the masks at 0x748F60: the cell and its four side neighbours) and drops the
    /// shape; for wall, bridge and tunnel pieces (0x43F570) the builder must stand beside the piece along a side. Called every
    /// tick for every builder at rest on a build order: no allocations.
    /// </summary>
    private static bool OnWorkCell(Unit builder, Unit site) => OnWorkCell(builder, site.Layer, site.Footprint, site.Position.Cell);

    /// <summary>The check above for a building whose site is not up yet (its plan, on the surface).</summary>
    private static bool OnWorkCell(Unit builder, BuildPlan plan) => OnWorkCell(builder, SurfaceLayer, plan.Footprint, (plan.X, plan.Y));

    private static bool OnWorkCell(Unit builder, int layer, IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor)
    {
        if (builder.StepActive || builder.Layer != layer)
            return false;
        var cell = builder.Position.Cell;
        if (footprint.Count == 0)
            return BesideAlongSide(cell, anchor);
        var beside = false;
        for (var i = 0; i < footprint.Count; i++)
        {
            if (footprint[i] == cell)
                return false;
            beside |= BesideAlongSide(cell, footprint[i]);
        }

        return beside;
    }

    /// <summary>
    /// The heading a builder works on <paramref name="site"/> with, as the original turns it before it starts (0x43AFB0 state 63):
    /// the direction to the site's cell beside the builder along a side, so straight along an axis (0x54B2E0; the first such cell
    /// in the shape's row order; a works piece: its own cell), less the rules' BuildObjectAnimationAngle, rounded down to an
    /// eighth of a turn (<c>&amp; 0xE0</c> on the original's byte angle, 0 = north, clockwise). No allocations: called every tick.
    /// </summary>
    private static int WorkFacing(Unit builder, Unit site) => WorkFacing(builder, site.Footprint, site.Position.Cell);

    /// <summary>The heading above towards a building whose site is not up yet (its plan).</summary>
    private static int WorkFacing(Unit builder, BuildPlan plan) => WorkFacing(builder, plan.Footprint, (plan.X, plan.Y));

    private static int WorkFacing(Unit builder, IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor)
    {
        var cell = builder.Position.Cell;
        var target = anchor;
        var found = false;
        for (var i = 0; i < footprint.Count; i++)
        {
            var c = footprint[i];
            if (BesideAlongSide(cell, c) && (!found || c.Y < target.Y || (c.Y == target.Y && c.X < target.X)))
            {
                target = c;
                found = true;
            }
        }

        // The port's binary angle has 0 = east (+x) and turns the same way; the original's byte angle has 0 = north.
        var direction = (BinaryAngle.Atan2(Fix.FromInt(target.Y - cell.Y), Fix.FromInt(target.X - cell.X)) >> 8) + 64;
        var original = (direction - (builder.Stats.BuildFacing >> 8)) & 0xE0;
        return ((original - 64) & 0xFF) << 8;
    }

    private static bool BesideAlongSide((int X, int Y) a, (int X, int Y) b) => System.Math.Abs(a.X - b.X) + System.Math.Abs(a.Y - b.Y) == 1;

    /// <summary>
    /// The cell a builder drives to for work on <paramref name="site"/>, chosen as the original does (0x54AD70): among the
    /// cells beside the site's sides that the builder's chassis can drive on, less the site's own exit, landing pad and
    /// loading points (0x429E00) and cells held by a unit that stands and cannot be pushed (a working or locked one, one that
    /// cannot move, a disabled one: <see cref="RouteKind"/> 3), a free cell (or the builder's own) comes before one a unit
    /// stands on; then the flattest (the spread of its corner heights, under <see cref="FlatWorkSlope"/> counted as none, the
    /// corners on the site at the site's height, open water, not a bridge deck, worst); then the nearest (the larger axis
    /// distance plus half the smaller). Cells are tried row by row and the first of equals wins.
    /// The port puts the cells the builder can reach first (on foot and through any number of tunnel lifts, see
    /// <see cref="CollectReachableAreas"/>), and leaves out the cells of walls of other orders being built (a builder parked
    /// there would be pushed aside when that wall is finished) unless no other side cell is left. The next pieces of the
    /// site's own line count as any cell: the same builders put them up only after this one, so a builder works its way
    /// along the line as the original's does, also in a corridor one cell wide. When the reachability is known and no
    /// other side cell is left, or none of them can be reached (a pocket on the far side of a cliff), the port takes the best
    /// reachable cell among the site's own service cells (same keys; the original's choice never offers one, its check accepts
    /// one); failing that, the best cell it left out as another wall's (a wall piece whose only side cell is the next piece of
    /// the line). Without any cell, or when none of those can be reached either, the builder heads for the site itself, as the
    /// original does without a cell; its way ends on the nearest cell it can get to, and it works if that is a cell beside the
    /// site along a side (the exit too: the check accepts any such cell), otherwise it waits.
    /// </summary>
    private (int X, int Y) WorkCell(Unit builder, Unit site) =>
        WorkCell(builder, site.Layer, site.Footprint, site.Position.Cell, site.Stats, site.Heading, site.GroundLevel, site);

    /// <summary>
    /// The choice above for a building whose site is not up yet (its plan, on the surface): the same cells, the corners on
    /// the site at the level its ground would get (SimWorld.SiteGround).
    /// </summary>
    private (int X, int Y) WorkCell(Unit builder, BuildPlan plan) =>
        WorkCell(builder, SurfaceLayer, plan.Footprint, (plan.X, plan.Y), plan.Stats, plan.Heading,
            SiteGroundLevel(plan.Stats, plan.Footprint, (plan.X, plan.Y), plan.Heading) ?? NoGroundLevel, null);

    private (int X, int Y) WorkCell(Unit builder, int layer, IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor, UnitStats stats, int heading,
        int groundLevel, Unit? site)
    {
        var nav = NavFor(layer);
        var movement = builder.Stats.Movement;
        Span<ServiceCell> service = stackalloc ServiceCell[MaxServiceCells];
        var serviceCount = ServiceCells(stats, anchor, heading, footprint, service);
        // A site not up yet still lets units over its cells: a pocket the building will cut off is out of reach all the same
        // (a builder there would keep the site off, SimWorld.Access).
        var cutOff = site == null && layer == SurfaceLayer ? CellsCutOffBy(footprint) : null;
        // The walkable areas the builder gets to on foot and through any number of lifts. When its own area is unknown (an
        // aircraft, a builder boxed in on a blocked cell, see CollectReachableAreas) the reachability is not known (known = false):
        // it counts for none of the cells and the choice goes on by the other keys.
        var known = CollectReachableAreas(builder, movement);

        int minX = anchor.X, minY = anchor.Y, maxX = anchor.X, maxY = anchor.Y;
        for (var i = 0; i < footprint.Count; i++)
        {
            var (fx, fy) = footprint[i];
            minX = System.Math.Min(minX, fx);
            maxX = System.Math.Max(maxX, fx);
            minY = System.Math.Min(minY, fy);
            maxY = System.Math.Max(maxY, fy);
        }

        // The walk stays on the grid (cells off it are never work cells): a site restored from a damaged save may stand far off
        // it, and the cells visited inside it and their order are the same either way.
        minX = System.Math.Max(minX, 0);
        minY = System.Math.Max(minY, 0);
        maxX = System.Math.Min(maxX, nav.Width - 1);
        maxY = System.Math.Min(maxY, nav.Height - 1);

        // The site's height for its corners: the level its ground is worked to (0x6AE180; SimWorld.SiteGround), else the anchor vertex.
        var heights = layer == SurfaceLayer ? Heights : null;
        var siteHeight = heights == null ? 0 : groundLevel != NoGroundLevel ? groundLevel : heights[anchor.X, anchor.Y];

        (int X, int Y) best = anchor;
        var found = false;
        bool bestReachable = false, bestFree = false;
        long bestSlope = 0, bestDistance = 0;
        // The best reachable cell among those left out only as the site's own service cells (the fallback below).
        (int X, int Y) serviceBest = anchor;
        var foundService = false;
        var serviceFree = false;
        long serviceSlope = 0, serviceDistance = 0;
        // The best cell among those left out only as the cell of another wall being built (the last fallback below).
        (int X, int Y) wallBest = anchor;
        var foundWall = false;
        bool wallReachable = false, wallFree = false;
        long wallSlope = 0, wallDistance = 0;
        for (var y = minY - 1; y <= maxY + 1; y++)
        {
            for (var x = minX - 1; x <= maxX + 1; x++)
            {
                if (!IsWorkCellOf(footprint, anchor, x, y) || !nav.InBounds(x, y) || !nav.IsPassable(x, y, movement))
                    continue;
                var isService = IsServiceCell(service[..serviceCount], x, y);
                var otherWall = layer == SurfaceLayer && WorksAt(x, y) is { Stats.Works: WorksKind.Wall } wall &&
                                (site == null || (wall.Id != site.Id && !SameWorksJob(wall, site)));
                var holderId = UnitAt(layer, x, y);
                var free = holderId == 0 || holderId == builder.Id;
                if (!free && Find(holderId) is { } holder && RouteKind(holder) == 3)
                    continue;

                var region = PathfinderFor(layer).Region(x, y, movement, out _);
                var reachable = known && IsReachableArea(layer, region) && (cutOff == null || !cutOff.Contains(y * nav.Width + x));
                var slope = WorkSlope(heights, nav, layer == SurfaceLayer, x, y, footprint, anchor, siteHeight);
                var centre = FixVec2.CellCenter(x, y);
                // In 1/256 cell, the original's unit, so that ties fall to the row order as there.
                long dx = System.Math.Abs((centre.X - builder.Position.X).Raw) >> (Fix.FractionBits - 8);
                long dy = System.Math.Abs((centre.Y - builder.Position.Y).Raw) >> (Fix.FractionBits - 8);
                var distance = System.Math.Max(dx, dy) + System.Math.Min(dx, dy) / 2;

                if (otherWall)
                {
                    if (!foundWall ||
                        (reachable != wallReachable ? reachable :
                         free != wallFree ? free :
                         slope != wallSlope ? slope < wallSlope :
                         distance < wallDistance))
                    {
                        foundWall = true;
                        wallBest = (x, y);
                        wallReachable = reachable;
                        wallFree = free;
                        wallSlope = slope;
                        wallDistance = distance;
                    }

                    continue;
                }

                if (isService)
                {
                    if (reachable && (!foundService ||
                                      (free != serviceFree ? free :
                                       slope != serviceSlope ? slope < serviceSlope :
                                       distance < serviceDistance)))
                    {
                        foundService = true;
                        serviceBest = (x, y);
                        serviceFree = free;
                        serviceSlope = slope;
                        serviceDistance = distance;
                    }

                    continue;
                }

                var better = !found ||
                             (reachable != bestReachable ? reachable :
                              free != bestFree ? free :
                              slope != bestSlope ? slope < bestSlope :
                              distance < bestDistance);
                if (!better)
                    continue;
                found = true;
                best = (x, y);
                bestReachable = reachable;
                bestFree = free;
                bestSlope = slope;
                bestDistance = distance;
            }
        }

        // Reachability is known and no other side cell is left, or none of them is reachable (a pocket behind a cliff, or all
        // held by a unit that cannot be pushed or by another wall). Port addition: a service cell the builder can reach goes
        // first; the original's choice never offers one, but its check accepts one, and the way to the site itself can end on
        // a cell that is no side cell at all (a builder underground right below the site is nearest to it where it stands:
        // its path stays empty). Without such a cell the builder heads for the site itself, as when there is no candidate:
        // its way ends on the nearest cell it can get to, and it works if that cell is beside the site along a side.
        // Before that, when no ordinary cell can be had (none, or none reachable) and no service cell applies, the best cell of
        // a wall of another order being built: a wall piece whose only side cell is such a cell would otherwise send the
        // builder to its own cell, which it cannot work from, again and again.
        if (known && foundService && !(found && bestReachable))
            return serviceBest;
        if (foundWall && !(found && (!known || bestReachable)) && (!known || wallReachable))
            return wallBest;
        if (found && known && !bestReachable)
            return anchor;
        return best;
    }

    /// <summary>Whether two works pieces belong to the same order (one wall line).</summary>
    private bool SameWorksJob(Unit a, Unit b) =>
        _worksJobBySite.TryGetValue(a.Id, out var job) && _worksJobBySite.TryGetValue(b.Id, out var other) && job == other;

    /// <summary>The (layer, walkable area) pairs the builder of the current <see cref="WorkCell"/> call can get to.</summary>
    private readonly List<(int Layer, int Area)> _workAreas = new(16);

    /// <summary>
    /// Fills <see cref="_workAreas"/> with the walkable areas (pathfinder regions) the builder can get to: its own area on its
    /// layer (on a blocked cell the areas of its open side neighbours, as the layered search starts), and, for a chassis
    /// that can ride a lift, every area an entrance joins to one already in the set (the entrance
    /// is the same cell on both layers, and the layered search crosses it only where the cell is open on both: a side where
    /// its region is 0 is closed and does not join). Repeated until nothing is added, a closure over any number of rides:
    /// its result does not depend on the order of the entrances. Returns false when the builder's own area is unknown
    /// (an aircraft, or a blocked cell without an open side neighbour), then the set is empty. No allocations per call (the reused list grows only past 16
    /// areas; the entrance set is cached per tick).
    /// </summary>
    private bool CollectReachableAreas(Unit builder, Navigation.MovementClass movement)
    {
        var areas = _workAreas;
        areas.Clear();
        if (movement == Navigation.MovementClass.Air)
            return false;
        var start = builder.Position.Cell;
        var pathfinder = PathfinderFor(builder.Layer);
        var own = pathfinder.Region(start.X, start.Y, movement, out _);
        if (own != 0)
            areas.Add((builder.Layer, own));
        else
        {
            // On a blocked cell its way out may lead into the area of any of its side neighbours: the layered search starts
            // from all four (LayeredPathfinder.SmallestReachableHeuristic), so do the same here.
            foreach (var (dx, dy) in NeighbourOffsets)
            {
                var area = pathfinder.Region(start.X + dx, start.Y + dy, movement, out _);
                if (area != 0 && !IsReachableArea(builder.Layer, area))
                    areas.Add((builder.Layer, area));
            }

            if (areas.Count == 0)
                return false;
        }
        if (!Navigation.LayeredPathfinder.CanTransfer(movement))
            return true;
        var entrances = EntranceCells();
        if (entrances.Count == 0)
            return true;
        var width = Nav.Width;
        var surface = PathfinderFor(SurfaceLayer);
        var below = PathfinderFor(UndergroundLayer);
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var entrance in entrances)
            {
                int x = entrance % width, y = entrance / width;
                var onSurface = surface.Region(x, y, movement, out _);
                var underground = below.Region(x, y, movement, out _);
                if (onSurface == 0 || underground == 0)
                    continue;
                var hasSurface = IsReachableArea(SurfaceLayer, onSurface);
                if (hasSurface == IsReachableArea(UndergroundLayer, underground))
                    continue;
                areas.Add(hasSurface ? (UndergroundLayer, underground) : (SurfaceLayer, onSurface));
                grew = true;
            }
        }

        return true;
    }

    /// <summary>Whether the area is one <see cref="CollectReachableAreas"/> found for the builder.</summary>
    private bool IsReachableArea(int layer, int area)
    {
        if (area == 0)
            return false;
        foreach (var (l, a) in _workAreas)
        {
            if (l == layer && a == area)
                return true;
        }

        return false;
    }

    /// <summary>Whether a cell is beside one of the site's cells along a side and not on the site (a site without cells: its anchor).</summary>
    private static bool IsWorkCellOf(IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor, int x, int y)
    {
        if (footprint.Count == 0)
            return BesideAlongSide((x, y), anchor);
        var beside = false;
        for (var i = 0; i < footprint.Count; i++)
        {
            if (footprint[i] == (x, y))
                return false;
            beside |= BesideAlongSide((x, y), footprint[i]);
        }

        return beside;
    }

    private static bool IsServiceCell(ReadOnlySpan<ServiceCell> cells, int x, int y)
    {
        foreach (var cell in cells)
        {
            if (cell.X == x && cell.Y == y)
                return true;
        }

        return false;
    }

    /// <summary>
    /// How uneven a work cell is for <see cref="WorkCell"/> (0x54AD70): the highest minus the lowest of its four corner
    /// heights, the corners that are corners of the site's own cells at <paramref name="siteHeight"/> (a cell in a notch of
    /// the shape keeps the ground's height at its other corners); under <see cref="FlatWorkSlope"/> it counts as flat (0),
    /// open water on the surface (not a bridge deck) is the worst, with or without heights. Underground and without heights
    /// dry ground is flat.
    /// </summary>
    private static long WorkSlope(Navigation.TerrainHeights? heights, Navigation.NavGrid nav, bool surface, int x, int y,
        IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor, int siteHeight)
    {
        // Water counts on the surface only (the original tests it on layer 0). A finished bridge deck keeps the water flag,
        // but the original's bridge writes its own class into the cell: not water.
        if (surface && nav.IsWater(x, y) && !nav.IsDeck(x, y))
            return long.MaxValue;
        if (heights == null)
            return 0;
        int low = int.MaxValue, high = int.MinValue;
        for (var vy = y; vy <= y + 1; vy++)
        {
            for (var vx = x; vx <= x + 1; vx++)
            {
                var h = IsSiteCorner(footprint, anchor, vx, vy) ? siteHeight : heights[vx, vy];
                low = System.Math.Min(low, h);
                high = System.Math.Max(high, h);
            }
        }

        var spread = high - low;
        return spread < FlatWorkSlope ? 0 : spread;
    }

    /// <summary>Whether vertex (<paramref name="vx"/>, <paramref name="vy"/>) is a corner of one of the site's cells (a site without cells: its anchor).</summary>
    private static bool IsSiteCorner(IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor, int vx, int vy)
    {
        if (footprint.Count == 0)
            return vx - anchor.X is 0 or 1 && vy - anchor.Y is 0 or 1;
        for (var i = 0; i < footprint.Count; i++)
        {
            var (cx, cy) = footprint[i];
            if (vx - cx is 0 or 1 && vy - cy is 0 or 1)
                return true;
        }

        return false;
    }
}
