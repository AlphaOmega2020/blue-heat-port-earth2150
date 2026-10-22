using Earth2150.Scripting;
using Earth2150.Simulation.Scripting;

namespace Earth2150.Mission;

/// <summary>
/// The computer-player configuration natives of the <c>player</c> class (EnableAI, EnableAIFeatures(2), platoon sizes
/// and counts, attack frequency, preferred enemy, points, preference list), recorded into the player's
/// <see cref="AiDirectives"/>. Shared by the mission host (<see cref="MissionScriptHost"/>) and the host of the
/// computer-player scripts outside missions (<see cref="AiPlayerScriptHost"/>). The calls that name units (Attack,
/// AddToMainTargetList) need the mission's handle resolution and stay in the mission host.
/// </summary>
public static class AiConfigNatives
{
    /// <summary>Native names handled here.</summary>
    public static IReadOnlyList<string> Names { get; } =
    [
        "EnableAI", "EnableAIFeatures", "EnableAIFeatures2", "ChooseEnemy", "GetMainEnemy",
        "SetMaxTankPlatoonSize", "SetMaxShipPlatoonSize", "SetMaxHelicopterPlatoonSize",
        "SetNumberOfOffensiveTankPlatoons", "SetNumberOfOffensiveShipPlatoons", "SetNumberOfOffensiveHelicopterPlatoons",
        "SetNumberOfDefensiveTankPlatoons", "SetNumberOfDefensiveShipPlatoons", "SetNumberOfDefensiveHelicopterPlatoons",
        "SetMaxAttackFrequency", "GetMaxAttackFrequency", "SetPointToAssemble", "SetPointToGuard", "SetPointToAvoid",
        "SetPointToQuarter", "AddToPreferenceList", "ClearPreferenceList",
    ];

    /// <summary>Handles one configuration native called on player <paramref name="script"/>; false if it is not one.</summary>
    public static bool TryHandle(in NativeCall c, PlayerScriptState script, out int result)
    {
        result = 0;
        var ai = script.Ai;
        switch (c.Name)
        {
            case "EnableAI":
                ai.SetEnabled(c.Arg(0) != 0);
                return true;
            case "EnableAIFeatures":
                ai.SetFeatures((uint)c.Arg(0), c.Arg(1) != 0);
                return true;
            case "EnableAIFeatures2":
                ai.SetFeatures2((uint)c.Arg(0), c.Arg(1) != 0);
                return true;
            case "ChooseEnemy":
                ai.SetEnemy(MissionHandles.IsPlayer(c.Arg(0)) ? MissionHandles.PlayerOf(c.Arg(0)) : null);
                return true;
            case "GetMainEnemy":
                result = ai.Enemy is { } enemy ? MissionHandles.Player(enemy) : 0;
                return true;
            case "SetMaxTankPlatoonSize":
                ai.SetPlatoonSizes(tank: c.Arg(0));
                return true;
            case "SetMaxShipPlatoonSize":
                ai.SetPlatoonSizes(ship: c.Arg(0));
                return true;
            case "SetMaxHelicopterPlatoonSize":
                ai.SetPlatoonSizes(helicopter: c.Arg(0));
                return true;
            case "SetNumberOfOffensiveTankPlatoons":
                ai.SetOffensivePlatoons(tank: c.Arg(0));
                return true;
            case "SetNumberOfOffensiveShipPlatoons":
                ai.SetOffensivePlatoons(ship: c.Arg(0));
                return true;
            case "SetNumberOfOffensiveHelicopterPlatoons":
                ai.SetOffensivePlatoons(helicopter: c.Arg(0));
                return true;
            case "SetNumberOfDefensiveTankPlatoons":
                ai.SetDefensivePlatoons(tank: c.Arg(0));
                return true;
            case "SetNumberOfDefensiveShipPlatoons":
                ai.SetDefensivePlatoons(ship: c.Arg(0));
                return true;
            case "SetNumberOfDefensiveHelicopterPlatoons":
                ai.SetDefensivePlatoons(helicopter: c.Arg(0));
                return true;
            case "SetMaxAttackFrequency":
                ai.SetMaxAttackFrequency(c.Arg(0));
                return true;
            case "GetMaxAttackFrequency":
                result = ai.MaxAttackFrequency;
                return true;
            case "SetPointToAssemble" or "SetPointToGuard" or "SetPointToAvoid" or "SetPointToQuarter":
            {
                var kind = c.Name switch
                {
                    "SetPointToAssemble" => AiPointKind.Assemble,
                    "SetPointToGuard" => AiPointKind.Guard,
                    "SetPointToAvoid" => AiPointKind.Avoid,
                    _ => AiPointKind.Quarter,
                };
                ai.SetPoint(kind, c.Arg(0), c.Arg(1), c.Arg(2), c.Arg(3));
                return true;
            }
            case "AddToPreferenceList":
                ai.AddPreferredBuildingType(c.Arg(0));
                return true;
            case "ClearPreferenceList":
                ai.ClearPreferredBuildingTypes();
                return true;
            default:
                return false;
        }
    }
}
