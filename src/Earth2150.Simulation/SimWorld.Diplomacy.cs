using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;
using Earth2150.Simulation.Vision;

namespace Earth2150.Simulation;

// ---------------------------------------------------------------- commands (the original's game commands 0x11D-0x122)

/// <summary>
/// Offers <paramref name="Target"/> an alliance ("Verbündeter" in the alliance window; the original's command 0x11F,
/// Earth2150.exe 0x470000). A computer player answers at once (see <see cref="SimWorld.AcceptsAllianceFrom"/>); a human
/// player gets the offer ("Spieler %s möchte eine Allianz") and answers with <see cref="AnswerAllianceCommand"/>.
/// </summary>
public sealed record RequestAllianceCommand(int Player, int Target) : Command(Player);

/// <summary>
/// Accepts or rejects <paramref name="Requester"/>'s pending offer (command 0x120, Earth2150.exe 0x470130, the request
/// window's "Annehmen" / "Ablehnen"). Accepted, both become allies; rejected, the requester learns it
/// ("Spieler %s lehnt Ihr Angebot ab").
/// </summary>
public sealed record AnswerAllianceCommand(int Player, int Requester, bool Accept) : Command(Player);

/// <summary>
/// <paramref name="Player"/> regards <paramref name="Target"/> as <see cref="Relation.Enemy"/> (command 0x11D,
/// Earth2150.exe 0x46FE00) or <see cref="Relation.Neutral"/> (0x11E, 0x46FF00). One-sided, except that it breaks an
/// alliance: then both sides take the new relation. It withdraws the player's own pending offer to the target.
/// <see cref="Relation.Ally"/> is never declared: it is an offer (<see cref="RequestAllianceCommand"/>).
/// </summary>
public sealed record DeclareRelationCommand(int Player, int Target, Relation Relation) : Command(Player);

/// <summary>
/// Gives an ally credits ("Verbündetem Credits geben", command 0x122, Earth2150.exe 0x4CA760): at most what the player
/// has, only to a player it regards as an ally and only while its scripts allow it (SetAllowGiveMoney).
/// </summary>
public sealed record GiveMoneyCommand(int Player, int Target, int Amount) : Command(Player);

/// <summary>
/// Gives an ally units ("Einheit senden", command 0x121, Earth2150.exe 0x4CA660): the player's own vehicles among
/// <paramref name="UnitIds"/>, never buildings, only to a player it regards as an ally and only while its scripts allow
/// it (SetAllowGiveUnits). With the original's unit limit the receiver must have room for a military unit's value.
/// </summary>
public sealed record GiveUnitsCommand(int Player, int Target, IReadOnlyList<int> UnitIds) : Command(Player);

// ---------------------------------------------------------------- events

/// <summary><paramref name="From"/> offered <paramref name="To"/> (a human player) an alliance; it waits for the answer.</summary>
public sealed record AllianceRequested(int Tick, int From, int To) : SimEvent(Tick);

/// <summary><paramref name="To"/> rejected <paramref name="From"/>'s offer (a human's answer, or a computer player's at once).</summary>
public sealed record AllianceRejected(int Tick, int From, int To) : SimEvent(Tick);

/// <summary>
/// <paramref name="Player"/>'s relation towards <paramref name="Other"/> became <paramref name="Relation"/>;
/// <paramref name="Mutual"/>: <paramref name="Other"/>'s towards <paramref name="Player"/> too (an alliance formed or broken).
/// </summary>
public sealed record RelationChanged(int Tick, int Player, int Other, Relation Relation, bool Mutual) : SimEvent(Tick);

/// <summary><paramref name="From"/> gave <paramref name="To"/> <paramref name="Amount"/> credits.</summary>
public sealed record MoneyGiven(int Tick, int From, int To, int Amount) : SimEvent(Tick);

/// <summary><paramref name="From"/> gave <paramref name="To"/> the units <paramref name="UnitIds"/> (they keep their ids).</summary>
public sealed record UnitsGiven(int Tick, int From, int To, IReadOnlyList<int> UnitIds) : SimEvent(Tick);

/// <summary>How a player stands towards another in the alliance window (the original's four statuses, 0x517740).</summary>
public enum DiplomaticStatus
{
    Enemy,
    Neutral,
    Ally,
    /// <summary>The player's offer of an alliance waits for the other's answer ("Warte").</summary>
    Waiting,
}

