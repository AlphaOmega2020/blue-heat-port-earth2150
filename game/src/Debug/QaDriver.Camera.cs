using Earth2150.Camera;
using Earth2150.Menu;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "camera": W held moves the camera, Shift + W moves it faster (the keys go through Godot's Input like real
/// ones, since the camera polls held actions); the option "Maximaler Zoom" stops the mouse wheel's zoom there; the
/// option "Nebel des Krieges: Aus" shows the enemy. Screenshots: camera_zoom_limit, camera_fog_off.
/// </summary>
public partial class QaDriver
{
    private async Task CameraScenario()
    {
        if (!await RequireGame())
            return;

        var centre = _camera.Bounds.GetCenter();
        var start = new Vector3(centre.X, 0, centre.Y);

        var normal = await HoldForward(start, shift: false);
        var fast = await HoldForward(start, shift: true);
        Check("W moves the camera", normal > 3f, $"{normal:0.0}");
        Check("Shift + W moves it faster", fast > normal * 1.8f, $"{normal:0.0} → {fast:0.0}");

        // Zoom limit: wheel out far beyond it, the camera stops there; back to 100 % it zooms further.
        var limit = 120f;
        GameSettings.CameraMaxDistance = limit;
        GameSettings.Apply(display: false);
        _camera.LookAtPoint(start, 40);
        var screen = GetViewport().GetVisibleRect().Size / 2;
        for (var i = 0; i < 25; i++)
        {
            MouseButtonEvent(screen, MouseButton.WheelDown, true);
            MouseButtonEvent(screen, MouseButton.WheelDown, false);
            await Frames(1);
        }

        await Frames(60);
        Check("zoom stops at the option's limit", Mathf.Abs(_camera.Distance - limit) < 2f, $"{_camera.Distance:0.0} of {limit}");
        await Shot("zoom_limit");
        GameSettings.CameraMaxDistance = RtsCamera.FarthestZoom;
        GameSettings.Apply(display: false);
        for (var i = 0; i < 10; i++)
        {
            MouseButtonEvent(screen, MouseButton.WheelDown, true);
            MouseButtonEvent(screen, MouseButton.WheelDown, false);
            await Frames(1);
        }

        await Frames(60);
        Check("zoom goes further at 100 %", _camera.Distance > limit + 20f, $"{_camera.Distance:0.0}");

        // Fog of war off (option): every unit shown, on again afterwards.
        var fogBefore = FogOfWar.Enabled;
        int HiddenEnemies() => _world.Units.Count(u => u.IsAlive && u.Layer == 0 && u.Owner != _player && _world.AreHostile(_player, u.Owner) && !_view.IsShown(u.Id));
        var hiddenBefore = HiddenEnemies();
        GameSettings.FogOfWarOff = true;
        GameSettings.ApplyWorld();
        await Frames(5);
        var hiddenAfter = HiddenEnemies();
        Check("fog of war off shows the enemy", !FogOfWar.Enabled && (hiddenAfter < hiddenBefore || hiddenBefore == 0), $"enabled {FogOfWar.Enabled}, hidden enemies {hiddenBefore} → {hiddenAfter}");
        await Shot("fog_off");
        // "Nur Minikarte": the world stays clear, the minimap keeps the fog and leaves the hidden enemies out.
        GameSettings.FogOfWarKeepMinimap = true;
        GameSettings.ApplyWorld();
        await Frames(5);
        var mapHidden = _world.Units.Count(u => u.IsAlive && u.Layer == 0 && u.Owner != _player && _world.AreHostile(_player, u.Owner) && !_view.IsShownOnMinimap(u));
        Check("minimap keeps the fog", !FogOfWar.Enabled && _view.Fog?.MinimapOverlay != null && HiddenEnemies() == 0 && (mapHidden > 0 || hiddenBefore == 0),
            $"world hidden {HiddenEnemies()}, minimap hidden {mapHidden} of {hiddenBefore}");
        await Shot("fog_minimap_only");
        GameSettings.FogOfWarOff = false;
        GameSettings.FogOfWarKeepMinimap = false;
        GameSettings.ApplyWorld();
        await Frames(5);
        Check("fog of war back on", FogOfWar.Enabled == fogBefore && (_view.Fog?.MinimapOverlay != null) == fogBefore);

        // Over deep water at the closest zoom the camera stays above the surface (the water isn't drawn from below).
        if (GetTree().CurrentScene?.GetNodeOrNull<TerrainRenderer>("Terrain") is { } terrain)
        {
            Vector3? deep = null;
            var b = _camera.Bounds;
            for (var gz = 0.1f; gz < 0.95f && deep == null; gz += 0.05f)
            {
                for (var gx = 0.1f; gx < 0.95f && deep == null; gx += 0.05f)
                {
                    float x = b.Position.X + gx * b.Size.X, z = b.Position.Y + gz * b.Size.Y;
                    if (terrain.SampleWater(x, z) > terrain.SampleHeight(x, z) + 2f)
                        deep = new Vector3(x, 0, z);
                }
            }

            if (deep is { } spot)
            {
                _camera.LookAtPoint(spot, _camera.MinDistance);
                for (var i = 0; i < 20; i++)
                {
                    MouseButtonEvent(GetViewport().GetVisibleRect().Size / 2, MouseButton.WheelUp, true);
                    MouseButtonEvent(GetViewport().GetVisibleRect().Size / 2, MouseButton.WheelUp, false);
                    await Frames(1);
                }

                await Frames(40);
                var eye = _camera.Camera.GlobalPosition;
                var surface = terrain.SampleWater(eye.X, eye.Z);
                Check("camera stays above deep water at the closest zoom", eye.Y > surface && _camera.GlobalPosition.Y >= terrain.SampleWater(spot.X, spot.Z) - 0.01f,
                    $"eye {eye.Y:0.00} over water {surface:0.00}, focus {_camera.GlobalPosition.Y:0.00}");
                await Shot("over_water");
            }
        }
    }

    /// <summary>Holds W (with Shift if asked) for half a second from <paramref name="start"/>; returns how far the camera went.</summary>
    private async Task<float> HoldForward(Vector3 start, bool shift)
    {
        _camera.LookAtPoint(start, 40);
        await Frames(10);
        var before = _camera.GlobalPosition;
        if (shift)
            Input.ParseInputEvent(new InputEventKey { Keycode = Godot.Key.Shift, PhysicalKeycode = Godot.Key.Shift, Pressed = true, ShiftPressed = true });
        Input.ParseInputEvent(new InputEventKey { Keycode = Godot.Key.W, PhysicalKeycode = Godot.Key.W, Pressed = true, ShiftPressed = shift });
        await Frames(30);
        Input.ParseInputEvent(new InputEventKey { Keycode = Godot.Key.W, PhysicalKeycode = Godot.Key.W, Pressed = false, ShiftPressed = shift });
        if (shift)
            Input.ParseInputEvent(new InputEventKey { Keycode = Godot.Key.Shift, PhysicalKeycode = Godot.Key.Shift, Pressed = false });
        await Frames(30);
        var after = _camera.GlobalPosition;
        return new Vector2(after.X - before.X, after.Z - before.Z).Length();
    }
}
