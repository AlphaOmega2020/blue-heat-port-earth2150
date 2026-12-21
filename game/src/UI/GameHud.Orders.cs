using Earth2150.Controls;
using Earth2150.Core;
using Earth2150.Simulation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The combat unit scripts' orders and settings (Simulation SimWorld.Behaviour): "Feste Position" [H], "Patrouille"
/// [Strg+P, then the second point], "Eskortieren" [Strg+G, then an own unit], "Rückzug" [Strg+H, Profi script], fire at
/// the ground (attack mode + Strg+click), the state buttons under the command card (HudStanceStrip; Strg+K script, Strg+B
/// reaction, Strg+O fire mode, Strg+T target choice, Strg+U retreat mode) and the order lists:
/// "Befehle aufzeichnen" [Shift+C] starts and ends a recording, "Befehlsliste ausführen" [Shift+X] plays it back,
/// "Befehle wiederholen" [Shift+Z] loops it, "Schnellaufzeichnung" [Feststell, held] records while held and plays back on
/// release (the original's R, X, Z and Caps Lock). Shift with an order puts it at the end of the units' lists.
/// </summary>
public partial class GameHud
{
    /// <summary>A quick recording (the original's Caps Lock held) is running.</summary>
    private bool _quickRecording;

    /// <summary>The mode click being confirmed was made with Strg (attack mode: fire at the ground).</summary>
    private bool _ctrlClick;

    /// <summary>Selected armed units on the ground (patrol and escort: the tank scripts; aircraft have neither).</summary>
    public static IEnumerable<Unit> GroundArmed(HudSelection s) => s.Armed.Where(u => !u.IsAircraft && SimWorld.HasCombatScript(u));

    /// <summary>Selected units whose script offers "Rückzug" (Profi).</summary>
    public IEnumerable<Unit> RetreatUnits(HudSelection s) => s.Armed.Where(World.OffersRetreatOrder);

    /// <summary>Whether every selected armed unit holds its position (the command card's highlight).</summary>
    public bool HoldingPosition(HudSelection s) =>
        s.Armed.Any(SimWorld.HasCombatScript) &&
        s.Armed.Where(SimWorld.HasCombatScript).All(u => u.Behaviour.Movement == MovementMode.HoldPosition && World.ScriptOf(u) != UnitScript.Computer);

    private OrderQueue QueueNow(bool shift) => Selection.QueueFor(shift);

    // ------------------------------------------------------------------ orders

    public void HoldPosition(bool shift = false)
    {
        if (Current.Mobile.Count == 0)
            return;
        Selection.IssueOrder(new HoldPositionCommand(Player, Current.Mobile.Select(u => u.Id).ToList(), QueueNow(shift)));
        PlayClick();
    }

    public void BeginPatrol()
    {
        if (GroundArmed(Current).Any())
            EnterMode(HudMode.Patrol);
    }

    public void BeginEscort()
    {
        if (GroundArmed(Current).Any())
            EnterMode(HudMode.Escort);
    }

    public void Retreat()
    {
        var units = RetreatUnits(Current).Select(u => u.Id).ToList();
        if (units.Count == 0)
            return;
        Selection.IssueOrder(new RetreatCommand(Player, units));
        PlayClick();
    }

    /// <summary>Selected units that take "Landen": combat aircraft and supply transporters (SimWorld.Landing).</summary>
    public static IEnumerable<Unit> Landers(HudSelection s) => s.Mobile.Where(SimWorld.CanLand);

    /// <summary>Whether any selected unit takes "Landen": a plain loop, the command card asks every frame.</summary>
    public static bool HasLanders(HudSelection s)
    {
        foreach (var unit in s.Mobile)
        {
            if (SimWorld.CanLand(unit))
                return true;
        }

        return false;
    }

    /// <summary>"Landen": the selected aircraft land on the cell under them.</summary>
    public void Land()
    {
        var units = Landers(Current).Select(u => u.Id).ToList();
        if (units.Count == 0)
            return;
        Selection.IssueOrder(new LandCommand(Player, units));
        PlayClick();
    }

    /// <summary>Attack mode, Strg+click on the ground: the armed units fire at that point (AttackOnPoint).</summary>
    private void FireAtGround(Vector3 ground, OrderQueue queue)
    {
        var units = Current.Armed.Select(u => u.Id).ToList();
        if (units.Count == 0)
            return;
        Selection.IssueOrder(new FireAtPointCommand(Player, units, Mathf.FloorToInt(ground.X), Mathf.FloorToInt(ground.Z), LayerView.ActiveLayer, queue));
        MoveMarker.Spawn(View, ground, new Color(1f, 0.55f, 0.15f));
    }

