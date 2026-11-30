using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// Platoons of the computer player (issue #10): the roster (<see cref="AiPlatoonRoster"/>) keeps the script's
/// offensive and defensive platoons as simulation platoons, and the waves, the defence and the gathering of the reserve
/// give their orders to whole platoons: one order per platoon, as the original does (the simulation moves a platoon in
/// formation and fights as a group, SimWorld.PlatoonMovement / PlatoonCombat). Units that are in no platoon (no script
/// platoons, units waiting for room, scouts, raiders) are ordered one by one as before. With <see cref="UsePlatoons"/>
/// off, or when the script sizes no platoons, none of this applies and the AI behaves as before the platoons existed.
/// </summary>
public sealed partial class AiPlayer
{
    private readonly AiPlatoonRoster _roster;

    /// <summary>
    /// The AI forms and commands real platoons (default on; off only for before/after comparisons, AI runner
    /// <c>--no-ai-platoons</c>).
    /// </summary>
    public bool UsePlatoons { get; set; } = true;

    private bool RosterOn => UsePlatoons && _roster.Active;

    /// <summary>Platoon orders beyond the decision's budget: a platoon is one order, however many units it holds.</summary>
    private const int PlatoonOrderExtra = 4;

    private int _platoonOrdersLeft;

    /// <summary>Whether the last <see cref="Order"/> or <see cref="OrderPlatoon"/> sent a command: false when it was held back or left no unit to order (both still answer true).</summary>
    private bool _lastOrderIssued;

    /// <summary>
    /// How far from home a platoon may be to count as at home (cells; the rally point and guard spot are a few cells out
    /// along the way to the enemy): only platoons at home are topped up with new units.
    /// </summary>
    private const int HomeRadius = 30;

    private void ThinkPlatoons()
    {
        _platoonOrdersLeft = PlatoonOrderExtra;
        var wanted = UsePlatoons ? _platoons : null;
        if (wanted == null)
        {
            if (_roster.Active)
            {
                _roster.Update(null, _army, _ => false, _ => false, Issue);
                _homeGuard.Clear();
            }

            return;
        }

        var before = _roster.Commands;
        _roster.Plan(wanted, _army, PlatoonCandidate, AtHome, Issue); // the new members go in at the end of the decision (FlushPlatoons)
        Counters.PlatoonCommands += _roster.Commands - before;
        _homeGuard.Clear();
        _roster.CollectGuard(_homeGuard);
    }

    /// <summary>
    /// Puts the units the roster chose at the start of the decision into their platoons, now that the orders of this decision
    /// are given: those orders named the platoons as they were, and units sent on another job meanwhile stay out.
    /// </summary>
    private void FlushPlatoons()
    {
        var before = _roster.Commands;
        _roster.Flush(PlatoonCandidate, AtHome, Issue);
        Counters.PlatoonCommands += _roster.Commands - before;
    }

    /// <summary>A unit the roster may put into a platoon: in the reserve and not badly wounded.</summary>
    private bool PlatoonCandidate(Unit unit) => RoleOf(unit) == Role.Reserve && unit.Hp * 2 >= unit.Stats.MaxHp;

    /// <summary>
    /// The roster in a line (diagnostics): platoons made, members, members set apart by an order of their own, the defensive
    /// ones, army units in no platoon.
    /// </summary>
    public string PlatoonStatus
    {
        get
        {
            if (!RosterOn)
                return "off";
            int platoons = 0, members = 0, detached = 0, defensive = 0, moving = 0;
            foreach (var slot in _roster.Slots)
            {
                if (_roster.PlatoonIn(slot) is not { } platoon)
                    continue;
                platoons++;
                members += platoon.Members.Count;
                detached += platoon.Members.Count(m => (m.Flags & PlatoonMemberFlags.Detached) != 0);
                if (slot.Defensive)
                    defensive += platoon.Members.Count;
                if (platoon.Motion == PlatoonMotion.Moving)
                    moving++;
            }

            return $"home {_home} rally {_rally} guard spot {_guardSpot}; {platoons}/{_roster.Slots.Count} platoons, {members} members ({defensive} defensive, {detached} set apart), {moving} moving, {_army.Count(u => u.PlatoonId == 0)} army units in none";
        }
    }

