using Earth2150.Formats.Par;

namespace Earth2150.UI.Designer;

/// <summary>One slot of a design: a weapon or equipment part, optionally with a sub-part on the part's own sub-slot.</summary>
public sealed record DesignMount(string Part, string? Sub = null)
{
    public override string ToString() => Sub == null ? Part : $"{Part}@{Sub}";
}

/// <summary>
/// A unit design in the objdef.txt blueprint notation "CHASSIS # PART@SUB PART ...": mount i sits on chassis slot i,
/// "@" puts a sub-part on the part's own sub-slot. Trailing slots may stay empty.
/// </summary>
public sealed record DesignBlueprint(string Chassis, IReadOnlyList<DesignMount> Mounts)
{
    public static DesignBlueprint Parse(string blueprint)
    {
        var parts = blueprint.Split('#', 2);
        var mounts = parts.Length < 2
            ? []
            : parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(m => m.Split('@'))
                .Select(m => new DesignMount(m[0], m.Length > 1 ? m[1] : null))
                .ToList();
        return new DesignBlueprint(parts[0].Trim(), mounts);
    }

    public override string ToString() => Mounts.Count == 0 ? Chassis : $"{Chassis} # {string.Join(' ', Mounts)}";
}

/// <summary>Why a blueprint is not a legal design (see <see cref="DesignRules.Check"/>).</summary>
public enum DesignProblem
{
    UnknownChassis,
    /// <summary>Not a unit with weapon/equipment slots (builders, harvesters, transporters, buildings, ...).</summary>
    NotDesignable,
    /// <summary>A slotted chassis needs a part on its first slot.</summary>
    EmptyMainSlot,
    TooManyMounts,
    UnknownPart,
    /// <summary>Not a part: no weapon or equipment with a plug, or a neutral part (upgrade copulas).</summary>
    NotAPart,
    WrongFaction,
    /// <summary>The part's plug shares no connector bit with the slot (Air excluded).</summary>
    DoesNotFit,
    /// <summary>A sub-part on a part that has no sub-slot, or more than one sub-part on a slot.</summary>
    NoSubSlot,
    /// <summary>The sub-part does not fit the part's sub-slot, or carries a sub-slot itself.</summary>
    SubDoesNotFit,
    /// <summary>Chassis or part needs a research topic that can never be researched (NOT_FOR_BUILD, game-mode gates).</summary>
    NeverAvailable,
}

/// <summary>One problem of a checked blueprint; <see cref="Slot"/> is -1 for the chassis.</summary>
public readonly record struct DesignIssue(DesignProblem Problem, int Slot, string Entity);

/// <summary>
/// The unit designer's rules (EFTBP "Konstruktionszentrum"), derived from the original parameters only, without Godot
/// or HUD state, so the simulation can adopt them later:
/// <list type="bullet">
/// <item>Designable chassis: units of group Vehicle (Vehicle and Sapper kinds) with at least one slot mask, a price and a
/// research chain without NOT_FOR_BUILD/game-mode gates. Their slot masks are Slot1Type..Slot4Type; the leading
/// non-zero masks are the slots.</item>
/// <item>Parts: weapons and equipment of the chassis' faction. A part fits a slot when its plug mask and the slot
/// mask share a bit other than 0x1. Bit 0x1 marks the air domain (every air slot and air part carries it), so it alone
/// would put bombs on light helicopters and light air guns on bombers.</item>
/// <item>Sub-parts: a part with a sub-slot mask (heavy cannons, heavy lasers, ...) can carry one part that fits it and
/// has no sub-slot of its own (banners, small turrets).</item>
/// <item>Tower weapons (EDC*, UCSC*, LCC*) and building equipment (radar, shadow generator, solar cell) plug only into
/// building connectors, so no unit slot takes them. The one exception, EDCANTI (plug 0x800), needs RES_ED_WNR, which
/// lies behind RES_ED_NOT_FOR_BUILD like EDWANTI's.</item>
/// <item>Upgrade lines: each PAR group holds one chassis or weapon line in upgrade order (EDUST1-3, EDWSR1-3); the
/// designer offers the newest researched member.</item>
/// </list>
/// Every objdef.txt sample loadout passes <see cref="Check"/> (structurally; the mission-only ones are NeverAvailable).
/// </summary>
public sealed class DesignRules
{
    /// <summary>Connector bit shared by every air slot and air part (EarthTool: "Air").</summary>
    public const uint AirBit = 0x1;

    private readonly Dictionary<int, bool> _reachable = [];
    private readonly Dictionary<ParFaction, IReadOnlyList<ParEntity>> _chassis = [];
    private readonly Dictionary<ParFaction, IReadOnlyList<ParEntity>> _parts = [];

    public DesignRules(ParDatabase rules) => Rules = rules;

    public ParDatabase Rules { get; }

