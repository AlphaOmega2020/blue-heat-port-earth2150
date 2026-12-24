using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>What <see cref="SimWorld.AuditAccess"/> found wrong with an entity.</summary>
public enum AccessIssueKind
{
    /// <summary>A production building's door opens onto blocked ground or a pocket: its units leave on another side.</summary>
    ExitBlocked,
    /// <summary>No open ground next to a production building at all: its units appear on the nearest open ground further out.</summary>
    FactorySealed,
    /// <summary>A unit stands where its movement class cannot be (inside a footprint, on a cliff, a tank on water): it drives out.</summary>
    UnitOnBlockedCell,
    /// <summary>A unit stands in a pocket, a walkable area of fewer than <see cref="SimWorld.OpenAreaCells"/> cells.</summary>
    UnitInPocket,
}

/// <summary>One finding of <see cref="SimWorld.AuditAccess"/>: the entity, the cell concerned and the size of its walkable area.</summary>
public sealed record AccessIssue(AccessIssueKind Kind, int UnitId, string TypeId, int Owner, int X, int Y, int Layer, int Area);

/// <summary>
/// Getting units out and keeping them free to move.
/// <list type="bullet">
/// <item>Production: a unit appears in front of the building's door (<see cref="StructureStats.Exit"/>, the original's MV
/// slot, turned with the building) if it can get away from there, i.e. the cell belongs to an open area (a walkable area
/// of at least <see cref="OpenAreaCells"/> cells); otherwise on the open cell next to the building nearest to the door,
/// and only when the building is sealed in, on the nearest open cell further out. Without a rally point it then drives
/// a few cells on, so the exit stays clear for the next unit.</item>
/// <item>Escape: a unit standing where it cannot move (inside a footprint, on a cliff or a trench, a tank on water) first
/// drives to the nearest open cell, both when it plans a path and, when idle, by itself.</item>
/// <item>Placement (<see cref="SiteProblem"/>): a building may not cover a production building's exit lane, a production
/// building's own door must open onto open ground, and a building may not cut off a pocket holding a ground unit or a
/// production building's exit.</item>
/// </list>
/// Areas are the pathfinder's connected regions (a flood fill over the open steps per movement class, cached per grid version), so
/// everything here is deterministic.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>A walkable area smaller than this (cells) is a pocket: a dead end between buildings, cliffs and water.</summary>
    public const int OpenAreaCells = 32;

    /// <summary>How far (cells) spawn and escape searches look for open ground: from the map's edge past its closed border (17 cells on the levels, SimWorld.Border).</summary>
    private const int FreeCellSearchRadius = 20;

    /// <summary>How far (cells) a new unit without a rally point drives on from the building.</summary>
    private const int ExitClearance = 3;

    /// <summary>Idle units check every this many ticks (staggered by id) whether they stand where they cannot move.</summary>
    private const int EscapeInterval = 10;

    /// <summary>
    /// Copies the pathfinder's connected regions of the surface for a movement class (0: no such unit stands there) and their sizes by
    /// id. Public for the computer players' map (a read, no state).
    /// </summary>
    public void CopySurfaceRegions(MovementClass movement, int[] regions, List<int> sizes) => _pathfinder.CopyRegions(movement, regions, sizes);

    private Pathfinder PathfinderFor(int layer) =>
        layer == UndergroundLayer ? _undergroundPathfinder ??= new Pathfinder(Underground) : _pathfinder;

    /// <summary>Cells of the walkable area around (x, y) for a movement class on a layer (0 if a unit cannot stand there).</summary>
    public int AreaSize(int x, int y, MovementClass movement, int layer = SurfaceLayer)
    {
        if (movement == MovementClass.Air)
            return NavFor(layer).InBounds(x, y) ? Nav.Width * Nav.Height : 0;
        PathfinderFor(layer).Region(x, y, movement, out var size);
        return size;
    }

    /// <summary>Whether a unit can stand on the cell and get away from it: part of an area of at least <see cref="OpenAreaCells"/> cells.</summary>
    public bool IsOpenCell(int x, int y, MovementClass movement, int layer = SurfaceLayer) =>
        AreaSize(x, y, movement, layer) >= OpenAreaCells;

    /// <summary>
    /// The cell nearest to <paramref name="cell"/> where a unit of <paramref name="movement"/> can stand and get away
    /// (<see cref="IsOpenCell"/>): ring by ring up to <paramref name="radius"/>, the closest within the ring, row-major on
    /// ties. Without one, the nearest passable cell (unless <paramref name="openOnly"/>), else null.
    /// </summary>
    public (int X, int Y)? FreeCellNear((int X, int Y) cell, MovementClass movement, int layer = SurfaceLayer, int radius = FreeCellSearchRadius,
        bool openOnly = false)
    {
        var nav = NavFor(layer);
        (int X, int Y)? fallback = null;
        var fallbackDistance = int.MaxValue;
        for (var r = 0; r <= radius; r++)
        {
            (int X, int Y)? best = null;
            var bestDistance = int.MaxValue;
            for (var dy = -r; dy <= r; dy++)
            {
                var stride = dy == -r || dy == r ? 1 : 2 * r; // the ring only
                for (var dx = -r; dx <= r; dx += stride)
                {
                    int x = cell.X + dx, y = cell.Y + dy;
                    if (!nav.IsPassable(x, y, movement))
                        continue;
                    var d = dx * dx + dy * dy;
                    if (fallback == null || d < fallbackDistance)
                    {
                        fallback = (x, y);
                        fallbackDistance = d;
                    }

                    if (d < bestDistance && IsOpenCell(x, y, movement, layer))
                    {
                        best = (x, y);
                        bestDistance = d;
                    }
                }
            }

            if (best != null)
                return best;
            if (fallback != null)
                fallbackDistance = -1; // keep the first ring that had a passable cell
        }

        return openOnly ? null : fallback;
    }

    // ---------------------------------------------------------------- exits and production

    /// <summary>
    /// The cell in front of a production building's door: <see cref="StructureStats.Exit"/> (default one cell ahead of the
    /// anchor) turned with the building's <paramref name="heading"/> (rounded to quarter turns, like the original's
    /// footprints), then further ahead until it is outside the footprint.
    /// </summary>
    public static (int X, int Y) ExitCellOf(UnitStats stats, (int X, int Y) anchor, int heading, IReadOnlyList<(int X, int Y)> footprint)
    {
        var (fx, fy) = ExitDirection(heading);
        var (ox, oy) = Turn(stats.Structure?.Exit ?? (1, 0), heading);
        var cell = (X: anchor.X + ox, Y: anchor.Y + oy);
        for (var i = 0; i < 16 && Covers(footprint, cell); i++)
            cell = (cell.X + fx, cell.Y + fy);
        return cell;
    }

    /// <summary>The cell in front of a production building's door (see <see cref="ExitCellOf"/>).</summary>
    public (int X, int Y) ExitCell(Unit building) => ExitCellOf(building.Stats, building.Position.Cell, building.Heading, building.Footprint);

    /// <summary>Direction units leave a building through its door: the heading rounded to the nearest axis.</summary>
    public static (int X, int Y) ExitDirection(int heading) => Turn((1, 0), heading);

    /// <summary>Turns a model-space offset (x ahead, y to the right) by a heading rounded to quarter turns.</summary>
    private static (int X, int Y) Turn((int X, int Y) v, int heading) => (((heading + 8192) & 0xFFFF) / 16384) switch
    {
        0 => v,
        1 => (-v.Y, v.X),
        2 => (-v.X, -v.Y),
        _ => (v.Y, -v.X),
    };

    internal static bool Covers(IReadOnlyList<(int X, int Y)> footprint, (int X, int Y) cell)
    {
        for (var i = 0; i < footprint.Count; i++)
        {
            if (footprint[i] == cell)
                return true;
        }

        return false;
    }

    /// <summary>Cells next to a footprint (8-neighbourhood), row-major.</summary>
    private static List<(int X, int Y)> RingCells(IReadOnlyList<(int X, int Y)> footprint, bool diagonals = true) =>
        RingCells(footprint, diagonals, []);

    /// <summary>Cells next to a footprint like <see cref="RingCells(IReadOnlyList{ValueTuple{int, int}}, bool)"/>, written to <paramref name="ring"/> (cleared first).</summary>
    private static List<(int X, int Y)> RingCells(IReadOnlyList<(int X, int Y)> footprint, bool diagonals, List<(int X, int Y)> ring)
    {
        ring.Clear();
        if (footprint.Count == 0)
            return ring;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        for (var i = 0; i < footprint.Count; i++)
        {
            var (x, y) = footprint[i];
            minX = System.Math.Min(minX, x);
            maxX = System.Math.Max(maxX, x);
            minY = System.Math.Min(minY, y);
            maxY = System.Math.Max(maxY, y);
        }

        for (var y = minY - 1; y <= maxY + 1; y++)
        {
            for (var x = minX - 1; x <= maxX + 1; x++)
            {
                if (Covers(footprint, (x, y)))
                    continue;
                var next = Covers(footprint, (x + 1, y)) || Covers(footprint, (x - 1, y)) || Covers(footprint, (x, y + 1)) || Covers(footprint, (x, y - 1)) ||
                           (diagonals && (Covers(footprint, (x + 1, y + 1)) || Covers(footprint, (x - 1, y + 1)) || Covers(footprint, (x + 1, y - 1)) ||
                                          Covers(footprint, (x - 1, y - 1))));
                if (next)
                    ring.Add((x, y));
            }
        }

        return ring;
    }

    /// <summary>
    /// Where a unit of <paramref name="movement"/> produced by <paramref name="factory"/> appears: the cell in front of
    /// the door if it can get away from there; otherwise the open cell next to the building nearest to the door (another
    /// side); when the building is sealed in, the nearest open cell further out; failing all that the nearest passable
    /// cell next to it. Never inside a footprint or on ground the unit cannot move on. Aircraft take off at the door.
    /// </summary>
    private (int X, int Y) SpawnCell(Unit factory, MovementClass movement)
    {
        var exit = ExitCell(factory);
        if (movement == MovementClass.Air || IsOpenCell(exit.X, exit.Y, movement, factory.Layer))
            return exit;

        var nav = NavFor(factory.Layer);
        var footprint = factory.Footprint.Count > 0 ? factory.Footprint : [factory.Position.Cell];
        (int X, int Y)? best = null, passable = null;
        int bestDistance = int.MaxValue, passableDistance = int.MaxValue;
        foreach (var cell in RingCells(footprint))
        {
            if (!nav.IsPassable(cell.X, cell.Y, movement))
                continue;
            var d = (cell.X - exit.X) * (cell.X - exit.X) + (cell.Y - exit.Y) * (cell.Y - exit.Y);
            if (d < passableDistance)
            {
                passable = cell;
                passableDistance = d;
            }

            if (d < bestDistance && IsOpenCell(cell.X, cell.Y, movement, factory.Layer))
            {
                best = cell;
                bestDistance = d;
            }
        }

        return best ?? FreeCellNear(exit, movement, factory.Layer, openOnly: true) ?? passable ?? exit;
    }

    /// <summary>
    /// A new unit without a rally point drives a few cells on, away from the building (the original drives it from the
    /// production point inside to the move point in front of the door), so the exit stays free for the next one. It
    /// stops on a cell of its own area that no other unit stands on.
    /// </summary>
    private void LeaveExit(Unit unit, Unit factory)
    {
        var footprint = factory.Footprint.Count > 0 ? factory.Footprint : [factory.Position.Cell];
        var spawn = unit.Position.Cell;
        int minX = footprint.Min(c => c.X), maxX = footprint.Max(c => c.X), minY = footprint.Min(c => c.Y), maxY = footprint.Max(c => c.Y);
        int dx = spawn.X < minX ? -1 : spawn.X > maxX ? 1 : 0, dy = spawn.Y < minY ? -1 : spawn.Y > maxY ? 1 : 0;
        if (dx == 0 && dy == 0)
            return;

        var movement = unit.Stats.Movement;
        var nav = NavFor(unit.Layer);
        var area = movement == MovementClass.Air ? 0 : PathfinderFor(unit.Layer).Region(spawn.X, spawn.Y, movement, out _);
        // Cells other units stand on or are heading for (the previous unit may still be on its way).
        var taken = new HashSet<(int X, int Y)>();
        foreach (var other in _units)
        {
            if (other == unit || !other.IsAlive || other.IsStructure || other.Layer != unit.Layer)
                continue;
            taken.Add(other.Position.Cell);
            if (other.Path.Count > 0)
                taken.Add(other.Path[^1]);
        }

        var target = (X: spawn.X + dx * ExitClearance, Y: spawn.Y + dy * ExitClearance);
        for (var r = 0; r <= 2; r++)
        {
            for (var y = target.Y - r; y <= target.Y + r; y++)
            {
                for (var x = target.X - r; x <= target.X + r; x++)
                {
                    if (System.Math.Max(System.Math.Abs(x - target.X), System.Math.Abs(y - target.Y)) != r || (x, y) == spawn ||
                        !nav.IsPassable(x, y, movement) || taken.Contains((x, y)))
                        continue;
                    if (area != 0 && PathfinderFor(unit.Layer).Region(x, y, movement, out _) != area)
                        continue;
                    unit.Order = UnitOrder.Move;
                    PlanPath(unit, (x, y), unit.Layer);
                    return;
                }
            }
        }
    }

    // ---------------------------------------------------------------- escaping blocked cells

    /// <summary>
    /// For a unit about to plan a path: the open cell to drive to first when it stands where it cannot move (inside a
    /// footprint, on a cliff); null when it can move from where it is (or cannot move at all: aircraft, lift riders,
    /// immobile units).
    /// </summary>
    private (int X, int Y)? EscapeCell(Unit unit)
    {
        if (unit.IsStructure || unit.Stats.Movement == MovementClass.Air || unit.LiftTicks > 0 || unit.Speed <= Fix.Zero)
            return null;
        var cell = unit.Position.Cell;
        if (NavFor(unit.Layer).IsPassable(cell.X, cell.Y, unit.Stats.Movement))
            return null;
        return FreeCellNear(cell, unit.Stats.Movement, unit.Layer);
    }

    /// <summary>An idle unit standing where it cannot move drives straight to the nearest open cell (checked every <see cref="EscapeInterval"/> ticks).</summary>
    private void EscapeIfBlocked(Unit unit)
    {
        if ((Tick + unit.Id) % EscapeInterval != 0 || EscapeCell(unit) is not { } free)
            return;
        unit.Path.Clear();
        unit.Path.Add(free);
        unit.PathIndex = 0;
        unit.Order = UnitOrder.Move;
    }

    /// <summary>
    /// For a freshly loaded level: units the level placed where they could not get away (on blocked cells or in pockets,
    /// none on the original's levels, where the port's rules are the original's) drive to the
    /// nearest open cell when the game starts. They stay where they are until the first tick, so scripts still find them
    /// by their cells. Returns how many were sent.
    /// </summary>
    public int ReleaseStrandedUnits()
    {
        var sent = 0;
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.IsStructure || unit.Stats.Movement == MovementClass.Air || unit.LiftTicks > 0 || unit.Speed <= Fix.Zero)
                continue;
            var cell = unit.Position.Cell;
            if (IsOpenCell(cell.X, cell.Y, unit.Stats.Movement, unit.Layer) ||
                FreeCellNear(cell, unit.Stats.Movement, unit.Layer, openOnly: true) is not { } free)
                continue;
            unit.Path.Clear();
            unit.Path.Add(free);
            unit.PathIndex = 0;
            unit.Order = UnitOrder.Move;
            sent++;
        }

        return sent;
    }

    // ---------------------------------------------------------------- placement

    // Bounded flood fills over the surface for the placement rule (ground units): visit stamps, the cells of the
    // footprint being checked, and cells already covered by a flood of the current check.
    private int[] _floodSeen = [];
    private int[] _floodWall = [];
    private int[] _floodDone = [];
    private int _floodStamp;
    private readonly List<int> _floodCells = [];
    // Exit lanes (door cell and the one beyond) of the surface production buildings, rebuilt by every check (the HUD
    // checks between ticks, so nothing may be cached that the next commands would see).
    private readonly List<(int X, int Y)> _exitLanes = [];
    // The cells around the site being checked and a pocket found next to it (a placement check runs often while the HUD
    // shows a plan, and many times a frame while it marks a shipyard's spots).
    private readonly List<(int X, int Y)> _ringCells = [];
    private readonly List<int> _pocketCells = [];

    /// <summary>Prepares the flood arrays for one placement check (stamps never wrap during a check).</summary>
    private void BeginFloods()
    {
        var cells = Nav.Width * Nav.Height;
        if (_floodSeen.Length != cells || _floodStamp > int.MaxValue - 65536)
        {
            _floodSeen = new int[cells];
            _floodWall = new int[cells];
            _floodDone = new int[cells];
            _floodStamp = 0;
        }
    }

    private int NextFloodStamp() => ++_floodStamp;

    /// <summary>
    /// Ground-passable surface cells reachable from <paramref name="start"/> by the steps units take (<see cref="NavGrid.CanStep"/>), not
    /// entering cells whose <see cref="_floodWall"/> mark is <paramref name="wall"/> (0: none) nor passing them diagonally (the cells of a
    /// planned building, whose corners count as closed), counted up to <paramref name="limit"/>.
    /// The cells found are left in <see cref="_floodCells"/>.
    /// </summary>
    private int Flood((int X, int Y) start, int wall, int limit, NavGrid nav)
    {
        int width = nav.Width, height = nav.Height;
        var stamp = NextFloodStamp();
        _floodCells.Clear();
        var first = start.Y * width + start.X;
        _floodSeen[first] = stamp;
        _floodCells.Add(first);
        for (var head = 0; head < _floodCells.Count && _floodCells.Count < limit; head++)
        {
            var i = _floodCells[head];
            var y = i / width;
            var x = i - y * width;
            for (var d = 0; d < 8; d++)
            {
                int dx = Pathfinder.DirectionX[d], dy = Pathfinder.DirectionY[d];
                if ((uint)(x + dx) >= (uint)width || (uint)(y + dy) >= (uint)height)
                    continue;
                var next = i + dy * width + dx;
                if (_floodSeen[next] == stamp || (wall != 0 && (_floodWall[next] == wall || (d >= 4 && (_floodWall[i + dx] == wall || _floodWall[i + dy * width] == wall)))) ||
                    !nav.CanStep(x, y, dx, dy, MovementClass.Ground))
                    continue;
                _floodSeen[next] = stamp;
                _floodCells.Add(next);
            }
        }

        return System.Math.Min(_floodCells.Count, limit);
    }

    private List<(int X, int Y)> ExitLanes(SiteKnowledge? known)
    {
        _exitLanes.Clear();
        for (int u = 0, n = SiteBuildingSlots(known); u < n; u++)
        {
            if (SiteBuildingAt(u, SurfaceLayer, known, out var building) && building.Stats.Structure is { Role: StructureRole.Factory, Shipyard: false })
            {
                var exit = ExitCellOf(building.Stats, building.Anchor, building.Heading, building.Footprint);
                var (dx, dy) = ExitDirection(building.Heading);
                _exitLanes.Add(exit);
                _exitLanes.Add((exit.X + dx, exit.Y + dy));
            }
        }

        return _exitLanes;
    }

    /// <summary>
    /// The part of <see cref="SiteProblem"/> that keeps units free to move: production exit lanes stay clear, a production
    /// building's own door opens onto open ground (with <paramref name="heading"/> and <paramref name="anchor"/>), and no
    /// pocket cut off by the building holds a ground unit or a production exit. Surface, ground units.
    /// </summary>
    private string? AccessProblem(UnitStats stats, IReadOnlyList<(int X, int Y)> footprint, int? heading, (int X, int Y)? anchor, SiteKnowledge? known)
    {
        var nav = SiteNav(SurfaceLayer, known);
        var lanes = ExitLanes(known);
        foreach (var lane in lanes)
        {
            if (Covers(footprint, lane))
                return "keep the factory exit clear";
        }

        BeginFloods();
        var wall = NextFloodStamp();
        for (var i = 0; i < footprint.Count; i++)
        {
            var (x, y) = footprint[i];
            if (Nav.InBounds(x, y))
                _floodWall[y * Nav.Width + x] = wall;
        }

        // The door of a new production building must open onto open ground.
        if (stats.Structure is { Role: StructureRole.Factory, Shipyard: false } && heading is { } h && anchor is { } a)
        {
            var exit = ExitCellOf(stats, a, h, footprint);
            if (!nav.IsPassable(exit.X, exit.Y) || HasWorks(exit.X, exit.Y, known) || Flood(exit, wall, OpenAreaCells, nav) < OpenAreaCells)
                return "exit blocked";
        }

        // Areas next to the site, by a side or by a corner (a diagonal step passes closed cells), that it would cut off: a pocket may
        // not hold a ground unit or a production exit.
        var done = wall;
        foreach (var cell in RingCells(footprint, diagonals: true, _ringCells))
        {
            if (!nav.IsPassable(cell.X, cell.Y) || _floodDone[cell.Y * Nav.Width + cell.X] == done)
                continue;
            var size = Flood(cell, wall, OpenAreaCells, nav);
            foreach (var i in _floodCells)
                _floodDone[i] = done;
            if (size >= OpenAreaCells)
                continue;
            _pocketCells.Clear();
            _pocketCells.AddRange(_floodCells);
            // A pocket already: the building does not make it one. In the known copy the mist counts as closed, so an area that
            // borders land never explored may be open on the map: it is not taken for a pocket, and the preview judges it as one
            // the building makes (what lies in the mist, a unit or an exit there, still tells nothing: next to the mist the
            // preview may judge either way from the order, see SiteKnowledge).
            if (Flood(cell, 0, OpenAreaCells, nav) < OpenAreaCells && !BordersUnexplored(_floodCells, known))
                continue;
            if (PocketProblem(_pocketCells, lanes, known) is { } problem)
                return problem;
        }

        return null;
    }

    /// <summary>Whether a cell beside one of the flooded cells is land the player never explored (always false for the map).</summary>
    private bool BordersUnexplored(List<int> cells, SiteKnowledge? known)
    {
        if (known == null)
            return false;
        for (var k = 0; k < cells.Count; k++)
        {
            int x = cells[k] % Nav.Width, y = cells[k] / Nav.Width;
            for (var d = 0; d < 8; d++)
            {
                if (Unexplored(x + Pathfinder.DirectionX[d], y + Pathfinder.DirectionY[d], known))
                    return true;
            }
        }

        return false;
    }

    private readonly List<int> _cutOffCells = [];

    /// <summary>
    /// The surface cells (indices) of the pockets a building on <paramref name="footprint"/> would cut off, found as
    /// <see cref="AccessProblem"/> finds them (pockets there already are left out). For a builder's choice of where to stand
    /// before its site is up (SimWorld.PlannedSites): such a cell counts as out of reach, as it will be once the site stands,
    /// and a builder in it would keep the site off ("would trap units"). The list is reused by the next call.
    /// </summary>
    private List<int> CellsCutOffBy(IReadOnlyList<(int X, int Y)> footprint)
    {
        _cutOffCells.Clear();
        BeginFloods();
        var wall = NextFloodStamp();
        for (var i = 0; i < footprint.Count; i++)
        {
            var (x, y) = footprint[i];
            if (Nav.InBounds(x, y))
                _floodWall[y * Nav.Width + x] = wall;
        }

        var done = wall;
        foreach (var cell in RingCells(footprint, diagonals: true, _ringCells))
        {
            if (!Nav.IsPassable(cell.X, cell.Y) || _floodDone[cell.Y * Nav.Width + cell.X] == done)
                continue;
            var size = Flood(cell, wall, OpenAreaCells, Nav);
            foreach (var i in _floodCells)
                _floodDone[i] = done;
            if (size >= OpenAreaCells)
                continue;
            _pocketCells.Clear();
            _pocketCells.AddRange(_floodCells);
            if (Flood(cell, 0, OpenAreaCells, Nav) < OpenAreaCells)
                continue; // a pocket already: the building does not make it one
            _cutOffCells.AddRange(_pocketCells);
        }

        return _cutOffCells;
    }

    /// <summary>Why a pocket (surface cell indices) may not be cut off: a ground unit or a production exit in it.</summary>
    private string? PocketProblem(List<int> pocket, List<(int X, int Y)> lanes, SiteKnowledge? known)
    {
        var width = Nav.Width;
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.Layer != SurfaceLayer || unit.IsStructure || unit.Stats.Movement != MovementClass.Ground)
                continue;
            var (x, y) = unit.Position.Cell;
            if (pocket.Contains(y * width + x) && (known == null || known.Sees(unit)))
                return "would trap units";
        }

        foreach (var (x, y) in lanes)
        {
            if (Nav.InBounds(x, y) && pocket.Contains(y * width + x))
                return "would block a factory exit";
        }

        return null;
    }

    // ---------------------------------------------------------------- audit

    /// <summary>
    /// Production buildings whose door opens onto blocked ground or a pocket, and units standing on blocked cells or in
    /// pockets, in id order (level checks: the smoke test reports them for every level).
    /// </summary>
    public List<AccessIssue> AuditAccess()
    {
        var issues = new List<AccessIssue>();
        foreach (var unit in _units)
        {
            if (!unit.IsAlive)
                continue;
            if (unit.Stats.Structure is { Role: StructureRole.Factory } structure)
            {
                if (structure.Shipyard)
                    continue;
                var exit = ExitCell(unit);
                var exitArea = AreaSize(exit.X, exit.Y, MovementClass.Ground, unit.Layer);
                if (exitArea >= OpenAreaCells)
                    continue;
                var footprint = unit.Footprint.Count > 0 ? unit.Footprint : [unit.Position.Cell];
                var sealedIn = !RingCells(footprint).Any(c => IsOpenCell(c.X, c.Y, MovementClass.Ground, unit.Layer));
                issues.Add(new AccessIssue(sealedIn ? AccessIssueKind.FactorySealed : AccessIssueKind.ExitBlocked, unit.Id, unit.TypeId, unit.Owner,
                    exit.X, exit.Y, unit.Layer, exitArea));
                continue;
            }

            if (unit.IsStructure || unit.Stats.Movement == MovementClass.Air || unit.Speed <= Fix.Zero)
                continue;
            var (x, y) = unit.Position.Cell;
            var area = AreaSize(x, y, unit.Stats.Movement, unit.Layer);
            if (!NavFor(unit.Layer).IsPassable(x, y, unit.Stats.Movement))
                issues.Add(new AccessIssue(AccessIssueKind.UnitOnBlockedCell, unit.Id, unit.TypeId, unit.Owner, x, y, unit.Layer, 0));
            else if (area < OpenAreaCells)
                issues.Add(new AccessIssue(AccessIssueKind.UnitInPocket, unit.Id, unit.TypeId, unit.Owner, x, y, unit.Layer, area));
        }

        return issues;
    }
}
