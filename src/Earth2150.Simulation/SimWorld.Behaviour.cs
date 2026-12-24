using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Combat units behave as the original's unit scripts make them (Scripts\Units\*.eco of class tank and aircraft, 2.8.7;
/// docs/formats/ECO.md "Combat unit scripts"). Every new unit runs its class's default script: human players' units
/// <c>units\Tank</c> ("Normal"), computer players' units <c>units\Ai\Tank</c> (the engine's GUID table at 0x748D48);
/// "Skript ändern" picks <c>units\AdvancedTank</c> ("Profi") instead.
/// <list type="bullet">
/// <item>Idle (state S0, every 20 ticks): the script looks for the nearest enemy unit in the unit's sight, a building only
/// when no unit is in sight (FindClosestEnemyUnitOrBuilding), else the unit that last hit it (GetAttacker). It remembers
/// where it stands (the anchor) and chases the enemy until it can fire. Beyond 12 cells from the anchor (Normal and
/// Computer; Profi "Gebiet halten" 8, "Feind folgen" none; aircraft 18, by the original's Distance: largest + smallest / 2
/// of the cell differences) it drops the target and drives back, firing on the way. When the target is gone it takes the
/// next enemy in sight, else goes back to the anchor (Profi "Feind folgen" stays). Computer players' units answer their
/// attacker first. Idle artillery (missile type 7) waits for orders; ion cannons pass over disabled targets.</item>
/// <item>"Feste Position" (H): the unit never moves for enemies; it fires at the nearest one in sight once it is in range.</item>
/// <item>Profi: "Feuer frei!", "Verteidigung" (only its attacker, also on the move), "Feuerpause" (only on orders);
/// nearest or weakest target; automatic retreat when an ammunition weapon runs empty, when hit at 50 % hit points or
/// less, or below 25 %; the order "Rückzug". A retreating unit drives away from the nearest enemy in sight, as far again
/// as that enemy is away, and looks again when it stops (every 16 cycles while it drives) until no enemy is in sight.</item>
/// <item>Computer players' units with nothing left in their ammunition weapons flee the same way (every 5 s) and refuse
/// attack orders.</item>
/// <item>Patrol: back and forth between where the order was given and the target, chasing (without a limit) what it
/// meets, then on. Escort: keeps the place next to the escorted unit (at most 2 cells each way) it had when ordered,
/// chases what it meets, then back. Ground fire (AttackOnPoint): drives until the point is in range of its first weapon,
/// then every weapon fires one shot at it per 20-tick cycle, for ever.</item>
/// <item>Order lists: orders given with <see cref="OrderQueue.Append"/> (Shift) wait until the unit has nothing to do;
/// "Befehle aufzeichnen" records orders instead, "Aufnahme ausführen" plays them back, "Wiederholen" loops the list.</item>
/// </list>
/// Everything is integer arithmetic in id order; all state is per unit (<see cref="UnitBehaviour"/>) and carried in snapshots.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The scripts' state cycle: their states return "S, 20".</summary>
    public const int ScriptCycleTicks = 20;
    /// <summary>units\Tank and units\Ai\Tank: an idle unit's chase ends beyond 12 cells from where it began (S4).</summary>
    public const int FollowLeashCells = 12;
    /// <summary>units\AdvancedTank "*Gebiet halten": 8 cells.</summary>
    public const int HoldAreaLeashCells = 8;
    /// <summary>units\Helicopter and units\Ai\Helicopter: 18 cells.</summary>
    public const int AircraftLeashCells = 18;
    /// <summary>A retreating Profi unit looks for the nearest enemy again after 16 cycles on the move (m_34 % 16).</summary>
    public const int RetreatRecheckCycles = 16;
    /// <summary>A computer player's unit without ammunition looks again 100 ticks after it set off (Ai\Tank S7).</summary>
    public const int ComputerRetreatTicks = 100;
    /// <summary>An escort keeps at most this many cells from the escorted unit on each axis.</summary>
    public const int EscortOffsetCells = 2;
    /// <summary>Aircraft attack runs ("*Dyn. Angriff") turn 7 cells past the target.</summary>
    public const int AttackRunCells = 7;
    /// <summary>Missile types the scripts test with GetCannonType(0).</summary>
    public const int ArtilleryAmmoType = 7, IonAmmoType = 12;

    private readonly SortedSet<int> _computerPlayers = [];
    /// <summary>An order taken from a unit's order list is being applied (it must not clear that list).</summary>
    private bool _startingQueued;

    // ---------------------------------------------------------------- scripts and settings

    /// <summary>
    /// Marks a computer player: its units run the computer players' unit scripts (<see cref="UnitScript.Computer"/>). The
    /// computer players register themselves when they start (a launch setting: the same on every peer and in replays).
    /// </summary>
    public void SetComputerPlayer(int player, bool computer = true)
    {
        if (computer)
            _computerPlayers.Add(player);
        else
            _computerPlayers.Remove(player);
    }

    public bool IsComputerPlayer(int player) => _computerPlayers.Contains(player);

    /// <summary>
    /// The script a unit runs (<see cref="UnitScript.Auto"/> resolved by its owner: computer players' units the computer
    /// script, the others "Normal", or "Profi" with <see cref="PlayRules.ProfiScripts"/>, see SimWorld.Rules).
    /// </summary>
    public UnitScript ScriptOf(Unit unit) =>
        unit.Behaviour.Script != UnitScript.Auto ? unit.Behaviour.Script : _computerPlayers.Contains(unit.Owner) ? UnitScript.Computer : DefaultScriptOf(unit);

    /// <summary>
    /// Armed and mobile: the units that run a combat script (tank or aircraft class). Minelayers run the sapper script,
    /// which never looks for targets: their guns fire on their own at what comes into range (SetCannonFireMode(-1, 1)).
    /// </summary>
    public static bool HasCombatScript(Unit unit) => !unit.IsStructure && unit.Weapons.Count > 0 && unit.Stats.Sapper == null;

    /// <summary>
    /// Whether a unit's script has the setting value (the HUD's state buttons): Normal: "Feind folgen" / "Feste Position";
    /// Profi: also "Gebiet halten", the fire modes, the target choice and the retreat modes; aircraft: follow or hold and
    /// the attack mode; the computer players' scripts: none. "Skript ändern" offers Normal and Profi to ground units.
    /// </summary>
    public bool Offers(Unit unit, StanceKind kind, int value)
    {
        // The lights are a button of every vehicle script (Tank, Builder, Harvester, Repairer, Supplier, Sapper, Carrier,
        // Civil, Helicopter: slot 44), not only the combat ones; the computer players' scripts never change them.
        if (kind == StanceKind.Lights)
            return HasLights(unit) && !_computerPlayers.Contains(unit.Owner) && value is >= 0 and <= (int)PlatoonLights.Off;
        if (!HasCombatScript(unit))
            return false;
        var script = ScriptOf(unit);
        if (script == UnitScript.Computer)
            return false;
        var air = unit.IsAircraft;
        return kind switch
        {
            StanceKind.Script => !air && value is (int)UnitScript.Normal or (int)UnitScript.Advanced,
            StanceKind.Movement => value == (int)MovementMode.FollowEnemy || value == (int)MovementMode.HoldPosition ||
                                   (value == (int)MovementMode.HoldArea && script == UnitScript.Advanced && !air),
            StanceKind.Fire => script == UnitScript.Advanced && !air && value is >= 0 and <= (int)FireMode.HoldFire,
            StanceKind.Targeting => script == UnitScript.Advanced && !air && value is >= 0 and <= (int)TargetChoice.Weakest,
            StanceKind.Retreat => script == UnitScript.Advanced && !air && value is >= 0 and <= (int)RetreatMode.Hp25,
            StanceKind.AttackMode => air && value is 0 or 1,
            _ => false,
        };
    }

    /// <summary>The current value of a setting (see <see cref="Offers"/>; AttackMode: 0 dynamic, 1 static).</summary>
    public static int StanceValue(Unit unit, StanceKind kind) => kind switch
    {
        StanceKind.Script => (int)unit.Behaviour.Script,
        StanceKind.Movement => (int)unit.Behaviour.Movement,
        StanceKind.Fire => (int)unit.Behaviour.Fire,
        StanceKind.Targeting => (int)unit.Behaviour.Targeting,
        StanceKind.Retreat => (int)unit.Behaviour.Retreat,
        StanceKind.AttackMode => unit.Behaviour.AttackRuns ? 0 : 1,
        StanceKind.Lights => (int)unit.Behaviour.Lights,
        _ => 0,
    };

    /// <summary>
    /// Whether a unit has lights to switch: every vehicle, and every finished building but walls, bridges and works sites (LC
    /// laser fence towers included). The original's building command handler takes the lights order (0x2C) for any building
    /// and keeps it in the same byte (+0xCE) as a vehicle (Earth2150.exe 0x424100 → 0x410BF0).
    /// </summary>
    public static bool HasLights(Unit unit) =>
        !unit.IsStructure || (!unit.UnderConstruction && unit.Stats.Works is WorksKind.None or WorksKind.LaserWall);

    /// <summary>
    /// A vehicle or building with its lights switched off (<see cref="UnitBehaviour.Lights"/> Off) while <see cref="PlayRules.NightSight"/>
    /// applies: only then do the lights change the rules (unseen beyond half range at night, vehicles slower at night and underground).
    /// Buildings too: their class flags (0x10101, 0x45D530) pass the vision pass's vehicle test (0x101, 0x40F173), so the darkness
    /// rule of SimWorld.Visibility holds for them as well.
    /// </summary>
    public bool LightsOff(Unit unit) => HasLights(unit) && unit.Behaviour.Lights == PlatoonLights.Off && (Rules & PlayRules.NightSight) != 0;

    /// <summary>Whether the unit can be given the "Rückzug" order (the Profi script's UserNoParam0).</summary>
    public bool OffersRetreatOrder(Unit unit) => HasCombatScript(unit) && !unit.IsAircraft && ScriptOf(unit) == UnitScript.Advanced;

    private static MovementMode MovementOf(Unit unit, UnitScript script) =>
        script == UnitScript.Computer ? MovementMode.FollowEnemy : unit.Behaviour.Movement;

    private static FireMode FireOf(Unit unit, UnitScript script) => script == UnitScript.Advanced ? unit.Behaviour.Fire : FireMode.FireAtWill;

    /// <summary>How far (cells) an idle unit's chase may lead from where it began, or null for no limit.</summary>
    private static int? LeashOf(Unit unit, UnitScript script)
    {
        if (unit.IsAircraft)
            return AircraftLeashCells;
        if (script == UnitScript.Advanced)
            return unit.Behaviour.Movement == MovementMode.HoldArea ? HoldAreaLeashCells : null;
        return FollowLeashCells;
    }

    /// <summary>Whether a unit goes back to where the fight began when no enemy is left (Profi "Feind folgen" stays).</summary>
    private static bool ReturnsToAnchor(Unit unit, UnitScript script) =>
        unit.IsAircraft || script != UnitScript.Advanced || unit.Behaviour.Movement == MovementMode.HoldArea;

    private static bool IsArtillery(Unit unit) => unit.Weapons.Count > 0 && unit.Weapons[0].Stats.AmmoType == ArtilleryAmmoType;

    private static bool IsIon(Unit unit) => unit.Weapons.Count > 0 && unit.Weapons[0].Stats.AmmoType == IonAmmoType;

    /// <summary>The original's Distance (0x537110): largest + smallest / 2 of the cell differences.</summary>
    public static int ScriptDistance((int X, int Y) a, (int X, int Y) b)
    {
        int dx = System.Math.Abs(a.X - b.X), dy = System.Math.Abs(a.Y - b.Y);
        return dx >= dy ? dx + dy / 2 : dy + dx / 2;
    }

    /// <summary>
    /// Whether the unit's weapons pick targets themselves (SetCannonFireMode 1, or the script's own search): not for Profi
    /// units on "Verteidigung" or "Feuerpause", and not for idle artillery (it fires on its own only on the move).
    /// </summary>
    private bool FiresAtWill(Unit unit)
    {
        if (!HasCombatScript(unit) || Combat.LegacyIdleEngage)
            return true;
        var script = ScriptOf(unit);
        if (FireOf(unit, script) != FireMode.FireAtWill)
            return false;
        return script == UnitScript.Computer || !IsArtillery(unit) || unit.IsMoving;
    }

    // ---------------------------------------------------------------- commands

    /// <summary>Units of a unit order and its queue setting (null: no unit order).</summary>
    private static (IReadOnlyList<int>? Ids, OrderQueue Queue) UnitOrderOf(Command command) => command switch
    {
        MoveCommand c => (c.UnitIds, c.Queue),
        AttackMoveCommand c => (c.UnitIds, c.Queue),
        AttackCommand c => (c.UnitIds, c.Queue),
        HoldPositionCommand c => (c.UnitIds, c.Queue),
        PatrolCommand c => (c.UnitIds, c.Queue),
        EscortCommand c => (c.UnitIds, c.Queue),
        FireAtPointCommand c => (c.UnitIds, c.Queue),
        StopCommand c => (c.UnitIds, OrderQueue.Now),
        LandCommand c => (c.UnitIds, OrderQueue.Now),
        SetContainerSourceCommand c => (c.UnitIds, OrderQueue.Now),
        SetContainerDestinationCommand c => (c.UnitIds, OrderQueue.Now),
        SetHarvestPointCommand c => (c.UnitIds, OrderQueue.Now),
        RetreatCommand c => (c.UnitIds, OrderQueue.Now),
        HarvestCommand c => (c.UnitIds, c.Queue),
        RepairCommand c => (c.UnitIds, c.Queue),
        SupplyCommand c => (c.UnitIds, c.Queue),
        FetchSupplyCommand c => (c.UnitIds, c.Queue),
        CaptureCommand c => (c.UnitIds, OrderQueue.Now),
        UpgradeUnitCommand c => (c.UnitIds, OrderQueue.Now),
        RepaintCommand c => (c.UnitIds, OrderQueue.Now),
        TravelCommand c => (c.UnitIds, OrderQueue.Now),
        BuildCommand c => (c.BuilderIds, c.Queue),
        AssistBuildCommand c => (c.BuilderIds, c.Queue),
        _ => (null, OrderQueue.Now),
    };

    /// <summary>
    /// Before a command applies: an order for the order lists goes there (returns true: nothing else to do); an order
    /// carried out now clears the units' lists (unless it comes from the list) and what their last order kept track of.
    /// </summary>
    private bool PrepareUnitOrder(Command command)
    {
        var (ids, queue) = UnitOrderOf(command);
        if (ids == null)
            return false;
        if (queue != OrderQueue.Now)
        {
            QueueOrder(command, queue);
            return true;
        }

        foreach (var id in ids)
        {
            if (Find(id) is not { } unit || unit.Owner != command.Player || unit.IsJammed) // a jammed vehicle takes no order (SimWorld.Stealth)
                continue;
            if (RefusesOrder(unit, command))
                continue; // rearming over a pad: its list and fight stay (SimWorld.Rearm)
            var b = unit.Behaviour;
            if (!_startingQueued)
                b.Queue.Clear();
            b.Engagement = Engagement.Ordered;
            b.Anchor = null;
            b.FireTarget = 0;
            b.EscortId = 0;
            b.GroundShots = 0;
            b.RetreatFrom = 0;
        }

        return false;
    }

    /// <summary>The combat scripts' own commands (see the class summary).</summary>
    private void ApplyBehaviour(Command command)
    {
        switch (command)
        {
            case HoldPositionCommand hold:
                foreach (var unit in OwnedUnits(hold.Player, hold.UnitIds))
                {
                    HaltUnit(unit);
                    // units\Tank / AdvancedTank HoldPosition: stop, "Feste Position", ChangedCommandValue.
                    if (HasCombatScript(unit) && ScriptOf(unit) != UnitScript.Computer)
                        unit.Behaviour.Movement = MovementMode.HoldPosition;
                }

                break;

            case PatrolCommand patrol:
            {
                var units = OwnedUnits(patrol.Player, patrol.UnitIds);
                var goals = FormationCells(patrol.TargetX, patrol.TargetY, units, patrol.TargetLayer);
                for (var i = 0; i < units.Count; i++)
                {
                    var unit = units[i];
                    DropOrder(unit); // not HaltUnit: the way is planned below, which keeps a start through the same cell or ends it (PlanPathCore)
                    var b = unit.Behaviour;
                    b.PatrolA = unit.Position.Cell;
                    b.PatrolB = goals[i];
                    b.PatrolLayer = patrol.TargetLayer;
                    b.PatrolToB = true;
                    b.CycleTicks = ScriptCycleTicks;
                    unit.Order = UnitOrder.Patrol;
                    PlanPath(unit, goals[i], patrol.TargetLayer);
                }

                break;
            }

            case EscortCommand escort when Find(escort.TargetUnitId) is { IsAlive: true, IsStructure: false } escorted:
                foreach (var unit in OwnedUnits(escort.Player, escort.UnitIds))
                {
                    if (unit.Id == escorted.Id || AreHostile(unit.Owner, escorted.Owner))
                        continue;
                    DropOrder(unit); // not HaltUnit: the escort's cycle (CycleTicks = 0, this tick) plans its own way, which keeps or ends an unbegun start (UpdateEscort)
                    var b = unit.Behaviour;
                    b.EscortId = escorted.Id;
                    var (ux, uy) = unit.Position.Cell;
                    var (ex, ey) = escorted.Position.Cell;
                    b.EscortOffset = (System.Math.Clamp(ux - ex, -EscortOffsetCells, EscortOffsetCells), System.Math.Clamp(uy - ey, -EscortOffsetCells, EscortOffsetCells));
                    b.CycleTicks = 0;
                    unit.Order = UnitOrder.Escort;
                }

                break;

            case FireAtPointCommand fire:
                foreach (var unit in OwnedUnits(fire.Player, fire.UnitIds))
                {
                    if (unit.Weapons.Count == 0)
                        continue;
                    HaltUnit(unit);
                    var b = unit.Behaviour;
                    b.FirePoint = (System.Math.Clamp(fire.TargetX, 0, Nav.Width - 1), System.Math.Clamp(fire.TargetY, 0, Nav.Height - 1));
                    b.FireLayer = fire.TargetLayer;
                    b.CycleTicks = 0;
                    unit.Order = UnitOrder.FireAtPoint;
                }

                break;

            case RetreatCommand retreat:
                foreach (var unit in OwnedUnits(retreat.Player, retreat.UnitIds))
                {
                    if (OffersRetreatOrder(unit))
                        StartRetreat(unit);
                }

                break;

            case SetStanceCommand stance:
                foreach (var unit in OwnedUnits(stance.Player, stance.UnitIds))
                    SetStance(unit, stance.Kind, stance.Value);
                break;

            case RecordOrdersCommand record:
                foreach (var unit in OwnedUnits(record.Player, record.UnitIds))
                    unit.Behaviour.Recording.Clear();
                break;

            case ExecuteOrdersCommand execute:
                foreach (var unit in OwnedUnits(execute.Player, execute.UnitIds))
                {
                    var b = unit.Behaviour;
                    if (b.Recording.Count == 0)
                        continue;
                    b.Queue.Clear();
                    b.Queue.AddRange(b.Recording);
                    StartNextOrder(unit);
                }

                break;

            case SetOrderRepeatCommand repeat:
                foreach (var unit in OwnedUnits(repeat.Player, repeat.UnitIds))
                    unit.Behaviour.Repeat = repeat.On;
                break;
        }
    }

    /// <summary>Stops what the unit does, as the scripts' Stop and the start of their other orders do.</summary>
    private void HaltUnit(Unit unit)
    {
        DropOrder(unit);
        TryBreakOffTurn(unit); // a start the unit has not begun to drive is given up: it stops where it stands (SimWorld.Cells)
    }

    /// <summary>Drops the unit's order and way; a start it has not begun is left to the caller (<see cref="HaltUnit"/>, <see cref="StartRetreat"/>).</summary>
    private void DropOrder(Unit unit)
    {
        unit.Order = UnitOrder.Idle;
        unit.AttackOrderTargetId = 0;
        unit.ChasingLastSeen = false;
        unit.AttackMoving = false;
        unit.AutoHarvest = false;
        unit.Harvest = HarvestState.Idle;
        unit.Path.Clear();
    }

    private void SetStance(Unit unit, StanceKind kind, int value)
    {
        if (!Offers(unit, kind, value))
            return;
        var b = unit.Behaviour;
        switch (kind)
        {
            case StanceKind.Script:
                // A new script starts with its own defaults (its Initialize: every member zero).
                b.Script = (UnitScript)value;
                b.Movement = MovementMode.FollowEnemy;
                b.Fire = FireMode.FireAtWill;
                b.Targeting = TargetChoice.Nearest;
                b.Retreat = RetreatMode.None;
                break;
            case StanceKind.Movement:
                b.Movement = (MovementMode)value;
                // Holding its position: an idle unit's chase ends here.
                if (b.Movement == MovementMode.HoldPosition && unit.Order == UnitOrder.Attack && b.Engagement == Engagement.Idle)
                    HaltUnit(unit);
                break;
            case StanceKind.Fire:
                b.Fire = (FireMode)value;
                break;
            case StanceKind.Targeting:
                b.Targeting = (TargetChoice)value;
                break;
            case StanceKind.Retreat:
                b.Retreat = (RetreatMode)value;
                break;
            case StanceKind.AttackMode:
                b.AttackRuns = value == 0;
                break;
            case StanceKind.Lights:
                b.Lights = (PlatoonLights)value;
                break;
        }
    }

    /// <summary>
    /// Whether a unit refuses an attack. A computer player's unit (Ai\Tank Attack): nothing left in its ammunition weapons, or an aircraft
    /// it cannot hit. A building [port]: an aircraft it cannot hit, as its ordered target would keep it from firing at anything else
    /// (SelectTarget) and it cannot move to get in reach.
    /// </summary>
    private bool RefusesAttack(Unit unit, Unit? target)
    {
        if (unit.IsStructure)
            return target is { IsAirborne: true } && !CanTargetAir(unit);
        if (!HasCombatScript(unit) || ScriptOf(unit) != UnitScript.Computer || Combat.LegacyIdleEngage)
            return false;
        if (target is { IsAirborne: true } && !CanTargetAir(unit))
            return true;
        // On a rearm trip while a weapon is still dry (WantsRearm: on its way, waiting over the pad, or flying back still short) it takes
        // no attack either, whatever the other weapons hold: the trip would start again at once.
        var rearming = unit.Order == UnitOrder.Supply && RearmsAtCentres(unit) && WantsRearm(unit);
        return (OnlyEmptyAmmunition(unit) || rearming) && (target != null || unit.Order == UnitOrder.Retreat);
    }

    // ---------------------------------------------------------------- order lists

    /// <summary>Puts an order into its units' lists (each unit gets its own copy: a cell of the group's formation).</summary>
    private void QueueOrder(Command command, OrderQueue queue)
    {
        var (ids, _) = UnitOrderOf(command);
        var units = OwnedUnits(command.Player, ids!);
        if (units.Count == 0)
        {
            // A building placed without builders assembles itself (LC, or nobody selected): nothing to wait for.
            if (command is BuildCommand { BuilderIds.Count: 0 } build && queue == OrderQueue.Append)
                Apply(build with { Queue = OrderQueue.Now });
            return;
        }

        if (queue == OrderQueue.Append && _platoons.Count > 0)
        {
            QueuePlatoonOrders(command, units); // whole platoons get the order in their own list (SimWorld.Platoons)
            if (units.Count == 0)
                return;
        }

        var goals = command switch
        {
            MoveCommand c => FormationCells(c.TargetX, c.TargetY, units, c.TargetLayer),
            AttackMoveCommand c => FormationCells(c.TargetX, c.TargetY, units, c.TargetLayer),
            PatrolCommand c => FormationCells(c.TargetX, c.TargetY, units, c.TargetLayer),
            _ => null,
        };
        for (var i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            IReadOnlyList<int> one = [unit.Id];
            Command single = command switch
            {
                MoveCommand c => c with { UnitIds = one, TargetX = goals![i].X, TargetY = goals[i].Y, Queue = OrderQueue.Now },
                AttackMoveCommand c => c with { UnitIds = one, TargetX = goals![i].X, TargetY = goals[i].Y, Queue = OrderQueue.Now },
                PatrolCommand c => c with { UnitIds = one, TargetX = goals![i].X, TargetY = goals[i].Y, Queue = OrderQueue.Now },
                AttackCommand c => c with { UnitIds = one, Queue = OrderQueue.Now },
                HoldPositionCommand c => c with { UnitIds = one, Queue = OrderQueue.Now },
                EscortCommand c => c with { UnitIds = one, Queue = OrderQueue.Now },
                FireAtPointCommand c => c with { UnitIds = one, Queue = OrderQueue.Now },
                // Builders, harvesters, repair and supply units (the Shift list covers their orders too): one copy each.
                HarvestCommand c => c with { UnitIds = one, Queue = OrderQueue.Now },
                RepairCommand c => c with { UnitIds = one, Queue = OrderQueue.Now },
                SupplyCommand c => c with { UnitIds = one, Queue = OrderQueue.Now },
                FetchSupplyCommand c => c with { UnitIds = one, Queue = OrderQueue.Now },
                BuildCommand c => c with { BuilderIds = one, Queue = OrderQueue.Now },
                AssistBuildCommand c => c with { BuilderIds = one, Queue = OrderQueue.Now },
                _ => command,
            };
            var b = unit.Behaviour;
            if (queue == OrderQueue.Record)
            {
                b.Recording.Add(single);
                continue;
            }

            b.Queue.Add(single);
            if (FreeForNextOrder(unit))
                StartNextOrder(unit);
        }
    }

    /// <summary>
    /// Whether a unit is done with its orders (NextCommand): idle, or busy only with what it does on its own (a fight it
    /// started from where it stood, the way back). A builder is not done before its crane is down (SimWorld.BuildArm).
    /// </summary>
    private static bool FreeForNextOrder(Unit unit) =>
        unit.LiftTicks == 0 && !unit.AttackMoving && unit.BuildArm == BuildArmPhase.Down &&
        (unit.Order == UnitOrder.Idle || (unit.Order is UnitOrder.Attack or UnitOrder.Move && unit.Behaviour.Engagement == Engagement.Idle));

    /// <summary>
    /// Starts the next order of the unit's list ("Wiederholen": it goes to the back of the list again). A jammed unit takes no
    /// order (SimWorld.Stealth), so its own list waits until the jamming ends (a platoon's list does not wait for its jammed members): started now, the order would be lost [port; not read in the original].
    /// </summary>
    private void StartNextOrder(Unit unit)
    {
        var b = unit.Behaviour;
        if (b.Queue.Count == 0 || unit.IsJammed)
            return;
        var next = b.Queue[0];
        b.Queue.RemoveAt(0);
        if (b.Repeat)
            b.Queue.Add(next);
        // A building from the list that another builder of the same order (or a repeat) has placed already: help build it. One that
        // stands finished, or that builds itself, is dropped (the building the order asked for is there; PlaceBuilding would only
        // refuse its site).
        if (next is BuildCommand build && BuildingFor(build) is { } standing)
        {
            if (!TakesHelp(standing))
                return;
            next = new AssistBuildCommand(build.Player, build.BuilderIds, standing.Id);
        }
        var outer = _startingQueued;
        _startingQueued = true;
        try
        {
            Apply(next);
        }
        finally
        {
            _startingQueued = outer;
        }
    }

    /// <summary>
    /// The player's building of the order's type, place and turn on the surface, finished or under construction (not one still in
    /// delivery), if one stands there: what a queued build order asked for, built meanwhile by another builder of the same order.
    /// Build orders are surface only, so an underground building at the same place is not it. A building with another turn is not
    /// it either (the plan's identity includes the turn, BuildPlan.Same): that order is refused at its start.
    /// </summary>
    public Unit? BuildingFor(BuildCommand build)
    {
        var heading = FootprintShape.Quarter(build.Heading);
        foreach (var unit in _units)
        {
            if (unit is { IsAlive: true, IsStructure: true, InDelivery: false } && unit.Layer == SurfaceLayer && unit.Owner == build.Player && unit.Position.Cell == (build.X, build.Y) &&
                string.Equals(unit.TypeId, build.Blueprint, StringComparison.Ordinal) && FootprintShape.Quarter(unit.Heading) == heading)
                return unit;
        }

        return null;
    }

    // ---------------------------------------------------------------- per tick (before movement)

    /// <summary>One unit's script for this tick: its order list, the events since the last tick and its state.</summary>
    private void UpdateBehaviour(Unit unit)
    {
        if (!unit.IsAlive || unit.IsStructure || unit.DeliveryRole != DeliveryRole.None)
            return;
        var b = unit.Behaviour;
        if (b.Queue.Count > 0 && FreeForNextOrder(unit))
            StartNextOrder(unit);

        if (Combat.LegacyIdleEngage)
        {
            b.WasHit = false;
            b.AmmoRanOut = false;
            if (unit.Order is UnitOrder.Idle or UnitOrder.Move || unit.AttackMoving)
                AutoEngage(unit); // the old idle engagement (CombatTuning.LegacyIdleEngage)
            else if (unit.Order is UnitOrder.Patrol or UnitOrder.Escort or UnitOrder.FireAtPoint or UnitOrder.Retreat)
                UpdateScriptOrder(unit);
            return;
        }

        var script = ScriptOf(unit);
        var ranDry = b.AmmoRanOut;
        if (HasCombatScript(unit))
        {
            if (b.WasHit)
                OnScriptHit(unit, script);
            if (b.AmmoRanOut && !unit.IsAircraft)
                OnScriptNoAmmo(unit, script); // aircraft fly to rearm instead (SimWorld.Rearm)
        }

        b.WasHit = false;
        b.AmmoRanOut = false;
        if (unit.IsDisabled || unit.LiftTicks > 0)
            return;
        CheckRearm(unit, ranDry); // SimWorld.Rearm

        var cycle = b.CycleTicks <= 0;
        if (cycle)
            b.CycleTicks = ScriptCycleTicks;
        b.CycleTicks--;

        // A fight the unit started itself ends when the target is no longer an enemy (the scripts test IsEnemy every cycle;
        // a mission script making two players allies after the first tick, as ED 251 does).
        if (unit.Order == UnitOrder.Attack && (b.Engagement != Engagement.Ordered || unit.AttackMoving) &&
            Find(unit.AttackOrderTargetId) is { } engaged && !AreHostile(unit.Owner, engaged.Owner))
            EndAttack(unit);

        switch (unit.Order)
        {
            case UnitOrder.Retreat:
                if (cycle)
                    UpdateRetreat(unit, script);
                break;
            case UnitOrder.Patrol:
                if (cycle)
                    UpdatePatrol(unit, script);
                break;
            case UnitOrder.Escort:
                if (cycle)
                    UpdateEscort(unit, script);
                break;
            case UnitOrder.FireAtPoint:
                if (cycle)
                    UpdateGroundFire(unit);
                break;
            case UnitOrder.Attack when b.Engagement == Engagement.Idle && !unit.AttackMoving:
                CheckLeash(unit, script);
                break;
            case UnitOrder.Idle when HasCombatScript(unit) && !(unit.PlatoonId != 0 && PlatoonDecidesTargets(unit)):
                // (A platoon member leaves the choice of targets to its platoon, SimWorld.PlatoonCombat.)
                if (cycle)
                    IdleEngage(unit, script);
                break;
            case UnitOrder.Move when unit.AttackMoving:
                AutoEngage(unit); // the port's attack-move (SimWorld.cs)
                break;
        }
    }

    /// <summary>The player's script orders in the legacy comparison mode (patrol, escort, ground fire, retreat), every cycle.</summary>
    private void UpdateScriptOrder(Unit unit)
    {
        var b = unit.Behaviour;
        var cycle = b.CycleTicks <= 0;
        if (cycle)
            b.CycleTicks = ScriptCycleTicks;
        b.CycleTicks--;
        if (!cycle || unit.IsDisabled || unit.LiftTicks > 0)
            return;
        var script = ScriptOf(unit);
        switch (unit.Order)
        {
            case UnitOrder.Retreat:
                UpdateRetreat(unit, script);
                break;
            case UnitOrder.Patrol:
                UpdatePatrol(unit, script);
                break;
            case UnitOrder.Escort:
                UpdateEscort(unit, script);
                break;
            case UnitOrder.FireAtPoint:
                UpdateGroundFire(unit);
                break;
        }
    }

    /// <summary>OnHit: answer the attacker ("Verteidigung"), retreat by hit points (Profi), flee without ammunition (Computer).</summary>
    private void OnScriptHit(Unit unit, UnitScript script)
    {
        var b = unit.Behaviour;
        if (script == UnitScript.Advanced)
        {
            if (b.Fire == FireMode.ReturnFire && b.FireTarget == 0 && unit.AttackOrderTargetId == 0 && Find(b.Attacker) is { IsAlive: true } attacker &&
                AreHostile(unit.Owner, attacker.Owner))
                b.FireTarget = attacker.Id;
            // AdvancedTank OnHit: MaxHP > 4 × HP (below 25 %) for both modes, MaxHP ≥ 2 × HP (50 % or less) for "RZ: HP 50%".
            long hp = unit.Hp, max = unit.Stats.MaxHp;
            if ((b.Retreat is RetreatMode.Hp50 or RetreatMode.Hp25 && max > hp * 4) || (b.Retreat == RetreatMode.Hp50 && max >= hp * 2))
                StartRetreat(unit);
        }
        else if (script == UnitScript.Computer && OnlyEmptyAmmunition(unit) && !unit.IsAircraft)
        {
            StartRetreat(unit); // Ai\Tank OnHit: GetAmmoCount() == 0 and an ammunition weapon (Ai\Helicopter flies to rearm, SimWorld.Rearm)
        }
    }

    /// <summary>OnCannonNoAmmo: retreat ("RZ: Munition", Profi) or flee (Computer).</summary>
    private void OnScriptNoAmmo(Unit unit, UnitScript script)
    {
        if ((script == UnitScript.Advanced && unit.Behaviour.Retreat == RetreatMode.NoAmmo) || script == UnitScript.Computer)
            StartRetreat(unit);
    }

    private void StartRetreat(Unit unit)
    {
        DropOrder(unit); // an unbegun start stays: the flight's own way keeps or ends it (PlanPath), a hit must not cost the turn
        var b = unit.Behaviour;
        b.Engagement = Engagement.Ordered;
        b.Anchor = null;
        b.FireTarget = 0;
        b.RetreatCycles = 0;
        b.CycleTicks = 0; // look at once
        unit.Order = UnitOrder.Retreat;
    }

    /// <summary>The unit that last hit it, if it is still an enemy to fight (GetAttacker; ClearAttacker).</summary>
    private Unit? TakeAttacker(Unit unit)
    {
        var id = unit.Behaviour.Attacker;
        unit.Behaviour.Attacker = 0;
        return id != 0 && Find(id) is { IsAlive: true } attacker && attacker.Layer == unit.Layer && AreHostile(unit.Owner, attacker.Owner) &&
               (!attacker.IsAirborne || CanTargetAir(unit))
            ? attacker
            : null;
    }

    /// <summary>S0 / S1: an idle unit looks for an enemy (every cycle).</summary>
    private void IdleEngage(Unit unit, UnitScript script)
    {
        var b = unit.Behaviour;
        b.Engagement = Engagement.Ordered;
        b.Anchor = null;
        if (OnlyEmptyAmmunition(unit))
            return; // nothing left to fire until supplied (SimWorld.Support)
        var fire = FireOf(unit, script);
        if (fire == FireMode.HoldFire)
            return;
        if (script != UnitScript.Computer && IsArtillery(unit) && !unit.IsAircraft)
            return; // units\Tank, AdvancedTank S0: cannon type 7 waits for orders
        var movement = MovementOf(unit, script);
        if (movement == MovementMode.HoldPosition && b.FireTarget != 0 && Find(b.FireTarget) is { IsAlive: true } held && CanEngage(unit, held))
            return; // still firing at it (S1)

        Unit? target;
        if (script == UnitScript.Computer)
        {
            target = TakeAttacker(unit) ?? PickTarget(unit, script, movement);
        }
        else
        {
            target = fire == FireMode.FireAtWill ? PickTarget(unit, script, movement) : null;
            target ??= TakeAttacker(unit);
        }

        if (target == null)
            return;
        if (movement == MovementMode.HoldPosition || !CanChase(unit, target))
        {
            // S1: fire at it while it is in range, otherwise look again next cycle.
            b.FireTarget = CanEngage(unit, target) ? target.Id : 0;
            return;
        }

        b.Anchor = unit.Position.Cell;
        Engage(unit, target, Engagement.Idle);
    }

    private void Engage(Unit unit, Unit target, Engagement engagement)
    {
        unit.Order = UnitOrder.Attack;
        unit.AttackOrderTargetId = target.Id;
        unit.AttackLastSeen = target.Position.Cell;
        unit.ChasingLastSeen = false;
        unit.RepathCountdown = 0;
        unit.Behaviour.Engagement = engagement;
    }

    /// <summary>S4: beyond the leash the chase ends and the unit drives back to where it began.</summary>
    private void CheckLeash(Unit unit, UnitScript script)
    {
        if (unit.Behaviour.Anchor is not { } anchor || LeashOf(unit, script) is not { } leash)
            return;
        if (ScriptDistance(anchor, unit.Position.Cell) > leash)
            ReturnToAnchor(unit, anchor);
    }

    private void ReturnToAnchor(Unit unit, (int X, int Y) anchor)
    {
        unit.AttackOrderTargetId = 0;
        unit.ChasingLastSeen = false;
        unit.Order = UnitOrder.Move;
        unit.Behaviour.Engagement = Engagement.Idle; // the way back is still the idle script's (S3)
        PlanPath(unit, anchor);
    }

    /// <summary>
    /// The target of a fight the script started is gone (dead, or lost from sight): patrols and escorts go on, an idle
    /// unit takes the next enemy, else goes back to where the fight began (S4). Returns false for ordered attacks.
    /// </summary>
    private bool EndEngagement(Unit unit)
    {
        var b = unit.Behaviour;
        if (unit.AttackMoving || b.Engagement == Engagement.Ordered)
            return false;
        unit.AttackOrderTargetId = 0;
        unit.ChasingLastSeen = false;
        switch (b.Engagement)
        {
            case Engagement.Patrol:
                unit.Path.Clear();
                unit.Order = UnitOrder.Patrol;
                b.Engagement = Engagement.Ordered;
                return true;
            case Engagement.Escort:
                unit.Path.Clear();
                unit.Order = UnitOrder.Escort;
                b.Engagement = Engagement.Ordered;
                b.CycleTicks = 0;
                return true;
        }

        var script = ScriptOf(unit);
        if (NextIdleTarget(unit, script) is { } next && CanChase(unit, next))
        {
            Engage(unit, next, Engagement.Idle);
            return true;
        }

        if (b.Anchor is { } anchor && ScriptDistance(anchor, unit.Position.Cell) > 0 && ReturnsToAnchor(unit, script))
        {
            ReturnToAnchor(unit, anchor);
            return true;
        }

        unit.Order = UnitOrder.Idle;
        unit.Path.Clear();
        TryBreakOffTurn(unit); // no way left: an unbegun start is given up (SimWorld.Cells)
        b.Engagement = Engagement.Ordered;
        b.Anchor = null;
        return true;
    }

    /// <summary>S4 after a target: the next enemy in sight or the attacker (by script and fire mode).</summary>
    private Unit? NextIdleTarget(Unit unit, UnitScript script)
    {
        if (OnlyEmptyAmmunition(unit))
            return null;
        var movement = MovementOf(unit, script);
        switch (script)
        {
            case UnitScript.Computer:
                return TakeAttacker(unit) ?? PickTarget(unit, script, movement);
            case UnitScript.Advanced:
                return unit.Behaviour.Fire switch
                {
                    FireMode.FireAtWill => PickTarget(unit, script, movement),
                    FireMode.ReturnFire => TakeAttacker(unit),
                    _ => null,
                };
            default:
                return PickTarget(unit, script, movement) ?? TakeAttacker(unit);
        }
    }

    // ---------------------------------------------------------------- target search

    /// <summary>
    /// The script's choice among the enemies in the unit's sight: func_0614 (Tank), func_0445 (AdvancedTank), func_01ff
    /// (Ai\Tank). Ion cannons take the nearest that is not yet disabled.
    /// </summary>
    private Unit? PickTarget(Unit unit, UnitScript script, MovementMode movement)
    {
        if (IsIon(unit))
            return ScanTargets(unit, weakest: false, unitsFirst: false, skipDisabled: true);
        if (script == UnitScript.Advanced)
        {
            var target = unit.Behaviour.Targeting == TargetChoice.Weakest
                ? ScanTargets(unit, weakest: true, unitsFirst: false, skipDisabled: false)
                : ScanTargets(unit, weakest: false, unitsFirst: true, skipDisabled: false);
            if (target != null && movement == MovementMode.HoldPosition && !CanEngage(unit, target))
                target = ScanTargets(unit, weakest: false, unitsFirst: false, skipDisabled: false);
            return target;
        }

        // Holding its position the Normal script asks FindTarget(nearest) (units and buildings alike).
        return ScanTargets(unit, weakest: false, unitsFirst: !(script == UnitScript.Normal && movement == MovementMode.HoldPosition), skipDisabled: false);
    }

    /// <summary>
    /// Enemies the unit can see within its sight radius (aircraft only when a weapon can hit them; no walls): the nearest
    /// (<paramref name="unitsFirst"/>: a unit before any building, FindClosestEnemyUnitOrBuilding), or the weakest (fewest
    /// hit points, then the nearest). Ties go to the lowest id.
    /// </summary>
    private Unit? ScanTargets(Unit unit, bool weakest, bool unitsFirst, bool skipDisabled)
    {
        var canTargetAir = CanTargetAir(unit);
        var radius = SearchRadius(unit);
        var radiusSquared = radius * radius;
        Unit? best = null;
        var bestStructure = true;
        var bestDistance = Fix.MaxValue;
        var bestHp = int.MaxValue;
        foreach (var other in CandidatesNear(unit, radius))
        {
            if (!IsEnemyCandidate(unit, other, canTargetAir) || (skipDisabled && other.IsDisabled))
                continue;
            var distance = (other.Position - unit.Position).LengthSquared;
            if (distance > radiusSquared || !IsVisibleTo(unit.Owner, other))
                continue;
            if (best != null && !Better(other, distance))
                continue;
            best = other;
            bestStructure = other.IsStructure;
            bestDistance = distance;
            bestHp = other.Hp;
        }

        return best;

        bool Better(Unit other, Fix distance)
        {
            if (unitsFirst && other.IsStructure != bestStructure)
                return !other.IsStructure;
            if (weakest && other.Hp != bestHp)
                return other.Hp < bestHp;
            if (distance != bestDistance)
                return distance < bestDistance;
            return other.Id < best!.Id;
        }
    }

    /// <summary>
    /// How far a unit's script searches (cells): its whole sight level with the experience bonus, not lowered by night or
    /// snow. The original's searches take the level from the unit's sight getter 0x40ED30 (BuildTargetsArray 0x4B7370 →
    /// 0x4136B0), which reads neither the clock nor the weather; only the vision pass (0x40ED90) lowers it. Night and snow
    /// reach the search through what the side sees: 0x4136B0 keeps only targets its side's vision marked (+0x4C0), the
    /// port's <see cref="IsVisibleTo"/>.
    /// </summary>
    private static Fix SearchRadius(Unit unit) => Fix.FromInt(System.Math.Max(unit.SightRadius, 1));

    /// <summary>The nearest enemy unit in sight (FindClosestEnemy: units only), or null.</summary>
    private Unit? ClosestEnemyUnit(Unit unit)
    {
        var radius = SearchRadius(unit);
        var radiusSquared = radius * radius;
        Unit? best = null;
        var bestDistance = Fix.MaxValue;
        foreach (var other in CandidatesNear(unit, radius))
        {
            if (!other.IsAlive || other.IsStructure || other.Layer != unit.Layer || !AreHostile(unit.Owner, other.Owner))
                continue;
            var distance = (other.Position - unit.Position).LengthSquared;
            if (distance > radiusSquared || !IsVisibleTo(unit.Owner, other))
                continue;
            if (best == null || distance < bestDistance || (distance == bestDistance && other.Id < best.Id))
            {
                best = other;
                bestDistance = distance;
            }
        }

        return best;
    }

    /// <summary>Entities in the spatial buckets around the unit (or every entity when the index is not valid).</summary>
    private IEnumerable<Unit> CandidatesNear(Unit unit, Fix radius)
    {
        if (!_spatialValid || (uint)unit.Layer > 1)
        {
            foreach (var other in _units)
                yield return other;
            yield break;
        }

        var position = unit.Position;
        int c0 = SpatialColumn((position.X - radius).FloorToInt()), c1 = SpatialColumn((position.X + radius).FloorToInt());
        int r0 = SpatialRow((position.Y - radius).FloorToInt()), r1 = SpatialRow((position.Y + radius).FloorToInt());
        for (var row = r0; row <= r1; row++)
        {
            for (var column = c0; column <= c1; column++)
            {
                foreach (var other in _spatialBuckets![SpatialBucket(unit.Layer, column, row)])
                    yield return other;
            }
        }
    }

    // ---------------------------------------------------------------- retreat, patrol, escort, ground fire

    /// <summary>
    /// AdvancedTank S10 (and Ai\Tank S7 for computer players' units without ammunition): away from the nearest enemy in
    /// sight, to the point as far beyond the unit as the enemy is before it; idle again once no enemy is in sight.
    /// </summary>
    private void UpdateRetreat(Unit unit, UnitScript script)
    {
        var b = unit.Behaviour;
        if (script == UnitScript.Computer)
        {
            if (unit.IsMoving)
                return; // "return S7, 20" while it drives
            if (!Flee(unit))
                return;
            b.CycleTicks = ComputerRetreatTicks; // "return S7, 100"
            return;
        }

        if (b.RetreatCycles == 0)
        {
            b.RetreatCycles = 1;
            Flee(unit);
            return;
        }

        b.RetreatCycles = unit.IsMoving ? (b.RetreatCycles + 1) % RetreatRecheckCycles : 0;
    }

    /// <summary>Drives away from the nearest enemy unit in sight; none left: idle again (returns false).</summary>
    private bool Flee(Unit unit)
    {
        var b = unit.Behaviour;
        if (ClosestEnemyUnit(unit) is not { } enemy)
        {
            unit.Path.Clear();
            TryBreakOffTurn(unit); // no way to flee: an unbegun start is given up
            unit.Order = UnitOrder.Idle;
            b.RetreatFrom = 0;
            return false;
        }

        b.RetreatFrom = enemy.Id;
        var (x, y) = unit.Position.Cell;
        var (ex, ey) = enemy.Position.Cell;
        // A cell the unit can use: any cell for aircraft (issue #62), water for ships, land for ground units.
        var away = FormationCells(2 * x - ex, 2 * y - ey, 1, unit.Layer, unit.Stats.Movement)[0];
        PlanPath(unit, away);
        return true;
    }

    /// <summary>Patrol (S7): fight what it meets, then on between the two points.</summary>
    private void UpdatePatrol(Unit unit, UnitScript script)
    {
        var b = unit.Behaviour;
        if (HasCombatScript(unit) && !OnlyEmptyAmmunition(unit) && !(script != UnitScript.Computer && IsArtillery(unit)) &&
            PickTarget(unit, script, MovementOf(unit, script)) is { } target && CanChase(unit, target))
        {
            Engage(unit, target, Engagement.Patrol);
            return;
        }

        if (unit.IsMoving)
            return;
        var goal = b.PatrolToB ? b.PatrolA : b.PatrolB;
        b.PatrolToB = !b.PatrolToB;
        PlanPath(unit, goal, b.PatrolLayer);
    }

    /// <summary>Escort (S8): fight what it meets, otherwise keep its place next to the escorted unit; idle when that is gone.</summary>
    private void UpdateEscort(Unit unit, UnitScript script)
    {
        var b = unit.Behaviour;
        if (Find(b.EscortId) is not { IsAlive: true } escorted)
        {
            b.EscortId = 0;
            unit.Path.Clear();
            TryBreakOffTurn(unit); // no way left: an unbegun start is given up (SimWorld.Cells)
            unit.Order = UnitOrder.Idle;
            return;
        }

        if (HasCombatScript(unit) && !OnlyEmptyAmmunition(unit) && !(script != UnitScript.Computer && IsArtillery(unit)) &&
            PickTarget(unit, script, MovementOf(unit, script)) is { } target && CanChase(unit, target))
        {
            Engage(unit, target, Engagement.Escort);
            return;
        }

        var (ex, ey) = escorted.Position.Cell;
        var nav = NavFor(escorted.Layer);
        var goal = (System.Math.Clamp(ex + b.EscortOffset.X, 0, nav.Width - 1), System.Math.Clamp(ey + b.EscortOffset.Y, 0, nav.Height - 1));
        if (unit.Stats.Movement == MovementClass.Air)
            goal = CutToAirspace(goal); // its place next to a unit at the map's edge (SimWorld.Border)
        if (unit.Layer == escorted.Layer && ScriptDistance(goal, unit.Position.Cell) <= 0)
        {
            unit.Path.Clear();
            TryBreakOffTurn(unit); // no way left: an unbegun start is given up (SimWorld.Cells)
            return;
        }

        if (!nav.IsPassable(goal.Item1, goal.Item2, unit.Stats.Movement))
            goal = FormationCells(goal.Item1, goal.Item2, 1, escorted.Layer, unit.Stats.Movement)[0];
        // The goal moves with the escorted unit: a way planned again keeps the wait for a taken cell (SimWorld.Repath).
        if (unit.Path.Count == 0 || unit.Path[^1] != goal)
            Repath(unit, goal, escorted.Layer);
    }

    /// <summary>
    /// Ground fire (S6, func_003b): out of reach of the first weapon (or the ground in its way) it drives towards the
    /// point; in reach it stops and every weapon owes the point one shot this cycle (CannonFireGround(-1, …, 1)).
    /// </summary>
    private void UpdateGroundFire(Unit unit)
    {
        var b = unit.Behaviour;
        var point = FixVec2.CellCenter(b.FirePoint.X, b.FirePoint.Y);
        if (unit.Layer != b.FireLayer || !PointInReach(unit, unit.Weapons[0].Stats, point))
        {
            b.GroundShots = 0;
            var goal = unit.Stats.Movement == MovementClass.Air ? CutToAirspace(b.FirePoint) : b.FirePoint; // SimWorld.Border
            if (unit.Path.Count == 0 || unit.Path[^1] != goal)
                PlanPath(unit, goal, b.FireLayer);
            return;
        }

        unit.Path.Clear();
        TryBreakOffTurn(unit); // in reach: an unbegun start is given up (SimWorld.Cells)
        b.GroundShots = (int)((1L << System.Math.Min(unit.Weapons.Count, 30)) - 1);
    }

    /// <summary>
    /// Whether <paramref name="weapon"/> reaches a ground point from where the unit stands, the line of fire clear. The range is
    /// measured in space from the barrel (an aircraft's at its height, <see cref="HeightOf"/>) to the ground there, except for
    /// bombs and sonic waves (<see cref="WeaponStats.FlatRange"/>) and underground, which measure on the ground; the line is
    /// traced for units on the ground only, and the terrain blocks it only when it comes before any unit or building in it.
    /// </summary>
    private bool PointInReach(Unit unit, WeaponStats weapon, FixVec2 point)
    {
        var dx = point.X - unit.Position.X;
        var dy = point.Y - unit.Position.Y;
        var onSurface = unit.Layer == SurfaceLayer;
        var surface = onSurface && !unit.IsAirborne;
        var barrel = onSurface ? HeightOf(unit) + weapon.MountHeight : Fix.Zero;
        var ground = onSurface ? SurfaceHeight(point) : Fix.Zero;
        var distance = weapon.FlatRange || !onSurface ? OctagonalDistance(dx, dy) : OctagonalDistance(dx, dy, ground - barrel);
        if (distance > RangeOf(unit, weapon))
            return false;
        if (!weapon.LineOfFire || Heights == null || !surface)
            return true;
        // The trace stops at the first obstacle: a unit or building before the terrain block takes the shot, which then hits it
        // (the instant shot at a point, see Launch), and the terrain holds the shot only when it comes first.
        var from = TraceStart(unit, weapon);
        var blocked = FirstBlockedStep(unit.Position, from, point, ground);
        if (blocked == NoStep)
            return true;
        FirstInLine(unit, weapon, null, point, from, ground, out var objectStep);
        return objectStep < blocked; // no object in the line: its step is NoStep
    }

    /// <summary>The weapons phase of a unit firing at a ground point (see <see cref="UpdateGroundFire"/>).</summary>
    private void UpdateGroundFireWeapons(Unit unit)
    {
        var b = unit.Behaviour;
        var point = FixVec2.CellCenter(b.FirePoint.X, b.FirePoint.Y);
        var to = point - unit.Position;
        var absolute = BinaryAngle.Atan2(to.Y, to.X);
        if (b.GroundShots != 0 && !unit.IsMoving && !OnGroundSegment(unit) && !unit.IsDisabled)
            TurnHullToBear(unit, absolute); // CallTurnToAngle when no weapon traverses that far
        for (var i = 0; i < unit.Weapons.Count; i++)
        {
            var weapon = unit.Weapons[i];
            var stats = weapon.Stats;
            if (weapon.Cooldown > 0)
                weapon.Cooldown--;
            RechargeWeapon(weapon);
            // A held beam runs its time (Combat.WeaponPace); a beam at a point has no target to lose, but one still held on a unit
            // from before the order (BeamTargetId > 0) breaks off when that unit dies, and one whose beam was cut (-1, -2: the port's own
            // marks, see WeaponPace.StepBeam) breaks off on this tick, with the delay rule of 0x4509FB. The turret keeps turning meanwhile.
            var busy = weapon.BeamHold > 0 && WeaponPace.StepBeam(weapon, DelayAfterBeam(unit, stats), BeamTargetGone(weapon));
            if (unit.IsDisabled)
                continue;
            var desired = BinaryAngle.Delta(unit.Heading + stats.MountYaw, absolute);
            if (stats.YawHalfRange < 32768)
                desired = System.Math.Clamp(desired, -stats.YawHalfRange, stats.YawHalfRange);
            weapon.TurretYaw = BinaryAngle.TurnTowards(weapon.TurretYaw, desired, stats.TurnRate);
            if (busy || i >= 30)
                continue;
            // The original's pace at a point too (an attack-point order, 0x44EA00): aim, look on the next tick, then every
            // RecheckTicks ticks; the point stands, so only the shooter's own move turns the weapon again. The weapon gets the
            // point only when the script first arms its shot (the GroundShots bit): during the approach it does nothing pace-wise,
            // so its looks do not start on a grid of the drive. Once it has the point, the aim and the look run every tick, as the
            // original's wake counter does (0x44F6E4), whether or not the script has the shot armed: a look while it is clear is spent.
            var key = WeaponPace.PointKey(b.FirePoint.X, b.FirePoint.Y, b.FireLayer);
            if (weapon.AimedAt != key)
            {
                if (((b.GroundShots >> i) & 1) == 0)
                    continue;
                WeaponPace.Retarget(weapon, key);
            }
            var faces = System.Math.Abs(BinaryAngle.Delta(unit.Heading + stats.MountYaw + weapon.TurretYaw, absolute)) <= AimTolerance;
            if (!weapon.Aimed)
            {
                if (!faces)
                    continue;
                WeaponPace.Aim(weapon, key, unit.Position, HeightOf(unit), point, Fix.Zero);
                if (stats.RecheckTicks > 1)
                    continue;
            }
            else
            {
                if (!WeaponPace.Looks(weapon))
                    continue;
                if ((WeaponPace.Moved(weapon, unit.Position, HeightOf(unit), point, Fix.Zero) && stats.ReAimsOnMove) || !faces)
                {
                    WeaponPace.Unaim(weapon);
                    continue;
                }
            }

            // The shot was armed for the order's layer (UpdateGroundFire); a teleport may have put the unit on the other one since
            // (a look can take up to 11 ticks): it does not fire there, and the script's next cycle clears the bit and drives it back.
            if (((b.GroundShots >> i) & 1) == 0 || unit.Layer != b.FireLayer || !IsReady(weapon) || !PointInReach(unit, stats, point))
                continue;
            FireAtGround(unit, i, weapon, point);
            b.GroundShots &= ~(1 << i);
        }
    }

    /// <summary>Turns a standing unit towards a direction when none of its weapons can traverse to it.</summary>
    private static void TurnHullToBear(Unit unit, int absolute)
    {
        foreach (var weapon in unit.Weapons)
        {
            if (System.Math.Abs(BinaryAngle.Delta(unit.Heading + weapon.Stats.MountYaw, absolute)) <= weapon.Stats.YawHalfRange)
                return;
        }

        unit.Heading = BinaryAngle.TurnTowards(unit.Heading, absolute - unit.Weapons[0].Stats.MountYaw, unit.TurnRate / TicksPerSecond);
    }

    /// <summary>
    /// Weapons phase: what a script unit's weapons fire at besides an attack target: the target of a unit holding its
    /// position or answering its attacker (while a weapon can fire at it); null when there is none.
    /// </summary>
    private Unit? ScriptFireTarget(Unit unit)
    {
        var b = unit.Behaviour;
        if (b.FireTarget == 0)
            return null;
        if (Find(b.FireTarget) is not { IsAlive: true } target || target.Layer != unit.Layer || !AreHostile(unit.Owner, target.Owner))
        {
            b.FireTarget = 0;
            return null;
        }

        return IsVisibleTo(unit.Owner, target) && CanEngage(unit, target) ? target : null;
    }

    /// <summary>
    /// Aircraft on "*Dyn. Angriff": attack runs over the target, turning 7 cells past it to the other side, instead of
    /// hovering in range (Helicopter func_0083, simplified: the weapons fire whenever the target is in reach). Returns
    /// whether the run steers the unit.
    /// </summary>
    private bool UpdateAttackRun(Unit unit, Unit target)
    {
        if (!unit.IsAirborne || !unit.Behaviour.AttackRuns || target.Layer != unit.Layer)
            return false;
        if (unit.Path.Count > 0)
            return true;
        var (tx, ty) = target.Position.Cell;
        var (x, y) = unit.Position.Cell;
        int dx = x - tx, dy = y - ty;
        (int X, int Y) goal = System.Math.Abs(dx) >= System.Math.Abs(dy)
            ? (tx - (dx >= 0 ? 1 : -1) * AttackRunCells, ty)
            : (tx, ty - (dy >= 0 ? 1 : -1) * AttackRunCells);
        goal = (System.Math.Clamp(goal.X, 0, Nav.Width - 1), System.Math.Clamp(goal.Y, 0, Nav.Height - 1));
        PlanPath(unit, goal);
        return true;
    }

    // ---------------------------------------------------------------- snapshots and the state hash

    /// <summary>The settings a unit carries between worlds (null: all defaults).</summary>
    private static StanceSnapshot? CaptureStance(Unit unit)
    {
        var b = unit.Behaviour;
        if (b.Script == UnitScript.Auto && b.Movement == MovementMode.FollowEnemy && b.Fire == FireMode.FireAtWill && b.Targeting == TargetChoice.Nearest &&
            b.Retreat == RetreatMode.None && !b.AttackRuns && b.Lights == PlatoonLights.Auto)
            return null;
        return new StanceSnapshot
        {
            Script = (int)b.Script, Movement = (int)b.Movement, Fire = (int)b.Fire, Targeting = (int)b.Targeting, Retreat = (int)b.Retreat,
            AttackRuns = b.AttackRuns, Lights = (int)b.Lights,
        };
    }

    private static void ApplyStance(Unit unit, StanceSnapshot? s)
    {
        if (s == null)
            return;
        var b = unit.Behaviour;
        b.Script = Enum.IsDefined((UnitScript)s.Script) ? (UnitScript)s.Script : UnitScript.Auto;
        b.Movement = Enum.IsDefined((MovementMode)s.Movement) ? (MovementMode)s.Movement : MovementMode.FollowEnemy;
        b.Fire = Enum.IsDefined((FireMode)s.Fire) ? (FireMode)s.Fire : FireMode.FireAtWill;
        b.Targeting = Enum.IsDefined((TargetChoice)s.Targeting) ? (TargetChoice)s.Targeting : TargetChoice.Nearest;
        b.Retreat = Enum.IsDefined((RetreatMode)s.Retreat) ? (RetreatMode)s.Retreat : RetreatMode.None;
        b.AttackRuns = s.AttackRuns;
        // A unit without lights (a wall, a bridge, a works site) counts as Auto, as does a malformed value.
        b.Lights = HasLights(unit) && Enum.IsDefined((PlatoonLights)s.Lights) ? (PlatoonLights)s.Lights : PlatoonLights.Auto;
    }

    /// <summary>What the script keeps track of (world snapshots, version 3; null: nothing).</summary>
    private static ScriptActivity? CaptureScriptActivity(Unit unit)
    {
        var b = unit.Behaviour;
        if (b.Anchor == null && b.Engagement == Engagement.Ordered && b.Attacker == 0 && b.FireTarget == 0 && !b.WasHit && !b.AmmoRanOut && b.CycleTicks == 0 &&
            b.RetreatCycles == 0 && b.RetreatFrom == 0 && b.EscortId == 0 && b.GroundShots == 0 && b.Queue.Count == 0 && b.PatrolA == default &&
            b.PatrolB == default && !b.PatrolToB && b.PatrolLayer == 0 && b.EscortOffset == default && b.FirePoint == default && b.FireLayer == 0 &&
            b.Recording.Count == 0 && !b.Repeat && !b.ReloadDue && b.ReloadReturn == UnitBehaviour.NoReloadReturn && b.ReloadResume == ReloadResume.None && b.ReloadTarget == 0)
            return null;
        return new ScriptActivity
        {
            Anchor = b.Anchor is { } a ? $"{a.X},{a.Y}" : null, Engagement = (int)b.Engagement, Attacker = b.Attacker, FireTarget = b.FireTarget,
            Hit = b.WasHit, NoAmmo = b.AmmoRanOut, Cycle = b.CycleTicks, RetreatCycles = b.RetreatCycles, RetreatFrom = b.RetreatFrom,
            Patrol = b.PatrolA == default && b.PatrolB == default && !b.PatrolToB && b.PatrolLayer == 0
                ? null
                : $"{b.PatrolA.X},{b.PatrolA.Y},{b.PatrolB.X},{b.PatrolB.Y},{b.PatrolLayer},{(b.PatrolToB ? 1 : 0)}",
            Escort = b.EscortId, EscortOffset = b.EscortOffset == default ? null : $"{b.EscortOffset.X},{b.EscortOffset.Y}",
            FirePoint = b.FirePoint == default && b.FireLayer == 0 ? null : $"{b.FirePoint.X},{b.FirePoint.Y},{b.FireLayer}", GroundShots = b.GroundShots,
            Queue = b.Queue.Count == 0 ? null : b.Queue.Select(CommandCodec.ToJson).ToList(),
            Recording = b.Recording.Count == 0 ? null : b.Recording.Select(CommandCodec.ToJson).ToList(), Repeat = b.Repeat,
            Reload = !b.ReloadDue && b.ReloadReturn == UnitBehaviour.NoReloadReturn && b.ReloadResume == ReloadResume.None && b.ReloadTarget == 0
                ? null
                : $"{(b.ReloadDue ? 1 : 0)},{b.ReloadReturn.X},{b.ReloadReturn.Y},{(int)b.ReloadResume},{b.ReloadTarget}",
        };
    }

    private static void ApplyScriptActivity(Unit unit, ScriptActivity? a)
    {
        if (a == null)
            return;
        var b = unit.Behaviour;
        b.Anchor = a.Anchor is { } anchor && ParseInts(anchor) is [var ax, var ay] ? (ax, ay) : null;
        b.Engagement = (Engagement)a.Engagement;
        b.Attacker = a.Attacker;
        b.FireTarget = a.FireTarget;
        b.WasHit = a.Hit;
        b.AmmoRanOut = a.NoAmmo;
        if (a.Reload is { } reload && ParseInts(reload) is [var due, var rx, var ry, var resume, var target])
        {
            b.ReloadDue = due != 0;
            b.ReloadReturn = (rx, ry);
            b.ReloadResume = Enum.IsDefined((ReloadResume)resume) ? (ReloadResume)resume : ReloadResume.None;
            b.ReloadTarget = target;
        }
        b.CycleTicks = a.Cycle;
        b.RetreatCycles = a.RetreatCycles;
        b.RetreatFrom = a.RetreatFrom;
        if (a.Patrol is { } patrol && ParseInts(patrol) is [var pax, var pay, var pbx, var pby, var layer, var toB])
        {
            b.PatrolA = (pax, pay);
            b.PatrolB = (pbx, pby);
            b.PatrolLayer = layer;
            b.PatrolToB = toB != 0;
        }

        b.EscortId = a.Escort;
        b.EscortOffset = a.EscortOffset is { } offset && ParseInts(offset) is [var ox, var oy] ? (ox, oy) : default;
        if (a.FirePoint is { } point && ParseInts(point) is [var fx, var fy, var fl])
        {
            b.FirePoint = (fx, fy);
            b.FireLayer = fl;
        }

        b.GroundShots = a.GroundShots;
        b.Queue.Clear();
        foreach (var json in a.Queue ?? [])
            b.Queue.Add(CommandCodec.FromJson(json));
        b.Recording.Clear();
        foreach (var json in a.Recording ?? [])
            b.Recording.Add(CommandCodec.FromJson(json));
        b.Repeat = a.Repeat;
    }

    private static int[] ParseInts(string text) =>
        text.Split(',').Select(p => int.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToArray();

    /// <summary>The scripts' state for the state hash (0 when every unit is at the defaults and there are no computer players).</summary>
    private long BehaviourHash()
    {
        long hash = 0;
        foreach (var player in _computerPlayers)
            hash = hash * 31 + player + 1;
        var lightsCount = (Rules & PlayRules.NightSight) != 0; // the lights only change the rules with night sight
        foreach (var unit in _units)
        {
            var b = unit.Behaviour;
            if (lightsCount && b.Lights != PlatoonLights.Auto)
                hash = hash * 31 + unit.Id * 4L + (int)b.Lights;
            if (b.IsDefault)
                continue;
            hash = hash * 31 + unit.Id;
            hash = hash * 31 + ((int)b.Script | ((int)b.Movement << 3) | ((int)b.Fire << 6) | ((int)b.Targeting << 9) | ((int)b.Retreat << 12) |
                                ((int)b.Engagement << 15) | ((b.AttackRuns ? 1 : 0) << 18) | ((b.Repeat ? 1 : 0) << 19) | ((b.WasHit ? 1 : 0) << 20) |
                                ((b.AmmoRanOut ? 1 : 0) << 21) | ((b.PatrolToB ? 1 : 0) << 22));
            hash = hash * 31 + (b.Anchor is { } a ? a.X * 4096 + a.Y + 1 : 0);
            hash = hash * 31 + b.Attacker;
            hash = hash * 31 + b.FireTarget;
            hash = hash * 31 + b.CycleTicks;
            hash = hash * 31 + b.RetreatCycles;
            hash = hash * 31 + b.EscortId;
            hash = hash * 31 + b.GroundShots;
            hash = hash * 31 + b.PatrolB.X * 4096 + b.PatrolB.Y + ((long)b.PatrolLayer << 24); // the layers too: 0 leaves the hash as it was
            hash = hash * 31 + b.FirePoint.X * 4096 + b.FirePoint.Y + ((long)b.FireLayer << 24);
            hash = hash * 31 + b.Queue.Count;
            hash = hash * 31 + b.Recording.Count;
            if (b.ReloadDue || b.ReloadResume != ReloadResume.None || b.ReloadTarget != 0 || b.ReloadReturn != UnitBehaviour.NoReloadReturn)
            {
                hash = hash * 31 + (b.ReloadDue ? 1 : 0) + ((int)b.ReloadResume << 1); // rearming (SimWorld.Rearm)
                hash = hash * 31 + b.ReloadReturn.X * 4096 + b.ReloadReturn.Y;
                hash = hash * 31 + b.ReloadTarget;
            }
        }

        return hash;
    }
}

