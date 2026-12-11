using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>How the units of a campaign travel between its worlds (the mission area and the home base).</summary>
public enum TransportMode
{
    /// <summary>
    /// The port's per-flight transporters (SimWorld.Transport, Earth2150.Mission.Campaigns.CampaignWorldLink's flights):
    /// units sent to a landing zone board a transporter that flies in for them, waits a few seconds for more and lands
    /// them at the other world's landing zone.
    /// </summary>
    Auto,

    /// <summary>
    /// The original's (see <see cref="TransporterState"/>): every player has one transporter for all worlds. It hovers over
    /// a landing zone, units drive up and board it, the player sends it ("Zur Mission" / "Zur Basis"), unloads it
    /// ("Entladen"), puts credits on board and calls it from the other world ("Transporter rufen").
    /// </summary>
    Original,
}

/// <summary>What the transporter is doing in a world (the original's states 1-5; its state 0 is the flight between the worlds, <see cref="TransporterTransit"/>).</summary>
public enum TransporterPhase
{
    /// <summary>Coming down over the landing zone (it appears over it and descends); not yet open for boarding.</summary>
    Arriving,
    /// <summary>Hovering over the landing zone, open: units board it ("Status: warte").</summary>
    Docked,
    /// <summary>Setting its units down one by one around the landing zone ("Entladen", "Status: entladen").</summary>
    Unloading,
    /// <summary>A short pause after unloading (the original's 100 ticks), then <see cref="Docked"/> again; units may board.</summary>
    Resting,
    /// <summary>Closing and rising to fly to <see cref="TransporterState.Destination"/>; it leaves the world at the end.</summary>
    Leaving,
}

/// <summary>A unit on board the transporter: where it boarded (world number and its id there, which the scripts follow) and its state.</summary>
public sealed record TransporterCargo(int World, int Id, EntitySnapshot Unit);

/// <summary>
/// A player's transporter while it is in a world (the original model, <see cref="TransportMode.Original"/>): its unit
/// there (<see cref="UnitId"/>: the rules' unit transporter, hit points and all, selectable and attackable), what it is
/// doing, the units and credits on board. Read only outside the simulation.
/// </summary>
public sealed class TransporterState
{
    internal readonly List<TransporterCargo> CargoInternal = [];

    public int Owner { get; init; }
    /// <summary>The transporter's unit in this world.</summary>
    public int UnitId { get; internal set; }
    public TransporterPhase Phase { get; internal set; }
    /// <summary>Tick the phase began.</summary>
    public int PhaseTick { get; internal set; }
    /// <summary>The world it flies to while <see cref="TransporterPhase.Leaving"/>, else -1.</summary>
    public int Destination { get; internal set; } = -1;
    /// <summary>"Zur …" given while unloading: it flies there once the last unit is out (-1: none).</summary>
    public int QueuedDestination { get; internal set; } = -1;
    /// <summary>Units on board, in boarding order.</summary>
    public IReadOnlyList<TransporterCargo> Cargo => CargoInternal;
    /// <summary>Credits on board ("CR an Bord", at most <see cref="SimWorld.TransporterCreditLoad"/> by "5000 ein").</summary>
    public int Credits { get; internal set; }
}

/// <summary>The transporter left a world for another one with what is on board (<see cref="SimWorld.TakeTransporterDepartures"/>).</summary>
public sealed record TransporterDeparture(int Owner, int Source, int Destination, EntitySnapshot Craft, IReadOnlyList<TransporterCargo> Cargo, int Credits);

/// <summary>"Zur Mission" / "Zur Basis" (the original's MoveToMission / MoveToBase): the transporter flies to world <paramref name="Destination"/>.</summary>
public sealed record TransporterMoveCommand(int Player, int TransporterId, int Destination) : Command(Player);

/// <summary>"Entladen" ("Transporter entladen"): the docked transporter sets its units down around the landing zone.</summary>
public sealed record TransporterUnloadCommand(int Player, int TransporterId) : Command(Player);

/// <summary>
/// "5000 ein" (<paramref name="Load"/>: fill up to 5000 credits on board from the player's money, as much as there is) /
/// "5000 aus" (pay everything on board out to the player), while the transporter is at a landing zone.
/// </summary>
public sealed record TransporterMoneyCommand(int Player, int TransporterId, bool Load) : Command(Player);

