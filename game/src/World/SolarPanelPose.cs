using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;

namespace Earth2150.World;

/// <summary>
/// How an LC solar cell's panel (LCCSB, the cell's equipment on slot 0) stands at the game's clock, as the original moves
/// it (read 2026-12-02): every LC player's buildings are visited whenever the clock step <c>t = (clock &gt;&gt; 6) &amp; 255</c>
/// changes (Earth2150.exe 0x4C86B0 → 0x423250, a solar plant passing it on to its cells), and a cell (building type 23)
/// runs a small state machine on it (0x4233C0 on the step, 0x4272A0 every tick while the cell is built and switched on;
/// the cell is switched on when it is attached to its plant, 0x41EC10):
/// <list type="bullet">
/// <item>At night (t ≤ 70 or t &gt; 210) the panel folds: class C plays backwards a frame a tick to frame 0; it does not
/// turn.</item>
/// <item>With the first step of the day (t = 71) it turns towards <c>t − h</c> (h the building's heading byte) at the
/// equipment's <c>MaxAlphaPerTick</c> (LCCSB: 1/256 of a turn a tick, the shortest way), then unfolds: class C forward a
/// frame a tick to its last frame (39).</item>
/// <item>Open, it follows the clock: on every step its yaw is set to <c>t − h</c>, so every panel on the map points the
/// same way, 1/256 of a turn further each step (t = 128, noon, half a turn from t = 0).</item>
/// </list>
/// The panel decides nothing: the power is daylight × PowerLevel × clouds (0x423020). So the port derives the pose from
/// the clock alone, without state: the time since the day began or the night fell, counted in world ticks (a longer
/// "Tageslänge" leaves the panel's speeds as they are). [port] A cell attached during the day takes the pose of the hour at
/// once (the original's starts closed and opens on the next step), a clock moved by <c>SetTime</c> shows the pose of its new
/// time, and a stopped clock shows the pose of its hour.
/// </summary>
public static class SolarPanelPose
{
    /// <summary>The first step of the day (0x4233C0: night is t ≤ 70 or t &gt; 210).</summary>
    private const int DawnStep = 71, LastDayStep = 210;

    /// <summary>Whether <paramref name="unit"/> is a solar cell with a panel (its equipment on the first cannon slot, the model's Turret1).</summary>
    public static bool Has(Unit unit) => unit.Stats.Structure is { Solar: true, IsAddOn: true } && unit.TypeId.Contains('#');

    private static readonly Dictionary<string, int> TurnRates = new(StringComparer.Ordinal);

    /// <summary>
    /// How fast a cell's panel turns, simulation binary angle a tick: its equipment's <c>MaxAlphaPerTick</c> × 256 (the
    /// equipment's turn, 0x45E810, by the step +0x5C the parameters fill, 0x45DC30); at least 256.
    /// </summary>
    public static int TurnRateOf(string typeId)
    {
        if (TurnRates.TryGetValue(typeId, out var known))
            return known;
        var panel = typeId.Split('#', 2) is [_, var parts] ? parts.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() : null;
        var rate = panel != null && GameAssets.Rules.Find(panel)?.Model is EarthTool.PAR.Models.Equipment equipment
            ? Math.Clamp(equipment.MaxAlphaPerTick * 256, 256, 8192)
            : 256;
        return TurnRates[typeId] = rate;
    }

    /// <summary>
    /// The panel's yaw against the building (simulation binary angle, 65,536 to a turn) and its class C frame, for a cell
    /// on its finished plant; a cell not attached (or not finished), or whose plant is gone, still building or of another owner
    /// (the cell's power counts only while attached to a finished plant, SimWorld.PowerOutput), stays folded at its mount.
    /// <paramref name="turnRate"/>: <see cref="TurnRateOf"/>.
    /// </summary>
    public static (int Yaw, int Frame) Of(SimWorld world, Unit cell, int lastFrame, int turnRate)
    {
        if (cell.UnderConstruction || cell.AddOnOf == 0 ||
            world.Find(cell.AddOnOf) is not { IsAlive: true, UnderConstruction: false } master || master.Owner != cell.Owner)
            return (0, 0);
        var heading = ((cell.Heading >> 8) + 64) & 255; // the MIS heading byte (LevelLoader.SimHeading: (h − 64) × 256)
        turnRate = Math.Max(turnRate, 1);
        var clock = (int)((world.ClockTick + SimWorld.SolarClockStartTick) % SimWorld.TicksPerDay);
        var step = clock >> 6;
        var length = world.DayLengthTicks;
        var dusk = (LastDayStep - heading) & 255; // where the panel stopped at dusk
        if (step is < DawnStep or > LastDayStep)
        {
            var sinceDusk = WorldTicks(((clock - (LastDayStep + 1) * 64) % SimWorld.TicksPerDay + SimWorld.TicksPerDay) % SimWorld.TicksPerDay, length);
            return (dusk << 8, (int)Math.Max(lastFrame - sinceDusk, 0));
        }

        // Turning from the dusk's yaw to the dawn's, the shortest way, then unfolding.
        var dawn = (DawnStep - heading) & 255;
        var delta = (sbyte)(byte)(dawn - dusk) * 256; // −32,768 .. 32,512
        var turnTicks = (Math.Abs(delta) + turnRate - 1) / turnRate;
        var sinceDawn = WorldTicks(clock - DawnStep * 64, length);
        if (sinceDawn < turnTicks)
            return (((dusk << 8) + Math.Sign(delta) * (int)sinceDawn * turnRate) & 0xFFFF, 0);
        // Arrived: open, and from the next step on its yaw follows the clock.
        var arrivedClock = DawnStep * 64 + ClockTicks(turnTicks, length);
        var yaw = step * 64 > arrivedClock ? (step - heading) & 255 : dawn;
        return (yaw << 8, (int)Math.Min(sinceDawn - turnTicks, lastFrame));
    }

    /// <summary>World ticks for <paramref name="clockTicks"/> of the game's clock at a length of day (a stopped clock: none).</summary>
    private static long WorldTicks(long clockTicks, int length) =>
        length == 0 ? long.MaxValue / 4 : clockTicks * length / SimWorld.TicksPerDay;

    /// <summary>Clock ticks of <paramref name="worldTicks"/> at a length of day.</summary>
    private static long ClockTicks(long worldTicks, int length) =>
        length == 0 ? 0 : worldTicks * SimWorld.TicksPerDay / length;
}
