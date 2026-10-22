using Earth2150.Simulation.Scripting;

namespace Earth2150.Mission;

/// <summary>
/// Per-level set-up fixes for campaign missions that the remake's defaults would make unwinnable, applied once before
/// the script's first tick (the script can still change everything). Each entry says why; see docs/formats/ECO.md,
/// "Mission playability".
/// </summary>
public sealed partial class MissionRuntime
{
    private static readonly Dictionary<string, Action<MissionRuntime>> Fixups = new(StringComparer.OrdinalIgnoreCase)
    {
        // !244 (ED, "Australien"): the MIS places the ion cannon prototype and its escort in the tunnels among 32 UCS units
        // of player 4, which the script never addresses (no relation, AI switched off). With the default enmity they
        // destroy the escort in one second and the prototype within five, and Timer0 ends the mission as lost at
        // tick 100. The original evidently let the escort leave: player 4 starts neutral to the ED player.
        ["!244"] = rt =>
        {
            rt.World.Scripting.SetRelation(2, 4, Relation.Neutral);
            rt.World.Scripting.SetRelation(4, 2, Relation.Neutral);
        },
    };

    /// <summary>Levels with a set-up fix (for reports).</summary>
    public static IReadOnlyCollection<string> FixedLevels => Fixups.Keys;

    private void ApplyFixups()
    {
        if (Entry is not { IsBase: false } || !Fixups.TryGetValue(LevelId, out var fix))
            return;
        fix(this);
        Log($"Mission {LevelId}: set-up fix applied (see docs/formats/ECO.md, Mission playability).");
    }
}
