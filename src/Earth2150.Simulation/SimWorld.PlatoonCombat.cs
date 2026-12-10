using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// What a platoon does about enemies (issue #10): the native version of the states of the original's platoon
/// script (<c>units\Platoon.eco</c>), which is not run. The members do not look for targets or chase them one by one; the
/// platoon does, as a group:
/// <list type="bullet">
/// <item>Idle: every 20 ticks it takes whoever attacked a member, else what its leader sees; in FollowEnemy ("Verfolgen") also what
/// any other member sees. In HoldPosition ("Halten", the default) only targets that some member can already hit from where it
/// stands count, and nobody moves for them.</item>
/// <item>Chase: the first member (in list order) that has the target in range becomes the leader and the platoon stops; if nobody has
/// it in range the platoon marches towards it (FollowEnemy). All members that can reach the target fire at it. The target is
/// dropped when it is dead or gone from sight, or more than 22 cells from the leader.</item>
/// <item>Ordered: an attack order to the whole platoon; the platoon steps back into shape when it is over.</item>
/// </list>
/// Platoons of the Defensive type (HQDefense) are also sent against enemies that come near their owner's buildings.
/// Rules of the original: docs/formats/ECO.md, "Platoons in the engine".
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Farther than this from the leader (cells) a target is given up, as in the script.</summary>
    public const int PlatoonLeashCells = 22;
    private const int PlatoonSearchInterval = 20;
    private const int PlatoonChaseInterval = 10;
    /// <summary>How near (cells) to one of its buildings an enemy must come to bring out the owner's Defensive platoons.</summary>
    public const int HqDefenseRadius = 8;

    private static readonly Fix PlatoonLeash = Fix.FromInt(PlatoonLeashCells);

    private void UpdatePlatoonEngagement()
    {
        var hqOwners = 0;
        for (var i = 0; i < _platoonOrder.Count; i++)
        {
            var platoon = _platoonOrder[i];
            if (platoon.Motion == PlatoonMotion.None)
                continue;
            if (platoon.Has(PlatoonFlags.HqDefense) && platoon.Owner is >= 0 and < 30)
                hqOwners |= 1 << platoon.Owner;
            switch (platoon.Engagement)
            {
                case PlatoonEngagement.Idle:
                    if ((Tick + platoon.Id) % PlatoonSearchInterval == 0)
                        ThinkIdle(platoon);
                    break;
                case PlatoonEngagement.Chase:
                    if ((Tick + platoon.Id) % PlatoonChaseInterval == 0)
                        UpkeepChase(platoon);
                    break;
                case PlatoonEngagement.Ordered:
                    if ((Tick + platoon.Id) % PlatoonSearchInterval == 0)
                        UpkeepOrdered(platoon);
                    break;
            }
        }

        if (hqOwners != 0)
            UpdateHqDefense(hqOwners);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The first member (list order) the platoon moves, or -1.</summary>
    private int FirstControlled(Platoon platoon)
    {
        var members = platoon.MembersInternal;
        for (var i = 0; i < members.Count; i++)
        {
            if (Find(members[i].UnitId) is { } unit && UnderPlatoonControl(members[i], unit))
                return i;
        }

        return -1;
    }

    private bool MemberCanHit(Unit member, Unit target) =>
        member.Weapons.Count > 0 && member.Layer == target.Layer && (!target.IsAirborne || CanTargetAir(member)) &&
        InRange(member, target, MaxRangeOf(member));

    private bool AnyMemberCanHit(Platoon platoon, Unit target)
    {
        var members = platoon.MembersInternal;
        for (var i = 0; i < members.Count; i++)
        {
            if (Find(members[i].UnitId) is { } unit && UnderPlatoonControl(members[i], unit) && MemberCanHit(unit, target))
                return true;
        }

        return false;
    }

    private bool AnyMemberCanTargetAir(Platoon platoon)
    {
        foreach (var member in platoon.MembersInternal)
        {
            if (Find(member.UnitId) is { } unit && CanTargetAir(unit))
                return true;
        }

        return false;
    }

    // ---------------------------------------------------------------- idle: looking for a target

    /// <summary>The script's S0/S1 (every 20 ticks): whoever hit a member first, then what the leader sees, then (FollowEnemy) what the others see.</summary>
    private void ThinkIdle(Platoon platoon)
    {
        var attackerId = platoon.AttackerId;
        platoon.AttackerId = 0; // ClearAttacker(-1)
        if (platoon.Order is PlatoonOrder.Enter or PlatoonOrder.AttackPoint || (platoon.Motion == PlatoonMotion.Moving && platoon.Order is PlatoonOrder.Move or PlatoonOrder.AttackMove))
            return; // boarding, shelling the ground, or marching on an order
        var lead = FirstControlled(platoon);
        if (lead < 0)
            return;
        var members = platoon.MembersInternal;
        var leader = Find(members[lead].UnitId)!;
        var filter = EnemyFilter.NoAircraft | (platoon.Has(PlatoonFlags.TargetWalls) ? EnemyFilter.Walls : EnemyFilter.None);

        if (attackerId != 0 && Find(attackerId) is { } attacker && AcceptTarget(platoon, leader, attacker))
        {
            BeginChase(platoon, lead, attacker);
            return;
        }

        if (NearestEnemy(leader, MaxRangeOf(leader) + AcquisitionBonus, filter) is { } seen && AcceptTarget(platoon, leader, seen))
        {
            BeginChase(platoon, lead, seen);
            return;
        }

        if (platoon.MovementMode != PlatoonMovementMode.FollowEnemy)
            return;
        for (var i = lead + 1; i < members.Count; i++)
        {
            if (Find(members[i].UnitId) is not { } member || !UnderPlatoonControl(members[i], member))
                continue;
            if (NearestEnemy(member, MaxRangeOf(member) + AcquisitionBonus, filter) is { } found && AcceptTarget(platoon, leader, found))
            {
                BeginChase(platoon, i, found); // the finder leads
                return;
            }
        }
    }

    /// <summary>Whether the platoon takes up a target: a live, visible enemy of the leader's layer within the leash that it can fight (in range of some member when it holds its position, otherwise one it can march to).</summary>
    private bool AcceptTarget(Platoon platoon, Unit leader, Unit target)
    {
        if (!target.IsAlive || target.Layer != leader.Layer || !AreHostile(platoon.Owner, target.Owner) || target.Stats.Works is WorksKind.Bridge ||
            (target.Stats.Works is WorksKind.Wall && !platoon.Has(PlatoonFlags.TargetWalls)))
            return false;
        if (target.IsAirborne && !AnyMemberCanTargetAir(platoon))
            return false;
        if ((target.Position - leader.Position).LengthSquared > PlatoonLeash * PlatoonLeash || !IsVisibleTo(platoon.Owner, target))
            return false;
        return platoon.MovementMode == PlatoonMovementMode.FollowEnemy ? CanChase(leader, target) : AnyMemberCanHit(platoon, target);
    }

    private void BeginChase(Platoon platoon, int finderIndex, Unit target)
    {
        if (finderIndex > 0)
            platoon.SetLeader(finderIndex);
        platoon.Engagement = PlatoonEngagement.Chase;
        platoon.EngageTargetId = target.Id;
        platoon.Order = PlatoonOrder.None; // an order finished: the script is in its search state again
        UpkeepChase(platoon);
    }

    // ---------------------------------------------------------------- chase

    /// <summary>The script's S4 with an automatic target (every 10 ticks).</summary>
    private void UpkeepChase(Platoon platoon)
    {
        var lead = FirstControlled(platoon);
        if (lead < 0)
            return;
        var members = platoon.MembersInternal;
        var leader = Find(members[lead].UnitId)!;
        var target = Find(platoon.EngageTargetId);
        if (target is not { IsAlive: true } || target.Layer != leader.Layer || !AreHostile(platoon.Owner, target.Owner) || !IsVisibleTo(platoon.Owner, target))
        {
            EndEngagement(platoon, stopIfMoving: true); // killed, or out of sight: the platoon is where the fight left it
            return;
        }

        if ((target.Position - leader.Position).LengthSquared > PlatoonLeash * PlatoonLeash)
        {
            EndEngagement(platoon, stopIfMoving: false); // too far off: give it up, a move under way goes on
            return;
        }

        // The first member with the target in range leads and the platoon stands.
        for (var i = 0; i < members.Count; i++)
        {
            if (Find(members[i].UnitId) is { } member && UnderPlatoonControl(members[i], member) && MemberCanHit(member, target))
            {
                if (i > 0)
                    platoon.SetLeader(i);
                if (platoon.Motion == PlatoonMotion.Moving)
                    StopPlatoon(platoon);
                return;
            }
        }

        if (platoon.MovementMode != PlatoonMovementMode.FollowEnemy)
        {
            EndEngagement(platoon, stopIfMoving: false); // holding its position: nobody can reach it from here
            return;
        }

        // Nobody can reach it yet: march towards it (one search per ten ticks at most).
        var cell = target.Position.Cell;
        var individual = platoon.Kind == PlatoonKind.Air || platoon.Has(PlatoonFlags.FreeUnits);
        var far = System.Math.Max(System.Math.Abs(cell.X - platoon.GoalCell.X), System.Math.Abs(cell.Y - platoon.GoalCell.Y)) > 2 ||
                  (!individual && platoon.Motion != PlatoonMotion.Moving);
        if (far)
            StartPlatoonMove(platoon, cell.X, cell.Y, target.Layer, attackMove: false, ownOrder: false);
    }

    private void EndEngagement(Platoon platoon, bool stopIfMoving)
    {
        platoon.Engagement = PlatoonEngagement.Idle;
        platoon.EngageTargetId = 0;
        if (stopIfMoving && platoon.Motion == PlatoonMotion.Moving)
            StopPlatoon(platoon);
    }

    /// <summary>The script's CallStopMoving: the members halt where they are and step into shape around the leader.</summary>
    private void StopPlatoon(Platoon platoon)
    {
        var members = platoon.MembersInternal;
        for (var i = 0; i < members.Count; i++)
        {
            if (Find(members[i].UnitId) is not { } unit || !UnderPlatoonControl(members[i], unit))
                continue;
            unit.Order = UnitOrder.Idle;
            unit.AttackMoving = false;
            unit.Path.Clear();
            unit.PathIndex = 0;
            TryBreakOffTurn(unit); // an unbegun start is given up (SimWorld.Cells): forming plans a way only for a member off its slot (SimWorld.PlatoonMovement)
        }

        BeginForming(platoon, keepDetached: true);
    }

    // ---------------------------------------------------------------- ordered attack

    /// <summary>
    /// The script's S4 with an ordered target (every 20 ticks): goes on while the target lives and a member still attacks it; then
    /// every member stops, FreeUnits is cleared and the platoon steps back into shape.
    /// </summary>
    private void UpkeepOrdered(Platoon platoon)
    {
        var members = platoon.MembersInternal;
        if (Find(platoon.EngageTargetId) is { IsAlive: true } target)
        {
            for (var i = 0; i < members.Count; i++)
            {
                if (Find(members[i].UnitId) is { Order: UnitOrder.Attack } unit && unit.AttackOrderTargetId == target.Id)
                    return;
                // An aircraft away to rearm comes back to this target (SimWorld.Rearm): the original's platoon keeps attacking while
                // the target lives (units\Platoon.eco S4), and repeats its order to the members every 60 ticks.
                if (Find(members[i].UnitId) is { Order: UnitOrder.Supply } rearming && rearming.Behaviour.ReloadTarget == target.Id)
                    return;
            }
        }

        platoon.Flags &= ~PlatoonFlags.FreeUnits;
        platoon.Order = PlatoonOrder.None;
        platoon.Engagement = PlatoonEngagement.Idle;
        platoon.EngageTargetId = 0;
        for (var i = 0; i < members.Count; i++)
        {
            if ((members[i].Flags & PlatoonMemberFlags.Detached) != 0 || Find(members[i].UnitId) is not { } unit)
                continue;
            if (unit.Order == UnitOrder.Supply && unit.IsAircraft)
                continue; // rearming (SimWorld.Rearm): it finishes that first
            unit.Order = UnitOrder.Idle;
            unit.AttackOrderTargetId = 0;
            unit.AttackMoving = false;
            unit.Path.Clear();
            unit.PathIndex = 0;
            TryBreakOffTurn(unit); // an unbegun start is given up (SimWorld.Cells): forming plans a way only for a member off its slot (SimWorld.PlatoonMovement)
        }

        BeginForming(platoon, keepDetached: true);
    }

    /// <summary>An attack order to every member, given by the platoon itself (Defensive platoons against a threat at the base).</summary>
    private void OrderPlatoonAttack(Platoon platoon, Unit target)
    {
        foreach (var member in platoon.MembersInternal)
        {
            if (Find(member.UnitId) is not { IsAlive: true } unit)
                continue;
            if (IsRearmingOverWorkingPad(unit))
            {
                // Over a working pad it refuses the order (SimWorld.Rearm) and goes on to this attack afterwards.
                unit.Behaviour.ReloadResume = ReloadResume.Attack;
                unit.Behaviour.ReloadTarget = target.Id;
                continue;
            }

            OrderAttack(unit, target);
        }

        platoon.Order = PlatoonOrder.Attack;
        platoon.TargetUnitId = target.Id;
        platoon.TargetCell = default;
        platoon.TargetLayer = 0;
        platoon.Flags |= PlatoonFlags.FreeUnits;
        FreePlatoon(platoon);
        platoon.Engagement = PlatoonEngagement.Ordered;
        platoon.EngageTargetId = target.Id;
    }

    // ---------------------------------------------------------------- hooks from the unit phases

    /// <summary>A member that is not set apart leaves target choice to its platoon (an attack-moving one still fights as it goes).</summary>
    private bool PlatoonDecidesTargets(Unit unit)
    {
        if (unit.AttackMoving || !_platoons.TryGetValue(unit.PlatoonId, out var platoon) || platoon.Motion == PlatoonMotion.None)
            return false;
        foreach (var member in platoon.MembersInternal)
        {
            if (member.UnitId == unit.Id)
                return (member.Flags & PlatoonMemberFlags.Detached) == 0;
        }

        return false;
    }

    /// <summary>The platoon's target for a member's guns (the script's CannonFireToTarget(-1, -1, target)): the target of a chase, if the member may fire at it.</summary>
    private Unit? PlatoonFocus(Unit unit)
    {
        if (!_platoons.TryGetValue(unit.PlatoonId, out var platoon) || platoon.Engagement != PlatoonEngagement.Chase)
            return null;
        if (Find(platoon.EngageTargetId) is not { IsAlive: true } target || target.Layer != unit.Layer || (target.IsAirborne && !CanTargetAir(unit)) ||
            !IsVisibleTo(unit.Owner, target))
            return null;
        foreach (var member in platoon.MembersInternal)
        {
            if (member.UnitId == unit.Id)
                return (member.Flags & PlatoonMemberFlags.Detached) == 0 ? target : null;
        }

        return null;
    }

    /// <summary>A member was hit: the first attacker is remembered for the platoon's next look (the script's GetAttacker).</summary>
    private void NotePlatoonAttacked(Unit unit, int attackerId)
    {
        if (_platoons.TryGetValue(unit.PlatoonId, out var platoon) && platoon.AttackerId == 0)
            platoon.AttackerId = attackerId;
    }

    // ---------------------------------------------------------------- HQDefense

    /// <summary>
    /// Defensive platoons answer threats at the base: every 20 ticks, for each owner with such a platoon, the first of its
    /// buildings (id order) with an enemy within <see cref="HqDefenseRadius"/> cells gives the threat; every Defensive platoon of
    /// the owner that is idle is ordered to attack it (the engine's player tick does this, docs/formats/ECO.md, [M]).
    /// </summary>
    private void UpdateHqDefense(int ownerMask)
    {
        for (var owner = 0; owner < 30; owner++)
        {
            if ((ownerMask & (1 << owner)) == 0 || (Tick + owner) % PlatoonSearchInterval != 0)
                continue;
            Unit? threat = null;
            foreach (var building in _units)
            {
                if (building.Owner != owner || !building.IsStructure || !building.IsAlive || building.Stats.Works != WorksKind.None)
                    continue;
                threat = NearestEnemy(building, Fix.FromInt(HqDefenseRadius), EnemyFilter.NoAircraft);
                if (threat != null)
                    break;
            }

            if (threat == null)
                continue;
            for (var i = 0; i < _platoonOrder.Count; i++)
            {
                var platoon = _platoonOrder[i];
                if (platoon.Owner != owner || !platoon.Has(PlatoonFlags.HqDefense) || platoon.Motion == PlatoonMotion.None ||
                    platoon.Engagement != PlatoonEngagement.Idle || platoon.Order is PlatoonOrder.Enter or PlatoonOrder.AttackPoint ||
                    (platoon.Motion == PlatoonMotion.Moving && platoon.Order is PlatoonOrder.Move or PlatoonOrder.AttackMove))
                    continue;
                var lead = FirstControlled(platoon);
                if (lead >= 0 && CanChase(Find(platoon.MembersInternal[lead].UnitId)!, threat))
                    OrderPlatoonAttack(platoon, threat);
            }
        }
    }
}
