using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.World;

namespace Earth2150.UI;

/// <summary>
/// The buildings the player's builders are still to start, planned on the ground: the one a builder heads for, whose site
/// goes up only when it gets there (Unit.PlannedBuild, SimWorld.PlannedSites), and the ones in its order list (Shift,
/// SimWorld.Behaviour) (docs/roadmap/interface.md, "Building placement"): the same plan as the building being placed
/// (World.PlacementMarks.AddPlan), the verdict symbol on every footprint cell, the pads and the facing arrow.
/// Earth2150.exe keeps the orders of units in a list of 48-byte entries (0x53EA40, items of 108 bytes read from the unit's
/// orders, 0x540AC0) and paints a building order (kind 0) with the placement's painter (0x5432C0 → 0x53CA20); whether the order
/// a builder is carrying out is among them was not read [H] (port: it is shown until its site goes up). A building
/// another builder of the same order has placed already is a construction site and shows itself, one that stands finished
/// needs no plan (SimWorld.BuildingFor). The
/// verdict is read again every <see cref="RecheckTicks"/> ticks, as units, buildings and power change; the list itself every
/// tick. Port: the original shows the order lists of the units selected while its "CommandSelection" display (F10, command
/// 0x93; F11 0x94 switches its wider form) is on, as it is at first (both set in the constructor, 0x5381F0); the port shows
/// the planned buildings of all the player's builders, always. Surface only. Presentation only.
/// </summary>
public sealed class PlannedBuildings
{
    /// <summary>Ticks after which the plans' verdicts are read again.</summary>
    public const int RecheckTicks = 10;

    private sealed class Plan
    {
        public required string Blueprint { get; init; }
        public required int X { get; init; }
        public required int Y { get; init; }
        public required int Heading { get; init; }
        public required UnitStats Stats { get; init; }
        public required List<(int X, int Y)> Footprint { get; init; }
        /// <summary>An LC add-on's master building (0 = none): it draws its power through it.</summary>
        public int Parent { get; init; }
        /// <summary>An LC building on its way down: its place was checked and taken at the launch, so no site check now.</summary>
        public bool InFlight { get; init; }
        public bool Seen { get; set; }
    }

    private readonly SimWorld _world;
    private readonly Func<PlacementMarks?> _marks;
    private readonly Func<SiteKnowledge?> _known;
    private readonly List<Plan> _plans = [];
    private readonly List<(int X, int Y, byte Mark)> _next = [], _shown = [];
    private int _tick = -1, _checkTick;

    /// <summary>Plans judged by what the player knows of the map (<paramref name="known"/>, GameHud.KnownSites; null from it: the map as it is).</summary>
    public PlannedBuildings(SimWorld world, Func<PlacementMarks?> marks, Func<SiteKnowledge?> known)
    {
        _world = world;
        _known = known;
        _marks = marks;
    }

    /// <summary>Buildings planned now (QA).</summary>
    public int Count => _plans.Count;

    /// <summary>The marks on the ground: cell and mark (World.PlacementMarks.Mark) (QA).</summary>
    public IReadOnlyList<(int X, int Y, byte Mark)> Marks => _shown;

    /// <summary>
    /// Shows the planned buildings of <paramref name="player"/>'s builders, or takes them off while <paramref name="shown"/> is
    /// false (the tunnels shown). Looks at the order lists once per tick.
    /// </summary>
    public void Update(int player, bool shown)
    {
        if (_marks() is not { } marks)
            return;
        if (!shown)
        {
            if (_shown.Count > 0)
                marks.ClearPlanned();
            _shown.Clear();
            // The plans are kept (the next Collect reconciles them through Seen): going back to the surface allocates none again.
            _tick = -1;
            _checkTick = -RecheckTicks; // the marks are cleared, so the first update after is a full one
            return;
        }

        var tick = _world.Tick;
        if (tick == _tick)
            return;
        _tick = tick;
        if (!Collect(player) && tick - _checkTick < RecheckTicks)
            return;
        _checkTick = tick;

        var known = _known();
        _next.Clear();
        for (var i = 0; i < _plans.Count; i++)
        {
            var plan = _plans[i];
            var anchor = (plan.X, plan.Y);
            // An LC add-on on order: the building rules for its site (the add-on check would count its own pending cells as taken,
            // SimWorld.AddOnSiteProblem) and its power through its master, as the placement plan of an add-on shows it.
            var problem = plan.InFlight ? null
                : plan.Parent != 0 && _world.Find(plan.Parent) is not { IsAlive: true } ? "not a building"
                : _world.SiteProblem(plan.Stats, plan.Footprint, plan.Heading, anchor, known);
            var power = plan.Parent != 0 ? SitePower.Ok : _world.PlacementPower(player, FixVec2.CellCenter(plan.X, plan.Y), plan.Stats);
            PlacementMarks.AddPlan(_world, plan.Stats, plan.Footprint, anchor, plan.Heading, PlacementMarks.VerdictFrame(problem == null, power),
                problem, _next, known, checkCells: !plan.InFlight);
        }

        if (_next.Count == _shown.Count)
        {
            var same = true;
            for (var i = 0; i < _next.Count && same; i++)
                same = _next[i] == _shown[i];
            if (same)
                return;
        }

        marks.ClearPlanned();
        foreach (var (x, y, mark) in _next)
            marks.SetPlanned(x, y, mark);
        _shown.Clear();
        _shown.AddRange(_next);
    }

