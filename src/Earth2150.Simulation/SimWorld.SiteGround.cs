using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// The ground under buildings (issue #34; docs/roadmap/simulation.md, "Ground under buildings"). The original levels the
/// vertices of a building's rectangle to one height (Earth2150.exe 0x6AE180, 0x418310, 0x42B470, 0x418D50):
/// <list type="bullet">
/// <item>the rectangle: the vertices of the cells' bounding box (0x54A320); a landing zone's reaches one row further
/// towards its pad when the ground is written (0x418310, 0x418D50, building type 29);</item>
/// <item>the level: the integer mean of all its vertices, accepted when it lies in the interval one of the four sides
/// allows (0x6AE180, <see cref="SiteLevel"/>); otherwise the site is refused (0x428630), and where a building is put
/// down regardless, its anchor vertex is the level;</item>
/// <item>a construction site fixes its level when it is placed and moves every vertex towards it by a step per unit of
/// work, the step being the largest difference over the work; the finished building gets the level exactly
/// (<see cref="StepSiteGround"/>, <see cref="FinishSiteGround"/>); a building put down complete (a level's buildings
/// when it loads, an LC building touching down, a starting kit) gets it at once (<see cref="LevelBuildingGround"/>);</item>
/// <item>a shipyard leaves its wet vertices alone and stands at most 32 above the water (building type 7).</item>
/// </list>
/// The building stands at its level (<see cref="Unit.GroundLevel"/>). Ground costs around the rectangle are derived
/// again once the ground is final (a finished, cancelled or destroyed site, a building put down), as the original bakes
/// the rectangle again only then.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary><see cref="Unit.GroundLevel"/> of a building that was never levelled (no terrain, underground, older snapshots).</summary>
    public const int NoGroundLevel = int.MinValue;
    /// <summary>Largest step from the outer vertex row to the level, and largest bend over two rows (0x749418).</summary>
    public const int SiteStepLimit = 160;
    /// <summary>Largest difference between the level and that of a building next to the site (0x428630).</summary>
    public const int SiteNeighbourLimit = 48;
    /// <summary>Largest spread of a service cell's corners with the level put in (0x6AF180, 0x749424).</summary>
    public const int ServiceSpreadLimit = 179;
    /// <summary>Largest twist of a service cell's corners with the level put in (0x6AF180, 0x749420).</summary>
    public const int ServiceTwistLimit = 160;
    /// <summary>How far a shipyard may stand above the water (0x418D50, building type 7).</summary>
    private const int ShipyardWaterMargin = 32;
    /// <summary>Largest difference between a stored foundation and the anchor vertex at which the foundation is kept (0x418D50).</summary>
    private const int StoredLevelReach = 256;

    private readonly List<(int X, int Y)> _groundBlocked = [];

    /// <summary>Vertex rectangle (inclusive) of a building's cells: the bounding box's corners (0x54A320).</summary>
    private static (int X0, int Y0, int X1, int Y1) SiteRect(IReadOnlyList<(int X, int Y)> footprint)
    {
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
        for (var i = 0; i < footprint.Count; i++)
        {
            var (x, y) = footprint[i];
            x0 = System.Math.Min(x0, x);
            y0 = System.Math.Min(y0, y);
            x1 = System.Math.Max(x1, x);
            y1 = System.Math.Max(y1, y);
        }

        return (x0, y0, x1 + 1, y1 + 1);
    }

    /// <summary>
    /// The rectangle whose ground is written: <see cref="SiteRect"/>, for a landing zone one row further towards its pad
    /// (0x418310, 0x418D50: building type 29, the pad's cell compared with the anchor).
    /// </summary>
    private static (int X0, int Y0, int X1, int Y1) WrittenRect(UnitStats? stats, IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor, int heading)
    {
        var rect = SiteRect(footprint);
        if (stats?.Structure is not { Role: StructureRole.LandingZone })
            return rect;
        Span<ServiceCell> cells = stackalloc ServiceCell[MaxServiceCells];
        var count = ServiceCells(stats, anchor, heading, footprint, cells);
        for (var i = 0; i < count; i++)
        {
            if (cells[i].Kind != ServiceKind.Landing)
                continue;
            var (px, py) = (cells[i].X, cells[i].Y);
            if (py < anchor.Y)
                rect.Y0--;
            else if (py > anchor.Y)
                rect.Y1++;
            else if (px < anchor.X)
                rect.X0--;
            else if (px > anchor.X)
                rect.X1++;
            break;
        }

        return rect;
    }

    /// <summary>
    /// The level of a vertex rectangle as Earth2150.exe 0x6AE180 computes it, or false when the ground around refuses it:
    /// the rectangle needs two vertex rows of map before it and three after it; each side gives an interval from its outer
    /// row and the row beyond (the step to the level and the bend at most <see cref="SiteStepLimit"/>; a vertex whose
    /// interval would empty the side's is skipped), a side counts once two neighbouring vertices fit it (or its only one);
    /// the level is the integer mean of the rectangle's vertices and must lie in the interval of a side that counts. The
    /// original reads the outer rows on the left and top at one and two vertices out, on the right and bottom at two and
    /// three (as the dump has it). Allocation-free: the HUD and the computer players ask it for many sites.
    /// </summary>
    private bool SiteLevel((int X0, int Y0, int X1, int Y1) rect, out int level)
    {
        level = 0;
        if (Heights is not { } h)
            return false;
        var (x0, y0, x1, y1) = rect;
        if (x0 - 2 < 0 || y0 - 2 < 0 || x1 + 3 >= h.VerticesX || y1 + 3 >= h.VerticesY)
            return false;

        var top = SideInterval(h, x0, y0 - 1, 1, 0, 0, -1, x1 - x0 + 1);
        var bottom = SideInterval(h, x0, y1 + 2, 1, 0, 0, 1, x1 - x0 + 1);
        var left = SideInterval(h, x0 - 1, y0, 0, 1, -1, 0, y1 - y0 + 1);
        var right = SideInterval(h, x1 + 2, y0, 0, 1, 1, 0, y1 - y0 + 1);
        if (!top.Counts && !bottom.Counts && !left.Counts && !right.Counts)
            return false;

        long sum = 0;
        var count = 0;
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                sum += h[x, y];
                count++;
            }
        }

        level = (int)(sum / count);
        return top.Fits(level) || bottom.Fits(level) || left.Fits(level) || right.Fits(level);
    }

    /// <summary>
    /// One side of 0x6AE180: along <paramref name="length"/> vertices from (<paramref name="x"/>, <paramref name="y"/>) in
    /// steps of (<paramref name="sx"/>, <paramref name="sy"/>), each outer vertex v with the one beyond it b (one more step
    /// of (<paramref name="ox"/>, <paramref name="oy"/>) outwards) allows [max(2v − b − L, v − L), min(2v − b + L, v + L)].
    /// </summary>
    private static SideRange SideInterval(TerrainHeights h, int x, int y, int sx, int sy, int ox, int oy, int length)
    {
        int low = -8191, high = 0x1FFF;
        bool counts = false, previous = false;
        for (var i = 0; i < length; i++)
        {
            int vx = x + i * sx, vy = y + i * sy;
            int v = h[vx, vy], beyond = h[vx + ox, vy + oy];
            var lo = System.Math.Max(System.Math.Max(2 * v - beyond - SiteStepLimit, v - SiteStepLimit), low);
            var hi = System.Math.Min(System.Math.Min(2 * v - beyond + SiteStepLimit, v + SiteStepLimit), high);
            if (lo > hi)
            {
                previous = false;
                continue;
            }

            low = lo;
            high = hi;
            if (previous || length == 1)
                counts = true;
            previous = true;
        }

        return new SideRange(low, high, counts);
    }

    private readonly record struct SideRange(int Low, int High, bool Counts)
    {
        public bool Fits(int level) => Counts && level >= Low && level <= High;
    }

    /// <summary>
    /// Why the ground refuses a building on <paramref name="footprint"/>, or null (Earth2150.exe 0x428630; shipyards
    /// 0x4292D0): <see cref="SiteLevel"/> refuses the level; a building on a cell around the site stands more than
    /// <see cref="SiteNeighbourLimit"/> from it; with the <paramref name="heading"/> and <paramref name="anchor"/>, a service
    /// cell on land whose corners, the level put in where they lie on the site, spread more than
    /// <see cref="ServiceSpreadLimit"/> or twist more than <see cref="ServiceTwistLimit"/> (0x6AF180). The original shows no
    /// message; the existing refusals stand in. Without heights (test worlds) nothing is refused.
    /// </summary>
    private string? SiteGroundProblem(UnitStats stats, IReadOnlyList<(int X, int Y)> footprint, int? heading, (int X, int Y)? anchor)
    {
        if (Heights is not { } h)
            return null;
        var rect = SiteRect(footprint);
        if (!SiteLevel(rect, out var level))
            return "site blocked";

        // Buildings on the ring of cells around the site (0x428630: an LC hull on its way down by its foundation, others by
        // their height).
        int rx0 = rect.X0 - 1, ry0 = rect.Y0 - 1, rx1 = rect.X1, ry1 = rect.Y1;
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || !unit.IsStructure || unit.Layer != SurfaceLayer)
                continue;
            var cells = unit.Footprint;
            for (var i = 0; i < cells.Count; i++)
            {
                var (x, y) = cells[i];
                if (x < rx0 || x > rx1 || y < ry0 || y > ry1)
                    continue;
                if (System.Math.Abs(StandingLevel(unit) - level) > SiteNeighbourLimit)
                    return "site blocked";
                break;
            }
        }

        if (heading is not { } turn || anchor is not { } at)
            return null;
        Span<ServiceCell> service = stackalloc ServiceCell[MaxServiceCells];
        var count = ServiceCells(stats, at, turn, footprint, service);
        for (var i = 0; i < count; i++)
        {
            var cell = service[i];
            if (stats.Structure is { Shipyard: true } && cell.Kind == ServiceKind.Exit)
                continue; // a shipyard's exit lies on the water
            if (!h.InBounds(cell.X, cell.Y) || !h.InBounds(cell.X + 1, cell.Y + 1))
                continue;
            int c0 = Corner(cell.X, cell.Y), c1 = Corner(cell.X + 1, cell.Y), c2 = Corner(cell.X + 1, cell.Y + 1), c3 = Corner(cell.X, cell.Y + 1);
            if (!ServiceCornersFit(c0, c1, c2, c3))
            {
                return cell.Kind switch
                {
                    ServiceKind.Exit => "exit blocked",
                    ServiceKind.Landing => "landing pad blocked",
                    _ => "loading point blocked",
                };
            }
        }

        return null;

        int Corner(int x, int y) => x >= rect.X0 && x <= rect.X1 && y >= rect.Y0 && y <= rect.Y1 ? level : h[x, y];
    }

    /// <summary>
    /// The ground's part of <see cref="SiteProblem"/> alone (<see cref="SiteGroundProblem"/>): for sites the port picks
    /// itself under rules of its own (a skirmish's starting kit).
    /// </summary>
    public string? GroundProblem(UnitStats stats, IReadOnlyList<(int X, int Y)> footprint, int heading, (int X, int Y) anchor) =>
        stats.Structure == null || footprint.Count == 0 ? null : SiteGroundProblem(stats, footprint, heading, anchor);

    /// <summary>
    /// Earth2150.exe 0x6AF180 on a cell's corners in ring order (x, y), (x+1, y), (x+1, y+1), (x, y+1): the spread at most
    /// <see cref="ServiceSpreadLimit"/>, and the cell's twist over the diagonal the corners' pattern picks at most
    /// <see cref="ServiceTwistLimit"/>.
    /// </summary>
    public static bool ServiceCornersFit(int c0, int c1, int c2, int c3)
    {
        var min = System.Math.Min(System.Math.Min(c0, c1), System.Math.Min(c2, c3));
        var max = System.Math.Max(System.Math.Max(c0, c1), System.Math.Max(c2, c3));
        if (max - min > ServiceSpreadLimit)
            return false;
        var low = 0;
        if (System.Math.Abs(c0 - min) <= System.Math.Abs(c0 - max))
            low |= 1;
        if (System.Math.Abs(c1 - min) <= System.Math.Abs(c1 - max))
            low |= 2;
        if (System.Math.Abs(c2 - min) <= System.Math.Abs(c2 - max))
            low |= 4;
        if (System.Math.Abs(c3 - min) <= System.Math.Abs(c3 - max))
            low |= 8;
        var diagonal = low switch
        {
            1 or 3 or 4 or 6 or 9 or 11 or 12 or 14 => 3,
            5 or 10 => 2,
            _ => 1,
        };
        var twist = (diagonal & 2) != 0 ? c1 + c3 - 2 * ((c0 + c2) >> 1) : c0 + c2 - 2 * ((c1 + c3) >> 1);
        return System.Math.Abs(twist) <= ServiceTwistLimit;
    }

    /// <summary>The height a building stands at: its level, or (never levelled) the ground at its anchor vertex.</summary>
    private int StandingLevel(Unit building)
    {
        if (building.GroundLevel != NoGroundLevel)
            return building.GroundLevel;
        var (x, y) = building.Position.Cell;
        return Heights is { } h && h.InBounds(x, y) ? h[x, y] : 0;
    }

    /// <summary>
    /// The level a building with <paramref name="stats"/> would stand at on <paramref name="footprint"/> (the placement
    /// ghost shows it there), or null without heights. Where the ground refuses a level, the anchor vertex.
    /// </summary>
    public int? SiteGroundLevel(UnitStats stats, IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor, int heading) =>
        Heights == null || footprint.Count == 0 ? null : LevelFor(stats, footprint, anchor, heading);

    /// <summary>The level written under a building: <see cref="SiteLevel"/> of its written rectangle, else its anchor vertex; a shipyard at most 32 above the water.</summary>
    private int LevelFor(UnitStats? stats, IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor, int heading)
    {
        var h = Heights!;
        var rect = WrittenRect(stats, footprint, anchor, heading);
        var level = SiteLevel(rect, out var mean) ? mean : h[anchor.X, anchor.Y];
        return Shipyard(stats) ? ShipyardLevel(rect, level) : level;
    }

    private static bool Shipyard(UnitStats? stats) => stats?.Structure is { Shipyard: true };

    /// <summary>A shipyard stands at most <see cref="ShipyardWaterMargin"/> above the water under its rectangle (0x418D50).</summary>
    private int ShipyardLevel((int X0, int Y0, int X1, int Y1) rect, int level)
    {
        var h = Heights!;
        var water = int.MinValue;
        for (var y = rect.Y0; y <= rect.Y1; y++)
        {
            for (var x = rect.X0; x <= rect.X1; x++)
            {
                if (h.IsWet(x, y))
                    water = System.Math.Max(water, h.WaterAt(x, y));
            }
        }

        return water != int.MinValue && level > water + ShipyardWaterMargin ? water + ShipyardWaterMargin : level;
    }

    // ---------------------------------------------------------------- construction sites

    /// <summary>
    /// A new construction site on the surface (<see cref="StartSite"/>) takes its level and the step by which a unit of work
    /// moves its vertices: the largest difference over the build time, at least 1 (0x418310).
    /// </summary>
    private void PrepareSiteGround(Unit site)
    {
        if (Heights is not { } h || site.Layer != SurfaceLayer || site.Footprint.Count == 0)
            return;
        var anchor = site.Position.Cell;
        var level = LevelFor(site.Stats, site.Footprint, anchor, site.Heading);
        var rect = WrittenRect(site.Stats, site.Footprint, anchor, site.Heading);
        var shipyard = Shipyard(site.Stats);
        var largest = 0;
        for (var y = rect.Y0; y <= rect.Y1; y++)
        {
            for (var x = rect.X0; x <= rect.X1; x++)
            {
                if (h.InBounds(x, y) && !(shipyard && h.IsWet(x, y)))
                    largest = System.Math.Max(largest, System.Math.Abs(h[x, y] - level));
            }
        }

        site.GroundLevel = level;
        site.LevelStep = System.Math.Max(largest / System.Math.Max(site.Stats.BuildTicks, 1), 1);
    }

    /// <summary>One unit of work on a site: every vertex of its rectangle a step closer to the level (0x42B470).</summary>
    private void StepSiteGround(Unit site)
    {
        if (site.LevelStep == 0 || Heights is not { } h)
            return;
        var rect = WrittenRect(site.Stats, site.Footprint, site.Position.Cell, site.Heading);
        var shipyard = Shipyard(site.Stats);
        var moved = false;
        for (var y = rect.Y0; y <= rect.Y1; y++)
        {
            for (var x = rect.X0; x <= rect.X1; x++)
            {
                if (!h.InBounds(x, y) || (shipyard && h.IsWet(x, y)))
                    continue;
                var height = h[x, y];
                if (height == site.GroundLevel)
                    continue;
                var next = System.Math.Abs(height - site.GroundLevel) >= site.LevelStep
                    ? height + (height < site.GroundLevel ? site.LevelStep : -site.LevelStep)
                    : site.GroundLevel;
                h.Set(x, y, next);
                moved = true;
            }
        }

        if (moved)
            _events.Add(new TerrainChanged(Tick, rect.X0, rect.Y0, rect.X1, rect.Y1));
    }

    /// <summary>A finished site: its rectangle at the level exactly, the ground costs around it derived again.</summary>
    private void FinishSiteGround(Unit site)
    {
        if (site.LevelStep == 0)
            return;
        site.LevelStep = 0;
        WriteGround(site.Stats, site.Footprint, site.Position.Cell, site.Heading, site.GroundLevel);
    }

    /// <summary>A site that goes before it is finished (cancelled, destroyed, removed) leaves its ground as far as it got, with its costs derived again.</summary>
    private void ReleaseSiteGround(Unit site)
    {
        if (site.LevelStep == 0 || Heights == null)
            return;
        site.LevelStep = 0;
        RederiveGround(WrittenRect(site.Stats, site.Footprint, site.Position.Cell, site.Heading));
    }

    // ---------------------------------------------------------------- buildings put down complete

    /// <summary>
    /// A building put down complete (a level's building when it loads, a starting kit's, an LC building touching down):
    /// its rectangle at once at its level (0x418D50). <paramref name="cells"/>: the cells to level when the building's own
    /// footprint is empty (a tunnel entrance's lift pad). Returns the vertex rectangle written, or null (no heights, not on
    /// the surface).
    /// </summary>
    public (int X0, int Y0, int X1, int Y1)? LevelBuildingGround(Unit building, IReadOnlyList<(int X, int Y)>? cells = null)
    {
        var footprint = cells ?? building.Footprint;
        if (Heights == null || building.Layer != SurfaceLayer || footprint.Count == 0)
            return null;
        var anchor = building.Position.Cell;
        building.GroundLevel = LevelFor(building.Stats, footprint, anchor, building.Heading);
        building.LevelStep = 0;
        return WriteGround(building.Stats, footprint, anchor, building.Heading, building.GroundLevel);
    }

    /// <summary>
    /// The ground under a building the simulation does not hold (a level's neutral buildings, presentation only): levelled
    /// like any other (0x418D50). Returns the vertex rectangle written and its level, or null without heights.
    /// </summary>
    public ((int X0, int Y0, int X1, int Y1) Rect, int Level)? LevelGroundUnder(IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor)
    {
        if (Heights == null || footprint.Count == 0)
            return null;
        var level = LevelFor(null, footprint, anchor, 0);
        return (WriteGround(null, footprint, anchor, 0, level), level);
    }

    /// <summary>
    /// An LC building touching down: a foundation within <see cref="StoredLevelReach"/> of its anchor vertex is kept, else
    /// the level is taken again from the ground now (0x418D50, its stored height +604).
    /// </summary>
    private void LandBuildingGround(Unit building)
    {
        if (Heights is not { } h || building.Layer != SurfaceLayer || building.Footprint.Count == 0)
            return;
        var (ax, ay) = building.Position.Cell;
        if (building.GroundLevel == NoGroundLevel || System.Math.Abs(building.GroundLevel - h[ax, ay]) > StoredLevelReach)
            building.GroundLevel = LevelFor(building.Stats, building.Footprint, (ax, ay), building.Heading);
        building.LevelStep = 0;
        WriteGround(building.Stats, building.Footprint, (ax, ay), building.Heading, building.GroundLevel);
    }

    /// <summary>Writes <paramref name="level"/> into the written rectangle (a shipyard's wet vertices excepted) and derives the costs around it again.</summary>
    private (int X0, int Y0, int X1, int Y1) WriteGround(UnitStats? stats, IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor, int heading, int level)
    {
        var h = Heights!;
        var rect = WrittenRect(stats, footprint, anchor, heading);
        var shipyard = Shipyard(stats);
        for (var y = rect.Y0; y <= rect.Y1; y++)
        {
            for (var x = rect.X0; x <= rect.X1; x++)
            {
                if (h.InBounds(x, y) && !(shipyard && h.IsWet(x, y)))
                    h.Set(x, y, level);
            }
        }

        RederiveGround(rect);
        return rect;
    }

    /// <summary>
    /// The ground costs of the cells touching a vertex rectangle, derived again from the heights (the level loader's rules,
    /// <see cref="TerrainHeights.CellRule"/>): wet cells and bridge decks keep theirs, a cost is set only where it changes,
    /// units whose way a newly blocked cell crosses plan again, and the renderer gets one <see cref="TerrainChanged"/>.
    /// </summary>
    private void RederiveGround((int X0, int Y0, int X1, int Y1) rect)
    {
        var h = Heights!;
        _groundBlocked.Clear();
        for (var y = rect.Y0 - 1; y <= rect.Y1; y++)
        {
            for (var x = rect.X0 - 1; x <= rect.X1; x++)
            {
                if (!Nav.InBounds(x, y) || (_worksCells.TryGetValue((x, y), out var piece) && _bridgeDecks.ContainsKey(piece)))
                    continue;
                var (cost, wet) = h.CellRule(x, y);
                if (wet || Nav.TerrainCost(x, y) == cost)
                    continue;
                if (cost == NavGrid.Blocked)
                    _groundBlocked.Add((x, y));
                Nav.SetTerrainCost(x, y, cost);
                _rederivedCells.Add(y * Nav.Width + x);
            }
        }

        if (_groundBlocked.Count > 0)
            ReplanThrough(_groundBlocked);
        _events.Add(new TerrainChanged(Tick, rect.X0, rect.Y0, rect.X1, rect.Y1));
    }
}
