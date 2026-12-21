using Earth2150.Camera;
using Earth2150.UI;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "compass": the HUD compass shows what the camera shows. For views from straight down to the flattest the
/// camera allows, at several headings, and on every frame while the view turns (E held), tilts (F held), is dragged with
/// the middle mouse button and zooms (wheel), the compass's drawn heading and tilt are compared with the camera's own
/// projection of the ground at the centre of the screen (which is where the compass's disc lies): the needle must point
/// where north is on the screen and the disc must be squashed like a ground circle there. A click on the compass faces
/// north. Screenshots: compass_topdown/default/low/flattest (whole screen), compass_strip (the compass at the four tilts,
/// enlarged).
/// </summary>
public partial class QaDriver
{
    private async Task CompassScenario()
    {
        if (!await RequireGame())
            return;
        var compass = Find<HudCompass>(GetTree().CurrentScene);
        Check("compass in the HUD", compass != null);
        Check("no Earth in the HUD of a skirmish", Find<HudGlobe>(GetTree().CurrentScene) == null);
        if (compass == null)
            return;
        var centre = _camera.Bounds.GetCenter();
        var focus = new Vector3(centre.X, 0, centre.Y);
        var crops = new List<Image>();
        var shown = new Dictionary<string, float>();

        // From straight down (far, tilted up: 89°) to the flattest the camera allows (closest, tilted down: 8°).
        var views = new (string Name, float Yaw, float Tilt, float Distance)[]
        {
            ("topdown", 0f, 0.6f, RtsCamera.FarthestZoom),
            ("default", 35f, 0f, 40f),
            ("low", -120f, -0.35f, 16f),
            ("flattest", 200f, -0.6f, 3f),
        };
        foreach (var (name, yaw, tilt, distance) in views)
        {
            _camera.RestoreView((focus, distance, Mathf.DegToRad(yaw), tilt));
            await Frames(45);
            CheckCompass(compass, name);
            shown[name] = Mathf.RadToDeg(compass.ShownTilt);
            if (Crop(compass) is { } crop)
                crops.Add(crop);
            await Shot(name);
        }

        SaveStrip(crops, "strip");
        // The old drawing stopped squashing at sin(tilt) = 0.42 (about 25°); the camera goes from 89° down to 8°.
        Check("compass shows the whole tilt range", shown["topdown"] > 85f && shown["flattest"] < 20f,
            string.Join(", ", shown.Select(p => $"{p.Key} {p.Value:0.0}°")));

        // While the view moves: the compass follows on every frame.
        _camera.RestoreView((focus, 40f, 0f, 0f));
        await Frames(20);
        await WhileHolding(Godot.Key.E, compass, "turning (E held)");
        await WhileHolding(Godot.Key.F, compass, "tilting (F held)");
        await WhileHolding(Godot.Key.R, compass, "tilting back (R held)");
        await WhileDragging(compass);
        await WhileZooming(compass);

        // A click on the compass faces north (and back to the zoom's own tilt).
        _camera.RestoreView((focus, 30f, Mathf.DegToRad(-140), -0.4f));
        await Frames(10);
        await ClickControl(compass);
        await Frames(90);
        var (heading, _) = compass.CameraOrientation() ?? (float.NaN, float.NaN);
        Check("click on the compass faces north", Mathf.Abs(Mathf.AngleDifference(heading, 0)) < Mathf.DegToRad(0.5f) &&
                                                 Mathf.Abs(Mathf.AngleDifference(compass.ShownHeading, 0)) < Mathf.DegToRad(0.5f),
            $"camera {Mathf.RadToDeg(heading):0.0}°, compass {Mathf.RadToDeg(compass.ShownHeading):0.0}°");
        CheckCompass(compass, "after facing north");
        await Shot("north");
    }

