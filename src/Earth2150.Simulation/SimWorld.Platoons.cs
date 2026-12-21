using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Platoons (issue #10): groups of combat units with a leader and a layout. This part holds the model and the commands
/// that form, change and dissolve platoons, the rules for who may join, and the bookkeeping when a member leaves or is
/// destroyed. Orders that name every member of a platoon are noted on it and carried out as a group (SimWorld.PlatoonMovement,
/// SimWorld.PlatoonCombat); orders that name only some members act on those units alone. The rules follow the original engine
/// (docs/formats/ECO.md, "Platoons in the engine").
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Banners (PLATOON_{ED,UCS,LC}1-5) a race has; a new platoon takes the least used.</summary>
    public const int PlatoonBanners = 5;

    /// <summary>
    /// The platoons by id, for lookups only (a sorted dictionary allocates on every lookup, and members are looked up every
    /// tick); anything that goes through them all uses <see cref="_platoonOrder"/>, which is in id order on every peer.
    /// </summary>
    private readonly Dictionary<int, Platoon> _platoons = new();
    /// <summary>Own counter, so forming platoons never shifts the ids of units made afterwards.</summary>
    private int _nextPlatoonId = 1;
    private readonly HashSet<int> _platoonSeen = [];
    private readonly Dictionary<int, int> _platoonHits = new();
    private readonly List<Unit> _platoonScratch = [];
    private readonly List<(int Id, int Banner, int Number)> _platoonEmptied = [];
    private readonly List<Platoon> _platoonQueued = [];
    private readonly int[] _bannerUse = new int[PlatoonBanners + 1];

    /// <summary>All platoons, in id order. Per-frame code indexes it (a foreach over the interface allocates its enumerator).</summary>
    public IReadOnlyList<Platoon> Platoons => _platoonOrder;

    public Platoon? FindPlatoon(int id) => _platoons.TryGetValue(id, out var platoon) ? platoon : null;

    /// <summary>The platoon a unit belongs to, or null.</summary>
    public Platoon? PlatoonOf(int unitId) => Find(unitId) is { PlatoonId: not 0 } unit ? FindPlatoon(unit.PlatoonId) : null;

    /// <summary>
    /// Whether a unit may be in a platoon: a living combat unit that moves (not a building, a wall or bridge piece, a
    /// transporter between worlds, or a unit without weapons such as builders, harvesters, repair and supply units).
    /// </summary>
    public bool CanJoinPlatoon(Unit unit) =>
        unit.IsAlive && !unit.IsStructure && unit.Stats.Weapons.Count > 0 && unit.Speed > Fix.Zero && unit.Stats.Works == WorksKind.None &&
        unit.Stats.TransportCapacity == 0 && (_transporters.Count == 0 || !IsTransporterUnit(unit.Id));

    public static PlatoonKind PlatoonKindOf(Unit unit) => unit.Stats.Movement switch
    {
        MovementClass.Air => PlatoonKind.Air,
        MovementClass.Naval => PlatoonKind.Naval,
        _ => PlatoonKind.Ground,
    };

    // ---------------------------------------------------------------- commands

    /// <summary>
    /// Every platoon command is total: input from other peers (null lists, unknown ids, enum values nobody defined) is
    /// ignored without an event, as the original ignores what does not fit.
    /// </summary>
    private void ApplyPlatoons(Command command)
    {
        switch (command)
        {
            case CreatePlatoonCommand create:
                CreatePlatoon(create.Player, create.UnitIds);
                break;

            case AddToPlatoonCommand add when OwnPlatoon(add.Player, add.PlatoonId) is { } platoon:
                AddToPlatoon(platoon, add.UnitIds);
                break;

            case RemoveFromPlatoonCommand remove when remove.UnitIds != null:
                foreach (var id in remove.UnitIds)
                {
                    if (Find(id) is { PlatoonId: not 0 } unit && unit.Owner == remove.Player)
                        LeavePlatoon(unit, died: false, silent: false);
                }

                break;

            case DisposePlatoonCommand dispose when OwnPlatoon(dispose.Player, dispose.PlatoonId) is { } platoon:
                foreach (var member in platoon.MembersInternal)
                {
                    if (Find(member.UnitId) is { } unit)
                        unit.PlatoonId = 0;
                }

                platoon.MembersInternal.Clear();
                _platoons.Remove(platoon.Id);
                RebuildPlatoonOrder();
                _events.Add(new PlatoonDisbanded(Tick, platoon.Id, platoon.Owner, Emptied: false, platoon.Banner, platoon.Number));
                break;

            case SetPlatoonFormationCommand form when OwnPlatoon(form.Player, form.PlatoonId) is { } platoon:
                if (form.Formation is PlatoonFormation.Line or PlatoonFormation.Square or PlatoonFormation.Columns4)
                {
                    platoon.Form(form.Formation);
                    platoon.Flags &= ~PlatoonFlags.FreeUnits;
                    if (platoon.Motion is PlatoonMotion.Holding or PlatoonMotion.Forming)
                        BeginForming(platoon); // at rest the members step into the new shape around the leader
                }

                break;

            case RotatePlatoonCommand rotate when OwnPlatoon(rotate.Player, rotate.PlatoonId) is { } platoon:
                platoon.Turn(rotate.Angle);
                platoon.Flags &= ~PlatoonFlags.FreeUnits;
                if (platoon.Motion is PlatoonMotion.Holding or PlatoonMotion.Forming)
                    BeginForming(platoon);
                break;

            case SetPlatoonTypeCommand type when OwnPlatoon(type.Player, type.PlatoonId) is { } platoon:
                platoon.Flags = type.Defensive ? platoon.Flags | PlatoonFlags.HqDefense : platoon.Flags & ~PlatoonFlags.HqDefense;
                break;

            case SetPlatoonMovementModeCommand mode when OwnPlatoon(mode.Player, mode.PlatoonId) is { } platoon:
                if (mode.Mode is PlatoonMovementMode.FollowEnemy or PlatoonMovementMode.HoldPosition)
                    platoon.MovementMode = mode.Mode;
                break;

            case SetPlatoonWallsCommand walls when OwnPlatoon(walls.Player, walls.PlatoonId) is { } platoon:
                platoon.Flags = walls.On ? platoon.Flags | PlatoonFlags.TargetWalls : platoon.Flags & ~PlatoonFlags.TargetWalls;
                break;

            case SetPlatoonLightsCommand lights when OwnPlatoon(lights.Player, lights.PlatoonId) is { } platoon:
                if (lights.Lights is PlatoonLights.Auto or PlatoonLights.On or PlatoonLights.Off)
                {
                    platoon.Lights = lights.Lights;
                    SetMembersLights(platoon);
                }

                break;
        }
    }

    private Platoon? OwnPlatoon(int player, int platoonId) =>
        _platoons.TryGetValue(platoonId, out var platoon) && platoon.Owner == player ? platoon : null;

    /// <summary>The platoon script passes its lights mode to every member (units\Platoon.eco: SetLightsMode(-1, mode), -1 for all).</summary>
    private void SetMembersLights(Platoon platoon)
    {
        foreach (var member in platoon.MembersInternal)
        {
            if (Find(member.UnitId) is { } unit && HasLights(unit))
                unit.Behaviour.Lights = platoon.Lights;
        }
    }

    private void CreatePlatoon(int player, IReadOnlyList<int>? ids)
    {
        if (ids == null)
            return;
        // The first valid id leads (command order, not id order) and sets the kind; other kinds are left out.
        _platoonSeen.Clear();
        _platoonScratch.Clear();
        var kind = PlatoonKind.Ground;
        foreach (var id in ids)
        {
            if (!_platoonSeen.Add(id) || Find(id) is not { } unit || unit.Owner != player || !CanJoinPlatoon(unit))
                continue;
            if (_platoonScratch.Count == 0)
                kind = PlatoonKindOf(unit);
            else if (PlatoonKindOf(unit) != kind)
                continue;
            _platoonScratch.Add(unit);
        }

        if (_platoonScratch.Count == 0)
            return;

        // Lights: a new platoon starts on auto and leaves its members' own lights alone. The original's units\Platoon.eco calls
        // SetLightsMode(-1, mode) only in its SetLights command (slot 44) and in AddUnitToPlatoon (slot 48), not on creation.

        // Units taken over from other platoons; a platoon that is left empty is merged into the new one, which then keeps
        // its banner and number (the lowest id first).
        _platoonEmptied.Clear();
        foreach (var unit in _platoonScratch)
        {
            if (unit.PlatoonId == 0)
                continue;
            if (FindPlatoon(unit.PlatoonId) is { MembersInternal.Count: 1 } old)
                _platoonEmptied.Add((old.Id, old.Banner, old.Number));
            LeavePlatoon(unit, died: false, silent: true);
        }

        var platoon = new Platoon { Id = _nextPlatoonId++, Owner = player, Kind = kind };
        if (_platoonEmptied.Count > 0)
        {
            var first = _platoonEmptied[0];
            foreach (var emptied in _platoonEmptied)
            {
                if (emptied.Id < first.Id)
                    first = emptied;
            }

            (platoon.Banner, platoon.Number) = (first.Banner, first.Number);
        }
        else
        {
            (platoon.Banner, platoon.Number) = NextBannerAndNumber(player);
        }

        var leaderCell = _platoonScratch[0].Position.Cell;
        foreach (var unit in _platoonScratch)
        {
            var cell = unit.Position.Cell;
            platoon.MembersInternal.Add(new PlatoonMember(unit.Id, cell.X - leaderCell.X, cell.Y - leaderCell.Y, PlatoonMemberFlags.Placed));
            unit.PlatoonId = platoon.Id;
        }

        // At rest, in the shape it was made in, around where the leader stands.
        platoon.Motion = PlatoonMotion.Holding;
        platoon.GoalCell = platoon.ChunkStart = platoon.ChunkEnd = leaderCell;
        platoon.GoalLayer = _platoonScratch[0].Layer;
        _platoons.Add(platoon.Id, platoon);
        RebuildPlatoonOrder();
        _events.Add(new PlatoonCreated(Tick, platoon.Id, player, kind, platoon.Banner, platoon.Number));
    }

    private void AddToPlatoon(Platoon platoon, IReadOnlyList<int>? ids)
    {
        if (ids == null || platoon.MembersInternal.Count == 0 || Find(platoon.LeaderId) is not { } leader)
            return;
        _platoonSeen.Clear();
        var leaderCell = leader.Position.Cell;
        var added = false;
        foreach (var id in ids)
        {
            if (!_platoonSeen.Add(id) || Find(id) is not { } unit || unit.Owner != platoon.Owner || unit.PlatoonId == platoon.Id ||
                !CanJoinPlatoon(unit) || PlatoonKindOf(unit) != platoon.Kind)
                continue;
            if (unit.PlatoonId != 0)
                LeavePlatoon(unit, died: false, silent: true);
            var cell = unit.Position.Cell;
            platoon.MembersInternal.Add(new PlatoonMember(unit.Id, cell.X - leaderCell.X, cell.Y - leaderCell.Y));
            unit.PlatoonId = platoon.Id;
            added = true;
        }

        // The platoon script's AddUnitToPlatoon command (units\Platoon.eco, slot 48) also calls SetLightsMode(-1, mode), -1 for
        // every member: when a unit is added, every member takes the platoon's lights mode again, as with the button.
        if (added)
            SetMembersLights(platoon);
    }

    /// <summary>The least used banner of the owner's platoons (the lowest on a tie) and the lowest free number within it.</summary>
    private (int Banner, int Number) NextBannerAndNumber(int owner)
    {
        Array.Clear(_bannerUse);
        foreach (var platoon in _platoonOrder)
        {
            if (platoon.Owner == owner && platoon.Banner is >= 1 and <= PlatoonBanners)
                _bannerUse[platoon.Banner]++;
        }

        var banner = 1;
        for (var b = 2; b <= PlatoonBanners; b++)
        {
            if (_bannerUse[b] < _bannerUse[banner])
                banner = b;
        }

        var number = 1;
        while (NumberTaken(owner, banner, number))
            number++;
        return (banner, number);
    }

    private bool NumberTaken(int owner, int banner, int number)
    {
        foreach (var platoon in _platoonOrder)
        {
            if (platoon.Owner == owner && platoon.Banner == banner && platoon.Number == number)
                return true;
        }

        return false;
    }

    // ---------------------------------------------------------------- members leaving

    /// <summary>
    /// Takes a unit out of its platoon (it died, was removed, or was taken out by its owner). A leader that goes is replaced by
    /// the next member with the layout kept (original <c>0x4C25A0</c>); the last one leaving ends the platoon.
    /// </summary>
    private void LeavePlatoon(Unit unit, bool died, bool silent)
    {
        var id = unit.PlatoonId;
        unit.PlatoonId = 0;
        if (id == 0 || !_platoons.TryGetValue(id, out var platoon))
            return;
        var members = platoon.MembersInternal;
        var index = -1;
        for (var i = 0; i < members.Count; i++)
        {
            if (members[i].UnitId == unit.Id)
            {
                index = i;
                break;
            }
        }

        if (index < 0)
            return;
        if (members.Count == 1)
        {
            members.Clear();
            _platoons.Remove(id);
            RebuildPlatoonOrder();
            if (!silent)
                _events.Add(died
                    ? new PlatoonLost(Tick, id, platoon.Owner, platoon.Banner, platoon.Number, unit.Id, unit.Position, unit.Layer)
                    : new PlatoonDisbanded(Tick, id, platoon.Owner, Emptied: true, platoon.Banner, platoon.Number));
            return;
        }

        if (index == 0)
        {
            platoon.SetLeader(1);
            index = 1;
        }

        members.RemoveAt(index);
    }

    // ---------------------------------------------------------------- orders to a whole platoon

    /// <summary>
    /// Notes an order that names every member of a platoon on the platoon (the original issues its orders to the platoon):
    /// move and stop clear FreeUnits (aircraft platoons end with it set), attack and enter set it. Orders that name only some
    /// members act on those units alone and are set apart (<see cref="PlatoonMemberFlags.Detached"/>): they obey it until the
    /// platoon gets its next order as a whole. The platoons that got the order as a whole are left in
    /// <c>_orderedPlatoons</c> for the cases of <c>Apply</c>, which move them in formation (SimWorld.PlatoonMovement).
    /// </summary>
    private void NotePlatoonOrder(Command command)
    {
        _orderedPlatoons.Clear();
        if (_platoons.Count == 0)
            return;
        IReadOnlyList<int>? ids;
        PlatoonOrder order;
        (int X, int Y) cell = default;
        var layer = 0;
        var targetId = 0;
        var detach = false;
        switch (command)
        {
            case MoveCommand move:
                (ids, order, cell, layer) = (move.UnitIds, PlatoonOrder.Move, (move.TargetX, move.TargetY), move.TargetLayer);
                break;
            case AttackMoveCommand attackMove:
                (ids, order, cell, layer) = (attackMove.UnitIds, PlatoonOrder.AttackMove, (attackMove.TargetX, attackMove.TargetY), attackMove.TargetLayer);
                break;
            case AttackCommand attack when Find(attack.TargetUnitId) is { IsAlive: true }:
                (ids, order, targetId) = (attack.UnitIds, PlatoonOrder.Attack, attack.TargetUnitId);
                break;
            case StopCommand stop:
                (ids, order) = (stop.UnitIds, PlatoonOrder.None);
                break;
            case TravelCommand travel:
                (ids, order) = (travel.UnitIds, PlatoonOrder.Enter);
                break;
            case FireAtPointCommand fire:
                (ids, order, cell, layer) = (fire.UnitIds, PlatoonOrder.AttackPoint, (fire.TargetX, fire.TargetY), fire.TargetLayer);
                break;
            // The unit scripts' orders of their own (SimWorld.Behaviour): the units follow them, not their platoon.
            case HoldPositionCommand hold:
                (ids, order, detach) = (hold.UnitIds, PlatoonOrder.None, true);
                break;
            case PatrolCommand patrol:
                (ids, order, detach) = (patrol.UnitIds, PlatoonOrder.None, true);
                break;
            case EscortCommand escort:
                (ids, order, detach) = (escort.UnitIds, PlatoonOrder.None, true);
                break;
            case RetreatCommand retreat:
                (ids, order, detach) = (retreat.UnitIds, PlatoonOrder.None, true);
                break;
            case LandCommand land: // not a platoon order (units\Platoon.eco has no Land): the aircraft land on their own
                (ids, order, detach) = (land.UnitIds, PlatoonOrder.None, true);
                break;
            default:
                return;
        }

        if (ids == null)
            return;
        _platoonSeen.Clear();
        _platoonHits.Clear();
        foreach (var id in ids)
        {
            if (_platoonSeen.Add(id) && Find(id) is { PlatoonId: not 0 } unit && unit.Owner == command.Player)
                _platoonHits[unit.PlatoonId] = _platoonHits.GetValueOrDefault(unit.PlatoonId) + 1;
        }

        var partial = false;
        foreach (var (platoonId, hits) in _platoonHits)
        {
            if (!_platoons.TryGetValue(platoonId, out var platoon) || hits != platoon.MembersInternal.Count)
            {
                partial = true;
                continue;
            }

            if (!_startingQueued)
                platoon.QueueInternal.Clear(); // a new order to every member replaces the platoon's list, as it does the units' lists
            if (detach)
            {
                partial = true;
                continue;
            }

            var renewed = platoon.Motion == PlatoonMotion.Moving && platoon.Order == order && platoon.TargetCell == cell && platoon.TargetLayer == layer;
            platoon.Order = order;
            platoon.TargetCell = cell;
            platoon.TargetLayer = layer;
            platoon.TargetUnitId = targetId;
            var free = order is PlatoonOrder.Attack or PlatoonOrder.Enter or PlatoonOrder.AttackPoint || (order is PlatoonOrder.Move or PlatoonOrder.None && platoon.Kind == PlatoonKind.Air);
            platoon.Flags = free ? platoon.Flags | PlatoonFlags.FreeUnits : platoon.Flags & ~PlatoonFlags.FreeUnits;
            _orderedPlatoons.Add((platoon, renewed));
            platoon.Engagement = order == PlatoonOrder.Attack ? PlatoonEngagement.Ordered : PlatoonEngagement.Idle;
            platoon.EngageTargetId = targetId;
            if (order is PlatoonOrder.Attack or PlatoonOrder.Enter or PlatoonOrder.AttackPoint)
                FreePlatoon(platoon);
        }

        if (!partial)
            return;
        // Units named without the rest of their platoon take the order for themselves and are left alone by the platoon.
        _platoonSeen.Clear();
        foreach (var id in ids)
        {
            if (!_platoonSeen.Add(id) || Find(id) is not { PlatoonId: not 0 } unit || unit.Owner != command.Player || !_platoons.TryGetValue(unit.PlatoonId, out var platoon) ||
                IsOrderedPlatoon(platoon) || WouldRefuseOrder(unit, command)) // a member that refuses the order stays with its platoon (SimWorld.Rearm)
                continue;
            DetachMember(platoon, id);
        }
    }

    /// <summary>Sets a member apart: it has an order of its own, and the platoon leaves it alone until the next order to the whole platoon.</summary>
    private static void DetachMember(Platoon platoon, int unitId)
    {
        var members = platoon.MembersInternal;
        for (var i = 0; i < members.Count; i++)
        {
            if (members[i].UnitId == unitId)
                members[i] = members[i] with { Flags = (members[i].Flags & ~StateFlags) | PlatoonMemberFlags.Detached };
        }
    }

    private bool IsOrderedPlatoon(Platoon platoon)
    {
        foreach (var (ordered, _) in _orderedPlatoons)
        {
            if (ordered == platoon)
                return true;
        }

        return false;
    }

    // ---------------------------------------------------------------- orders in the platoon's list

    /// <summary>
    /// Shift orders (move, attack-move, attack, fire at a point) that name every member of a platoon go into the platoon's
    /// own list instead of a copy in each member's list: started one unit at a time they would name only some members and
    /// set them all apart. The original gives its orders to the platoon object (docs/formats/ECO.md, HQDefense, 0x4C2820);
    /// how it lists Shift orders was not read from the executable. The members of those platoons are taken out of
    /// <paramref name="units"/>; the rest get their copies as before.
    /// </summary>
    private void QueuePlatoonOrders(Command command, List<Unit> units)
    {
        if (command is not (MoveCommand or AttackMoveCommand or AttackCommand or FireAtPointCommand))
            return;
        _platoonHits.Clear();
        foreach (var unit in units)
        {
            if (unit.PlatoonId != 0)
                _platoonHits[unit.PlatoonId] = _platoonHits.GetValueOrDefault(unit.PlatoonId) + 1;
        }

        // In id order of the units, which every peer has the same.
        _platoonQueued.Clear();
        foreach (var unit in units)
        {
            if (unit.PlatoonId != 0 && _platoons.TryGetValue(unit.PlatoonId, out var platoon) && _platoonHits[unit.PlatoonId] == platoon.MembersInternal.Count &&
                !_platoonQueued.Contains(platoon))
                _platoonQueued.Add(platoon);
        }

        if (_platoonQueued.Count == 0)
            return;
        for (var i = units.Count - 1; i >= 0; i--)
        {
            if (units[i].PlatoonId != 0 && _platoonQueued.Contains(_platoons[units[i].PlatoonId]))
                units.RemoveAt(i);
        }

        foreach (var platoon in _platoonQueued)
        {
            platoon.QueueInternal.Add(WithUnits(command, MemberIds(platoon)));
            if (platoon.QueueInternal.Count == 1 && FreeForNextPlatoonOrder(platoon))
                StartNextPlatoonOrder(platoon);
        }
    }

    private static List<int> MemberIds(Platoon platoon)
    {
        var ids = new List<int>(platoon.MembersInternal.Count);
        foreach (var member in platoon.MembersInternal)
            ids.Add(member.UnitId);
        return ids;
    }

    private static Command WithUnits(Command command, IReadOnlyList<int> ids) => command switch
    {
        MoveCommand c => c with { UnitIds = ids, Queue = OrderQueue.Now },
        AttackMoveCommand c => c with { UnitIds = ids, Queue = OrderQueue.Now },
        AttackCommand c => c with { UnitIds = ids, Queue = OrderQueue.Now },
        FireAtPointCommand c => c with { UnitIds = ids, Queue = OrderQueue.Now },
        _ => command,
    };

    /// <summary>
    /// Whether a platoon is done with its order (the platoon script's NextCommand): not marching, not attacking what it was
    /// ordered to, and every member under its command done with its own part (see <see cref="FreeForNextOrder"/>: a member
    /// still walking to its place, after a march or a new layout, is busy, as a loose unit walking is).
    /// </summary>
    private bool FreeForNextPlatoonOrder(Platoon platoon)
    {
        if (platoon.Motion == PlatoonMotion.Moving || platoon.Engagement == PlatoonEngagement.Ordered)
            return false;
        foreach (var member in platoon.MembersInternal)
        {
            if ((member.Flags & PlatoonMemberFlags.Detached) == 0 && Find(member.UnitId) is { IsAlive: true } unit && !FreeForNextOrder(unit))
                return false;
        }

        return true;
    }

    /// <summary>Starts the next order of the platoon's list as an order to every member it has now.</summary>
    private void StartNextPlatoonOrder(Platoon platoon)
    {
        var next = platoon.QueueInternal[0];
        platoon.QueueInternal.RemoveAt(0);
        var outer = _startingQueued;
        _startingQueued = true;
        try
        {
            Apply(WithUnits(next, MemberIds(platoon)));
        }
        finally
        {
            _startingQueued = outer;
        }
    }

    /// <summary>Starts the next listed order of every platoon that is done with the one before (once per tick, before the platoons move).</summary>
    private void StartNextPlatoonOrders()
    {
        for (var i = 0; i < _platoonOrder.Count; i++)
        {
            var platoon = _platoonOrder[i];
            if (platoon.QueueInternal.Count > 0 && FreeForNextPlatoonOrder(platoon))
                StartNextPlatoonOrder(platoon);
        }
    }

    // ---------------------------------------------------------------- snapshot

    /// <summary>
    /// Restores the platoons of a snapshot onto the restored units. A snapshot can come from anywhere, so every member is
    /// checked (alive, same owner, in no other platoon), offsets are cut to a sane range and re-centred on the leader, and a
    /// platoon without members is dropped.
    /// </summary>
    private void RestorePlatoons(WorldSnapshot snapshot)
    {
        const PlatoonFlags allFlags = PlatoonFlags.OutOnAttack | PlatoonFlags.FreeUnits | PlatoonFlags.KeepFormation | PlatoonFlags.HqDefense |
                                      PlatoonFlags.TargetWalls;
        const PlatoonMemberFlags allMemberFlags = PlatoonMemberFlags.Arrived | PlatoonMemberFlags.PathValid | PlatoonMemberFlags.Blocked |
                                                  PlatoonMemberFlags.OnPlatoonPath | PlatoonMemberFlags.Placed | PlatoonMemberFlags.Detached;
        const PlatoonMoveFlags allMoveFlags = PlatoonMoveFlags.FinalChunk | PlatoonMoveFlags.Individual;
        int Cell(int value, int size) => System.Math.Clamp(value, -Platoon.MaxOffset, size - 1 + Platoon.MaxOffset);
        var maxId = 0;
        foreach (var saved in snapshot.Platoons ?? [])
        {
            if (saved?.Members == null || saved.Id <= 0 || _platoons.ContainsKey(saved.Id))
                continue;
            var platoon = new Platoon { Id = saved.Id, Owner = saved.Owner };
            foreach (var entry in saved.Members)
            {
                if (entry is not [var id, var dx, var dy, var flags] || Find(id) is not { IsAlive: true } unit || unit.Owner != saved.Owner ||
                    unit.PlatoonId != 0)
                    continue;
                platoon.MembersInternal.Add(new PlatoonMember(id, System.Math.Clamp(dx, -Platoon.MaxOffset, Platoon.MaxOffset),
                    System.Math.Clamp(dy, -Platoon.MaxOffset, Platoon.MaxOffset), (PlatoonMemberFlags)flags & allMemberFlags));
                unit.PlatoonId = saved.Id;
            }

            if (platoon.MembersInternal.Count == 0)
                continue;
            var (leaderDx, leaderDy) = (platoon.MembersInternal[0].Dx, platoon.MembersInternal[0].Dy);
            if (leaderDx != 0 || leaderDy != 0)
            {
                for (var i = 0; i < platoon.MembersInternal.Count; i++)
                    platoon.MembersInternal[i] = platoon.MembersInternal[i] with { Dx = platoon.MembersInternal[i].Dx - leaderDx, Dy = platoon.MembersInternal[i].Dy - leaderDy };
            }

            platoon.Kind = Enum.IsDefined((PlatoonKind)saved.Kind) ? (PlatoonKind)saved.Kind : PlatoonKindOf(Find(platoon.LeaderId)!);
            platoon.Flags = (PlatoonFlags)saved.Flags & allFlags;
            platoon.MovementMode = Enum.IsDefined((PlatoonMovementMode)saved.Mode) ? (PlatoonMovementMode)saved.Mode : PlatoonMovementMode.HoldPosition;
            platoon.Lights = Enum.IsDefined((PlatoonLights)saved.Lights) ? (PlatoonLights)saved.Lights : PlatoonLights.Auto;
            if (snapshot.Version < WorldSnapshot.UnitLightsVersion && platoon.Lights != PlatoonLights.Auto)
            {
                // Before the vehicles had lights of their own, the platoon's button lit them (presentation): the members take it.
                foreach (var member in platoon.MembersInternal)
                {
                    if (Find(member.UnitId) is { } unit && HasLights(unit))
                        unit.Behaviour.Lights = platoon.Lights;
                }
            }

            platoon.Banner = saved.Banner is >= 1 and <= PlatoonBanners ? saved.Banner : 1;
            platoon.Number = System.Math.Max(saved.Number, 1);
            platoon.Order = Enum.IsDefined((PlatoonOrder)saved.Order) ? (PlatoonOrder)saved.Order : PlatoonOrder.None;
            platoon.TargetCell = (saved.TargetX, saved.TargetY);
            platoon.TargetLayer = saved.TargetLayer;
            platoon.TargetUnitId = saved.TargetUnit;

            // Movement: the anchors follow the leader's offset (a slot is anchor + offset), everything is cut to what can happen.
            platoon.Motion = Enum.IsDefined((PlatoonMotion)saved.Motion) ? (PlatoonMotion)saved.Motion : PlatoonMotion.None;
            platoon.GoalLayer = PlatoonLayer(saved.GoalLayer);
            platoon.GoalCell = (Cell(saved.GoalX, Nav.Width) + leaderDx, Cell(saved.GoalY, Nav.Height) + leaderDy);
            platoon.ChunkStart = (Cell(saved.StartX, Nav.Width) + leaderDx, Cell(saved.StartY, Nav.Height) + leaderDy);
            platoon.ChunkEnd = (Cell(saved.EndX, Nav.Width) + leaderDx, Cell(saved.EndY, Nav.Height) + leaderDy);
            platoon.MoveFlags = (PlatoonMoveFlags)saved.MoveFlags & allMoveFlags;
            platoon.Deadline = System.Math.Clamp(saved.Deadline, 0, Tick + PlatoonMaxWait);
            platoon.Settles = System.Math.Clamp(saved.Settles, 0, PlatoonMaxSettles);
            platoon.Engagement = Enum.IsDefined((PlatoonEngagement)saved.Engagement) ? (PlatoonEngagement)saved.Engagement : PlatoonEngagement.Idle;
            platoon.EngageTargetId = System.Math.Max(saved.EngageTarget, 0); // checked again at the first look
            platoon.AttackerId = System.Math.Max(saved.Attacker, 0);
            var steps = saved.Steps ?? "";
            for (var i = 0; i < steps.Length && platoon.ChunkCount < Platoon.ChunkSteps; i++)
            {
                if (steps[i] is < '0' or > '7')
                    break;
                platoon.ChunkCodes[platoon.ChunkCount++] = (byte)(steps[i] - '0');
            }

            foreach (var json in saved.Queue ?? [])
            {
                if (json != null && ReadQueuedPlatoonOrder(json) is { } order && order.Player == platoon.Owner)
                    platoon.QueueInternal.Add(order);
            }

            _platoons.Add(platoon.Id, platoon);
            maxId = System.Math.Max(maxId, platoon.Id);
        }

        _nextPlatoonId = System.Math.Max(System.Math.Max(snapshot.NextPlatoonId, maxId + 1), 1);
        RebuildPlatoonOrder();
    }

    /// <summary>A listed platoon order from a snapshot: only the kinds a platoon's list holds; anything else is dropped.</summary>
    private static Command? ReadQueuedPlatoonOrder(string json)
    {
        try
        {
            var order = Replay.CommandCodec.FromJson(json);
            return order is MoveCommand or AttackMoveCommand or AttackCommand or FireAtPointCommand ? order : null;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or System.IO.InvalidDataException or InvalidOperationException or KeyNotFoundException or
                                       FormatException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- hash

    /// <summary>
    /// Platoon state for <see cref="StateHash"/>. Zero until a platoon has ever been made, so that a game without platoons
    /// hashes exactly as it did before platoons existed (saves and replays are checked against hashes).
    /// </summary>
    private long PlatoonHash()
    {
        if (_nextPlatoonId == 1)
            return 0;
        long hash = _nextPlatoonId;
        for (var p = 0; p < _platoonOrder.Count; p++)
        {
            var platoon = _platoonOrder[p];
            hash = hash * 31 + platoon.Id;
            hash = hash * 31 + platoon.Owner;
            hash = hash * 31 + (int)platoon.Kind;
            hash = hash * 31 + (int)platoon.Flags;
            hash = hash * 31 + (int)platoon.MovementMode;
            hash = hash * 31 + (int)platoon.Lights;
            hash = hash * 31 + platoon.Banner;
            hash = hash * 31 + platoon.Number;
            hash = hash * 31 + (int)platoon.Order;
            hash = hash * 31 + platoon.TargetCell.X;
            hash = hash * 31 + platoon.TargetCell.Y;
            hash = hash * 31 + platoon.TargetLayer;
            hash = hash * 31 + platoon.TargetUnitId;
            hash = hash * 31 + (int)platoon.Motion;
            hash = hash * 31 + platoon.GoalCell.X;
            hash = hash * 31 + platoon.GoalCell.Y;
            hash = hash * 31 + platoon.GoalLayer;
            hash = hash * 31 + platoon.ChunkStart.X;
            hash = hash * 31 + platoon.ChunkStart.Y;
            hash = hash * 31 + platoon.ChunkEnd.X;
            hash = hash * 31 + platoon.ChunkEnd.Y;
            hash = hash * 31 + platoon.ChunkCount;
            for (var i = 0; i < platoon.ChunkCount; i++)
                hash = hash * 31 + platoon.ChunkCodes[i];
            hash = hash * 31 + (int)platoon.MoveFlags;
            hash = hash * 31 + platoon.Deadline;
            hash = hash * 31 + platoon.Settles;
            hash = hash * 31 + (int)platoon.Engagement;
            hash = hash * 31 + platoon.EngageTargetId;
            hash = hash * 31 + platoon.AttackerId;
            hash = hash * 31 + platoon.QueueInternal.Count;
            foreach (var member in platoon.MembersInternal)
            {
                hash = hash * 31 + member.UnitId;
                hash = hash * 31 + member.Dx;
                hash = hash * 31 + member.Dy;
                hash = hash * 31 + (int)member.Flags;
            }
        }

        return hash == 0 ? 1 : hash;
    }
}
