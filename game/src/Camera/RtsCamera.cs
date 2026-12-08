using Earth2150.Controls;
using Earth2150.Core;
using Godot;

namespace Earth2150.Camera;

/// <summary>
/// Modern RTS camera rig. This node is the focus point on the ground; the child Camera3D orbits it.
/// - WASD/arrows and screen-edge scrolling pan relative to the view direction (speed scales with zoom).
/// - Mouse scheme "Original" (Menu.GameSettings.MouseScheme, the default): the right button held turns the view
///   (sideways) and tilts it (up and down), with the left button held as well up and down zooms; the cursor stays where
///   the button went down (<see cref="BeginMouseTurn"/>, driven by Controls.SelectionController, which also turns a short
///   right click into a cancel). Middle drag up and down zooms (Lost Souls). Scheme "Modern": middle drag rotates
///   (horizontal) and tilts (vertical). Q/E and R/F do the same on keys.
///   Shift + middle drag grabs the ground and drags the map in both schemes.
/// - Mouse wheel zooms towards the cursor over a wide range; the view tilts from near top-down when far away to a
///   low cinematic angle up close.
/// - All motion is critically damped and frame-rate independent; the focus follows the terrain height.
/// </summary>
public partial class RtsCamera : Node3D
{
    /// <summary>The farthest zoom the camera allows (and the top of the options' zoom slider).</summary>
    public const float FarthestZoom = 320f;

    [Export] public float MinDistance = 3f;
    /// <summary>How far the camera itself stays above the ground or water under it.</summary>
    [Export] public float MinClearance = 0.6f;
    /// <summary>Far end of the zoom range: the view's tilt runs from close to here (top-down).</summary>
    [Export] public float MaxDistance = FarthestZoom;
    [Export] public float StartDistance = 40f;
    [Export] public float NearPitchDegrees = 28f;
    [Export] public float FarPitchDegrees = 78f;
    [Export] public float ZoomStep = 1.18f;
    [Export] public float PanSpeed = 0.9f;
    [Export] public float FastMultiplier = 2.5f;
    [Export] public float RotateSpeedDegrees = 110f;
    [Export] public float OrbitSensitivity = 0.25f;
    [Export] public bool EdgeScrolling = true;
    [Export] public float EdgeMarginPixels = 6f;
    /// <summary>
    /// Keeps the mouse inside the game window while it has focus (Input.MouseMode Confined), as RTS games do, so the
    /// screen edges scroll even in a window, on a second monitor's side or inside the editor. Option "Mauszeiger im
    /// Fenster halten" (GameSettings.ConfineMouse); never in capture or QA runs.
    /// </summary>
    [Export] public bool ConfineMouse = true;
    [Export] public float Smoothing = 14f;
    [Export] public float FieldOfView = 50f;

    /// <summary>Returns the ground height at a Godot X/Z position; used to keep the focus on the terrain.</summary>
    public Func<float, float, float>? HeightSampler { get; set; }

    /// <summary>Allowed focus area in Godot X/Z.</summary>
    public Rect2 Bounds { get; set; } = new(-1000, -1000, 2000, 2000);

    public Camera3D Camera { get; private set; } = null!;

    /// <summary>
    /// How far the player may zoom out (option "Maximaler Zoom"), at most <see cref="MaxDistance"/>. Lowering it only
    /// stops the zoom earlier; the tilt over the zoom range stays the same.
    /// </summary>
    public float ZoomOutLimit
    {
        get => _zoomOutLimit;
        set
        {
            _zoomOutLimit = value;
            _targetDistance = Mathf.Min(_targetDistance, FarLimit);
        }
    }

    /// <summary>Current distance of the camera from its focus.</summary>
    public float Distance => _distance;

    private float FarLimit => Mathf.Max(MinDistance, Mathf.Min(MaxDistance, _zoomOutLimit));

    private Vector3 _focus, _targetFocus;
    private float _yaw, _targetYaw;
    private float _distance, _targetDistance;
    private float _tilt, _targetTilt;
    private bool _grabbing, _orbiting, _zoomDragging;
    private Vector3 _grabPoint;
    private bool _turning, _turnCaptured;
    private Vector2 _turnAnchor;

    /// <summary>
    /// Pixels of mouse travel per zoom step while dragging to zoom (middle button, or both buttons in the original scheme).
    /// The original moves the camera by a thirtieth of the travel per frame (LostSouls.exe 0x668880, Earth2150.exe 0x657EC0).
    /// </summary>
    private const float DragZoomPixelsPerStep = 30f;

