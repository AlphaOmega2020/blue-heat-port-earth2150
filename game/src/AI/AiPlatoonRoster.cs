using Earth2150.Simulation;
using Earth2150.Simulation.Units;

namespace Earth2150.AI;

/// <summary>
/// The computer player's platoons (issue #10): the script's platoon counts and sizes (<see cref="AiPlatoons"/>) as
/// real simulation platoons. Slots stand for the offensive and defensive tank and helicopter platoons; units are put into
/// them by the rule <see cref="AiPlatoons.Guard"/> describes (as the original's platoon routine assigns a new unit: platoons
/// fill one at a time, a unit joins whichever open offensive or defensive platoon has fewer members, the defensive one on a
/// tie). The roster only issues the commands that form and set up platoons; what the platoons do is up to the AI's waves
/// and defence (AiPlayer.Military) and the simulation (HqDefense, movement and fight of a platoon). Godot-free (linked into
/// the tests); deterministic: candidates are taken in unit id order, slots in a fixed order.
/// </summary>
public sealed class AiPlatoonRoster(SimWorld world, int player)
{
    /// <summary>One platoon of the script's settings: a place that is filled, kept and re-made when the platoon is lost.</summary>
    public sealed class Slot
    {
        public required bool Air { get; init; }
        public required bool Defensive { get; init; }
        /// <summary>Which of the offensive or defensive platoons of its kind (0-based).</summary>
        public required int Index { get; init; }
        /// <summary>The simulation platoon in this slot, 0 = none yet.</summary>
        public int PlatoonId { get; internal set; }
        /// <summary>The platoon was sent to its spot (or stands there, or at home); the AI clears it when the platoon goes out.</summary>
        public bool Gathered { get; set; }
        /// <summary>The units of a platoon that was ordered and not yet seen in the simulation (empty = none); any of them finds it.</summary>
        internal List<int> Pending { get; } = [];
        internal int PendingTick { get; set; }
        /// <summary>Members the platoon had when its formation was last set.</summary>
        internal int FormedFor { get; set; }
    }

    /// <summary>Most set-up commands (formation, mode, type, merging) per update; forming and filling go on top.</summary>
    public const int SetupBudget = 6;

    /// <summary>Ticks to wait for a made platoon to show up before the slot is given up on.</summary>
    private const int PendingTicks = 20;

    private readonly List<Slot> _slots = [];
    private AiPlatoons? _settings;
    private readonly List<Unit> _candidates = [];
    private readonly Dictionary<Slot, List<int>> _assigned = [];
    private readonly Dictionary<Slot, int> _count = [];
    /// <summary>Units the last <see cref="Plan"/> put into platoons, in slot order; <see cref="Flush"/> sends them.</summary>
    private readonly List<(Slot Slot, List<int> Ids)> _joins = [];

    /// <summary>The slots, in fixed order: ground offensive, ground defensive, air offensive, air defensive.</summary>
    public IReadOnlyList<Slot> Slots => _slots;

    /// <summary>The roster has slots (the script sizes platoons and the AI uses them).</summary>
    public bool Active => _slots.Count > 0;

    /// <summary>Commands issued so far for forming, filling and setting up platoons (diagnostics).</summary>
    public int Commands { get; private set; }

    /// <summary>The platoon in <paramref name="slot"/>, or null.</summary>
    public Platoon? PlatoonIn(Slot slot) => slot.PlatoonId == 0 ? null : world.FindPlatoon(slot.PlatoonId);

    /// <summary>The slot a simulation platoon is in, or null (not one of the roster's).</summary>
    public Slot? SlotOf(int platoonId)
    {
        if (platoonId == 0)
            return null;
        foreach (var slot in _slots)
        {
            if (slot.PlatoonId == platoonId)
                return slot;
        }

        return null;
    }

    /// <summary>Members of the defensive platoons (the home guard), added to <paramref name="into"/>.</summary>
    public void CollectGuard(HashSet<int> into)
    {
        foreach (var slot in _slots)
        {
            if (!slot.Defensive || PlatoonIn(slot) is not { } platoon)
                continue;
            foreach (var member in platoon.Members)
                into.Add(member.UnitId);
        }
    }

    /// <summary>Whether the unit is in a defensive platoon of the roster.</summary>
    public bool InDefensivePlatoon(Unit unit) => SlotOf(unit.PlatoonId) is { Defensive: true };

    private static IEnumerable<(bool Air, bool Defensive, int Index)> Layout(AiPlatoons p)
    {
        for (var air = 0; air < 2; air++)
        {
            var (size, offensive, defensive) = air == 0 ? (p.TankSize, p.TankOffensive, p.TankDefensive) : (p.AirSize, p.AirOffensive, p.AirDefensive);
            if (size <= 0)
                continue;
            for (var i = 0; i < offensive; i++)
                yield return (air == 1, false, i);
            for (var i = 0; i < defensive; i++)
                yield return (air == 1, true, i);
        }
    }

