using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Earth2150.World;
using Godot;

namespace Earth2150.Controls;

/// <summary>
/// Selection and orders by mouse, in the scheme chosen under "Maussteuerung" (Menu.GameSettings.MouseScheme):
/// - Original (the default; SelectionController.Mouse.cs): the left button selects own units and gives the order the
///   cursor shows, a short right click cancels or clears the selection, the right button held turns the camera.
/// - Modern: left click selects a unit, right click gives the order.
/// - Left drag draws a selection box; Shift adds, Ctrl+click toggles. Double click selects all visible units of the same type.
/// - The order click moves (formation spread around the target), or attacks when clicking an enemy; selected
///   factories get their rally point set instead. With Shift it puts the order at the end of the units' order lists
///   (the port's queue); while "Befehle aufzeichnen" is on, orders are recorded (Simulation SimWorld.Behaviour).
/// - Ctrl+1..9, 0 stores a control group (10 groups as in the original), 1..9, 0 recalls it (pressing twice centers the camera).
/// - H holds the position (the original's "Feste Position", UI.GameHud.Orders); S is camera movement.
/// - The original's "select all visible" keys (all, military, ground, air, civil), the camera to the selection and the
///   follow camera (Controls.KeyActions).
/// A HUD mode (building placement, targeting) can take over the mouse through <see cref="ModalInput"/>.
/// </summary>
public partial class SelectionController : Control
{
    private const float DragThreshold = 6f;
    private const double DoubleClickSeconds = 0.35;
    /// <summary>
    /// The original scheme's double click: the second click within 0x190 ms and 3 px of the first (Earth2150.exe 0x66EF40,
    /// LostSouls.exe 0x6845D0); the modern scheme keeps <see cref="DoubleClickSeconds"/> and no distance.
    /// </summary>
    private const double OriginalDoubleClickSeconds = 0.4;
    private const float OriginalDoubleClickPixels = 3f;

    private readonly HashSet<int> _selected = [];
    private readonly Dictionary<int, List<int>> _groups = new();
    private Vector2 _dragStart;
    private bool _pressing, _dragging;
    private double _lastClickTime = -1;
    private Vector2 _lastClickAt;
    /// <summary>The cursor's own list of the selected units that can move (<see cref="CursorAt"/> is polled: no new list per call).</summary>
    private readonly List<int> _cursorMobile = [];
    private int _lastGroup = -1;
    private double _lastGroupTime;

    public SimulationView View { get; set; } = null!;
    public Camera.RtsCamera Camera { get; set; } = null!;
    public int Player { get; set; } = 1;
    public Func<Vector2, Vector3?> GroundPicker { get; set; } = _ => null;

    /// <summary>
    /// Modal handler (building placement, attack/rally targeting). Receives every unhandled input event first and
    /// returns true to consume it; normal selection and orders are skipped while it consumes.
    /// </summary>
    public Func<InputEvent, bool>? ModalInput { get; set; }

    /// <summary>Raised after an order click set the rally point of selected factories or supply centres (cell).</summary>
    public event Action<int, int>? RallyPointSet;

    /// <summary>Raised for every order the local player gives units (move, attack, stop, harvest, build, ...), e.g. for voice responses.</summary>
    public event Action<Command>? OrderIssued;

    /// <summary>"Befehle aufzeichnen" is on (UI.GameHud.Orders): orders go into the units' recordings.</summary>
    public bool RecordingOrders { get; set; }

    /// <summary>How an order joins the units' order lists: recorded while recording, at the end with Shift, else now.</summary>
    public OrderQueue QueueFor(bool shift) => RecordingOrders ? OrderQueue.Record : shift ? OrderQueue.Append : OrderQueue.Now;

    /// <summary>Issues a player's unit order to the simulation and raises <see cref="OrderIssued"/> (the HUD's orders go through here too).</summary>
    public void IssueOrder(Command order)
    {
        View.World.Issue(order);
        OrderIssued?.Invoke(order);
    }

