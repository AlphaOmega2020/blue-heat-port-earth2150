using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.UI;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Tunnel digging in the underground view (<see cref="DigTunnelCommand"/>): while own builders that can dig are selected,
/// "Enger Tunnel" and "Breiter Tunnel" appear on the minimap beside the layer button. Pick one, click the first cell
/// (next to an existing tunnel) and then the last one; the preview marks the cells to dig (red: hard rock, the order
/// would be refused). Right click or Esc steps back (in the original mouse scheme a short right click, passed on by the
/// selection through <see cref="SelectionController.RightClickCancel"/>). The builders go below through an entrance if needed.
/// </summary>
public partial class TunnelOrders : Node3D
{
    private static readonly Color Diggable = new(0.45f, 1f, 0.55f, 0.55f);
    private static readonly Color Blocked = new(1f, 0.3f, 0.25f, 0.6f);

    private HBoxContainer? _buttons;
    private Button? _narrow, _wide;
    private bool? _wideMode;
    private (int X, int Y)? _start;
    private MultiMeshInstance3D _preview = null!;

    public LayerView Layers { get; set; } = null!;
    public SelectionController Selection { get; set; } = null!;
    public Minimap? Minimap { get; set; }
    public int Player { get; set; }

    private SimWorld World => Layers.View.World;

    /// <summary>A tunnel width is picked and the clicks dig (the original cursor shows the dig symbol).</summary>
    public bool Digging => _wideMode != null;

    public override void _Ready()
    {
        _preview = new MultiMeshInstance3D
        {
            Name = "DigPreview",
            Multimesh = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseColors = true,
                Mesh = new PlaneMesh { Size = new Vector2(0.92f, 0.92f) },
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                VertexColorUseAsAlbedo = true,
                DisableFog = true,
                RenderPriority = 5,
            },
            Visible = false,
        };
        AddChild(_preview);

