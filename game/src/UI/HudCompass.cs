using Earth2150.Camera;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The original's compass in the top-right corner, drawn from the faction's own <c>Interface\compass{ED,UCS,LC}.tex</c>
/// (frame 0 the dial, frame 1 the needle). It shows the camera's real orientation 1:1, read from the Camera3D itself
/// (after zoom, tilt, turn and the ground clearance): the needle points to the map's north as the view turns, and the
/// whole compass lies on the ground like a disc seen from the camera, squashed to sin(tilt) with its rim showing below,
/// over the camera's whole range from straight down to its flattest angle (<see cref="CompassGeometry"/>). The original's
/// camera tilted less; the old drawing stopped squashing at its range. A click turns the view back to north; the
/// tooltip names the heading and tilt in degrees.
/// </summary>
public partial class HudCompass : Control
{
    /// <summary>Size at 1080p; scaled with the HUD.</summary>
    public const float BaseSize = 132f;

    public required RtsCamera Camera { get; init; }
    public ParFaction Faction { get; init; } = ParFaction.ED;

    /// <summary>Heading drawn last (radians: 0 north, growing as the view turns west); NaN before the first draw.</summary>
    public float ShownHeading { get; private set; } = float.NaN;

    /// <summary>Tilt drawn last (radians below the horizon: π/2 straight down); NaN before the first draw.</summary>
    public float ShownTilt { get; private set; } = float.NaN;

    private Texture2D? _dial, _needle;
    private bool _hover;

    public override void _Ready()
    {
        // The UCS compass ships twice; the plain one (compassUCS) matches the solid and the default interface.
        var file = $"Interface\\compass{Faction switch { ParFaction.UCS => "UCS", ParFaction.LC => "LC", _ => "ED" }}.tex";
        _dial = GameAssets.GetTexture(file, 0);
        _needle = GameAssets.GetTexture(file, 1);
        MouseFilter = MouseFilterEnum.Stop;
        MouseDefaultCursorShape = CursorShape.PointingHand;
        TooltipText = UiText.L("Kompass: Klick richtet die Ansicht nach Norden aus");
        MouseEntered += () => { _hover = true; QueueRedraw(); };
        MouseExited += () => { _hover = false; QueueRedraw(); };
        // After the camera has moved this frame (RtsCamera runs at the default priority), so the disc never lags behind.
        ProcessPriority = 100;
    }

    /// <summary>The camera's orientation now (heading, tilt), or null while it has no Camera3D in the tree.</summary>
    public (float Heading, float Tilt)? CameraOrientation() =>
        Camera.Camera is { } camera && IsInstanceValid(camera) && camera.IsInsideTree()
            ? CompassGeometry.Orientation(camera.GlobalTransform.Basis)
            : null;

    public override void _Process(double delta)
    {
        // Redraw only when the view turned or tilted noticeably.
        if (CameraOrientation() is not { } now)
            return;
        if (float.IsNaN(ShownHeading) || Mathf.Abs(Mathf.AngleDifference(ShownHeading, now.Heading)) > 0.002f || Mathf.Abs(now.Tilt - ShownTilt) > 0.002f)
            QueueRedraw();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
        {
            Camera.ResetRotation();
            AcceptEvent();
        }
    }

    /// <summary>The click hint, and the view's heading and tilt in degrees.</summary>
    public override string _GetTooltip(Vector2 atPosition)
    {
        var text = UiText.L("Kompass: Klick richtet die Ansicht nach Norden aus");
        if (CameraOrientation() is { } now)
            text += "\n" + UiText.F("Blickrichtung {0}° (0° = Norden) · Neigung {1}° (90° = von oben)", CompassGeometry.Bearing(now.Heading), CompassGeometry.TiltDegrees(now.Tilt));
        return text;
    }

    public override void _Draw()
    {
        if (CameraOrientation() is not { } now)
            return;
        ShownHeading = now.Heading;
        ShownTilt = now.Tilt;
        var layout = CompassGeometry.Layout(Mathf.Min(Size.X, Size.Y), now.Tilt);
        var centre = Size / 2f + new Vector2(0, layout.FaceOffsetY);
        var rect = new Rect2(-layout.Radius, -layout.Radius, layout.Radius * 2, layout.Radius * 2);
        var squash = new Vector2(1f, layout.Squash);
        var tint = _hover ? new Color(1.15f, 1.15f, 1.15f) : Colors.White;

        if (_dial != null)
        {
            // The rim: the dial stacked under the face, darker towards the bottom, so a flat view shows a solid disc
            // from the side instead of a line.
            var steps = Mathf.CeilToInt(layout.Rim);
            for (var i = steps; i >= 1; i--)
            {
                var shade = 0.5f - 0.22f * i / steps;
                DrawSetTransformMatrix(Transform2D.Identity.Scaled(squash).Translated(centre + new Vector2(0, layout.Rim * i / steps)));
                DrawTextureRect(_dial, rect, false, new Color(shade * tint.R, shade * tint.G, shade * tint.B));
            }

            // The face: squashed only.
            DrawSetTransformMatrix(Transform2D.Identity.Scaled(squash).Translated(centre));
            DrawTextureRect(_dial, rect, false, tint);
        }

        // The needle: turned by the heading (north is up when the camera looks north), then squashed onto the same face.
        DrawSetTransformMatrix(Transform2D.Identity.Rotated(now.Heading).Scaled(squash).Translated(centre));
        if (_needle != null)
            DrawTextureRect(_needle, rect, false, tint);
        DrawSetTransformMatrix(Transform2D.Identity);
    }
}
