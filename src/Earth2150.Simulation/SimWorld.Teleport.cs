using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Connects a teleporter to another one (original building command 0xFA "Ziel festlegen", SetTeleportDestination):
/// vehicles driving onto <paramref name="TeleporterId"/>'s pad come out at <paramref name="DestinationId"/>. One way only;
/// the way back is the other teleporter's own connection. The destination must be another teleporter of the player or
/// an ally.
/// </summary>
public sealed record SetTeleportDestinationCommand(int Player, int TeleporterId, int DestinationId) : Command(Player);

/// <summary>A teleporter was connected to another one (presentation: status line, log).</summary>
public sealed record TeleporterConnected(int Tick, int TeleporterId, int DestinationId) : SimEvent(Tick);

/// <summary>A vehicle went through a teleporter, from its pad to the door of the destination (presentation: the effect at both ends).</summary>
public sealed record UnitTeleported(int Tick, int UnitId, int FromId, int ToId, int FromX, int FromY, int ToX, int ToY, int Layer) : SimEvent(Tick);

/// <summary>
/// Teleporters (UCSBTE, BuildingType 16), as Earth2150.exe has them (read 2026-10-22; docs/formats/PAR.md "Teleporters"):
/// <list type="bullet">
/// <item>Each teleporter has one destination (building+0x290), set with <see cref="SetTeleportDestinationCommand"/>
/// (0x42435D: another teleporter, not itself, of the player or an ally; 0x430BA0 replaces the old one) or by the level
/// (the MIS links of UCSBTE, <see cref="LinkTeleporters"/>). A connection is one-way: for the way back the other
/// teleporter needs its own (briefing of !122).</item>
/// <item>While the teleporter and its destination both work, the teleporter's pad (the mesh's entrance point,
/// attachment 0x2E, <see cref="StructureStats.Entry"/>) is a transfer cell (cell flag 0x40000, set by 0x430BA0 and the
/// building's switch-on 0x41D752, cleared when either stops). Working: finished, standing, not disabled and powered
/// (NeedPower 50: a power network must reach it, SimWorld.Power; the missions put an energy transmitter beside the
/// home teleporter and a power plant beside the far one).</item>
/// <item>A ground or hover vehicle on the pad comes out at once at the destination's door (attachment 0x2F, the MV slot,
/// <see cref="StructureStats.Exit"/>), or on the nearest open cell. Any player's vehicle can use it, like tunnel
/// entrances. Nothing is paid; there is no charge or waiting time in the rules (the building has no such fields).</item>
/// </list>
/// Port: the pad cell is taken out of the building's footprint once it is finished, so vehicles can be sent onto it; the
/// original pathfinder also links regions through working teleporters (0x561180, 0x563A60), which the port's does not:
/// a vehicle uses a teleporter when it is sent onto its pad. Deterministic: teleporters in list order, vehicles in list
/// order.
/// </summary>
public sealed partial class SimWorld
{
    private void ApplyTeleport(SetTeleportDestinationCommand set)
    {
        if (Find(set.TeleporterId) is not { IsAlive: true } teleporter || teleporter.Owner != set.Player || !IsTeleporter(teleporter))
        {
            Reject(set.Player, "no teleporter");
            return;
        }

        if (Find(set.DestinationId) is not { IsAlive: true } destination || destination.Id == teleporter.Id || !IsTeleporter(destination) ||
            !SharesVision(teleporter.Owner, destination.Owner))
        {
            Reject(set.Player, "no teleport destination");
            return;
        }

        if (teleporter.TeleportDestinationId == destination.Id)
            return;
        teleporter.TeleportDestinationId = destination.Id;
        _events.Add(new TeleporterConnected(Tick, teleporter.Id, destination.Id));
    }

    /// <summary>
    /// Connects a teleporter to another (a level's links, MIS.md §3.1: each UCSBTE names its partner; scripts): no
    /// ownership check, as the level sets it up. Not a command, so call it before the first step on every peer alike.
    /// </summary>
    public void LinkTeleporters(int teleporterId, int destinationId)
    {
        if (Find(teleporterId) is { } teleporter && IsTeleporter(teleporter) && teleporterId != destinationId &&
            Find(destinationId) is { } destination && IsTeleporter(destination))
            teleporter.TeleportDestinationId = destinationId;
    }

    private static bool IsTeleporter(Unit unit) => unit.Stats.Structure?.Role == StructureRole.Teleporter;

    /// <summary>The cell of a teleporter's pad: <see cref="StructureStats.Entry"/> turned with the building, from its anchor cell.</summary>
    public static (int X, int Y) TeleporterPadOf(UnitStats stats, (int X, int Y) anchor, int heading)
    {
        var (ox, oy) = Turn(stats.Structure?.Entry ?? (0, 0), heading);
        return (anchor.X + ox, anchor.Y + oy);
    }

    /// <summary>The cell of a teleporter's pad (see <see cref="TeleporterPadOf"/>).</summary>
    public (int X, int Y) TeleporterPad(Unit teleporter) => TeleporterPadOf(teleporter.Stats, teleporter.Position.Cell, teleporter.Heading);

    /// <summary>The teleporter's destination while it still stands, or null.</summary>
    public Unit? TeleportDestinationOf(Unit teleporter) =>
        teleporter.TeleportDestinationId != 0 && Find(teleporter.TeleportDestinationId) is { IsAlive: true } destination && IsTeleporter(destination)
            ? destination
            : null;

    /// <summary>Whether a teleporter works: finished, standing, not disabled, and connected to a power network (SimWorld.Power).</summary>
    public bool IsTeleporterWorking(Unit teleporter) =>
        teleporter.IsAlive && !teleporter.UnderConstruction && IsTeleporter(teleporter) && !teleporter.IsDisabled && teleporter.HasPower;

