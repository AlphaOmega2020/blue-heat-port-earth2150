using Earth2150.Simulation;

namespace Earth2150.AI;

/// <summary>
/// The computer player's refitting and repair priorities (Simulation SimWorld.Refit; decisions in <see cref="AiRefit"/>),
/// as Earth2150.exe's built-in player does it (read 2026-10-22, docs/formats/PAR.md "Repair units: take-over, repaint,
/// upgrade"):
/// <list type="bullet">
/// <item>aiUpgradeCannons: every 200 ticks each finished own building whose weapons have a better one of their line researched is
/// refitted ("Waffenupgrade", half the new weapon's price each), while the money above the reserve and the order
/// budget last. The original (0x582382, 0x58DD80) orders its own choice for each hard point, also of other lines and to
/// empty ones: not modelled.</item>
/// <item>Its repair units run the computer player's repairer script: automatic repair on, automatic take-over off
/// (units\Ai\Repairer: captureMode 0); the engine's computer player never orders a take-over, repaint or unit upgrade.</item>
/// <item>The port's addition (the combat review's suggestion): an own unit knocked out by ion or electro hits gets the
/// nearest repair unit that is idle or repairing something less urgent.</item>
/// </list>
/// </summary>
public sealed partial class AiPlayer
{
    private int _lastRefitTick = int.MinValue / 2;
    private readonly HashSet<int> _repairersSetUp = [];

    private void ThinkRefit()
    {
        if (_commandsLeft <= 0)
            return;
        if (AiRefit.RepairersToSetUp(World, Player, _repairersSetUp) is { Count: > 0 } fresh)
            Order(new SetAutoCaptureCommand(Player, fresh, false));
        foreach (var rescue in AiRefit.Rescues(World, Player))
        {
            if (!Order(rescue))
                return;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s sends repair unit {rescue.UnitIds[0]} to disabled unit {rescue.TargetUnitId}");
        }

        if (!CanUpgradeCannons || World.Tick - _lastRefitTick < AiRefit.Interval)
            return;
        _lastRefitTick = World.Tick;
        foreach (var (command, cost, steps) in AiRefit.BuildingRefits(World, Player, Math.Max(_money - _reserve, 0)))
        {
            if (!Order(command))
                return;
            _money -= cost;
            Log?.Invoke($"P{Player} t={World.Tick / SimWorld.TicksPerSecond}s refits building {command.StructureId} ({string.Join(", ", steps.Select(s => s.To))}, {cost} CR)");
        }
    }
}