    private static int SizeOf(AiPlatoons p, bool air) => air ? p.AirSize : p.TankSize;

    /// <summary>
    /// One update: follows the platoons that were made, lays out the slots for the script's settings, puts the units
    /// <paramref name="army"/> that pass <paramref name="eligible"/> into open platoons and sets the platoons up. A platoon is
    /// open while it has room and <paramref name="atHome"/> says it is back where platoons are filled (away on an attack,
    /// it is not topped up). <paramref name="issue"/> receives the commands.
    /// </summary>
    public void Update(AiPlatoons? settings, IReadOnlyList<Unit> army, Func<Unit, bool> eligible, Func<Platoon, bool> atHome, Action<Command> issue)
    {
        Plan(settings, army, eligible, atHome, issue);
        Flush(eligible, atHome, issue);
    }

    /// <summary>
    /// <see cref="Update"/> without sending the units it puts into platoons: those wait for <see cref="Flush"/>. The AI calls
    /// <see cref="Flush"/> at the end of its decision, so that its orders in between name the platoons as they are (a unit added
    /// before an order to its platoon would make the order name only some members, and every member would be set apart).
    /// </summary>
    public void Plan(AiPlatoons? settings, IReadOnlyList<Unit> army, Func<Unit, bool> eligible, Func<Platoon, bool> atHome, Action<Command> issue)
    {
        _joins.Clear();
        Sync(); // before the slots change: a platoon made for a slot that is dropped now is found, and dissolved with it
        Rebuild(settings, issue);
        if (_slots.Count == 0 || settings is not { } p)
            return;
        Fill(p, army, eligible, atHome);
        var budget = SetupBudget;
        foreach (var slot in _slots)
        {
            if (budget <= 0)
                break;
            if (PlatoonIn(slot) is { } platoon && atHome(platoon))
                budget -= SetUp(slot, platoon, issue, budget);
        }
    }

    /// <summary>Disposes the platoons of the slots and forgets them (the script no longer sizes platoons, or the AI stops using them).</summary>
    public void Clear(Action<Command> issue)
    {
        foreach (var slot in _slots)
        {
            if (slot.PlatoonId != 0 && world.FindPlatoon(slot.PlatoonId) is { } platoon && platoon.Owner == player)
                Send(issue, new DisposePlatoonCommand(player, slot.PlatoonId));
        }

        _slots.Clear();
        _joins.Clear();
        _settings = null;
    }

    /// <summary>
    /// Sends the units the last <see cref="Plan"/> put into platoons. A unit that has been given another job since (no longer
    /// <paramref name="eligible"/>, in a platoon, dead or not ours) stays out, and a platoon that has gone out (no longer
    /// <paramref name="atHome"/>) is not topped up.
    /// </summary>
    public void Flush(Func<Unit, bool> eligible, Func<Platoon, bool> atHome, Action<Command> issue)
    {
        foreach (var (slot, ids) in _joins)
        {
            ids.RemoveAll(id => world.Find(id) is not { IsAlive: true, PlatoonId: 0 } unit || unit.Owner != player || !eligible(unit) || !world.CanJoinPlatoon(unit));
            if (ids.Count == 0 || !_slots.Contains(slot))
                continue;
            if (slot.PlatoonId != 0)
            {
                if (PlatoonIn(slot) is { } platoon && platoon.Owner == player && atHome(platoon))
                    Send(issue, new AddToPlatoonCommand(player, slot.PlatoonId, ids));
            }
            else if (slot.Pending.Count == 0)
            {
                slot.Pending.AddRange(ids);
                slot.PendingTick = world.Tick;
                Send(issue, new CreatePlatoonCommand(player, ids));
            }
        }

        _joins.Clear();
    }

    private void Send(Action<Command> issue, Command command)
    {
        Commands++;
        issue(command);
    }

    private void Rebuild(AiPlatoons? settings, Action<Command> issue)
    {
        if (settings == _settings)
            return;
        _settings = settings;
        var layout = settings is { } p ? Layout(p).ToList() : [];
        var fresh = new List<Slot>();
        foreach (var (air, defensive, index) in layout)
        {
            var old = _slots.FirstOrDefault(s => s.Air == air && s.Defensive == defensive && s.Index == index);
            if (old != null)
            {
                fresh.Add(old);
                continue;
            }

            fresh.Add(new Slot { Air = air, Defensive = defensive, Index = index });
        }

        // Platoons of slots the script no longer asks for are dissolved: their units go back to the pool.
        foreach (var slot in _slots.Where(s => !fresh.Contains(s)))
        {
            if (slot.PlatoonId != 0 && world.FindPlatoon(slot.PlatoonId) is { } platoon && platoon.Owner == player)
                Send(issue, new DisposePlatoonCommand(player, slot.PlatoonId));
        }

        _slots.Clear();
        _slots.AddRange(fresh);
    }

