using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Skirmish end conditions: a player that has had entities is defeated once none of its units or buildings remain;
/// when no two undefeated players are hostile any more (one player, or one team of allies), they all win. Checked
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
        if (Tick % VictoryCheckInterval != 0 || Winner != null)
            return;

        var alive = new HashSet<int>();
        foreach (var unit in _units)
        {
            // Walls and bridges alone don't keep a player in the game.
            if (unit.IsAlive && unit.Owner != NeutralOwner && unit.Stats.Works is not (WorksKind.Wall or WorksKind.Bridge))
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
        if (remaining.Any(a => remaining.Any(b => AreHostile(a, b))))
            return;
        Winner = remaining[0];
        Winners = remaining;
        foreach (var player in remaining)
            _events.Add(new PlayerWon(Tick, player));
    }
}
