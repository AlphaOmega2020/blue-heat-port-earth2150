using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Naval rules: where buildings (shipyards in particular) may stand, and which targets a unit can chase.
/// <para>
/// The original levels place every shipyard (EDBWB, UCSBWB) on the shore line with its dock facing the water: part of
/// the footprint over water, the rest on dry land. Here a shipyard site must cover both, every cell must be free dry
/// ground or open water (no cliffs, buildings, bridge decks or works), and open water reachable from a neighbouring cell
/// must be big enough to sail (<see cref="ShipyardMinWater"/> cells), so produced ships can leave the dock.
/// </para>
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Navigable water cells a shipyard needs next to its dock (a pond is not a harbour).</summary>
    public const int ShipyardMinWater = 48;

    /// <summary>
    /// Why a building with <paramref name="stats"/> cannot stand on <paramref name="footprint"/>, or null when it can.
    /// With a <paramref name="heading"/> (binary angle) a shipyard's dock must face the water: the footprint's front
    /// edge reaches into the water and its back edge stands on land. Every building keeps units free to move (see
    /// SimWorld.Access): it may not cover a production exit lane or cut off a pocket holding a ground unit or a production
    /// exit, and with the <paramref name="anchor"/> a production building's door must open onto open ground, and the
    /// cells its units use (the exit of production buildings, shipyards, teleporters and tunnel entrances, a landing pad,
    /// loading points) must be free of buildings and, on land, drivable (<see cref="ServiceCells"/>; the original's
    /// 0x428630, for shipyards 0x4292D0). No footprint cell may hold a building, also not one the grid lets units onto (a
    /// finished tunnel entrance, a teleporter's pad: 0x428630 refuses a building's cell), nor another building's exit,
    /// landing pad or loading point (<see cref="TakenServiceCells"/>, checked with or without the anchor). A tunnel
    /// entrance's cells are checked below as well (<see cref="EntranceBelowProblem"/>). With <paramref name="known"/> (a
    /// placement preview) the same rules judge what that player knows of the map, and land the player never explored takes
    /// nothing ("unexplored"); orders are decided without it.
    /// </summary>
    public string? SiteProblem(UnitStats stats, IReadOnlyList<(int X, int Y)> footprint, int? heading = null, (int X, int Y)? anchor = null,
        SiteKnowledge? known = null)
    {
        if (stats.Structure == null || footprint.Count == 0)
            return "not a building";
        if (Unexplored(footprint, known))
            return "unexplored";
        var open = OpenBuildingCells(SurfaceLayer, _openCells, known);
        if (stats.Structure.Shipyard)
        {
            return ShipyardSiteProblem(footprint, heading, open, known) ?? SiteGroundProblem(stats, footprint, heading, anchor, known) ??
                ServiceProblem(stats, footprint, heading, anchor, open, known) ?? AccessProblem(stats, footprint, heading, anchor, known) ??
                TakenProblem(footprint, TakenServiceCells(SurfaceLayer, footprint, _takenCells, known));
        }

        for (var i = 0; i < footprint.Count; i++)
        {
            var c = footprint[i];
            if (SiteCellBlocked(c.X, c.Y, open, known))
                return "site blocked"; // a unit on a cell stops the site: the original's builders give up, 0x428630
        }

        // The ground (SimWorld.SiteGround) reports after the cells, as 0x428630 checks the level once its cells are clear, and
        // before the service cells; another building's exit lane (AccessProblem) reports after those, as it did before the
        // other service cells were kept.
        return EntranceBelowProblem(stats, footprint, known) ?? SiteGroundProblem(stats, footprint, heading, anchor, known) ??
            ServiceProblem(stats, footprint, heading, anchor, open, known) ?? AccessProblem(stats, footprint, heading, anchor, known) ??
            TakenProblem(footprint, TakenServiceCells(SurfaceLayer, footprint, _takenCells, known));
    }

    /// <summary>
    /// Whether a footprint cell can carry a shipyard: free dry ground or water (shore or open, no bridge deck), no building on
    /// it (also not a finished tunnel entrance or a teleporter's pad).
    /// </summary>
    public bool ShipyardCellFree(int x, int y) => ShipyardCellFree(x, y, OpenBuildingCells(SurfaceLayer, _openCells, null), null);

    private bool ShipyardCellFree(int x, int y, List<(int X, int Y)> open, SiteKnowledge? known)
    {
        var nav = SiteNav(SurfaceLayer, known);
        return !HasWorks(x, y, known) && !nav.IsOccupied(x, y) && !UnitStandsAt(SurfaceLayer, x, y, known) && !Covers(open, (x, y)) &&
            !nav.IsDeck(x, y) && !InBorder(x, y) && (nav.IsPassable(x, y) || nav.IsWater(x, y));
    }

    private string? ShipyardSiteProblem(IReadOnlyList<(int X, int Y)> footprint, int? heading, List<(int X, int Y)> open, SiteKnowledge? known)
    {
        var nav = SiteNav(SurfaceLayer, known);
        int water = 0, land = 0;
        for (var i = 0; i < footprint.Count; i++)
        {
            var (x, y) = footprint[i];
            if (!ShipyardCellFree(x, y, open, known))
                return "site blocked";
            if (nav.IsWater(x, y))
                water++;
            else
                land++;
        }

        if (water == 0)
            return "shipyard needs water";
        if (land == 0)
            return "shipyard needs a shore";
        if (heading is { } h)
        {
            // Dock direction, rounded to the axes: 0 = +x, 1 = +y, 2 = -x, 3 = -y.
            var quadrant = ((h + 8192) & 0xFFFF) / 16384;
            int dx = quadrant switch { 0 => 1, 2 => -1, _ => 0 }, dy = quadrant switch { 1 => 1, 3 => -1, _ => 0 };
            int front = int.MinValue, back = int.MaxValue;
            for (var i = 0; i < footprint.Count; i++)
            {
                var along = footprint[i].X * dx + footprint[i].Y * dy;
                front = System.Math.Max(front, along);
                back = System.Math.Min(back, along);
            }

            bool frontWater = false, backLand = false;
            for (var i = 0; i < footprint.Count; i++)
            {
                var (x, y) = footprint[i];
                var along = x * dx + y * dy;
                frontWater |= along == front && nav.IsWater(x, y);
                backLand |= along == back && !nav.IsWater(x, y);
            }

            if (!frontWater)
                return "dock must face the water";
            if (!backLand)
                return "shipyard needs a shore";
        }

        return DockWater(footprint, nav) >= ShipyardMinWater ? null : "shipyard needs open water";
    }

    /// <summary>How far from the footprint a ship may leave the dock (the shore next to it is often shallow).</summary>
    private const int DockReach = 3;

    /// <summary>
    /// Navigable water cells reachable from the dock (cells within <see cref="DockReach"/> of the footprint), counted up
    /// to <see cref="ShipyardMinWater"/>.
    /// </summary>
    /// <remarks>
    /// Runs on the placement flood buffers (see SimWorld.Access) without allocating: the HUD asks it for many spots along a
    /// coast while a shipyard is being placed.
    /// </remarks>
    private int DockWater(IReadOnlyList<(int X, int Y)> footprint, NavGrid nav)
    {
        BeginFloods();
        int width = nav.Width, height = nav.Height;
        var inside = NextFloodStamp();
        int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
        for (var i = 0; i < footprint.Count; i++)
        {
            var (x, y) = footprint[i];
            if (nav.InBounds(x, y))
                _floodWall[y * width + x] = inside;
            minX = System.Math.Min(minX, x);
            maxX = System.Math.Max(maxX, x);
            minY = System.Math.Min(minY, y);
            maxY = System.Math.Max(maxY, y);
        }

        // The dock cells first (as DockCells lists them), then the water reachable from them.
        var seen = NextFloodStamp();
        _floodCells.Clear();
        for (var d = 1; d <= DockReach; d++)
        {
            for (var y = minY - d; y <= maxY + d; y++)
            {
                for (var x = minX - d; x <= maxX + d; x++)
                {
                    var ring = System.Math.Max(System.Math.Max(minX - x, x - maxX), System.Math.Max(minY - y, y - maxY));
                    if (ring == d && nav.IsPassable(x, y, MovementClass.Naval) && _floodSeen[y * width + x] != seen)
                    {
                        _floodSeen[y * width + x] = seen;
                        _floodCells.Add(y * width + x);
                    }
                }
            }
        }

        for (var head = 0; head < _floodCells.Count && _floodCells.Count < ShipyardMinWater; head++)
        {
            var i = _floodCells[head];
            var y = i / width;
            var x = i - y * width;
            for (var d = 0; d < 8; d++)
            {
                int dx = Pathfinder.DirectionX[d], dy = Pathfinder.DirectionY[d];
                if ((uint)(x + dx) >= (uint)width || (uint)(y + dy) >= (uint)height)
                    continue;
                // The planned yard's cells count as its corners (Flood).
                var next = i + dy * width + dx;
                if (_floodWall[next] == inside || _floodSeen[next] == seen || (d >= 4 && (_floodWall[i + dx] == inside || _floodWall[i + dy * width] == inside)) ||
                    !nav.CanStep(x, y, dx, dy, MovementClass.Naval))
                    continue;
                _floodSeen[next] = seen;
                _floodCells.Add(next);
            }
        }

        return _floodCells.Count;
    }

    /// <summary>Navigable cells within <see cref="DockReach"/> of a footprint's bounds, nearest rings first (row-major within a ring).</summary>
    private IEnumerable<(int X, int Y)> DockCells(IReadOnlyList<(int X, int Y)> footprint)
    {
        if (footprint.Count == 0)
            yield break;
        int minX = footprint.Min(c => c.X), maxX = footprint.Max(c => c.X), minY = footprint.Min(c => c.Y), maxY = footprint.Max(c => c.Y);
        for (var d = 1; d <= DockReach; d++)
        {
            for (var y = minY - d; y <= maxY + d; y++)
            {
                for (var x = minX - d; x <= maxX + d; x++)
                {
                    var ring = System.Math.Max(System.Math.Max(minX - x, x - maxX), System.Math.Max(minY - y, y - maxY));
                    if (ring == d && Nav.IsPassable(x, y, MovementClass.Naval))
                        yield return (x, y);
                }
            }
        }
    }

    /// <summary>
    /// Where a ship built at <paramref name="yard"/> appears: the dock water nearest to <paramref name="from"/>, open water
    /// (not a cut-off pool, see <see cref="IsOpenCell"/>) first.
    /// </summary>
    private (int X, int Y) ShipExit(Unit yard, FixVec2 from)
    {
        var footprint = yard.Footprint.Count > 0 ? yard.Footprint : [yard.Position.Cell];
        (int X, int Y)? best = null;
        var bestDistance = Fix.MaxValue;
        var bestRing = int.MaxValue;
        var bestOpen = false;
        int minX = footprint.Min(c => c.X), maxX = footprint.Max(c => c.X), minY = footprint.Min(c => c.Y), maxY = footprint.Max(c => c.Y);
        foreach (var cell in DockCells(footprint))
        {
            // Open water first, then the closest ring (ships leave right at the dock), then nearest to the rally point.
            var open = IsOpenCell(cell.X, cell.Y, MovementClass.Naval, yard.Layer);
            var ring = System.Math.Max(System.Math.Max(minX - cell.X, cell.X - maxX), System.Math.Max(minY - cell.Y, cell.Y - maxY));
            var d = (FixVec2.CellCenter(cell.X, cell.Y) - from).LengthSquared;
            if ((open && !bestOpen) || (open == bestOpen && (ring < bestRing || (ring == bestRing && d < bestDistance))))
            {
                best = cell;
                bestOpen = open;
                bestRing = ring;
                bestDistance = d;
            }
        }

        return best ?? ApproachCell(from, yard, MovementClass.Naval);
    }

    /// <summary>
    /// Ships carry guns with limited traverse (e.g. ±135° on the ED patrol boat): a ship lying still with its target in
    /// range turns its hull until one of them bears (ground units keep their current behaviour).
    /// </summary>
    private void BringGunsToBear(Unit unit, Unit target)
    {
        if (unit.IsMoving || OnGroundSegment(unit) || unit.IsDisabled || unit.Weapons.Count == 0 || !InRange(unit, target, MaxRangeOf(unit)))
            return;
        var toTarget = target.Position - unit.Position;
        var absolute = BinaryAngle.Atan2(toTarget.Y, toTarget.X);
        foreach (var weapon in unit.Weapons)
        {
            if (System.Math.Abs(BinaryAngle.Delta(unit.Heading + weapon.Stats.MountYaw, absolute)) <= weapon.Stats.YawHalfRange)
                return;
        }

        unit.Heading = BinaryAngle.TurnTowards(unit.Heading, absolute - unit.Weapons[0].Stats.MountYaw, unit.TurnRate / TicksPerSecond);
    }

    /// <summary>
    /// Whether an idle unit should chase <paramref name="target"/> to bring it into range. Ships and ground units do not
    /// chase what stands where they cannot go (a ship after a tank inland, a tank after a ship offshore): they would stop
    /// at the shore out of range and hold fire on everything else. They still shoot it once it comes into range.
    /// Buildings stand on land: ground units close in on them, ships only on those at the water's edge. And nothing is
    /// chased that the unit cannot get within weapon range of from where it can drive (a building across a river or on
    /// a plateau): it would park as close as it gets and keep that target, its guns locked on it, for ever.
    /// </summary>
    private bool CanChase(Unit unit, Unit target)
    {
        var movement = unit.Stats.Movement;
        if (movement == MovementClass.Air || target.Layer != unit.Layer)
            return true;
        if (movement != MovementClass.Hover)
        {
            if (target.IsStructure)
            {
                if (movement == MovementClass.Naval && !target.Footprint.Any(c => Nav.IsWater(c.X, c.Y)))
                    return false;
            }
            else if (target.IsAirborne)
            {
                if (movement == MovementClass.Naval)
                    return false;
            }
            else if (!NavFor(unit.Layer).IsPassable(target.Position.Cell.X, target.Position.Cell.Y, movement))
            {
                return false;
            }
        }

        return CanGetInRange(unit, target);
    }

    /// <summary>
    /// Whether a cell of the unit's walkable area (the pathfinder's connected regions) lies within its weapon range of
    /// <paramref name="target"/>. True when the unit stands where it cannot move (it escapes first; no judgement then).
    /// </summary>
    private bool CanGetInRange(Unit unit, Unit target)
    {
        var movement = unit.Stats.Movement;
        var area = ReachableArea(unit.Position.Cell, movement, unit.Layer);
        if (area == 0)
            return true;
        var regions = PathfinderFor(unit.Layer).RegionMap(movement);
        int width = Nav.Width, height = Nav.Height;
        var range = MaxRangeOf(unit);
        var rangeSquared = range * range;
        var reach = range.FloorToInt() + 1;
        var (tx, ty) = target.Position.Cell;
        for (var y = System.Math.Max(ty - reach, 0); y <= System.Math.Min(ty + reach, height - 1); y++)
        {
            for (var x = System.Math.Max(tx - reach, 0); x <= System.Math.Min(tx + reach, width - 1); x++)
            {
                if (regions[y * width + x] == area && (FixVec2.CellCenter(x, y) - target.Position).LengthSquared <= rangeSquared)
                    return true;
            }
        }

        return false;
    }
}
