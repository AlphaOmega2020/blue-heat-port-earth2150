using Earth2150.Controls;
using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "edgegrid": the original's edge grid (UI.EdgeGridOverlay). Alt+G held shows it, as in the original; releasing
/// Alt hides it although G is still down; the minimap's „Wege“ switch keeps it on. The quads drawn are the steps the simulation's
/// own rule allows around the camera, counted here without the overlay's code; showing it changes no state, gives no order and
/// allocates nothing while nothing changes. Underground it shows the tunnels' grid. Screenshots: edgegrid_surface,
/// edgegrid_underground.
/// </summary>
public partial class QaDriver
{
    private async Task EdgeGridScenario()
    {
        if (!await RequireGame())
            return;
        await Frames(10);
        Check("edge grid hidden at the start", !_hud.EdgeGridShown && _hud.EdgeGrid is { Visible: false });
        Check("„Wege“ switch on the minimap", _hud.EdgeGridButton is { } b && b.IsVisibleInTree(), _hud.EdgeGridButton switch { null => "none", { Visible: false } => "hidden", _ => "" });
        if (BuildAnchor() is { } anchor)
            Look(anchor, 26);
        await Frames(10);

        // Alt+G held, as the original's 0x483C70 tests it: key and modifier down.
        var orders = _orders.Count;
        HoldKey(Godot.Key.Alt, true);
        HoldKey(Godot.Key.G, true, alt: true);
        await Frames(5);
        var grid = _hud.EdgeGrid;
        Check("Alt+G held shows the grid", _hud.EdgeGridShown && grid is { Visible: true });
        if (grid != null)
        {
            CheckEdgeGridQuads(grid, SimWorld.SurfaceLayer);
            CheckEdgeGridChangesNothing(grid);
        }

        await Shot("surface");
        Check("holding gives no order", _orders.Count == orders, OrderNames());

        // Alt released first: hidden at once, as in the original (both keys are tested every frame).
        HoldKey(Godot.Key.Alt, false);
        await Frames(3);
        Check("Alt released hides the grid", !_hud.EdgeGridShown && grid is { Visible: false });
        HoldKey(Godot.Key.G, false);
        await Frames(3);
        Check("G alone does not show it", !_hud.EdgeGridShown);

        // The minimap's switch keeps it on.
        await ClickControl(_hud.EdgeGridButton);
        await Frames(30);
        Check("„Wege“ keeps the grid on", _hud.EdgeGridShown && _hud.EdgeGridButton is { ButtonPressed: true });

        // Underground: the tunnels' grid.
        if (LayerView.Active is { } layers)
        {
            Key(InputBindings.PrimaryKey(KeyActions.ToggleLayer));
            Check("U switches to the underground", await Until(() => LayerView.IsUnderground, 60));
            layers.SetUnderground(true, instant: true); // ends the dip to black, for the screenshot
            await Frames(40);
            if (grid != null)
            {
                Check("underground grid drawn for the underground layer", grid.Layer == SimWorld.UndergroundLayer, $"layer {grid.Layer}");
                CheckEdgeGridQuads(grid, SimWorld.UndergroundLayer);
            }

            // Nothing underground is explored yet, and the fog dims the arrows with the floor: lifted for the picture.
            var fog = FogOfWar.Enabled;
            FogOfWar.Enabled = false;
            await Frames(5);
            await Shot("underground");
            FogOfWar.Enabled = fog;
            layers.SetUnderground(false, instant: true);
            await Frames(10);
        }

        await ClickControl(_hud.EdgeGridButton);
        await Frames(5);
        Check("„Wege“ off hides the grid", !_hud.EdgeGridShown && _hud.EdgeGridButton is { ButtonPressed: false });
    }

    private void HoldKey(Key key, bool pressed, bool alt = false) =>
        Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = pressed, AltPressed = alt || (key == Godot.Key.Alt && pressed) });

    /// <summary>The quads drawn are the steps the simulation allows from the passable cells of the window, counted here directly.</summary>
    private void CheckEdgeGridQuads(EdgeGridOverlay grid, int layer)
    {
        var nav = _world.NavFor(layer);
        var (x0, y0, x1, y1) = grid.Window;
        int expected = 0, steps = 0;
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                if (!nav.IsPassable(x, y, MovementClass.Ground))
                    continue;
                bool north = false, south = false;
                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if ((dx == 0 && dy == 0) || !SimWorld.CanStepTo(nav, MovementClass.Ground, (x, y), x + dx, y + dy))
                            continue;
                        steps++;
                        if (dy < 0 || (dy == 0 && dx < 0))
                            north = true;
                        else
                            south = true;
                    }
                }

                expected += (north ? 1 : 0) + (south ? 1 : 0);
            }
        }

        var vertices = 0;
        if (grid.GetNode<MeshInstance3D>("Arrows").Mesh is ArrayMesh mesh)
        {
            for (var s = 0; s < mesh.GetSurfaceCount(); s++)
                vertices += mesh.SurfaceGetArrayLen(s);
        }

        Check($"grid draws the simulation's steps (layer {layer})", grid.QuadCount == expected && vertices == 6 * expected && (layer != SimWorld.SurfaceLayer || expected > 0),
            $"quads {grid.QuadCount}, vertices {vertices}, expected {expected} from {steps} steps in {grid.Window}");
    }

    /// <summary>A rebuild changes no state, and showing an unchanged grid allocates nothing.</summary>
    private void CheckEdgeGridChangesNothing(EdgeGridOverlay grid)
    {
        var focus = _camera.SaveView().Focus;
        var hash = _world.StateHash();
        var version = _world.Nav.Version;
        grid.Show(true, SimWorld.SurfaceLayer, focus + new Vector3(100, 0, 100)); // another window: a rebuild
        grid.Show(true, SimWorld.SurfaceLayer, focus);
        Check("a rebuild changes no state", _world.StateHash() == hash && _world.Nav.Version == version);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
            grid.Show(true, SimWorld.SurfaceLayer, focus);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check("an unchanged grid allocates nothing per frame", allocated == 0, $"{allocated} bytes in 100 frames");
    }
}
