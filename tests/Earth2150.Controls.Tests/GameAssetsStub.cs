using Earth2150.Formats.Par;

namespace Earth2150.Core;

/// <summary>
/// Stands in for the game's GameAssets (game/src/Core, which needs the engine and the player's installation) in the linked
/// World/SolarPanelPose: only its <c>TurnRateOf</c> reads the rules through it, and the tests give the pose its turn rate.
/// </summary>
internal static class GameAssets
{
    public static ParDatabase Rules => throw new InvalidOperationException("The tests do not read the original's rules.");
}
