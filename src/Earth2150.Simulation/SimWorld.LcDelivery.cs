using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>What a unit does in an LC building delivery (SimWorld.LcDelivery).</summary>
public enum DeliveryRole
{
    None,
    /// <summary>The transporter that carries the building and sets the pace.</summary>
    Leader,
    /// <summary>One of the two more under a building of more than one cell; it keeps the leader's height.</summary>
    Escort,
}

/// <summary>Where a delivery stands (the transporter's states 1-3, Earth2150.exe 0x555100).</summary>
public enum DeliveryPhase
{
    /// <summary>The transporters sink with the building hanging below them.</summary>
    Descent = 1,
    /// <summary>The building is down; it is finished on the next tick.</summary>
    Touchdown = 2,
    /// <summary>The transporters climb away and vanish at the top.</summary>
    Ascent = 3,
}

/// <summary>An LC building in its player's delivery queue (Earth2150.exe 0x46B560: 52-byte entries of the side's record at +216).</summary>
public sealed class DeliveryOrder
{
    public string Blueprint { get; internal init; } = "";
    public int X { get; internal init; }
    public int Y { get; internal init; }
    /// <summary>The building's heading (binary angle, a quarter turn).</summary>
    public int Heading { get; internal init; }
    public int Price { get; internal init; }
    /// <summary>Ticks to wait once paid before it may start (the build time less the descent).</summary>
    public int Time { get; internal set; }
    public bool Paid { get; internal set; }
    /// <summary>Building transporters it takes: one for a building on a single cell, three otherwise.</summary>
    public int Transporters { get; internal init; }
    /// <summary>An add-on's master building (0 = none; 0x472170).</summary>
    public int Parent { get; internal set; }
    /// <summary>A laser fence post's neighbours in its line (<see cref="SimWorld.NoFencePost"/> = none; command 0x125).</summary>
    public (int X, int Y) Previous { get; internal init; } = SimWorld.NoFencePost;
    public (int X, int Y) Next { get; internal init; } = SimWorld.NoFencePost;
}

/// <summary>An LC building delivery under way: its building and transporters, and their height.</summary>
public sealed class DeliveryFlight
{
    public int Owner { get; internal init; }
    /// <summary>The building (0 once it is finished or destroyed).</summary>
    public int BuildingId { get; internal set; }
    /// <summary>The leading transporter (0 once none is left).</summary>
    public int LeaderId { get; internal set; }
    public int EscortA { get; internal set; }
    public int EscortB { get; internal set; }
    public DeliveryPhase Phase { get; internal set; }
    /// <summary>The transporters' height, in the terrain's 8.8 units (256 to a cell).</summary>
    public int Height { get; internal set; }
    /// <summary>The height the transporters head for.</summary>
    internal int Target { get; set; }
    /// <summary>Height per tick.</summary>
    internal int Speed { get; set; }
    /// <summary>The ground height the building comes down to.</summary>
    public int Foundation { get; internal init; }
    /// <summary>The building drops (its delivery broke off, or it was shot down well above the ground).</summary>
    public bool Falling { get; internal set; }
    internal int FallHeight { get; set; }
    internal int FallStep { get; set; }
    /// <summary>An add-on's master building (0 = none): it gets the add-on on touchdown, and losing it breaks the delivery off.</summary>
    public int Parent { get; internal set; }
    /// <summary>A laser fence post's neighbours, linked up with on touchdown (0x42D920).</summary>
    public (int X, int Y) Previous { get; internal init; } = SimWorld.NoFencePost;
    public (int X, int Y) Next { get; internal init; } = SimWorld.NoFencePost;

    /// <summary>The building's height: <see cref="SimWorld.DeliveryHangDepth"/> below the transporters while it hangs.</summary>
    public int BuildingHeight => Falling ? FallHeight : Phase == DeliveryPhase.Descent ? Height - SimWorld.DeliveryHangDepth : Foundation;
}

