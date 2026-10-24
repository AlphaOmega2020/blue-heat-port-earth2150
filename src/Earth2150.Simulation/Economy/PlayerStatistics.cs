using System.Text.Json.Serialization;

namespace Earth2150.Simulation.Economy;

/// <summary>What a player spent credits on (the original's spending categories, see <see cref="PlayerStatistics"/>).</summary>
public enum Spending
{
    Buildings,
    Units,
    Research,
    Ammunition,
    /// <summary>Credits given to an ally (the original's "Credits gesendet", category 13; SimWorld.Diplomacy).</summary>
    Given,
    /// <summary>Credits sent to the home base (transport bases).</summary>
    SentToBase,
}

/// <summary>
/// One player's end-of-game statistics, counted by the simulation from what happens in it (see SimWorld.Statistics).
/// The original keeps the same counters in its player object: a record of 83 dwords at player+0x134 that the statistics
/// window copies at the end of the game (Earth2150.exe 0x4C93A0; the window reads it through 0x51F140). The record
/// offsets of each counter are given below; the window's rows, tabs and the score formula are in docs/ROADMAP.md
/// ("End-of-game statistics"). Credits are net of refunds (a cancelled order books its price back into its category, as
/// the original's refund 0x4C90D0 does). Deterministic and engine-agnostic; carried in world snapshots.
/// </summary>
public sealed class PlayerStatistics(int player)
{
    /// <summary>Experience levels the original counts units by (0..8).</summary>
    public const int ExperienceLevels = 9;

    private readonly SortedDictionary<int, int> _unitsDestroyed = new();
    private readonly SortedDictionary<int, int> _buildingsDestroyed = new();
    private readonly int[] _experience = new int[ExperienceLevels];

    public int Player { get; } = player;

    // ---- credits (record +0x00..+0x38)

    /// <summary>Credits refined into the player's account (+0x04, income category 1).</summary>
    public long Harvested { get; internal set; }

    /// <summary>Buildings: sites, walls, bridges and fences (+0x14, +0x1C, +0x24, +0x28, four building categories).</summary>
    public long BuildingsCost { get; internal set; }

    /// <summary>Units from factories, shield generators included (+0x18, +0x2C).</summary>
    public long UnitsCost { get; internal set; }

    /// <summary>Research topics (+0x20).</summary>
    public long ResearchCost { get; internal set; }

    /// <summary>Ammunition bought from supply (+0x30).</summary>
    public long AmmoCost { get; internal set; }

    /// <summary>Credits given to allies (+0x34, "Credits gesendet"; Earth2150.exe 0x4CA7C3, SimWorld.Diplomacy).</summary>
    public long MoneyGiven { get; internal set; }

    /// <summary>Credits received from allies (+0x08, income category 2, 0x4CA7F7; the window does not show it).</summary>
    public long MoneyReceived { get; internal set; }

    /// <summary>Credits sent to the home base (+0x38).</summary>
    public long SentToBase { get; internal set; }

    /// <summary>Credits spent (+0x10): the sum of the spending categories, as every SpendMoney call adds to both.</summary>
    public long MoneySpent => BuildingsCost + UnitsCost + ResearchCost + AmmoCost + MoneyGiven + SentToBase;

    /// <summary>The statistics window's "Rohstoffe" (its value 0: +0x04 plus +0x38, refined and sent to base).</summary>
    public long HarvestedMoney => Harvested + SentToBase;

    // ---- objects

    /// <summary>Finished buildings (+0x3C; walls, bridge pieces and fence posts are not counted, see SimWorld.Statistics).</summary>
    public int BuildingsBuilt { get; internal set; }

    /// <summary>Research topics completed (+0x50).</summary>
    public int Researches { get; internal set; }

    /// <summary>Units that left a factory (+0x54).</summary>
    public int UnitsBuilt { get; internal set; }

    /// <summary>Units another player handed over (+0x58: ChangePlayer; part of the score).</summary>
    public int UnitsReceived { get; internal set; }

    /// <summary>
    /// Units an ally gave (+0x5C: the owner change 0x4A7E20 with its gift flag counts here, not in the score's +0x58;
    /// SimWorld.Diplomacy). The window does not show it.
    /// </summary>
    public int UnitsReceivedAsGift { get; internal set; }

    /// <summary>Units given to an ally (+0x68, 0x4CB810 with the gift flag). The window does not show it.</summary>
    public int UnitsGivenAway { get; internal set; }

    /// <summary>Own units destroyed (+0x60).</summary>
    public int UnitsLost { get; internal set; }

