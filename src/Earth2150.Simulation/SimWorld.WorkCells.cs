using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Where builders stand to work on a building site or a works piece (wall segment, bridge piece), as in the original: the
/// builder's unit script (units\Builder.eco) drives to <c>GetCurrentBuildLocation</c> and works only once it stands still
/// where <c>IsInGoodPointForCurrentBuild</c> says yes, otherwise it asks for the location again. Both allow only the cells
/// that touch the site along a side, never those at its corners (docs/roadmap/simulation.md, "Building sites", issue #56).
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
    /// tick for every builder: no allocations.
    /// </summary>
    private static bool OnWorkCell(Unit builder, Unit site)
    {
        if (builder.StepActive || builder.Layer != site.Layer)
            return false;
        var cell = builder.Position.Cell;
        var footprint = site.Footprint;
        if (footprint.Count == 0)
            return BesideAlongSide(cell, site.Position.Cell);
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
    private static int WorkFacing(Unit builder, Unit site)
    {
        var cell = builder.Position.Cell;
        var target = site.Position.Cell;
        var footprint = site.Footprint;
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
    /// loading points (0x429E00) and cells where a working unit stands (it is locked there), a free cell (or the builder's
    /// own) comes before one a unit stands on; then the flattest (the spread of its corner heights, under
    /// <see cref="FlatWorkSlope"/> counted as none, the corners on the site at the site's height, open water worst); then the
    /// nearest (the larger axis distance plus half the smaller). Cells are tried row by row and the first of equals wins.
    /// The port puts the cells the builder can reach first, so a pocket on the far side of a cliff is never chosen, and leaves
    /// out the cells of other walls being built (a builder parked there would be pushed aside when that wall is finished).
    /// Without any cell the builder heads for the site itself and waits there, as the original does.
    /// </summary>
    private (int X, int Y) WorkCell(Unit builder, Unit site)
    {
        var layer = site.Layer;
        var nav = NavFor(layer);
        var movement = builder.Stats.Movement;
        var footprint = site.Footprint;
        var anchor = site.Position.Cell;
        Span<ServiceCell> service = stackalloc ServiceCell[MaxServiceCells];
        var serviceCount = ServiceCells(site.Stats, anchor, site.Heading, footprint, service);
        var area = ReachableArea(builder.Position.Cell, movement, layer);

        int minX = anchor.X, minY = anchor.Y, maxX = anchor.X, maxY = anchor.Y;
        for (var i = 0; i < footprint.Count; i++)
        {
            var (fx, fy) = footprint[i];
            minX = System.Math.Min(minX, fx);
            maxX = System.Math.Max(maxX, fx);
            minY = System.Math.Min(minY, fy);
            maxY = System.Math.Max(maxY, fy);
        }

        // The site's height for its corners: the ground at its anchor (the original flattens to the height it computes there, 0x6AE180 [H]).
        var heights = layer == SurfaceLayer ? Heights : null;
        var siteHeight = heights?[anchor.X, anchor.Y] ?? 0;

        (int X, int Y) best = anchor;
        var found = false;
        bool bestReachable = false, bestFree = false;
        long bestSlope = 0, bestDistance = 0;
        for (var y = minY - 1; y <= maxY + 1; y++)
        {
            for (var x = minX - 1; x <= maxX + 1; x++)
            {
                if (!IsWorkCellOf(footprint, anchor, x, y) || !nav.InBounds(x, y) || !nav.IsPassable(x, y, movement) ||
                    IsServiceCell(service[..serviceCount], x, y))
                    continue;
                if (layer == SurfaceLayer && WorksAt(x, y) is { Stats.Works: WorksKind.Wall } wall && wall.Id != site.Id)
                    continue;
                var holderId = UnitAt(layer, x, y);
                var free = holderId == 0 || holderId == builder.Id;
                if (!free && Find(holderId) is { } holder && IsLocked(holder))
                    continue;

                var reachable = area != 0 && PathfinderFor(layer).Region(x, y, movement, out _) == area;
                var slope = WorkSlope(heights, nav, x, y, minX, minY, maxX, maxY, siteHeight);
                var centre = FixVec2.CellCenter(x, y);
                long dx = System.Math.Abs((centre.X - builder.Position.X).Raw), dy = System.Math.Abs((centre.Y - builder.Position.Y).Raw);
                var distance = System.Math.Max(dx, dy) + System.Math.Min(dx, dy) / 2;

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

        return best;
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
    /// heights, the corners on the site's rectangle at <paramref name="siteHeight"/>; under <see cref="FlatWorkSlope"/> it
    /// counts as flat (0), open water on the surface is the worst. Underground and without heights the ground is flat.
    /// </summary>
    private static long WorkSlope(Navigation.TerrainHeights? heights, Navigation.NavGrid nav, int x, int y, int minX, int minY, int maxX, int maxY, int siteHeight)
    {
        if (heights == null)
            return 0;
        if (nav.IsWater(x, y))
            return long.MaxValue;
        int low = int.MaxValue, high = int.MinValue;
        for (var vy = y; vy <= y + 1; vy++)
        {
            for (var vx = x; vx <= x + 1; vx++)
            {
                // The site's rectangle in vertices: its cells' corners.
                var h = vx >= minX && vx <= maxX + 1 && vy >= minY && vy <= maxY + 1 ? siteHeight : heights[vx, vy];
                low = System.Math.Min(low, h);
                high = System.Math.Max(high, h);
            }
        }

        var spread = high - low;
        return spread < FlatWorkSlope ? 0 : spread;
    }
}