    /// <summary>Whether vehicles on the teleporter's pad are sent on: it and its destination both work.</summary>
    public bool IsTeleporterOpen(Unit teleporter) =>
        IsTeleporterWorking(teleporter) && TeleportDestinationOf(teleporter) is { } destination && IsTeleporterWorking(destination);

    /// <summary>
    /// Once per tick after movement: finished teleporters open their pad (it leaves the footprint), and every ground or
    /// hover vehicle standing on the pad of an open teleporter comes out at its destination's door.
    /// </summary>
    private void UpdateTeleporters()
    {
        List<Unit>? teleporters = null;
        foreach (var unit in _units)
        {
            if (unit.IsAlive && !unit.UnderConstruction && IsTeleporter(unit))
                (teleporters ??= []).Add(unit);
        }

        if (teleporters == null)
            return;
        foreach (var teleporter in teleporters)
        {
            var pad = TeleporterPad(teleporter);
            if (Covers(teleporter.Footprint, pad))
            {
                teleporter.Footprint = teleporter.Footprint.Where(c => c != pad).ToList();
                var nav = NavFor(teleporter.Layer);
                nav.SetOpenCorners(pad.X, pad.Y, 0); // the pad is no cell of the building any more, whatever else blocks it
                nav.Occupy(pad.X, pad.Y, false);
            }

            if (!IsTeleporterOpen(teleporter))
                continue;
            var destination = TeleportDestinationOf(teleporter)!;
            foreach (var unit in _units)
            {
                if (!unit.IsAlive || unit.IsStructure || unit.Layer != teleporter.Layer || unit.StepActive || unit.Position.Cell != pad || unit.LiftTicks > 0 ||
                    unit.Stats.Movement == MovementClass.Air || unit.Stats.Speed <= Fix.Zero || unit.Stats.Works != WorksKind.None)
                    continue;
                Teleport(unit, teleporter, destination);
            }
        }
    }

    /// <summary>Puts a vehicle at the destination's door (or the nearest open cell), facing out; a move onto the pad is done.</summary>
    private void Teleport(Unit unit, Unit teleporter, Unit destination)
    {
        var from = unit.Position.Cell;
        var door = ExitCell(destination);
        var nav = NavFor(destination.Layer);
        var cell = nav.IsPassable(door.X, door.Y, unit.Stats.Movement)
            ? door
            : FreeCellNear(door, unit.Stats.Movement, destination.Layer) ?? door;
        // One unit to a cell: the vehicle stays on the pad until the cell it comes out on is free (a unit standing there is asked to step aside).
        if (!CellIsFree(destination.Layer, cell.X, cell.Y, unit))
            return;
        ReleaseCell(unit, unit.Layer & 1, from.X, from.Y);
        PlaceUnit(unit, cell);
        unit.Layer = destination.Layer;
        ClaimCell(unit, unit.Layer & 1, cell.X, cell.Y);
        unit.Heading = destination.Heading;
        unit.Path.Clear();
        unit.PathIndex = 0;
        if (unit.Order == UnitOrder.Move)
        {
            unit.Order = UnitOrder.Idle;
            unit.AttackMoving = false;
        }

        _events.Add(new UnitTeleported(Tick, unit.Id, teleporter.Id, destination.Id, from.X, from.Y, cell.X, cell.Y, destination.Layer));
        // Sent onto the pad: the pad is a dead end inside the building, so a move on it ends there, and one waiting for the way to open
        // is idle. It drives on to the destination's point unless more orders wait in its list (DriveOnFrom). [port] Any idle unit
        // that arrives drives on: the original marks only a unit whose last order was to enter (0x430570).
        if (unit.Order == UnitOrder.Idle)
            DriveOnFrom(unit, destination);
    }

    /// <summary>
    /// A unit that was sent into a teleporter or tunnel entrance and came out of <paramref name="exit"/> drives on to the exit's
    /// point (SetRallyPointCommand), whoever owns the exit or the unit. As Earth2150.exe has it: entering (0x430570) marks the
    /// unit (+464) only when its order was to enter the building and that was the order's last step; the hand-over to the partner
    /// (0x4274E0, 0x427A50) takes the mark with the unit, and leaving the partner (0x430150) orders the marked unit to the
    /// partner's point. The original sets a default point when the building is finished (0x41B520 → 0x433AD0: 3 cells from the
    /// door), the port none: without a point the unit stays where it came out [port]. False when there is no point.
    /// </summary>
    private bool DriveOnFrom(Unit unit, Unit? exit)
    {
        if (!IsLastOrder(unit))
            return false;
        if (exit?.RallyPoint is not { } point)
            return false;
        unit.Order = UnitOrder.Move;
        unit.AttackMoving = false;
        PlanPath(unit, point, exit.RallyLayer);
        // A platoon's move ends at the entrance it sent the member to: the way out is the member's own, the platoon leaves it alone.
        if (unit.PlatoonId != 0 && _platoons.TryGetValue(unit.PlatoonId, out var platoon))
            DetachMember(platoon, unit.Id);
        return true;
    }

    /// <summary>
    /// Whether the unit's current order is the last of its list (the original's "last step" of the enter order, 0x430570): no
    /// Shift orders wait behind it, neither its own nor its platoon's.
    /// </summary>
    private bool IsLastOrder(Unit unit) =>
        unit.Behaviour.QueuedOrders.Count == 0 && (unit.PlatoonId == 0 || PlatoonOf(unit.Id)?.QueuedOrders.Count is null or 0);
}