    private Role RoleOf(int unitId) => _roles.GetValueOrDefault(unitId, Role.Reserve);

    /// <summary>No member is on a wave, defending, retreating or scouting.</summary>
    private bool IsReservePlatoon(Platoon platoon)
    {
        foreach (var member in platoon.Members)
        {
            if (RoleOf(member.UnitId) != Role.Reserve)
                return false;
        }

        return true;
    }

    /// <summary>A reserve platoon that is back near home, the rally point or the guard spot (platoons are filled there).</summary>
    private bool AtHome(Platoon platoon)
    {
        if (!_homeKnown || World.Find(platoon.LeaderId) is not { } leader || !IsReservePlatoon(platoon))
            return false;
        return Distance(leader, _home) <= HomeRadius || (_rallyKnown && (Distance(leader, _rally) <= 15 || Distance(leader, _guardSpot) <= 15));
    }

    /// <summary>
    /// A platoon order: one command however many units, so it draws on the decision's budget while there is any and then on
    /// a small extra allowance.
    /// </summary>
    private bool OrderPlatoon(Command command)
    {
        _lastOrderIssued = false;
        if (_commandsLeft <= 0 && _platoonOrdersLeft <= 0)
            return false;
        if (HoldsForRearming(command))
            return true; // a member is on its way to rearm (AiPlayer.cs): no command spent, decided again later
        if (_commandsLeft > 0)
            _commandsLeft--;
        else
            _platoonOrdersLeft--;
        Counters.Commands++;
        Issue(command);
        _lastOrderIssued = true;
        return true;
    }

    /// <summary>Takes units out of their platoons (an order of their own, or a job away from the platoon), without a command budget.</summary>
    private void Detach(IEnumerable<Unit> units)
    {
        List<int>? ids = null;
        foreach (var unit in units)
        {
            if (unit.PlatoonId != 0)
                (ids ??= []).Add(unit.Id);
        }

        if (ids == null)
            return;
        Counters.Commands++;
        Issue(new RemoveFromPlatoonCommand(Player, ids));
    }

    /// <summary>
    /// Splits <paramref name="units"/> into the platoons that are in it as a whole (members leader first) and the rest: a
    /// platoon of which only some units are named would give those units an order of their own (they would be set apart).
    /// </summary>
    private List<(Platoon Platoon, List<Unit> Members)> SplitPlatoons(IEnumerable<Unit> units, List<Unit> free)
    {
        var whole = new List<(Platoon, List<Unit>)>();
        free.Clear();
        if (!RosterOn)
        {
            free.AddRange(units);
            return whole;
        }

        var list = units as IReadOnlyCollection<Unit> ?? units.ToList();
        var ids = new HashSet<int>(list.Select(u => u.Id));
        var done = new HashSet<int>();
        foreach (var unit in list)
        {
            if (unit.PlatoonId == 0 || World.FindPlatoon(unit.PlatoonId) is not { } platoon || platoon.Owner != Player)
            {
                free.Add(unit);
                continue;
            }

            if (!done.Add(platoon.Id))
                continue;
            if (platoon.Members.All(m => ids.Contains(m.UnitId)))
            {
                var members = new List<Unit>(platoon.Members.Count);
                foreach (var m in platoon.Members)
                {
                    if (World.Find(m.UnitId) is { } member)
                        members.Add(member);
                }

                whole.Add((platoon, members));
            }
            else
            {
                free.AddRange(list.Where(u => u.PlatoonId == platoon.Id));
            }
        }

        whole.Sort((a, b) => a.Item1.Id.CompareTo(b.Item1.Id));
        return whole;
    }