    /// <summary>The right button turns the view (original mouse scheme): from <see cref="BeginMouseTurn"/> until <see cref="EndMouseTurn"/>.</summary>
    public bool MouseTurning => _turning;

    /// <summary>
    /// The right button went down at <paramref name="at"/> (original mouse scheme, Controls.SelectionController): until
    /// <see cref="EndMouseTurn"/>, moving the mouse sideways turns the view like the turn keys (right = turn right), up and
    /// down tilts it like the tilt keys, and with the left button held as well up and down zooms (down = out), as
    /// Earth2150.exe and LostSouls.exe do (the camera's mouse routine: Earth2150.exe 0x657EC0, LostSouls.exe 0x668880, the
    /// same code: the press point, the sideways travel to the turn, the vertical one to the tilt or, with the left button,
    /// the zoom). The original keeps the cursor on the press point from the press on; here the mouse is captured (hidden) at
    /// once, not on the first motion, which a GUI control under the cursor could take, and put back there by
    /// <see cref="EndMouseTurn"/>. The turn also ends, on its own, when the game pauses (the single-player pause menu,
    /// a cutscene), the camera is disabled or the window loses focus (<see cref="_Notification"/>, <see cref="_Process"/>).
    /// While the camera is disabled (the multiplayer chat) the right button turns nothing and does not capture the mouse
    /// (it would be hidden for nothing), but the turn state is kept: a left press is still swallowed and a short click
    /// still cancels.
    /// </summary>
    public void BeginMouseTurn(Vector2 at)
    {
        _turning = true;
        _turnAnchor = at;
        if (!_turnCaptured && !RunFlags.Capture && CanProcess())
        {
            _turnCaptured = true;
            Input.MouseMode = Input.MouseModeEnum.Captured;
        }
    }

    /// <summary>The right button went up (or the turn is abandoned): the mouse is free again at the press point.</summary>
    public void EndMouseTurn()
    {
        if (!_turning)
            return;
        _turning = false;
        if (!_turnCaptured)
            return;
        _turnCaptured = false;
        Input.MouseMode = _confined ? Input.MouseModeEnum.Confined : Input.MouseModeEnum.Visible;
        Input.WarpMouse(_turnAnchor);
    }
    private float _zoomOutLimit = float.PositiveInfinity;

    public override void _Ready()
    {
        InputBindings.EnsureDefaults();
        Camera = new Camera3D { Name = "Camera", Fov = FieldOfView, Near = 0.1f, Far = 5000f };
        AddChild(Camera);
        Camera.MakeCurrent();
        _focus = _targetFocus = GlobalPosition;
        _distance = _targetDistance = StartDistance;
        UpdateCamera();
    }

    /// <summary>Current turn of the view in radians: 0 looks north, growing values turn the view towards the west.</summary>
    public float Yaw => _yaw;

    /// <summary>Current angle of the view above the horizon in radians (zoom-dependent pitch plus the player's tilt).</summary>
    public float Pitch => CurrentPitch();

    /// <summary>Turns the view back to north and the default tilt (the compass click, like the reset key).</summary>
    public void ResetRotation()
    {
        _targetYaw = Mathf.Round(_targetYaw / Mathf.Tau) * Mathf.Tau;
        _targetTilt = 0;
    }

    /// <summary>The view as it is now (focus, distance, turn and tilt), e.g. to come back to it after another world was shown.</summary>
    public (Vector3 Focus, float Distance, float Yaw, float Tilt) SaveView() => (_targetFocus, _targetDistance, _targetYaw, _targetTilt);

    /// <summary>The point the camera looks at now, as drawn (smoothed); <see cref="SaveView"/> gives the target focus it moves to.</summary>
    public Vector3 Focus => _focus;

    /// <summary>Jumps to a view taken with <see cref="SaveView"/> (the focus is clamped to the current <see cref="Bounds"/>).</summary>
    public void RestoreView((Vector3 Focus, float Distance, float Yaw, float Tilt) view)
    {
        Follow = null;
        _focus = _targetFocus = ClampToBounds(view.Focus);
        _distance = _targetDistance = Mathf.Clamp(view.Distance, MinDistance, FarLimit);
        _yaw = _targetYaw = view.Yaw;
        _tilt = _targetTilt = view.Tilt;
        UpdateCamera();
    }

