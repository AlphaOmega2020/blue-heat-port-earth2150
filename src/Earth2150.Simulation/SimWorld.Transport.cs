using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.Simulation.Vision;

namespace Earth2150.Simulation;

/// <summary>
/// "Zum Einsatzgebiet / Zur Hauptbasis fliegen": the units drive to an own finished landing zone and board its
/// transporter there, which takes them to another world of the same game (a campaign mission and its home base, see
/// Earth2150.Mission.Campaigns.CampaignWorldLink). <paramref name="Destination"/> is the other world's script number
/// (0 the mission area, 1-3 the UCS, ED and LC bases). Refused without a landing zone here or there.
/// </summary>
public sealed record TravelCommand(int Player, IReadOnlyList<int> UnitIds, int Destination) : Command(Player);

/// <summary>
/// The space port's "5000 ein" / "5000 aus": a positive <paramref name="Amount"/> moves the player's credits into the
/// store its shuttles launch to orbit, a negative one takes credits out of the store again.
/// </summary>
public sealed record SpacePortCreditsCommand(int Player, int StructureId, int Amount) : Command(Player);

/// <summary>The transport base's "2000 ein": the player's credits go to the home base with the next resource transporter.</summary>
public sealed record ShipCreditsCommand(int Player, int StructureId, int Amount) : Command(Player);

/// <summary>
/// The unit transporter's "5000 ein" / "5000 aus" ("5000 Credits speichern / auszahlen") at the player's landing zone
/// <paramref name="ZoneId"/>: a positive <paramref name="Amount"/> stores the player's credits on board ("CR an Bord"),
/// a negative one pays credits on board out to the player. Credits on board fly with the transporter's next flight to
/// the other world and stay on board there until paid out. Refused in a world without another world to fly to.
/// </summary>
public sealed record TransporterCreditsCommand(int Player, int ZoneId, int Amount) : Command(Player);

/// <summary>
/// "Zur Mission" / "Zur Basis" on the landing zone's transporter: it takes off at once for
/// <paramref name="Destination"/> (the other world's script number) with what is on board, the units that boarded and
/// the credits, also with nothing but credits. Refused without a landing zone there.
/// </summary>
public sealed record LaunchTransporterCommand(int Player, int ZoneId, int Destination) : Command(Player);

/// <summary>A transporter from another world brought credits on board to a landing zone (paid out with "5000 aus").</summary>
public sealed record TransporterCreditsArrived(int Tick, int Owner, int Source, int Amount) : SimEvent(Tick);

/// <summary>A player asked the transporter at a landing zone to take off now (see <see cref="LaunchTransporterCommand"/>).</summary>
public sealed record TransporterLaunch(int Owner, int Destination, int ZoneId);

/// <summary>A unit boarded a landing zone's transporter for another world (it left this world).</summary>
public sealed record UnitBoarded(int Tick, int UnitId, int Owner, int ZoneId, int Destination) : SimEvent(Tick);

/// <summary>A transporter from another world landed units at a landing zone (or next to the player's buildings).</summary>
public sealed record UnitsLanded(int Tick, int Owner, int ZoneId, int Source, IReadOnlyList<int> UnitIds) : SimEvent(Tick);

/// <summary>A transport base (or LC mining refinery) sent a resource transporter with credits to the home base.</summary>
public sealed record ResourcesShipped(int Tick, int StructureId, int Owner, int Amount) : SimEvent(Tick);

/// <summary>
/// A structure that ships its credits to the home base refined some: they go to its store for the next resource transporter
/// instead of the player's money (no <see cref="CreditsEarned"/>). The original counts them as collected all the same
/// (player +308, read by GetMoneyCollectedByNow: Earth2150.exe 0x423850, 0x42685C, 0x426A24).
/// </summary>
public sealed record CreditsCollectedForShipment(int Tick, int StructureId, int Owner, int Amount) : SimEvent(Tick);

/// <summary>Credits shipped from another world arrived at the player's space port store.</summary>
public sealed record ResourcesReceived(int Tick, int Owner, int Amount) : SimEvent(Tick);

/// <summary>A space port launched a shuttle with credits to orbit (the evacuation).</summary>
public sealed record ShuttleLaunched(int Tick, int StructureId, int Owner, int Amount, int Launches) : SimEvent(Tick);

/// <summary>A unit that boarded a transporter for another world, with everything it carries.</summary>
public sealed record Departure(int UnitId, int Owner, int Destination, int ZoneId, EntitySnapshot Unit);