    /// <summary>Own buildings destroyed (the port's own counter, for the campaign debriefing).</summary>
    public int BuildingsLost { get; internal set; }

    /// <summary>Units this player destroyed, by their owner (+0xAC: one counter per player slot).</summary>
    public IReadOnlyDictionary<int, int> UnitsDestroyed => _unitsDestroyed;

    /// <summary>Buildings this player destroyed, by their owner (+0x6C).</summary>
    public IReadOnlyDictionary<int, int> BuildingsDestroyed => _buildingsDestroyed;

    /// <summary>All units this player destroyed, its own included (+0x118).</summary>
    public int UnitsDestroyedTotal => _unitsDestroyed.Values.Sum();

    /// <summary>All buildings this player destroyed, its own included (+0x114).</summary>
    public int BuildingsDestroyedTotal => _buildingsDestroyed.Values.Sum();

    public int UnitsDestroyedOf(int owner) => _unitsDestroyed.GetValueOrDefault(owner);

    public int BuildingsDestroyedOf(int owner) => _buildingsDestroyed.GetValueOrDefault(owner);

    /// <summary>
    /// Units by experience level (+0xEC, nine counters): the original adds every unit lost at its level, and at the end
    /// every unit still alive (SimWorld.CountDestroyed and SimWorld.CountSurvivorExperience call <see cref="CountExperience"/>).
    /// </summary>
    public IReadOnlyList<int> Experience => _experience;

    /// <summary>Whether any unit was counted by experience (the statistics window shows the levels then).</summary>
    public bool HasExperience => _experience.Any(n => n != 0);

    /// <summary>The original's "Punkte gesamt" (+0x110, computed by Earth2150.exe 0x4C9540; see <see cref="ComputeScore"/>).</summary>
    public int Score => ComputeScore(UnitsBuilt, BuildingsBuilt, Researches, UnitsDestroyedTotal - UnitsDestroyedOf(Player),
        BuildingsDestroyedTotal - BuildingsDestroyedOf(Player), UnitsDestroyedOf(Player) + BuildingsDestroyedOf(Player), UnitsReceived);

    /// <summary>
    /// The original's score (Earth2150.exe 0x4C9540): 2 per unit built, 4 per building, 10 per research topic, 2 per
    /// unit and 5 per building of another player destroyed, 1 per unit received, minus 3 per own unit or building the
    /// player destroyed itself; and when the player destroyed more than it built, 4 more for every object beyond that.
    /// "Another player" is any other slot, allies included (the original indexes by slot, not by relation).
    /// </summary>
    public static int ComputeScore(int unitsBuilt, int buildingsBuilt, int researches, int otherUnitsDestroyed, int otherBuildingsDestroyed,
        int ownDestroyed, int unitsReceived)
    {
        var score = 2L * unitsBuilt + 4L * buildingsBuilt + 10L * researches + 2L * otherUnitsDestroyed + 5L * otherBuildingsDestroyed
                    - 3L * ownDestroyed + unitsReceived;
        var beyond = (long)otherUnitsDestroyed + otherBuildingsDestroyed - unitsBuilt - buildingsBuilt;
        if (beyond > 0)
            score += 4 * beyond;
        return (int)System.Math.Clamp(score, int.MinValue, int.MaxValue);
    }

    /// <summary>
    /// Hook for experience: counts a unit at <paramref name="level"/> (0..8; the original's byte at unit+0xC2). The
    /// original calls it for every unit lost and, when the game ends, for every unit alive.
    /// </summary>
    public void CountExperience(int level) => _experience[System.Math.Clamp(level, 0, ExperienceLevels - 1)]++;

    internal void Spend(Spending kind, long amount)
    {
        switch (kind)
        {
            case Spending.Buildings:
                BuildingsCost += amount;
                break;
            case Spending.Units:
                UnitsCost += amount;
                break;
            case Spending.Research:
                ResearchCost += amount;
                break;
            case Spending.Ammunition:
                AmmoCost += amount;
                break;
            case Spending.Given:
                MoneyGiven += amount;
                break;
            case Spending.SentToBase:
                SentToBase += amount;
                break;
        }
    }

    internal void CountDestroyed(int owner, bool building)
    {
        var map = building ? _buildingsDestroyed : _unitsDestroyed;
        map[owner] = map.GetValueOrDefault(owner) + 1;
    }

    /// <summary>A copy (baselines, e.g. the statistics of one mission in a world that ran before).</summary>
    public PlayerStatistics Clone()
    {
        var copy = new PlayerStatistics(Player);
        copy.Restore(Capture());
        return copy;
    }