/// <summary>Diplomacy in a <see cref="WorldSnapshot"/>: written once a diplomacy command changed something.</summary>
public sealed class DiplomacySnapshot
{
    /// <summary>Every relation set, as [from, to, relation].</summary>
    public List<int[]> Relations { get; set; } = [];
    /// <summary>Pending alliance offers in the order they came, as [from, to].</summary>
    public List<int[]> Requests { get; set; } = [];
    /// <summary>Diplomacy actions applied so far and their running hash (part of the state hash).</summary>
    public int Actions { get; set; }
    public ulong Log { get; set; }
}

/// <summary>
/// Diplomacy during a game, as the original's (Earth2150.exe, read 2026-10-22; docs/ROADMAP.md "Diplomacy"): every player
/// regards every other one as an enemy, neutral or an ally (one direction each; <see cref="ScriptingState"/>, which the
/// mission scripts' SetEnemy / SetNeutral / SetAlly also set). Enemies are attacked; neutral players are not, but give no
/// vision; allies share their vision. An alliance needs both: one offers (<see cref="RequestAllianceCommand"/>), the other
/// accepts (<see cref="AnswerAllianceCommand"/>), and then both regard each other as allies. Declaring an ally an enemy or
/// neutral (<see cref="DeclareRelationCommand"/>) breaks the alliance for both. Allies may give each other credits and
/// vehicles (<see cref="GiveMoneyCommand"/>, <see cref="GiveUnitsCommand"/>) unless a script forbids it (Arena forbids
/// units, MoneyMoneyMoney money). Deterministic: everything goes through commands and is decided in the step that
/// applies them; a computer player's answer is decided here too, from its feature bits.
/// </summary>
public sealed partial class SimWorld
{
    private readonly List<(int From, int To)> _allianceRequests = [];
    private int _diplomacyActions;
    private ulong _diplomacyLog = 14695981039346656037UL;

    /// <summary>Pending alliance offers, oldest first.</summary>
    public IReadOnlyList<(int From, int To)> AllianceRequests => _allianceRequests;

    /// <summary>Diplomacy commands that changed something so far (0: the game's relations are still those it started with).</summary>
    public int DiplomacyActions => _diplomacyActions;

    /// <summary>How <paramref name="player"/> regards <paramref name="other"/> (a player is its own ally; default enemy).</summary>
    public Relation RelationTowards(int player, int other) =>
        player == other ? Relation.Ally : _scripting?.GetRelation(player, other) ?? Relation.Enemy;

    /// <summary>Both regard each other as allies (an alliance; a player is its own ally).</summary>
    public bool AreAllied(int a, int b) => RelationTowards(a, b) == Relation.Ally && RelationTowards(b, a) == Relation.Ally;

    /// <summary>Whether <paramref name="from"/>'s offer of an alliance to <paramref name="to"/> waits for an answer.</summary>
    public bool HasAllianceRequest(int from, int to) => _allianceRequests.Contains((from, to));

    /// <summary>
    /// The alliance window's status of <paramref name="other"/> for <paramref name="player"/> (0x517740): waiting while the
    /// player's offer is pending, otherwise the player's relation towards the other.
    /// </summary>
    public DiplomaticStatus StatusTowards(int player, int other) =>
        HasAllianceRequest(player, other) ? DiplomaticStatus.Waiting
        : RelationTowards(player, other) switch
        {
            Relation.Ally => DiplomaticStatus.Ally,
            Relation.Neutral => DiplomaticStatus.Neutral,
            _ => DiplomaticStatus.Enemy,
        };

    /// <summary>
    /// Whether a computer player accepts an offer from <paramref name="requester"/> (Earth2150.exe 0x576EE0): always from
    /// another computer player, from a human only while its feature bit RejectAlliance (0x80000000) is off. The engine
    /// starts computer players with every bit on and none of the shipped scripts clears it, so they reject humans.
    /// </summary>
    /// <remarks>With <see cref="PlayRules.ComputerAlliances"/> (Blue Heat Port) a computer player whose bit is on decides by
    /// <see cref="AcceptsHumanAlliance"/> instead (SimWorld.Rules).</remarks>
    public bool AcceptsAllianceFrom(int computer, int requester) =>
        IsComputerPlayer(requester) || !(_scripting?.Players.FirstOrDefault(p => p.Player == computer)?.Ai.Has(AiFeatures.RejectAlliance) ?? true) ||
        ((Rules & PlayRules.ComputerAlliances) != 0 && AcceptsHumanAlliance(computer, requester));