    /// <summary>
    /// The units as groups that must not be split: a platoon with all its members here is one group, any other unit
    /// stands alone. Without platoons every unit is a group of its own. The order of first appearance is kept.
    /// </summary>
    private List<List<Unit>> Groups(List<Unit> units)
    {
        var groups = new List<List<Unit>>(units.Count);
        if (!RosterOn)
        {
            foreach (var unit in units)
                groups.Add([unit]);
            return groups;
        }

        var free = new List<Unit>();
        var wholes = SplitPlatoons(units, free);
        var byPlatoon = wholes.ToDictionary(w => w.Platoon.Id, w => w.Members);
        var seen = new HashSet<int>();
        foreach (var unit in units)
        {
            if (unit.PlatoonId != 0 && byPlatoon.TryGetValue(unit.PlatoonId, out var members))
            {
                if (seen.Add(unit.PlatoonId))
                    groups.Add(members);
            }
            else
            {
                groups.Add([unit]);
            }
        }

        return groups;
    }

    /// <summary>The first groups of <paramref name="units"/> that fit <paramref name="limit"/> units (at least one group).</summary>
    private List<Unit> TakeGroups(List<Unit> units, int limit)
    {
        if (!RosterOn)
            return units.Take(limit).ToList();
        var taken = new List<Unit>();
        foreach (var group in Groups(units))
        {
            if (taken.Count > 0 && taken.Count + group.Count > limit)
                continue;
            taken.AddRange(group);
        }

        return taken;
    }

    /// <summary>The units that can reach <paramref name="target"/>; a platoon of which one unit cannot is left out whole.</summary>
    private List<Unit> FilterReach(List<Unit> units, Unit target)
    {
        if (!RosterOn)
            return units.Where(u => CanReach(u.Stats.Movement, target)).ToList();
        var kept = new List<Unit>(units.Count);
        foreach (var group in Groups(units))
        {
            if (group.All(u => CanReach(u.Stats.Movement, target)))
                kept.AddRange(group);
        }

        return kept;
    }

    /// <summary>The units plus the other members of their platoons that are alive and ours (a platoon goes as a whole).</summary>
    private List<Unit> WithPlatoonMates(List<Unit> units)
    {
        if (!RosterOn)
            return units;
        var ids = new HashSet<int>(units.Select(u => u.Id));
        var all = new List<Unit>(units);
        foreach (var unit in units.ToList())
        {
            if (unit.PlatoonId == 0 || World.FindPlatoon(unit.PlatoonId) is not { } platoon)
                continue;
            foreach (var m in platoon.Members)
            {
                if (ids.Add(m.UnitId) && World.Find(m.UnitId) is { IsAlive: true } mate && mate.Owner == Player)
                    all.Add(mate);
            }
        }

        return all;
    }

    /// <summary>The units plus the members of their platoons that are in <paramref name="pool"/> (a platoon goes as a whole where it can).</summary>
    private List<Unit> WithPlatoonMatesIn(List<Unit> units, List<Unit> pool)
    {
        if (!RosterOn)
            return units;
        var platoons = new HashSet<int>(units.Where(u => u.PlatoonId != 0).Select(u => u.PlatoonId));
        if (platoons.Count == 0)
            return units;
        var ids = new HashSet<int>(units.Select(u => u.Id));
        var all = new List<Unit>(units);
        foreach (var unit in pool)
        {
            if (platoons.Contains(unit.PlatoonId) && ids.Add(unit.Id))
                all.Add(unit);
        }

        return all;
    }

    private static readonly (int Dx, int Dy)[] SpotOffsets = [(0, 0), (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, -1), (1, -1), (-1, 1)];

    /// <summary>Distance between the places of platoons sent to the same point (a platoon's rows reach some cells out).</summary>
    private const int SpotSpacing = 6;