    /// <summary>
    /// Brings the plans in line with the builders' order lists (in the order of the units and their lists); returns whether
    /// a plan came or went. Allocates only for a plan that is new.
    /// </summary>
    private bool Collect(int player)
    {
        foreach (var plan in _plans)
            plan.Seen = false;
        var changed = false;
        var units = _world.Units;
        for (var u = 0; u < units.Count; u++)
        {
            var unit = units[u];
            if (!unit.IsAlive || unit.Owner != player || !unit.Stats.CanBuild)
                continue;
            // The building it heads for now (its site goes up when it gets there, SimWorld.PlannedSites), then its order list.
            if (SimWorld.LivePlanOf(unit) is { } plan)
                changed |= See(plan.Blueprint, plan.X, plan.Y, plan.Heading);
            var orders = unit.Behaviour.QueuedOrders;
            for (var o = 0; o < orders.Count; o++)
            {
                if (orders[o] is BuildCommand build && _world.BuildingFor(build) == null)
                    changed |= See(build.Blueprint, build.X, build.Y, FootprintShape.Quarter(build.Heading));
            }
        }

        // LC's buildings waiting in the player's delivery queue (SimWorld.LcDelivery), add-ons included: the original shows them
        // on the ground the same way (a screenshot of its LC interface: solar cells on order around their plant, H: the code that
        // draws them was not traced). Laser fence posts are left out (their line has its own tool). One on its way down is no
        // longer in the queue: it shows as the building under its transporters.
        var deliveries = _world.Player(player).Deliveries;
        for (var d = 0; d < deliveries.Count; d++)
        {
            var order = deliveries[d];
            if (_world.StatsResolver?.Invoke(order.Blueprint) is { Works: WorksKind.LaserWall })
                continue;
            changed |= See(order.Blueprint, order.X, order.Y, FootprintShape.Quarter(order.Heading), order.Parent);
        }

        // And while it hangs under its transporters and comes down, until it touches down (no longer in delivery): its place
        // stays marked, with the verdict it had at the launch (fine, or its power) [port: whether the original marks the place of a
        // building on its way down was not traced]. A building that falls (its delivery broke off) has no place any more.
        var flights = _world.DeliveryFlights;
        for (var f = 0; f < flights.Count; f++)
        {
            var flight = flights[f];
            if (flight.Owner != player || flight.Falling || _world.Find(flight.BuildingId) is not { IsAlive: true, InDelivery: true } hull ||
                hull.Stats.Works == WorksKind.LaserWall)
                continue;
            var (hx, hy) = hull.Position.Cell;
            changed |= See(hull.TypeId, hx, hy, FootprintShape.Quarter(hull.Heading), flight.Parent, inFlight: true);
        }

        for (var i = _plans.Count - 1; i >= 0; i--)
        {
            if (_plans[i].Seen)
                continue;
            _plans.RemoveAt(i);
            changed = true;
        }

        return changed;
    }

    /// <summary>Marks the order's plan as seen, adding it when it is new (several builders share one order); returns whether it is new.</summary>
    private bool See(string blueprint, int x, int y, int heading, int parent = 0, bool inFlight = false)
    {
        for (var i = 0; i < _plans.Count; i++)
        {
            var plan = _plans[i];
            // In flight or not is part of the identity: an order that leaves the queue for its flight gets a plan without a site check.
            if (plan.X == x && plan.Y == y && plan.Heading == heading && plan.InFlight == inFlight &&
                string.Equals(plan.Blueprint, blueprint, StringComparison.Ordinal))
            {
                plan.Seen = true;
                return false;
            }
        }

        if (_world.StatsResolver?.Invoke(blueprint) is not { Structure: not null } stats)
            return false;
        _plans.Add(new Plan
        {
            Blueprint = blueprint, X = x, Y = y, Heading = heading, Stats = stats,
            Footprint = SimWorld.FootprintOf(stats, (x, y), heading), Parent = parent, InFlight = inFlight, Seen = true,
        });
        return true;
    }
}