    /// <summary>Whether a plug mask fits a slot (or sub-slot) mask: a shared connector bit other than <see cref="AirBit"/>.</summary>
    public static bool Fits(uint plug, uint slot) => (plug & slot & ~AirBit) != 0;

    /// <summary>Slot masks of a chassis: the leading non-zero Slot1Type..Slot4Type values.</summary>
    public static IReadOnlyList<uint> SlotsOf(ParEntity chassis) => chassis.Slots.TakeWhile(s => s != 0).ToArray();

    // ------------------------------------------------------------------ availability

    /// <summary>
    /// Whether an entity can ever become available: every research topic in its chain can be researched (no
    /// self-referencing gate such as RES_ED_NOT_FOR_BUILD or RES_CAMPAIGN_ONLY on the way).
    /// </summary>
    public bool Reachable(ParEntity entity) => entity.RequiredResearch.All(ResearchReachable);

    private bool ResearchReachable(int id)
    {
        if (_reachable.TryGetValue(id, out var known))
            return known;
        _reachable[id] = false; // cycle guard
        var research = Rules.FindResearch(id);
        var ok = research != null && !research.IsSelfReferencing && research.RequiredResearch.Where(r => r != id).All(ResearchReachable);
        _reachable[id] = ok;
        return ok;
    }

    // ------------------------------------------------------------------ chassis and parts

    /// <summary>A unit with slots: the structural part of <see cref="IsDesignable"/>.</summary>
    public static bool HasSlots(ParEntity chassis) =>
        chassis is { Category: ParCategory.Unit, Kind: ParEntityKind.Vehicle or ParEntityKind.Sapper } && SlotsOf(chassis).Count > 0;

    /// <summary>A chassis the designer offers: slotted unit, has a price, research chain can be completed.</summary>
    public bool IsDesignable(ParEntity chassis) => HasSlots(chassis) && (chassis.Cost ?? 0) > 0 && Reachable(chassis);

    /// <summary>Designable chassis of a faction (every upgrade level) in PAR order.</summary>
    public IReadOnlyList<ParEntity> Chassis(ParFaction faction)
    {
        if (!_chassis.TryGetValue(faction, out var list))
            _chassis[faction] = list = Rules.Entities.Where(e => e.Faction == faction && IsDesignable(e)).ToArray();
        return list;
    }

    /// <summary>
    /// A weapon or equipment part: has a plug and belongs to a faction (the neutral upgrade copulas are building parts).
    /// Parts that plug only into building connectors (tower weapons, radars, solar cells) never fit a unit slot.
    /// </summary>
    public static bool IsPart(ParEntity entity) =>
        entity.PlugType is > 0 && entity.Faction != ParFaction.Neutral && entity.Category is ParCategory.Weapon or ParCategory.Equipment;

    /// <summary>All parts of a faction that can ever be built, in PAR order.</summary>
    public IReadOnlyList<ParEntity> Parts(ParFaction faction)
    {
        if (!_parts.TryGetValue(faction, out var list))
            _parts[faction] = list = Rules.Entities.Where(e => e.Faction == faction && IsPart(e) && Reachable(e)).ToArray();
        return list;
    }

    /// <summary>Parts that fit slot <paramref name="slot"/> of a chassis (same faction, buildable), in PAR order.</summary>
    public IReadOnlyList<ParEntity> PartsFor(ParEntity chassis, int slot)
    {
        var slots = SlotsOf(chassis);
        if (slot < 0 || slot >= slots.Count)
            return [];
        return Parts(chassis.Faction).Where(p => Fits(p.PlugType!.Value, slots[slot])).ToArray();
    }

    /// <summary>Parts that fit a part's sub-slot: same faction, no sub-slot of their own. Empty if it has no sub-slot.</summary>
    public IReadOnlyList<ParEntity> SubPartsFor(ParEntity part)
    {
        var subSlot = part.SubSlotType ?? 0;
        if (subSlot == 0)
            return [];
        return Parts(part.Faction).Where(p => Fits(p.PlugType!.Value, subSlot) && (p.SubSlotType ?? 0) == 0).ToArray();
    }

    // ------------------------------------------------------------------ upgrade lines

    /// <summary>
    /// Upgrade line of a chassis or part: the members of its PAR group in order (EDUST1, EDUST2, EDUST3). Upgrades
    /// within a line keep slots and plug types; each needs its own research.
    /// </summary>
    public IReadOnlyList<ParEntity> Line(ParEntity entity)
    {
        var group = entity.GroupIndex >= 0 && entity.GroupIndex < Rules.Groups.Count ? Rules.Groups[entity.GroupIndex] : null;
        var line = group?.Entities.Where(e => e.Kind == entity.Kind && e.Faction == entity.Faction).ToArray();
        return line is { Length: > 0 } ? line : [entity];
    }

