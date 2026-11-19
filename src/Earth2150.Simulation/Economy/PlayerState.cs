using Earth2150.Simulation.Math;

namespace Earth2150.Simulation.Economy;

/// <summary>Per-player economy state.</summary>
public sealed class PlayerState(int id)
{
    public int Id { get; } = id;
    public int Money { get; internal set; }
    public int PowerProduced { get; internal set; }
    public int PowerNeeded { get; internal set; }
    /// <summary>
    /// Energy batteries this tick (SimWorld.AddOns): positive = power they deliver to cover a shortfall (included in
    /// <see cref="PowerProduced"/>), negative = surplus they store.
    /// </summary>
    public int BatteryPower { get; internal set; }
    /// <summary>
    /// Buildings of the player that need power but have none (outside every power network, or cut off by an overload),
    /// not counting those switched off (SimWorld.Power). Their demand is part of <see cref="PowerNeeded"/>.
    /// </summary>
    public int Unpowered { get; internal set; }
    /// <summary>The player's research; in a campaign one state shared by both worlds (SharedResearch).</summary>
    public ResearchState Research { get; internal set; } = new();
    /// <summary>No units or buildings left.</summary>
    public bool Defeated { get; internal set; }
    /// <summary>LC buildings ordered and not on their way yet, oldest first (SimWorld.LcDelivery).</summary>
    public IReadOnlyList<DeliveryOrder> Deliveries => DeliveryOrders;
    internal List<DeliveryOrder> DeliveryOrders { get; } = [];
    /// <summary>Ticks until the delivery queue is looked through again (0: this tick, then 20 again).</summary>
    internal int DeliveryClock { get; set; }
    /// <summary>
    /// Counts the player's aircraft sent to rearm: each takes the next of the supply centres in reach in turn (the player's
    /// +640 in Earth2150.exe 0x413240; SimWorld.Rearm).
    /// </summary>
    internal int RearmTurn { get; set; }

    /// <summary>
    /// Fraction of the demand covered by production, over all the player's power networks (a summary for displays: each
    /// building works fully or not at all, by its own network, Unit.HasPower).
    /// </summary>
    public Fix PowerRatio => PowerNeeded <= 0 ? Fix.One : Fix.Min(Fix.One, Fix.FromRatio(PowerProduced, PowerNeeded));
}

/// <summary>Remaining ore per cell (from the level's resources plane).</summary>
public sealed class ResourceField
{
    private readonly int[] _amounts;

    public int Width { get; }
    public int Height { get; }

    public ResourceField(int width, int height, int[]? amounts = null)
    {
        Width = width;
        Height = height;
        _amounts = amounts ?? new int[width * height];
        if (_amounts.Length != width * height)
            throw new ArgumentException("Resource plane size mismatch.");
    }

    public int this[int x, int y] => (uint)x < (uint)Width && (uint)y < (uint)Height ? _amounts[y * Width + x] : 0;

    public int Total => _amounts.Sum();

    /// <summary>Removes all ore (a game type's RemoveResources, see SimWorld.GameRules).</summary>
    internal void Clear() => Array.Clear(_amounts);

    /// <summary>Takes up to <paramref name="amount"/> from the cells nearest to (cx, cy) within <paramref name="radius"/>; returns what was taken.</summary>
    public int Take(int cx, int cy, int radius, int amount)
    {
        var taken = 0;
        for (var r = 0; r <= radius && taken < amount; r++)
        {
            for (var dy = -r; dy <= r && taken < amount; dy++)
            {
                // Ring cells only (the whole row at the top and bottom, the two ends otherwise), in the same order.
                var edgeRow = dy == -r || dy == r;
                var stride = edgeRow || r == 0 ? 1 : 2 * r;
                for (var dx = -r; dx <= r && taken < amount; dx += stride)
                {
                    int x = cx + dx, y = cy + dy;
                    if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
                        continue;
                    var i = y * Width + x;
                    var take = System.Math.Min(_amounts[i], amount - taken);
                    _amounts[i] -= take;
                    taken += take;
                }
            }
        }

        return taken;
    }

    /// <summary>Whether any ore remains within <paramref name="radius"/> of (cx, cy).</summary>
    public bool HasAny(int cx, int cy, int radius)
    {
        for (var y = cy - radius; y <= cy + radius; y++)
        {
            for (var x = cx - radius; x <= cx + radius; x++)
            {
                if (this[x, y] > 0)
                    return true;
            }
        }

        return false;
    }

    /// <summary>Nearest cell with ore within <paramref name="maxRadius"/> (ring search, deterministic order), or null.</summary>
    public (int X, int Y)? Nearest(int cx, int cy, int maxRadius) => Nearest(cx, cy, maxRadius, null);

    /// <summary>Nearest cell with ore, skipping cells for which <paramref name="skip"/> returns true.</summary>
    public (int X, int Y)? Nearest(int cx, int cy, int maxRadius, Func<(int X, int Y), bool>? skip)
    {
        for (var r = 0; r <= maxRadius; r++)
        {
            for (var dy = -r; dy <= r; dy++)
            {
                // Ring cells only (the whole row at the top and bottom, the two ends otherwise), in the same order as a
                // scan of the square that keeps the cells at distance r.
                var y = cy + dy;
                if ((uint)y >= (uint)Height)
                    continue;
                var stride = dy == -r || dy == r || r == 0 ? 1 : 2 * r;
                for (var dx = -r; dx <= r; dx += stride)
                {
                    var x = cx + dx;
                    if ((uint)x < (uint)Width && _amounts[y * Width + x] > 0 && (skip == null || !skip((x, y))))
                        return (x, y);
                }
            }
        }

        return null;
    }

    /// <summary>Sets the ore left: the listed [cell index, amount] pairs, every other cell empty (world snapshots).</summary>
    internal void Restore(IEnumerable<int[]> cells)
    {
        Array.Clear(_amounts);
        foreach (var cell in cells)
        {
            if (cell is [var index, var amount] && (uint)index < (uint)_amounts.Length)
                _amounts[index] = System.Math.Max(amount, 0);
        }
    }

    internal long Hash()
    {
        long h = 17;
        foreach (var a in _amounts)
            h = h * 31 + a;
        return h;
    }
}