    /// <summary>
    /// How far the compass is from the camera: the angle between the needle and north on the screen (degrees), the
    /// difference of the disc's squash from a ground circle's at the screen's centre, and the tilts in degrees.
    /// </summary>
    private (float Needle, float Squash, float ShownTilt, float ViewTilt) CompassError(HudCompass compass)
    {
        var camera = _camera.Camera;
        var focus = _camera.GlobalPosition;
        // Central differences around the focus (the screen's centre), small against the distance.
        var step = Mathf.Max(_camera.Distance * 0.01f, 0.01f);
        Vector2 Screen(Vector3 d) => (camera.UnprojectPosition(focus + d * step) - camera.UnprojectPosition(focus - d * step)) / 2f;
        var north = Screen(new Vector3(0, 0, -1));
        var east = Screen(new Vector3(1, 0, 0));
        // A ground circle becomes an ellipse with the axes of [east north]'s singular values: minor / major = sin(tilt).
        float a = east.X, b = north.X, c = east.Y, d = north.Y;
        var s1 = a * a + b * b + c * c + d * d;
        var det = Mathf.Abs(a * d - b * c);
        var root = Mathf.Sqrt(Mathf.Max(s1 * s1 - 4 * det * det, 0));
        var major = Mathf.Sqrt((s1 + root) / 2);
        var minor = Mathf.Sqrt(Mathf.Max((s1 - root) / 2, 0));
        var viewSquash = major > 0 ? minor / major : 0;
        var needle = CompassGeometry.NeedleTip(compass.ShownHeading, compass.ShownTilt);
        var needleError = Mathf.RadToDeg(Mathf.Abs(Mathf.AngleDifference(needle.Angle(), north.Angle())));
        return (needleError, Mathf.Abs(CompassGeometry.Squash(compass.ShownTilt) - viewSquash), Mathf.RadToDeg(compass.ShownTilt),
            Mathf.RadToDeg(Mathf.Asin(Mathf.Clamp(viewSquash, 0, 1))));
    }

    private void CheckCompass(HudCompass compass, string name)
    {
        var (needle, squash, shown, view) = CompassError(compass);
        Check($"compass needle points to the view's north ({name})", needle < 1f, $"off by {needle:0.00}°, heading {CompassGeometry.Bearing(compass.ShownHeading)}°");
        // Near straight down sin() is flat, so the tilt in degrees is compared below 75° only (the squash everywhere).
        Check($"compass disc tilts like the view ({name})", squash < 0.01f && (view > 75f || Mathf.Abs(shown - view) < 1f),
            $"compass {shown:0.0}°, view {view:0.0}°, squash off by {squash:0.0000}");
    }