    /// <summary>Whether the player's scripts allow it to give credits (SetAllowGiveMoney; on by default, 0x46BC79).</summary>
    public bool AllowsGivingMoney(int player) => _scripting?.Players.FirstOrDefault(p => p.Player == player)?.AllowGiveMoney ?? true;

    /// <summary>Whether the player's scripts allow it to give units (SetAllowGiveUnits; on by default).</summary>
    public bool AllowsGivingUnits(int player) => _scripting?.Players.FirstOrDefault(p => p.Player == player)?.AllowGiveUnits ?? true;

    /// <summary>
    /// Whether a unit can be given away: a vehicle of the original's unit classes (0x4CA70A: class 0x…C00101, so builders,
    /// harvesters, minelayers and supply units too, never buildings, walls or bridges), finished and not the campaign's
    /// transporter or on its way to board it.
    /// </summary>
    public bool IsGiftable(Unit unit) =>
        unit.IsAlive && !unit.IsStructure && !unit.UnderConstruction && unit.Stats.Works == WorksKind.None && unit.Owner != NeutralOwner &&
        (_transporters.Count == 0 || !IsTransporterUnit(unit.Id)) && !_travelling.ContainsKey(unit.Id);

    /// <summary>A player slot of this game: it has an account or something on the map (the original: players[n] exists).</summary>
    private bool IsKnownPlayer(int player) =>
        VisionGrid.IsPlayer(player) && (_players.ContainsKey(player) || _units.Exists(u => u.IsAlive && u.Owner == player));

    // ---------------------------------------------------------------- commands

    private void ApplyDiplomacy(Command command)
    {
        switch (command)
        {
            case RequestAllianceCommand request when Valid(request.Player, request.Target):
                RequestAlliance(request.Player, request.Target);
                break;
            case AnswerAllianceCommand answer when Valid(answer.Player, answer.Requester):
                AnswerAlliance(answer.Requester, answer.Player, answer.Accept);
                break;
            case DeclareRelationCommand { Relation: Relation.Ally } ally when Valid(ally.Player, ally.Target):
                RequestAlliance(ally.Player, ally.Target); // allying is always an offer, as the original's SetAlly (native 471 sends 0x11F)
                break;
            case DeclareRelationCommand declare when Valid(declare.Player, declare.Target) && declare.Relation is Relation.Enemy or Relation.Neutral:
                Declare(declare.Player, declare.Target, declare.Relation);
                break;
            case GiveMoneyCommand money when Valid(money.Player, money.Target):
                GiveMoney(money.Player, money.Target, money.Amount);
                break;
            case GiveUnitsCommand units when Valid(units.Player, units.Target):
                GiveUnits(units.Player, units.Target, units.UnitIds);
                break;
        }

        bool Valid(int player, int other) => player != other && IsKnownPlayer(player) && IsKnownPlayer(other);
    }

    /// <summary>0x470000: a computer player answers at once; a human gets the offer.</summary>
    private void RequestAlliance(int from, int to)
    {
        if (AreAllied(from, to))
            return;
        if (IsComputerPlayer(to))
        {
            if (AcceptsAllianceFrom(to, from))
            {
                MakeAllies(from, to);
            }
            else
            {
                _events.Add(new AllianceRejected(Tick, from, to));
                Logged(1, from, to, 0);
            }

            return;
        }

        if (!_allianceRequests.Contains((from, to)))
            _allianceRequests.Add((from, to));
        _events.Add(new AllianceRequested(Tick, from, to));
        Logged(2, from, to, 0);
    }

    /// <summary>0x470130: <paramref name="answerer"/> takes or turns down <paramref name="requester"/>'s pending offer.</summary>
    private void AnswerAlliance(int requester, int answerer, bool accept)
    {
        // The original also clears a stale answer silently; it says "rejected" even without an offer, the port only to an offer.
        if (!_allianceRequests.Remove((requester, answerer)))
            return;
        if (accept)
        {
            MakeAllies(requester, answerer);
            return;
        }

        _events.Add(new AllianceRejected(Tick, requester, answerer));
        Logged(3, requester, answerer, 0);
    }

    /// <summary>Both regard each other as allies (0x46FCE0 on both players): shared vision, no fighting.</summary>
    private void MakeAllies(int a, int b)
    {
        // The original clears only the accepted offer; a crossed offer the other way would show "Warte" for an ally [port: both go].
        _allianceRequests.Remove((a, b));
        _allianceRequests.Remove((b, a));
        Scripting.SetRelation(a, b, Relation.Ally);
        Scripting.SetRelation(b, a, Relation.Ally);
        _visionDirty = true;
        _events.Add(new RelationChanged(Tick, a, b, Relation.Ally, Mutual: true));
        Logged(4, a, b, 0);
    }

