using Earth2150.Simulation.Units;
using Earth2150.Simulation.Vision;

namespace Earth2150.Simulation;

/// <summary>
/// Radars, detectors, screamers and shadow generators, as Earth2150.exe has them (read 2026-10-22; docs/formats/PAR.md
/// "Stealth and detection"). Every <see cref="LookRoundInterval"/> ticks each carrier of such equipment
/// (<see cref="SensorStats"/>, the OmnidirectionalEquipment look-around 0x497A30) visits the entities on its layer in
/// the blocks of 4 × 4 cells within its reach (<see cref="InBlockDisc"/>) that its owner has explored:
/// <list type="bullet">
/// <item>Radar (LookRoundTypeMask 2: radars, the LC detector, the UCS radar, the ED screamer): every other player's
/// entity counts as seen by the carrier's owner and allies (entity+0x60, 0x410560). That needs no sight and ignores
/// shadows.</item>
/// <item>Screamer (4): the carrier owner's enemies' vehicles are jammed (entity+0xCB bit 0x01, 0x410590): they take no
/// orders (0x535910 drops every command 5..0x7C), so they carry on with what they do. Buildings are not jammed (their
/// class leaves the call empty).</item>
/// <item>Shadow (8): the vehicles of the carrier's owner and allies are hidden from every player who is not its ally
/// (entity+0xC6 |= ~ally mask, 0x410570). Normal sight skips a hidden entity of a viewer it is hidden from (the vision
/// pass, 0x40F0D2), so it is invisible and cannot be targeted unless a radar-type equipment of that player reaches it.
/// Buildings are not hidden, not even the shadow tower itself.</item>
/// </list>
/// Marks shift every 21 ticks (0x4103E0), and an entity keeps a mark for the current and the previous window, so it
/// lasts 21 to 42 ticks after the equipment last reached it. Not modelled: the original does not hide a vehicle whose
/// lights are lit (byte entity+0x40, set from the lights mode and the time of day). The simulation has the lights mode
/// (<see cref="UnitBehaviour.Lights"/>) and the clock now, but the shadow does not read them yet.
/// Deterministic: carriers look in list order, everything in integers.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks between two looks of radars, screamers and shadow generators (the equipment countdown of 21, 0x497A13).</summary>
    public const int LookRoundInterval = BannerInterval;

    /// <summary>
    /// Every <see cref="LookRoundInterval"/> ticks: the marks of the current window become the last window's, then every
    /// carrier marks the entities in reach (see the class summary).
    /// </summary>
    private void UpdateStealth()
    {
        if (Tick % LookRoundInterval != 0)
            return;
        var any = false;
        foreach (var unit in _units)
        {
            if (unit.Stats.Sensor != null && unit.IsAlive && !unit.UnderConstruction)
                any = true;
            if (unit.HiddenNow == 0 && unit.HiddenBefore == 0 && unit.DetectedNow == 0 && unit.DetectedBefore == 0 && unit.JammedWindows == 0)
                continue;
            unit.HiddenBefore = unit.HiddenNow;
            unit.HiddenNow = 0;
            unit.DetectedBefore = unit.DetectedNow;
            unit.DetectedNow = 0;
            unit.JammedWindows = (unit.JammedWindows << 1) & 2;
        }

        if (!any)
            return;
        foreach (var carrier in _units)
        {
            if (carrier.Stats.Sensor is not { } sensor || !carrier.IsAlive || carrier.UnderConstruction || !VisionGrid.IsPlayer(carrier.Owner))
                continue;
            var allies = AllyMask(carrier.Owner);
            var reach = System.Math.Max(sensor.DetectRange, System.Math.Max(sensor.JamRange, sensor.ShadowRange));
            var (cx, cy) = carrier.Position.Cell;
            foreach (var unit in _units)
            {
                if (!unit.IsAlive || unit.Layer != carrier.Layer)
                    continue;
                var (x, y) = unit.Position.Cell;
                // The look-around skips blocks its owner has not explored (0x497C6D).
                if (!InBlockDisc(cx, cy, x, y, reach) || !BlockExplored(carrier.Owner, carrier.Layer, x, y))
                    continue;
                if (sensor.DetectRange > 0 && unit.Owner != carrier.Owner && InBlockDisc(cx, cy, x, y, sensor.DetectRange))
                    unit.DetectedNow |= allies;
                if (IsBuildingLike(unit))
                    continue;
                if (sensor.JamRange > 0 && AreHostile(carrier.Owner, unit.Owner) && InBlockDisc(cx, cy, x, y, sensor.JamRange))
                    unit.JammedWindows |= 1;
                if (sensor.ShadowRange > 0 && SharesVision(carrier.Owner, unit.Owner) && InBlockDisc(cx, cy, x, y, sensor.ShadowRange))
                    unit.HiddenNow |= (ushort)~allies;
            }
        }
    }

    /// <summary>Whether the player has explored any cell of the block of 4 × 4 cells that holds (x, y) (the original keeps it per block).</summary>
    private bool BlockExplored(int player, int layer, int x, int y)
    {
        var vision = VisionFor(layer);
        int bx = x - (x % AuraBlockCells + AuraBlockCells) % AuraBlockCells, by = y - (y % AuraBlockCells + AuraBlockCells) % AuraBlockCells;
        for (var dy = 0; dy < AuraBlockCells; dy++)
        {
            for (var dx = 0; dx < AuraBlockCells; dx++)
            {
                if (vision.IsExplored(player, bx + dx, by + dy))
                    return true;
            }
        }

        return false;
    }

    /// <summary>The players (bit per slot) <paramref name="owner"/> shares its sight with: itself and its allies (the original's player+0x24).</summary>
    private ushort AllyMask(int owner)
    {
        var mask = 0;
        for (var viewer = 0; viewer < VisionGrid.MaxPlayers; viewer++)
        {
            if (SharesVision(owner, viewer))
                mask |= 1 << viewer;
        }

        return (ushort)mask;
    }

    /// <summary>
    /// Whether a shadow generator hides <paramref name="unit"/> from <paramref name="player"/> and no radar, detector or
    /// screamer of the player's side reaches it (it is then invisible to the player and cannot be targeted).
    /// </summary>
    public bool IsHiddenFrom(int player, Unit unit) =>
        VisionGrid.IsPlayer(player) && (unit.HiddenFrom & (1 << player)) != 0 && (unit.DetectedBy & (1 << player)) == 0;

    /// <summary>
    /// For the owner's display (the original marks such a unit, 0x4104C0 → 0x5D4BE9): a shadow generator hides the unit
    /// from somebody, and no player outside its owner's alliance detects it.
    /// </summary>
    public bool IsCloaked(Unit unit)
    {
        if (unit.HiddenFrom == 0 || !VisionGrid.IsPlayer(unit.Owner))
            return false;
        return (unit.DetectedBy & ~AllyMask(unit.Owner) & 0xFFFF) == 0;
    }

    /// <summary>Hidden, detected and jammed marks for <see cref="StateHash"/> (0 while nobody has any, so older games hash as before).</summary>
    private ulong StealthHash()
    {
        ulong hash = 0;
        foreach (var unit in _units)
        {
            if (unit.HiddenNow == 0 && unit.HiddenBefore == 0 && unit.DetectedNow == 0 && unit.DetectedBefore == 0 && unit.JammedWindows == 0 &&
                unit.TeleportDestinationId == 0)
                continue;
            hash = hash * 1099511628211UL + (ulong)unit.Id;
            hash = hash * 1099511628211UL + (ulong)PackStealth(unit);
            hash = hash * 1099511628211UL + (ulong)unit.JammedWindows;
            hash = hash * 1099511628211UL + (ulong)unit.TeleportDestinationId;
        }

        return hash;
    }

    /// <summary>The hidden and detected marks of an entity in one number (world snapshots, hash): 16 bits per mask and window.</summary>
    internal static long PackStealth(Unit unit) =>
        (long)((ulong)unit.HiddenNow | (ulong)unit.HiddenBefore << 16 | (ulong)unit.DetectedNow << 32 | (ulong)unit.DetectedBefore << 48);

    /// <summary>Restores the marks <see cref="PackStealth"/> packed and the jammed windows.</summary>
    internal static void UnpackStealth(Unit unit, long packed, int jammed)
    {
        var bits = (ulong)packed;
        unit.HiddenNow = (ushort)bits;
        unit.HiddenBefore = (ushort)(bits >> 16);
        unit.DetectedNow = (ushort)(bits >> 32);
        unit.DetectedBefore = (ushort)(bits >> 48);
        unit.JammedWindows = jammed & 3;
    }
}
