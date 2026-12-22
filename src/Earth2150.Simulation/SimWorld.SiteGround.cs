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
/// <item>a shipyard leaves the vertices of its water cells alone (the cells of a water class, whose class levelling does
/// not change) and stands at most 32 above the water (building type 7).</item>
/// </list>
/// The building stands at its level (<see cref="Unit.GroundLevel"/>). Ground costs and the soil and slope classes around
/// the rectangle are derived again once the ground is final (a finished, cancelled or destroyed site, a building put
/// down, a building going away: <see cref="ReleaseBuildingGround"/>), as the original bakes the rectangle again only then.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary><see cref="Unit.GroundLevel"/> of a building that was never levelled (no terrain, underground, older snapshots).</summary>
    public const int NoGroundLevel = int.MinValue;
    /// <summary>Largest <see cref="Unit.GroundLevel"/> a snapshot may carry: the LND's u16 heights in raw 8.8 units.</summary>
    private const int MaxGroundLevel = 0xFFFF;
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
    /// <summary>Ticks between the <see cref="TerrainChanged"/> events of a site being levelled (the HUD redraws every 5 ticks).</summary>
    private const int LevelEventInterval = 5;

    private readonly List<(int X, int Y)> _groundBlocked = [];

    /// <summary>
    /// A neutral building the level loader levelled the ground under (<see cref="LevelGroundUnder"/>): its cells, their bounding box
    /// and its level, for the site check's ring (<see cref="SiteGroundProblem"/>).
    /// </summary>
    private readonly record struct NeutralGround(int X0, int Y0, int X1, int Y1, (int X, int Y)[] Cells, int Level);

    /// <summary>
    /// The level's neutral buildings, which the port levels at load but does not simulate (0x428630 compares every building of
    /// the ring). Level data: filled in file order by every peer's fresh load, rebuilt by each, so it needs no snapshot entry and
    /// no hash.
    /// </summary>
    private readonly List<NeutralGround> _neutralGround = [];

    /// <summary>The rectangle of no vertex (<c>X1 &lt; X0</c>): what a building with a cell off the map gets: the check refuses a site with one, and a building put down with one is not levelled.</summary>
    private static readonly (int X0, int Y0, int X1, int Y1) NoRect = (0, 0, -1, -1);

    /// <summary>How far from its anchor any cell of a building can lie, for the ring check's prefilter (a generous bound).</summary>
    private const int FootprintReach = 16;

    /// <summary>
    /// The most footprint cells a snapshot entity keeps: its cells are kept within <see cref="FootprintReach"/> of its anchor
    /// and once each (SimWorld.Snapshot), a 33 × 33 box of 1,089 cells at most; live footprints have at most 16 (a 4×4 mask
    /// within 3 cells of its anchor).
    /// </summary>
    private const int MaxFootprintCells = FootprintReach * 2 * FootprintReach * 2;

    /// <summary>
    /// Vertex rectangle (inclusive) of a building's cells: the bounding box's corners (0x54A320). A cell off the map (a crafted
    /// level or snapshot can have one, far out) gives <see cref="NoRect"/>, so the rectangle never wraps around or leaves the
    /// vertex grid; so does one wider or taller than <c>FootprintReach * 2</c> cells (bounds the work per levelling step).
    /// </summary>
    private static (int X0, int Y0, int X1, int Y1) SiteRect(TerrainHeights h, IReadOnlyList<(int X, int Y)> footprint)
    {
        if (h.VerticesX < 2 || h.VerticesY < 2)
            return NoRect; // no cell at all (a degenerate level)
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
        for (var i = 0; i < footprint.Count; i++)
        {
            var (x, y) = footprint[i];
            if ((uint)x > (uint)(h.VerticesX - 2) || (uint)y > (uint)(h.VerticesY - 2))
                return NoRect;
            x0 = System.Math.Min(x0, x);
            y0 = System.Math.Min(y0, y);
            x1 = System.Math.Max(x1, x);
            y1 = System.Math.Max(y1, y);
        }

        // No building is wider or taller than FootprintReach * 2 cells; a crafted level or snapshot with cells in opposite corners
        // would make every levelling step a walk over the whole map, so the bound caps the work per step.
        if (footprint.Count == 0 || x1 - x0 >= FootprintReach * 2 || y1 - y0 >= FootprintReach * 2)
            return NoRect;
        return (x0, y0, x1 + 1, y1 + 1);
    }

    /// <summary>
    /// The rectangle whose ground is written: <see cref="SiteRect"/>, for a landing zone one row further towards its pad
    /// (0x418310, 0x418D50: building type 29, the pad's cell compared with the anchor), kept on the vertex grid.
    /// </summary>
    private static (int X0, int Y0, int X1, int Y1) WrittenRect(TerrainHeights h, UnitStats? stats, IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor, int heading)
    {
        var rect = SiteRect(h, footprint);
        if (rect.X1 < rect.X0 || stats?.Structure is not { Role: StructureRole.LandingZone })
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

        return (System.Math.Max(rect.X0, 0), System.Math.Max(rect.Y0, 0), System.Math.Min(rect.X1, h.VerticesX - 1), System.Math.Min(rect.Y1, h.VerticesY - 1));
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
        // The rectangle lies on the vertex grid (SiteRect, WrittenRect), so the margins can not overflow; none (a cell off the map) is refused.
        if (x1 < x0 || y1 < y0 || x0 - 2 < 0 || y0 - 2 < 0 || x1 + 3 >= h.VerticesX || y1 + 3 >= h.VerticesY)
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
    /// <see cref="SiteNeighbourLimit"/> from it (the simulation's buildings and the level's neutral ones); with the
    /// <paramref name="heading"/> and <paramref name="anchor"/>, a service cell on the map (a shipyard's exit excepted, it lies
    /// on the water) whose corners, the level put in where they lie on the site, spread more than
    /// <see cref="ServiceSpreadLimit"/> or twist more than <see cref="ServiceTwistLimit"/> (0x6AF180). The original shows no
    /// message; the existing refusals stand in. Without heights (test worlds) nothing is refused.
    /// </summary>
    private string? SiteGroundProblem(UnitStats stats, IReadOnlyList<(int X, int Y)> footprint, int? heading, (int X, int Y)? anchor, SiteKnowledge? known)
    {
        if (Heights is not { } h)
            return null;
        var rect = SiteRect(h, footprint);
        if (!SiteLevel(rect, out var level))
            return "site blocked"; // also a cell off the map (no rectangle)

        // Buildings on the ring of cells around the site (0x428630: an LC hull on its way down by its foundation, others by
        // their height). A building's footprint lies near its anchor (masks span 4 cells; meshes without a mask take their
        // bounds, in practice well within FootprintReach), so far ones are skipped unseen. A shipyard is compared by its mean,
        // not the level its water bounds give it, as 0x4292D0 compares with 0x6AE180's mean.
        int rx0 = rect.X0 - 1, ry0 = rect.Y0 - 1, rx1 = rect.X1, ry1 = rect.Y1;
        for (int u = 0, n = SiteBuildingSlots(known); u < n; u++)
        {
            if (!SiteBuildingAt(u, SurfaceLayer, known, out var building))
                continue;
            var (ax, ay) = building.Anchor;
            if (ax < rx0 - FootprintReach || ax > rx1 + FootprintReach || ay < ry0 - FootprintReach || ay > ry1 + FootprintReach)
                continue;
            var cells = building.Footprint;
            for (var i = 0; i < cells.Count; i++)
            {
                var (x, y) = cells[i];
                if (x < rx0 || x > rx1 || y < ry0 || y > ry1)
                    continue;
                if (System.Math.Abs(building.Level - level) > SiteNeighbourLimit)
                    return "site blocked";
                break;
            }
        }

        // The level's neutral buildings (not in _units) count the same; the bounding box is the prefilter.
        foreach (var neutral in _neutralGround)
        {
            if (neutral.X1 < rx0 || neutral.X0 > rx1 || neutral.Y1 < ry0 || neutral.Y0 > ry1 || System.Math.Abs(neutral.Level - level) <= SiteNeighbourLimit)
                continue;
            foreach (var (x, y) in neutral.Cells)
            {
                if (x >= rx0 && x <= rx1 && y >= ry0 && y <= ry1)
                    return "site blocked";
            }
        }

        if (heading is not { } turn || anchor is not { } at)
            return null;
        Span<ServiceCell> service = stackalloc ServiceCell[MaxServiceCells];
        var count = ServiceCells(stats, at, turn, footprint, service);
        for (var i = 0; i < count; i++)
        {
            var cell = service[i];
            if (ServiceCornersBlocked(h, rect, level, stats, cell))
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
    }

    /// <summary>
    /// Whether the ground refuses one service cell of a site (<see cref="SiteGroundProblem"/>'s corner test, 0x6AF180): its
    /// corners with the <paramref name="level"/> put in where they lie on the site's <paramref name="rect"/> spread or twist
    /// too much. A shipyard's exit lies on the water and a cell off the map has no corners: neither is refused. Allocation-free.
    /// </summary>
    private static bool ServiceCornersBlocked(TerrainHeights h, (int X0, int Y0, int X1, int Y1) rect, int level, UnitStats stats, ServiceCell cell)
    {
        if (stats.Structure is { Shipyard: true } && cell.Kind == ServiceKind.Exit)
            return false;
        if (!h.InBounds(cell.X, cell.Y) || !h.InBounds(cell.X + 1, cell.Y + 1))
            return false;
        return !ServiceCornersFit(Corner(cell.X, cell.Y), Corner(cell.X + 1, cell.Y), Corner(cell.X + 1, cell.Y + 1), Corner(cell.X, cell.Y + 1));

        int Corner(int x, int y) => x >= rect.X0 && x <= rect.X1 && y >= rect.Y0 && y <= rect.Y1 ? level : h[x, y];
    }

    /// <summary>
    /// Whether the ground refuses a site's service <paramref name="cell"/> (one of <see cref="ServiceCells"/> for the site's
    /// heading and anchor; the <paramref name="footprint"/> gives the site's rectangle): the corner test of
    /// <see cref="SiteGroundProblem"/>, which the placement plan marks per cell. False when the level itself is refused (the whole
    /// site is then) or without heights. The level is computed once per call; allocation-free (the ghost asks every frame).
    /// </summary>
    public bool ServiceCellGroundBlocked(UnitStats stats, IReadOnlyList<(int X, int Y)> footprint, ServiceCell cell)
    {
        if (Heights is not { } h)
            return false;
        var rect = SiteRect(h, footprint);
        return SiteLevel(rect, out var level) && ServiceCornersBlocked(h, rect, level, stats, cell);
    }

    /// <summary>
    /// The ground's part of <see cref="SiteProblem"/> alone (<see cref="SiteGroundProblem"/>): for sites the port picks
    /// itself under rules of its own (a skirmish's starting kit).
    /// </summary>
    public string? GroundProblem(UnitStats stats, IReadOnlyList<(int X, int Y)> footprint, int heading, (int X, int Y) anchor) =>
        stats.Structure == null || footprint.Count == 0 ? null : SiteGroundProblem(stats, footprint, heading, anchor, null);

    /// <summary>
    /// Earth2150.exe 0x6AF180 on a cell's corners in ring order (x, y), (x+1, y), (x+1, y+1), (x, y+1): the spread at most
    /// <see cref="ServiceSpreadLimit"/>, and the cell's twist over the diagonal the corners' pattern picks at most
    /// <see cref="ServiceTwistLimit"/>.
    /// </summary>
    public static bool ServiceCornersFit(int c0, int c1, int c2, int c3)
    {
        // In long: the method is public, so the sums can not overflow however large the inputs.
        long min = System.Math.Min(System.Math.Min(c0, c1), System.Math.Min(c2, c3));
        long max = System.Math.Max(System.Math.Max(c0, c1), System.Math.Max(c2, c3));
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
        long a0 = c0, a1 = c1, a2 = c2, a3 = c3;
        var twist = (diagonal & 2) != 0 ? a1 + a3 - 2 * ((a0 + a2) >> 1) : a0 + a2 - 2 * ((a1 + a3) >> 1);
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
        Heights is not { } h || SiteRect(h, footprint) == NoRect ? null : LevelFor(h, stats, footprint, anchor, heading);

    /// <summary>The level written under a building: <see cref="SiteLevel"/> of its written rectangle, else its anchor vertex; a shipyard at most 32 above the water.</summary>
    private int LevelFor(TerrainHeights h, UnitStats? stats, IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor, int heading)
    {
        var rect = WrittenRect(h, stats, footprint, anchor, heading);
        var level = SiteLevel(rect, out var mean) ? mean : h[anchor.X, anchor.Y];
        return Shipyard(stats) ? ShipyardLevel(h, rect, level) : level;
    }

    private static bool Shipyard(UnitStats? stats) => stats?.Structure is { Shipyard: true };

    /// <summary>
    /// Whether a shipyard leaves the vertex (<paramref name="x"/>, <paramref name="y"/>) alone: it is the top-left corner of a cell of
    /// a water class (0x418D50 skips by the cell's class, 0x700). The class stays as levelling goes on, as the vertex's own wetness does
    /// not: a dry shore vertex carries the lake's level and turns wet part-way once the level takes it under.
    /// </summary>
    private bool KeptByShipyard(bool shipyard, int x, int y) =>
        shipyard && Nav.ClassAt(x, y) is NavGrid.ClassWater or NavGrid.ClassDeepWater;

    /// <summary>
    /// A shipyard stands at most <see cref="ShipyardWaterMargin"/> above the water under its rectangle (0x418D50), and here no
    /// lower than the water [port]: its mean takes in the sea floor, and the original's dock-side shift of the rectangle
    /// (0x42A9E0), which likely keeps that out, is not ported; a level below the lake would sink the yard's land side under
    /// water while its cells kept their dry ground rules (see <see cref="RederiveGround"/>).
    /// </summary>
    private int ShipyardLevel(TerrainHeights h, (int X0, int Y0, int X1, int Y1) rect, int level)
    {
        var water = int.MinValue;
        for (var y = rect.Y0; y <= rect.Y1; y++)
        {
            for (var x = rect.X0; x <= rect.X1; x++)
            {
                if (KeptByShipyard(true, x, y))
                    water = System.Math.Max(water, h.WaterAt(x, y));
            }
        }

        return water == int.MinValue ? level : System.Math.Clamp(level, water, water + ShipyardWaterMargin);
    }

    // ---------------------------------------------------------------- construction sites

    /// <summary>
    /// A new construction site on the surface (<see cref="StartSite"/>) takes its level and the step by which a unit of work
    /// moves its vertices: the largest difference over the work (<see cref="UnitStats.WorkTicks"/>), at least 1 (0x418310).
    /// </summary>
    private void PrepareSiteGround(Unit site)
    {
        if (Heights is not { } h || site.Layer != SurfaceLayer || SiteRect(h, site.Footprint) == NoRect)
            return;
        var anchor = site.Position.Cell;
        var level = LevelFor(h, site.Stats, site.Footprint, anchor, site.Heading);
        var rect = WrittenRect(h, site.Stats, site.Footprint, anchor, site.Heading);
        var shipyard = Shipyard(site.Stats);
        var largest = 0;
        for (var y = rect.Y0; y <= rect.Y1; y++)
        {
            for (var x = rect.X0; x <= rect.X1; x++)
            {
                if (!KeptByShipyard(shipyard, x, y))
                    largest = System.Math.Max(largest, System.Math.Abs(h[x, y] - level));
            }
        }

        site.GroundLevel = level;
        site.LevelStep = System.Math.Max(largest / site.Stats.WorkTicks, 1);
    }

    /// <summary>One unit of work on a site: every vertex of its rectangle a step closer to the level (0x42B470).</summary>
    private void StepSiteGround(Unit site)
    {
        // A step and a level that make sense: a snapshot is read from disk (SimWorld.Snapshot clears a step without a level).
        if (site.LevelStep <= 0 || site.GroundLevel == NoGroundLevel || Heights is not { } h)
            return;
        var rect = WrittenRect(h, site.Stats, site.Footprint, site.Position.Cell, site.Heading);
        var shipyard = Shipyard(site.Stats);
        var moved = false;
        for (var y = rect.Y0; y <= rect.Y1; y++)
        {
            for (var x = rect.X0; x <= rect.X1; x++)
            {
                if (KeptByShipyard(shipyard, x, y))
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

        // At most one event a site every LevelEventInterval ticks (the HUD redraws at 4 Hz), however many builders work on it, so the
        // tick allocates little; the final ground reaches the renderer through the event FinishSiteGround raises (RederiveGround).
        // Presentation only: not hashed, not in snapshots.
        if (moved && (site.LevelEventTick == int.MinValue || Tick - site.LevelEventTick >= LevelEventInterval))
        {
            site.LevelEventTick = Tick;
            _events.Add(new TerrainChanged(Tick, rect.X0, rect.Y0, rect.X1, rect.Y1));
        }
    }

    /// <summary>A finished site: its rectangle at the level exactly, the ground costs around it derived again.</summary>
    private void FinishSiteGround(Unit site)
    {
        if (site.LevelStep == 0)
            return;
        site.LevelStep = 0;
        if (site.GroundLevel == NoGroundLevel || Heights is not { } h)
            return;
        WriteGround(h, site.Stats, site.Footprint, site.Position.Cell, site.Heading, site.GroundLevel);
    }

    /// <summary>
    /// A building that goes away (a site cancelled or destroyed before it is finished, a finished building destroyed, sold or
    /// removed) leaves its ground as it is (as far as it got, for a site), and the costs and classes around its written
    /// rectangle are derived again, as the original bakes the rectangle again when a building goes (0x420860 → 0x561180 →
    /// 0x6ABD00): a neighbouring site's steps may have changed a shared vertex since the ground was last derived there.
    /// </summary>
    private void ReleaseBuildingGround(Unit building)
    {
        building.LevelStep = 0;
        if (building.GroundLevel == NoGroundLevel || !building.IsStructure || building.Layer != SurfaceLayer || Heights is not { } h)
            return; // never levelled: no ground of its own
        // An LC building lost on its way down carries its foundation but wrote no ground: the bake only derives the costs
        // again from the heights as they are, so it changes nothing there. A tunnel entrance (empty footprint, levelled over
        // its lift pad's cells) gets no rectangle here and its pad is not baked again [simplification].
        RederiveGround(h, WrittenRect(h, building.Stats, building.Footprint, building.Position.Cell, building.Heading));
    }

    // ---------------------------------------------------------------- buildings put down complete

    /// <summary>
    /// A building put down complete (a level's building when it loads, a starting kit's, an LC building touching down):
    /// its rectangle at once at its level (0x418D50). <paramref name="cells"/>: the cells to level when the building's own
    /// footprint is empty (a tunnel entrance's lift pad). Returns the vertex rectangle written, or null (no heights, not on
    /// the surface, a cell off the map: then the building keeps no level).
    /// </summary>
    public (int X0, int Y0, int X1, int Y1)? LevelBuildingGround(Unit building, IReadOnlyList<(int X, int Y)>? cells = null)
    {
        var footprint = cells ?? building.Footprint;
        // Only a structure holds a level (as a snapshot restores it).
        if (Heights is not { } h || !building.IsStructure || building.Layer != SurfaceLayer || SiteRect(h, footprint) == NoRect)
            return null;
        var anchor = building.Position.Cell;
        building.GroundLevel = LevelFor(h, building.Stats, footprint, anchor, building.Heading);
        building.LevelStep = 0;
        return WriteGround(h, building.Stats, footprint, anchor, building.Heading, building.GroundLevel);
    }

    /// <summary>
    /// The ground under a building the simulation does not hold (a level's neutral buildings, presentation only): levelled
    /// like any other (0x418D50), and remembered for the site check's ring (<see cref="_neutralGround"/>). Returns the vertex
    /// rectangle written and its level, or null without heights or with a cell off the map.
    /// </summary>
    public ((int X0, int Y0, int X1, int Y1) Rect, int Level)? LevelGroundUnder(IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor)
    {
        if (Heights is not { } h || SiteRect(h, footprint) == NoRect)
            return null;
        var level = LevelFor(h, null, footprint, anchor, 0);
        var rect = WriteGround(h, null, footprint, anchor, 0, level);
        if (rect.X1 >= rect.X0)
        {
            var cells = new (int X, int Y)[footprint.Count];
            for (var i = 0; i < cells.Length; i++)
                cells[i] = footprint[i];
            var box = SiteRect(h, footprint);
            _neutralGround.Add(new NeutralGround(box.X0, box.Y0, box.X1, box.Y1, cells, level));
        }

        return (rect, level);
    }

    /// <summary>
    /// An LC building touching down: a foundation within <see cref="StoredLevelReach"/> of its anchor vertex is kept, else
    /// the level is taken again from the ground now (0x418D50, its stored height +604).
    /// </summary>
    private void LandBuildingGround(Unit building)
    {
        if (Heights is not { } h || !building.IsStructure || building.Layer != SurfaceLayer || SiteRect(h, building.Footprint) == NoRect)
            return;
        var (ax, ay) = building.Position.Cell;
        if (building.GroundLevel == NoGroundLevel || System.Math.Abs(building.GroundLevel - h[ax, ay]) > StoredLevelReach)
            building.GroundLevel = LevelFor(h, building.Stats, building.Footprint, (ax, ay), building.Heading);
        building.LevelStep = 0;
        WriteGround(h, building.Stats, building.Footprint, (ax, ay), building.Heading, building.GroundLevel);
    }

    /// <summary>Writes <paramref name="level"/> into the written rectangle (a shipyard's water cells' vertices excepted) and derives the costs around it again.</summary>
    private (int X0, int Y0, int X1, int Y1) WriteGround(TerrainHeights h, UnitStats? stats, IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) anchor, int heading, int level)
    {
        var rect = WrittenRect(h, stats, footprint, anchor, heading);
        var shipyard = Shipyard(stats);
        for (var y = rect.Y0; y <= rect.Y1; y++)
        {
            for (var x = rect.X0; x <= rect.X1; x++)
            {
                if (!KeptByShipyard(shipyard, x, y))
                    h.Set(x, y, level);
            }
        }

        RederiveGround(h, rect);
        return rect;
    }

    /// <summary>
    /// The ground costs and classes of the cells touching a vertex rectangle, derived again from the heights (the level
    /// loader's rules, <see cref="TerrainHeights.CellRule"/>, <see cref="RederiveClass"/>): bridge decks (a level's or a built
    /// one) keep theirs, and so do cells that are wet once the ground is final; a cost is set only where it changes, units
    /// whose way a newly blocked cell crosses plan again, and the renderer gets one <see cref="TerrainChanged"/>.
    /// [simplification] The water, shallow and class flags are not derived again: a cell that levelling left partly or wholly
    /// under water would keep its ground rules. A shipyard stands no lower than the water (<see cref="ShipyardLevel"/>), but
    /// elsewhere a written vertex can still end under a water level (a landing zone's pad row, which <see cref="WrittenRect"/>
    /// reaches, can hold a dry vertex above a lake that the level takes under); such a cell keeps its ground rules too.
    /// </summary>
    private void RederiveGround(TerrainHeights h, (int X0, int Y0, int X1, int Y1) rect)
    {
        if (rect.X1 < rect.X0 || rect.Y1 < rect.Y0)
            return; // no vertex of the building on the map
        _groundBlocked.Clear();
        for (var y = rect.Y0 - 1; y <= rect.Y1; y++)
        {
            for (var x = rect.X0 - 1; x <= rect.X1; x++)
            {
                if (!Nav.InBounds(x, y) || Nav.IsDeck(x, y)) // a deck (a level's or a built bridge's) keeps its forced cost
                    continue;
                var (cost, wet) = h.CellRule(x, y);
                if (wet)
                    continue; // see the simplification above
                var changed = RederiveClass(h, x, y);
                if (Nav.TerrainCost(x, y) != cost)
                {
                    if (cost == NavGrid.Blocked)
                        _groundBlocked.Add((x, y));
                    Nav.SetTerrainCost(x, y, cost);
                    changed = true;
                }

                if (changed)
                    _rederivedCells.Add(y * Nav.Width + x);
            }
        }

        if (_groundBlocked.Count > 0)
            ReplanThrough(_groundBlocked);
        _events.Add(new TerrainChanged(Tick, rect.X0, rect.Y0, rect.X1, rect.Y1));
    }

    /// <summary>
    /// A dry cell of the soil or slope class takes the one its slope gives now (the original's bake, 0x6ABD00: a slope of
    /// <see cref="TerrainHeights.SlopeClassLimit"/> or more is the slope class, the movement delays' sand speeds); sand, bank,
    /// water and bridge cells keep theirs, the simulation holds no vertex materials. Returns whether the class changed.
    /// </summary>
    private bool RederiveClass(TerrainHeights h, int x, int y)
    {
        var current = Nav.ClassAt(x, y);
        if (current is not (NavGrid.ClassSoil or NavGrid.ClassSlope))
            return false;
        var next = h.Slope(x, y) >= TerrainHeights.SlopeClassLimit ? NavGrid.ClassSlope : NavGrid.ClassSoil;
        if (next == current)
            return false;
        Nav.SetClass(x, y, next);
        return true;
    }
}
