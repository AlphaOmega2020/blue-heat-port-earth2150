using Earth2150.Menu;
using Earth2150.UI;
using Godot;

namespace Earth2150.Controls;

/// <summary>
/// The original's mouse scheme (option "Maussteuerung", <see cref="MouseScheme.Original"/>, the default), read from
/// Earth2150.exe and LostSouls.exe, which agree on it:
/// - the left button does everything on the map. A click over an own unit the selection has no order for selects it
///   (Shift adds, Strg toggles, a double click takes the type); anywhere else it gives the order the cursor shows
///   (<see cref="CursorAt"/>: attack, repair, supply, load, unload, build, board, move or the factories' rally point;
///   Shift queues it), as the interface's click handlers do (LostSouls.exe 0x48A760 over an object, 0x48A510 over the
///   ground: the cursor's action picks the order, "select" only for an own unit). A click on the ground with nothing to
///   order does nothing; it never clears the selection. Dragging draws the selection box as before.
/// - the right button cancels with a click: the button released within 200 ms of the press (0x6845D0 sends its click
///   message only then; the cursor is held on the press point while the button is down, so a click never moves). The
///   click (0x489630) ends a selection box being drawn, a targeting mode or a building placement (the HUD's
///   <see cref="ModalInput"/>, then <see cref="RightClickCancel"/>), and with nothing to end it clears the selection.
/// - held, the right button turns the camera (Camera.RtsCamera.BeginMouseTurn); a left press meanwhile neither selects
///   nor orders (0x4899E0 and 0x489810 ignore it while the right button is down): it makes the vertical travel zoom.
/// The "Modern" scheme keeps the port's earlier controls (SelectionController.cs: right click orders).
/// </summary>
public partial class SelectionController
{
    /// <summary>How long the right button may stay down and still count as a click (LostSouls.exe 0x6845D0: 0xC8 ms).</summary>
    private const ulong RightClickMilliseconds = 200;

    private ulong _rightPressedAt;
    private bool _rightPressed;

    /// <summary>
    /// Modes outside the HUD's <see cref="ModalInput"/> that a right click ends (tunnel digging, World.TunnelOrders, one
    /// per world of a campaign); each returns true when it was active and stepped back. Original mouse scheme only: in
    /// the modern one those modes take the right press themselves.
    /// </summary>
    public event Func<bool>? RightClickCancel;

    /// <summary>The original mouse scheme is chosen (<see cref="GameSettings.MouseScheme"/>).</summary>
    public static bool OriginalMouse => GameSettings.MouseScheme == MouseScheme.Original;

    /// <summary>
    /// The right button, and the left one while the right is held, in the original scheme; runs before the HUD's modes.
    /// True when the event was taken.
    /// </summary>
    private bool OriginalMouseInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Right } right:
                if (right.Pressed)
                {
                    _rightPressed = true;
                    _rightPressedAt = Time.GetTicksMsec();
                    Camera.BeginMouseTurn(right.Position);
                }
                else if (_rightPressed)
                {
                    _rightPressed = false;
                    Camera.EndMouseTurn();
                    if (Time.GetTicksMsec() - _rightPressedAt <= RightClickMilliseconds)
                        RightClick(right.Position);
                }

                return true;

            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } when Camera.MouseTurning:
                return true; // with the right button held the left one zooms (Camera.RtsCamera)
        }

        return false;
    }

    /// <summary>The original's cancel (LostSouls.exe 0x489630): a box being drawn, then a mode, then the selection.</summary>
    private void RightClick(Vector2 screen)
    {
        if (_dragging)
        {
            _pressing = _dragging = false;
            QueueRedraw();
            return;
        }

        // The HUD's modes end on a right press (GameHud.OnModalInput and its line, mine and placement modes).
        var cancel = new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true, Position = screen, GlobalPosition = screen };
        if (ModalInput?.Invoke(cancel) == true || OtherModeCancelled())
            return;
        if (_selected.Count > 0)
            SetSelection([], false);
    }

    /// <summary>Lets the modes outside the HUD step back (<see cref="RightClickCancel"/>); true when one did.</summary>
    private bool OtherModeCancelled()
    {
        if (RightClickCancel == null)
            return false;
        var any = false;
        foreach (var cancel in RightClickCancel.GetInvocationList())
            any |= ((Func<bool>)cancel)();
        return any;
    }

    /// <summary>
    /// A left click in the original scheme: the order the cursor shows, or selecting an own unit; nothing over bare ground
    /// without an order.
    /// </summary>
    private void LeftClick(Vector2 screen, bool shift, bool ctrl)
    {
        if (CursorAt(screen) is { } cursor && cursor != CursorKind.Select)
        {
            OrderMove(screen, QueueFor(shift));
            return;
        }

        if (UnitAt(screen) != null)
            Click(screen, shift, ctrl);
    }
}
