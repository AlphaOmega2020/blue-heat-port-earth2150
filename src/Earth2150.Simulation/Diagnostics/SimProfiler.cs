using System.Diagnostics;

namespace Earth2150.Simulation.Diagnostics;

/// <summary>
/// DEBUG ONLY: optional per-phase timing of <see cref="SimWorld.Step"/> (set <see cref="SimWorld.Profiler"/>; null costs
/// one branch per phase). Times are <see cref="Stopwatch"/> ticks accumulated since the last <see cref="Reset"/>, so a
/// benchmark can read one step or a whole window. Never affects the simulation state.
/// </summary>
public sealed class SimProfiler
{
    public enum Phase
    {
        Commands, Vision, AutoEngage, Platoons, Movement, Collisions, Weapons, Projectiles, CombatStatus, Economy, Construction,
        Underground, Works, Production, Research, Removal, Victory,
    }

    public static readonly string[] PhaseNames = Enum.GetNames<Phase>();

    /// <summary>Accumulated Stopwatch ticks per <see cref="Phase"/>.</summary>
    public readonly long[] PhaseTicks = new long[PhaseNames.Length];

    /// <summary>Stopwatch ticks spent planning unit paths (part of the phase that planned them).</summary>
    public long PathTicks;

    /// <summary>Path plans (single-layer and layered searches).</summary>
    public int PathSearches;

    /// <summary>A* nodes expanded by the simulation's single-layer pathfinder.</summary>
    public long PathExpanded;

    /// <summary>Stopwatch ticks and count of harvesters' searches for the nearest reachable ore.</summary>
    public long OreSearchTicks;
    public int OreSearches;

    /// <summary>Units a push looked at for room to step aside (SimWorld.Cells.PushAside).</summary>
    public long PushTries;

    public void Reset()
    {
        Array.Clear(PhaseTicks);
        PathTicks = 0;
        PathSearches = 0;
        PathExpanded = 0;
        OreSearchTicks = 0;
        OreSearches = 0;
        PushTries = 0;
    }

    /// <summary>Adds the time since <paramref name="start"/> to <paramref name="phase"/> and returns the current timestamp.</summary>
    internal long Mark(Phase phase, long start)
    {
        var now = Stopwatch.GetTimestamp();
        PhaseTicks[(int)phase] += now - start;
        return now;
    }

    public static double Milliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
}