    // ---- snapshots

    internal PlayerStatisticsSnapshot Capture() => new()
    {
        Player = Player, Harvested = Harvested, BuildingsCost = BuildingsCost, UnitsCost = UnitsCost, ResearchCost = ResearchCost,
        AmmoCost = AmmoCost, MoneyGiven = MoneyGiven, MoneyReceived = MoneyReceived, SentToBase = SentToBase, BuildingsBuilt = BuildingsBuilt,
        Researches = Researches, UnitsBuilt = UnitsBuilt, UnitsReceived = UnitsReceived, UnitsReceivedAsGift = UnitsReceivedAsGift,
        UnitsGivenAway = UnitsGivenAway, UnitsLost = UnitsLost, BuildingsLost = BuildingsLost,
        UnitsDestroyed = _unitsDestroyed.Select(kv => new[] { kv.Key, kv.Value }).ToList(),
        BuildingsDestroyed = _buildingsDestroyed.Select(kv => new[] { kv.Key, kv.Value }).ToList(),
        Experience = HasExperience ? _experience.ToArray() : null,
    };

    internal void Restore(PlayerStatisticsSnapshot s)
    {
        Harvested = s.Harvested;
        BuildingsCost = s.BuildingsCost;
        UnitsCost = s.UnitsCost;
        ResearchCost = s.ResearchCost;
        AmmoCost = s.AmmoCost;
        MoneyGiven = s.MoneyGiven;
        MoneyReceived = s.MoneyReceived;
        SentToBase = s.SentToBase;
        BuildingsBuilt = s.BuildingsBuilt;
        Researches = s.Researches;
        UnitsBuilt = s.UnitsBuilt;
        UnitsReceived = s.UnitsReceived;
        UnitsReceivedAsGift = s.UnitsReceivedAsGift;
        UnitsGivenAway = s.UnitsGivenAway;
        UnitsLost = s.UnitsLost;
        BuildingsLost = s.BuildingsLost;
        _unitsDestroyed.Clear();
        foreach (var entry in s.UnitsDestroyed)
        {
            if (entry is [var owner, var count])
                _unitsDestroyed[owner] = count;
        }

        _buildingsDestroyed.Clear();
        foreach (var entry in s.BuildingsDestroyed)
        {
            if (entry is [var owner, var count])
                _buildingsDestroyed[owner] = count;
        }

        Array.Clear(_experience);
        for (var i = 0; i < ExperienceLevels && s.Experience != null && i < s.Experience.Length; i++)
            _experience[i] = s.Experience[i];
    }
}

/// <summary>A player's statistics in a <see cref="WorldSnapshot"/> (destroyed counts as [owner, count]).</summary>
public sealed class PlayerStatisticsSnapshot
{
    private const JsonIgnoreCondition Skip = JsonIgnoreCondition.WhenWritingDefault;

    public int Player { get; set; }
    [JsonIgnore(Condition = Skip)] public long Harvested { get; set; }
    [JsonIgnore(Condition = Skip)] public long BuildingsCost { get; set; }
    [JsonIgnore(Condition = Skip)] public long UnitsCost { get; set; }
    [JsonIgnore(Condition = Skip)] public long ResearchCost { get; set; }
    [JsonIgnore(Condition = Skip)] public long AmmoCost { get; set; }
    [JsonIgnore(Condition = Skip)] public long MoneyGiven { get; set; }
    [JsonIgnore(Condition = Skip)] public long MoneyReceived { get; set; }
    [JsonIgnore(Condition = Skip)] public long SentToBase { get; set; }
    [JsonIgnore(Condition = Skip)] public int BuildingsBuilt { get; set; }
    [JsonIgnore(Condition = Skip)] public int Researches { get; set; }
    [JsonIgnore(Condition = Skip)] public int UnitsBuilt { get; set; }
    [JsonIgnore(Condition = Skip)] public int UnitsReceived { get; set; }
    [JsonIgnore(Condition = Skip)] public int UnitsReceivedAsGift { get; set; }
    [JsonIgnore(Condition = Skip)] public int UnitsGivenAway { get; set; }
    [JsonIgnore(Condition = Skip)] public int UnitsLost { get; set; }
    [JsonIgnore(Condition = Skip)] public int BuildingsLost { get; set; }
    public List<int[]> UnitsDestroyed { get; set; } = [];
    public List<int[]> BuildingsDestroyed { get; set; } = [];
    [JsonIgnore(Condition = Skip)] public int[]? Experience { get; set; }
}
