using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>What a building's service cell is for (see <see cref="SimWorld.ServiceCells"/>).</summary>
public enum ServiceKind
{
    /// <summary>The cell in front of the door: bases, factories, shipyards, teleporters, tunnel entrances.</summary>
    Exit,
    /// <summary>A landing zone's pad.</summary>
    Landing,
    /// <summary>Where vehicles load or unload containers: mines, refineries, transport bases.</summary>
    Loading,
}

/// <summary>A cell outside a building that its units use, and what for.</summary>
public readonly record struct ServiceCell(int X, int Y, ServiceKind Kind);

/// <summary>Whether a building placed somewhere would get power, as the plan on the ground shows it.</summary>
public enum SitePower
{
    /// <summary>Gets power, or needs none.</summary>
    Ok,
    /// <summary>No power network of the player in reach (a power plant: the player has networks, but none in reach).</summary>
    NoNetwork,
    /// <summary>In reach of networks, none of which has the power to spare.</summary>
    NoRoom,
}

/// <summary>
/// The plan of a building being placed, as the original shows it (docs/roadmap/interface.md, "Building placement"): the
/// cells its units use outside it (the exit, a landing pad, loading points), which must be drivable and free of buildings
/// (<see cref="SiteProblem"/>), the arrow in front of it that shows which way it faces, and whether it would get power.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The most service cells a building has: an exit or a landing pad, and two loading points.</summary>
    public const int MaxServiceCells = 3;

    /// <summary>
    /// The service cells of a building with <paramref name="stats"/> on <paramref name="footprint"/> at
    /// <paramref name="anchor"/> and <paramref name="heading"/>, written to <paramref name="cells"/> (room for
    /// <see cref="MaxServiceCells"/>); returns how many. The exit of bases, factories, shipyards, teleporters and tunnel
    /// entrances (a production building's as <see cref="ExitCellOf"/> gives it), a landing zone's pad, and the loading
    /// points of the mines, refineries and transport bases that take or hand over containers.
    /// </summary>
    public static int ServiceCells(UnitStats stats, (int X, int Y) anchor, int heading, IReadOnlyList<(int X, int Y)> footprint, Span<ServiceCell> cells)
    {
        if (stats.Structure is not { } s)
            return 0;
        var count = 0;
        if (s.Role == StructureRole.Factory)
        {
            var exit = ExitCellOf(stats, anchor, heading, footprint);
            cells[count++] = new ServiceCell(exit.X, exit.Y, ServiceKind.Exit);
        }
        else if (s.Role is StructureRole.Teleporter or StructureRole.TunnelEntrance && s.Exit is { } door)
            Add(door, ServiceKind.Exit, cells);

        if (s.Role == StructureRole.LandingZone)
            Add(PadOffset(s), ServiceKind.Landing, cells); // the cell its transporter uses, also without an LN slot
        if (s.Loading1 is { } first)
            Add(first, ServiceKind.Loading, cells);
        if (s.Loading2 is { } second)
            Add(second, ServiceKind.Loading, cells);
        return count;

        void Add((int X, int Y) offset, ServiceKind kind, Span<ServiceCell> into)
        {
            var (ox, oy) = Turn(offset, heading);
            into[count++] = new ServiceCell(anchor.X + ox, anchor.Y + oy, kind);
        }
    }

    // Cells of buildings the navigation grid lets units onto, on the surface and below, collected once per check like the
    // exit lanes (SimWorld.Access): a site's cells then cost one pass over the units, not one each.
    private readonly List<(int X, int Y)> _openCells = [], _openCellsBelow = [];
    // The service cells of the buildings near a site, on the surface and below, collected once per check the same way.
    private readonly List<(int X, int Y)> _takenCells = [], _takenCellsBelow = [];

    /// <summary>
    /// How far from its anchor a building's service cell can lie: footprints span at most four cells, and the model's
    /// exit, landing and loading slots lie next to them (FootprintTests), so a few cells; the margin keeps the fallback
    /// exit (<see cref="ExitCellOf"/>, walked out of the footprint) inside.
    /// </summary>
    private const int ServiceReach = 6;

    /// <summary>
    /// Whether a service cell is unusable: ground vehicles cannot drive on it, works are planned there, or a building
    /// stands there (also one the navigation grid lets units onto: a finished tunnel entrance, a teleporter's pad). A unit
    /// on it does not count.
    /// </summary>
    public bool ServiceCellBlocked(int x, int y) => ServiceCellBlocked(x, y, OpenBuildingCells(SurfaceLayer, _openCells, null), null);

    private bool ServiceCellBlocked(int x, int y, List<(int X, int Y)> open, SiteKnowledge? known) =>
        !SiteNav(SurfaceLayer, known).IsPassable(x, y) || HasWorks(x, y, known) || Covers(open, (x, y));

    /// <summary>
    /// Whether a service <paramref name="cell"/> of a building with <paramref name="stats"/> is unusable, as Earth2150.exe
    /// 0x428630 checks it. Exits, landing pads and loading points as <see cref="ServiceCellBlocked(int, int)"/>; a factory's
    /// door also falls under the port's rule of <see cref="AccessProblem"/> (open ground, not a pocket). A shipyard's exit
    /// lies on the water: only a building stands in its way (0x4292D0 refuses a building on the MV cell), here also works,
    /// a bridge deck or the map's edge. A tunnel entrance's exit is checked underground too: with a tunnel under it, no
    /// building may stand there below; without one, it may not lie over hard rock (0x428630, building type 25: tile flag
    /// 0x80000, tunnel plane 0x41). <paramref name="known"/>: as for <see cref="SiteProblem"/>.
    /// </summary>
    public bool ServiceCellBlocked(UnitStats stats, ServiceCell cell, SiteKnowledge? known = null) =>
        ServiceCellBlocked(stats, cell, OpenBuildingCells(SurfaceLayer, _openCells, known), known);

    private bool ServiceCellBlocked(UnitStats stats, ServiceCell cell, List<(int X, int Y)> open, SiteKnowledge? known)
    {
        var (x, y) = (cell.X, cell.Y);
        if (cell.Kind == ServiceKind.Exit && stats.Structure is { Shipyard: true })
        {
            var nav = SiteNav(SurfaceLayer, known);
            return !nav.InBounds(x, y) || nav.IsOccupied(x, y) || nav.IsDeck(x, y) || HasWorks(x, y, known) || Covers(open, (x, y));
        }

        if (ServiceCellBlocked(x, y, open, known))
            return true;
        if (cell.Kind != ServiceKind.Exit || stats.Structure is not { Role: StructureRole.TunnelEntrance } || !HasUnderground)
            return false;
        return IsTunnelCell(x, y)
            ? SiteNav(UndergroundLayer, known).IsOccupied(x, y) || Covers(OpenBuildingCells(UndergroundLayer, _openCellsBelow, known), (x, y))
            : TunnelValueAt(x, y) == HardRock;
    }

    /// <summary>
    /// The cells of the buildings on <paramref name="layer"/> that the navigation grid keeps open, written to
    /// <paramref name="cells"/> (cleared first): a finished tunnel entrance's cells (on either layer), a teleporter's pad.
    /// </summary>
    private List<(int X, int Y)> OpenBuildingCells(int layer, List<(int X, int Y)> cells, SiteKnowledge? known)
    {
        cells.Clear();
        for (int u = 0, n = SiteBuildingSlots(known); u < n; u++)
        {
            if (!SiteBuildingAt(u, layer, known, out var building) || building.Stats.Structure is not { } s)
                continue;
            if (s.Role == StructureRole.Teleporter)
                cells.Add(TeleporterPadOf(building.Stats, building.Anchor, building.Heading));
            if (s.Role != StructureRole.TunnelEntrance || building.Footprint.Count > 0)
                continue;
            var offsets = (s.Footprint ?? FootprintShape.Single).Offsets(FootprintShape.Bucket(building.Heading));
            var (ax, ay) = building.Anchor;
            for (var i = 0; i < offsets.Count; i++)
                cells.Add((ax + offsets[i].X, ay + offsets[i].Y));
        }

        return cells;
    }

    /// <summary>
    /// The first of a site's service cells that is unusable (<see cref="ServiceCellBlocked(UnitStats, ServiceCell, SiteKnowledge?)"/>), as a
    /// problem, or null; none without the site's <paramref name="heading"/> and <paramref name="anchor"/>. <paramref name="open"/>:
    /// the surface's <see cref="OpenBuildingCells"/>.
    /// </summary>
    private string? ServiceProblem(UnitStats stats, IReadOnlyList<(int X, int Y)> footprint, int? heading, (int X, int Y)? anchor, List<(int X, int Y)> open,
        SiteKnowledge? known)
    {
        if (heading is not { } h || anchor is not { } a)
            return null;
        Span<ServiceCell> cells = stackalloc ServiceCell[MaxServiceCells];
        var count = ServiceCells(stats, a, h, footprint, cells);
        for (var i = 0; i < count; i++)
        {
            var cell = cells[i];
            if (ServiceCellBlocked(stats, cell, open, known))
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
    /// Whether a footprint cell keeps a building with <paramref name="stats"/> off a site (the cells the plan marks in
    /// red): ground vehicles cannot drive there or a corner of it is under water (foundations take dry soil, sand and slopes only,
    /// 0x428630; a shipyard: neither free ground nor open water), a bridge deck lies there
    /// (0x428630), works are planned there,
    /// a unit stands there, a building the grid lets units onto (a finished tunnel entrance, a teleporter's pad), or
    /// another building's exit, landing pad or loading point (<see cref="TakenServiceCells"/>); for a tunnel entrance also
    /// what lies below the cell (<see cref="EntranceCellBlockedBelow"/>). <paramref name="known"/>: as for
    /// <see cref="SiteProblem"/>.
    /// </summary>
    public bool SiteCellBlocked(UnitStats stats, int x, int y, SiteKnowledge? known = null)
    {
        if (Unexplored(x, y, known))
            return true;
        var open = OpenBuildingCells(SurfaceLayer, _openCells, known);
        var taken = TakenServiceCells(SurfaceLayer, x, y, x, y, _takenCells, known);
        if (stats.Structure is { Shipyard: true } ? !ShipyardCellFree(x, y, open, known) : SiteCellBlocked(x, y, open, known))
            return true;
        if (Covers(taken, (x, y)))
            return true;
        return stats.Structure is { Role: StructureRole.TunnelEntrance } && HasUnderground &&
            EntranceCellBlockedBelow(x, y, OpenBuildingCells(UndergroundLayer, _openCellsBelow, known),
                TakenServiceCells(UndergroundLayer, x, y, x, y, _takenCellsBelow, known), known);
    }

    private bool SiteCellBlocked(int x, int y, List<(int X, int Y)> open, SiteKnowledge? known)
    {
        var nav = SiteNav(SurfaceLayer, known);
        return !nav.IsPassable(x, y) || nav.IsWater(x, y) || nav.IsDeck(x, y) || InBorder(x, y) || HasWorks(x, y, known) || UnitStandsAt(SurfaceLayer, x, y, known) || Covers(open, (x, y));
    }

    /// <summary>
    /// The service cells (<see cref="ServiceCells"/>) of the buildings on <paramref name="layer"/>, construction sites
    /// included, that may lie in the cells from (<paramref name="minX"/>, <paramref name="minY"/>) to
    /// (<paramref name="maxX"/>, <paramref name="maxY"/>), written to <paramref name="cells"/> (cleared first). No other
    /// building may stand on them: Earth2150.exe 0x428630 asks 0x42A240 for every footprint cell, and it refuses a cell
    /// that is the exit (MV), the landing pad (LN) or a loading point (TR1, TR2) of a building or a construction site
    /// standing nearby on that level (0x42A640, 0x42A790).
    /// </summary>
    private List<(int X, int Y)> TakenServiceCells(int layer, int minX, int minY, int maxX, int maxY, List<(int X, int Y)> cells, SiteKnowledge? known)
    {
        cells.Clear();
        Span<ServiceCell> service = stackalloc ServiceCell[MaxServiceCells];
        for (int u = 0, n = SiteBuildingSlots(known); u < n; u++)
        {
            if (!SiteBuildingAt(u, layer, known, out var building))
                continue;
            var (ax, ay) = building.Anchor;
            if (ax < minX - ServiceReach || ax > maxX + ServiceReach || ay < minY - ServiceReach || ay > maxY + ServiceReach)
                continue;
            var count = ServiceCells(building.Stats, (ax, ay), building.Heading, building.Footprint, service);
            for (var i = 0; i < count; i++)
                cells.Add((service[i].X, service[i].Y));
        }

        return cells;
    }

    /// <summary><see cref="TakenServiceCells(int, int, int, int, int, List{ValueTuple{int, int}}, SiteKnowledge?)"/> near a footprint.</summary>
    private List<(int X, int Y)> TakenServiceCells(int layer, IReadOnlyList<(int X, int Y)> footprint, List<(int X, int Y)> cells, SiteKnowledge? known)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        for (var i = 0; i < footprint.Count; i++)
        {
            var (x, y) = footprint[i];
            minX = System.Math.Min(minX, x);
            maxX = System.Math.Max(maxX, x);
            minY = System.Math.Min(minY, y);
            maxY = System.Math.Max(maxY, y);
        }

        return TakenServiceCells(layer, minX, minY, maxX, maxY, cells, known);
    }

    /// <summary>
    /// Whether a footprint covers another building's exit, landing pad or loading point (<see cref="TakenServiceCells"/>),
    /// as a problem, or null. <paramref name="taken"/>: the surface's taken cells near the footprint.
    /// </summary>
    private static string? TakenProblem(IReadOnlyList<(int X, int Y)> footprint, List<(int X, int Y)> taken)
    {
        for (var i = 0; i < footprint.Count; i++)
        {
            if (Covers(taken, footprint[i]))
                return "keep a building's access clear";
        }

        return null;
    }

    /// <summary>
    /// Why a tunnel entrance cannot stand on <paramref name="footprint"/> for what lies below it, or null: the lift goes
    /// down through every cell, so Earth2150.exe 0x428630 (building type 25) refuses a cell over hard rock without a tunnel
    /// (tile flag 0x80000, tunnel plane 0x41), with a unit or a building below (flags 0x38000), or that is the exit,
    /// landing pad or loading point of a building below (0x42A240 on level 1). Without an underground, none.
    /// </summary>
    private string? EntranceBelowProblem(UnitStats stats, IReadOnlyList<(int X, int Y)> footprint, SiteKnowledge? known)
    {
        if (stats.Structure is not { Role: StructureRole.TunnelEntrance } || !HasUnderground)
            return null;
        var open = OpenBuildingCells(UndergroundLayer, _openCellsBelow, known);
        var taken = TakenServiceCells(UndergroundLayer, footprint, _takenCellsBelow, known);
        for (var i = 0; i < footprint.Count; i++)
        {
            if (EntranceCellBlockedBelow(footprint[i].X, footprint[i].Y, open, taken, known))
                return "site blocked";
        }

        return null;
    }

    /// <summary>A tunnel entrance's footprint cell, below (see <see cref="EntranceBelowProblem"/>).</summary>
    private bool EntranceCellBlockedBelow(int x, int y, List<(int X, int Y)> open, List<(int X, int Y)> taken, SiteKnowledge? known) =>
        (!IsTunnelCell(x, y) && TunnelValueAt(x, y) == HardRock) || SiteNav(UndergroundLayer, known).IsOccupied(x, y) ||
        UnitStandsAt(UndergroundLayer, x, y, known) || Covers(open, (x, y)) || Covers(taken, (x, y));

    /// <summary>
    /// The arrow in front of a building that shows which way it faces: in front of the footprint's front row (its cells
    /// furthest in the facing direction, counted from the left as seen from the building), before the first cell when the
    /// row has one or two, before the second when it has three or four; one cell further out when that cell is one of
    /// <paramref name="service"/>. <paramref name="direction"/>: 0 north, 1 east, 2 south, 3 west. False for no footprint.
    /// </summary>
    public static bool FacingArrow(IReadOnlyList<(int X, int Y)> footprint, int heading, ReadOnlySpan<ServiceCell> service, out (int X, int Y) cell, out int direction)
    {
        var (fx, fy) = ExitDirection(heading);
        direction = fy < 0 ? 0 : fx > 0 ? 1 : fy > 0 ? 2 : 3;
        cell = default;
        if (footprint.Count == 0)
            return false;

        // How far ahead (along the heading) and how far left (as seen from the building) each cell lies.
        var front = int.MinValue;
        for (var i = 0; i < footprint.Count; i++)
            front = System.Math.Max(front, footprint[i].X * fx + footprint[i].Y * fy);
        int row = 0, left = int.MinValue, second = int.MinValue;
        (int X, int Y) leftCell = default, secondCell = default;
        for (var i = 0; i < footprint.Count; i++)
        {
            var (x, y) = footprint[i];
            if (x * fx + y * fy != front)
                continue;
            row++;
            var l = x * fy - y * fx;
            if (l > left)
            {
                (second, secondCell) = (left, leftCell);
                (left, leftCell) = (l, (x, y));
            }
            else if (l > second)
                (second, secondCell) = (l, (x, y));
        }

        var from = row <= 2 ? leftCell : secondCell;
        cell = (from.X + fx, from.Y + fy);
        foreach (var s in service)
        {
            if (s.X == cell.X && s.Y == cell.Y)
            {
                cell = (cell.X + fx, cell.Y + fy);
                break;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether a building with <paramref name="stats"/> placed at <paramref name="position"/> by <paramref name="player"/>
    /// would get power, as the plan shows it (Earth2150.exe 0x42A030: 3 fine, 1 no network in reach, 2 no network in reach
    /// with power to spare, which 0x53CA20 paints as Symbolic.tex frames 11, 9 and 10). Add-ons and buildings that need
    /// none always do. Plants and transmitters look for a network within the connection range, the others within the
    /// power range (<see cref="PowerDistance"/>). A plant is fine in reach of a network, or when its player has none yet
    /// (it founds one); a battery is fine in reach of any network; transmitters and consumers need one with room for their
    /// need (<see cref="NetworkHasRoom"/>, from the last power update), a tunnel entrance for twice its need. Presentation only.
    /// </summary>
    public SitePower PlacementPower(int player, FixVec2 position, UnitStats stats)
    {
        if (stats.Structure is not { NeedsNetwork: true } s)
            return SitePower.Ok;
        var connector = s.IsPowerPlant || s.Transmitter;
        var need = s.Role == StructureRole.TunnelEntrance ? 2 * s.PowerNeeded : s.PowerNeeded;
        bool anyNetwork = false, inReach = false;
        foreach (var node in _units)
        {
            if (node.PowerNetwork == 0 || node.Owner != player || !node.IsAlive || !LendsReach(node))
                continue;
            anyNetwork = true; // every network has a plant or transmitter (its master is a plant)
            var source = node.Stats.Structure!; // LendsReach: a building
            if (PowerDistance(node.Position, position) > (connector ? source.ConnectRange : source.PowerRange))
                continue;
            inReach = true;
            if (s.IsPowerPlant || s.BatteryCapacity > 0 || NetworkHasRoom(node.PowerNetwork, need))
                return SitePower.Ok;
        }

        if (s.IsPowerPlant)
            return anyNetwork ? SitePower.NoNetwork : SitePower.Ok;
        return inReach ? SitePower.NoRoom : SitePower.NoNetwork;
    }

    /// <summary><see cref="HasRoom"/> for a network as the last power update left it.</summary>
    private bool NetworkHasRoom(int masterId, int need)
    {
        if (need <= 0)
            return true;
        if (!_powerBalance.TryGetValue(masterId, out var net))
            return false;
        if (net.Production + net.Discharge >= net.Consumption + net.Charge + need || net.Charge >= need)
            return true;
        foreach (var node in _units)
        {
            if (node.PowerNetwork == masterId && node.IsAlive && node.Stats.Structure is { BatteryCapacity: > 0 } b && !node.IsDisabled &&
                node.StoredEnergy > 0 && (long)node.StoredEnergy * 100 / BatteryCapacityOf(b) >= 1)
                return true;
        }

        return false;
    }
}