    /// <summary>
    /// The attack order of a click on an enemy, with its mark. A remembered building may no longer exist (<see cref="UnitView.Ghost"/>)
    /// or have gone to a player who is no enemy, whom the simulation does not let them attack: the units then do what they do for any
    /// target out of sight (SimWorld.UpdateMovement), drive to where it was last seen and give up there. One last seen with a player who
    /// is no enemy is not attacked, whoever has it now; the player's own one is (lost there, it is attacked as an enemy's). They answer as to an attack, so the order does not tell. The armed units move, and with
    /// them the selected members of their platoons: an attack names every unit, so a move that left the unarmed ones out would set the
    /// named ones apart from their platoon (SimWorld.NotePlatoonOrder); loose unarmed units stay where they are, as at an attack.
    /// <paramref name="selection"/>: the selected units, whose armed buildings (the original's building command 8) fire at a target seen
    /// now and keep no order list; they get the order only where <see cref="TowersTakeAttack"/> says so, as the cursor shows. One mark and
    /// one <see cref="OrderIssued"/> for the whole selection.
    /// </summary>
    internal void IssueAttack(UnitView target, List<int> ids, OrderQueue queue, IReadOnlyList<Unit>? selection = null)
    {
        var attack = new AttackCommand(Player, ids, target.Unit.Id, queue);
        var world = View.World;
        List<int>? buildings = null;
        if (selection != null)
        {
            var taking = new List<int>();
            if (TowersTakeAttack(selection, target, taking))
                buildings = taking;
        }

        var towers = buildings != null ? new AttackCommand(Player, buildings, target.Unit.Id, OrderQueue.Now) : null;
        if (ids.Count == 0 && towers == null)
            return;
        // Seen as an enemy's, or as the own one: an own building lost to an enemy out of sight, or while its world was not shown, is
        // attacked as an enemy's would be (its pick asks the owner now).
        var hostileAsSeen = target.SeenOwner == Player || world.AreHostile(Player, target.SeenOwner);
        if (target.Ghost || (target.FogFrozen && !(hostileAsSeen && world.AreHostile(Player, target.Unit.Owner))))
        {
            var (x, y) = target.Unit.Position.Cell;
            var movers = hostileAsSeen ? ArmedWithPlatoons(world, ids) : [];
            MoveEach(world, movers, x, y, target.Unit.Layer, queue);
            // The unarmed others get the attack itself. It does nothing but what an order always does, to their order lists: without it
            // the list would tell. Armed ones that stay (one last seen with no enemy) get nothing, standing or not: it may be an enemy's now.
            var others = ids.Except(movers).Where(id => world.Find(id) is { Weapons.Count: 0 }).ToList();
            if (others.Count > 0)
                world.Issue(attack with { UnitIds = others });
            OrderIssued?.Invoke(attack);
        }
        else
        {
            if (towers != null)
                world.Issue(towers);
            if (ids.Count > 0)
                IssueOrder(attack);
            else if (towers != null)
                OrderIssued?.Invoke(towers);
        }

        MoveMarker.Spawn(View, target.GlobalPosition, new Color(1f, 0.3f, 0.25f));
    }

    /// <summary>
    /// Whether the selected armed buildings take an attack order against a target (the attack cursor and <see cref="IssueAttack"/> both ask
    /// this): the view is seen now (a ghost or a remembered view is not asked: the building would not go there) and the simulation takes
    /// the order for a building of the selection (SimWorld.TakesAttackOrder). <paramref name="ids"/> collects those buildings. An indexed
    /// loop: the cursor asks it many times a second.
    /// </summary>
    internal bool TowersTakeAttack(IReadOnlyList<Unit> selection, UnitView target, List<int>? ids = null)
    {
        if (target.Ghost || target.FogFrozen)
            return false;
        var any = false;
        for (var i = 0; i < selection.Count; i++)
        {
            if (!GameHud.IsArmedBuilding(selection[i]) || !View.World.TakesAttackOrder(selection[i], target.Unit))
                continue;
            any = true;
            if (ids == null)
                return true;
            ids.Add(selection[i].Id);
        }

        return any;
    }

    /// <summary>
    /// Sends units to a place as to a target there: each loose unit with a move of its own, since one move for several would spread
    /// them in formation (SimWorld.FormationCells), which an attack or a take-over does not. The members of platoons go together, as a
    /// platoon is moved.
    /// </summary>
    private void MoveEach(SimWorld world, List<int> ids, int x, int y, int layer, OrderQueue queue = OrderQueue.Now)
    {
        var together = ids.Where(id => world.Find(id) is { PlatoonId: not 0 }).ToList();
        if (together.Count > 0)
            world.Issue(new MoveCommand(Player, together, x, y, layer, queue));
        foreach (var id in ids)
        {
            if (world.Find(id) is { PlatoonId: 0 })
                world.Issue(new MoveCommand(Player, [id], x, y, layer, queue));
        }
    }

    /// <summary>The armed units among <paramref name="ids"/> and the other members of their platoons among them.</summary>
    private static List<int> ArmedWithPlatoons(SimWorld world, List<int> ids)
    {
        var units = ids.Select(world.Find).OfType<Unit>().ToList();
        var platoons = units.Where(u => u.Weapons.Count > 0 && u.PlatoonId != 0).Select(u => u.PlatoonId).ToHashSet();
        return units.Where(u => u.Weapons.Count > 0 || (u.PlatoonId != 0 && platoons.Contains(u.PlatoonId))).Select(u => u.Id).ToList();
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore; // draw-only overlay; input arrives via _UnhandledInput
        View.TickEvents += OnTickEvents;
    }

    public override void _ExitTree()
    {
        if (View != null)
            View.TickEvents -= OnTickEvents;
    }

    private readonly List<int> _closure = [];