    /// <summary>0x46FE00 / 0x46FF00: enemy or neutral towards <paramref name="target"/>; breaking an alliance turns both.</summary>
    private void Declare(int player, int target, Relation relation)
    {
        var withdrawn = _allianceRequests.Remove((player, target));
        var current = RelationTowards(player, target);
        if (current == relation)
        {
            if (withdrawn)
                Logged(5, player, target, (int)relation);
            return;
        }

        var breaking = current == Relation.Ally;
        if (breaking)
            Scripting.SetRelation(target, player, relation);
        Scripting.SetRelation(player, target, relation);
        _visionDirty = true;
        _events.Add(new RelationChanged(Tick, player, target, relation, breaking));
        Logged(6, player, target, (int)relation);
    }

    /// <summary>0x4CA760: credits to an ally, at most what the player has.</summary>
    private void GiveMoney(int from, int to, int amount)
    {
        if (amount <= 0 || !AllowsGivingMoney(from) || RelationTowards(from, to) != Relation.Ally)
            return;
        var giver = Player(from);
        amount = System.Math.Min(amount, giver.Money);
        if (amount <= 0)
            return;
        giver.Money -= amount;
        Player(to).Money += amount;
        // The giver's category 13 (+0x34, "Credits gesendet") and spent total; the receiver's income category 2 (+0x08).
        CountSpending(from, Spending.Given, amount);
        CountReceived(to, amount);
        _events.Add(new MoneyGiven(Tick, from, to, amount));
        Logged(7, from, to, amount);
    }

    /// <summary>0x4CA660: the player's own vehicles among the ids to an ally, one by one, each within the receiver's unit limit.</summary>
    private void GiveUnits(int from, int to, IReadOnlyList<int> unitIds)
    {
        if (!AllowsGivingUnits(from) || RelationTowards(from, to) != Relation.Ally)
            return;
        var given = new List<int>();
        foreach (var unit in OwnedUnits(from, unitIds))
        {
            if (!IsGiftable(unit))
                continue;
            // 0x4CA716: with the limit on, a military unit's value (0x4CBA20, its design price) must fit the receiver's credits left.
            var value = unit.LimitValue > 0 ? unit.LimitValue : unit.Stats.Military ? unit.Stats.Cost : 0;
            if (value > 0 && MilitaryLimitLeft(to) is { } left && left < value)
                continue;
            HandOver(unit, to, value);
            given.Add(unit.Id);
        }

        if (given.Count == 0)
            return;
        _events.Add(new UnitsGiven(Tick, from, to, given));
        Logged(8, from, to, given.Count);
        foreach (var id in given)
            MixLog(id);
    }

    /// <summary>
    /// The unit changes hands in place (the original's owner change 0x4A7E20 keeps the object): it keeps its id, health,
    /// equipment, ammunition and experience, stops what it was doing and drops its order lists, and wears the new owner's
    /// colour. The giver counts it given away (+0x68), the receiver received as a gift (+0x5C, not the score's +0x58). A transporter's
    /// load goes back to the giver in credits (<see cref="RefundSupplyLoad"/>), and a pad phase (it belongs to the dropped order) turns
    /// into flight (<see cref="LeavePad"/>) [port].
    /// </summary>
    private void HandOver(Unit unit, int newOwner, int limitValue)
    {
        var oldOwner = unit.Owner;
        if (unit.PlatoonId != 0)
            LeavePlatoon(unit, died: false, silent: false); // a platoon belongs to one player (SimWorld.Platoons)
        RefundSupplyLoad(unit);
        LeavePad(unit);
        unit.Owner = newOwner;
        unit.SideColor = -1;
        unit.Order = UnitOrder.Idle;
        unit.TargetId = 0;
        unit.AttackOrderTargetId = 0;
        unit.AttackMoving = false;
        unit.ChasingLastSeen = false;
        unit.Path.Clear();
        unit.Harvest = HarvestState.Idle;
        unit.RepairTargetId = 0;
        unit.RepairOperation = RepairOperation.Repair;
        unit.RepaintColor = -1;
        unit.SupplyPhase = SupplyPhase.Idle;
        unit.SupplyTargetId = 0;
        unit.SupplyCenterId = 0;
        unit.SupplyRequested = false;
        unit.BuildTargetId = 0;
        unit.PlannedBuild = null;
        unit.MineWork = MineWork.None;
        unit.MinePlan = null;
        var b = unit.Behaviour;
        b.Queue.Clear();
        b.Recording.Clear();
        b.Repeat = false;
        b.Engagement = Engagement.Ordered;
        b.Anchor = null;
        b.FireTarget = 0;
        b.EscortId = 0;
        b.GroundShots = 0;
        b.RetreatFrom = 0;
        b.Attacker = 0;
        b.PatrolA = default;
        b.PatrolB = default;
        b.PatrolToB = false;
        if (OriginalUnitLimit && unit.LimitValue == 0 && limitValue > 0)
            unit.LimitValue = limitValue; // the receiver's limit counts it (0x4CB74E → 0x4734D0)
        CountGift(oldOwner, newOwner);
        _visionDirty = true;
    }

