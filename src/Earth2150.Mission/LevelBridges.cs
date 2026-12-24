using Earth2150.Formats.Mis;
using Earth2150.Simulation.Navigation;

namespace Earth2150.Mission;

/// <summary>The bridges a level lays, for the game's level loader and the headless one the tests use.</summary>
public static class LevelBridges
{
    /// <summary>
    /// Lays a level's bridge piece on the grid as a deck: its height, and for an end piece (the MIS record's part 0 north, 1 south, 2 west,
    /// 3 east) the way out, which stays open whatever lies beyond (<see cref="NavGrid.SetDeck(int, int, bool, int, int)"/>). A cell outside
    /// the map is left alone.
    /// </summary>
    public static void Lay(NavGrid nav, MisBridge bridge) => nav.SetDeck(bridge.X, bridge.Y, true, bridge.DeckHeight, bridge.Part);
}
