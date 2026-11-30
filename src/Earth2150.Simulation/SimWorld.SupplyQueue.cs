using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Ammunition supply as the original runs it (issue #6, stage 5; Earth2150.exe and units\Supplier.eco, see docs/formats/PAR.md
/// "Supply in the engine"):
/// <list type="bullet">
/// <item>Requests: a unit short of rounds asks the best supply centre of its owner (0x4CE6F0: switched-on ones and ones with
/// transporters first, then by distance and queue length). The player's units ask from their script when a weapon is down to half
/// its rounds and when told to ("Munition anfordern"), towers likewise (SendSupplyRequest, 0x4B62E0, 0x42FBC0); the engine asks
/// for any unit when a weapon ran dry and for a minelayer without mines (0x4B5870, 0x5323B0). A unit asks once; aircraft never.</item>
/// <item>The centre, while switched on, looks at its queue every 40 ticks (0x425DB0): it drops what is no longer wanted, takes its
/// nearest transporter with nothing on board, and calls it in when the oldest request has waited out its delay (0x433130; the
/// engine's by the centre's "Reaktion" setting) or the queue fills a transporter; then it pauses 100 ticks. Without a free
/// transporter, or with nothing a transporter could take and the owner pay for, it looks again in 80; a centre without any
/// transporter hands its queue to one that has.</item>
/// <item>The transporter flies to the centre's LN pad, goes down over it (as aircraft rearming do, SimWorld.Rearm), waits 40 ticks
/// (more while the centre is switched off) and loads: what the last load did not hand over is refunded and asked for again, then
/// it takes the queue in order, each request what its unit is short of, skipping what no longer fits and stopping when the money
/// runs out; the owner pays at once (0x431D10). It hands the rounds over unit by unit and waits at the centre's rally point.
/// [port] The rounds that "fit" are counted one capacity unit a round: the original weighs a weapon's missing rounds by a missile
/// field (+0x5C) that was not read.</item>
/// </list>
/// Nothing reloads by standing near a supply centre: the port's old 3-cell rule is gone.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks between a centre's looks at its queue, the wait without a transporter or money, and the pause after a call.</summary>
    private const int SupplyCentreBeat = 40, SupplyCentreRetry = 80, SupplyCentrePause = 100;
    /// <summary>Ticks a transporter waits over the pad before it loads (states 54-57 of 0x54CE00).</summary>
    private const int SupplyLoadTicks = 40;
    /// <summary>The rally point lies this many cells from the pad along the centre's heading (0x433AD0).</summary>
    private const int SupplyAssemblyCells = 4;

    // Units with a request or rounds on the way, rebuilt with each look (a unit asks once).
    private readonly HashSet<int> _supplyAsked = [];

    // ---------------------------------------------------------------- requests

    /// <summary>Every <see cref="SupportScanInterval"/> ticks: units short of rounds that have not asked yet ask their best centre.</summary>
    private void RegisterSupplyRequests()
    {
        _supplyAsked.Clear();
        // Only what is the owner's own counts: a unit given away or captured since it asked is not served by its old owner's centre
        // (LoadFromQueue) and must be free to ask its new owner, also while that centre is switched off and does not look at its queue.
        // Likewise a unit that changed layer since it asked: it asks a centre where it is now.
        foreach (var unit in _units)
        {
            foreach (var request in unit.SupplyQueue)
            {
                if (Find(request.UnitId) is { } asking && asking.Owner == unit.Owner && asking.Layer == unit.Layer)
                    _supplyAsked.Add(request.UnitId);
            }

            foreach (var delivery in unit.SupplyDeliveries)
            {
                if (Find(delivery.UnitId) is { } waiting && waiting.Owner == unit.Owner)
                    _supplyAsked.Add(delivery.UnitId);
            }
        }

        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.UnderConstruction || unit.Owner == NeutralOwner || unit.IsAircraft || unit.Stats.Supply != null ||
                _supplyAsked.Contains(unit.Id) || !NeedsAmmo(unit))
                continue;
            bool engine;
            if (unit.SupplyRequested || (WantsSupply(unit) && AsksByScript(unit)))
                engine = false;
            else if (HasDryWeapon(unit))
                engine = true;
            else
                continue;
            if (BestSupplyCentre(unit) is not { } centre)
                continue;
            centre.SupplyQueue.Add(new SupplyRequest(unit.Id, engine, Tick));
            _supplyAsked.Add(unit.Id);
        }
    }

    /// <summary>Presentation: the unit's request waits in a centre's queue or its rounds are on board a transporter (as of the last look).</summary>
    public bool AwaitsSupply(Unit unit) => _supplyAsked.Contains(unit.Id);

    /// <summary>
    /// Whether the unit's script asks for supply at half its rounds (SendSupplyRequest in OnCannonLowAmmo): the player's combat units
    /// (units\Tank.eco, AdvancedTank.eco) and towers; the computer players' units do not (units\Ai\Tank.eco).
    /// </summary>
    private bool AsksByScript(Unit unit) =>
        unit.IsStructure || (HasCombatScript(unit) && ScriptOf(unit) != UnitScript.Computer);

    /// <summary>
    /// An ammunition weapon ran dry (fewer rounds than a salvo: the original counts that as out of ammunition, 0x450BD1),
    /// or a minelayer has no mines left: the engine asks (0x4B5870, 0x5323B0).
    /// </summary>
    private static bool HasDryWeapon(Unit unit)
    {
        foreach (var weapon in unit.Weapons)
        {
            if (weapon.Stats.NeedsSupply && LacksSalvo(weapon))
                return true;
        }

        return unit.Stats.Sapper != null && unit.Mines == 0;
    }

    /// <summary>
    /// The supply centre a request goes to (0x4CE6F0 [H]): own finished centres, switched-on ones first, then ones with transporters,
    /// then the cheapest by distance (5 a cell up to 16 cells, 10 to 36, 15 to 100, 25 beyond) plus the requests waiting there.
    /// </summary>
    private Unit? BestSupplyCentre(Unit unit)
    {
        Unit? best = null;
        var bestWorking = false;
        var bestManned = false;
        var bestCost = long.MaxValue;
        foreach (var centre in _units)
        {
            if (centre.Owner != unit.Owner || !IsSupplyCenterFor(centre, unit.Owner) || centre.Layer != unit.Layer)
                continue;
            var working = centre.HasPower;
            var manned = HasTransporters(centre);
            var d = CellDistance(centre.Position.Cell, unit.Position.Cell);
            long cost = 5L * System.Math.Min(d, 16) + 10L * System.Math.Clamp(d - 16, 0, 20) + 15L * System.Math.Clamp(d - 36, 0, 64) +
                        25L * System.Math.Max(d - 100, 0) + centre.SupplyQueue.Count;
            if (best == null || (working && !bestWorking) || (working == bestWorking && manned && !bestManned) ||
                (working == bestWorking && manned == bestManned && cost < bestCost))
            {
                best = centre;
                bestWorking = working;
                bestManned = manned;
                bestCost = cost;
            }
        }

        return best;
    }

    private bool HasTransporters(Unit centre)
    {
        foreach (var unit in _units)
        {
            if (unit.IsAlive && unit.Stats.Supply != null && unit.SupplyCenterId == centre.Id && unit.Owner == centre.Owner)
                return true;
        }

        return false;
    }

    /// <summary>
    /// The rounds a unit is short of and what they cost its owner now. [port] A missing round takes one unit of a transporter's
    /// capacity: the original weighs a weapon's missing rounds by a missile field (+0x5C, not read; PAR.md "Loading").
    /// </summary>
    private (int Rounds, int Cost) AmmoNeed(Unit unit)
    {
        // The price in long: a round priced at UnresearchedRoundCost times the rounds missing overflows an int; it is clamped, so it stays out of reach.
        int rounds = 0;
        long cost = 0;
        foreach (var weapon in unit.Weapons)
        {
            if (!weapon.Stats.NeedsSupply || weapon.Ammo >= weapon.Stats.MagazineSize)
                continue;
            var missing = weapon.Stats.MagazineSize - weapon.Ammo;
            rounds += missing;
            cost += (long)missing * RoundCost(unit.Owner, weapon.Stats);
        }

        if (unit.Stats.Sapper is { } sapper && MissingMines(unit) is var mines and > 0)
        {
            rounds += mines;
            cost += (long)mines * sapper.Mine.Cost;
        }

        return (rounds, (int)System.Math.Min(cost, int.MaxValue));
    }

    // ---------------------------------------------------------------- the centres

    /// <summary>Each tick: every switched-on supply centre's look at its queue (0x425DB0).</summary>
    private void UpdateSupplyCentres()
    {
        foreach (var centre in _units)
        {
            if (centre.Stats.Structure?.Role != StructureRole.SupplyCenter || !centre.IsAlive || centre.UnderConstruction || !centre.HasPower)
                continue;
            if (centre.SupplyClock > 0)
            {
                centre.SupplyClock--;
                continue;
            }

            centre.SupplyClock = SupplyCentreBeat;
            for (var i = centre.SupplyQueue.Count - 1; i >= 0; i--)
            {
                if (Find(centre.SupplyQueue[i].UnitId) is not { IsAlive: true } asking || asking.Owner != centre.Owner || asking.Layer != centre.Layer || !NeedsAmmo(asking))
                    centre.SupplyQueue.RemoveAt(i); // dead requests go (0x432EA0)
            }

            if (centre.SupplyQueue.Count == 0)
                continue;
            if (FreeTransporter(centre) is not { } transporter)
            {
                if (!HasTransporters(centre))
                    HandQueueOver(centre);
                centre.SupplyClock = SupplyCentreRetry;
                continue;
            }

            var capacity = transporter.Stats.Supply!.Capacity; // FreeTransporter returns supply transporters only
            var money = Player(centre.Owner).Money + transporter.SupplyRefund; // the refund is credited at the loading, so it counts
            var fits = false;
            var demand = 0;
            foreach (var request in centre.SupplyQueue)
            {
                var (rounds, cost) = AmmoNeed(Find(request.UnitId)!); // alive: dead requests were dropped just above
                demand += rounds;
                fits |= rounds <= capacity && cost <= money;
            }

            if (!fits)
            {
                centre.SupplyClock = SupplyCentreRetry;
                continue;
            }

            var head = centre.SupplyQueue[0];
            if (head.Tick + SupplyDelay(centre, head) < Tick || demand >= capacity)
            {
                BeginLoadTrip(transporter, centre); // the script command MoveToSupplyCenterForLoading
                centre.SupplyClock = SupplyCentrePause;
            }
        }
    }

    /// <summary>The centre's nearest transporter with nothing on board and not already called in (0x432D30).</summary>
    private Unit? FreeTransporter(Unit centre)
    {
        Unit? best = null;
        var bestDistance = int.MaxValue;
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.Stats.Supply == null || unit.SupplyCenterId != centre.Id || unit.Owner != centre.Owner || unit.IsDisabled || unit.SupplyDeliveries.Count > 0 ||
                (unit.Order == UnitOrder.Supply && unit.SupplyPhase is SupplyPhase.ToCenter or SupplyPhase.Loading))
                continue;
            var d = CellDistance(unit.Position.Cell, centre.Position.Cell);
            if (d < bestDistance)
            {
                best = unit;
                bestDistance = d;
            }
        }

        return best;
    }

    /// <summary>A centre without transporters hands its queue to another own one that has some.</summary>
    private void HandQueueOver(Unit centre)
    {
        foreach (var other in _units)
        {
            if (other == centre || other.Owner != centre.Owner || !IsSupplyCenterFor(other, centre.Owner) || !HasTransporters(other))
                continue;
            other.SupplyQueue.AddRange(centre.SupplyQueue);
            centre.SupplyQueue.Clear();
            return;
        }
    }

    /// <summary>
    /// Ticks a request waits before it calls a transporter in (0x433130), by the distance d in cells from the centre: a script's or
    /// tower's 40 within 10 cells, else 100 + 80 × (d − 10) / 246; the engine's by the centre's setting: Quick 80, else
    /// 140 + 80 × (d − 10) / 246; Average 250, else 350 + 200 × …; Slow 350, else 450 + 300 × … (table 0x741130, first row).
    /// </summary>
    public int SupplyDelay(Unit centre, SupplyRequest request)
    {
        var d = Find(request.UnitId) is { } unit ? CellDistance(centre.Position.Cell, unit.Position.Cell) : 0;
        var (baseTicks, slope, add) = !request.Engine
            ? (40, 80, 60)
            : centre.SupplyReaction switch
            {
                SupplyReaction.Slow => (350, 300, 100),
                SupplyReaction.Average => (250, 200, 100),
                _ => (80, 80, 60),
            };
        return d < 10 ? baseTicks : baseTicks + add + slope * (d - 10) / 246;
    }

    // ---------------------------------------------------------------- the transporters

    /// <summary>
    /// The transporter has waited over the pad: what it did not hand over is refunded and asked for again, then it takes the queue in
    /// order, each unit what it is short of while it fits and the money lasts, and the owner pays at once (0x431D10).
    /// </summary>
    private void LoadFromQueue(Unit transporter, Unit centre)
    {
        var owner = Player(centre.Owner);
        owner.Money += transporter.SupplyRefund;
        transporter.SupplyRefund = 0;
        var front = 0;
        foreach (var left in transporter.SupplyDeliveries)
        {
            owner.Money += left.Cost; // nothing of it was handed over
            if (Find(left.UnitId) is { IsAlive: true } unit && unit.Owner == centre.Owner && NeedsAmmo(unit) && unit.Layer == centre.Layer)
                centre.SupplyQueue.Insert(front++, new SupplyRequest(unit.Id, false, Tick)); // at the head, in their order
        }

        transporter.SupplyDeliveries.Clear();
        var capacity = transporter.Stats.Supply!.Capacity; // UpdateTransporter calls this for supply transporters only
        var money = owner.Money;
        var paid = 0;
        var stock = 0;
        for (var i = 0; i < centre.SupplyQueue.Count; i++)
        {
            if (Find(centre.SupplyQueue[i].UnitId) is not { IsAlive: true } unit || !NeedsAmmo(unit))
                continue;
            if (unit.Owner != centre.Owner || unit.Layer != centre.Layer)
            {
                // Changed hands since it asked (the owner does not pay for another player's unit), or went to another layer (the
                // transporter would drop the delivery at the hand-over, NextDelivery): it asks again where it is.
                centre.SupplyQueue.RemoveAt(i--);
                continue;
            }

            var (rounds, cost) = AmmoNeed(unit);
            if (rounds > capacity - stock)
                continue;
            if (cost > money - paid)
                break;
            transporter.SupplyDeliveries.Add(new SupplyDelivery(unit.Id, rounds, cost));
            centre.SupplyQueue.RemoveAt(i--);
            stock += rounds;
            paid += cost;
        }

        owner.Money -= paid;
        transporter.SupplyStock = stock;
        transporter.LastSuppliedTick = Tick;
    }

    /// <summary>The next unit a transporter hands rounds to (NextObjectForSupply): the first still alive and short; the others are dropped and refunded later.</summary>
    private Unit? NextDelivery(Unit transporter)
    {
        while (transporter.SupplyDeliveries.Count > 0)
        {
            var next = transporter.SupplyDeliveries[0];
            if (Find(next.UnitId) is { IsAlive: true } unit && unit.Owner == transporter.Owner && NeedsAmmo(unit) && unit.Layer == transporter.Layer)
                return unit;
            DropDelivery(transporter, 0, 0);
        }

        return null;
    }

    /// <summary>
    /// Hands a unit its rounds (they were paid for at the loading): at most what was paid for, every round charged at its price now
    /// against the delivery's cost; what it no longer needs, or what the money paid does not cover, is refunded at the next loading.
    /// </summary>
    private void HandOver(Unit transporter, Unit target)
    {
        for (var i = 0; i < transporter.SupplyDeliveries.Count; i++)
        {
            var delivery = transporter.SupplyDeliveries[i];
            if (delivery.UnitId != target.Id)
                continue;
            var (_, value) = Resupply(target, delivery.Rounds, transporter.Id, 0, paidBudget: delivery.Cost);
            DropDelivery(transporter, i, value);
            if (value < delivery.Cost && NeedsAmmo(target))
                target.SupplyRequested = true; // only part of it came: it asks again for the rest (a unit asks once, so not before this hand-over)
            return;
        }
    }

    /// <summary>Removes a delivery after rounds worth <paramref name="handedValue"/> of its paid cost were handed over; the rest of the cost goes to the refund.</summary>
    private static void DropDelivery(Unit transporter, int index, int handedValue)
    {
        var delivery = transporter.SupplyDeliveries[index];
        if (handedValue < delivery.Cost)
            transporter.SupplyRefund += delivery.Cost - handedValue;
        transporter.SupplyStock = System.Math.Max(transporter.SupplyStock - delivery.Rounds, 0);
        transporter.SupplyDeliveries.RemoveAt(index);
    }

    /// <summary>
    /// A transporter changes hands (a gift, a script's transfer): what its owner paid for rounds not yet handed over, and the refund
    /// still waiting, goes back to that owner in credits, and its load is dropped [port]: the original's owner change keeps the object
    /// (0x4A7E20) and nothing is known of its load; this keeps the new owner from collecting the giver's money at its next loading.
    /// </summary>
    private void RefundSupplyLoad(Unit transporter)
    {
        var refund = transporter.SupplyRefund;
        foreach (var delivery in transporter.SupplyDeliveries)
            refund += delivery.Cost;
        if (refund > 0 && transporter.Owner != NeutralOwner)
            Player(transporter.Owner).Money += refund;
        transporter.SupplyRefund = 0;
        transporter.SupplyDeliveries.Clear();
        transporter.SupplyStock = 0;
    }

    /// <summary>
    /// Where a centre's transporters wait (its rally point, +468): set by the player, otherwise 4 cells from the pad along the centre's
    /// heading (0x433AD0).
    /// </summary>
    public (int X, int Y) SupplyAssemblyOf(Unit centre)
    {
        if (centre.RallyPoint is { } rally) // set by SetRallyPointCommand without a bounds check: clamped like the default point
            return (System.Math.Clamp(rally.X, 0, Nav.Width - 1), System.Math.Clamp(rally.Y, 0, Nav.Height - 1));
        var pad = PadCellOf(centre);
        var (ox, oy) = Turn((SupplyAssemblyCells, 0), centre.Heading);
        return (System.Math.Clamp(pad.X + ox, 0, Nav.Width - 1), System.Math.Clamp(pad.Y + oy, 0, Nav.Height - 1));
    }

    /// <summary>"Reaktion auf Munitionsanfrage" on the player's own supply centres (building command 0xFC).</summary>
    private void ApplySupplyReaction(SetSupplyReactionCommand command)
    {
        if (Find(command.StructureId) is not { IsAlive: true } centre || centre.Owner != command.Player ||
            centre.Stats.Structure?.Role != StructureRole.SupplyCenter || !Enum.IsDefined(command.Reaction))
            return;
        centre.SupplyReaction = command.Reaction;
    }
}