    /// <summary>
    /// The place of the <paramref name="index"/>-th platoon sent to <paramref name="cell"/>: platoons given the same goal would
    /// stand in each other's places, so they go to a ring of spots around it, on ground the home region reaches.
    /// </summary>
    private (int X, int Y) PlatoonSpot((int X, int Y) cell, int index)
    {
        if (index <= 0)
            return cell;
        var (dx, dy) = SpotOffsets[index % SpotOffsets.Length];
        var ring = 1 + index / SpotOffsets.Length;
        var x = Math.Clamp(cell.X + dx * SpotSpacing * ring, 0, World.Nav.Width - 1);
        var y = Math.Clamp(cell.Y + dy * SpotSpacing * ring, 0, World.Nav.Height - 1);
        return _map.NearestInRegion(MovementClass.Ground, _homeRegion, x, y, 4) ?? cell;
    }

    /// <summary>
    /// Moves (or attack-moves) the units to a point: each platoon that is in the group as a whole gets an order of its own, to
    /// a spot of its own, and the other units one together. The first order draws on the decision's budget, the others on the
    /// budget or the platoon allowance. Returns whether any command was sent: false when there is no budget left, and also when
    /// every order was held back for a rearming member (<see cref="HoldsForRearming"/>) or left no unit to order, so a caller
    /// that notes the move as given (a wave, a retreat) tries again at its next think instead. With <paramref name="ordered"/> the ids
    /// of the units an order went out for are added to it (a platoon held back, or an aircraft left out, is not among them).
    /// </summary>
    private bool OrderMove(IEnumerable<Unit> units, (int X, int Y) cell, bool attackMove, List<int>? ordered = null)
    {
        var free = new List<Unit>();
        var wholes = SplitPlatoons(units, free);
        var first = true;
        var issued = false;
        bool Give(List<int> ids, (int X, int Y) goal, bool platoon)
        {
            Command command = attackMove ? new AttackMoveCommand(Player, ids, goal.X, goal.Y) : new MoveCommand(Player, ids, goal.X, goal.Y);
            var done = first ? Order(command, platoon) : platoon ? OrderPlatoon(command) : OrderLoose(command);
            if (_lastOrderIssued)
            {
                issued = true;
                if (platoon)
                    Counters.PlatoonOrders++; // not for an order held back for a rearming member
                if (ordered != null)
                {
                    foreach (var id in ids)
                    {
                        // A loose order leaves the aircraft on their way to rearm out (WithoutRearming); a platoon's, the members served over a
                        // working pad (the simulation skips them). HoldsForRearming already holds such a platoon order back, so the second
                        // test is only a guard.
                        if (platoon ? !IsServedOverWorkingPad(id) : !KeepsToItsPad(id))
                            ordered.Add(id);
                    }
                }
            }

            first = false;
            return done;
        }

        var index = 0;
        foreach (var (platoon, members) in wholes)
        {
            if (!Give(members.Select(u => u.Id).ToList(), PlatoonSpot(cell, index), platoon: true) && index == 0)
                return false;
            index++;
        }

        if (free.Count > 0 && !Give(free.Select(u => u.Id).ToList(), cell, platoon: false) && wholes.Count == 0)
            return false;
        return issued;
    }

    /// <summary>
    /// A loose units' order past the first: on the decision's budget, else on the platoon allowance, and then too without the
    /// aircraft on their way to rearm (<see cref="WithoutRearming"/>), as <see cref="Order"/> leaves them out.
    /// </summary>
    private bool OrderLoose(Command command)
    {
        if (Order(command))
            return true;
        return WithoutRearming(command) is not { } kept || OrderPlatoon(kept); // nobody left to order: nothing sent, nothing lacking
    }