    /// <summary>
    /// The follow camera (the original's "Automatische Verfolgungskamera"): while set, the focus glides after this point
    /// every frame; null from it (the units are gone), moving the camera by hand (keys, screen edge, dragging) or a jump
    /// elsewhere (<see cref="LookAtPoint"/>, <see cref="RestoreView"/>) ends it (<see cref="FollowEnded"/>).
    /// </summary>
    public Func<Vector3?>? Follow
    {
        get => _follow;
        set
        {
            var ended = _follow != null && value == null;
            _follow = value;
            if (ended)
                FollowEnded?.Invoke();
        }
    }

    /// <summary>Raised when the follow camera ends (see <see cref="Follow"/>).</summary>
    public event Action? FollowEnded;

    private Func<Vector3?>? _follow;

    /// <summary>Jumps (or glides, if <paramref name="instant"/> is false) to look at a world position.</summary>
    public void LookAtPoint(Vector3 point, float? distance = null, bool instant = true)
    {
        Follow = null;
        _targetFocus = ClampToBounds(point);
        if (distance.HasValue)
            _targetDistance = Mathf.Clamp(distance.Value, MinDistance, FarLimit);
        if (instant)
        {
            _focus = _targetFocus;
            _distance = _targetDistance;
            UpdateCamera();
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput)
            return;

        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown, Pressed: true } wheel:
                Zoom((wheel.ButtonIndex == MouseButton.WheelUp ? -1 : 1) * (Menu.GameSettings.InvertWheelZoom ? -1 : 1), wheel.Position, wheel.Factor > 0 ? wheel.Factor : 1f);
                GetViewport().SetInputAsHandled();
                break;

            case InputEventMouseButton { ButtonIndex: MouseButton.Middle } middle:
                if (middle.Pressed)
                {
                    _grabbing = middle.ShiftPressed && TryGroundPoint(middle.Position, _focus.Y, out _grabPoint);
                    // Original scheme: the middle button zooms (LostSouls.exe 0x668880; Earth2150.exe 0x657EC0 tilts with it instead).
                    _zoomDragging = !_grabbing && Menu.GameSettings.MouseScheme == Menu.MouseScheme.Original;
                    _orbiting = !_grabbing && !_zoomDragging;
                }
                else
                {
                    _orbiting = _grabbing = _zoomDragging = false;
                }

                GetViewport().SetInputAsHandled();
                break;

            case InputEventMouseMotion motion when _turning:
                // The right button held (original scheme): sideways turns, up and down tilts, or zooms with the left button too.
                _targetYaw += Mathf.DegToRad(motion.Relative.X * OrbitSensitivity);
                if ((motion.ButtonMask & MouseButtonMask.Left) != 0)
                    DragZoom(motion.Relative.Y);
                else
                    _targetTilt = Mathf.Clamp(_targetTilt + motion.Relative.Y * OrbitSensitivity * 0.01f, -0.6f, 0.6f);
                GetViewport().SetInputAsHandled();
                break;

            case InputEventMouseMotion motion when _zoomDragging:
                DragZoom(motion.Relative.Y);
                GetViewport().SetInputAsHandled();
                break;

            case InputEventMouseMotion motion when _orbiting:
                _targetYaw -= Mathf.DegToRad(motion.Relative.X * OrbitSensitivity);
                _targetTilt = Mathf.Clamp(_targetTilt + motion.Relative.Y * OrbitSensitivity * 0.01f, -0.6f, 0.6f);
                GetViewport().SetInputAsHandled();
                break;

            case InputEventMouseMotion motion when _grabbing:
                // Keep the grabbed ground point under the cursor (1:1, no smoothing so it feels attached).
                if (TryGroundPoint(motion.Position, _grabPoint.Y, out var current))
                {
                    Follow = null; // dragging the map takes the camera back
                    var delta = _grabPoint - current;
                    delta.Y = 0;
                    _focus = ClampToBounds(_focus + delta);
                    _targetFocus = ClampToBounds(_targetFocus + delta);
                    UpdateCamera();
                }

