using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// QA scenario "mouse" (the original mouse scheme, Controls.SelectionController.Mouse.cs; start with --level=_Skirmish8
/// --player=N --ai=off): a left click on an own tank selects it, on the ground moves it, on an enemy attacks it; a short
/// right click clears the selection; the right button held turns and tilts the camera without touching the selection,
/// and with the left button as well it zooms; the middle button zooms; a short right click ends a building placement;
/// a left press held when the right button goes down (a click, a box, a wall line) ends without effect; a selected supply
/// centre gets its rally point by a left click; the minimap keeps its right click move order; a box still selects.
/// Screenshot: mouse_turn. Every other scenario runs in the "Modern" scheme (QaDriver.Run).
/// </summary>
public partial class QaDriver
{
    private async Task MouseScenario()
    {
        if (!await RequireGame())
            return;
        var squad = SpawnSquad(2, 0);
        var enemyOwner = _world.Players.Select(p => p.Id).FirstOrDefault(p => p != _player && _world.AreHostile(_player, p), -1);
        var enemyFaction = _world.Units.FirstOrDefault(u => u.Owner == enemyOwner) is { } any ? UnitComposer.FactionOf(any.TypeId) : ParFaction.LC;
        var enemyType = TankBlueprint(enemyFaction);
        if (squad.Count < 2 || enemyOwner < 0 || enemyType == null || _world.Find(squad[0]) is not { } tank || _world.Find(squad[1]) is not { } other)
        {
            Check("units for the mouse checks", false, $"squad {squad.Count}, enemy {enemyOwner} {enemyType}");
            return;
        }

        var (ex, ey) = FreeCellNear((tank.Position.Cell.X + 5, tank.Position.Cell.Y), 3);
        var enemy = _world.SpawnUnit(enemyType, enemyOwner, FixVec2.CellCenter(ex, ey), 0, RulesAdapter.ForBlueprint(enemyType));
        Look(enemy, 18); // in the middle: the command card covers the lower right of the screen and would take the click
        await Frames(5);
        _selection.Select([]);

        // ---- the left button selects and orders
        await Click(ScreenOf(tank));
        await Frames(2);
        Check("left click on an own tank selects it", _selection.SelectedIds.Count == 1 && _selection.SelectedIds.Contains(tank.Id), SelectedText());
        var (gx, gy) = FreeCellNear((tank.Position.Cell.X, tank.Position.Cell.Y + 3), 2);
        _orders.Clear();
        await Click(CellScreen(gx, gy));
        await Frames(2);
        Check("left click on the ground moves the selection", _orders.OfType<MoveCommand>().Any(c => c.UnitIds.Contains(tank.Id)) &&
                                                              _selection.SelectedIds.Contains(tank.Id), $"{OrderNames()}, {SelectedText()}");
        _orders.Clear();
        await Click(ScreenOf(enemy));
        await Frames(2);
        Check("left click on an enemy attacks it", _orders.OfType<AttackCommand>().Any(c => c.TargetUnitId == enemy.Id), OrderNames());
        _orders.Clear();
        await Click(ScreenOf(other), shift: true);
        await Frames(2);
        Check("Shift+left click on another own tank adds it", _selection.SelectedIds.Count == 2 && _orders.Count == 0, $"{OrderNames()}, {SelectedText()}");

        // ---- a short right click clears the selection
        await Click(CellScreen(gx, gy), MouseButton.Right);
        await Frames(2);
        Check("a short right click clears the selection", _selection.SelectedIds.Count == 0 && _orders.Count == 0, $"{OrderNames()}, {SelectedText()}");

        // ---- the right button held turns and tilts, with the left button zooms
        _selection.Select([tank.Id]);
        Look(tank, 18);
        await Frames(20);
        var center = GetViewport().GetVisibleRect().GetCenter();
        float yaw = _camera.Yaw, pitch = _camera.Pitch, distance = _camera.Distance;
        MouseButtonEvent(center, MouseButton.Right, true);
        await Frames(1);
        await RealSeconds(0.3);
        MouseMotion(center, new Vector2(60, 0), MouseButtonMask.Right);
        MouseMotion(center, new Vector2(0, 40), MouseButtonMask.Right);
        await Frames(30);
        await Shot("turn");
        MouseButtonEvent(center, MouseButton.Right, false);
        await Frames(2);
        Check("dragging right with the right button turns the view (as the turn-right key)", _camera.Yaw > yaw + 0.05f, $"yaw {yaw:0.00} → {_camera.Yaw:0.00}");
        Check("dragging down with the right button tilts the view", Mathf.Abs(_camera.Pitch - pitch) > 0.02f, $"pitch {pitch:0.00} → {_camera.Pitch:0.00}");
        Check("a long right press keeps the selection and gives no order", _selection.SelectedIds.Contains(tank.Id) && _orders.Count == 0, $"{OrderNames()}, {SelectedText()}");

        MouseButtonEvent(center, MouseButton.Right, true);
        await Frames(1);
        MouseButtonEvent(center, MouseButton.Left, true);
        await Frames(1);
        MouseMotion(center, new Vector2(0, 90), MouseButtonMask.Right | MouseButtonMask.Left);
        await Frames(30);
        MouseButtonEvent(center, MouseButton.Left, false);
        await RealSeconds(0.3);
        MouseButtonEvent(center, MouseButton.Right, false);
        await Frames(2);
        Check("both buttons dragged down zoom out", _camera.Distance > distance * 1.3f, $"distance {distance:0.0} → {_camera.Distance:0.0}");
        Check("the left button with the right one held neither selects nor orders", _selection.SelectedIds.Count == 1 && _orders.Count == 0,
            $"{OrderNames()}, {SelectedText()}");

        distance = _camera.Distance;
        MouseButtonEvent(center, MouseButton.Middle, true);
        await Frames(1);
        MouseMotion(center, new Vector2(0, -90), MouseButtonMask.Middle);
        await Frames(30);
        MouseButtonEvent(center, MouseButton.Middle, false);
        await Frames(2);
        Check("the middle button dragged up zooms in (Lost Souls)", _camera.Distance < distance / 1.3f, $"distance {distance:0.0} → {_camera.Distance:0.0}");

        // ---- a short right click ends a placement first, the selection stays
        var designs = HudCatalog.Buildings(_hud.Faction);
        if (designs.Count > 0 && Constructor() is { } builder)
        {
            _selection.Select([builder.Id]);
            await Frames(3);
            _hud.BeginPlacement(designs[0]);
            await Frames(2);
            var placing = _hud.Mode == HudMode.Place;
            await Click(CellScreen(gx, gy), MouseButton.Right);
            await Frames(2);
            Check("a short right click ends the building placement and keeps the selection",
                placing && _hud.Mode == HudMode.None && _selection.SelectedIds.Count == 1 && _selection.SelectedIds.Contains(builder.Id),
                $"placing {placing}, {_hud.Mode}, {SelectedText()}");
        }
        else
        {
            GD.Print("QA NOTE mouse: right click ends the building placement skipped (no building design or builder)");
        }

        // ---- the left button down first, then the right one: the left press ends without effect, whichever button comes up first
        _selection.Select([tank.Id]);
        Look(tank, 18);
        await Frames(20);
        _orders.Clear();
        var pad = new Vector2(40, 40);
        await LeftThenRight(ScreenOf(other), ScreenOf(other), leftUpFirst: true);
        Check("left pressed before right, the left released first: no selection of what is under it", _selection.SelectedIds.Count == 1 &&
              _selection.SelectedIds.Contains(tank.Id) && _orders.Count == 0, $"{OrderNames()}, {SelectedText()}");
        await LeftThenRight(CellScreen(gx, gy), CellScreen(gx, gy), leftUpFirst: false);
        Check("left pressed before right, the right released first: no order and the selection stays", _selection.SelectedIds.Count == 1 &&
              _selection.SelectedIds.Contains(tank.Id) && _orders.Count == 0, $"{OrderNames()}, {SelectedText()}");
        await LeftThenRight(ScreenOf(other) - pad, ScreenOf(other) + pad, leftUpFirst: true, dragTo: ScreenOf(other) + pad);
        Check("a selection box being drawn is dropped when the right button goes down", _selection.SelectedIds.Count == 1 &&
              _selection.SelectedIds.Contains(tank.Id) && _orders.Count == 0, $"{OrderNames()}, {SelectedText()}");

        // ... also a wall line being dragged: it steps back and is not confirmed at the release; the mode stays
        if (Constructor() is { } surveyor)
        {
            _selection.Select([surveyor.Id]);
            await Frames(3);
            if (_hud.WallBlueprintFor(_hud.Current) is { } wall)
            {
                _world.SetMoney(_player, 500000);
                foreach (var research in RulesAdapter.ForBlueprint(wall).RequiredResearch)
                    _world.GrantResearch(_player, research);
                _hud.BeginWall();
                await Frames(2);
                var line = FindLine(surveyor.Position.Cell, 6, (p, q) => _world.PlanWall(_player, p, q, wall) is { CanBuild: true } plan && plan.Pieces.Count(s => s.Valid) >= 3);
                if (_hud.Mode == HudMode.Line && line is { } l)
                {
                    LookCell((l.A.X + l.B.X) / 2, (l.A.Y + l.B.Y) / 2, 22);
                    await Frames(30);
                    _orders.Clear();
                    await LeftThenRight(CellScreen(l.A.X, l.A.Y), CellScreen(l.B.X, l.B.Y), leftUpFirst: true, dragTo: CellScreen(l.B.X, l.B.Y));
                    Check("a wall line dragged with the left button is not confirmed when the right one goes down", !_orders.OfType<BuildWallCommand>().Any() &&
                          _hud.Mode == HudMode.Line, $"{OrderNames()}, {_hud.Mode}");
                }
                else
                {
                    GD.Print($"QA NOTE mouse: wall line dragged with the left button skipped (no wall site near the builder, mode {_hud.Mode})");
                }

                await CancelMode();
            }
            else
            {
                GD.Print("QA NOTE mouse: wall line dragged with the left button skipped (no wall blueprint for the builder)");
            }
        }
        else
        {
            GD.Print("QA NOTE mouse: wall line dragged with the left button skipped (no builder)");
        }

        // ---- a supply centre selected: the left click on the ground sets its rally point (the cursor shows the move)
        var faction = _hud.Faction;
        if (HudCatalog.Buildings(faction).FirstOrDefault(d => d.Stats.Structure?.Role == StructureRole.SupplyCenter) is { } depotDesign)
        {
            var depotSite = FreeCells((tank.Position.Cell.X - 8, tank.Position.Cell.Y - 6), 120, 0).FirstOrDefault(c =>
                LevelLoader.FootprintCells(depotDesign.Blueprint, c.X, c.Y, 128).All(f => _world.Nav.IsPassable(f.X, f.Y) &&
                                                                                          Math.Abs(f.X - tank.Position.Cell.X) + Math.Abs(f.Y - tank.Position.Cell.Y) > 4));
            var depot = _world.SpawnStructure(depotDesign.Blueprint, _player, depotSite, LevelLoader.SimHeading(128), depotDesign.Stats,
                LevelLoader.FootprintCells(depotDesign.Blueprint, depotSite.X, depotSite.Y, 128));
            var (rx, ry) = FreeCellNear((depotSite.X - 6, depotSite.Y + 4), 4);
            _selection.Select([depot.Id]);
            LookCell(rx, ry, 26);
            await Frames(8);
            var rallyCursor = _selection.CursorAt(CellScreen(rx, ry));
            _orders.Clear();
            await Click(CellScreen(rx, ry));
            await FastForward(() => depot.RallyPoint != null, 5, 4);
            Check("a left click on the ground sets the selected supply centre's rally point", depot.RallyPoint is { } rally && Math.Abs(rally.X - rx) <= 1 && Math.Abs(rally.Y - ry) <= 1 &&
                  rallyCursor == CursorKind.Move, $"rally {depot.RallyPoint} vs {(rx, ry)}, cursor {rallyCursor}");
            _selection.Select([]);
            _world.ScriptKillUnit(depot.Id);
        }
        else
        {
            GD.Print($"QA NOTE mouse: supply centre rally point by a left click skipped (no supply centre design for {faction})");
        }

        // ---- the minimap keeps its right click: a move order in this scheme too
        if (Find<Minimap>(GetTree().CurrentScene) is { } minimap)
        {
            _selection.Select([tank.Id]);
            await Frames(3);
            var rect = minimap.GetGlobalRect();
            _orders.Clear();
            await Click(rect.Position + rect.Size * 0.45f, MouseButton.Right);
            await Frames(3);
            Check("a right click on the minimap orders a move and keeps the selection", _orders.OfType<MoveCommand>().Any() && _selection.SelectedIds.Contains(tank.Id), $"{OrderNames()}, {SelectedText()}");
        }
        else
        {
            GD.Print("QA NOTE mouse: right click on the minimap skipped (no minimap in the scene)");
        }

        // ---- the box still selects
        _selection.Select([]);
        Look(tank, 18);
        await Frames(20);
        Vector2 a = ScreenOf(tank), b = ScreenOf(other);
        await Drag(a.Min(b) - pad, a.Max(b) + pad);
        Check("a left drag selects both tanks", _selection.SelectedIds.Contains(tank.Id) && _selection.SelectedIds.Contains(other.Id), SelectedText());

        // The scenarios after this one count on their own squads and enemies.
        _selection.Select([]);
        foreach (var id in squad.Append(enemy.Id))
            _world.ScriptKillUnit(id);
        await FastForward(() => false, 2, 4);
    }

