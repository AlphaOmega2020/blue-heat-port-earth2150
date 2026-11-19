using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Repair and ammunition supply, following the original's repairer and supplier unit scripts (natives CallRepair,
/// CanBeRepaired, FindSupplyCenter, NextObjectForSupply, CallPutAmmo, CallLoadAmmo, SendSupplyRequest; see
/// docs/formats/PAR.md "Repair and supply"):
/// <list type="bullet">
/// <item>Repair units (RepTure equipment) restore <see cref="RepairStats.HpPerStep"/> hit points every
/// <see cref="RepairStats.TicksPerStep"/> ticks to an own or allied unit or building within reach, and shorten
/// electronic disabling. Idle ones with automatic repair on look for damaged entities nearby. Repairs are free.</item>
/// <item>Ammunition weapons (<see cref="WeaponStats.NeedsSupply"/>) use up rounds that only supply refills. A unit
/// asks for supply when a weapon is down to half its rounds or when told to ("Munition anfordern"). Supply
/// transporters fly to the asking units (requests first, then the nearest), hand over rounds from their stock
/// (AmmoCapacity), and fly back to their supply centre to load up when empty or idle. Units standing next to a
/// supply centre reload there; aircraft whose ammunition is spent fly back to one on their own.</item>
/// <item>Rounds cost their missile's price (artillery shells, bombs); the target's owner pays.</item>
/// </list>
/// Everything iterates in id order and uses integers only (deterministic).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>
    /// Cells around an idle repair unit in which it repairs damaged entities on its own when its rules give no sight. The
    /// shipped repairer script searches the unit's sight range instead (BuildTargetsArray uses the unit's sight, 0x40ED30,
    /// in 4-cell blocks; the SDK script's "distance &lt; 6" did not ship): see <see cref="FindRepairTarget"/>.
    /// </summary>
    public const int AutoRepairRadius = 8;
    /// <summary>Cells around a supply centre's footprint in which units reload (assumption).</summary>
    public const int SupplyCenterRadius = 3;
    /// <summary>A weapon at or below this share of its rounds (percent) asks for supply (the original's OnCannonLowAmmo; assumption).</summary>
    public const int LowAmmoPercent = 50;
    /// <summary>Ticks between reload steps at a supply centre; each step refills a fifth of a magazine (full in 5 s; assumption).</summary>
    private const int SupplyCenterStepTicks = 20;
    private const int SupplyCenterStepsPerMagazine = 5;
    /// <summary>Idle repair units and transporters look for work this often (ticks).</summary>
    private const int SupportScanInterval = 10;
    /// <summary>Extra reach while handing ammunition over to a unit that moves a little (cells).</summary>
    private static readonly Fix UnloadReach = Fix.FromInt(3);

    private readonly HashSet<int> _supplyTargets = [];

    // ---------------------------------------------------------------- queries (also for the HUD and the AI)

    /// <summary>Whether a unit has been repaired within the last half second.</summary>
    public bool IsBeingRepaired(Unit unit) => Tick - unit.LastRepairedTick <= TicksPerSecond / 2;

    /// <summary>Whether a unit has received ammunition within the last two seconds.</summary>
    public bool IsBeingSupplied(Unit unit) => Tick - unit.LastSuppliedTick <= 2 * TicksPerSecond;

    /// <summary>Rounds an entity's ammunition weapons carry now and at most (both 0 without such weapons).</summary>
    public static (int Rounds, int Max) AmmoOf(Unit unit)
    {
        int rounds = 0, max = 0;
        foreach (var weapon in unit.Weapons)
        {
            if (!weapon.Stats.NeedsSupply)
                continue;
            rounds += weapon.Ammo;
            max += weapon.Stats.MagazineSize;
        }

        // A minelayer's mines count as its ammunition (Earth2150.exe 0x533DA0, SimWorld.Mines).
        if (unit.Stats.Sapper is { } sapper)
        {
            rounds += unit.Mines;
            max += sapper.MaxMines;
        }

        return (rounds, max);
    }

    /// <summary>Any ammunition weapon short of rounds.</summary>
    public static bool NeedsAmmo(Unit unit)
    {
        foreach (var weapon in unit.Weapons)
        {
            if (weapon.Stats.NeedsSupply && weapon.Ammo < weapon.Stats.MagazineSize)
                return true;
        }

        return MissingMines(unit) > 0; // a minelayer short of mines (SimWorld.Mines)
    }

    /// <summary>Asks supply transporters for ammunition: told to, or a weapon at <see cref="LowAmmoPercent"/> or less.</summary>
    public static bool WantsSupply(Unit unit)
    {
        foreach (var weapon in unit.Weapons)
        {
            var stats = weapon.Stats;
            if (!stats.NeedsSupply || weapon.Ammo >= stats.MagazineSize)
                continue;
            if (unit.SupplyRequested || weapon.Ammo * 100 <= stats.MagazineSize * LowAmmoPercent)
                return true;
        }

        // Minelayers ask when told to and when the last mine is laid (Earth2150.exe 0x53255D).
        return MissingMines(unit) > 0 && (unit.SupplyRequested || unit.Mines == 0);
    }

    /// <summary>Has ammunition weapons and all of them are empty.</summary>
    private static bool OutOfAmmo(Unit unit)
    {
        var any = false;
        foreach (var weapon in unit.Weapons)
        {
            if (!weapon.Stats.NeedsSupply)
                continue;
            if (weapon.Ammo > 0)
                return false;
            any = true;
        }

        return any;
    }

    /// <summary>Every weapon is an ammunition weapon and all of them are empty: idle units do not chase enemies.</summary>
    private static bool OnlyEmptyAmmunition(Unit unit)
    {
        foreach (var weapon in unit.Weapons)
        {
            if (!weapon.Stats.NeedsSupply || weapon.Ammo > 0)
                return false;
        }

        return unit.Weapons.Count > 0;
    }

    /// <summary>Whether the owner can pay for at least one missing round (rounds of most weapons are free).</summary>
    private bool CanPayForAmmo(Unit unit)
    {
        var money = unit.Owner == NeutralOwner ? 0 : Player(unit.Owner).Money;
        foreach (var weapon in unit.Weapons)
        {
            if (weapon.Stats.NeedsSupply && weapon.Ammo < weapon.Stats.MagazineSize && money >= RoundCost(unit.Owner, weapon.Stats))
                return true;
        }

        return MissingMines(unit) > 0 && money >= unit.Stats.Sapper!.Mine.Cost;
    }

    /// <summary>Whether a repair unit may repair a target: alive, finished, own or allied, of a kind its equipment repairs.</summary>
    public bool CanRepair(Unit repairer, Unit target) =>
        repairer.Stats.Repair is { } repair && target.IsAlive && target.Id != repairer.Id && !target.UnderConstruction &&
        target.Owner != NeutralOwner && !AreHostile(repairer.Owner, target.Owner) &&
        (target.IsStructure ? repair.RepairsBuildings : repair.RepairsUnits);

    /// <summary>Damaged hull or disabled electronics.</summary>
    public static bool NeedsRepair(Unit unit) => unit.IsAlive && (unit.Hp < unit.MaxHp || unit.Electronics > 0);

    /// <summary>A finished supply centre that <paramref name="player"/> may use (own or allied).</summary>
    public bool IsSupplyCenterFor(Unit building, int player) =>
        building is { IsAlive: true, UnderConstruction: false } && building.Stats.Structure?.Role == StructureRole.SupplyCenter &&
        building.Owner != NeutralOwner && !AreHostile(player, building.Owner);

    /// <summary>The nearest supply centre a unit may use on its layer, or null.</summary>
    public Unit? NearestSupplyCenter(Unit unit)
    {
        Unit? best = null;
        var bestDistance = Fix.MaxValue;
        foreach (var other in _units)
        {
            if (other.Layer != unit.Layer || !IsSupplyCenterFor(other, unit.Owner))
                continue;
            var d = (other.Position - unit.Position).LengthSquared;
            if (d < bestDistance)
            {
                best = other;
                bestDistance = d;
            }
        }

        return best;
    }

    /// <summary>
    /// Sets every ammunition weapon of a unit to <paramref name="percent"/> of its rounds (scripts' ammunition natives,
    /// test and demo set-ups); call between steps.
    /// </summary>
    public bool ScriptSetAmmo(int unitId, int percent)
    {
        if (Find(unitId) is not { IsAlive: true } unit)
            return false;
        foreach (var weapon in unit.Weapons)
        {
            if (weapon.Stats.NeedsSupply)
                weapon.Ammo = System.Math.Clamp(weapon.Stats.MagazineSize * percent / 100, 0, weapon.Stats.MagazineSize);
        }

        // A minelayer's mines are ammunition too (the original's RegenerateAmmo refills them, 0x4153B0; SimWorld.Mines).
        if (unit.Stats.Sapper is { } sapper)
            unit.Mines = System.Math.Clamp(sapper.MaxMines * percent / 100, 0, sapper.MaxMines);
        return true;
    }

    // ---------------------------------------------------------------- commands

    private void ApplySupport(Command command)
    {
        switch (command)
        {
            case RepairCommand repair when Find(repair.TargetUnitId) is { IsAlive: true } target:
                foreach (var unit in OwnedUnits(repair.Player, repair.UnitIds))
                {
                    if (CanRepair(unit, target))
                        StartRepair(unit, target);
                }

                break;

            case SetAutoRepairCommand auto:
                foreach (var unit in OwnedUnits(auto.Player, auto.UnitIds))
                {
                    if (unit.Stats.Repair != null)
                        unit.AutoRepair = auto.On;
                }

                break;

            case SupplyCommand supply when Find(supply.TargetUnitId) is { IsAlive: true } target:
            {
                var centre = IsSupplyCenterFor(target, supply.Player) ? target : null;
                foreach (var unit in OwnedUnits(supply.Player, supply.UnitIds))
                {
                    if (unit.Stats.Supply != null)
                    {
                        if (centre != null)
                        {
                            unit.SupplyCenterId = centre.Id;
                            BeginLoadTrip(unit, centre);
                        }
                        else if (target.Owner != NeutralOwner && !AreHostile(unit.Owner, target.Owner) && NeedsAmmo(target) && unit.SupplyStock > 0)
                        {
                            BeginDelivery(unit, target);
                        }
                    }
                    else if (centre != null && RearmsAtCentres(unit))
                    {
                        if (NeedsAmmo(unit) && IsOwnSupplyCenter(centre, unit.Owner))
                            BeginRearm(unit, centre); // a right click on an own supply centre: rearm there (SimWorld.Rearm)
                    }
                    else if (centre != null && !unit.IsStructure && AmmoOf(unit).Max > 0)
                    {
                        BeginReloadTrip(unit, centre);
                    }
                }

                break;
            }

            case RequestSupplyCommand request:
                foreach (var unit in OwnedUnits(request.Player, request.UnitIds))
                {
                    if (NeedsAmmo(unit) && !unit.IsAircraft) // the helicopter scripts have no SendSupplyRequest
                        unit.SupplyRequested = true;
                }

                break;

            case FetchSupplyCommand fetch:
                foreach (var unit in OwnedUnits(fetch.Player, fetch.UnitIds))
                {
                    if (RearmsAtCentres(unit))
                    {
                        // "Nachladen" (Helicopter.eco FlyForSupply): with a weapon short of rounds, to the place FindSupplyCenterPlace gives.
                        if (NeedsAmmo(unit) && RearmPlaceFor(unit) is { } place)
                            BeginRearm(unit, place);
                        continue;
                    }

                    var centre = unit.Stats.Supply != null && Find(unit.SupplyCenterId) is { } own && IsSupplyCenterFor(own, unit.Owner)
                        ? own
                        : NearestSupplyCenter(unit);
                    if (centre == null)
                        continue;
                    if (unit.Stats.Supply != null)
                    {
                        unit.SupplyCenterId = centre.Id;
                        BeginLoadTrip(unit, centre);
                    }
                    else if (!unit.IsStructure && AmmoOf(unit).Max > 0)
                    {
                        BeginReloadTrip(unit, centre);
                    }
                }

                break;
        }
    }

    private static void ClearOrders(Unit unit)
    {
        unit.AttackOrderTargetId = 0;
        unit.AttackMoving = false;
        unit.ChasingLastSeen = false;
        unit.AutoHarvest = false;
        unit.Harvest = HarvestState.Idle;
    }

    private void StartRepair(Unit unit, Unit target)
    {
        ClearOrders(unit);
        unit.Order = UnitOrder.Repair;
        unit.RepairOperation = RepairOperation.Repair; // take-over, repaint and upgrade set theirs after this (SimWorld.Refit)
        unit.RepairTargetId = target.Id;
        unit.RepairTicks = 0;
        unit.RepathCountdown = 0;
        unit.Path.Clear();
    }

    private void BeginDelivery(Unit transporter, Unit target)
    {
        ClearOrders(transporter);
        transporter.Order = UnitOrder.Supply;
        transporter.SupplyPhase = SupplyPhase.ToTarget;
        transporter.SupplyTargetId = target.Id;
        transporter.SupplyTicks = 0;
        transporter.RepathCountdown = 0;
        transporter.Path.Clear();
        _supplyTargets.Add(target.Id);
    }

    private void BeginLoadTrip(Unit transporter, Unit centre)
    {
        ClearOrders(transporter);
        transporter.Order = UnitOrder.Supply;
        transporter.SupplyPhase = SupplyPhase.ToCenter;
        transporter.SupplyTargetId = 0;
        transporter.SupplyTicks = 0;
        transporter.Path.Clear();
        if (!IsNear(transporter, centre))
            PlanPath(transporter, ApproachCell(transporter.Position, centre, transporter.Stats.Movement), centre.Layer);
    }

    /// <summary>A unit drives (flies) to a supply centre and waits there until its ammunition weapons are full.</summary>
    private void BeginReloadTrip(Unit unit, Unit centre)
    {
        ClearOrders(unit);
        unit.Order = UnitOrder.Supply;
        unit.SupplyTargetId = centre.Id;
        unit.Path.Clear();
        if (!NearSupplyCenter(unit, centre))
            PlanPath(unit, ApproachCell(unit.Position, centre, unit.Stats.Movement), centre.Layer);
    }

    // ---------------------------------------------------------------- per tick

    private void UpdateSupport()
    {
        var scan = Tick % SupportScanInterval == 0;
        if (scan)
        {
            // Units some transporter is already flying to (each request is served by one transporter at a time).
            _supplyTargets.Clear();
            foreach (var unit in _units)
            {
                if (unit.Stats.Supply != null && unit.IsAlive && unit.SupplyPhase is SupplyPhase.ToTarget or SupplyPhase.Unloading)
                    _supplyTargets.Add(unit.SupplyTargetId);
            }
        }

        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.UnderConstruction || unit.IsStructure)
                continue;
            if (unit.Stats.Repair != null)
                UpdateRepairer(unit, scan);
            if (unit.Stats.Supply != null)
                UpdateTransporter(unit, scan);
            else if (unit.Order == UnitOrder.Supply && RearmsAtCentres(unit))
                UpdateRearm(unit); // combat aircraft rearm over a supply centre's pad (SimWorld.Rearm)
            else if (unit.Order == UnitOrder.Supply)
                UpdateReloadTrip(unit);
        }

        if (Tick % SupplyCenterStepTicks == 0)
            ServeSupplyCenters();
        // Regenerators work on the same beat as the hull regeneration (SimWorld.Combat, every HpRegenTicks ticks).
        if ((Tick + 1) % HpRegenTicks == 0)
            UpdateRegenerators();
    }

    /// <summary>
    /// LC regenerators: entities within reach that regenerate (HpRegeneration &gt; 0) get (Multiple - 1) times their
    /// regeneration once more each regeneration step; the strongest regenerator in reach counts, they do not stack.
    /// </summary>
    private void UpdateRegenerators()
    {
        List<Unit>? regenerators = null;
        foreach (var unit in _units)
        {
            if (unit.Stats.Regenerator != null && unit.IsAlive && !unit.UnderConstruction && !unit.IsDisabled)
                (regenerators ??= []).Add(unit);
        }

        if (regenerators == null)
            return;
        regenerators.Sort((a, b) => b.Stats.Regenerator!.Multiple != a.Stats.Regenerator!.Multiple
            ? b.Stats.Regenerator.Multiple.CompareTo(a.Stats.Regenerator.Multiple)
            : a.Id.CompareTo(b.Id));
        foreach (var regenerator in regenerators)
        {
            var aura = regenerator.Stats.Regenerator!;
            var reach = Fix.FromInt(aura.Radius) * Fix.FromInt(aura.Radius);
            foreach (var other in _units)
            {
                if (!other.IsAlive || other.UnderConstruction || other.Stats.HpRegeneration <= 0 || other.Hp >= other.MaxHp ||
                    other.RegenBoostTick == Tick || other.Layer != regenerator.Layer || other.Owner == NeutralOwner ||
                    AreHostile(regenerator.Owner, other.Owner) || DistanceSquaredTo(regenerator, other) > reach)
                    continue;
                other.RegenBoostTick = Tick;
                other.Hp = System.Math.Min(other.MaxHp, other.Hp + other.Stats.HpRegeneration * (aura.Multiple - 1));
            }
        }
    }

    private void UpdateRepairer(Unit unit, bool scan)
    {
        if (unit.IsDisabled)
            return;
        if (unit.Order != UnitOrder.Repair)
        {
            unit.RepairTargetId = 0;
            unit.RepairOperation = RepairOperation.Repair;
            // The shipped repairer script looks for something to repair first, then (capture mode) for an enemy to take over.
            if (scan && unit.Order == UnitOrder.Idle)
            {
                if (unit.AutoRepair && FindRepairTarget(unit) is { } found)
                    StartRepair(unit, found);
                else if (unit.AutoCapture && unit.Stats.Repair is { CapturesUnits: true } or { CapturesBuildings: true } && FindCaptureTarget(unit) is { } prey)
                    StartOperation(unit, prey, RepairOperation.Capture); // SimWorld.Refit
            }

            return;
        }

        var target = Find(unit.RepairTargetId);
        if (target == null || !OperationValid(unit, target))
        {
            unit.Order = UnitOrder.Idle;
            unit.RepairTargetId = 0;
            unit.RepairOperation = RepairOperation.Repair;
            unit.Path.Clear();
            return;
        }

        if (target.Layer == unit.Layer && IsNear(unit, target))
        {
            unit.Path.Clear();
            if (unit.RepairOperation != RepairOperation.Repair)
            {
                WorkOnTarget(unit, target); // take-over, repaint, upgrade (SimWorld.Refit)
                return;
            }

            var repair = unit.Stats.Repair!;
            var ticksPerStep = System.Math.Max(repair.TicksPerStep, 1);
            int hp;
            if ((Rules & PlayRules.AlternatingRepair) != 0)
            {
                // The original's alternating step (SimWorld.Rules): the ticks run on through the repair, so they count its steps.
                if (++unit.RepairTicks % ticksPerStep != 0)
                    return;
                hp = RepairStep(repair, target, unit.RepairTicks / ticksPerStep);
            }
            else
            {
                if (++unit.RepairTicks < ticksPerStep)
                    return;
                unit.RepairTicks = 0;
                hp = RepairStep(repair, target, 1);
            }

            target.LastRepairedTick = Tick;
            _events.Add(new UnitRepaired(Tick, unit.Id, target.Id, hp));
            return;
        }

        // Drive next to it, re-planning now and then while it moves. A take-over, repaint or upgrade starts over when the
        // repair unit has to move again (the original calls CallConvert/CallRepaint/CallUpgrade anew).
        if (unit.RepairOperation != RepairOperation.Repair)
            unit.RepairTicks = 0;
        if (unit.Path.Count == 0 || (!target.IsStructure && --unit.RepathCountdown <= 0))
        {
            Repath(unit, target.IsStructure ? ApproachCell(unit.Position, target, unit.Stats.Movement) : target.Position.Cell, target.Layer);
            unit.RepathCountdown = 2 * RepathInterval;
        }
    }

    /// <summary>
    /// The nearest damaged own or allied entity within the repair unit's sight on its layer (the shipped repairer script
    /// searches its sight range, BuildTargetsArray(13, 10, 15): ships, ground units and buildings, not aircraft), or null.
    /// </summary>
    private Unit? FindRepairTarget(Unit repairer)
    {
        Unit? best = null;
        var radius = Fix.FromInt(repairer.Stats.SightRadius > 0 ? repairer.Stats.SightRadius : AutoRepairRadius);
        var bestDistance = radius * radius;
        foreach (var other in _units)
        {
            if (other.Layer != repairer.Layer || other.IsAirborne || !RepairNeeded(other) || !CanRepair(repairer, other))
                continue;
            var d = DistanceSquaredTo(repairer, other);
            if (d <= bestDistance && (best == null || d < bestDistance))
            {
                best = other;
                bestDistance = d;
            }
        }

        return best;
    }

    /// <summary>Squared distance to the nearest footprint cell centre (buildings) or the position (units).</summary>
    private static Fix DistanceSquaredTo(Unit from, Unit to)
    {
        if (to.Footprint.Count == 0)
            return (to.Position - from.Position).LengthSquared;
        var best = Fix.MaxValue;
        foreach (var (x, y) in to.Footprint)
        {
            var d = (FixVec2.CellCenter(x, y) - from.Position).LengthSquared;
            if (d < best)
                best = d;
        }

        return best;
    }

    private void UpdateTransporter(Unit transporter, bool scan)
    {
        var supply = transporter.Stats.Supply!;
        if (transporter.IsDisabled)
            return;

        // Its supply centre: kept while it stands, otherwise the nearest one (the original's OnKilledSupplyCenterBuilding).
        if (scan && (Find(transporter.SupplyCenterId) is not { } current || !IsSupplyCenterFor(current, transporter.Owner)))
            transporter.SupplyCenterId = NearestSupplyCenter(transporter)?.Id ?? 0;

        if (transporter.Order != UnitOrder.Supply)
        {
            // A player order (move, stop) ends the current trip; the stock stays on board.
            transporter.SupplyPhase = SupplyPhase.Idle;
            transporter.SupplyTargetId = 0;
            transporter.SupplyTicks = 0;
            if (!scan || transporter.Order != UnitOrder.Idle)
                return;
            if (transporter.SupplyStock > 0 && FindSupplyTarget(transporter) is { } target)
                BeginDelivery(transporter, target);
            else if (transporter.SupplyStock < supply.Capacity && Find(transporter.SupplyCenterId) is { } centre)
                BeginLoadTrip(transporter, centre);
            return;
        }

        switch (transporter.SupplyPhase)
        {
            case SupplyPhase.ToTarget:
            case SupplyPhase.Unloading:
            {
                var target = Find(transporter.SupplyTargetId);
                if (target is not { IsAlive: true } || AreHostile(transporter.Owner, target.Owner) || !NeedsAmmo(target) || transporter.SupplyStock <= 0)
                {
                    EndTrip(transporter);
                    return;
                }

                if (transporter.SupplyPhase == SupplyPhase.ToTarget)
                {
                    if (target.Layer == transporter.Layer && IsNear(transporter, target))
                    {
                        transporter.Path.Clear();
                        transporter.SupplyPhase = SupplyPhase.Unloading;
                        transporter.SupplyTicks = 0;
                    }
                    else if (transporter.Path.Count == 0 || (!target.IsStructure && --transporter.RepathCountdown <= 0))
                    {
                        Repath(transporter, target.IsStructure ? ApproachCell(transporter.Position, target, transporter.Stats.Movement) : target.Position.Cell, target.Layer);
                        transporter.RepathCountdown = 2 * RepathInterval;
                    }

                    return;
                }

                // Handing over (CallPutAmmo): the target must stay within reach.
                if (target.Layer != transporter.Layer || DistanceSquaredTo(transporter, target) > UnloadReach * UnloadReach)
                {
                    transporter.SupplyPhase = SupplyPhase.ToTarget;
                    transporter.RepathCountdown = 0;
                    return;
                }

                if (++transporter.SupplyTicks < System.Math.Max(supply.PutTicks, 1))
                    return;
                transporter.SupplyStock -= Resupply(target, transporter.SupplyStock, transporter.Id, 0);
                EndTrip(transporter);
                return;
            }

            case SupplyPhase.ToCenter:
            case SupplyPhase.Loading:
            {
                if (Find(transporter.SupplyCenterId) is not { } centre || !IsSupplyCenterFor(centre, transporter.Owner))
                {
                    EndTrip(transporter);
                    return;
                }

                if (transporter.SupplyPhase == SupplyPhase.ToCenter)
                {
                    if (centre.Layer == transporter.Layer && IsNear(transporter, centre))
                    {
                        transporter.Path.Clear();
                        transporter.SupplyPhase = SupplyPhase.Loading;
                        transporter.SupplyTicks = 0;
                    }
                    else if (transporter.Path.Count == 0)
                    {
                        PlanPath(transporter, ApproachCell(transporter.Position, centre, transporter.Stats.Movement), centre.Layer);
                    }

                    return;
                }

                if (++transporter.SupplyTicks < System.Math.Max(supply.LoadTicks, 1))
                    return;
                transporter.SupplyStock = supply.Capacity;
                transporter.LastSuppliedTick = Tick;
                EndTrip(transporter);
                return;
            }

            default:
                EndTrip(transporter);
                return;
        }
    }

    private static void EndTrip(Unit transporter)
    {
        transporter.Order = UnitOrder.Idle;
        transporter.SupplyPhase = SupplyPhase.Idle;
        transporter.SupplyTargetId = 0;
        transporter.SupplyTicks = 0;
        transporter.Path.Clear();
    }

    /// <summary>
    /// The unit a transporter serves next: own or allied, on the surface, asking for supply and not already served by
    /// another transporter; explicit requests first, then the nearest (ties: lowest id).
    /// </summary>
    private Unit? FindSupplyTarget(Unit transporter)
    {
        Unit? best = null;
        var bestRequested = false;
        var bestDistance = Fix.MaxValue;
        foreach (var other in _units)
        {
            // Aircraft never ask for supply (Earth2150.exe 0x4B62E0 and 0x4B5870 skip them): they rearm at a centre (SimWorld.Rearm).
            if (!other.IsAlive || other.UnderConstruction || other.IsAircraft || other.Layer != transporter.Layer || other.Owner == NeutralOwner ||
                AreHostile(transporter.Owner, other.Owner) || other.Stats.Supply != null || !WantsSupply(other) || _supplyTargets.Contains(other.Id) ||
                !CanPayForAmmo(other))
                continue;
            var requested = other.SupplyRequested;
            var d = DistanceSquaredTo(transporter, other);
            if (best == null || (requested && !bestRequested) || (requested == bestRequested && d < bestDistance))
            {
                best = other;
                bestRequested = requested;
                bestDistance = d;
            }
        }

        return best;
    }

    /// <summary>A unit on a reload trip waits next to its supply centre until its ammunition weapons are full.</summary>
    private void UpdateReloadTrip(Unit unit)
    {
        if (Find(unit.SupplyTargetId) is not { } centre || !IsSupplyCenterFor(centre, unit.Owner) || !NeedsAmmo(unit))
        {
            unit.Order = UnitOrder.Idle;
            unit.SupplyTargetId = 0;
            unit.Path.Clear();
            return;
        }

        if (centre.Layer == unit.Layer && NearSupplyCenter(unit, centre))
            unit.Path.Clear();
        else if (unit.Path.Count == 0)
            PlanPath(unit, ApproachCell(unit.Position, centre, unit.Stats.Movement), centre.Layer);
    }

    private static bool NearSupplyCenter(Unit unit, Unit centre) =>
        DistanceSquaredTo(unit, centre) <= Fix.FromInt(SupplyCenterRadius) * Fix.FromInt(SupplyCenterRadius);

    /// <summary>Units next to a supply centre (own or allied) reload a fifth of each magazine per step.</summary>
    private void ServeSupplyCenters()
    {
        foreach (var centre in _units)
        {
            if (centre.Stats.Structure?.Role != StructureRole.SupplyCenter || !centre.IsAlive || centre.UnderConstruction)
                continue;
            foreach (var unit in _units)
            {
                // Aircraft rearm over the pad only (SimWorld.Rearm); the original refills nobody else near a centre either (stage 5 of #6).
                if (!unit.IsAlive || unit.IsStructure || unit.IsAircraft || unit.Layer != centre.Layer || unit.Stats.Supply != null || unit.Owner == NeutralOwner ||
                    AreHostile(unit.Owner, centre.Owner) || !NeedsAmmo(unit) || !NearSupplyCenter(unit, centre))
                    continue;
                Resupply(unit, int.MaxValue, centre.Id, SupplyCenterStepsPerMagazine);
            }
        }
    }

    /// <summary>
    /// Refills a unit's ammunition weapons in mount order from at most <paramref name="available"/> rounds (with
    /// <paramref name="steps"/> &gt; 0 at most a 1/steps share of each magazine); its owner pays each round's price.
    /// Returns the rounds handed over.
    /// </summary>
    private int Resupply(Unit unit, int available, int supplierId, int steps)
    {
        var given = 0;
        var cost = 0;
        var money = unit.Owner == NeutralOwner ? 0 : Player(unit.Owner).Money;
        foreach (var weapon in unit.Weapons)
        {
            var stats = weapon.Stats;
            if (!stats.NeedsSupply || weapon.Ammo >= stats.MagazineSize || available - given <= 0)
                continue;
            var rounds = System.Math.Min(stats.MagazineSize - weapon.Ammo, available - given);
            if (steps > 0)
                rounds = System.Math.Min(rounds, System.Math.Max(stats.MagazineSize / steps, 1));
            var price = RoundCost(unit.Owner, stats);
            if (price > 0)
                rounds = System.Math.Min(rounds, (money - cost) / price);
            if (rounds <= 0)
                continue;
            weapon.Ammo += rounds;
            given += rounds;
            cost += rounds * price;
        }

        given += ResupplyMines(unit, available - given, steps, money, ref cost); // minelayers' mines (SimWorld.Mines)
        if (given == 0)
            return 0;
        if (cost > 0)
            Player(unit.Owner).Money -= cost;
        unit.LastSuppliedTick = Tick;
        if (!NeedsAmmo(unit))
            unit.SupplyRequested = false;
        _events.Add(new UnitResupplied(Tick, supplierId, unit.Id, given, cost));
        return given;
    }

    /// <summary>The price of a round that needs research not done yet: more than anyone can pay, so supply never delivers it.</summary>
    public const int UnresearchedRoundCost = int.MaxValue / 4;

    /// <summary>Price of one round: the best ammunition of the weapon's line the player has researched (its missile's Cost).</summary>
    public int RoundCost(int player, WeaponStats weapon)
    {
        var price = weapon.RoundCost;
        if (player == NeutralOwner)
            return price;
        // A round that needs research (a silo's ballistic missile, SimWorld.SuperWeapons) is out of reach until then.
        if (weapon.RoundResearch.Count > 0 && !MeetsRequirements(player, weapon.RoundResearch))
            return UnresearchedRoundCost;
        foreach (var ammo in weapon.AmmoUpgrades)
        {
            if (MeetsRequirements(player, ammo.RequiredResearch))
                price = ammo.RoundCost;
        }

        return System.Math.Max(price, 0);
    }

    /// <summary>
    /// Fires an ammunition weapon: starts its cooldown and uses one round per barrel fired (fewer when the magazine
    /// runs out). The magazine stays empty until supplied.
    /// </summary>
    internal static int ConsumeRounds(WeaponState weapon)
    {
        var stats = weapon.Stats;
        weapon.Cooldown = stats.ShootDelay;
        var fired = System.Math.Clamp(weapon.Ammo, 1, System.Math.Max(stats.Projectiles, 1));
        weapon.Ammo = System.Math.Max(weapon.Ammo - fired, 0);
        return fired;
    }

    private long SupportHash()
    {
        long hash = 17;
        foreach (var unit in _units)
        {
            if (unit.Stats.Repair == null && unit.Stats.Supply == null && unit.Order != UnitOrder.Supply && !unit.SupplyRequested)
                continue;
            hash = hash * 31 + unit.Id;
            hash = hash * 31 + unit.RepairTargetId;
            hash = hash * 31 + unit.RepairTicks;
            hash = hash * 31 + (unit.AutoRepair ? 1 : 0);
            hash = hash * 31 + unit.SupplyStock;
            hash = hash * 31 + (int)unit.SupplyPhase;
            hash = hash * 31 + unit.SupplyTargetId;
            hash = hash * 31 + unit.SupplyCenterId;
            hash = hash * 31 + unit.SupplyTicks;
            hash = hash * 31 + (unit.SupplyRequested ? 1 : 0);
        }

        foreach (var player in _players.Values.OrderBy(p => p.Id))
        {
            if (player.RearmTurn != 0)
                hash = hash * 31 + player.Id * 65536 + player.RearmTurn; // the aircraft's turn among the supply centres (SimWorld.Rearm)
        }

        return hash;
    }
}