    /// <summary>Membership of platoons changes on ticks (units join, are taken over, leave): the selection stays closed over them.</summary>
    private void OnTickEvents(IReadOnlyList<SimEvent> events)
    {
        if (_selected.Count == 0)
            return;
        var world = View.World;
        if (PlatoonSelection.Close(world, _selected, _closure))
        {
            RefreshRings();
            return;
        }

        // The leader may have changed (it died, or another member took the lead): only selected units show the marker.
        foreach (var id in _selected)
        {
            if (View.ViewOf(id) is { } view && world.Find(id) is { } unit)
                view.Leader = LeadsPlatoon(world, unit);
        }
    }

    private UnitView? _hovered;
    private double _hoverCheck;

    /// <summary>Marks the unit under the mouse (faint ring and health bar, see UnitView.SetHovered) a few times a second.</summary>
    public override void _Process(double delta)
    {
        if (RunFlags.Capture || View?.World == null)
            return;
        _hoverCheck -= delta;
        if (_hoverCheck > 0)
            return;
        _hoverCheck = 0.05;

        var mouse = GetViewport().GetMousePosition();
        var overHud = GetViewport().GuiGetHoveredControl() != null;
        var hit = overHud || _dragging ? null : HoverAt(mouse);
        if (hit == _hovered)
            return;
        if (_hovered != null && IsInstanceValid(_hovered))
            _hovered.SetHovered(false);
        _hovered = hit;
        hit?.SetHovered(true, enemy: hit.Unit.Owner != Player);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (RunFlags.IgnoreInput || View?.World == null)
            return;

        // Original mouse scheme: the right button turns the camera and cancels with a click (SelectionController.Mouse.cs).
        if (OriginalMouse && OriginalMouseInput(@event))
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        if (ModalInput?.Invoke(@event) == true)
        {
            _pressing = _dragging = false;
            QueueRedraw();
            GetViewport().SetInputAsHandled();
            return;
        }

        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } left:
                if (left.Pressed)
                {
                    _pressing = true;
                    _dragging = false;
                    _dragStart = left.Position;
                }
                else if (_pressing)
                {
                    _pressing = false;
                    if (_dragging)
                        SelectBox(new Rect2(_dragStart, left.Position - _dragStart).Abs(), left.ShiftPressed);
                    else if (OriginalMouse)
                        LeftClick(left.Position, left.ShiftPressed, left.CtrlPressed); // the cursor's order or a selection
                    else
                        Click(left.Position, left.ShiftPressed, left.CtrlPressed);
                    _dragging = false;
                    QueueRedraw();
                }

                GetViewport().SetInputAsHandled();
                break;

            case InputEventMouseMotion motion when _pressing && !Camera.MouseTurning: // the box stays put while the right button turns the view
                if (!_dragging && motion.Position.DistanceTo(_dragStart) > DragThreshold)
                    _dragging = true;
                QueueRedraw();
                break;

