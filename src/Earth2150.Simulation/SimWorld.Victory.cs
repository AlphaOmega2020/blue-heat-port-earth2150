using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Skirmish end conditions: a player that has had entities is defeated once none of its units or buildings remain;
/// when the undefeated players are one player or all allies (alliances may change during the game), they all win. Checked
/// once per second. Missions may override via scripts.
/// </summary>
public sealed partial class SimWorld
{
    private const int VictoryCheckInterval = TicksPerSecond;
    private readonly HashSet<int> _everHadEntities = [];

    /// <summary>Set when the game is decided (the lowest winning player id), or null while the game is running.</summary>
    public int? Winner { get; private set; }

    /// <summary>Every winning player (allies win together); empty while the game is running.</summary>
    public IReadOnlyList<int> Winners { get; private set; } = [];

    /// <summary>Disable automatic end conditions (campaign missions decide through their scripts).</summary>
    public bool AutoVictory { get; set; } = true;

    private void UpdateVictory()
    {
        // A game-type script decides who wins and who is out (SimWorld.GameRules.DeclareOutcome).
        if (Tick % VictoryCheckInterval != 0 || Winner != null || ScriptedOutcome)
            return;

        var alive = new HashSet<int>();
        foreach (var unit in _units)
        {
            // Walls and bridges alone don't keep a player in the game.
            // Nor do LC building transporters, which vanish once their building is down [port].
            if (unit.IsAlive && unit.Owner != NeutralOwner && unit.Stats.Works is not (WorksKind.Wall or WorksKind.Bridge) && unit.DeliveryRole == DeliveryRole.None)
                alive.Add(unit.Owner);
        }

        foreach (var owner in alive)
            _everHadEntities.Add(owner);

        foreach (var player in _everHadEntities.OrderBy(p => p))
        {
            var state = Player(player);
            if (state.Defeated || alive.Contains(player))
                continue;
            state.Defeated = true;
            _events.Add(new PlayerDefeated(Tick, player));
        }

        if (!AutoVictory)
            return;
        var remaining = _everHadEntities.Where(p => !Player(p).Defeated).OrderBy(p => p).ToList();
        if (remaining.Count == 0 || _everHadEntities.Count < 2 || remaining.Count == _everHadEntities.Count)
            return;
        // Allies win together, as the game types' allied victory: every pair of the remaining players allied in the eyes of the
        // lower slot (the scripts' i.IsAlly(j), i < j). A neutral player left over keeps the game going (SimWorld.Diplomacy).
        if (remaining.Any(a => remaining.Any(b => a < b && RelationTowards(a, b) != Earth2150.Simulation.Scripting.Relation.Ally)))
            return;
        Winner = remaining[0];
        Winners = remaining;
        foreach (var player in remaining)
            _events.Add(new PlayerWon(Tick, player));
    }
}
