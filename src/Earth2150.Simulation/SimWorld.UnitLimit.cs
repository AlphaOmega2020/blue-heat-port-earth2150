using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// The original's military unit limit (Earth2150.exe, read 2026-10-22; docs/formats/PAR.md "Military unit limit"): a
/// credit budget per player, not a unit count. Each player has a limit (default 150,000 CR, enabled; scripts change it
/// with SetMilitaryUnitsLimit / EnableMilitaryUnitsLimit) and the credits its military units hold. A unit is military
/// with a weapon in any slot or as a minelayer (UnitStats.Military). When a factory starts a military item it reserves
/// the item's price from the budget; if less is left it waits until destroyed units free enough ("Einheitenlimit
/// erreicht"). The finished unit keeps the credits until it is destroyed; cancelling the item frees them.
/// <para>
/// The port applies it only with <see cref="OriginalUnitLimit"/> (option "Einheitenlimit wie im Original", default
/// off): without it nothing limits the armies. Units placed by the level or created by scripts do not count (the
/// original adds them only under an engine flag whose meaning is not verified).
/// </para>
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>
    /// Apply the original's military unit limit (a launch setting, the same for every player of a game; part of the
    /// state hash when on). Off: no military limit for anyone.
    /// </summary>
    public bool OriginalUnitLimit { get; set; }

    /// <summary>
    /// Credits of the military unit limit <paramref name="player"/> has left, or null when no limit applies (the option is
    /// off or the player's limit is disabled). Never negative.
    /// </summary>
    public int? MilitaryLimitLeft(int player)
    {
        if (!OriginalUnitLimit)
            return null;
        var (enabled, limit) = LimitOf(player);
        if (!enabled)
            return null;
        return System.Math.Max(0, limit - MilitaryLimitUsed(player));
    }

    /// <summary>Credits <paramref name="player"/>'s military units and the items reserved in its factories hold.</summary>
    public int MilitaryLimitUsed(int player)
    {
        var used = 0L;
        foreach (var unit in _units)
        {
            if (unit.IsAlive && unit.Owner == player)
                used += unit.LimitValue + unit.LimitReserved;
        }

        return (int)System.Math.Min(used, int.MaxValue);
    }

    /// <summary>The player's limit as scripts set it (without a script: the engine default, enabled).</summary>
    private (bool Enabled, int Limit) LimitOf(int player) =>
        _scripting?.Players.FirstOrDefault(p => p.Player == player) is { } state
            ? (state.MilitaryUnitsLimitEnabled, state.MilitaryUnitsLimit)
            : (true, PlayerScriptState.DefaultMilitaryUnitsLimit);

    /// <summary>
    /// Before a factory pays for <paramref name="stats"/>: reserves its <paramref name="price"/> from the military unit
    /// limit when one applies and the item is military. False: not enough left, the factory waits.
    /// </summary>
    private bool ReserveLimit(Unit factory, UnitStats stats, int price)
    {
        if (factory.LimitReserved > 0 || !stats.Military || MilitaryLimitLeft(factory.Owner) is not { } left)
            return true;
        if (left < price)
            return false;
        factory.LimitReserved = System.Math.Max(price, 1);
        return true;
    }

    /// <summary>Whether a factory's current item waits for the military unit limit (for the HUD and computer players).</summary>
    public bool WaitsForUnitLimit(Unit factory)
    {
        if (factory.QueueInternal.Count == 0 || factory.LimitReserved > 0 || factory.ProductionPaid)
            return false;
        var stats = Resolve(factory.QueueInternal[0]);
        return stats.Military && MilitaryLimitLeft(factory.Owner) is { } left && left < ProductionCost(factory.Owner, stats);
    }
}