/// <summary>A unit's script settings, carried with it (see <see cref="UnitBehaviour"/>); only values other than the defaults are written.</summary>
public sealed class StanceSnapshot
{
    private const System.Text.Json.Serialization.JsonIgnoreCondition Skip = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault;

    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int Script { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int Movement { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int Fire { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int Targeting { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int Retreat { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public bool AttackRuns { get; set; }
    /// <summary>The lights (<see cref="Units.PlatoonLights"/>; older snapshots: none, their platoons' button counts, SimWorld.Platoons).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int Lights { get; set; }
}

/// <summary>What a unit's script keeps track of (<see cref="EntityActivity"/>; only values other than the defaults are written).</summary>
public sealed class ScriptActivity
{
    private const System.Text.Json.Serialization.JsonIgnoreCondition Skip = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault;

    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public string? Anchor { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int Engagement { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int Attacker { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int FireTarget { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public bool Hit { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public bool NoAmmo { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int Cycle { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int RetreatCycles { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int RetreatFrom { get; set; }
    /// <summary>"ax,ay,bx,by,layer,toB".</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public string? Patrol { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int Escort { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public string? EscortOffset { get; set; }
    /// <summary>"x,y,layer".</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public string? FirePoint { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public int GroundShots { get; set; }
    /// <summary>Orders waiting, and the recorded orders, as command JSON (Replay.CommandCodec); "Wiederholen".</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Queue { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Recording { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = Skip)] public bool Repeat { get; set; }
    /// <summary>Rearming aircraft: "due,returnX,returnY,resume,target" (SimWorld.Rearm; null: nothing).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Reload { get; set; }
}