    /// <summary>Holds a key for half a second and compares compass and camera on every frame.</summary>
    private async Task WhileHolding(Key key, HudCompass compass, string name)
    {
        var before = compass.CameraOrientation();
        Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true });
        var worst = await WorstWhile(compass, 30);
        Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = false });
        await Frames(20);
        var after = compass.CameraOrientation();
        ReportWorst(name, worst, before, after);
    }

    /// <summary>Middle mouse drag (turn and tilt) across the screen.</summary>
    private async Task WhileDragging(HudCompass compass)
    {
        var at = GetViewport().GetVisibleRect().Size * new Vector2(0.45f, 0.4f);
        var before = compass.CameraOrientation();
        Motion(at);
        MouseButtonEvent(at, MouseButton.Middle, true);
        var worst = (Needle: 0f, Squash: 0f, Tilt: 0f);
        for (var i = 0; i < 30; i++)
        {
            at += new Vector2(9, 4);
            Push(new InputEventMouseMotion { Position = at, GlobalPosition = at, Relative = new Vector2(9, 4), ButtonMask = MouseButtonMask.Middle });
            await Frames(1);
            worst = Worse(worst, CompassError(compass));
        }

        MouseButtonEvent(at, MouseButton.Middle, false);
        worst = Worse(worst, await WorstWhile(compass, 20));
        ReportWorst("dragging with the middle button", worst, before, compass.CameraOrientation());
    }

    /// <summary>Mouse wheel zooming in: the zoom changes the tilt too.</summary>
    private async Task WhileZooming(HudCompass compass)
    {
        var at = GetViewport().GetVisibleRect().Size / 2;
        var before = compass.CameraOrientation();
        var worst = (Needle: 0f, Squash: 0f, Tilt: 0f);
        for (var i = 0; i < 8; i++)
        {
            MouseButtonEvent(at, MouseButton.WheelUp, true);
            MouseButtonEvent(at, MouseButton.WheelUp, false);
            worst = Worse(worst, await WorstWhile(compass, 3));
        }

        worst = Worse(worst, await WorstWhile(compass, 30));
        ReportWorst("zooming with the wheel", worst, before, compass.CameraOrientation());
    }

    private async Task<(float Needle, float Squash, float Tilt)> WorstWhile(HudCompass compass, int frames)
    {
        var worst = (Needle: 0f, Squash: 0f, Tilt: 0f);
        for (var i = 0; i < frames; i++)
        {
            await Frames(1);
            worst = Worse(worst, CompassError(compass));
        }

        return worst;
    }

    private static (float Needle, float Squash, float Tilt) Worse((float Needle, float Squash, float Tilt) worst, (float Needle, float Squash, float ShownTilt, float ViewTilt) e) =>
        (Mathf.Max(worst.Needle, e.Needle), Mathf.Max(worst.Squash, e.Squash), Mathf.Max(worst.Tilt, e.ViewTilt > 75f ? 0f : Mathf.Abs(e.ShownTilt - e.ViewTilt)));

    private static (float Needle, float Squash, float Tilt) Worse((float Needle, float Squash, float Tilt) a, (float Needle, float Squash, float Tilt) b) =>
        (Mathf.Max(a.Needle, b.Needle), Mathf.Max(a.Squash, b.Squash), Mathf.Max(a.Tilt, b.Tilt));

    private void ReportWorst(string name, (float Needle, float Squash, float Tilt) worst, (float Heading, float Tilt)? before, (float Heading, float Tilt)? after)
    {
        var moved = before is { } b && after is { } a &&
                    (Mathf.Abs(Mathf.AngleDifference(a.Heading, b.Heading)) > Mathf.DegToRad(2) || Mathf.Abs(a.Tilt - b.Tilt) > Mathf.DegToRad(1));
        var change = before is { } b2 && after is { } a2
            ? $"heading {CompassGeometry.Bearing(b2.Heading)}° → {CompassGeometry.Bearing(a2.Heading)}°, tilt {CompassGeometry.TiltDegrees(b2.Tilt)}° → {CompassGeometry.TiltDegrees(a2.Tilt)}°"
            : "no camera";
        Check($"compass follows the camera while {name}", moved && worst.Needle < 1f && worst.Squash < 0.01f && worst.Tilt < 1f,
            $"{change}; worst needle {worst.Needle:0.00}°, squash {worst.Squash:0.0000}, tilt {worst.Tilt:0.00}°");
    }

    /// <summary>A control on the screen (a little around it), or null without a frame.</summary>
    private Image? Crop(Control control)
    {
        var image = GetViewport().GetTexture().GetImage();
        if (image == null || image.IsEmpty())
            return null;
        var rect = control.GetGlobalRect().Grow(6).Intersection(new Rect2(0, 0, image.GetWidth(), image.GetHeight()));
        return image.GetRegion(new Rect2I((Vector2I)rect.Position.Floor(), (Vector2I)rect.Size.Ceil()));
    }

    /// <summary>The crops side by side, enlarged twice, as "scenario_name.png".</summary>
    private void SaveStrip(List<Image> crops, string name)
    {
        if (crops.Count == 0)
            return;
        var width = crops.Sum(c => c.GetWidth());
        var height = crops.Max(c => c.GetHeight());
        var strip = Image.CreateEmpty(width, height, false, crops[0].GetFormat());
        strip.Fill(new Color(0.1f, 0.1f, 0.1f));
        var x = 0;
        foreach (var crop in crops)
        {
            strip.BlitRect(crop, new Rect2I(0, 0, crop.GetWidth(), crop.GetHeight()), new Vector2I(x, 0));
            x += crop.GetWidth();
        }

        strip.Resize(width * 2, height * 2, Image.Interpolation.Nearest);
        var path = System.IO.Path.Combine(_out, $"{_scenario}_{name}.png");
        strip.SavePng(path);
        _shots++;
        GD.Print($"QA SHOT {path}");
    }
}