/// <summary>Credits a transport base sent off to the home base.</summary>
public sealed record Shipment(int StructureId, int Owner, int Amount);

/// <summary>A player's space port: credits waiting to be launched, launched so far and the number of launches.</summary>
public sealed class SpacePortState
{
    public long Store { get; internal set; }
    public long Launched { get; internal set; }
    public int Launches { get; internal set; }
    internal int LastLaunchTick { get; set; } = int.MinValue / 2;
}

public sealed partial class SimWorld
{
    /// <summary>How close (cells, Chebyshev) to a landing zone's footprint a unit boards its transporter.</summary>
    public const int BoardingReach = 2;
    /// <summary>Credits a resource transporter carries when the rules give none.</summary>
    public const int DefaultShipmentSize = 2000;
    /// <summary>Credits a shuttle launches when the rules give none (the space ports' ResourcesPerTransport).</summary>
    public const int DefaultLaunchSize = 10000;
    /// <summary>Shortest time between two launches of a player's space port (its shuttle comes back) [port].</summary>
    public const int LaunchIntervalTicks = 15 * TicksPerSecond;

    private readonly SortedDictionary<int, int> _travelling = new();
    private readonly List<Departure> _departures = [];
    private readonly SortedDictionary<int, int> _shipStores = new();
    private readonly List<Shipment> _shipments = [];
    private readonly SortedDictionary<int, SpacePortState> _spacePorts = new();
    private readonly SortedDictionary<int, int> _transporterCredits = new();
    private readonly List<TransporterLaunch> _launches = [];

    /// <summary>
    /// Whether <see cref="TravelCommand"/>s may go to a destination for a player (the other world has a landing zone of
    /// theirs); set by the link of a game with several worlds. Null: no other world, every travel order is refused.
    /// </summary>
    public Func<int, int, bool>? CanTravelTo { get; set; }

    /// <summary>
    /// The world is a campaign mission area whose home base runs alongside: transport bases and LC mining refineries (the
    /// buildings whose output goes to a transport sluice) send their credits to the base (<see cref="TakeShipments"/>)
    /// instead of to the player.
    /// </summary>
    public bool ShipsResources { get; set; }

    /// <summary>Units on their way to a landing zone to board (unit id → destination), in id order.</summary>
    public IReadOnlyDictionary<int, int> Travelling => _travelling;

    /// <summary>Drops every order to board: the units finish their drive and stay in this world.</summary>
    public void DropTravelOrders() => _travelling.Clear();

    /// <summary>Credits a transport base holds until the next resource transporter (0 when none).</summary>
    public int ShipStore(int structureId) => _shipStores.GetValueOrDefault(structureId);

    /// <summary>A player's space port store and launches, or null when the player has none in this world (read only).</summary>
    public SpacePortState? SpacePortOf(int player) => _spacePorts.GetValueOrDefault(player);

    private SpacePortState SpacePort(int player)
    {
        if (!_spacePorts.TryGetValue(player, out var port))
            _spacePorts[player] = port = new SpacePortState();
        return port;
    }

    /// <summary>Carries a space port over from earlier games (campaign: credits launched so far and the store).</summary>
    public void SetSpacePort(int player, long store, long launched, int launches)
    {
        var port = SpacePort(player);
        port.Store = System.Math.Max(store, 0);
        port.Launched = System.Math.Max(launched, 0);
        port.Launches = System.Math.Max(launches, 0);
    }

    /// <summary>Credits on board the player's transporter at their landing zone in this world ("CR an Bord").</summary>
    public int TransporterCredits(int player) => _transporterCredits.GetValueOrDefault(player);

    /// <summary>Puts credits on board a player's transporter here (carried from an earlier game: the campaign's base).</summary>
    public void SetTransporterCredits(int player, int credits)
    {
        if (credits > 0)
            _transporterCredits[player] = credits;
        else
            _transporterCredits.Remove(player);
    }

    /// <summary>The credits on board a player's transporter as it takes off (the link flies them to the other world).</summary>
    public int TakeTransporterCredits(int player) => _transporterCredits.Remove(player, out var credits) ? credits : 0;

    /// <summary>A transporter from <paramref name="source"/> lands with credits on board; they stay on board until paid out.</summary>
    public void ReceiveTransporterCredits(int player, int amount, int source)
    {
        if (amount <= 0)
            return;
        _transporterCredits[player] = TransporterCredits(player) + amount;
        _events.Add(new TransporterCreditsArrived(Tick, player, source, amount));
    }

