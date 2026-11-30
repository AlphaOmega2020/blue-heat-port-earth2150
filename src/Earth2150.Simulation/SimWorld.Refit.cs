using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// What repair units do besides repairing, and the refitting of buildings' weapons, as Earth2150.exe does it (read
/// 2026-10-22, addresses in docs/formats/PAR.md "Repair units: take-over, repaint, upgrade"):
/// <list type="bullet">
/// <item><b>Take-over</b> (Convert, "Übernahme"): a repair unit with RepairerCapabilities 0x4 (units) or 0x8 (buildings)
/// takes over an enemy or neutral entity whose electronics are knocked out (disabled by ion or electro hits, 0x531160).
/// It works next to it for <see cref="RepairStats.CaptureTicks"/> (field 23: 50, UPG1 25) while the target stays
/// disabled; then the target changes owner and its electronics are cleared (0x52F6C0, 0x410200). Free of charge.</item>
/// <item><b>Repaint</b>: capability 0x10 gives an own or allied entity the side colour of another player slot after
/// <see cref="RepairStats.RepaintTicks"/> (field 24: 50, UPG1 20). Only the colour changes.</item>
/// <item><b>Upgrade</b>: capability 0x20 (only the UPG1 repairers) refits an own entity (only the owner's, 0x531330) after
/// <see cref="RepairStats.UpgradeTicks"/> (field 25: 100, UPG1 70): the chassis becomes the best of its line the owner
/// has researched (free; hit points keep their share, 0x411CE0), then the shield generator (the price difference,
/// 0x411B30), then every weapon and equipment part (half the new part's price each, 0x4113B0). A part the owner cannot pay for is left as
/// it is. Which parts it changes are the repair unit's toggles (<see cref="Unit.UpgradeParts"/>, all on by default).</item>
/// <item><b>Buildings</b> change the weapon on a hard point ("Waffenwechsel", 0x410D60: the new weapon's price, half for
/// a better one of the same line) or upgrade all their weapons ("Waffenupgrade", 0x4113B0). The new weapon is built under
/// an upgrade copula for its TimeOfBuild (0x550DB0); the hard point is unarmed meanwhile.</item>
/// </list>
/// Everything iterates in id order and uses integers only (deterministic).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>
    /// Rules of chassis, buildings, weapons and equipment for refitting: their upgrade lines, prices and build times, hard
    /// points and plugs. Set by the game layer from the original parameters; must be a pure function of the id so all
    /// peers agree. Without it nothing can be upgraded or rearmed (take-over and repaint still work).
    /// </summary>
    public Func<string, PartInfo?>? PartResolver { get; set; }

    private readonly Dictionary<string, PartInfo?> _parts = new(StringComparer.Ordinal);

    private PartInfo? PartOf(string id)
    {
        if (PartResolver == null || id.Length == 0)
            return null;
        if (!_parts.TryGetValue(id, out var part))
            _parts[id] = part = PartResolver(id);
        return part;
    }

    // ---------------------------------------------------------------- queries (also for the HUD and the AI)

    /// <summary>
    /// Whether a repair unit may take over <paramref name="target"/>: an enemy or neutral player's unit or building (not
    /// an ally's, not a neutral entity), disabled, of a kind its equipment takes over (0x531160 accepts a building also
    /// when the equipment only takes over units). Works and aircraft are not taken over.
    /// </summary>
    public bool CanCapture(Unit repairer, Unit target)
    {
        if (repairer.Stats.Repair is not { } repair || !target.IsAlive || target.Id == repairer.Id || target.UnderConstruction ||
            target.Stats.Works != WorksKind.None || target.IsAircraft || target.Stats.TransportCapacity > 0)
            return false;
        if (target.Owner == NeutralOwner || repairer.Owner == NeutralOwner || target.Owner == repairer.Owner || Allied(repairer.Owner, target.Owner))
            return false;
        return target.IsDisabled && ((target.IsStructure && repair.CapturesBuildings) || repair.CapturesUnits);
    }

    /// <summary>Whether a repair unit may repaint <paramref name="target"/> at all: an own or allied entity (0x531280).</summary>
    public bool CanRepaint(Unit repairer, Unit target) =>
        repairer.Stats.Repair is { Repaints: true } && target.IsAlive && target.Id != repairer.Id && !target.UnderConstruction &&
        target.Stats.Works == WorksKind.None && target.Owner != NeutralOwner && (target.Owner == repairer.Owner || Allied(repairer.Owner, target.Owner));

    /// <summary>The side colour (player slot) a repair unit repaints in.</summary>
    public int RepaintColorOf(Unit repairer) => repairer.RepaintColor >= 0 ? repairer.RepaintColor : DefaultRepaintColor(repairer.Owner);

    /// <summary>
    /// The player slots a repair unit can repaint in: 0 up to the highest slot of a player in the game (the original's
    /// SetRepaintSideColor accepts up to the last used player slot, 0x5316D0).
    /// </summary>
    public int MaxSideColor()
    {
        var max = 0;
        foreach (var id in _players.Keys)
            max = System.Math.Max(max, id);
        foreach (var unit in _units)
            max = System.Math.Max(max, unit.Owner);
        return System.Math.Clamp(max, 0, 15);
    }

    /// <summary>The repaint colour a repair unit starts with: the slot after its owner's (the repairer script's Initialize).</summary>
    private int DefaultRepaintColor(int owner) => owner < 0 ? 0 : (owner + 1) % (MaxSideColor() + 1);

    /// <summary>
    /// Whether a repair unit may upgrade <paramref name="target"/>: its own (not an ally's) finished entity that has a
    /// part the repair unit's toggles cover and its owner has researched something better for (0x531330).
    /// </summary>
    public bool CanUpgrade(Unit repairer, Unit target) =>
        repairer.Stats.Repair is { Upgrades: true } && target.IsAlive && target.Id != repairer.Id && !target.UnderConstruction &&
        target.Stats.Works == WorksKind.None && target.Owner == repairer.Owner && !target.IsRefitting &&
        UpgradeSteps(target, repairer.UpgradeParts).Count > 0;

    /// <summary>One change an upgrade makes: the chassis, the shield generator, or the part at <paramref name="Slot"/>/<paramref name="Index"/> (0 main, 1 sub).</summary>
    public sealed record UpgradeStep(UpgradeParts Part, int Slot, int Index, string? From, string To, int Cost);

    /// <summary>
    /// What an upgrade of <paramref name="target"/> would change with <paramref name="parts"/>, in the original's order
    /// (chassis, shield, weapons by hard point), with each step's price; empty when nothing is better.
    /// </summary>
    public IReadOnlyList<UpgradeStep> UpgradeSteps(Unit target, UpgradeParts parts)
    {
        var steps = new List<UpgradeStep>();
        if (target.Owner == NeutralOwner || PartResolver == null)
            return steps;
        var blueprint = BlueprintParts.Parse(target.TypeId);
        if (parts.HasFlag(UpgradeParts.Chassis) && BetterOfLine(target.Owner, blueprint.Chassis) is { } chassis)
            steps.Add(new UpgradeStep(UpgradeParts.Chassis, -1, 0, blueprint.Chassis, chassis.Id, 0)); // the chassis is free (0x411CE0)
        // Buildings too: they carry the same generators (ShieldGeneratorId, MaxShieldUpgrade 2; 0x410CF0 is the entities' common code).
        if (parts.HasFlag(UpgradeParts.Shield) && BestShield(target.Owner, target.Stats) is { } shield &&
            shield.Level > (target.ShieldGenerator?.Level ?? -1))
            steps.Add(new UpgradeStep(UpgradeParts.Shield, -1, 0, target.ShieldGenerator?.Id, shield.Id,
                System.Math.Max(shield.Cost - (target.ShieldGenerator?.Cost ?? 0), 0)));
        if (parts.HasFlag(UpgradeParts.Weapons))
        {
            for (var slot = 0; slot < blueprint.Mounts.Count; slot++)
            {
                var mount = blueprint.Mounts[slot];
                for (var index = 0; index < mount.Count; index++)
                {
                    // Every mounted part with a better one researched: weapons and equipment alike (0x411280 checks each slot's
                    // object against the researched parts; only upgrade copulas are skipped, 0x41149A).
                    if (BetterOfLine(target.Owner, mount[index]) is not { } better)
                        continue;
                    steps.Add(new UpgradeStep(UpgradeParts.Weapons, slot, index, mount[index], better.Id, better.Cost / 2)); // half price (0x4114EB)
                }
            }
        }

        return steps;
    }

    /// <summary>The best member of a part's line the player has researched, when it comes after the part; else null.</summary>
    private PartInfo? BetterOfLine(int player, string id)
    {
        if (PartOf(id) is not { } part || part.Line.Count < 2)
            return null;
        var current = -1;
        for (var i = 0; i < part.Line.Count; i++)
        {
            if (string.Equals(part.Line[i], id, StringComparison.Ordinal))
                current = i;
        }

        for (var i = part.Line.Count - 1; i > current && current >= 0; i--)
        {
            if (PartOf(part.Line[i]) is { } candidate && MeetsRequirements(player, candidate.RequiredResearch))
                return candidate;
        }

        return null;
    }

    /// <summary>Own or allied by script relation (a player is its own ally; neutral entities have no allies).</summary>
    private bool Allied(int a, int b) =>
        a != NeutralOwner && b != NeutralOwner && (a == b || (_scripting != null && _scripting.GetRelation(a, b) == Relation.Ally));

    /// <summary>The hard points of a building (its rules' slot masks); empty without <see cref="PartResolver"/>.</summary>
    public IReadOnlyList<uint> HardPointsOf(Unit building) => PartOf(BlueprintParts.Parse(building.TypeId).Chassis)?.Slots ?? [];

    /// <summary>Whether a part plugs into a hard point (the designer's rule: the masks share a bit other than the air bit).</summary>
    public static bool Fits(uint plug, uint slot) => (plug & slot & ~1u) != 0;

    /// <summary>
    /// The price of putting <paramref name="parts"/> on hard point <paramref name="slot"/> of a building: each new part's
    /// price, half for a part of the same line as the one it replaces (0x410D60); 0 for unchanged parts.
    /// </summary>
    public int WeaponChangeCost(Unit building, int slot, IReadOnlyList<string> parts)
    {
        var current = BlueprintParts.Parse(building.RefitBlueprint ?? building.TypeId).At(slot); // what a change under way leaves
        var cost = 0;
        for (var i = 0; i < parts.Count; i++)
        {
            var old = i < current.Count ? current[i] : null;
            if (old == parts[i] || PartOf(parts[i]) is not { } part)
                continue;
            var sameLine = old != null && part.Line.Contains(old, StringComparer.Ordinal);
            cost += sameLine ? part.Cost / 2 : part.Cost;
        }

        return cost;
    }

    // ---------------------------------------------------------------- commands

    private void ApplyRefit(Command command)
    {
        switch (command)
        {
            case CaptureCommand capture when Find(capture.TargetUnitId) is { IsAlive: true } target:
                foreach (var unit in OwnedUnits(capture.Player, capture.UnitIds))
                {
                    if (CanCapture(unit, target))
                        StartOperation(unit, target, RepairOperation.Capture);
                }

                break;

            case SetAutoCaptureCommand auto:
                foreach (var unit in OwnedUnits(auto.Player, auto.UnitIds))
                {
                    if (unit.Stats.Repair != null)
                        unit.AutoCapture = auto.On;
                }

                break;

            case UpgradeUnitCommand upgrade when Find(upgrade.TargetUnitId) is { IsAlive: true } target:
                foreach (var unit in OwnedUnits(upgrade.Player, upgrade.UnitIds))
                {
                    if (CanUpgrade(unit, target))
                        StartOperation(unit, target, RepairOperation.Upgrade);
                }

                break;

            case SetUpgradePartsCommand parts:
                foreach (var unit in OwnedUnits(parts.Player, parts.UnitIds))
                {
                    if (unit.Stats.Repair != null)
                        unit.UpgradeParts = parts.Parts & UpgradeParts.All;
                }

                break;

            case RepaintCommand repaint when Find(repaint.TargetUnitId) is { IsAlive: true } target:
                foreach (var unit in OwnedUnits(repaint.Player, repaint.UnitIds))
                {
                    if (CanRepaint(unit, target) && target.ColorOwner != RepaintColorOf(unit))
                        StartOperation(unit, target, RepairOperation.Repaint);
                }

                break;

            case SetRepaintColorCommand color:
                foreach (var unit in OwnedUnits(color.Player, color.UnitIds))
                {
                    if (unit.Stats.Repair is { Repaints: true } && color.Color >= 0 && color.Color <= MaxSideColor())
                        unit.RepaintColor = color.Color;
                }

                break;

            case ChangeWeaponCommand change when Find(change.StructureId) is { IsAlive: true, IsStructure: true, UnderConstruction: false } building &&
                                                 building.Owner == change.Player:
                ChangeWeapon(building, change.Slot, change.Parts);
                break;

            case UpgradeAllWeaponsCommand upgradeAll when Find(upgradeAll.StructureId) is { IsAlive: true, IsStructure: true, UnderConstruction: false } building &&
                                                          building.Owner == upgradeAll.Player:
                if (!building.IsRefitting)
                    ApplyUpgrade(building, UpgradeParts.Weapons, 0);
                break;

            case SetBuildingShieldCommand shield when Find(shield.StructureId) is { IsAlive: true, IsStructure: true, UnderConstruction: false } building &&
                                                      building.Owner == shield.Player && building.Stats.Works == WorksKind.None:
                SetBuildingShield(building, shield.Level);
                break;
        }
    }

    /// <summary>Sends a repair unit to take over, repaint or upgrade a target (it drives next to it first).</summary>
    private void StartOperation(Unit unit, Unit target, RepairOperation operation)
    {
        StartRepair(unit, target);
        unit.RepairOperation = operation;
    }

    /// <summary>Whether a repair unit's current operation on <paramref name="target"/> can go on.</summary>
    private bool OperationValid(Unit unit, Unit target) => unit.RepairOperation switch
    {
        RepairOperation.Capture => CanCapture(unit, target),
        RepairOperation.Repaint => CanRepaint(unit, target) && target.ColorOwner != RepaintColorOf(unit),
        RepairOperation.Upgrade => CanUpgrade(unit, target),
        _ => CanRepair(unit, target) && RepairNeeded(target), // the launch's repair rule (SimWorld.Rules)
    };

    /// <summary>
    /// A repair unit next to its target works on a take-over, repaint or upgrade: after the operation's time it is done
    /// (the original's convert, repaint and upgrade states count the time down while the target stays valid).
    /// </summary>
    private void WorkOnTarget(Unit unit, Unit target)
    {
        var repair = unit.Stats.Repair!;
        var ticks = unit.RepairOperation switch
        {
            RepairOperation.Capture => repair.CaptureTicks,
            RepairOperation.Repaint => repair.RepaintTicks,
            _ => repair.UpgradeTicks,
        };
        if (++unit.RepairTicks < System.Math.Max(ticks, 1))
            return;
        unit.RepairTicks = 0;
        switch (unit.RepairOperation)
        {
            case RepairOperation.Capture:
                Capture(target, unit.Owner, unit.Id);
                break;
            case RepairOperation.Repaint:
                target.SideColor = RepaintColorOf(unit) == target.Owner ? -1 : RepaintColorOf(unit);
                _events.Add(new UnitRepainted(Tick, unit.Id, target.Id, target.ColorOwner));
                break;
            case RepairOperation.Upgrade:
                ApplyUpgrade(target, unit.UpgradeParts, unit.Id);
                // The repairer script upgrades again while the target can still be upgraded (a part it could not pay for).
                if (CanUpgrade(unit, target))
                    return;
                break;
        }

        unit.Order = UnitOrder.Idle;
        unit.RepairTargetId = 0;
        unit.RepairOperation = RepairOperation.Repair;
        unit.Path.Clear();
    }

    /// <summary>
    /// The nearest enemy entity a repair unit can take over within its sight (the shipped repairer script searches its
    /// sight range for enemies, BuildTargetsArray(13, 1, 15), and takes the first CanBeConverted one), or null. Like every
    /// BuildTargetsArray search (0x4136B0) it keeps only what the repairer's side sees: not past the fog, a shadow generator
    /// or, at night, a dark vehicle (SimWorld.Behaviour SearchRadius).
    /// </summary>
    private Unit? FindCaptureTarget(Unit repairer)
    {
        Unit? best = null;
        var radius = SearchRadius(repairer);
        var bestDistance = radius * radius;
        foreach (var other in _units)
        {
            if (other.Layer != repairer.Layer || !other.IsDisabled || !AreHostile(repairer.Owner, other.Owner) || !CanCapture(repairer, other) ||
                !IsVisibleTo(repairer.Owner, other))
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

    // ---------------------------------------------------------------- effects

    /// <summary>
    /// Gives <paramref name="target"/> to <paramref name="newOwner"/> (a take-over): it keeps its id, health and
    /// equipment, its electronics work again (0x410200), it wears its new owner's colour and stops what it was doing. A
    /// factory's queue is dropped. The receiver's statistics count it like a unit handed over (ChangePlayer).
    /// </summary>
    public void Capture(Unit target, int newOwner, int repairerId = 0)
    {
        var oldOwner = target.Owner;
        if (!target.IsAlive || oldOwner == newOwner)
            return;
        if (target.PlatoonId != 0)
            LeavePlatoon(target, died: false, silent: false); // a platoon belongs to one player (SimWorld.Platoons)
        RefundSupplyLoad(target); // a supply transporter's load goes back to the one who paid for it, as on a gift [port]
        LeavePad(target);
        target.Owner = newOwner;
        target.Electronics = 0;
        target.SideColor = -1;
        target.Order = UnitOrder.Idle;
        target.TargetId = 0;
        target.AttackOrderTargetId = 0;
        target.AttackMoving = false;
        target.ChasingLastSeen = false;
        target.Path.Clear();
        target.Harvest = HarvestState.Idle;
        target.RepairTargetId = 0;
        target.RepairOperation = RepairOperation.Repair;
        target.RepaintColor = -1;
        target.SupplyPhase = SupplyPhase.Idle;
        target.SupplyTargetId = 0;
        target.SupplyCenterId = 0;
        target.SupplyRequested = false;
        target.BuildTargetId = 0;
        target.PlannedBuild = null;
        // A taken-over unit keeps none of its old owner's orders (as on a gift, SimWorld.Diplomacy): a queued building would
        // otherwise start for the old owner on the unit's next tick.
        target.Behaviour.Queue.Clear();
        target.Behaviour.Recording.Clear();
        target.Behaviour.Repeat = false;
        target.SelfDestructTicks = 0;
        target.QueueInternal.Clear();
        target.ProductionProgress = Fix.Zero;
        target.ProductionPaid = false;
        target.ProductionShield = null;
        target.LimitReserved = 0;
        target.RallyPoint = null;
        target.SupplyQueue.Clear(); // a captured supply centre keeps no request of the old owner's units [port]
        target.PowerOff = false; // it reconnects in its new owner's power networks (SimWorld.Power)
        target.HeadquartersMode = HeadquartersMode.None;
        CountTransfer(target); // SimWorld.Statistics
        _events.Add(new UnitCaptured(Tick, repairerId, target.Id, oldOwner, newOwner));
    }

    /// <summary>
    /// Refits <paramref name="target"/>: the chassis (free), then the shield generator, then each weapon, every step that
    /// its owner can pay for. Units change at once; a building's weapons are built under upgrade copulas
    /// (<see cref="StartWeaponChange"/>). Returns what changed.
    /// </summary>
    private UpgradeParts ApplyUpgrade(Unit target, UpgradeParts parts, int repairerId)
    {
        var steps = UpgradeSteps(target, parts);
        if (steps.Count == 0)
            return UpgradeParts.None;
        var blueprint = BlueprintParts.Parse(target.TypeId);
        var done = UpgradeParts.None;
        var paid = 0;
        ShieldStats? shield = null;
        var changedSlots = new SortedSet<int>();
        foreach (var step in steps)
        {
            if (step.Cost > 0 && Player(target.Owner).Money < step.Cost)
                continue; // left as it is (the original tells its owner it lacks the money)
            switch (step.Part)
            {
                case UpgradeParts.Chassis:
                    blueprint.Chassis = step.To;
                    break;
                case UpgradeParts.Shield:
                    shield = Resolve(blueprint.ToString()).ShieldOptions.FirstOrDefault(s => s.Id == step.To) ??
                             target.Stats.ShieldOptions.FirstOrDefault(s => s.Id == step.To);
                    if (shield == null)
                        continue;
                    break;
                default:
                    var mount = blueprint.At(step.Slot).ToList();
                    mount[step.Index] = step.To;
                    blueprint.Set(step.Slot, mount);
                    changedSlots.Add(step.Slot);
                    break;
            }

            Player(target.Owner).Money -= step.Cost;
            paid += step.Cost;
            done |= step.Part;
        }

        if (done == UpgradeParts.None)
            return done;
        CountSpending(target.Owner, target.IsStructure ? Spending.Buildings : Spending.Units, paid); // categories 0xA / 0xB (0x4C9110)
        if (target.IsStructure && changedSlots.Count > 0 && CopulaBlueprint(target, blueprint.Chassis, changedSlots) is { } interim)
        {
            // A building's new shield works at once (0x411B30 fits it without a copula); its weapons come under copulas.
            if (shield != null)
                FitShield(target, target.Stats.ShieldOptions.FirstOrDefault(s => s.Id == shield.Id) ?? shield);
            StartWeaponChange(target, interim, blueprint.ToString(), changedSlots, paid);
            return done;
        }

        Refit(target, blueprint.ToString());
        if (shield != null) // the new generator comes charged (0x40D7D0: shield and maximum both ShieldValue)
            FitShield(target, target.Stats.ShieldOptions.FirstOrDefault(s => s.Id == shield.Id) ?? shield);

        _events.Add(new UnitUpgraded(Tick, repairerId, target.Id, done, paid));
        return done;
    }

    /// <summary>
    /// A building's shield generator (SetBuildingShieldCommand, the original's building command 0x11C → 0x411B30): the
    /// building's line of generators (its ShieldGeneratorId's SMALLGEN → MEDIUMGEN → BIGGEN up to MaxShieldUpgrade, the
    /// building's <see cref="UnitStats.ShieldOptions"/>), researched. It costs the price difference to the fitted one (a
    /// smaller one gives the difference back: 0x411BCC subtracts, 0x4C9110 takes the signed amount), spending category
    /// buildings; without the credits nothing happens and the owner is told. The generator works at once and comes charged
    /// (0x40D7D0). Level -1 removes it for nothing back (0x411C7D).
    /// </summary>
    private void SetBuildingShield(Unit building, int level)
    {
        if (level < 0)
        {
            if (building.ShieldGenerator == null)
                return;
            FitShield(building, null);
            _events.Add(new UnitUpgraded(Tick, 0, building.Id, UpgradeParts.Shield, 0));
            return;
        }

        if (building.Stats.ShieldOptions.FirstOrDefault(s => s.Level == level) is not { } option || building.ShieldGenerator?.Id == option.Id)
            return;
        if (!MeetsRequirements(building.Owner, option.RequiredResearch))
        {
            Reject(building.Owner, "research required");
            return;
        }

        var price = option.Cost - (building.ShieldGenerator?.Cost ?? 0);
        var player = Player(building.Owner);
        if (player.Money < price)
        {
            Reject(building.Owner, "not enough credits");
            return;
        }

        player.Money -= price;
        CountSpending(building.Owner, Spending.Buildings, price);
        FitShield(building, option);
        _events.Add(new UnitUpgraded(Tick, 0, building.Id, UpgradeParts.Shield, price));
    }

    /// <summary>
    /// A building's hard point gets new parts (ChangeWeaponCommand): paid at once, built under an upgrade copula for the
    /// new parts' build time. Rejected while another change is under way, for a hard point the building does not have,
    /// parts that do not fit or are not researched, or without the credits.
    /// </summary>
    private void ChangeWeapon(Unit building, int slot, string parts)
    {
        var hardPoints = HardPointsOf(building);
        if (slot < 0 || slot >= hardPoints.Count || hardPoints[slot] == 0)
            return;
        var names = parts.Split('@', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (names.Count > 0 && (PartOf(names[0]) is not { } main || !Fits(main.PlugType, hardPoints[slot])))
            return;
        foreach (var name in names)
        {
            if (PartOf(name) is not { } part || !MeetsRequirements(building.Owner, part.RequiredResearch))
            {
                Reject(building.Owner, "research required");
                return;
            }
        }

        // What the building ends with: a change under way counts as done (the dialog sends one command per hard point).
        var blueprint = BlueprintParts.Parse(building.RefitBlueprint ?? building.TypeId);
        var before = blueprint.At(slot).ToList();
        if (before.SequenceEqual(names, StringComparer.Ordinal))
            return;
        var cost = WeaponChangeCost(building, slot, names);
        if (Player(building.Owner).Money < cost)
        {
            Reject(building.Owner, "not enough credits");
            return;
        }

        Player(building.Owner).Money -= cost;
        CountSpending(building.Owner, Spending.Buildings, cost);
        blueprint.Set(slot, names);
        if (building.IsRefitting)
        {
            JoinWeaponChange(building, blueprint.ToString(), slot, before, names, cost);
            return;
        }

        if (names.Count > 0 && CopulaBlueprint(building, blueprint.Chassis, [slot]) is { } interim)
        {
            StartWeaponChange(building, interim, blueprint.ToString(), [slot], cost);
            return;
        }

        Refit(building, blueprint.ToString()); // removing a weapon, or a building without copulas: at once
        _events.Add(new UnitUpgraded(Tick, 0, building.Id, UpgradeParts.Weapons, cost));
    }

    /// <summary>
    /// A hard point changed while another change is under way: each hard point has a copula of its own (0x550DB0 counts
    /// per copula), so this one gets its copula too and the building is done when the longest is. A removal takes the
    /// weapon off at once.
    /// </summary>
    private void JoinWeaponChange(Unit building, string final, int slot, IReadOnlyList<string> before, IReadOnlyList<string> names, int cost)
    {
        var interim = BlueprintParts.Parse(building.TypeId);
        var time = 0;
        if (names.Count > 0 && CopulaBlueprint(building, interim.Chassis, [slot]) is { } withCopula)
        {
            for (var i = 0; i < names.Count; i++)
            {
                if (i >= before.Count || before[i] != names[i])
                    time += PartOf(names[i])?.BuildTicks ?? 0;
            }

            Refit(building, withCopula);
        }
        else
        {
            interim.Set(slot, names);
            Refit(building, interim.ToString());
        }

        building.RefitBlueprint = final;
        building.RefitTicks = System.Math.Max(building.RefitTicks, System.Math.Max(time, 1));
        _events.Add(new WeaponChangeStarted(Tick, building.Id, slot, cost, building.RefitTicks));
    }

    /// <summary>
    /// The building's blueprint while weapons are built on <paramref name="slots"/>: an upgrade copula on each of those
    /// hard points (the small one on a small hard point 0x10, the big one otherwise), or null when it has none.
    /// </summary>
    private string? CopulaBlueprint(Unit building, string chassis, IEnumerable<int> slots)
    {
        if (PartOf(chassis) is not { } rules || (rules.SmallCopula == null && rules.BigCopula == null))
            return null;
        var interim = BlueprintParts.Parse(building.TypeId);
        foreach (var slot in slots)
        {
            var mask = slot < rules.Slots.Count ? rules.Slots[slot] : 0;
            var copula = (mask & 0x10) != 0 ? rules.SmallCopula ?? rules.BigCopula : rules.BigCopula ?? rules.SmallCopula;
            interim.Set(slot, [copula!]);
        }

        return interim.ToString();
    }

    /// <summary>
    /// Starts a building's weapon change: the copulas cover the hard points (their old weapons are gone) until the new
    /// parts' build time is over (the longest of the hard points; the copulas work side by side).
    /// </summary>
    private void StartWeaponChange(Unit building, string interim, string final, IEnumerable<int> slots, int cost)
    {
        var finalParts = BlueprintParts.Parse(final);
        var currentParts = BlueprintParts.Parse(building.TypeId);
        var ticks = 0;
        foreach (var slot in slots)
        {
            var time = 0;
            var current = currentParts.At(slot);
            var next = finalParts.At(slot);
            for (var i = 0; i < next.Count; i++)
            {
                if (i < current.Count && current[i] == next[i])
                    continue;
                time += PartOf(next[i])?.BuildTicks ?? 0;
            }

            ticks = System.Math.Max(ticks, time);
        }

        Refit(building, interim);
        building.RefitBlueprint = final;
        building.RefitTicks = System.Math.Max(ticks, 1);
        _events.Add(new WeaponChangeStarted(Tick, building.Id, slots.FirstOrDefault(), cost, building.RefitTicks));
    }

    /// <summary>Counts down buildings' weapon changes and fits the new weapons when they are done.</summary>
    private void UpdateRefits()
    {
        foreach (var unit in _units)
        {
            if (unit.RefitBlueprint is not { } final || !unit.IsAlive || --unit.RefitTicks > 0)
                continue;
            unit.RefitTicks = 0;
            unit.RefitBlueprint = null;
            Refit(unit, final);
            _events.Add(new UnitUpgraded(Tick, 0, unit.Id, UpgradeParts.Weapons, 0));
        }
    }

    /// <summary>
    /// Gives an entity another blueprint: its rules change, hit points keep their share of the maximum (0x411CE0), a
    /// weapon that stays keeps its state, a new one on the same hard point takes over the rounds of the one it replaces
    /// (0x41177F) and the turret's direction. The shield generator stays when the new chassis offers it.
    /// </summary>
    private void Refit(Unit unit, string blueprint)
    {
        var stats = Resolve(blueprint);
        var oldMax = System.Math.Max(unit.MaxHp, 1);
        var oldWeapons = unit.Weapons;
        var typeChanged = !string.Equals(unit.TypeId, blueprint, System.StringComparison.Ordinal);
        unit.Retype(blueprint, stats);
        if (typeChanged)
            EndBeamsOf(unit);
        var newMax = System.Math.Max(unit.MaxHp, 1); // with the unit's own bonus (Unit.MaxHp)
        if (newMax != oldMax)
            unit.Hp = (int)System.Math.Clamp((long)unit.Hp * newMax / oldMax, 1, newMax);
        var weapons = new List<WeaponState>(stats.Weapons.Count);
        var perSlot = new Dictionary<int, int>();
        foreach (var weaponStats in stats.Weapons)
        {
            var index = perSlot.TryGetValue(weaponStats.Slot, out var n) ? n : 0;
            perSlot[weaponStats.Slot] = index + 1;
            var old = oldWeapons.Where(w => w.Stats.Slot == weaponStats.Slot).Skip(index).FirstOrDefault();
            var state = new WeaponState(weaponStats);
            if (old != null)
            {
                state.TurretYaw = old.TurretYaw;
                if (old.Stats.Id == weaponStats.Id)
                {
                    state.Cooldown = old.Cooldown;
                    state.Ammo = old.Ammo;
                    state.RechargeTicks = old.RechargeTicks;
                    // The same weapon keeps its pace: the wait for its look, its aim and a held beam (Combat.WeaponPace).
                    state.Wake = old.Wake;
                    state.Aimed = old.Aimed;
                    state.AimedAt = old.AimedAt;
                    state.AimFrom = old.AimFrom;
                    state.AimFromHeight = old.AimFromHeight;
                    state.AimTo = old.AimTo;
                    state.AimToHeight = old.AimToHeight;
                    state.BeamHold = old.BeamHold;
                    state.BeamTargetId = old.BeamTargetId;
                    // A type change has just ended every beam of the unit (EndBeamsOf), and CutBeamHold would not find the weapon of such a
                    // beam by its old index, which a removal below this hard point has shifted: a hold on a unit is cut here, and breaks off on
                    // the weapon's next update (0x4509FB), not after its full time without a beam: in this tick's when a command applied the
                    // refit (the mark by phase, BeamCutMark). A refit that keeps the type (a shield-only
                    // upgrade, a weapon change under a copula) leaves the beams alive, so their holds stay too.
                    if (typeChanged && state.BeamHold > 0 && state.BeamTargetId > 0)
                        state.BeamTargetId = BeamCutMark;
                }
                else if (old.Stats.NeedsSupply && weaponStats.NeedsSupply)
                {
                    state.Ammo = System.Math.Min(old.Ammo, weaponStats.MagazineSize);
                }
            }

            weapons.Add(state);
        }

        unit.Weapons = weapons;
        if (unit.ShieldGenerator is { } generator)
        {
            unit.ShieldGenerator = stats.ShieldOptions.FirstOrDefault(s => s.Id == generator.Id) ?? generator;
            unit.Shield = System.Math.Min(unit.Shield, unit.ShieldGenerator.Max);
        }
    }

    /// <summary>
    /// Ends every beam the unit has alight, at once (the beam's type check in BeamBroken would miss a type that came back to the
    /// one the beam was fired under, so the refit that changes the type decides here). Refit never runs inside UpdateProjectiles
    /// (it runs from commands, unit scripts and UpdateRefits, which all sit outside that loop), so removing from the list is safe.
    /// </summary>
    private void EndBeamsOf(Unit unit)
    {
        for (var i = 0; i < _projectiles.Count; i++)
        {
            var projectile = _projectiles[i];
            if (projectile.ShooterId != unit.Id || projectile.Flight != ShotFlight.Beam || projectile.Phase == WavePhase)
                continue;
            _events.Add(new BeamEnded(Tick, projectile.Id));
            ReturnStruck(projectile);
            _projectiles.RemoveAt(i--);
        }
    }

    private long RefitHash()
    {
        long hash = 0;
        foreach (var unit in _units)
        {
            if (unit.RepairOperation == RepairOperation.Repair && unit.AutoCapture && unit.UpgradeParts == UpgradeParts.All && unit.RepaintColor < 0 &&
                unit.SideColor < 0 && unit.RefitBlueprint == null)
                continue;
            hash = hash * 31 + unit.Id;
            hash = hash * 31 + (int)unit.RepairOperation;
            hash = hash * 31 + (unit.AutoCapture ? 1 : 0);
            hash = hash * 31 + (int)unit.UpgradeParts;
            hash = hash * 31 + unit.RepaintColor;
            hash = hash * 31 + unit.SideColor;
            hash = hash * 31 + unit.RefitTicks;
            hash = hash * 31 + StableHash(unit.RefitBlueprint);
        }

        return hash;
    }

    /// <summary>A string hash that is the same in every process (string.GetHashCode is randomised per process).</summary>
    private static int StableHash(string? text)
    {
        if (text == null)
            return 0;
        var hash = 17;
        foreach (var c in text)
            hash = hash * 31 + c;
        return hash;
    }
}