    /// <summary>Mixes one applied action into the diplomacy log (part of the state hash from the first action on).</summary>
    private void Logged(int kind, int a, int b, int value)
    {
        _diplomacyActions++;
        MixLog(kind);
        MixLog(a);
        MixLog(b);
        MixLog(value);
        MixLog(Tick);
    }

    private void MixLog(int v)
    {
        for (var i = 0; i < 4; i++)
        {
            _diplomacyLog ^= (byte)(v >> (i * 8));
            _diplomacyLog *= 1099511628211UL;
        }
    }

    /// <summary>Credits received from another player: the receiver's income category 2 (+0x08), not shown in the window.</summary>
    private void CountReceived(int player, int amount) => Stats(player).MoneyReceived += amount;

    /// <summary>A unit given away (+0x68) and received as a gift (+0x5C); neither is in the score.</summary>
    private void CountGift(int from, int to)
    {
        Stats(from).UnitsGivenAway++;
        Stats(to).UnitsReceivedAsGift++;
    }

    /// <summary>The diplomacy state for the state hash: 0 (left out) until a diplomacy command changed something.</summary>
    private ulong DiplomacyHash()
    {
        if (_diplomacyActions == 0)
            return 0;
        var hash = _diplomacyLog ^ (ulong)_diplomacyActions;
        void Mix(int v)
        {
            hash ^= (uint)v;
            hash *= 1099511628211UL;
        }

        foreach (var (from, to) in _allianceRequests)
        {
            Mix(from);
            Mix(to);
        }

        if (_scripting != null)
        {
            foreach (var (from, to, relation) in _scripting.Relations)
            {
                Mix(from);
                Mix(to);
                Mix((int)relation);
            }
        }

        return hash == 0 ? 1 : hash;
    }

    // ---------------------------------------------------------------- snapshots

    private void CaptureDiplomacy(WorldSnapshot snapshot)
    {
        if (_diplomacyActions == 0 && _allianceRequests.Count == 0)
            return;
        snapshot.Diplomacy = new DiplomacySnapshot
        {
            Relations = _scripting?.Relations.Select(r => new[] { r.From, r.To, (int)r.Relation }).ToList() ?? [],
            Requests = _allianceRequests.Select(r => new[] { r.From, r.To }).ToList(),
            Actions = _diplomacyActions,
            Log = _diplomacyLog,
        };
    }

    /// <summary>Only an exact snapshot of this world (<see cref="WorldSnapshot.ExactVersion"/>) brings its diplomacy back; carried units do not.</summary>
    private void RestoreDiplomacy(WorldSnapshot snapshot, bool exact)
    {
        if (!exact || snapshot.Diplomacy is not { } diplomacy)
            return;
        Scripting.ClearRelations();
        foreach (var entry in diplomacy.Relations)
        {
            if (entry is [var from, var to, var relation] && Enum.IsDefined(typeof(Relation), relation))
                Scripting.SetRelation(from, to, (Relation)relation);
        }

        _allianceRequests.Clear();
        foreach (var entry in diplomacy.Requests)
        {
            if (entry is [var from, var to] && !_allianceRequests.Contains((from, to)))
                _allianceRequests.Add((from, to));
        }

        _diplomacyActions = diplomacy.Actions;
        _diplomacyLog = diplomacy.Log;
        // The captured grid (and the dark vehicles) already reflect the captured relations, and the straight run keeps them
        // until its next vision pass: the flag stays as RestoreActivities set it (an exact snapshot is guaranteed here).
        _visionDirty = snapshot.VisionDirty;
    }
}