    /// <summary>Transporters asked to take off since the last call (<see cref="LaunchTransporterCommand"/>; the link starts them).</summary>
    public IReadOnlyList<TransporterLaunch> TakeLaunches()
    {
        if (_launches.Count == 0)
            return [];
        var taken = _launches.ToList();
        _launches.Clear();
        return taken;
    }

    /// <summary>Whether a player has a finished landing zone in this world.</summary>
    public bool HasLandingZone(int player) => _units.Any(u => IsLandingZone(u) && u.Owner == player);

    private static bool IsLandingZone(Unit u) => u is { IsAlive: true, UnderConstruction: false, Stats.Structure.Role: StructureRole.LandingZone };

    /// <summary>Units that boarded a transporter since the last call (the link flies them to their destination).</summary>
    public IReadOnlyList<Departure> TakeDepartures()
    {
        if (_departures.Count == 0)
            return [];
        var taken = _departures.ToList();
        _departures.Clear();
        return taken;
    }

    /// <summary>Units that boarded a transporter and are not taken yet (read only: <see cref="TakeDepartures"/> clears them).</summary>
    public IReadOnlyList<Departure> PendingDepartures => _departures;

    /// <summary>
    /// Whether a unit of this world is on board right now, and whose it is: boarded a transporter per flight and not yet taken by
    /// the link (<see cref="TakeDepartures"/>), or in the cargo of the original model's transporter here (not one destroyed in
    /// this tick: the next step reports it lost with its cargo).
    /// </summary>
    public bool IsOnBoard(int unitId, out int owner)
    {
        for (var i = 0; i < _departures.Count; i++)
        {
            if (_departures[i].UnitId == unitId)
            {
                owner = _departures[i].Owner;
                return true;
            }
        }

        if (_transporters.Count > 0)
        {
            // By player number, ascending: a SortedDictionary's enumerator allocates, and scripts ask this during the tick.
            for (var player = 0; player < VisionGrid.MaxPlayers; player++)
            {
                if (!_transporters.TryGetValue(player, out var transporter) || Find(transporter.UnitId) is not { IsAlive: true })
                    continue;
                for (var i = 0; i < transporter.CargoInternal.Count; i++)
                {
                    if (transporter.CargoInternal[i].World == WorldNumber && transporter.CargoInternal[i].Id == unitId)
                    {
                        owner = player;
                        return true;
                    }
                }
            }
        }

        owner = -1;
        return false;
    }

    /// <summary>Resource transporters that left since the last call (the link flies them to the home base).</summary>
    public IReadOnlyList<Shipment> TakeShipments()
    {
        if (_shipments.Count == 0)
            return [];
        var taken = _shipments.ToList();
        _shipments.Clear();
        return taken;
    }

    /// <summary>Resource transporters that left and are not taken yet (read only: <see cref="TakeShipments"/> clears them).</summary>
    public IReadOnlyList<Shipment> PendingShipments => _shipments;

    /// <summary>Credits from another world arrive at the player's space port store.</summary>
    public void ReceiveShipment(int player, int amount)
    {
        if (amount <= 0)
            return;
        SpacePort(player).Store += amount;
        _events.Add(new ResourcesReceived(Tick, player, amount));
    }

    /// <summary>
    /// A transporter from <paramref name="source"/> lands units next to the player's landing zone (the first in id order),
    /// else next to their first building, else at <paramref name="fallback"/>, on free cells around it. Returns the new
    /// units in order.
    /// </summary>
    public IReadOnlyList<Unit> Arrive(int player, IReadOnlyList<EntitySnapshot> units, int source, (int X, int Y)? fallback = null)
    {
        if (units.Count == 0)
            return [];
        var zone = _units.Where(u => IsLandingZone(u) && u.Owner == player).OrderBy(u => u.Id).FirstOrDefault();
        var anchorUnit = zone ?? _units.Where(u => u.IsAlive && u.IsStructure && u.Owner == player).OrderBy(u => u.Id).FirstOrDefault();
        var anchor = anchorUnit?.Position.Cell ?? fallback ?? (Nav.Width / 2, Nav.Height / 2);
        var taken = new HashSet<(int, int)>(_units.Where(u => u.IsAlive && !u.IsStructure).Select(u => u.Position.Cell));
        var landed = new List<Unit>();
        foreach (var e in units)
        {
            var stats = Resolve(e.Type);
            var cell = LandingCell(anchor, stats.Movement, taken) ?? anchor;
            taken.Add(cell);
            var unit = RestoreEntity(e, FixVec2.CellCenter(cell.X, cell.Y), SurfaceLayer);
            landed.Add(unit);
        }

        _events.Add(new UnitsLanded(Tick, player, zone?.Id ?? 0, source, landed.Select(u => u.Id).ToList()));
        return landed;
    }

