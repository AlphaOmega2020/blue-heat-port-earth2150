using Earth2150.Core;
using Earth2150.Menu;
using Earth2150.UI;
using Godot;

namespace Earth2150.Controls;

/// <summary>
/// The original's mouse scheme (option "Maussteuerung", <see cref="MouseScheme.Original"/>, the default), read from
/// Earth2150.exe and LostSouls.exe, which agree on it (the addresses below are LostSouls.exe's unless marked; the
/// interface class has the same vtable slots in both):
/// - the left button does everything on the map. A click over an own unit the selection has no order for selects it
///   (Shift adds, Strg toggles, a double click takes the type); anywhere else it gives the order the cursor shows
///   (<see cref="CursorAt"/>: attack, repair, supply, load, unload, build, board, teleporter or move, or the factories'
///   and supply centres' rally point; Shift queues it), as the interface's click handlers do (LostSouls.exe 0x48A760 over
///   an object, 0x48A510 over the ground: the cursor's action picks the order, "select" only for an own unit; the same
///   vtable slots in Earth2150.exe are 0x488D60 [H], found by slot position, not by reading its code, and 0x4889F0 [V], see docs/roadmap/simulation.md). A click on the ground with nothing to order does nothing;
///   it never clears the selection. Dragging draws the selection box as before.
/// - the right button cancels with a click: the button released within 200 ms of the press (0x6845D0 sends its click
///   message only then, Earth2150.exe 0x66EF40 the same with the same 0xC8 ms; the cursor is held on the press point while
///   the button is down, so a click never moves). The click (0x489630; Earth2150.exe right click 0x488430 → cancel
///   0x487AC0) ends a selection box being drawn, a targeting mode or a building placement (the HUD's
///   <see cref="ModalInput"/>, then <see cref="RightClickCancel"/>), and with nothing to end it clears the selection.
/// - held, the right button turns the camera (Camera.RtsCamera.BeginMouseTurn); a left press meanwhile neither selects
///   nor orders (0x4899E0 and 0x489810 ignore it while the right button is down, Earth2150.exe 0x487E70 likewise): it makes
///   the vertical travel zoom. A left press that is already down when the right one goes down ends without effect, and so
///   does its release (<see cref="AbandonLeftPress"/>): no box, no order, no HUD line or mine field drag.
/// Earth2150.exe's message dispatcher to the interface is 0x6570D0, its camera mouse routine 0x657EC0 (see Camera.RtsCamera).
/// The "Modern" scheme keeps the port's earlier controls (SelectionController.cs: right click orders).
/// </summary>
public partial class SelectionController
{
    /// <summary>How long the right button may stay down and still count as a click (LostSouls.exe 0x6845D0: 0xC8 ms).</summary>
    private const ulong RightClickMilliseconds = 200;

    private ulong _rightPressedAt;
    private bool _rightPressed;
    /// <summary>A left press that reached the selection and the HUD's modes and has not been released yet.</summary>
    private bool _leftHeld;
    /// <summary>The next left release goes nowhere: its press was held through the start of a turn, or came during one.</summary>
    private bool _leftSwallowed;
    /// <summary>The left button was down at some point of this turn: its release is no cancelling click.</summary>
    private bool _turnWithLeft;

    /// <summary>
    /// Steps back a HUD line or mine field drag in progress (the start point is forgotten, the mode stays), as a right press
    /// did in the modern scheme; true when there was one (GameHud.StepBackDrag). Wired like <see cref="ModalInput"/>.
    /// </summary>
    public Func<bool>? DragCancel { get; set; }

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
                    _turnWithLeft = false;
                    Camera.BeginMouseTurn(right.Position);
                    // A left release lost to a pause or another window must not make this press abandon a left press that
                    // is long over: real input asks Godot's button state (synthetic QA input never reaches it).
                    if (_leftHeld && (RunFlags.Capture || Input.IsMouseButtonPressed(MouseButton.Left)))
                        AbandonLeftPress();
                    else if (_leftHeld)
                    {
                        _pressing = _dragging = false; // the left release was lost: no selection box after the turn
                        QueueRedraw();
                    }

                    _leftHeld = false;
                }
                else if (_rightPressed)
                {
                    _rightPressed = false;
                    // The camera ends a turn by itself (pause menu, cutscene, lost focus): this release is then no click.
                    var turned = Camera.MouseTurning;
                    Camera.EndMouseTurn();
                    if (turned && !_turnWithLeft && Time.GetTicksMsec() - _rightPressedAt <= RightClickMilliseconds)
                        RightClick(right.Position);
                }

                return true;

            case InputEventMouseButton { ButtonIndex: MouseButton.Left } left:
                if (left.Pressed)
                {
                    if (Camera.MouseTurning)
                    {
                        _leftSwallowed = true; // with the right button held the left one zooms (Camera.RtsCamera)
                        _turnWithLeft = true;
                        return true;
                    }

                    _leftSwallowed = false; // a release lost to another window must not eat this click's
                    _leftHeld = true;
                    return false;
                }

                _leftHeld = false;
                if (!_leftSwallowed && !Camera.MouseTurning)
                    return false;
                _leftSwallowed = false;
                return true;
        }

        return false;
    }

    /// <summary>
    /// The right button went down while the left one was held (Earth2150.exe 0x487E70 and LostSouls.exe 0x4899E0 ignore a
    /// left press with the right one down; here the press came first): it ends without effect. The selection box is
    /// dropped, a HUD line or mine field drag steps back, and the release is swallowed, so nothing is ordered or selected
    /// at the release point (the window's centre once the mouse is captured). A mode without a drag, e.g. a building
    /// placement, stays.
    /// </summary>
    private void AbandonLeftPress()
    {
        _leftHeld = false;
        _leftSwallowed = true;
        _turnWithLeft = true;
        _pressing = _dragging = false;
        QueueRedraw();
        DragCancel?.Invoke();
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
        // Every left click the selection gets is the last one for the next double click, an order's included (the original
        // goes by the last click whatever it did: Earth2150.exe 0x66EF40, LostSouls.exe 0x6845D0). Clicks a HUD mode takes
        // (ModalInput) are not counted here.
        var isDoubleClick = RegisterClick(screen);
        if (CursorAt(screen) is { } cursor && cursor != CursorKind.Select)
        {
            OrderMove(screen, QueueFor(shift));
            return;
        }

        if (UnitAt(screen) != null)
            Click(screen, shift, ctrl, isDoubleClick);
    }
}