/// <summary>
/// LC buildings are not built on the ground: they come down from the sky under their building transporter (the rules'
/// BuildLCTransporterId, LCUBU; Earth2150.exe, read 2026-10-31, docs/roadmap/simulation.md "LC building delivery").
/// <para>
/// An order goes into its player's queue unpaid and unchecked. The queue counts the paid orders' time down every tick and
/// is looked through every 21st tick (0x472760, run once a tick by the side's tick 0x46DF20): an unpaid order pays its
/// whole price when the player has it, without holding up the orders behind; a paid one whose time is up starts while
/// the player has at most 6 transporters in flight with it. The site is checked at the start: a blocked one gives the
/// price back and the order is dropped (0x555A50, 0x472760). Cancelling takes the newest waiting order of a type back
/// and refunds it if paid (0x472070); an order on its way cannot be cancelled.
/// </para>
/// <para>
/// The start (0x472340, 0x555B30) puts the building on its site at once, its cells taken, as a hull of 50 hit points
/// hanging 768 below its transporters (0x41A5C0), which appear at min(ground + 4096, 7936) straight above it: one for a
/// building on a single cell, three otherwise. Here all three stand over the anchor cell; the view places them over or
/// around the building's centre as the original does (SimulationView.PresentDelivery). The transporters sink by their
/// VehicleSpeed a tick until they are 768 above the ground (0x554300); on the next tick the building is finished as it
/// is (0x41AD80: hit points scaled from the hull's 50), and the transporters climb 4096 at twice the speed and vanish
/// (0x5543B0, 0x5543F0). A transporter or the building lost on the way down breaks the delivery off (0x555100,
/// 0x554D60): the building drops 7 more each tick and is destroyed on the ground, the transporters left climb away; a
/// hanging building shot down more than 30 above the ground falls instead of dying on the spot, and one hit again while
/// it falls dies then (0x422480, 0x428430). Nothing is refunded once the building is on its way. A unit of a delivery
/// given to another player keeps its part in it under its new id (<see cref="MoveDelivery"/>).
/// </para>
/// <para>
/// A laser fence is ordered as one order per post (command 0x125, 0x471870; SimWorld.Works PlanDeliveredFence), each
/// with the cells of the posts before and after it; a post links up with them when it touches down (0x42D920). An
/// add-on is ordered from its master (0x41DF00 → 0x472170): only the master's room counts, the add-ons on order or on
/// their way included (0x41EA40); the site is checked at the start like other sites, next to the master, its add-ons or
/// the add-ons still pending (0x41E4C0, 0x41E6E0). An add-on whose master is gone is refunded if it was paid and dropped
/// on the next look through the queue (0x472760); losing the master on the way down breaks the delivery off.
/// </para>
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>No neighbouring post for a laser fence post (the original's -1, -1).</summary>
    public static readonly (int X, int Y) NoFencePost = (-1, -1);

    /// <summary>The queue is looked through when its clock is 0, then the clock starts again from 20 (every 21st tick).</summary>
    public const int DeliveryScanTicks = 20;
    /// <summary>Building transporters a player may have in flight (0x472760).</summary>
    public const int MaxDeliveryTransporters = 6;
    /// <summary>How far above the ground the transporters appear, and climb when they leave (8.8 units: 16 cells).</summary>
    public const int DeliveryStartHeight = 4096;
    /// <summary>The highest the transporters go (8.8 units).</summary>
    public const int DeliveryCeiling = 7936;
    /// <summary>How far below its transporters the building hangs (8.8 units: 3 cells).</summary>
    public const int DeliveryHangDepth = 768;
    /// <summary>The hanging building's hit points (0x41A5C0).</summary>
    public const int DeliveryHullHp = 50;
    /// <summary>A building shot down more than this above the ground falls instead of dying on the spot (0x422480).</summary>
    private const int DeliverySafeDrop = 30;
    /// <summary>A falling building drops 7 more each tick (0x428430: 0, 7, 14, ...).</summary>
    private const int DeliveryFallAcceleration = 7;
    /// <summary>
    /// Bit 15 of a cell's band word (SimWorld.Air): an LC building in the air over it, from the start (0x41A5C0) until it is
    /// down or destroyed (0x41AD80, 0x420860). The aircraft's band choice leaves it out; the original's free-cell and route
    /// searches test the word whole (0x4A3020, 0x4A3AA0, 0x567990), which the port's aircraft do not have.
    /// </summary>
    public const ushort DeliveryBandBit = 0x8000;
    /// <summary>A height band, in the terrain's 8.8 units (a quarter of a cell).</summary>
    private const int DeliveryBandHeight = 64;

    private readonly List<DeliveryFlight> _deliveryFlights = [];
    private readonly List<PlayerState> _deliveryPlayers = [];
    private static readonly Comparison<PlayerState> ById = static (a, b) => a.Id.CompareTo(b.Id);

    /// <summary>LC building deliveries under way, oldest first.</summary>
    public IReadOnlyList<DeliveryFlight> DeliveryFlights => _deliveryFlights;

    /// <summary>The delivery a unit takes part in (its building or one of its transporters), or null.</summary>
    public DeliveryFlight? DeliveryOf(int unitId)
    {
        foreach (var flight in _deliveryFlights)
        {
            if (unitId != 0 && (flight.BuildingId == unitId || flight.LeaderId == unitId || flight.EscortA == unitId || flight.EscortB == unitId))
                return flight;
        }

        return null;
    }

    // ---------------------------------------------------------------- orders

    /// <summary>
    /// Queues an LC building (from <see cref="PlaceBuilding"/>, <see cref="OrderFence"/> or an add-on order): unpaid, its
    /// site unchecked. Its wait is the build time less the descent from the ground height of the anchor now (0x46B560), at
    /// least 0.
    /// </summary>
    private void OrderDelivery(int player, string blueprint, UnitStats stats, string carrier, (int X, int Y) anchor, int heading, int cells,
        int parent = 0, (int X, int Y)? previous = null, (int X, int Y)? next = null)
    {
        var ground = GroundHeight(anchor.X, anchor.Y);
        var descent = System.Math.Max(System.Math.Min(ground + DeliveryStartHeight, DeliveryCeiling) - ground, 0) /
                      System.Math.Max(Resolve(carrier).VehicleSpeed, 1);
        Player(player).DeliveryOrders.Add(new DeliveryOrder
        {
            Blueprint = blueprint, X = anchor.X, Y = anchor.Y, Heading = heading, Price = stats.Cost,
            Time = System.Math.Max(stats.BuildTicks - descent, 0), Transporters = cells == 1 ? 1 : 3,
            Parent = parent, Previous = previous ?? NoFencePost, Next = next ?? NoFencePost,
        });
    }

    /// <summary>
    /// Queues a laser fence (command 0x125, 0x471870): an order per post of the plan, with the cells of the posts before
    /// and after it in the line. Nothing is paid or checked but the research and the mission's ban, as for other LC orders.
    /// </summary>
    private void OrderFence(int player, WorksPlan plan, UnitStats stats, string carrier)
    {
        if (plan.Problem != null)
        {
            Reject(player, plan.Problem);
            return;
        }

        var posts = plan.Pieces;
        for (var i = 0; i < posts.Count; i++)
        {
            (int X, int Y)? previous = i > 0 ? (posts[i - 1].X, posts[i - 1].Y) : null;
            (int X, int Y)? next = i < posts.Count - 1 ? (posts[i + 1].X, posts[i + 1].Y) : null;
            OrderDelivery(player, posts[i].Blueprint, stats, carrier, (posts[i].X, posts[i].Y), 0, 1, 0, previous, next);
        }
    }

    /// <summary>
    /// A master's add-ons on order or on their way down, which take up its room until they touch down (the master's count
    /// at +312, 0x41DF00, 0x41EAE0). A cancelled add-on order frees its room as well [port: 0x472070 leaves the count].
    /// </summary>
    public int PendingAddOns(int masterId)
    {
        var count = 0;
        foreach (var player in _players.Values)
        {
            foreach (var order in player.DeliveryOrders)
                count += order.Parent == masterId ? 1 : 0;
        }

        foreach (var flight in _deliveryFlights)
            count += PendingAddOn(flight, masterId) ? 1 : 0;
        return count;
    }

    /// <summary>
    /// The cells of a master's pending add-ons (the master's list at +320, 0x41E6E0); for a player's knowledge only the player's own
    /// (a master taken over keeps the old owner's queue, which the new one has not seen).
    /// </summary>
    private IEnumerable<(int X, int Y)> PendingAddOnCells(int masterId, SiteKnowledge? known = null)
    {
        foreach (var player in _players.Values)
        {
            if (known != null && player.Id != known.Player)
                continue;
            foreach (var order in player.DeliveryOrders)
            {
                if (order.Parent != masterId)
                    continue;
                foreach (var cell in FootprintOf(Resolve(order.Blueprint), (order.X, order.Y), order.Heading))
                    yield return cell;
            }
        }

        foreach (var flight in _deliveryFlights)
        {
            if (!PendingAddOn(flight, masterId) || (known != null && flight.Owner != known.Player) || Find(flight.BuildingId) is not { } hull)
                continue;
            foreach (var cell in hull.Footprint)
                yield return cell;
        }
    }

    /// <summary>An add-on of the master still on its way down (a broken-off delivery leaves the count at once, 0x555100).</summary>
    private static bool PendingAddOn(DeliveryFlight flight, int masterId) =>
        flight.Parent == masterId && flight.BuildingId != 0 && !flight.Falling && flight.Phase != DeliveryPhase.Ascent;

    /// <summary>Takes the newest waiting order of the type back, refunding it if it was paid (0x472070).</summary>
    private void CancelDelivery(CancelDeliveryCommand cancel)
    {
        var player = Player(cancel.Player);
        var orders = player.DeliveryOrders;
        var type = ChassisOf(cancel.Blueprint);
        for (var i = orders.Count - 1; i >= 0; i--)
        {
            if (!string.Equals(ChassisOf(orders[i].Blueprint), type, StringComparison.OrdinalIgnoreCase))
                continue;
            if (orders[i].Paid)
                RefundDelivery(player, orders[i]);
            orders.RemoveAt(i);
            return;
        }
    }

    private static string ChassisOf(string blueprint) => blueprint.Split('#')[0].Trim();

    /// <summary>
    /// A unit given to another player is re-created under a new id (<see cref="ScriptTransferUnit"/>): the hanging
    /// building or a transporter keeps its part in its delivery, and add-ons on order or on their way keep their master
    /// (the original keeps the object). The delivery stays its first owner's: its transporters count towards that
    /// player's limit until they vanish [port].
    /// </summary>
    private void MoveDelivery(int oldId, int newId)
    {
        foreach (var flight in _deliveryFlights)
        {
            if (flight.BuildingId == oldId)
                flight.BuildingId = newId;
            if (flight.LeaderId == oldId)
                flight.LeaderId = newId;
            if (flight.EscortA == oldId)
                flight.EscortA = newId;
            if (flight.EscortB == oldId)
                flight.EscortB = newId;
            if (flight.Parent == oldId)
                flight.Parent = newId;
        }

        foreach (var player in _players.Values)
        {
            foreach (var order in player.DeliveryOrders)
            {
                if (order.Parent == oldId)
                    order.Parent = newId;
            }
        }
    }

    private void RefundDelivery(PlayerState player, DeliveryOrder order)
    {
        player.Money += order.Price;
        CountSpending(player.Id, Spending.Buildings, -order.Price); // SimWorld.Statistics
    }

    /// <summary>The ground height of a vertex (the anchor cell's corner, 8.8 units), 0 without terrain heights.</summary>
    private int GroundHeight(int x, int y) => Heights is { } heights && heights.InBounds(x, y) ? heights[x, y] : 0;

    // ---------------------------------------------------------------- the queue

    /// <summary>Every player's delivery queue, in player order (the side's tick, once a tick).</summary>
    private void UpdateDeliveryQueues()
    {
        if (_players.Count == 0)
            return;
        _deliveryPlayers.Clear();
        foreach (var player in _players.Values)
            _deliveryPlayers.Add(player);
        _deliveryPlayers.Sort(ById);
        foreach (var player in _deliveryPlayers)
            UpdateDeliveryQueue(player);
    }

    private void UpdateDeliveryQueue(PlayerState player)
    {
        var orders = player.DeliveryOrders;
        foreach (var order in orders)
        {
            if (order.Paid && order.Time > 0)
                order.Time--;
        }

        if (player.DeliveryClock > 0)
        {
            player.DeliveryClock--;
            return;
        }

        player.DeliveryClock = DeliveryScanTicks;
        if (orders.Count == 0)
            return;
        var inFlight = TransportersInFlight(player.Id);
        for (var i = 0; i < orders.Count;)
        {
            var order = orders[i];
            if (order.Parent != 0 && Find(order.Parent) is not { IsAlive: true })
            {
                // An add-on whose master is gone: refunded if it was paid, and dropped.
                if (order.Paid)
                    RefundDelivery(player, order);
                orders.RemoveAt(i);
                continue;
            }

            if (!order.Paid)
            {
                if (player.Money < order.Price)
                {
                    i++;
                    continue;
                }

                player.Money -= order.Price;
                CountSpending(player.Id, Spending.Buildings, order.Price); // SimWorld.Statistics
                order.Paid = true;
            }

            if (order.Time > 0 || inFlight + order.Transporters > MaxDeliveryTransporters)
            {
                i++;
                continue;
            }

            orders.RemoveAt(i);
            var launched = LaunchDelivery(player.Id, order);
            if (launched == 0)
                RefundDelivery(player, order);
            inFlight += launched;
        }
    }

    /// <summary>The player's building transporters still alive in deliveries.</summary>
    private int TransportersInFlight(int owner)
    {
        var count = 0;
        foreach (var flight in _deliveryFlights)
        {
            if (flight.Owner != owner)
                continue;
            count += (Find(flight.LeaderId)?.IsAlive == true ? 1 : 0) + (Find(flight.EscortA)?.IsAlive == true ? 1 : 0) +
                     (Find(flight.EscortB)?.IsAlive == true ? 1 : 0);
        }

        return count;
    }

    /// <summary>
    /// Starts a delivery: the building on its site as a hanging hull and its transporters above it. Returns the
    /// transporters sent, 0 when the site is blocked (the queue then refunds the order).
    /// </summary>
    private int LaunchDelivery(int owner, DeliveryOrder order)
    {
        var stats = Resolve(order.Blueprint);
        if (stats.Structure is not { DeliveredBy: { } carrierType })
            return 0;
        // The site check of the kind (0x555A50): an add-on's next to its master (0x41E4C0), a fence post's cell (0x43FC90),
        // the builders' one for the rest (0x428600).
        var footprint = FootprintOf(stats, (order.X, order.Y), order.Heading);
        var problem = order.Parent != 0
            ? Find(order.Parent) is { IsAlive: true } master ? AddOnSiteProblem(master, stats, footprint, order.Heading, (order.X, order.Y)) : "not a building"
            : stats.Works == WorksKind.LaserWall
                ? FenceCellOpen(order.X, order.Y) ? null : "site blocked"
                : SiteProblem(stats, footprint, order.Heading, (order.X, order.Y));
        if (problem != null)
        {
            Reject(owner, problem);
            return 0;
        }

        var carrier = Resolve(carrierType);
        // The flight starts above the anchor vertex; the building comes down to its foundation, the level its ground will
        // get (0x41A4F0: 0x6AE180 over the site, the anchor vertex where it refuses one; SimWorld.SiteGround).
        var ground = GroundHeight(order.X, order.Y);
        var foundation = SiteGroundLevel(stats, footprint, (order.X, order.Y), order.Heading) ?? ground;
        var building = SpawnStructure(order.Blueprint, owner, (order.X, order.Y), order.Heading, stats, footprint);
        building.UnderConstruction = true;
        building.BuildProgress = Fix.Zero;
        building.Hp = System.Math.Min(DeliveryHullHp, building.MaxHp);
        building.InDelivery = true;
        if (Heights != null)
            building.GroundLevel = foundation;
        _events.Add(new ConstructionStarted(Tick, building.Id));

        var flight = new DeliveryFlight
        {
            Owner = owner, BuildingId = building.Id, Phase = DeliveryPhase.Descent, Foundation = foundation,
            Height = System.Math.Min(ground + DeliveryStartHeight, DeliveryCeiling), Target = foundation + DeliveryHangDepth,
            Speed = System.Math.Max(carrier.VehicleSpeed, 1), Parent = order.Parent, Previous = order.Previous, Next = order.Next,
        };
        flight.LeaderId = SpawnTransporter(carrierType, owner, building, carrier, DeliveryRole.Leader);
        if (order.Transporters > 1)
        {
            flight.EscortA = SpawnTransporter(carrierType, owner, building, carrier, DeliveryRole.Escort);
            flight.EscortB = SpawnTransporter(carrierType, owner, building, carrier, DeliveryRole.Escort);
        }

        _deliveryFlights.Add(flight);
        return order.Transporters > 1 ? 3 : 1;
    }

    private int SpawnTransporter(string type, int owner, Unit building, UnitStats stats, DeliveryRole role)
    {
        var transporter = SpawnUnit(type, owner, building.Position, building.Heading, stats);
        transporter.DeliveryRole = role;
        return transporter.Id;
    }

    // ---------------------------------------------------------------- flights

    /// <summary>The deliveries under way, after the weapons (a building shot down this tick is caught before removal).</summary>
    private void UpdateDeliveryFlights()
    {
        for (var i = 0; i < _deliveryFlights.Count; i++)
        {
            var flight = _deliveryFlights[i];
            UpdateDeliveryFlight(flight);
            if (flight.BuildingId == 0 && flight.LeaderId == 0)
                _deliveryFlights.RemoveAt(i--);
        }
    }

    private void UpdateDeliveryFlight(DeliveryFlight flight)
    {
        var lost = DropLostTransporters(flight);
        var building = Find(flight.BuildingId);
        if (building == null)
            flight.BuildingId = 0;
        else if (!building.IsAlive && building.InDelivery)
        {
            // Shot down while it hangs well above the ground, it falls; low down, or hit again while it falls, it dies on
            // the spot (0x422480: only the hanging hull, kind 35, is turned into a falling one). So a fall gives its
            // shooters one kill, not one for every hit on the way down.
            if (!flight.Falling && flight.BuildingHeight > flight.Foundation + DeliverySafeDrop)
            {
                building.Hp = 1;
                StartFall(flight);
            }
            else
            {
                flight.BuildingId = 0;
                flight.Falling = false;
            }

            lost = true;
        }

        switch (flight.Phase)
        {
            case DeliveryPhase.Descent when lost || flight.BuildingId == 0 || flight.LeaderId == 0 ||
                                            (flight.Parent != 0 && Find(flight.Parent) is not { IsAlive: true }):
                // A transporter, the building or an add-on's master lost on the way down: the building drops, the
                // transporters climb away.
                if (flight.BuildingId != 0 && !flight.Falling)
                    StartFall(flight);
                StartAscent(flight);
                break;
            case DeliveryPhase.Descent:
                if (flight.Height - flight.Speed > flight.Target)
                    flight.Height -= flight.Speed;
                else
                {
                    flight.Height = flight.Target;
                    flight.Phase = DeliveryPhase.Touchdown;
                }

                if (Find(flight.BuildingId) is { } hanging)
                    SweepAircraft(flight, hanging, flight.Speed, lowered: true); // the building moved (0x41B270)
                break;
            case DeliveryPhase.Touchdown:
                if (Find(flight.BuildingId) is { IsAlive: true } down)
                    FinishDelivery(down, flight);
                flight.BuildingId = 0;
                StartAscent(flight);
                break;
            case DeliveryPhase.Ascent when flight.LeaderId != 0:
                if (flight.Height + flight.Speed >= flight.Target)
                {
                    flight.Height = flight.Target;
                    RemoveTransporters(flight);
                }
                else
                {
                    flight.Height += flight.Speed;
                }

                break;
        }

        if (flight.Falling)
            Fall(flight);
    }

    /// <summary>
    /// Takes destroyed transporters off the delivery; the first escort left takes the lead (0x554D60). True when one was
    /// lost this tick.
    /// </summary>
    private bool DropLostTransporters(DeliveryFlight flight)
    {
        var lost = false;
        if (flight.EscortA != 0 && Find(flight.EscortA) is not { IsAlive: true })
        {
            flight.EscortA = 0;
            lost = true;
        }

        if (flight.EscortB != 0 && Find(flight.EscortB) is not { IsAlive: true })
        {
            flight.EscortB = 0;
            lost = true;
        }

        if (flight.LeaderId != 0 && Find(flight.LeaderId) is not { IsAlive: true })
        {
            lost = true;
            flight.LeaderId = flight.EscortA != 0 ? flight.EscortA : flight.EscortB;
            if (flight.LeaderId == flight.EscortA)
                flight.EscortA = 0;
            else
                flight.EscortB = 0;
            if (Find(flight.LeaderId) is { } leader)
                leader.DeliveryRole = DeliveryRole.Leader;
        }

        return lost;
    }

    /// <summary>The transporters climb 4096 more (at most to the ceiling) at twice their speed (0x5543B0).</summary>
    private void StartAscent(DeliveryFlight flight)
    {
        flight.Phase = DeliveryPhase.Ascent;
        flight.Target = System.Math.Min(flight.Height + DeliveryStartHeight, DeliveryCeiling);
        flight.Speed = 2 * System.Math.Max(Find(flight.LeaderId)?.Stats.VehicleSpeed ?? 1, 1);
    }

    /// <summary>At the top the transporters vanish: no wreck, no loss.</summary>
    private void RemoveTransporters(DeliveryFlight flight)
    {
        Vanish(flight.EscortA);
        Vanish(flight.EscortB);
        Vanish(flight.LeaderId);
        flight.LeaderId = flight.EscortA = flight.EscortB = 0;

        void Vanish(int id)
        {
            if (Find(id) is { IsAlive: true } transporter)
            {
                transporter.Sold = true;
                transporter.Hp = 0;
            }
        }
    }

    private void StartFall(DeliveryFlight flight)
    {
        flight.FallHeight = flight.BuildingHeight;
        flight.FallStep = 0;
        flight.Falling = true;
    }

    /// <summary>
    /// A step of the fall: 7 more each tick; on the ground the building is destroyed (0x428430). The sweep is handed the
    /// next step's drop, as the original's (it counts the step up before it calls Footprint_Kill); on the ground the
    /// building is below the bands and sweeps nothing.
    /// </summary>
    private void Fall(DeliveryFlight flight)
    {
        var drop = DeliveryFallAcceleration * flight.FallStep;
        if (flight.FallHeight - drop > flight.Foundation)
        {
            flight.FallHeight -= drop;
            flight.FallStep++;
            if (Find(flight.BuildingId) is { } falling)
                SweepAircraft(flight, falling, DeliveryFallAcceleration * flight.FallStep, lowered: false);
            return;
        }

        flight.FallHeight = flight.Foundation;
        flight.Falling = false;
        if (Find(flight.BuildingId) is { } building)
            building.Hp = 0; // destroyed on the ground (its shooter was credited when it was hit)
        flight.BuildingId = 0;
    }

    /// <summary>
    /// Footprint_Kill (0x41AEF0), on each step of the descent and of the fall while the building's base is 1 to 16 bands above
    /// the ground it comes down to (bands 64 high): over each of its cells the aircraft in the bands its body takes (from its
    /// base up to <see cref="StructureStats.BodyHeight"/>, at most band 14) and in those it fell past this tick are destroyed
    /// (32,767 damage, nobody credited); while it is lowered, the aircraft below it are sent to the cell 5 east of theirs if
    /// they are idle or heading for one of its cells. 15 or 16 bands up, a lowered building only sends them away. The
    /// original takes each cell's own height (the mesh's box tops); the port takes the tallest box for every cell.
    /// </summary>
    private void SweepAircraft(DeliveryFlight flight, Unit building, int drop, bool lowered)
    {
        var level = (flight.BuildingHeight - flight.Foundation) / DeliveryBandHeight;
        if (level <= 0 || level > 16 || _aircraft.Count == 0)
            return;
        int reach;
        if (level < AirBandCount)
            reach = lowered ? 1 : System.Math.Min(System.Math.Max(drop / DeliveryBandHeight, 1), level + 1);
        else if (lowered)
            (level, reach) = (AirBandCount - 1, 0);
        else
            return;

        var body = System.Math.Min((building.Stats.Structure?.BodyHeight ?? 0) / DeliveryBandHeight, AirBandCount - 1 - level);
        int top = level + body, bottom = level - reach + 1;
        var footprint = building.Footprint;
        for (var i = 0; i < footprint.Count; i++)
        {
            var cell = footprint[i];
            foreach (var aircraft in _aircraft)
            {
                if (!aircraft.IsAlive || BandOver(aircraft, cell) is not { } band)
                    continue;
                if (band >= bottom && band <= top)
                {
                    aircraft.LastAttackerId = 0;
                    aircraft.Hp = 0;
                }
                else if (lowered && band < bottom && (aircraft.Order == UnitOrder.Idle || HeadsInto(aircraft, footprint)))
                {
                    aircraft.AttackOrderTargetId = 0;
                    aircraft.Order = UnitOrder.Move;
                    PlanPath(aircraft, CutToAirspace((cell.X + (InAirspace(cell.X + 5, cell.Y) ? 5 : -5), cell.Y))); // west where 5 east lies in the outer margin (SimWorld.Border); cut to the map's cells where that lies off it
                }
            }
        }
    }

    /// <summary>The band an aircraft flies in over a cell (stepping: the one it holds there), or null when it is not over it.</summary>
    private static int? BandOver(Unit aircraft, (int X, int Y) cell)
    {
        if (aircraft.StepActive)
            return aircraft.StepTo == cell ? aircraft.AirBand : aircraft.StepFrom == cell ? aircraft.AirBandFrom : null;
        return aircraft.Position.Cell == cell ? aircraft.AirBand : null;
    }

    private static bool HeadsInto(Unit aircraft, IReadOnlyList<(int X, int Y)> footprint)
    {
        if (aircraft.Path.Count == 0)
            return false;
        var goal = aircraft.Path[^1];
        for (var i = 0; i < footprint.Count; i++)
        {
            if (footprint[i] == goal)
                return true;
        }

        return false;
    }

    /// <summary>Bit 15 over the cells of the buildings coming down or falling (with the air bands, SimWorld.Air).</summary>
    private void MarkDeliveryBands()
    {
        foreach (var flight in _deliveryFlights)
        {
            if (flight.BuildingId == 0 || (flight.Phase != DeliveryPhase.Descent && !flight.Falling) || Find(flight.BuildingId) is not { } building)
                continue;
            var footprint = building.Footprint;
            for (var i = 0; i < footprint.Count; i++)
                MarkBandBits(DeliveryBandBit, footprint[i].X, footprint[i].Y);
        }
    }

    /// <summary>
    /// The building touched down: finished as it is, its hit points scaled from the hull's (0x41AD80); an add-on joins its
    /// master, a fence post links up with its neighbours (0x555100 state 2, 0x42D920).
    /// </summary>
    private void FinishDelivery(Unit building, DeliveryFlight flight)
    {
        building.InDelivery = false;
        building.UnderConstruction = false;
        // Put down complete: the ground under it levelled at once (0x41AD80 → 0x418310 → 0x418D50; SimWorld.SiteGround).
        LandBuildingGround(building);
        building.BuildProgress = Fix.FromInt(System.Math.Max(building.Stats.BuildTicks, 1));
        building.Hp = (int)System.Math.Clamp((long)building.MaxHp * building.Hp / DeliveryHullHp, 1, building.MaxHp);
        if (flight.Parent != 0 && Find(flight.Parent) is { IsAlive: true } master)
            building.AddOnOf = master.Id;
        if (building.Stats.Works == WorksKind.LaserWall)
        {
            LinkDeliveredPost(building, flight.Previous); // SimWorld.Works
            LinkDeliveredPost(building, flight.Next);
        }

        _events.Add(new ConstructionCompleted(Tick, building.Id));
    }

    // ---------------------------------------------------------------- state

    /// <summary>The queues and deliveries; 0 while no player ordered an LC building (other games hash as before).</summary>
    private long DeliveryHash()
    {
        long hash = 0;
        foreach (var player in _players.Values.OrderBy(p => p.Id))
        {
            if (player.DeliveryOrders.Count == 0)
                continue;
            hash = hash * 31 + player.Id;
            hash = hash * 31 + player.DeliveryClock;
            foreach (var order in player.DeliveryOrders)
            {
                hash = hash * 31 + StableHash(order.Blueprint);
                hash = hash * 31 + order.X;
                hash = hash * 31 + order.Y;
                hash = hash * 31 + order.Heading;
                hash = hash * 31 + order.Price;
                hash = hash * 31 + order.Time;
                hash = hash * 31 + (order.Paid ? 1 : 0);
                hash = hash * 31 + order.Transporters;
                hash = hash * 31 + order.Parent;
                hash = hash * 31 + order.Previous.X * 256 + order.Previous.Y;
                hash = hash * 31 + order.Next.X * 256 + order.Next.Y;
            }
        }

        foreach (var flight in _deliveryFlights)
        {
            hash = hash * 31 + flight.Owner;
            hash = hash * 31 + flight.BuildingId;
            hash = hash * 31 + flight.LeaderId;
            hash = hash * 31 + flight.EscortA;
            hash = hash * 31 + flight.EscortB;
            hash = hash * 31 + (int)flight.Phase;
            hash = hash * 31 + flight.Height;
            hash = hash * 31 + flight.Target;
            hash = hash * 31 + flight.Speed;
            hash = hash * 31 + flight.Foundation;
            hash = hash * 31 + (flight.Falling ? 1 : 0);
            hash = hash * 31 + flight.FallHeight;
            hash = hash * 31 + flight.FallStep;
            hash = hash * 31 + flight.Parent;
            hash = hash * 31 + flight.Previous.X * 256 + flight.Previous.Y;
            hash = hash * 31 + flight.Next.X * 256 + flight.Next.Y;
        }

        return hash;
    }

    /// <summary>
    /// A player's waiting orders for a world snapshot: "blueprint|x|y|heading|price|time|paid|transporters|parent|previous
    /// x|y|next x|y"; null: none.
    /// </summary>
    private static List<string>? CaptureDeliveryOrders(PlayerState player) =>
        player.DeliveryOrders.Count == 0
            ? null
            : player.DeliveryOrders.Select(o => $"{o.Blueprint}|{o.X}|{o.Y}|{o.Heading}|{o.Price}|{o.Time}|{(o.Paid ? 1 : 0)}|{o.Transporters}|" +
                                                $"{o.Parent}|{o.Previous.X}|{o.Previous.Y}|{o.Next.X}|{o.Next.Y}").ToList();

    private static void RestoreDeliveryOrders(PlayerState player, PlayerSnapshot saved)
    {
        player.DeliveryOrders.Clear();
        player.DeliveryClock = saved.DeliveryClock;
        foreach (var entry in saved.Deliveries ?? [])
        {
            if (entry.Split('|') is not [var blueprint, var x, var y, var heading, var price, var time, var paid, var transporters, var parent,
                    var previousX, var previousY, var nextX, var nextY])
                continue;
            player.DeliveryOrders.Add(new DeliveryOrder
            {
                Blueprint = blueprint, X = int.Parse(x), Y = int.Parse(y), Heading = int.Parse(heading), Price = int.Parse(price),
                Time = int.Parse(time), Paid = paid == "1", Transporters = int.Parse(transporters), Parent = int.Parse(parent),
                Previous = (int.Parse(previousX), int.Parse(previousY)), Next = (int.Parse(nextX), int.Parse(nextY)),
            });
        }
    }

    /// <summary>The deliveries under way for a world snapshot; null: none.</summary>
    private List<int[]>? CaptureDeliveryFlights() =>
        _deliveryFlights.Count == 0
            ? null
            : _deliveryFlights.Select(f => new[]
            {
                f.Owner, f.BuildingId, f.LeaderId, f.EscortA, f.EscortB, (int)f.Phase, f.Height, f.Target, f.Speed, f.Foundation,
                f.Falling ? 1 : 0, f.FallHeight, f.FallStep, f.Parent, f.Previous.X, f.Previous.Y, f.Next.X, f.Next.Y,
            }).ToList();

    /// <summary>Restores the deliveries under way (after the entities) and marks their building and transporters.</summary>
    private void RestoreDeliveryFlights(WorldSnapshot snapshot)
    {
        _deliveryFlights.Clear();
        foreach (var entry in snapshot.Deliveries ?? [])
        {
            if (entry is not [var owner, var building, var leader, var escortA, var escortB, var phase, var height, var target, var speed,
                    var foundation, var falling, var fallHeight, var fallStep, var parent, var previousX, var previousY, var nextX, var nextY])
                continue;
            var flight = new DeliveryFlight
            {
                Owner = owner, BuildingId = building, LeaderId = leader, EscortA = escortA, EscortB = escortB, Phase = (DeliveryPhase)phase,
                Height = height, Target = target, Speed = speed, Foundation = foundation, Falling = falling != 0, FallHeight = fallHeight,
                FallStep = fallStep, Parent = parent, Previous = (previousX, previousY), Next = (nextX, nextY),
            };
            // The hull stays in delivery until it is finished, on the tick after it touched down (FinishDelivery).
            if (Find(building) is { } hull && (flight.Phase is DeliveryPhase.Descent or DeliveryPhase.Touchdown || flight.Falling))
                hull.InDelivery = true;
            Mark(leader, DeliveryRole.Leader);
            Mark(escortA, DeliveryRole.Escort);
            Mark(escortB, DeliveryRole.Escort);
            _deliveryFlights.Add(flight);
        }

        void Mark(int id, DeliveryRole role)
        {
            if (Find(id) is { } transporter)
                transporter.DeliveryRole = role;
        }
    }
}