    /// <summary>Nearest passable, open cell around a landing zone that no other unit stands on (ring search, fixed order).</summary>
    private (int X, int Y)? LandingCell((int X, int Y) anchor, Navigation.MovementClass movement, HashSet<(int, int)> taken)
    {
        var nav = Nav;
        for (var r = 1; r <= 16; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                var stride = dy == -r || dy == r ? 1 : 2 * r;
                for (var dx = -r; dx <= r; dx += stride)
                {
                    int x = anchor.X + dx, y = anchor.Y + dy;
                    if (nav.InBounds(x, y) && nav.IsPassable(x, y, movement) && !nav.IsOccupied(x, y) && !taken.Contains((x, y)) &&
                        (movement == Navigation.MovementClass.Air || IsOpenCell(x, y, movement)))
                        return (x, y);
                }
            }
        }

        return null;
    }

    private void ApplyTransport(Command command)
    {
        switch (command)
        {
            case TravelCommand travel when TransportMode == TransportMode.Original:
                ApplyBoarding(travel); // the original's transporter (SimWorld.Transporter)
                break;

            case TransporterMoveCommand or TransporterUnloadCommand or TransporterMoneyCommand or CallTransporterCommand or ActivateLandingZoneCommand:
                if (TransportMode == TransportMode.Original)
                    ApplyTransporter(command);
                else
                    _events.Add(new CommandRejected(Tick, command.Player, "no transporter of the original model"));
                break;

            case TransporterCreditsCommand or LaunchTransporterCommand when TransportMode == TransportMode.Original:
                _events.Add(new CommandRejected(Tick, command.Player, "per-flight transporters are off"));
                break;

            case TravelCommand travel:
            {
                var units = OwnedUnits(travel.Player, travel.UnitIds).Where(u => !u.IsStructure).ToList();
                if (units.Count == 0)
                    return;
                if (!HasLandingZone(travel.Player))
                {
                    _events.Add(new CommandRejected(Tick, travel.Player, "no landing zone"));
                    return;
                }

                if (CanTravelTo?.Invoke(travel.Player, travel.Destination) != true)
                {
                    _events.Add(new CommandRejected(Tick, travel.Player, "no landing zone at the destination"));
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
                    if (NearestLandingZone(unit) is { } zone && !IsAtZone(unit, zone))
                        PlanPath(unit, ZoneApproach(unit, zone), SurfaceLayer);
                }

                break;
            }

            case SpacePortCreditsCommand credits when Find(credits.StructureId) is { IsAlive: true, UnderConstruction: false } port &&
                                                      port.Owner == credits.Player && port.Stats.Structure?.Role == StructureRole.SpacePort:
            {
                var player = Player(credits.Player);
                var state = SpacePort(credits.Player);
                if (credits.Amount > 0 && player.Money >= credits.Amount)
                {
                    player.Money -= credits.Amount;
                    state.Store += credits.Amount;
                }
                else if (credits.Amount < 0 && state.Store >= -credits.Amount)
                {
                    state.Store += credits.Amount;
                    player.Money -= credits.Amount;
                }
                else
                {
                    _events.Add(new CommandRejected(Tick, credits.Player, credits.Amount > 0 ? "not enough credits" : "space port store empty"));
                }

                break;
            }

            case ShipCreditsCommand ship when Find(ship.StructureId) is { IsAlive: true, UnderConstruction: false } station &&
                                              station.Owner == ship.Player && station.Stats.Structure is { ShipsResources: true } && ShipsResources:
            {
                var player = Player(ship.Player);
                if (ship.Amount <= 0 || player.Money < ship.Amount)
                {
                    _events.Add(new CommandRejected(Tick, ship.Player, "not enough credits"));
                    break;
                }

                player.Money -= ship.Amount;
                _shipments.Add(new Shipment(station.Id, station.Owner, ship.Amount));
                _events.Add(new ResourcesShipped(Tick, station.Id, station.Owner, ship.Amount));
                break;
            }

            case TransporterCreditsCommand credits when Find(credits.ZoneId) is { } zone && IsLandingZone(zone) && zone.Owner == credits.Player:
            {
                var player = Player(credits.Player);
                var onBoard = TransporterCredits(credits.Player);
                if (CanTravelTo == null)
                    _events.Add(new CommandRejected(Tick, credits.Player, "no other world"));
                else if (credits.Amount > 0 && player.Money >= credits.Amount)
                {
                    player.Money -= credits.Amount;
                    SetTransporterCredits(credits.Player, onBoard + credits.Amount);
                }
                else if (credits.Amount < 0 && onBoard >= -credits.Amount)
                {
                    SetTransporterCredits(credits.Player, onBoard + credits.Amount);
                    player.Money -= credits.Amount;
                }
                else
                {
                    _events.Add(new CommandRejected(Tick, credits.Player, credits.Amount > 0 ? "not enough credits" : "transporter empty"));
                }

                break;
            }

            case LaunchTransporterCommand launch when Find(launch.ZoneId) is { } zone && IsLandingZone(zone) && zone.Owner == launch.Player:
                if (CanTravelTo?.Invoke(launch.Player, launch.Destination) != true)
                    _events.Add(new CommandRejected(Tick, launch.Player, "no landing zone at the destination"));
                else
                    _launches.Add(new TransporterLaunch(launch.Player, launch.Destination, zone.Id));
                break;
        }
    }

    /// <summary>Another order for a unit on its way to a landing zone calls the trip off.</summary>
    private void CancelTravel(Command command)
    {
        if (_travelling.Count == 0 || command is TravelCommand)
            return;
        IReadOnlyList<int>? ids = command switch
        {
            MoveCommand c => c.UnitIds, StopCommand c => c.UnitIds, LandCommand c => c.UnitIds, AttackCommand c => c.UnitIds,
            SetContainerSourceCommand c => c.UnitIds, SetContainerDestinationCommand c => c.UnitIds, SetHarvestPointCommand c => c.UnitIds, HarvestCommand c => c.UnitIds,
            AttackMoveCommand c => c.UnitIds, BuildCommand c => c.BuilderIds, AssistBuildCommand c => c.BuilderIds,
            BuildWallCommand c => c.BuilderIds, BuildBridgeCommand c => c.BuilderIds, DigTunnelCommand c => c.BuilderIds,
            FlattenCommand c => c.BuilderIds, DigTrenchCommand c => c.BuilderIds, RepairCommand c => c.UnitIds,
            SupplyCommand c => c.UnitIds, FetchSupplyCommand c => c.UnitIds,
            HoldPositionCommand c => c.UnitIds, PatrolCommand c => c.UnitIds, EscortCommand c => c.UnitIds, FireAtPointCommand c => c.UnitIds,
            RetreatCommand c => c.UnitIds, ExecuteOrdersCommand c => c.UnitIds,
            _ => null,
        };
        if (ids == null)
            return;
        foreach (var id in ids)
        {
            if (Find(id) is { } unit && unit.Owner == command.Player)
                _travelling.Remove(id);
        }
    }

    private Unit? NearestLandingZone(Unit unit)
    {
        Unit? best = null;
        var bestDistance = long.MaxValue;
        foreach (var zone in _units)
        {
            if (!IsLandingZone(zone) || zone.Owner != unit.Owner || zone.Layer != SurfaceLayer)
                continue;
            var d = (zone.Position - unit.Position).LengthSquared.Raw;
            if (d < bestDistance)
            {
                best = zone;
                bestDistance = d;
            }
        }

        return best;
    }

    private static bool IsAtZone(Unit unit, Unit zone)
    {
        if (unit.Layer != zone.Layer)
            return false;
        var (x, y) = unit.Position.Cell;
        var cells = zone.Footprint.Count > 0 ? zone.Footprint : [zone.Position.Cell];
        foreach (var (cx, cy) in cells)
        {
            if (System.Math.Max(System.Math.Abs(cx - x), System.Math.Abs(cy - y)) <= BoardingReach)
                return true;
        }

        return false;
    }

    /// <summary>A free cell next to the landing zone for a unit to drive to.</summary>
    private (int X, int Y) ZoneApproach(Unit unit, Unit zone) =>
        FreeCellNear(zone.Position.Cell, unit.Stats.Movement == Navigation.MovementClass.Air ? Navigation.MovementClass.Ground : unit.Stats.Movement,
            SurfaceLayer, BoardingReach + 2) ?? zone.Position.Cell;

    /// <summary>Boarding at the landing zones and the space ports' launches (after the economy, before removal).</summary>
    private void UpdateTransport()
    {
        if (TransportMode == TransportMode.Original)
            UpdateTransporters(); // the original's transporter and boarding (SimWorld.Transporter)
        else if (_travelling.Count > 0)
            UpdateTravellers();
        if (_spacePorts.Count > 0 && Tick % TicksPerSecond == 0)
            UpdateLaunches();
    }

    private void UpdateTravellers()
    {
        List<int>? boarded = null;
        foreach (var (id, destination) in _travelling)
        {
            if (Find(id) is not { IsAlive: true } unit)
            {
                (boarded ??= []).Add(id);
                continue;
            }

            if (NearestLandingZone(unit) is not { } zone)
            {
                (boarded ??= []).Add(id); // the landing zone is gone: the trip is off
                continue;
            }

            if (IsAtZone(unit, zone))
            {
                _departures.Add(new Departure(unit.Id, unit.Owner, destination, zone.Id, CaptureEntity(unit)));
                _events.Add(new UnitBoarded(Tick, unit.Id, unit.Owner, zone.Id, destination));
                (boarded ??= []).Add(id);
                continue;
            }

            // Stopped short (blocked, or the path ended next to the zone's footprint): drive on.
            if (unit.Path.Count == 0 && unit.LiftTicks == 0)
                PlanPath(unit, ZoneApproach(unit, zone), SurfaceLayer);
        }

        if (boarded == null)
            return;
        foreach (var id in boarded)
        {
            _travelling.Remove(id);
            if (_departures.Any(d => d.UnitId == id) && Find(id) is { } gone)
                ScriptRemoveUnit(gone.Id);
        }
    }

    private void UpdateLaunches()
    {
        foreach (var (player, port) in _spacePorts)
        {
            if (Tick - port.LastLaunchTick < LaunchIntervalTicks)
                continue;
            var station = _units.Where(u => u is { IsAlive: true, UnderConstruction: false, Stats.Structure.Role: StructureRole.SpacePort } && u.Owner == player)
                .OrderBy(u => u.Id).FirstOrDefault();
            if (station == null)
                continue;
            var size = station.Stats.Structure!.ShipmentSize > 0 ? station.Stats.Structure.ShipmentSize : DefaultLaunchSize;
            if (port.Store < size)
                continue;
            port.Store -= size;
            port.Launched += size;
            port.Launches++;
            port.LastLaunchTick = Tick;
            _events.Add(new ShuttleLaunched(Tick, station.Id, player, size, port.Launches));
        }
    }

    /// <summary>
    /// Credits made by a structure that sends them to the home base (<see cref="ShipsResources"/>): they collect in the
    /// building until a resource transporter's load is full, which then leaves (<see cref="TakeShipments"/>). Refineries
    /// and LC's recyclers keep crediting the player.
    /// </summary>
    private bool TryShip(Unit building, int credits)
    {
        if (!ShipsResources || building.Stats.Structure is not { ShipsResources: true } s)
            return false;
        var size = s.ShipmentSize > 0 ? s.ShipmentSize : DefaultShipmentSize;
        _events.Add(new CreditsCollectedForShipment(Tick, building.Id, building.Owner, credits));
        var store = _shipStores.GetValueOrDefault(building.Id) + credits;
        while (store >= size)
        {
            store -= size;
            _shipments.Add(new Shipment(building.Id, building.Owner, size));
            _events.Add(new ResourcesShipped(Tick, building.Id, building.Owner, size));
        }

        _shipStores[building.Id] = store;
        return true;
    }

    /// <summary>Transport state for <see cref="StateHash"/>.</summary>
    private long TransportHash()
    {
        long hash = _travelling.Count * 7 + _departures.Count * 13 + _shipments.Count * 17;
        foreach (var (id, destination) in _travelling)
            hash = hash * 31 + id * 3 + destination;
        foreach (var (id, store) in _shipStores)
            hash = hash * 31 + id + store;
        foreach (var (player, port) in _spacePorts)
            hash = hash * 31 + player + port.Store * 3 + port.Launched + port.Launches;
        foreach (var (player, credits) in _transporterCredits)
            hash = hash * 31 + player * 5 + credits * 11L;
        hash = hash * 31 + _launches.Count * 19;
        if (TransporterHash() is var transporters and not 0)
            hash = hash * 31 + transporters;
        return hash;
    }
}