                GetViewport().SetInputAsHandled();
                break;
        }
    }

    /// <summary>
    /// A turn must not outlive what it needs: with the tree paused (Esc opens the pause menu, which pauses it in single player; cutscenes)
    /// or the camera disabled (the multiplayer chat) neither _Process nor the input reaches the camera again, so the
    /// mouse would stay captured and hidden for the menu; a lost window focus can swallow the button's release.
    /// </summary>
    public override void _Notification(int what)
    {
        if (what == NotificationPaused || what == NotificationDisabled || what == NotificationWMWindowFocusOut || what == NotificationApplicationFocusOut)
        {
            EndMouseTurn();
            _orbiting = _grabbing = _zoomDragging = false; // a middle drag too: its release may go to the menu or another window
        }
    }

    public override void _Process(double delta)
    {
        var dt = (float)delta;
        // The right button's release can be lost (Alt+Tab, another window took the click): the turn would keep the mouse
        // hidden and the left button blocked. Synthetic QA input never reaches Input's button state, so capture runs keep it.
        if (_turning && !RunFlags.Capture && (!Input.IsMouseButtonPressed(MouseButton.Right) || !WindowFocused()))
            EndMouseTurn();
        // A turn started while the camera was disabled (the multiplayer chat) is not captured; once the camera runs again
        // with the right button still down, take the mouse as a press would.
        if (_turning && !_turnCaptured && !RunFlags.Capture)
        {
            _turnCaptured = true;
            Input.MouseMode = Input.MouseModeEnum.Captured;
        }

        // Likewise a middle drag whose release was lost.
        if ((_orbiting || _grabbing || _zoomDragging) && !RunFlags.Capture && !Input.IsMouseButtonPressed(MouseButton.Middle))
            _orbiting = _grabbing = _zoomDragging = false;
        UpdateMouseConfinement();
        if (!RunFlags.IgnoreInput)
            PollInput(dt);
        if (_follow != null)
        {
            if (_follow() is { } followed)
                _targetFocus = ClampToBounds(followed);
            else
                Follow = null; // the followed units are gone
        }

        if (HeightSampler != null)
            _targetFocus.Y = HeightSampler(_targetFocus.X, _targetFocus.Z);

        var t = 1f - Mathf.Exp(-Smoothing * dt);
        _focus = _focus.Lerp(_targetFocus, t);
        _yaw = Mathf.Lerp(_yaw, _targetYaw, t);
        _tilt = Mathf.Lerp(_tilt, _targetTilt, t);
        // Zoom interpolates in log space so it feels uniform across the whole range.
        _distance = Mathf.Exp(Mathf.Lerp(Mathf.Log(_distance), Mathf.Log(_targetDistance), t));
        UpdateCamera();
    }

    private void PollInput(float dt)
    {
        var speed = Input.IsActionPressed(InputBindings.CameraFast) ? FastMultiplier : 1f;

        var move = Vector2.Zero;
        move.Y -= Input.GetActionStrength(InputBindings.CameraForward) - Input.GetActionStrength(InputBindings.CameraBack);
        move.X += Input.GetActionStrength(InputBindings.CameraRight) - Input.GetActionStrength(InputBindings.CameraLeft);
        if (EdgeScrolling && !_grabbing && !_orbiting && !_zoomDragging && !_turning && WindowFocused())
            move += EdgeScrollVector();

        if (move != Vector2.Zero)
        {
            Follow = null; // scrolling by hand ends the follow camera
            move = move.LimitLength(1f);
            var forward = new Vector3(-Mathf.Sin(_targetYaw), 0, -Mathf.Cos(_targetYaw));
            var right = new Vector3(Mathf.Cos(_targetYaw), 0, -Mathf.Sin(_targetYaw));
            var step = _targetDistance * PanSpeed * speed * dt;
            _targetFocus = ClampToBounds(_targetFocus + (right * move.X - forward * move.Y) * step);
        }

        var rotate = Input.GetActionStrength(InputBindings.CameraRotateRight) - Input.GetActionStrength(InputBindings.CameraRotateLeft);
        _targetYaw += Mathf.DegToRad(RotateSpeedDegrees) * rotate * speed * dt;

        var tilt = Input.GetActionStrength(InputBindings.CameraTiltDown) - Input.GetActionStrength(InputBindings.CameraTiltUp);
        _targetTilt = Mathf.Clamp(_targetTilt + tilt * dt, -0.6f, 0.6f);

        if (Input.IsActionJustPressed(InputBindings.CameraZoomIn))
            Zoom(-1, null, 1f);
        if (Input.IsActionJustPressed(InputBindings.CameraZoomOut))
            Zoom(1, null, 1f);

        if (Input.IsActionJustPressed(InputBindings.CameraReset))
        {
            _targetYaw = Mathf.Round(_targetYaw / Mathf.Tau) * Mathf.Tau;
            _targetTilt = 0;
        }
    }

    /// <summary>Zooms by mouse travel while dragging: down zooms out, up zooms in, around the focus.</summary>
    private void DragZoom(float pixels)
    {
        if (pixels != 0)
            Zoom(pixels > 0 ? 1 : -1, null, Mathf.Abs(pixels) / DragZoomPixelsPerStep);
    }

    private void Zoom(int direction, Vector2? cursor, float factor)
    {
        var oldDistance = _targetDistance;
        var newDistance = Mathf.Clamp(oldDistance * Mathf.Pow(ZoomStep, direction * factor), MinDistance, FarLimit);
        if (Mathf.IsEqualApprox(oldDistance, newDistance))
            return;

        // Zoom towards the ground point under the cursor: keep that point at the same screen position.
        if (cursor.HasValue && TryGroundPoint(cursor.Value, _focus.Y, out var anchor))
        {
            var ratio = newDistance / oldDistance;
            var focus = anchor + (_targetFocus - anchor) * ratio;
            _targetFocus = ClampToBounds(new Vector3(focus.X, _targetFocus.Y, focus.Z));
        }

        _targetDistance = newDistance;
    }

    /// <summary>The game window has focus: the OS window, or the game's own window when it runs embedded in the editor.</summary>
    private bool WindowFocused() => DisplayServer.WindowIsFocused() || GetWindow().HasFocus();

    private bool _confined;

    private void UpdateMouseConfinement()
    {
        if (_turnCaptured)
            return; // the right-button turn holds the mouse until it ends (EndMouseTurn restores the mode)
        var want = ConfineMouse && !RunFlags.IgnoreInput && !RunFlags.Capture && WindowFocused();
        if (want == _confined)
            return;
        _confined = want;
        Input.MouseMode = want ? Input.MouseModeEnum.Confined : Input.MouseModeEnum.Visible;
    }

    public override void _ExitTree()
    {
        // Back to the menu (or the scene ends): the mouse is free again.
        if (_confined || _turnCaptured)
            Input.MouseMode = Input.MouseModeEnum.Visible;
        if (_turnCaptured)
            Input.WarpMouse(_turnAnchor); // where the press was, not the window's centre
        _confined = _turning = _turnCaptured = false;
    }

    private Vector2 EdgeScrollVector()
    {
        var viewport = GetViewport();
        var rect = viewport.GetVisibleRect();
        var mouse = viewport.GetMousePosition();
        if (!rect.HasPoint(mouse))
            return Vector2.Zero;

        var v = Vector2.Zero;
        if (mouse.X <= EdgeMarginPixels) v.X -= 1;
        if (mouse.X >= rect.Size.X - EdgeMarginPixels - 1) v.X += 1;
        if (mouse.Y <= EdgeMarginPixels) v.Y -= 1;
        if (mouse.Y >= rect.Size.Y - EdgeMarginPixels - 1) v.Y += 1;
        return v;
    }

    /// <summary>Pitch above the horizon: high when zoomed out, lower when close, plus the user's tilt offset.</summary>
    private float CurrentPitch()
    {
        var zoom01 = Mathf.InverseLerp(Mathf.Log(MinDistance), Mathf.Log(MaxDistance), Mathf.Log(_distance));
        var eased = Mathf.SmoothStep(0f, 1f, zoom01);
        var pitch = Mathf.DegToRad(Mathf.Lerp(NearPitchDegrees, FarPitchDegrees, eased)) + _tilt;
        return Mathf.Clamp(pitch, Mathf.DegToRad(8f), Mathf.DegToRad(89f));
    }

    private void UpdateCamera()
    {
        GlobalPosition = _focus;
        var pitch = CurrentPitch();
        var offset = new Vector3(Mathf.Sin(_yaw) * Mathf.Cos(pitch), Mathf.Sin(pitch), Mathf.Cos(_yaw) * Mathf.Cos(pitch)) * _distance;
        var position = _focus + offset;
        // The camera itself stays above the ground and water under it too (a hill or a lake behind the focus at a low
        // angle and close zoom), not only the point it looks at.
        if (HeightSampler != null)
            position.Y = Mathf.Max(position.Y, HeightSampler(position.X, position.Z) + MinClearance);
        Camera.GlobalPosition = position;
        Camera.LookAt(_focus, Vector3.Up);
    }

    private bool TryGroundPoint(Vector2 screen, float height, out Vector3 point)
    {
        var origin = Camera.ProjectRayOrigin(screen);
        var direction = Camera.ProjectRayNormal(screen);
        point = default;
        if (Mathf.Abs(direction.Y) < 1e-4f)
            return false;
        var t = (height - origin.Y) / direction.Y;
        if (t <= 0)
            return false;
        point = origin + direction * t;
        return true;
    }

    private Vector3 ClampToBounds(Vector3 p) =>
        new(Mathf.Clamp(p.X, Bounds.Position.X, Bounds.End.X), p.Y, Mathf.Clamp(p.Z, Bounds.Position.Y, Bounds.End.Y));
}
