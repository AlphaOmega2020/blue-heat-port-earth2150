using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// End-of-game statistics (<see cref="PlayerStatistics"/>, the original's statistics window): counted once per step,
/// just before destroyed entities are removed, from the step's events (units from factories, construction sites and
/// finished buildings, research, refined and shipped credits, ammunition bought, buildings sold) and from the entities
/// the step destroyed (losses, and the kill for the player whose shot hit last). Factory and research payments and their
/// refunds are booked where they happen (<see cref="CountSpending"/>). Deterministic, carried in world snapshots and kept
/// out of the state hash: nothing in the game reads them.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>How many removed entities' owners are remembered for shots still in flight (see <see cref="OwnerOf"/>).</summary>
    private const int RemovedOwnersKept = 512;

    private readonly SortedDictionary<int, PlayerStatistics> _statistics = new();
    private readonly Dictionary<int, int> _removedOwners = new();
    private readonly Queue<int> _removedOrder = new();

    /// <summary>A player's statistics (all zero for a player that has done nothing yet; that one is not kept).</summary>
    public PlayerStatistics StatisticsOf(int player) => _statistics.TryGetValue(player, out var stats) ? stats : new PlayerStatistics(player);

    /// <summary>
    /// The players the statistics window lists, in id order: every player that had units or buildings or has counted
    /// anything, without neutral entities and without players a mission script took out (EnableStatistics(0); the
    /// original lists only players with that flag, set by default).
    /// </summary>
    public IReadOnlyList<int> StatisticsPlayers()
    {
        var players = new SortedSet<int>(_everHadEntities);
        players.UnionWith(_statistics.Keys);
        foreach (var unit in _units)
        {
            if (unit.IsAlive)
                players.Add(unit.Owner);
        }

        players.Remove(NeutralOwner);
        if (_scripting != null)
        {
            foreach (var script in _scripting.Players)
            {
                if (!script.Statistics)
                    players.Remove(script.Player);
            }
        }

        return players.ToList();
    }

    /// <summary>Books credits spent on <paramref name="kind"/> (negative: refunded) in a player's statistics.</summary>
    internal void CountSpending(int player, Spending kind, long amount)
    {
        if (player != NeutralOwner && amount != 0)
            Stats(player).Spend(kind, amount);
    }

    /// <summary>A unit handed to another player (ScriptTransferUnit, the original's ChangePlayer): the receiver counts it.</summary>
    private void CountTransfer(Unit received)
    {
        if (received.Owner != NeutralOwner && !IsBuildingLike(received))
            Stats(received.Owner).UnitsReceived++;
    }

    private PlayerStatistics Stats(int player)
    {
        if (!_statistics.TryGetValue(player, out var stats))
            _statistics[player] = stats = new PlayerStatistics(player);
        return stats;
    }

    /// <summary>Buildings, and the works pieces (walls, bridge pieces, fence posts), as the statistics tell them from units.</summary>
    private static bool IsBuildingLike(Unit unit) => unit.IsStructure || unit.Stats.Works != WorksKind.None;

    /// <summary>The step's statistics: its events so far and the entities about to be removed (see <see cref="RemoveDestroyed"/>).</summary>
    private void CountStatistics()
    {
        foreach (var e in _events)
        {
            switch (e)
            {
                case UnitProduced produced when Find(produced.UnitId) is { } unit && unit.Owner != NeutralOwner:
                    if (unit.IsStructure)
                        Stats(unit.Owner).BuildingsBuilt++;
                    else
                        Stats(unit.Owner).UnitsBuilt++;
                    break;
                // Sites are paid when placed (buildings and every new piece of a wall, bridge or fence).
                // LC buildings were counted when their delivery queue paid them (SimWorld.LcDelivery).
                case ConstructionStarted started when Find(started.StructureId) is { InDelivery: false } site:
                    CountSpending(site.Owner, Spending.Buildings, site.Stats.Cost);
                    break;
                // The original counts some building classes apart from the others (Earth2150.exe 0x419D99: player+0x178
                // instead of +0x170); the port leaves the works pieces out, so a wall line is not a row of buildings.
                case ConstructionCompleted completed when Find(completed.StructureId) is { } building && building.Owner != NeutralOwner &&
                                                          building.Stats.Works == WorksKind.None:
                    Stats(building.Owner).BuildingsBuilt++;
                    break;
                case StructureSold sold:
                    CountSpending(sold.Owner, Spending.Buildings, -sold.Refund);
                    break;
                case ResearchCompleted research when research.Player != NeutralOwner:
                    Stats(research.Player).Researches++;
                    break;
                case CreditsEarned earned when earned.Owner != NeutralOwner:
                    Stats(earned.Owner).Harvested += earned.Amount;
                    break;
                case ResourcesShipped shipped:
                    CountSpending(shipped.Owner, Spending.SentToBase, shipped.Amount);
                    break;
                case UnitResupplied supplied when supplied.Cost > 0 && Find(supplied.TargetId) is { } target:
                    CountSpending(target.Owner, Spending.Ammunition, supplied.Cost);
                    break;
            }
        }

        foreach (var unit in _units)
        {
            if (unit.IsAlive)
                continue;
            if (!unit.Sold)
                CountDestroyed(unit);
            RememberRemoved(unit.Id, unit.Owner);
        }
    }

    /// <summary>A loss for the owner, a kill (by the victim's owner) for the player whose shot hit it last.</summary>
    private void CountDestroyed(Unit unit)
    {
        if (unit.Owner == NeutralOwner)
            return;
        var building = IsBuildingLike(unit);
        var owner = Stats(unit.Owner);
        if (building)
            owner.BuildingsLost++;
        else
            owner.UnitsLost++;
        // Every unit lost counts at its experience level (0x4CB988); the survivors at the end (CountSurvivorExperience).
        if (!building)
            owner.CountExperience(unit.ExperienceLevel);
        if (OwnerOf(unit.LastAttackerId) is { } killer and not NeutralOwner)
            Stats(killer).CountDestroyed(unit.Owner, building);
    }

    /// <summary>The owner of an entity, also of one removed lately (its shot may land after it is gone); null if unknown.</summary>
    private int? OwnerOf(int id)
    {
        if (id == 0)
            return null;
        if (Find(id) is { } unit)
            return unit.Owner;
        return _removedOwners.TryGetValue(id, out var owner) ? owner : null;
    }

    private void RememberRemoved(int id, int owner)
    {
        if (!_removedOwners.TryAdd(id, owner))
            return;
        _removedOrder.Enqueue(id);
        while (_removedOrder.Count > RemovedOwnersKept)
            _removedOwners.Remove(_removedOrder.Dequeue());
    }

    private void CaptureStatistics(WorldSnapshot snapshot)
    {
        foreach (var stats in _statistics.Values)
            snapshot.Statistics.Add(stats.Capture());
        foreach (var id in _removedOrder)
            snapshot.RemovedOwners.Add([id, _removedOwners[id]]);
        snapshot.SurvivorsCounted = _survivorsCounted; // SimWorld.Experience
    }

    private void RestoreStatistics(WorldSnapshot snapshot)
    {
        _statistics.Clear();
        _removedOwners.Clear();
        _removedOrder.Clear();
        foreach (var saved in snapshot.Statistics)
            Stats(saved.Player).Restore(saved);
        foreach (var entry in snapshot.RemovedOwners)
        {
            if (entry is [var id, var owner])
                RememberRemoved(id, owner);
        }

        _survivorsCounted = snapshot.SurvivorsCounted;
    }
}
