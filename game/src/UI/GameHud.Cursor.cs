using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// Context for the original's mouse cursor (<see cref="GameCursor"/>) while a game runs: scroll arrows at the screen
/// edges, the HUD mode's cursor (build / forbidden while placing, wall, bridge, trench, dig, attack or crosshair, move for
/// rally points, repair or forbidden), dig while tunnelling, spinning arrows while the camera turns, otherwise what the
/// order click would do (SelectionController.Cursor.cs). Over HUD panels the shapes keep their own cursors.
/// </summary>
public partial class GameHud
{
    private TunnelOrders? _tunnelOrders;

    /// <summary>Called from _Ready: the cursor takes the player's faction colour and asks this HUD for its context.</summary>
    private void SetupCursor()
    {
        GameCursor.Faction = Faction;
        GameCursor.Context = CursorContext;
    }

    /// <summary>Called from _ExitTree: back to the menu cursor.</summary>
    private static void TeardownCursor()
    {
        GameCursor.Context = null;
        GameCursor.Faction = null;
    }

    private CursorKind? CursorContext() =>
        World == null || !IsInsideTree() || RunFlags.IgnoreInput ? null : CursorContextAt(GetViewport().GetMousePosition());

    /// <summary>The cursor for the mouse at <paramref name="mouse"/> (null: the shape's own cursor).</summary>
    public CursorKind? CursorContextAt(Vector2 mouse)
    {
        if (EdgeScrollCursor(mouse) is { } scroll)
            return scroll;
        if (GetViewport().GuiGetHoveredControl() != null || DesignerOpen)
            return null;
        // Original scheme: the right button held turns the view and the middle one zooms; modern: the middle button turns it.
        if (SelectionController.OriginalMouse ? Camera is { MouseTurning: true } : Input.IsMouseButtonPressed(MouseButton.Middle))
            return CursorKind.Rotate;
        if (_tunnelOrders != null && !IsInstanceValid(_tunnelOrders))
            _tunnelOrders = null;
        _tunnelOrders ??= GetTree().CurrentScene?.GetNodeOrNull<TunnelOrders>("TunnelOrders");
        if (_tunnelOrders is { Digging: true })
            return CursorKind.Dig;

        switch (Mode)
        {
            case HudMode.Place:
                return _ghost.HasPosition && _ghost.Valid ? CursorKind.Build : CursorKind.Forbidden;
            case HudMode.Line:
                // Red pieces in the preview (a bridge only once its first shore is picked).
                if (_linePlan is { CanBuild: false } && (_lineStart != null || _line?.Kind != WorksKind.Bridge))
                    return CursorKind.Forbidden;
                return LineKind switch
                {
                    WorksKind.Wall or WorksKind.LaserWall => CursorKind.Wall,
                    WorksKind.Bridge => CursorKind.Bridge,
                    WorksKind.Trench => CursorKind.Trench,
                    _ => CursorKind.Dig,
                };
            case HudMode.Attack:
            {
                var enemy = Selection.UnitAtScreen(mouse, enemies: true);
                // Armed buildings alone get an order only for a unit the simulation takes it against (TowersTakeAttack, as IssueAttack
                // asks): else the click would do nothing.
                if (Current.Armed.Count == 0 && (enemy == null || !Selection.TowersTakeAttack(Current.Units, enemy)))
                    return CursorKind.Forbidden;
                return enemy != null ? CursorKind.Attack : CursorKind.Target;
            }
            case HudMode.Rally:
                return CursorKind.Move;
            case HudMode.PlatoonAdd or HudMode.PlatoonRemove:
                return PlatoonCursorAt(mouse);
            case HudMode.Repair:
                return Selection.UnitAtScreen(mouse) is { } view && World.Find(view.Unit.Id) is { IsAlive: true } target && World.RepairNeeded(target) &&
                       Current.Repairers.Any(r => World.CanRepair(r, target))
                    ? CursorKind.Repair
                    : CursorKind.Forbidden;
            case HudMode.Capture or HudMode.Upgrade or HudMode.Repaint:
                return RefitCursor(mouse); // GameHud.Refit.cs
            case HudMode.SuperFire or HudMode.Weather:
                return SuperCursor(); // GameHud.SuperWeapons.cs
        }

        return Selection.CursorAt(mouse);
    }

    /// <summary>Scroll arrows where the camera scrolls (RtsCamera.EdgeScrollVector, also over the HUD).</summary>
    private CursorKind? EdgeScrollCursor(Vector2 mouse)
    {
        if (Camera is not { EdgeScrolling: true } camera || GetTree().Paused || !DisplayServer.WindowIsFocused() || Input.IsMouseButtonPressed(MouseButton.Middle) || camera.MouseTurning)
            return null;
        var size = GetViewport().GetVisibleRect().Size;
        if (!new Rect2(Vector2.Zero, size).HasPoint(mouse))
            return null;
        var margin = camera.EdgeMarginPixels;
        var x = mouse.X <= margin ? -1 : mouse.X >= size.X - margin - 1 ? 1 : 0;
        var y = mouse.Y <= margin ? -1 : mouse.Y >= size.Y - margin - 1 ? 1 : 0;
        return GameCursor.ScrollKind(x, y);
    }
}
