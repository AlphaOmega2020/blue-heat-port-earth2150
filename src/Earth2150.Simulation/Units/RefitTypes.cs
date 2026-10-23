namespace Earth2150.Simulation.Units;

/// <summary>
/// What a repair unit does to its <see cref="Unit.RepairTargetId"/> (Earth2150.exe keeps it in the repairer's operation
/// byte +0x1A4: 1 repair, 2 convert, 3 repaint, 4 upgrade; see SimWorld.Refit and docs/formats/PAR.md "Repair units").
/// </summary>
public enum RepairOperation
{
    Repair,
    /// <summary>Take over a disabled enemy unit or building (the original's Convert, "Übernahme").</summary>
    Capture,
    /// <summary>Give an own or allied unit another side colour (the original's Repaint).</summary>
    Repaint,
    /// <summary>Refit an own unit or building with the best parts its owner has researched (the original's Upgrade).</summary>
    Upgrade,
}

/// <summary>
/// The parts a repair unit's upgrade changes (the original's toggles SetUpgradeWeapons, SetUpgradeChasis,
/// SetUpgradeShield; Earth2150.exe repairer flags +0x19C with the same bits, all set when the unit is made).
/// </summary>
[Flags]
public enum UpgradeParts
{
    None = 0,
    Weapons = 1,
    Chassis = 2,
    Shield = 4,
    All = Weapons | Chassis | Shield,
}

/// <summary>
/// Rules of one chassis, building, weapon or equipment for refitting (filled by the game layer from the original
/// parameters through <see cref="SimWorld.PartResolver"/>; must be a pure function of the id so every peer agrees).
/// </summary>
public sealed class PartInfo
{
    public required string Id { get; init; }
    /// <summary>The part's upgrade line in order (its PAR group, e.g. EDUST1, EDUST2, EDUST3), this part included.</summary>
    public IReadOnlyList<string> Line { get; init; } = [];
    public IReadOnlyList<int> RequiredResearch { get; init; } = [];
    /// <summary>Price in credits (the rules' Cost).</summary>
    public int Cost { get; init; }
    /// <summary>The rules' TimeOfBuild in ticks.</summary>
    public int BuildTicks { get; init; }
    /// <summary>Weapons and equipment: the connector they plug into (PlugType); 0 for chassis and buildings.</summary>
    public uint PlugType { get; init; }
    /// <summary>Chassis and buildings: their hard points (Slot1Type..Slot4Type masks, 0 = none).</summary>
    public IReadOnlyList<uint> Slots { get; init; } = [];
    /// <summary>Buildings: the upgrade copulas that cover a hard point while its weapon is changed (UpgradeCopulaSmallId/BigId), or null.</summary>
    public string? SmallCopula { get; init; }
    public string? BigCopula { get; init; }
    /// <summary>Weapons: the entity carries a weapon (banners, radars and other equipment do not).</summary>
    public bool IsWeapon { get; init; }
}

/// <summary>
/// A blueprint split into its chassis and hard-point mounts (the port's format "CHASSIS # A B@C D": one mount per hard
/// point in order, a sub-part after '@'; an empty hard point before a used one is written "-").
/// </summary>
public sealed class BlueprintParts
{
    /// <summary>Marks an empty hard point before a used one.</summary>
    public const string Empty = "-";

    public string Chassis { get; set; } = "";
    /// <summary>Per hard point: the parts mounted there (main part first, then its sub-part), empty when none.</summary>
    public List<List<string>> Mounts { get; } = [];

    public static BlueprintParts Parse(string blueprint)
    {
        var halves = blueprint.Split('#', 2);
        var parts = new BlueprintParts { Chassis = halves[0].Trim() };
        if (halves.Length > 1)
        {
            foreach (var mount in halves[1].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                parts.Mounts.Add(mount == Empty ? [] : mount.Split('@').Where(p => p.Length > 0).ToList());
        }

        return parts;
    }

    /// <summary>The parts on hard point <paramref name="slot"/> (empty when none).</summary>
    public IReadOnlyList<string> At(int slot) => slot >= 0 && slot < Mounts.Count ? Mounts[slot] : [];

    /// <summary>Sets the parts of a hard point (padding empty ones before it).</summary>
    public void Set(int slot, IReadOnlyList<string> parts)
    {
        while (Mounts.Count <= slot)
            Mounts.Add([]);
        Mounts[slot] = parts.ToList();
    }

    public BlueprintParts Copy()
    {
        var copy = new BlueprintParts { Chassis = Chassis };
        foreach (var mount in Mounts)
            copy.Mounts.Add(mount.ToList());
        return copy;
    }

    public override string ToString()
    {
        var used = Mounts.Count;
        while (used > 0 && Mounts[used - 1].Count == 0)
            used--;
        if (used == 0)
            return Chassis;
        return $"{Chassis} # {string.Join(' ', Mounts.Take(used).Select(m => m.Count == 0 ? Empty : string.Join('@', m)))}";
    }
}