    private string OrderModeHint() => Mode == HudMode.Patrol
        ? UiText.L("Linksklick: zweiter Punkt der Patrouille   ·   Shift: anhängen   ·   Rechtsklick / Esc: abbrechen")
        : UiText.L("Linksklick auf eigene oder verbündete Einheit: eskortieren   ·   Shift: anhängen   ·   Rechtsklick / Esc: abbrechen");

    /// <summary>A click in patrol or escort mode.</summary>
    private void ConfirmOrder(Vector2 screen, bool keep)
    {
        var units = GroundArmed(Current).Select(u => u.Id).ToList();
        var queue = QueueNow(keep);
        if (Mode == HudMode.Patrol && units.Count > 0 && PickGround(screen) is { } ground)
        {
            Selection.IssueOrder(new PatrolCommand(Player, units, Mathf.FloorToInt(ground.X), Mathf.FloorToInt(ground.Z), LayerView.ActiveLayer, queue));
            MoveMarker.Spawn(View, ground, SelectionController.QueueColor(queue) ?? new Color(0.5f, 0.9f, 1f));
        }
        else if (Mode == HudMode.Escort && units.Count > 0 && EscortTargetAt(screen) is { } escorted && units.Any(id => id != escorted.Unit.Id))
        {
            Selection.IssueOrder(new EscortCommand(Player, units.Where(id => id != escorted.Unit.Id).ToList(), escorted.Unit.Id, queue));
            MoveMarker.Spawn(View, escorted.GlobalPosition, SelectionController.QueueColor(queue) ?? new Color(0.5f, 0.9f, 1f));
        }
        else
        {
            return; // nothing there: the mode stays
        }

        if (!keep)
            CancelMode();
    }

    /// <summary>An own or allied unit under the cursor (escort missions escort allied convoys), or null.</summary>
    private UnitView? EscortTargetAt(Vector2 screen) =>
        Selection.UnitAtScreen(screen) is { } own ? own
        : Selection.UnitAtScreen(screen, enemies: true) is { } other && !other.Unit.IsStructure && !World.AreHostile(Player, other.Unit.Owner) ? other
        : null;

    // ------------------------------------------------------------------ the state buttons

    /// <summary>
    /// Switches a setting of the selected units to the next (<paramref name="step"/> 1) or previous (−1) value the
    /// primary unit's script offers; every selected unit whose script has that value takes it.
    /// </summary>
    public void CycleStance(StanceKind kind, int step = 1)
    {
        // The lights are a button of every vehicle's script and of buildings (SimWorld.HasLights), the other settings only of the combat scripts.
        var pool = kind == StanceKind.Lights ? LightsPool() : Current.Armed;
        var primary = pool.FirstOrDefault(u => StanceValues(u, kind).Count > 1);
        if (primary == null)
            return;
        var values = StanceValues(primary, kind);
        var index = values.IndexOf(CurrentStance(primary, kind));
        var next = values[((index < 0 ? 0 : index + step) % values.Count + values.Count) % values.Count];
        var units = pool.Where(u => World.Offers(u, kind, next)).Select(u => u.Id).ToList();
        Selection.IssueOrder(new SetStanceCommand(Player, units, kind, next));
        PlayClick();
    }

    /// <summary>A unit's current value of a setting (its script as it runs: the owner's default resolved).</summary>
    public int CurrentStance(Unit unit, StanceKind kind) => kind == StanceKind.Script ? (int)World.ScriptOf(unit) : SimWorld.StanceValue(unit, kind);

    /// <summary>The values of a setting a unit's script offers, in the original's button order.</summary>
    public List<int> StanceValues(Unit unit, StanceKind kind)
    {
        var count = kind switch
        {
            StanceKind.Script => 3,
            StanceKind.Movement => 3,
            StanceKind.Fire => 3,
            StanceKind.Targeting => 2,
            StanceKind.Retreat => 4,
            StanceKind.AttackMode => 2,
            StanceKind.Lights => 3,
            _ => 0,
        };
        return Enumerable.Range(0, count).Where(v => World.Offers(unit, kind, v)).ToList();
    }

    // ------------------------------------------------------------------ order lists

