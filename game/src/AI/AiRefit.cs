using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// The computer player's refitting decisions (Simulation SimWorld.Refit), engine-free so tests can run them on a world
/// (tests/Earth2150.Mission.Tests links this file). See <see cref="AiPlayer"/> (AiPlayer.Refit.cs) for when they run.
/// </summary>
public static class AiRefit
{
    /// <summary>Ticks between the computer player's weapon refits of its buildings (the original's 200-tick AI cycle, 0x57A50F).</summary>
    public const int Interval = 200;
    /// <summary>How far a repair unit drives to a disabled unit (cells).</summary>
    public const int RescueRange = 48;

    /// <summary>
    /// aiUpgradeCannons: "Waffenupgrade" for every finished own building whose weapons have a better one of their line
    /// researched, in id order, while <paramref name="budget"/> covers it (half the new weapon's price each).
    /// </summary>
    public static IEnumerable<(UpgradeAllWeaponsCommand Command, int Cost, IReadOnlyList<SimWorld.UpgradeStep> Steps)> BuildingRefits(
        SimWorld world, int player, int budget)
    {
        foreach (var building in world.Units)
        {
            if (building.Owner != player || !building.IsAlive || !building.IsStructure || building.UnderConstruction || building.IsRefitting)
                continue;
            var steps = world.UpgradeSteps(building, UpgradeParts.Weapons);
            if (steps.Count == 0)
                continue;
            var cost = steps.Sum(s => s.Cost);
            if (cost > budget)
                continue;
            budget -= cost;
            yield return (new UpgradeAllWeaponsCommand(player, building.Id), cost, steps);
        }
    }

    /// <summary>
    /// The computer player's repair units take nothing over on their own (the AI repairer script, units\Ai\Repairer:
    /// captureMode 0): the ids of its repair units with automatic take-over still on, not yet in <paramref name="seen"/>.
    /// </summary>
    public static List<int> RepairersToSetUp(SimWorld world, int player, ISet<int> seen)
    {
        var fresh = new List<int>();
        foreach (var unit in world.Units)
        {
            if (unit.Owner != player || !unit.IsAlive || unit.Stats.Repair == null || !seen.Add(unit.Id))
                continue;
            if (unit.AutoCapture)
                fresh.Add(unit.Id);
        }

        return fresh;
    }

    /// <summary>
    /// The port's addition (the combat review's suggestion): each own unit knocked out by ion or electro hits that no repair
    /// unit works on gets the nearest own repair unit within <see cref="RescueRange"/> that is idle or repairing something
    /// that is not knocked out itself (only a repair unit brings ED and UCS units back from the electronics cap).
    /// </summary>
    public static List<RepairCommand> Rescues(SimWorld world, int player)
    {
        var orders = new List<RepairCommand>();
        var repairers = world.Units.Where(u => u.Owner == player && u.IsAlive && !u.IsDisabled && !u.IsStructure && u.Stats.Repair is { RepairsUnits: true })
            .ToList();
        if (repairers.Count == 0)
            return orders;
        var busy = new HashSet<int>(repairers.Where(r => r.Order == UnitOrder.Repair).Select(r => r.RepairTargetId));
        foreach (var unit in world.Units)
        {
            if (unit.Owner != player || !unit.IsAlive || !unit.IsDisabled || unit.IsStructure || busy.Contains(unit.Id))
                continue;
            Unit? best = null;
            var bestDistance = Fix.FromInt(RescueRange) * Fix.FromInt(RescueRange);
            foreach (var repairer in repairers)
            {
                if (repairer.Layer != unit.Layer || !world.CanRepair(repairer, unit) || repairer.Order is not (UnitOrder.Idle or UnitOrder.Repair))
                    continue;
                if (repairer.Order == UnitOrder.Repair && (repairer.RepairOperation != RepairOperation.Repair || world.Find(repairer.RepairTargetId) is { IsDisabled: true }))
                    continue;
                var d = (repairer.Position - unit.Position).LengthSquared;
                if (d < bestDistance)
                {
                    best = repairer;
                    bestDistance = d;
                }
            }

            if (best == null)
                continue;
            orders.Add(new RepairCommand(player, [best.Id], unit.Id));
            busy.Add(unit.Id);
            repairers.Remove(best);
        }

        return orders;
    }
}