    /// <summary>
    /// Fight order for the platoons of a group against <paramref name="target"/>: one order per platoon. A platoon with a
    /// member in reach attacks the target; one that is far away attack-moves to it and fights what it meets on the way
    /// (a platoon in the "pursue" mode looks for targets itself). Orders are given only when something changes.
    /// </summary>
    private void EngagePlatoon(Platoon platoon, List<Unit> members, Unit target, List<Unit> enemies)
    {
        var ids = members.Select(u => u.Id).ToList();
        var leader = members[0];
        var inReach = members.Any(u => (!target.IsAirborne || u.Weapons.Any(w => w.Stats.CanTargetAir)) &&
                                       Math.Sqrt(AiMap.DistanceSquared(u.Position.Cell, target.Position.Cell)) <= World.MaxRangeOf(u).ToFloat() + 3);
        var ordered = platoon.Order == PlatoonOrder.Attack && platoon.Engagement == PlatoonEngagement.Ordered;
        if (inReach || target.Layer == SimWorld.UndergroundLayer)
        {
            if (!(ordered && platoon.TargetUnitId == target.Id))
                OrderPlatoon(new AttackCommand(Player, ids, target.Id));
            return;
        }

        // Busy with another visible enemy nearby: keeps fighting it.
        if (ordered && enemies.Any(e => e.Id == platoon.TargetUnitId && AiMap.Distance(e.Position.Cell, leader.Position.Cell) <= World.MaxRangeOf(leader).ToFloat() + 3))
            return;
        var (x, y) = target.Position.Cell;
        if (platoon.Order == PlatoonOrder.AttackMove && AiMap.Distance(platoon.TargetCell, (x, y)) <= 4)
            return;
        OrderPlatoon(new AttackMoveCommand(Player, ids, x, y));
    }

    /// <summary>Idle reserve platoons go back to the rally point (offensive) or the guard spot (defensive), each to a spot of its own.</summary>
    private void GatherPlatoons()
    {
        foreach (var slot in _roster.Slots)
        {
            if (_roster.PlatoonIn(slot) is not { } platoon)
                continue;
            // The spot belongs to the slot (not to the platoons there are just now), so it does not move when others come and go.
            var goal = PlatoonSpot(slot.Defensive ? _guardSpot : _rally, slot.Index);
            if (!IsReservePlatoon(platoon))
            {
                slot.Gathered = false; // out on a job: it comes back to its spot afterwards
                continue;
            }

            if (platoon.Motion == PlatoonMotion.Moving || platoon.Engagement != PlatoonEngagement.Idle ||
                World.Find(platoon.LeaderId) is not { } leader || leader.Order != UnitOrder.Idle || leader.IsMoving)
                continue;
            // Members set apart by orders of their own are collected by an order to the whole platoon.
            var apart = platoon.Members.Any(m => (m.Flags & PlatoonMemberFlags.Detached) != 0);
            if (Distance(leader, goal) <= 3 || (slot.Gathered && Distance(leader, _home) <= HomeRadius))
            {
                // At its spot, or at home where it was put: it stays when the rally point moves (platoons crossing the base
                // to new spots met head on in its lanes).
                slot.Gathered = true;
                if (!apart)
                    continue;
                goal = leader.Position.Cell;
            }

            if (platoon.Order == PlatoonOrder.Move && platoon.TargetCell == goal && platoon.Motion != PlatoonMotion.None)
                continue; // on its way (or arrived and settling into its places)
            if (!OrderPlatoon(new MoveCommand(Player, platoon.Members.Select(m => m.UnitId).ToList(), goal.X, goal.Y)))
                return;
            if (!_lastOrderIssued)
                continue; // held back for a member on its way to rearm: not sent, so not gathered either
            slot.Gathered = true;
            Counters.PlatoonOrders++;
        }
    }

    /// <summary>Wounded reserve units leave their platoon (it goes on without them and is made up from new units).</summary>
    private void DetachWounded()
    {
        if (!RosterOn)
            return;
        Detach(_army.Where(u => u.PlatoonId != 0 && RoleOf(u) == Role.Reserve && u.Hp * 2 < u.Stats.MaxHp));
    }

    /// <summary>Defensive platoons that go out with an attack (rush, all-out) stop answering threats at the base for now.</summary>
    private void ReleaseGuard(List<Unit> units)
    {
        if (!RosterOn)
            return;
        foreach (var (platoon, _) in SplitPlatoons(units, []))
        {
            if (platoon.Has(PlatoonFlags.HqDefense))
            {
                Counters.Commands++;
                Issue(new SetPlatoonTypeCommand(Player, platoon.Id, false));
            }
        }
    }
}