        if (Minimap == null)
            return;
        _buttons = new HBoxContainer { Name = "TunnelOrders", Position = HudStyle.Px(8, 8), Visible = false };
        _buttons.AddThemeConstantOverride("separation", HudStyle.Px(4));
        Minimap.AddChild(_buttons);
        _narrow = Button(Menu.MenuText.T("translateCommandTunnel1", "Enger Tunnel"), wide: false);
        _wide = Button(Menu.MenuText.T("translateCommandTunnel2", "Breiter Tunnel"), wide: true);
    }

    private Button Button(string text, bool wide)
    {
        var button = new Button { Text = text, ToggleMode = true, FocusMode = Control.FocusModeEnum.None };
        button.AddThemeFontSizeOverride("font_size", HudStyle.Px(12));
        button.AddThemeFontOverride("font", HudStyle.Medium);
        var normal = HudStyle.Box(new Color(0.06f, 0.07f, 0.08f, 0.88f), new Color(0.35f, 0.42f, 0.46f, 0.8f), 1, 3, 4);
        normal.ContentMarginLeft = normal.ContentMarginRight = HudStyle.Pxf(7);
        var pressed = (StyleBoxFlat)normal.Duplicate();
        pressed.BorderColor = HudStyle.Good;
        button.AddThemeStyleboxOverride("normal", normal);
        button.AddThemeStyleboxOverride("hover", pressed);
        button.AddThemeStyleboxOverride("pressed", pressed);
        button.AddThemeStyleboxOverride("hover_pressed", pressed);
        button.AddThemeColorOverride("font_pressed_color", HudStyle.Good);
        button.Pressed += () => Begin(wide);
        _buttons!.AddChild(button);
        return button;
    }

    /// <summary>Selected own builders that can dig tunnels, in id order.</summary>
    private List<int> Diggers() =>
        Selection.SelectedIds.Where(id => World.Find(id) is { IsAlive: true, Stats.Builder.TunnelId: >= 0 } unit && unit.Owner == Player)
            .OrderBy(id => id).ToList();

    private void Begin(bool wide)
    {
        _wideMode = _wideMode == wide ? null : wide; // the same button again ends the mode
        _start = null;
    }

    private void Cancel()
    {
        _wideMode = null;
        _start = null;
    }

    public override void _EnterTree()
    {
        // The original mouse scheme's right click (SelectionController.Mouse.cs). Here and not in _Ready: a node that leaves the
        // tree and comes back (the campaign's worlds) is not ready again, but it must not stay unsubscribed.
        if (Selection != null)
            Selection.RightClickCancel += StepBack;
    }

    public override void _ExitTree()
    {
        if (Selection != null)
            Selection.RightClickCancel -= StepBack;
    }

    /// <summary>Right click or Esc: the first cell is forgotten, or without one the mode ends. False when not digging.</summary>
    private bool StepBack()
    {
        if (_wideMode == null)
            return false;
        if (_start != null)
            _start = null;
        else
            Cancel();
        return true;
    }

    public override void _Process(double delta)
    {
        var available = Layers.Underground && Diggers().Count > 0;
        if (!available)
            Cancel();
        if (_buttons != null)
        {
            _buttons.Visible = available;
            // Beside the layer button.
            if (Minimap?.GetNodeOrNull<Control>("LayerButton") is { } layerButton)
                _buttons.Position = new Vector2(layerButton.Position.X + layerButton.Size.X + HudStyle.Px(4), layerButton.Position.Y);
            _narrow!.SetPressedNoSignal(_wideMode == false);
            _wide!.SetPressedNoSignal(_wideMode == true);
        }

        UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (_wideMode is not { } wide || CursorCell() is not { } cursor)
        {
            _preview.Visible = false;
            return;
        }

        var cells = _start is { } start ? SimWorld.TunnelLine(start, cursor, wide) : [cursor];
        var multimesh = _preview.Multimesh;
        multimesh.InstanceCount = cells.Count;
        for (var i = 0; i < cells.Count; i++)
        {
            var (x, y) = cells[i];
            var open = World.Underground.TerrainCost(x, y) != Simulation.Navigation.NavGrid.Blocked;
            multimesh.SetInstanceTransform(i, new Transform3D(Basis.Identity, new Vector3(x + 0.5f, TunnelRenderer.Floor + 0.06f, y + 0.5f)));
            multimesh.SetInstanceColor(i, open ? Diggable with { A = 0.18f } : World.CanDig(x, y) ? Diggable : Blocked);
        }

        _preview.Visible = true;
    }

    private (int X, int Y)? CursorCell(Vector2? screen = null)
    {
        var viewport = GetViewport();
        var mouse = screen ?? viewport.GetMousePosition();
        var camera = Layers.Camera.Camera;
        return Layers.PickGround(camera.ProjectRayOrigin(mouse), camera.ProjectRayNormal(mouse)) is { } point
            ? (Mathf.FloorToInt(point.X), Mathf.FloorToInt(point.Z))
            : null;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput || _wideMode is not { } wide)
            return;
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } press when !Selection.Camera.MouseTurning: // held right button: the left one zooms
                if (CursorCell(press.Position) is not { } cell)
                    break;
                if (_start is not { } start)
                {
                    _start = cell;
                }
                else
                {
                    Selection.IssueOrder(new DigTunnelCommand(Player, Diggers(), start, cell, wide));
                    Cancel();
                }

                GetViewport().SetInputAsHandled();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } when Selection.Camera.MouseTurning:
                break; // the view is turning: the selection takes the left button (it swallows it and remembers it was involved)
            case InputEventMouseButton { ButtonIndex: MouseButton.Right } when SelectionController.OriginalMouse:
                break; // the original mouse scheme: the selection turns the camera and cancels on a click (StepBack)
            case InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }:
            case InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.Escape }:
                StepBack();
                GetViewport().SetInputAsHandled();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right }:
                GetViewport().SetInputAsHandled(); // releases belong to the dig mode too
                break;
        }
    }
}