/// <summary>"Transporter rufen" on the active landing zone: the transporter (in the other world) flies here.</summary>
public sealed record CallTransporterCommand(int Player, int ZoneId) : Command(Player);

/// <summary>"Aktiv" on a landing zone: the transporter lands at this one of the player's landing zones in this world.</summary>
public sealed record ActivateLandingZoneCommand(int Player, int ZoneId) : Command(Player);

/// <summary>The transporter came to this world (<paramref name="Source"/>: the world it came from, -1 a new one).</summary>
public sealed record TransporterArrived(int Tick, int Owner, int TransporterId, int Source) : SimEvent(Tick);

/// <summary>The transporter is down over the landing zone and open.</summary>
public sealed record TransporterDocked(int Tick, int Owner, int TransporterId) : SimEvent(Tick);

/// <summary>The transporter left this world for <paramref name="Destination"/> with units and credits on board.</summary>
public sealed record TransporterLeft(int Tick, int Owner, int TransporterId, int Destination, int Units, int Credits) : SimEvent(Tick);

/// <summary>
/// The transporter was destroyed with what was on board (<paramref name="Lost"/>: the units, lost with it [V]); a new one
/// comes to an active landing zone.
/// </summary>
public sealed record TransporterLost(int Tick, int Owner, int TransporterId, int Units, int Credits, IReadOnlyList<TransporterCargo> Lost) : SimEvent(Tick);

/// <summary>A unit boarded the transporter here (it left the world; <see cref="TransporterCargo"/> keeps it).</summary>
public sealed record UnitEnteredTransporter(int Tick, int UnitId, int Owner, int TransporterId) : SimEvent(Tick);

/// <summary>The transporter set a unit down here (<paramref name="FromWorld"/>, <paramref name="FromId"/>: where it boarded).</summary>
public sealed record UnitUnloaded(int Tick, int UnitId, int Owner, int TransporterId, int FromWorld, int FromId) : SimEvent(Tick);