    /// <summary>"Befehle aufzeichnen": the first press starts a recording for the selected units, the second ends it.</summary>
    public void ToggleRecording()
    {
        if (Selection.RecordingOrders)
        {
            Selection.RecordingOrders = false;
            Toast(UiText.L("Aufnahme beendet"), HudStyle.Accent);
            PlayClick();
            return;
        }

        if (Current.Mobile.Count == 0)
            return;
        Selection.IssueOrder(new RecordOrdersCommand(Player, Current.Mobile.Select(u => u.Id).ToList()));
        Selection.RecordingOrders = true;
        Toast(UiText.L("Aufnahme läuft: Befehle werden gespeichert"), HudStyle.Bad);
        PlayClick();
    }

    /// <summary>"Befehlsliste ausführen": the selected units carry out what they recorded (a running recording ends).</summary>
    public void ExecuteOrders()
    {
        Selection.RecordingOrders = false;
        var units = Current.Mobile.Where(u => u.Behaviour.RecordedOrders.Count > 0).Select(u => u.Id).ToList();
        if (units.Count == 0)
        {
            Toast(UiText.L("Keine Befehle aufgezeichnet"), HudStyle.Warn);
            return;
        }

        Selection.IssueOrder(new ExecuteOrdersCommand(Player, units));
        PlayClick();
    }

    /// <summary>"Wiederholen" on or off for the selected units (by the primary unit's state).</summary>
    public void ToggleRepeat()
    {
        if (Current.Mobile.Count == 0)
            return;
        var on = !Current.Mobile[0].Behaviour.Repeat;
        Selection.IssueOrder(new SetOrderRepeatCommand(Player, Current.Mobile.Select(u => u.Id).ToList(), on));
        Toast(on ? UiText.L("Befehle wiederholen: ein") : UiText.L("Befehle wiederholen: aus"), HudStyle.Accent);
        PlayClick();
    }

    /// <summary>Whether the selection repeats its order list (the button's highlight).</summary>
    public bool RepeatingOrders => Current.Mobile.Count > 0 && Current.Mobile[0].Behaviour.Repeat;

    public bool RecordingOrders => Selection.RecordingOrders;

    // ------------------------------------------------------------------ keys

    private bool HandleOrderKey(InputEventKey key)
    {
        if (Current.Mobile.Count > 0 && InputBindings.Is(KeyActions.HoldPosition, key))
            HoldPosition(key.ShiftPressed);
        else if (GroundArmed(Current).Any() && InputBindings.Is(KeyActions.Patrol, key))
            BeginPatrol();
        else if (GroundArmed(Current).Any() && InputBindings.Is(KeyActions.Escort, key))
            BeginEscort();
        else if (InputBindings.Is(KeyActions.Retreat, key) && RetreatUnits(Current).Any())
            Retreat();
        else if (InputBindings.Is(KeyActions.Land, key) && Landers(Current).Any())
            Land();
        else if (Current.Armed.Count > 0 && InputBindings.Is(KeyActions.MovementMode, key))
            CycleStance(StanceKind.Movement);
        else if (Current.Armed.Count > 0 && InputBindings.Is(KeyActions.FireMode, key))
            CycleStance(StanceKind.Fire);
        else if (Current.Armed.Count > 0 && InputBindings.Is(KeyActions.Targeting, key))
            CycleStance(StanceKind.Targeting);
        else if (Current.Armed.Count > 0 && InputBindings.Is(KeyActions.RetreatMode, key))
            CycleStance(StanceKind.Retreat);
        else if (LightsUnit(Current) != null && InputBindings.Is(KeyActions.Lights, key))
            CycleStance(StanceKind.Lights);
        else if (Current.Armed.Count > 0 && InputBindings.Is(KeyActions.ChangeScript, key))
            CycleStance(StanceKind.Script);
        else if (InputBindings.Is(KeyActions.RecordOrders, key) && (Current.Mobile.Count > 0 || Selection.RecordingOrders))
            ToggleRecording();
        else if (Current.Mobile.Count > 0 && InputBindings.Is(KeyActions.ExecuteOrders, key))
            ExecuteOrders();
        else if (Current.Mobile.Count > 0 && InputBindings.Is(KeyActions.RepeatOrders, key))
            ToggleRepeat();
        else if (Current.Mobile.Count > 0 && !Selection.RecordingOrders && InputBindings.Is(KeyActions.QuickRecord, key))
        {
            // Held: record until it is let go (HandleOrderKeyRelease).
            ToggleRecording();
            _quickRecording = Selection.RecordingOrders;
        }
        else
        {
            return false;
        }

        return true;
    }

    private bool HandleOrderKeyRelease(InputEventKey key)
    {
        if (!_quickRecording || !InputBindings.Is(KeyActions.QuickRecord, key))
            return false;
        _quickRecording = false;
        ExecuteOrders();
        return true;
    }
}
