using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;

namespace Earth2150.UI;

/// <summary>
/// Which arrows of the original's edge grid a cell shows (UI.EdgeGridOverlay). The original draws two quads on every cell with
/// frames of Textures\Arrows.tex, the frame being a mask of four open edges (Earth2150.exe 0x612F30, 0x615A90 surface, 0x60D7A0
/// underground): the first quad as the texture lies, from the cell's own edge bits (bit 1 north, 2 west, 4 north-west, 8 north-east:
/// frame 1 draws a line from the centre to the north edge); the second turned by 180°, from the neighbours' bits that are the cell's
/// south, east, south-east and south-west edges. Here an arrow is a step a ground unit standing on the cell can take, by the
/// simulation's own rule (<see cref="SimWorld.CanStepTo"/>), so the grid shows what the units obey. Pure: no Godot.
/// </summary>
public static class EdgeGridMasks
{
    /// <summary>The frame of the quad facing north: bit 1 north, 2 west, 4 north-west, 8 north-east open; 0 draws nothing.</summary>
    public static int North(NavGrid nav, int x, int y) =>
        !nav.IsPassable(x, y, MovementClass.Ground)
            ? 0
            : Bit(nav, x, y, 0, -1, 1) | Bit(nav, x, y, -1, 0, 2) | Bit(nav, x, y, -1, -1, 4) | Bit(nav, x, y, 1, -1, 8);

    /// <summary>The frame of the quad turned by 180°: bit 1 south, 2 east, 4 south-east, 8 south-west open; 0 draws nothing.</summary>
    public static int South(NavGrid nav, int x, int y) =>
        !nav.IsPassable(x, y, MovementClass.Ground)
            ? 0
            : Bit(nav, x, y, 0, 1, 1) | Bit(nav, x, y, 1, 0, 2) | Bit(nav, x, y, 1, 1, 4) | Bit(nav, x, y, -1, 1, 8);

    private static int Bit(NavGrid nav, int x, int y, int dx, int dy, int bit) =>
        SimWorld.CanStepTo(nav, MovementClass.Ground, (x, y), x + dx, y + dy) ? bit : 0;
}