/// <summary>
/// The original model of the two-world campaign (<see cref="TransportMode.Original"/>), read from the original game
/// (docs/ROADMAP.md, "Two-world campaign"): every player has ONE transporter (the landing zone's rules name its unit:
/// EDUTA1, UCSUTA1, LCUTA1). In a world it hovers over the player's active landing zone (the first one, or the one set
/// "Aktiv"); units drive up to it and board while it is open (at most its capacity); "Zur Mission" / "Zur Basis" sends it
/// with everything on board, "Entladen" sets the units down, "5000 ein / aus" moves credits on and off board; the active
/// landing zone of a world it is not in calls it ("Transporter rufen"). It can be shot down; then a new one comes to an
/// active landing zone [port; in the original only at the player's own base, issue #127] (see
/// <see cref="TransporterRoutes"/>, which also flies it between the worlds).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks to come in and down over the landing zone [port: the original's descent from above the zone].</summary>
    public const int TransporterArriveTicks = 5 * TicksPerSecond;
    /// <summary>Ticks to close, rise and fly off [port].</summary>
    public const int TransporterLeaveTicks = 3 * TicksPerSecond;
    /// <summary>Ticks between two units set down while unloading [M].</summary>
    public const int TransporterUnloadTicks = TicksPerSecond / 2;
    /// <summary>The pause after unloading (the original's 100 ticks).</summary>
    public const int TransporterRestTicks = 100;
    /// <summary>"5000 ein" fills the transporter up to this many credits (the original's limit on board).</summary>
    public const int TransporterCreditLoad = 5000;
    /// <summary>Units on board when the rules give no capacity (UnitsCount: 10 for every faction).</summary>
    public const int DefaultTransporterCapacity = 10;

    private readonly SortedDictionary<int, TransporterState> _transporters = new();
    private readonly SortedDictionary<int, int> _activeZones = new();
    private readonly List<TransporterDeparture> _transporterDepartures = [];
    private readonly List<(int Owner, int ZoneId)> _transporterCalls = [];

    /// <summary>How units travel between the worlds (set by the link of a game with several worlds).</summary>
    public TransportMode TransportMode { get; set; }

    /// <summary>This world's script number in a game with several worlds (0 the mission area, 1-3 the bases).</summary>
    public int WorldNumber { get; set; }

    /// <summary>The players' transporters in this world, by player.</summary>
    public IReadOnlyDictionary<int, TransporterState> Transporters => _transporters;

    /// <summary>The player's transporter if it is in this world.</summary>
    public TransporterState? TransporterOf(int player) => _transporters.GetValueOrDefault(player);

    /// <summary>The transporter whose unit this is, or null.</summary>
    public TransporterState? TransporterByUnit(int unitId)
    {
        foreach (var t in _transporters.Values)
        {
            if (t.UnitId == unitId)
                return t;
        }

        return null;
    }

    /// <summary>Whether a unit is a player's transporter (it takes no movement or combat orders).</summary>
    public bool IsTransporterUnit(int unitId) => TransporterByUnit(unitId) != null;

    /// <summary>Units the transporter carries at most (the rules' capacity).</summary>
    public int CapacityOf(TransporterState transporter) =>
        Find(transporter.UnitId) is { Stats.TransportCapacity: > 0 and var capacity } ? capacity : DefaultTransporterCapacity;

    /// <summary>
    /// The player's active landing zone here: the one set "Aktiv" while it stands, else the first finished one (id order).
    /// The transporter lands there, and only there it can be called.
    /// </summary>
    public Unit? ActiveLandingZone(int player)
    {
        if (_activeZones.TryGetValue(player, out var id) && Find(id) is { } chosen && IsLandingZone(chosen) && chosen.Owner == player)
            return chosen;
        foreach (var unit in _units)
        {
            if (IsLandingZone(unit) && unit.Owner == player && unit.Layer == SurfaceLayer)
                return unit;
        }

        return null;
    }

    /// <summary>The player's finished landing zones here (the "Aktiv / Inaktiv" switch shows with more than one).</summary>
    public int LandingZoneCount(int player)
    {
        var count = 0;
        foreach (var unit in _units)
        {
            if (IsLandingZone(unit) && unit.Owner == player)
                count++;
        }

        return count;
    }

    /// <summary>
    /// The cell a landing zone's transporter hovers over: the pad, the meshes' LN landing slot (<see cref="StructureStats.Landing"/>;
    /// one cell ahead of the building's anchor, (1, 0), for EDBLZ, UCSBLZ and LCBLZ and when the rules have none), turned with the building.
    /// </summary>
    public (int X, int Y) PadCellOf(Unit zone)
    {
        var (ox, oy) = Turn(zone.Stats.Structure is { } s ? PadOffset(s) : (1, 0), zone.Heading);
        var (x, y) = zone.Position.Cell;
        return (System.Math.Clamp(x + ox, 0, Nav.Width - 1), System.Math.Clamp(y + oy, 0, Nav.Height - 1));
    }

    /// <summary>A landing zone's pad in model space (see <see cref="PadCellOf"/>); placement keeps the same cell free.</summary>
    private static (int X, int Y) PadOffset(StructureStats zone) => zone.Landing ?? (1, 0);

    /// <summary>Transporters that left this world since the last call (<see cref="TransporterRoutes"/> flies them).</summary>
    public IReadOnlyList<TransporterDeparture> TakeTransporterDepartures()
    {
        if (_transporterDepartures.Count == 0)
            return [];
        var taken = _transporterDepartures.ToList();
        _transporterDepartures.Clear();
        return taken;
    }

    /// <summary>Transporters that left and are not taken yet (read only: <see cref="TakeTransporterDepartures"/> clears them).</summary>
    public IReadOnlyList<TransporterDeparture> PendingTransporterDepartures => _transporterDepartures;

    /// <summary>"Transporter rufen" since the last call: (player, landing zone) of this world (<see cref="TransporterRoutes"/> sends it).</summary>
    public IReadOnlyList<(int Owner, int ZoneId)> TakeTransporterCalls()
    {
        if (_transporterCalls.Count == 0)
            return [];
        var taken = _transporterCalls.ToList();
        _transporterCalls.Clear();
        return taken;
    }

    /// <summary>
    /// A new transporter for a player who has none: it comes down over the active landing zone (the original makes one only
    /// at the player's own base, when a landing zone is finished there and when the transporter was destroyed);
    /// <paramref name="docked"/>: it is there already. Null without a landing zone or when the player has one here.
    /// </summary>
    public TransporterState? CreateTransporter(int player, bool docked = false)
    {
        if (_transporters.ContainsKey(player) || ActiveLandingZone(player) is not { } zone)
            return null;
        var state = PlaceTransporter(player, zone, null, docked ? TransporterPhase.Docked : TransporterPhase.Arriving);
        _events.Add(new TransporterArrived(Tick, player, state.UnitId, -1));
        return state;
    }

    /// <summary>
    /// The transporter comes from world <paramref name="source"/> with what is on board and comes down over the active
    /// landing zone; false without one (it waits in the air until there is one).
    /// </summary>
    public bool ReceiveTransporter(int player, EntitySnapshot? craft, IEnumerable<TransporterCargo> cargo, int credits, int source)
    {
        if (_transporters.ContainsKey(player) || ActiveLandingZone(player) is not { } zone)
            return false;
        var state = PlaceTransporter(player, zone, craft, TransporterPhase.Arriving);
        state.CargoInternal.AddRange(cargo);
        state.Credits = System.Math.Max(credits, 0);
        _events.Add(new TransporterArrived(Tick, player, state.UnitId, source));
        return true;
    }

    /// <summary>
    /// Puts a carried transporter back over the active landing zone, open, with units (the campaign's base at the start of
    /// the next mission) and credits on board. Null without a landing zone.
    /// </summary>
    public TransporterState? RestoreTransporter(int player, EntitySnapshot? craft, IEnumerable<EntitySnapshot> cargo, int credits)
    {
        if (_transporters.ContainsKey(player) || ActiveLandingZone(player) is not { } zone)
            return null;
        var state = PlaceTransporter(player, zone, craft, TransporterPhase.Docked);
        var key = 0;
        foreach (var unit in cargo)
            state.CargoInternal.Add(new TransporterCargo(WorldNumber, --key, unit)); // placeholder ids; the campaign's link knows the script units among them
        state.Credits = System.Math.Max(credits, 0);
        return state;
    }

    private TransporterState PlaceTransporter(int player, Unit zone, EntitySnapshot? craft, TransporterPhase phase)
    {
        var pad = PadCellOf(zone);
        var at = FixVec2.CellCenter(pad.X, pad.Y);
        Unit unit;
        if (craft != null)
        {
            unit = RestoreEntity(craft, at, SurfaceLayer);
        }
        else
        {
            var type = zone.Stats.Structure?.Transporter is { Length: > 0 } named ? named : TransporterTypeOf(zone.TypeId);
            unit = SpawnUnit(type, player, at, 0, Resolve(type), SurfaceLayer);
        }

        unit.Heading = InboundHeading(pad);
        var state = new TransporterState { Owner = player, UnitId = unit.Id, Phase = phase, PhaseTick = Tick };
        _transporters[player] = state;
        return state;
    }

    /// <summary>The faction's unit transporter for a landing zone whose rules name none.</summary>
    private static string TransporterTypeOf(string zoneType)
    {
        var head = zoneType.Split('#')[0].Trim();
        return head.StartsWith("UCS", StringComparison.OrdinalIgnoreCase) ? "UCSUTA1" : head.StartsWith("LC", StringComparison.OrdinalIgnoreCase) ? "LCUTA1" : "EDUTA1";
    }

    /// <summary>Facing of a transporter that came in over the map edge nearest to <paramref name="pad"/> (binary angle).</summary>
    private int InboundHeading((int X, int Y) pad)
    {
        int west = pad.X, east = Nav.Width - 1 - pad.X, north = pad.Y, south = Nav.Height - 1 - pad.Y;
        var nearest = System.Math.Min(System.Math.Min(west, east), System.Math.Min(north, south));
        return nearest == west ? 0 : nearest == east ? 32768 : nearest == north ? 16384 : 49152;
    }

    /// <summary>
    /// "Zur Mission" / "Zur Basis" for the player's transporter here (also the landing zone's "Transporter rufen" from
    /// another world): it flies to world <paramref name="destination"/>; while unloading it goes once the last unit is out;
    /// leaving for another world, it changes course; to this world while leaving, it turns back. False if it cannot (not
    /// here, or no landing zone there).
    /// </summary>
    public bool OrderTransporter(int player, int destination)
    {
        if (TransporterOf(player) is not { } t)
            return false;
        if (destination == WorldNumber)
        {
            if (t.Phase != TransporterPhase.Leaving)
                return false;
            // Back down: as far into the descent as it had risen.
            var risen = System.Math.Min(Tick - t.PhaseTick, TransporterArriveTicks);
            SetPhase(t, TransporterPhase.Arriving);
            t.PhaseTick = Tick - (TransporterArriveTicks - risen);
            t.Destination = -1;
            return true;
        }

        if (CanTravelTo?.Invoke(player, destination) != true)
            return false;
        switch (t.Phase)
        {
            case TransporterPhase.Unloading:
                t.QueuedDestination = destination;
                break;
            case TransporterPhase.Leaving:
                t.Destination = destination;
                break;
            default:
                Leave(t, destination);
                break;
        }

        return true;
    }

    private void Leave(TransporterState t, int destination)
    {
        SetPhase(t, TransporterPhase.Leaving);
        t.Destination = destination;
        t.QueuedDestination = -1;
    }

    private void SetPhase(TransporterState t, TransporterPhase phase)
    {
        t.Phase = phase;
        t.PhaseTick = Tick;
    }

    /// <summary>Units may board: open over the zone (waiting or resting after unloading) and room on board.</summary>
    public bool CanBoard(TransporterState t) => t.Phase is TransporterPhase.Docked or TransporterPhase.Resting && t.CargoInternal.Count < CapacityOf(t);

    private void ApplyTransporter(Command command)
    {
        switch (command)
        {
            case TransporterMoveCommand move when TransporterByUnit(move.TransporterId) is { } t && t.Owner == move.Player:
                if (!OrderTransporter(move.Player, move.Destination))
                    _events.Add(new CommandRejected(Tick, move.Player, "no landing zone at the destination"));
                break;

            case TransporterUnloadCommand unload when TransporterByUnit(unload.TransporterId) is { } t && t.Owner == unload.Player:
                if (t.Phase == TransporterPhase.Docked && t.CargoInternal.Count > 0)
                    SetPhase(t, TransporterPhase.Unloading);
                else
                    _events.Add(new CommandRejected(Tick, unload.Player, t.CargoInternal.Count == 0 ? "transporter empty" : "transporter not ready"));
                break;

            case TransporterMoneyCommand money when TransporterByUnit(money.TransporterId) is { } t && t.Owner == money.Player:
            {
                var player = Player(money.Player);
                if (t.Phase is TransporterPhase.Arriving or TransporterPhase.Leaving)
                {
                    _events.Add(new CommandRejected(Tick, money.Player, "transporter not ready"));
                }
                else if (money.Load)
                {
                    // As much as fits (up to 5000 on board) and as the player has.
                    var amount = System.Math.Min(TransporterCreditLoad - t.Credits, player.Money);
                    if (amount > 0)
                    {
                        player.Money -= amount;
                        t.Credits += amount;
                    }
                    else
                    {
                        _events.Add(new CommandRejected(Tick, money.Player, t.Credits >= TransporterCreditLoad ? "transporter full" : "not enough credits"));
                    }
                }
                else if (t.Credits > 0)
                {
                    player.Money += t.Credits;
                    t.Credits = 0;
                }
                else
                {
                    _events.Add(new CommandRejected(Tick, money.Player, "transporter empty"));
                }

                break;
            }

            case CallTransporterCommand call when Find(call.ZoneId) is { } zone && IsLandingZone(zone) && zone.Owner == call.Player:
                if (ActiveLandingZone(call.Player)?.Id != zone.Id)
                    _events.Add(new CommandRejected(Tick, call.Player, "landing zone not active"));
                else if (TransporterOf(call.Player) is { } here)
                {
                    if (here.Phase != TransporterPhase.Leaving || !OrderTransporter(call.Player, WorldNumber))
                        _events.Add(new CommandRejected(Tick, call.Player, "transporter is here"));
                }
                else
                {
                    _transporterCalls.Add((call.Player, zone.Id));
                }

                break;

            case ActivateLandingZoneCommand activate when Find(activate.ZoneId) is { } zone && IsLandingZone(zone) && zone.Owner == activate.Player:
                _activeZones[activate.Player] = zone.Id;
                break;
        }
    }

    /// <summary>
    /// <see cref="TravelCommand"/> in the original model: the units drive to the player's transporter here (or, while it is
    /// away, to the active landing zone, where they wait for it) and board it when it is open and has room.
    /// </summary>
    private void ApplyBoarding(TravelCommand travel)
    {
        var units = OwnedUnits(travel.Player, travel.UnitIds).Where(u => !u.IsStructure).ToList();
        if (units.Count == 0)
            return;
        if (BoardingTarget(travel.Player) is not { } target)
        {
            _events.Add(new CommandRejected(Tick, travel.Player, "no landing zone"));
            return;
        }

        foreach (var unit in units)
        {
            unit.AttackOrderTargetId = 0;
            unit.AttackMoving = false;
            unit.AutoHarvest = false;
            unit.Harvest = HarvestState.Idle;
            unit.Order = UnitOrder.Move;
            _travelling[unit.Id] = travel.Destination;
            if (!NearCell(unit, target))
                PlanPath(unit, BoardingApproach(unit, target), SurfaceLayer);
        }
    }

    /// <summary>Where a player's units go to board: under the transporter here, else the active landing zone's pad.</summary>
    private (int X, int Y)? BoardingTarget(int player) =>
        TransporterOf(player) is { } t && Find(t.UnitId) is { } craft ? craft.Position.Cell
        : ActiveLandingZone(player) is { } zone ? PadCellOf(zone)
        : null;

    private static bool NearCell(Unit unit, (int X, int Y) cell)
    {
        if (unit.Layer != SurfaceLayer)
            return false;
        var (x, y) = unit.Position.Cell;
        return System.Math.Max(System.Math.Abs(cell.X - x), System.Math.Abs(cell.Y - y)) <= BoardingReach;
    }

    private (int X, int Y) BoardingApproach(Unit unit, (int X, int Y) target) =>
        FreeCellNear(target, unit.Stats.Movement == Navigation.MovementClass.Air ? Navigation.MovementClass.Ground : unit.Stats.Movement, SurfaceLayer, BoardingReach) ?? target;

    /// <summary>The original model's part of a tick: the transporters' phases, unloading, departures and boarding.</summary>
    private void UpdateTransporters()
    {
        if (_transporters.Count > 0)
        {
            List<(int Owner, Unit? Craft, bool Departs)>? done = null;
            foreach (var (owner, t) in _transporters)
            {
                if (Find(t.UnitId) is not { IsAlive: true } craft)
                {
                    (done ??= []).Add((owner, null, false)); // shot down, with everything on board
                    continue;
                }

                var elapsed = Tick - t.PhaseTick;
                switch (t.Phase)
                {
                    case TransporterPhase.Arriving when elapsed >= TransporterArriveTicks:
                        SetPhase(t, TransporterPhase.Docked);
                        _events.Add(new TransporterDocked(Tick, owner, craft.Id));
                        break;
                    case TransporterPhase.Unloading when elapsed > 0 && elapsed % TransporterUnloadTicks == 0:
                        UnloadOne(t, craft);
                        if (t.CargoInternal.Count > 0)
                            break;
                        if (t.QueuedDestination >= 0 && CanTravelTo?.Invoke(owner, t.QueuedDestination) == true)
                            Leave(t, t.QueuedDestination);
                        else
                            SetPhase(t, TransporterPhase.Resting);
                        t.QueuedDestination = -1;
                        break;
                    case TransporterPhase.Resting when elapsed >= TransporterRestTicks:
                        SetPhase(t, TransporterPhase.Docked);
                        break;
                    case TransporterPhase.Leaving when elapsed >= TransporterLeaveTicks:
                        (done ??= []).Add((owner, craft, true));
                        break;
                }
            }

            foreach (var (owner, craft, departs) in done ?? [])
            {
                var t = _transporters[owner];
                _transporters.Remove(owner);
                if (!departs)
                {
                    _events.Add(new TransporterLost(Tick, owner, t.UnitId, t.CargoInternal.Count, t.Credits, t.CargoInternal.ToList()));
                    continue;
                }

                _transporterDepartures.Add(new TransporterDeparture(owner, WorldNumber, t.Destination, CaptureEntity(craft!), t.CargoInternal.ToList(), t.Credits));
                _events.Add(new TransporterLeft(Tick, owner, craft!.Id, t.Destination, t.CargoInternal.Count, t.Credits));
                ScriptRemoveUnit(craft.Id);
            }
        }

        if (_travelling.Count > 0)
            UpdateBoarding();
    }

    /// <summary>Sets the first unit on board down on a free cell around the transporter.</summary>
    private void UnloadOne(TransporterState t, Unit craft)
    {
        if (t.CargoInternal.Count == 0)
            return;
        var cargo = t.CargoInternal[0];
        t.CargoInternal.RemoveAt(0);
        var stats = Resolve(cargo.Unit.Type);
        var taken = new HashSet<(int, int)>(_units.Where(u => u.IsAlive && !u.IsStructure && u.Layer == SurfaceLayer).Select(u => u.Position.Cell));
        var pad = craft.Position.Cell;
        var cell = LandingCell(pad, stats.Movement, taken) ?? pad;
        var unit = RestoreEntity(cargo.Unit, FixVec2.CellCenter(cell.X, cell.Y), SurfaceLayer);
        _events.Add(new UnitUnloaded(Tick, unit.Id, unit.Owner, craft.Id, cargo.World, cargo.Id));
    }

    /// <summary>Units on their way to board: in when they are next to the open transporter, else on to it (or waiting).</summary>
    private void UpdateBoarding()
    {
        List<int>? gone = null;
        foreach (var (id, _) in _travelling)
        {
            if (Find(id) is not { IsAlive: true } unit || BoardingTarget(unit.Owner) is not { } target)
            {
                (gone ??= []).Add(id); // dead, or no landing zone left: the trip is off
                continue;
            }

            var near = NearCell(unit, target);
            if (near && TransporterOf(unit.Owner) is { } t && CanBoard(t))
            {
                t.CargoInternal.Add(new TransporterCargo(WorldNumber, unit.Id, CaptureEntity(unit)));
                _events.Add(new UnitEnteredTransporter(Tick, unit.Id, unit.Owner, t.UnitId));
                (gone ??= []).Add(id);
                ScriptRemoveUnit(unit.Id);
                continue;
            }

            // Not there yet (blocked, or the path ended short): drive on. Next to it, wait for it to open.
            if (!near && unit.Path.Count == 0 && unit.LiftTicks == 0)
                PlanPath(unit, BoardingApproach(unit, target), SurfaceLayer);
        }

        foreach (var id in gone ?? [])
            _travelling.Remove(id);
    }

    /// <summary>The original model's state for <see cref="StateHash"/> (0 without transporters or chosen landing zones).</summary>
    private long TransporterHash()
    {
        if (_transporters.Count == 0 && _activeZones.Count == 0 && _transporterDepartures.Count == 0 && _transporterCalls.Count == 0)
            return 0;
        long hash = 7919 + _transporterDepartures.Count * 13 + _transporterCalls.Count * 17;
        foreach (var (owner, t) in _transporters)
        {
            hash = hash * 31 + owner;
            hash = hash * 31 + t.UnitId;
            hash = hash * 31 + (int)t.Phase;
            hash = hash * 31 + t.PhaseTick;
            hash = hash * 31 + t.Destination;
            hash = hash * 31 + t.QueuedDestination;
            hash = hash * 31 + t.Credits;
            foreach (var cargo in t.CargoInternal)
                hash = hash * 31 + cargo.World * 7919 + cargo.Id;
        }

        foreach (var (player, zone) in _activeZones)
            hash = hash * 31 + player * 1009 + zone;
        return hash;
    }
}