    /// <summary>
    /// Follows the platoons: lost ones free their slot, made ones are found by any of the units they were made of (the leader
    /// may have been lost before the next update).
    /// </summary>
    private void Sync()
    {
        foreach (var slot in _slots)
        {
            if (slot.PlatoonId != 0)
            {
                if (world.FindPlatoon(slot.PlatoonId) is not { } platoon || platoon.Owner != player)
                {
                    slot.PlatoonId = 0;
                    slot.FormedFor = 0;
                    slot.Gathered = false;
                }
            }

            if (slot.PlatoonId != 0 || slot.Pending.Count == 0)
                continue;
            if (MadeFrom(slot) is { } made)
            {
                slot.PlatoonId = made.Id;
                slot.FormedFor = 0;
                slot.Pending.Clear();
            }
            else if (world.Tick - slot.PendingTick > PendingTicks)
            {
                slot.Pending.Clear();
            }
        }
    }

    private Platoon? MadeFrom(Slot slot)
    {
        foreach (var id in slot.Pending)
        {
            if (world.Find(id) is { PlatoonId: not 0 } unit && world.FindPlatoon(unit.PlatoonId) is { } made && made.Owner == player && made.Kind == KindOf(slot) &&
                SlotOf(made.Id) == null)
                return made;
        }

        return null;
    }

    private static PlatoonKind KindOf(Slot slot) => slot.Air ? PlatoonKind.Air : PlatoonKind.Ground;

    private void Fill(AiPlatoons p, IReadOnlyList<Unit> army, Func<Unit, bool> eligible, Func<Platoon, bool> atHome)
    {
        _candidates.Clear();
        foreach (var unit in army)
        {
            if (unit.PlatoonId == 0 && eligible(unit) && world.CanJoinPlatoon(unit) && SimWorld.PlatoonKindOf(unit) is PlatoonKind.Air or PlatoonKind.Ground)
                _candidates.Add(unit);
        }

        if (_candidates.Count == 0)
            return;
        _candidates.Sort((a, b) => a.Id.CompareTo(b.Id));
        _assigned.Clear();
        _count.Clear();
        foreach (var slot in _slots)
        {
            // A slot whose platoon was ordered and is not there yet takes nothing; one that is away takes nothing either.
            var platoon = PlatoonIn(slot);
            _count[slot] = platoon?.Members.Count ?? 0;
        }

        foreach (var unit in _candidates)
        {
            var air = unit.Stats.Movement == Simulation.Navigation.MovementClass.Air;
            var size = SizeOf(p, air);
            Slot? off = null, def = null;
            foreach (var slot in _slots)
            {
                if (slot.Air != air || _count[slot] >= size || slot.Pending.Count > 0 ||(slot.PlatoonId != 0 && !(PlatoonIn(slot) is { } platoon && atHome(platoon))))
                    continue;
                if (slot.Defensive)
                    def ??= slot;
                else
                    off ??= slot;
            }

            Slot? chosen;
            if (off == null)
                chosen = def;
            else if (def == null)
                chosen = off;
            else
                chosen = _count[off] < _count[def] ? off : def; // the defensive one on a tie
            if (chosen == null)
                continue;
            if (!_assigned.TryGetValue(chosen, out var list))
                _assigned[chosen] = list = [];
            list.Add(unit.Id);
            _count[chosen]++;
        }

        foreach (var slot in _slots)
        {
            if (_assigned.TryGetValue(slot, out var ids))
                _joins.Add((slot, ids));
        }
    }

    /// <summary>Formation, mode and type of a platoon at home; returns the commands used.</summary>
    private int SetUp(Slot slot, Platoon platoon, Action<Command> issue, int budget)
    {
        var used = 0;
        if (platoon.MovementMode != PlatoonMovementMode.FollowEnemy && used < budget)
        {
            Send(issue, new SetPlatoonMovementModeCommand(player, platoon.Id, PlatoonMovementMode.FollowEnemy));
            used++;
        }

        if (platoon.Has(PlatoonFlags.HqDefense) != slot.Defensive && used < budget)
        {
            Send(issue, new SetPlatoonTypeCommand(player, platoon.Id, slot.Defensive));
            used++;
        }

        if (platoon.Members.Count != slot.FormedFor && used < budget)
        {
            // The computer player's layout, four to a row; also lays out members that were added later around the leader.
            Send(issue, new SetPlatoonFormationCommand(player, platoon.Id, PlatoonFormation.Columns4));
            slot.FormedFor = platoon.Members.Count;
            used++;
        }

        return used;
    }
}
