using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Combat aircraft rearming at supply centres (issue #6, stage 2; units\Helicopter.eco and units\Ai\Helicopter.eco, Earth2150.exe,
/// see docs/formats/PAR.md "Supply in the engine"):
/// <list type="bullet">
/// <item>When a weapon runs dry (OnCannonNoAmmo), or every script cycle while it has no rounds left, an aircraft whose first weapon
/// takes ammunition and that is not on its way somewhere asks for a place to rearm (FindSupplyCenterPlace, 0x413240): the nearest
/// of the player's own supply centres, switched-on ones first, and every other one within 1.5 times its distance, taken in turn by
/// a counter of the player's. It remembers where it broke off and what it was attacking.</item>
/// <item>It flies to that centre's LN pad and sinks there to the lowest free band (CallGetFlyingSupply, call 12 of 0x4A8A40: the
/// "land" mode with the pad's height, no ground cell). After 20 ticks, and in further steps of 20 while the centre is switched
/// off, every weapon is filled at once, the owner paying for as many rounds as the money allows (0x433760). While it is rearmed on
/// a working centre it refuses new orders.</item>
/// <item>Then it flies back to where it broke off and goes on with the attack on the same unit or point; with nothing to go back to
/// it takes its next order.</item>
/// </list>
/// Aircraft never ask supply transporters for ammunition and are not refilled next to a supply centre.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks an aircraft waits over the pad before it is rearmed, and again while the centre is switched off (0x4A7EF0).</summary>
    private const int PadServiceTicks = 20;
    /// <summary>Cells the aircraft moves on from the pad when it broke off over the pad itself, or has still no rounds (Helicopter.eco S11).</summary>
    private const int RearmStepAside = 5;

    // The supply centres in reach for one place request (RearmPlaceFor), reused.
    private readonly List<Unit> _rearmPlaces = [];

    /// <summary>The aircraft that rearm at supply centres: combat aircraft (the helicopter scripts), not supply transporters.</summary>
    private static bool RearmsAtCentres(Unit unit) =>
        unit.IsAircraft && !unit.IsStructure && unit.Stats.Supply == null && unit.DeliveryRole == DeliveryRole.None && HasCombatScript(unit);

    /// <summary>
    /// The script's test (func_08ea): its first weapon takes ammunition, and a weapon ran dry or no rounds are left. Rounds
    /// fewer than one salvo count as none, as the original fires whole salvos only (0x450BD1; <see cref="LacksSalvo"/>): an
    /// aircraft left with a part of a salvo still rearms.
    /// </summary>
    private static bool WantsRearm(Unit unit) =>
        unit.Weapons.Count > 0 && unit.Weapons[0].Stats.NeedsSupply && (unit.Behaviour.ReloadDue || NoSalvoLeft(unit));

    /// <summary>Every ammunition weapon of the unit lacks a salvo (see <see cref="LacksSalvo"/>).</summary>
    private static bool NoSalvoLeft(Unit unit)
    {
        for (var i = 0; i < unit.Weapons.Count; i++)
        {
            var weapon = unit.Weapons[i];
            if (weapon.Stats.NeedsSupply && !LacksSalvo(weapon))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Once a script cycle, or at once when a weapon ran dry: an aircraft that is not on its way to a point or to rearm flies to rearm
    /// when it wants to and a supply centre is there.
    /// </summary>
    private void CheckRearm(Unit unit, bool ranDry)
    {
        if (ranDry && RearmsAtCentres(unit))
            unit.Behaviour.ReloadDue = true;
        if (!RearmsAtCentres(unit) || unit.IsDisabled || unit.Order is UnitOrder.Move or UnitOrder.Supply)
            return;
        if (!ranDry && (Tick + unit.Id) % ScriptCycleTicks != 0)
            return;
        if (WantsRearm(unit) && RearmPlaceFor(unit) is { } centre)
            BeginRearm(unit, centre);
    }

    /// <summary>A finished supply centre of the player's own on the surface (FindSupplyCenterPlace takes no allied ones).</summary>
    private static bool IsOwnSupplyCenter(Unit building, int player) =>
        building is { IsAlive: true, UnderConstruction: false, Layer: SurfaceLayer } && building.Owner == player &&
        building.Stats.Structure?.Role == StructureRole.SupplyCenter;

    /// <summary>The original's distance from a unit to a building: the larger axis difference plus half the smaller (raw fixed point).</summary>
    private static long PlaceDistance(Unit unit, Unit building)
    {
        var dx = System.Math.Abs(building.Position.X.Raw - unit.Position.X.Raw);
        var dy = System.Math.Abs(building.Position.Y.Raw - unit.Position.Y.Raw);
        return dx >= dy ? dx + dy / 2 : dy + dx / 2;
    }

    /// <summary>
    /// The supply centre an aircraft rearms at (FindSupplyCenterPlace, 0x4B76B0 → 0x413240): the nearest own one, switched-on ones
    /// first (0x412F80), and the others within 1.5 times its distance (switched on too when it is), in id order; the player's counter
    /// picks one in turn. Null without an own supply centre.
    /// </summary>
    private Unit? RearmPlaceFor(Unit unit)
    {
        Unit? nearest = null;
        var nearestDistance = long.MaxValue;
        var nearestWorking = false;
        foreach (var centre in _units)
        {
            if (!IsOwnSupplyCenter(centre, unit.Owner))
                continue;
            var working = centre.HasPower;
            var d = PlaceDistance(unit, centre);
            if ((working && !nearestWorking) || (working == nearestWorking && d < nearestDistance))
            {
                nearest = centre;
                nearestDistance = d;
                nearestWorking = working;
            }
        }

        if (nearest == null)
            return null;
        _rearmPlaces.Clear();
        _rearmPlaces.Add(nearest);
        var reach = nearestDistance + nearestDistance / 2;
        foreach (var centre in _units)
        {
            if (centre != nearest && IsOwnSupplyCenter(centre, unit.Owner) && (!nearestWorking || centre.HasPower) && PlaceDistance(unit, centre) <= reach)
                _rearmPlaces.Add(centre);
        }

        var player = Player(unit.Owner);
        var pick = _rearmPlaces[(int)((uint)player.RearmTurn % (uint)_rearmPlaces.Count)];
        player.RearmTurn++;
        return pick;
    }

    /// <summary>The aircraft flies to rearm at <paramref name="centre"/>, remembering where it broke off and what it attacked.</summary>
    private void BeginRearm(Unit unit, Unit centre)
    {
        var b = unit.Behaviour;
        if (unit.Order != UnitOrder.Supply) // already on a rearm trip (F6, a right click on a centre): it keeps what it will go back to
        {
            (b.ReloadResume, b.ReloadTarget) = unit.Order switch
            {
                UnitOrder.Attack when unit.AttackOrderTargetId != 0 => (unit.AttackMoving ? ReloadResume.AttackMove : ReloadResume.Attack, unit.AttackOrderTargetId),
                UnitOrder.FireAtPoint => (ReloadResume.FireAtPoint, 0),
                _ => (ReloadResume.None, 0),
            };
            b.ReloadReturn = unit.Position.Cell;
        }

        ClearOrders(unit); // the attack-move's goal and the ground fire's point stay for the way back
        unit.Order = UnitOrder.Supply;
        unit.SupplyPhase = SupplyPhase.ToCenter;
        unit.SupplyTargetId = centre.Id;
        unit.SupplyTicks = 0;
        unit.RepathCountdown = 0;
        if (unit.AirPhase is AirPhase.Low or AirPhase.Descending or AirPhase.PadDescending or AirPhase.OnPad)
            unit.AirPhase = AirPhase.Flying;
        PlanPath(unit, PadCellOf(centre));
    }

    /// <summary>One tick of a rearming trip (the aircraft's order is Supply).</summary>
    private void UpdateRearm(Unit unit)
    {
        var centre = Find(unit.SupplyTargetId) is { } found && IsOwnSupplyCenter(found, unit.Owner) ? found : null;
        switch (unit.SupplyPhase)
        {
            case SupplyPhase.ToCenter:
                if (centre is null)
                {
                    // The centre is gone: another one, or back.
                    if (RearmPlaceFor(unit) is { } other)
                    {
                        unit.SupplyTargetId = other.Id;
                        PlanPath(unit, PadCellOf(other));
                    }
                    else
                    {
                        FlyBack(unit);
                    }

                    return;
                }

                if (unit.StepActive || unit.Path.Count > 0)
                    return;
                if (unit.Position.Cell == PadCellOf(centre))
                {
                    unit.SupplyPhase = SupplyPhase.Loading;
                    unit.AirPhase = AirPhase.PadDescending;
                    unit.AirTimer = 0;
                }
                else
                {
                    PlanPath(unit, PadCellOf(centre));
                }

                return;

            case SupplyPhase.Loading:
                if (centre is null)
                {
                    FlyBack(unit);
                    return;
                }

                if (unit.AirPhase != AirPhase.OnPad || unit.AirTimer > 0)
                    return;
                if (!centre.HasPower)
                {
                    unit.AirTimer = PadServiceTicks; // switched off: it waits over the pad
                    return;
                }

                Resupply(unit, int.MaxValue, centre.Id, 0); // every weapon at once, as many rounds as the owner can pay for (0x433760)
                unit.Behaviour.ReloadDue = false;
                FlyBack(unit);
                return;

            case SupplyPhase.Returning:
                if (unit.StepActive || unit.Path.Count > 0)
                    return;
                Resume(unit);
                return;

            default:
                unit.Order = UnitOrder.Idle;
                return;
        }
    }

    /// <summary>
    /// After rearming (Helicopter.eco S11): back to where it broke off, five cells on when that is here, five cells back when it still
    /// has no rounds.
    /// </summary>
    private void FlyBack(Unit unit)
    {
        var b = unit.Behaviour;
        var here = unit.Position.Cell;
        var to = b.ReloadReturn;
        if (to == here)
            to = (to.X + RearmStepAside, to.Y);
        if (NoSalvoLeft(unit)) // still no rounds for a salvo (the whole-salvo rule, 0x450BD1)
            to = (here.X - RearmStepAside, here.Y);
        if (to == UnitBehaviour.NoReloadReturn) // no point to go back to (unset, see Resume); cell (0, 0) is a real one and is kept
            to = (here.X + RearmStepAside, here.Y);
        to = (System.Math.Clamp(to.X, 0, Nav.Width - 1), System.Math.Clamp(to.Y, 0, Nav.Height - 1));
        unit.SupplyPhase = SupplyPhase.Returning;
        if (unit.AirPhase is AirPhase.PadDescending or AirPhase.OnPad)
            unit.AirPhase = AirPhase.Flying;
        unit.AirTimer = 0;
        PlanPath(unit, to);
    }

    /// <summary>Back where it broke off (Helicopter.eco S4): the attack on the same unit or point again, otherwise its next order.</summary>
    private void Resume(Unit unit)
    {
        var b = unit.Behaviour;
        var resume = b.ReloadResume;
        var target = Find(b.ReloadTarget);
        b.ReloadResume = ReloadResume.None;
        b.ReloadTarget = 0;
        b.ReloadReturn = UnitBehaviour.NoReloadReturn;
        unit.Order = UnitOrder.Idle;
        unit.SupplyPhase = SupplyPhase.Idle;
        unit.SupplyTargetId = 0;
        var enemy = target is { IsAlive: true } && AreHostile(unit.Owner, target.Owner) ? target : null;
        switch (resume)
        {
            case ReloadResume.Attack when enemy is { } foe:
                OrderAttack(unit, foe);
                break;
            case ReloadResume.AttackMove:
                // [port] the attack-move: the fight it was in, else on to its goal.
                if (enemy is { } chased)
                {
                    OrderAttack(unit, chased);
                }
                else
                {
                    unit.Order = UnitOrder.Move;
                    PlanPath(unit, unit.AttackMoveGoal, unit.AttackMoveLayer);
                }

                unit.AttackMoving = true;
                break;
            case ReloadResume.FireAtPoint:
                unit.Order = UnitOrder.FireAtPoint; // its point is still in its script state
                break;
        }
    }

    /// <summary>A combat aircraft waiting over a supply centre's pad to be rearmed (not a supply transporter loading).</summary>
    private static bool IsRearmingOverPad(Unit unit) =>
        unit.IsAircraft && unit.Order == UnitOrder.Supply && unit.SupplyPhase == SupplyPhase.Loading && unit.Stats.Supply == null;

    /// <summary>Over the pad of a switched-on centre: it refuses every order meanwhile, Stop included, also a platoon's (<see cref="RefusesOrder"/>).</summary>
    private bool IsRearmingOverWorkingPad(Unit unit) =>
        IsRearmingOverPad(unit) && Find(unit.SupplyTargetId) is { HasPower: true };

    /// <summary>The test of <see cref="RefusesOrder"/> without its notes: a refused member of a platoon is not set apart by the order (SimWorld.Platoons).</summary>
    private bool WouldRefuseOrder(Unit unit, Command command) =>
        IsRearmingOverPad(unit) && (command is StopCommand || IsRearmingOverWorkingPad(unit));

    /// <summary>
    /// Whether an aircraft being rearmed over a pad refuses an order (Helicopter.eco: Stop always, every other order while the centre
    /// is switched on, IsOnWorkingSupplyCenter 0x4B79A0). An attack or ground fire it refuses becomes what it goes on with afterwards,
    /// a move order leaves it nothing to go back to, as the script notes them before it refuses.
    /// </summary>
    private bool RefusesOrder(Unit unit, Command command)
    {
        if (!WouldRefuseOrder(unit, command))
            return false;
        var b = unit.Behaviour;
        switch (command)
        {
            case AttackCommand attack:
                b.ReloadResume = ReloadResume.Attack;
                b.ReloadTarget = attack.TargetUnitId;
                break;
            case FireAtPointCommand fire:
                b.ReloadResume = ReloadResume.FireAtPoint;
                b.ReloadTarget = 0;
                b.FirePoint = (System.Math.Clamp(fire.TargetX, 0, Nav.Width - 1), System.Math.Clamp(fire.TargetY, 0, Nav.Height - 1));
                b.FireLayer = fire.TargetLayer;
                break;
            case MoveCommand or AttackMoveCommand:
                b.ReloadResume = ReloadResume.None;
                b.ReloadTarget = 0;
                break;
        }

        return true;
    }
}