    /// <summary>
    /// The left button goes down at <paramref name="left"/> (and drags to <paramref name="dragTo"/> when given), then the
    /// right one at <paramref name="right"/>; the buttons come up at <paramref name="right"/> in the order given.
    /// </summary>
    private async Task LeftThenRight(Vector2 left, Vector2 right, bool leftUpFirst, Vector2? dragTo = null)
    {
        Motion(left);
        MouseButtonEvent(left, MouseButton.Left, true);
        await Frames(1);
        if (dragTo is { } to)
        {
            Motion(to, MouseButtonMask.Left);
            await Frames(1);
        }

        MouseButtonEvent(right, MouseButton.Right, true);
        await Frames(1);
        MouseButtonEvent(right, leftUpFirst ? MouseButton.Left : MouseButton.Right, false);
        await Frames(1);
        MouseButtonEvent(right, leftUpFirst ? MouseButton.Right : MouseButton.Left, false);
        await Frames(2);
    }

    private string SelectedText() => "selected [" + string.Join(", ", _selection.SelectedIds) + "]";

    private void MouseMotion(Vector2 at, Vector2 relative, MouseButtonMask mask) =>
        Push(new InputEventMouseMotion { Position = at, GlobalPosition = at, Relative = relative, ButtonMask = mask });

    /// <summary>Waits real time (the right button's click limit counts milliseconds, not frames).</summary>
    private async Task RealSeconds(double seconds) =>
        await ToSignal(GetTree().CreateTimer(seconds, processAlways: true, processInPhysics: false, ignoreTimeScale: true), SceneTreeTimer.SignalName.Timeout);
}