            case InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true } right: // modern scheme (the original one never gets here)
                OrderMove(right.Position, QueueFor(right.ShiftPressed));
                GetViewport().SetInputAsHandled();
                break;

            case InputEventKey { Pressed: true, Echo: false } key:
                HandleKey(key);
                break;
        }
    }

    public override void _Draw()
    {
        if (!_dragging)
            return;
        var rect = new Rect2(_dragStart, GetLocalMousePosition() - _dragStart).Abs();
        DrawRect(rect, new Color(0.3f, 1f, 0.4f, 0.12f));
        DrawRect(rect, new Color(0.4f, 1f, 0.5f, 0.9f), filled: false, width: 1.5f);
    }

    /// <summary>
    /// Records a left click as the last one and tells whether it is a double click, i.e. follows the previous click in time
    /// (and, in the original scheme, in place). The original scheme records every left click the selection gets, an
    /// order's included (the original synthesizes double clicks from the last click whatever it did; clicks a HUD mode takes
    /// are not seen here); the modern one only selection clicks.
    /// </summary>
    private bool RegisterClick(Vector2 screen)
    {
        var now = Time.GetTicksMsec() / 1000.0;
        // Original scheme: the original's limits (OriginalDoubleClickSeconds); the modern one keeps its time and no distance.
        var isDoubleClick = OriginalMouse
            ? now - _lastClickTime < OriginalDoubleClickSeconds && screen.DistanceTo(_lastClickAt) <= OriginalDoubleClickPixels
            : now - _lastClickTime < DoubleClickSeconds;
        _lastClickTime = now;
        _lastClickAt = screen;
        return isDoubleClick;
    }

    private void Click(Vector2 screen, bool additive, bool toggle) => Click(screen, additive, toggle, RegisterClick(screen));

    private void Click(Vector2 screen, bool additive, bool toggle, bool isDoubleClick)
    {
        var hit = UnitAt(screen);

        if (hit != null && isDoubleClick)
        {
            // All own units of this type that are on screen.
            var screenRect = GetViewport().GetVisibleRect();
            SetSelection(OwnViews().Where(v => v.Unit.TypeId == hit.Unit.TypeId && OnScreen(v, screenRect)).Select(v => v.Unit.Id), additive);
            return;
        }

        if (hit == null)
        {
            if (!additive && !toggle)
                SetSelection([], false);
            return;
        }

        if (toggle && _selected.Contains(hit.Unit.Id))
        {
            Deselect([hit.Unit.Id]); // a platoon goes as a whole
        }
        else
        {
            SetSelection([hit.Unit.Id], additive || toggle);
        }
    }

    /// <summary>
    /// Box selection prefers units: buildings are only picked when the box holds no units, and works (walls, bridges,
    /// laser fences) never, so dragging over a fortified base selects its army.
    /// </summary>
    private void SelectBox(Rect2 rect, bool additive)
    {
        var inBox = OwnViews().Where(v => OnScreen(v, rect) && v.Unit.Stats.Works == WorksKind.None).Select(v => v.Unit).ToList();
        var units = inBox.Where(u => !u.IsStructure).ToList();
        SetSelection((units.Count > 0 ? units : inBox).Select(u => u.Id), additive);
    }

    /// <summary>Orders the current selection to a map cell (used by the minimap); selected buildings that take a rally point set it.</summary>
    public void OrderMoveToCell(int x, int y)
    {
        if (_selected.Count == 0)
            return;
        var mobile = MobileSelection();
        if (mobile.Count > 0)
            IssueOrder(new MoveCommand(Player, mobile, x, y, LayerView.ActiveLayer));
        SetRallyPoints(x, y);
    }

    private void OrderMove(Vector2 screen, OrderQueue queue = OrderQueue.Now)
    {
        if (_selected.Count == 0)
            return;

        // Order click on an enemy attacks it; anywhere else moves (buildings never move: factories get a rally point).
        // CursorAt (SelectionController.Cursor.cs) follows this order of cases: the original scheme's left click goes by it.
        var mobile = MobileSelection();
        if (UnitAt(screen, enemies: true) is { } enemy && mobile.Count > 0)
        {
            CaptureOrder(enemy, ref mobile); // repair units take a disabled enemy over (SelectionController.Support.cs)
            if (mobile.Count == 0)
                return;
            IssueAttack(enemy, mobile, queue);
            return;
        }

        // Order click on the own campaign transporter (the original model): the selected units board it.
        if (View.World.Transporters.Count > 0 && UnitAt(screen) is { } own && View.World.IsTransporterUnit(own.Unit.Id) &&
            mobile.Where(id => id != own.Unit.Id).ToList() is { Count: > 0 } passengers)
        {
            IssueOrder(new TravelCommand(Player, passengers, -1));
            MoveMarker.Spawn(View, own.GlobalPosition, new Color(1f, 0.85f, 0.35f));
            return;
        }

        if (GroundPicker(screen) is not { } point)
            return;
        int x = Mathf.FloorToInt(point.X), y = Mathf.FloorToInt(point.Z);

        // Order click on a damaged own unit or building repairs it, on a unit short of ammunition supplies it, on a
        // supply centre reloads there (SelectionController.Support.cs); the rest of the selection moves as usual.
        if (SupportOrder(screen, point, x, y, ref mobile, queue))
            return;
        // Order click on a teleporter: selected teleporters connect to it, vehicles drive onto its pad (SelectionController.Teleport.cs).
        if (TeleportOrder(screen, point, x, y, ref mobile))
            return;

        // Order click on an own building: builders (re)build an unfinished site that takes help (SimWorld.TakesHelp), harvesters resume gathering at a mine or
        // refinery; the rest of the selection moves there as usual. The original scheme's left click follows CursorAt, which
        // goes by the picked unit, so there the building its model is picked by comes first and the one on the cell second;
        // the modern right click keeps the one on the cell (a finished model can cover the cell of a neighbouring site).
        if (mobile.Count > 0 && (OriginalMouse && UnitAt(screen)?.Unit is { IsStructure: true } picked ? picked : OwnStructureAt(x, y)) is { } building)
        {
            var world = View.World;
            var builders = SimWorld.TakesHelp(building) ? mobile.Where(id => world.Find(id) is { Stats.CanBuild: true }).ToList() : [];
            var harvesters = building.Stats.Structure?.Role is StructureRole.Mine or StructureRole.Refinery or StructureRole.MiningRefinery
                ? mobile.Where(id => world.Find(id) is { Stats.Harvest: not null }).ToList()
                : [];
            // Shift: at the end of their order lists, like moves (SimWorld.Behaviour).
            if (builders.Count > 0)
                IssueOrder(new AssistBuildCommand(Player, builders, building.Id, queue));
            // Routes (Simulation SimWorld.Routes; the original's scripts take these orders from the order click): a transporter on a mine
            // fetches from it, on a refinery or transport base unloads there; a digging harvester unloads at that refinery.
            var role = building.Stats.Structure?.Role;
            var sluice = building.Stats.Structure?.Sluice ?? false;
            // The route commands start at once and clear the order list: with Shift the harvesters take the queued harvest order below.
            var routed = building.UnderConstruction || queue != OrderQueue.Now
                ? []
                : harvesters.Where(id => world.Find(id)?.Stats.Harvest is { } h &&
                                         (role == StructureRole.Mine ? h.Mode == HarvestMode.Carry : role == StructureRole.Refinery && (h.Mode == HarvestMode.Dig || !sluice)))
                    .ToList();
            if (routed.Count > 0)
            {
                IssueOrder(role == StructureRole.Mine
                    ? new SetContainerSourceCommand(Player, routed, building.Id)
                    : new SetContainerDestinationCommand(Player, routed, building.Id));
                harvesters = harvesters.Except(routed).ToList();
                mobile = mobile.Except(routed).ToList();
            }

            if (harvesters.Count > 0)
                IssueOrder(new HarvestCommand(Player, harvesters, queue));
            if (routed.Count > 0 && builders.Count + harvesters.Count == 0)
            {
                MoveMarker.Spawn(View, point, new Color(1f, 0.85f, 0.35f));
                if (mobile.Count == 0)
                    return;
            }
            if (builders.Count + harvesters.Count > 0)
            {
                MoveMarker.Spawn(View, point, QueueColor(queue) ?? new Color(1f, 0.85f, 0.35f));
                mobile = mobile.Except(builders).Except(harvesters).ToList();
                if (mobile.Count == 0)
                    return;
            }
        }

        // Order click on ore with digging harvesters: their harvest point (SimWorld.Routes; units\Harvester.eco SetHarvestPoint). It
        // starts at once and clears the order list: with Shift the digger takes the queued move below, as before.
        if (mobile.Count > 0 && queue == OrderQueue.Now && LayerView.ActiveLayer == SimWorld.SurfaceLayer && View.World.Nav.InBounds(x, y) && View.World.Resources[x, y] > 0 && OwnStructureAt(x, y) == null)
        {
            var world = View.World;
            var diggers = mobile.Where(id => world.Find(id)?.Stats.Harvest is { Mode: HarvestMode.Dig }).ToList();
            if (diggers.Count > 0)
            {
                IssueOrder(new SetHarvestPointCommand(Player, diggers, x, y));
                mobile = mobile.Except(diggers).ToList();
                if (mobile.Count == 0)
                {
                    MoveMarker.Spawn(View, point, new Color(1f, 0.85f, 0.35f));
                    return;
                }
            }
        }

        if (mobile.Count > 0)
            IssueOrder(new MoveCommand(Player, mobile, x, y, LayerView.ActiveLayer, queue)); // the layer in view (paths use tunnel entrances)
        var rally = SetRallyPoints(x, y);
        if (mobile.Count > 0 || rally)
            MoveMarker.Spawn(View, point, mobile.Count == 0 ? new Color(1f, 0.85f, 0.35f) : QueueColor(queue));
    }

    /// <summary>Marker colour of an order: green now, light blue at the end of the list, red when recorded; null: the default.</summary>
    public static Color? QueueColor(OrderQueue queue) => queue switch
    {
        OrderQueue.Append => new Color(0.45f, 0.8f, 1f),
        OrderQueue.Record => new Color(1f, 0.35f, 0.3f),
        _ => null,
    };

    /// <summary>Own living building covering cell (x, y) on the layer in view (footprint, so the whole building is clickable). A polled path (the cursor): no LINQ or lambdas.</summary>
    private Unit? OwnStructureAt(int x, int y)
    {
        var units = View.World.Units;
        for (var i = 0; i < units.Count; i++)
        {
            var u = units[i];
            if (u is { IsStructure: true, IsAlive: true } && u.Owner == Player && u.Layer == LayerView.ActiveLayer &&
                (u.Position.Cell == (x, y) || u.Footprint.Contains((x, y))))
                return u;
        }

        return null;
    }

    /// <summary>Selected own units that can move (no buildings), in id order.</summary>
    private List<int> MobileSelection() =>
        _selected.Where(id => View.World.Find(id) is { IsStructure: false }).OrderBy(id => id).ToList();

    /// <summary>
    /// A finished factory, supply centre (its transporters' rally point), teleporter or tunnel entrance (where units that come out of it
    /// drive on): what <see cref="SetRallyPoints"/> and the cursor go by. The original's 0xFB takes the same buildings and the LC base.
    /// </summary>
    private static bool CanSetRallyPoint(Unit unit) =>
        unit is { IsStructure: true, UnderConstruction: false } &&
        unit.Stats.Structure?.Role is StructureRole.Factory or StructureRole.SupplyCenter or StructureRole.Teleporter or StructureRole.TunnelEntrance;

    /// <summary>Sets the rally point of every selected own building that takes one, on the layer in view; returns whether there was one.</summary>
    private bool SetRallyPoints(int x, int y)
    {
        var any = false;
        foreach (var id in _selected.OrderBy(id => id))
        {
            if (View.World.Find(id) is not { } unit || !CanSetRallyPoint(unit))
                continue;
            View.World.Issue(new SetRallyPointCommand(Player, id, x, y, LayerView.ActiveLayer));
            any = true;
        }

        if (any)
            RallyPointSet?.Invoke(x, y);
        return any;
    }

    private void HandleKey(InputEventKey key)
    {
        var platoonKey = InputBindings.PlatoonOf(key); // Alt+1..0: the platoon with that number (the icons, the tab); Shift adds
        if (platoonKey > 0)
        {
            SelectPlatoon(platoonKey, key.ShiftPressed);
            var now = Time.GetTicksMsec() / 1000.0;
            if (_lastPlatoonKey == platoonKey && now - _lastPlatoonKeyTime < 0.4 && _selected.Count > 0)
                CenterCameraOnSelection();
            _lastPlatoonKey = platoonKey;
            _lastPlatoonKeyTime = now;
            GetViewport().SetInputAsHandled();
            return;
        }

        var group = InputBindings.GroupOf(key); // rebindable keys; Ctrl stores, Shift adds
        if (group > 0)
        {
            if (key.CtrlPressed)
            {
                _groups[group] = _selected.ToList();
            }
            else if (_groups.TryGetValue(group, out var ids))
            {
                SetSelection(ids.Where(id => View.World.Find(id) != null), key.ShiftPressed);
                var now = Time.GetTicksMsec() / 1000.0;
                if (_lastGroup == group && now - _lastGroupTime < 0.4 && _selected.Count > 0)
                    CenterCameraOnSelection();
                _lastGroup = group;
                _lastGroupTime = now;
            }

            GetViewport().SetInputAsHandled();
        }
        else if (InputBindings.Is(KeyActions.CameraToSelection, key))
        {
            CenterCameraOnSelection();
            GetViewport().SetInputAsHandled();
        }
        else if (InputBindings.Is(KeyActions.CameraFollow, key))
        {
            ToggleFollow();
            GetViewport().SetInputAsHandled();
        }
        else if (VisibleKindOf(key) is { } kind && Persistence.GameSession.Current is not { IsReplay: true })
        {
            SelectVisible(kind, key.ShiftPressed);
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>Which units the original's "Alle sichtbaren … auswählen" keys pick.</summary>
    public enum VisibleKind
    {
        All,
        /// <summary>Armed units ("Kampfeinheiten").</summary>
        Military,
        /// <summary>Everything that does not fly (vehicles, ships).</summary>
        Ground,
        Air,
        /// <summary>Unarmed units ("Zivileinheiten": builders, harvesters, repair, supply, transport).</summary>
        Civil,
    }

    private static VisibleKind? VisibleKindOf(InputEventKey key) =>
        InputBindings.Is(KeyActions.SelectVisible, key) ? VisibleKind.All
        : InputBindings.Is(KeyActions.SelectMilitaryVisible, key) ? VisibleKind.Military
        : InputBindings.Is(KeyActions.SelectGroundVisible, key) ? VisibleKind.Ground
        : InputBindings.Is(KeyActions.SelectAirVisible, key) ? VisibleKind.Air
        : InputBindings.Is(KeyActions.SelectCivilVisible, key) ? VisibleKind.Civil
        : null;

    /// <summary>Selects the own units of a kind that are on screen (no buildings or works; <paramref name="additive"/>: Shift).</summary>
    public void SelectVisible(VisibleKind kind, bool additive = false)
    {
        var screen = GetViewport().GetVisibleRect();
        var ids = OwnViews().Where(v => v.Visible && !v.Ghost && v.Unit is { IsAlive: true, IsStructure: false, Stats.Works: WorksKind.None } && Fits(kind, v.Unit) && OnScreen(v, screen))
            .Select(v => v.Unit.Id).ToList();
        SetSelection(ids, additive);
    }

    private static bool Fits(VisibleKind kind, Unit unit) => kind switch
    {
        VisibleKind.Military => unit.Stats.Weapons.Count > 0,
        VisibleKind.Civil => unit.Stats.Weapons.Count == 0,
        VisibleKind.Ground => !unit.IsAircraft,
        VisibleKind.Air => unit.IsAircraft, // landed aircraft too
        _ => true,
    };

    /// <summary>
    /// The original's follow camera: the camera follows the units selected now (their middle) until the key is pressed
    /// again, the camera is moved by hand or they are all gone (Camera.RtsCamera.Follow).
    /// </summary>
    public void ToggleFollow()
    {
        if (_following && Camera.Follow != null)
        {
            Camera.Follow = null;
            return;
        }

        var ids = _selected.Where(id => View.World.Find(id) is { IsAlive: true }).OrderBy(id => id).ToList();
        if (ids.Count == 0)
            return;
        _following = true;
        Camera.FollowEnded -= OnFollowEnded;
        Camera.FollowEnded += OnFollowEnded;
        Camera.Follow = () =>
        {
            var views = ids.Select(View.ViewOf).Where(v => v != null && IsInstanceValid(v) && v.Unit.IsAlive && !v.Ghost).ToList();
            return views.Count == 0 ? null : views.Aggregate(Vector3.Zero, (sum, v) => sum + v!.GlobalPosition) / views.Count;
        };
    }

    /// <summary>Whether the camera follows units this controller picked.</summary>
    public bool Following => _following && Camera.Follow != null;

    private bool _following;

    private void OnFollowEnded() => _following = false;

    private int _lastPlatoonKey;
    private double _lastPlatoonKeyTime;

    /// <summary>The camera to the middle of the selection (the original's Num 0, "Ausgewählte Einheit zeigen").</summary>
    public void CenterCameraOnSelection() => CenterCameraOn(_selected);

    /// <summary>Looks at the middle of some units (the platoons tab, the select-platoon keys pressed twice).</summary>
    public void CenterCameraOn(IEnumerable<int> ids)
    {
        var views = ids.Select(View.ViewOf).Where(v => v is { Ghost: false }).ToList();
        if (views.Count == 0)
            return;
        var center = views.Aggregate(Vector3.Zero, (sum, v) => sum + v!.GlobalPosition) / views.Count;
        Camera.LookAtPoint(center, instant: false);
    }

    /// <summary>The numbers on the platoons (the icons, the tab, the keys): see <see cref="PlatoonNumbers"/>.</summary>
    public PlatoonNumbers Numbers { get; } = new();

    /// <summary>Selects the player's platoon with this number (the key Alt+number); false when there is none.</summary>
    public bool SelectPlatoon(int number, bool additive)
    {
        Numbers.Update(View.World, Player);
        if (Numbers.WithNumber(View.World, Player, number) is not { } platoon)
            return false;
        SetSelection(platoon.Members.Select(m => m.UnitId), additive);
        return true;
    }

    private void SetSelection(IEnumerable<int> ids, bool additive)
    {
        if (!additive)
            _selected.Clear();
        PlatoonSelection.Expand(View.World, ids, _selected); // whole platoons
        RefreshRings();
    }

    /// <summary>Currently selected unit/building ids.</summary>
    public IReadOnlyCollection<int> SelectedIds => _selected;

    /// <summary>Replaces (or extends) the selection, e.g. from the HUD's selection panel.</summary>
    public void Select(IEnumerable<int> ids, bool additive = false) => SetSelection(ids, additive);

    /// <summary>Removes ids from the selection.</summary>
    public void Deselect(IEnumerable<int> ids)
    {
        var all = new HashSet<int>();
        PlatoonSelection.Expand(View.World, ids, all); // a platoon is deselected as a whole
        foreach (var id in all)
            _selected.Remove(id);
        RefreshRings();
    }

    /// <summary>Own unit (or enemy unit) under a screen position, or null.</summary>
    public UnitView? UnitAtScreen(Vector2 screen, bool enemies = false) => UnitAt(screen, enemies);

    /// <summary>Raised whenever the selection changes.</summary>
    public event Action? SelectionChanged;

    private void RefreshRings()
    {
        var world = View.World;
        foreach (var view in View.Views)
        {
            view.Selected = !view.Ghost && _selected.Contains(view.Unit.Id);
            view.Leader = LeadsPlatoon(world, view.Unit);
        }

        SelectionChanged?.Invoke();
    }

    private static bool LeadsPlatoon(SimWorld world, Unit unit) =>
        unit.PlatoonId != 0 && world.FindPlatoon(unit.PlatoonId) is { } platoon && platoon.LeaderId == unit.Id;

    /// <summary>
    /// Own units on the layer in view (units on the other layer are hidden and cannot be picked), but not LC's building
    /// transporters, which take no orders (Simulation.SimWorld.LcDelivery).
    /// </summary>
    private IEnumerable<UnitView> OwnViews() =>
        View.Views.Where(v => v.Unit.Owner == Player && !v.Ghost && LayerView.Shows(v.Unit.Layer) && v.Unit.DeliveryRole == DeliveryRole.None);

    private bool OnScreen(UnitView view, Rect2 rect)
    {
        var position = view.PickPoint;
        return !Camera.Camera.IsPositionBehind(position) && rect.HasPoint(Camera.Camera.UnprojectPosition(position));
    }

    /// <summary>What hovering marks at a screen position: own and enemy ones in one pass, so a unit goes before a building of either side.</summary>
    internal UnitView? HoverAt(Vector2 screen) => PickAt(screen, own: true, enemies: true);

    /// <summary>Own (or enemy) unit or building under a screen position (see <see cref="PickAt"/>).</summary>
    private UnitView? UnitAt(Vector2 screen, bool enemies = false) => PickAt(screen, own: !enemies, enemies: enemies);

    /// <summary>
    /// Unit or building under a screen position, among own and/or enemy ones. A unit is picked within a radius of its
    /// position on screen that scales with its apparent size, an own one before an enemy one. Only then a building: the
    /// nearest along the view ray of those whose model (<see cref="UnitView.ModelHit"/>, the bounds of its meshes) or
    /// one of whose cells (the ground under the cursor, also on a slope) the ray meets, so a building in front goes
    /// before one whose cell lies behind it on screen; a small disc keeps a building pickable at far zoom. Enemies
    /// hidden by the fog of war cannot be picked; remembered buildings can (an attack order heads for them), also one that no
    /// longer exists: its view is a <see cref="UnitView.Ghost"/>, and the pointer must not tell. The original remembers no buildings
    /// and picks among the objects it draws (Earth2150.exe 0x5D41E0), so there one out of sight is no target.
    /// </summary>
    private UnitView? PickAt(Vector2 screen, bool own, bool enemies)
    {
        UnitView? ownUnit = null, enemyUnit = null, building = null;
        float ownDistance = float.MaxValue, enemyDistance = float.MaxValue, buildingDepth = float.MaxValue;
        var camera = Camera.Camera;
        var origin = camera.ProjectRayOrigin(screen);
        var ray = camera.ProjectRayNormal(screen);
        (int X, int Y) cell = default;
        var groundDepth = float.NaN; // NaN: not looked up yet; infinity: no ground under the cursor
        foreach (var view in View.Views)
        {
            // A remembered building is nobody's own, standing or a ghost: in a replay one of the recording player's buildings may be
            // remembered by the player watched (an own building is never remembered by its owner, who always sees it).
            var isOwn = view.Unit.Owner == Player && !view.Ghost && !view.FogFrozen;
            if (!(isOwn ? own : enemies) || !view.Visible || (isOwn && view.Unit.DeliveryRole != DeliveryRole.None))
                continue;
            var center = view.PickPoint;
            if (camera.IsPositionBehind(center))
                continue;
            var p = camera.UnprojectPosition(center);
            var edge = camera.UnprojectPosition(center + camera.GlobalBasis.X * 0.7f);
            var radius = Mathf.Max(p.DistanceTo(edge), 10f);
            var distance = p.DistanceTo(screen);
            if (view.Unit.IsStructure)
            {
                // The disc keeps a small building pickable when it is only a few pixels wide at far zoom.
                var depth = view.ModelHit(origin, ray) ?? (distance < radius ? center.DistanceTo(origin) : float.MaxValue);
                if (float.IsNaN(groundDepth))
                {
                    groundDepth = float.PositiveInfinity; // looked up once, at the first building
                    if (GroundPicker(screen) is { } ground)
                    {
                        cell = (Mathf.FloorToInt(ground.X), Mathf.FloorToInt(ground.Z));
                        groundDepth = ground.DistanceTo(origin);
                    }
                }

                if (groundDepth < depth && Covers(view.Unit, cell))
                    depth = groundDepth;
                if (depth < buildingDepth)
                {
                    building = view;
                    buildingDepth = depth;
                }

                continue;
            }

            if (distance >= radius)
                continue;
            if (isOwn && distance < ownDistance)
            {
                ownUnit = view;
                ownDistance = distance;
            }
            else if (!isOwn && distance < enemyDistance)
            {
                enemyUnit = view;
                enemyDistance = distance;
            }
        }

        return ownUnit ?? enemyUnit ?? building;
    }

    /// <summary>Whether a building stands on a cell (its anchor cell or one of its footprint).</summary>
    private static bool Covers(Unit unit, (int X, int Y) cell)
    {
        if (unit.Position.Cell == cell)
            return true;
        var footprint = unit.Footprint;
        for (var i = 0; i < footprint.Count; i++)
        {
            if (footprint[i] == cell)
                return true;
        }

        return false;
    }
}

/// <summary>Short-lived ground marker shown where a move order was given.</summary>
public partial class MoveMarker : MeshInstance3D
{
    private double _age;

    private Color _color = new(0.4f, 1f, 0.5f);

    public static void Spawn(Node parent, Vector3 position, Color? color = null)
    {
        var marker = new MoveMarker
        {
            _color = color ?? new Color(0.4f, 1f, 0.5f),
            Mesh = new TorusMesh { InnerRadius = 0.25f, OuterRadius = 0.32f, Rings = 24, RingSegments = 4 },
            Position = position + Vector3.Up * 0.05f,
            CastShadow = ShadowCastingSetting.Off,
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                DisableFog = true,
                AlbedoColor = new Color(0.4f, 1f, 0.5f, 0.9f),
            },
        };
        parent.AddChild(marker);
    }

    public override void _Process(double delta)
    {
        _age += delta;
        var t = (float)(_age / 0.6);
        Scale = new Vector3(1 + t * 1.5f, 0.05f, 1 + t * 1.5f);
        ((StandardMaterial3D)MaterialOverride).AlbedoColor = new Color(_color.R, _color.G, _color.B, 0.9f * (1 - t));
        if (t >= 1)
            QueueFree();
    }
}