    /// <summary>Newest member of the entity's line that <paramref name="available"/> accepts, else the line's first member.</summary>
    public ParEntity Best(ParEntity entity, Func<ParEntity, bool> available)
    {
        var line = Line(entity);
        return line.LastOrDefault(available) ?? line[0];
    }

    /// <summary>One entry per upgrade line (its first member), keeping the order of <paramref name="entities"/>.</summary>
    public IReadOnlyList<ParEntity> LineHeads(IEnumerable<ParEntity> entities) =>
        entities.GroupBy(e => (e.GroupIndex, e.Kind)).Select(g => Line(g.First())[0]).ToArray();

    // ------------------------------------------------------------------ shields

    /// <summary>
    /// Shield generators a chassis can carry: its faction's SMALL/MEDIUM/BIG generator line (from ShieldGeneratorId) up to
    /// MaxShieldUpgrade (0 small, 1 medium, 2 big; -1 none). The original designer offered them as a choice; the
    /// blueprint notation has no place for them yet.
    /// </summary>
    public IReadOnlyList<ParEntity> ShieldOptions(ParEntity chassis)
    {
        if (chassis.ShieldGeneratorId is not { } id || Rules.Find(id) is not { } generator)
            return [];
        var max = (int)(chassis.Model as EarthTool.PAR.Models.Abstracts.EquipableEntity)!.MaxShieldUpgrade;
        return max < 0 ? [] : Line(generator).Take(max + 1).ToArray();
    }

    // ------------------------------------------------------------------ checking

    /// <summary>
    /// Problems of a blueprint; empty when it is a legal design. With <paramref name="requireAvailable"/> the chassis and
    /// every part must also be buildable at some point (research chain without gates, chassis with a price).
    /// </summary>
    public IReadOnlyList<DesignIssue> Check(string blueprint, bool requireAvailable = true)
    {
        var issues = new List<DesignIssue>();
        var design = DesignBlueprint.Parse(blueprint);
        var chassis = Rules.Find(design.Chassis);
        if (chassis == null)
            return [new DesignIssue(DesignProblem.UnknownChassis, -1, design.Chassis)];
        if (!HasSlots(chassis))
            return [new DesignIssue(DesignProblem.NotDesignable, -1, chassis.Name)];
        if (requireAvailable && !IsDesignable(chassis))
            issues.Add(new DesignIssue(DesignProblem.NeverAvailable, -1, chassis.Name));

        var slots = SlotsOf(chassis);
        if (design.Mounts.Count == 0)
            issues.Add(new DesignIssue(DesignProblem.EmptyMainSlot, 0, chassis.Name));
        if (design.Mounts.Count > slots.Count)
            issues.Add(new DesignIssue(DesignProblem.TooManyMounts, slots.Count, chassis.Name));

        var raw = blueprint.Split('#', 2) is { Length: 2 } split ? split[1].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        for (var slot = 0; slot < design.Mounts.Count && slot < slots.Count; slot++)
        {
            var mount = design.Mounts[slot];
            if (CheckPart(mount.Part, chassis.Faction, requireAvailable, slot, issues) is not { } part)
                continue;
            if (!Fits(part.PlugType!.Value, slots[slot]))
                issues.Add(new DesignIssue(DesignProblem.DoesNotFit, slot, part.Name));
            if (raw[slot].Count(c => c == '@') > 1)
                issues.Add(new DesignIssue(DesignProblem.NoSubSlot, slot, raw[slot]));
            if (mount.Sub == null)
                continue;
            if ((part.SubSlotType ?? 0) == 0)
            {
                issues.Add(new DesignIssue(DesignProblem.NoSubSlot, slot, part.Name));
                continue;
            }

            if (CheckPart(mount.Sub, chassis.Faction, requireAvailable, slot, issues) is { } sub &&
                (!Fits(sub.PlugType!.Value, part.SubSlotType!.Value) || (sub.SubSlotType ?? 0) != 0))
                issues.Add(new DesignIssue(DesignProblem.SubDoesNotFit, slot, sub.Name));
        }

        return issues;
    }

    public bool IsLegal(string blueprint, bool requireAvailable = true) => Check(blueprint, requireAvailable).Count == 0;

    private ParEntity? CheckPart(string name, ParFaction faction, bool requireAvailable, int slot, List<DesignIssue> issues)
    {
        var part = Rules.Find(name);
        if (part == null)
        {
            issues.Add(new DesignIssue(DesignProblem.UnknownPart, slot, name));
            return null;
        }

        if (!IsPart(part))
        {
            issues.Add(new DesignIssue(DesignProblem.NotAPart, slot, name));
            return null;
        }

        if (part.Faction != faction)
            issues.Add(new DesignIssue(DesignProblem.WrongFaction, slot, name));
        if (requireAvailable && !Reachable(part))
            issues.Add(new DesignIssue(DesignProblem.NeverAvailable, slot, name));
        return part;
    }
}
