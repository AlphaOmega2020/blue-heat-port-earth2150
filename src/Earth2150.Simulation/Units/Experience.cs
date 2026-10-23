namespace Earth2150.Simulation.Units;

/// <summary>
/// What one experience level gives (the six values of the original's <c>EXPERIENCE_PARAMn</c>, read by Earth2150.exe
/// 0x410B80 as <c>table[level × 6 + index]</c>): [0] ticks less movement delay per cell (0x4B51E8), [1] percent more
/// hit points (0x410220), [2] percent more damage per projectile (0x426BE9, 0x4512BB), [3] percent less shoot delay
/// (0x44FE6A), [4] sight levels added to the weapons' sight (0x455560), [5] cells added to the range of fire (0x4554D2).
/// See docs/formats/PAR.md "Experience and banners".
/// </summary>
public sealed record ExperienceBonus(int MoveDelay, int HpPercent, int DamagePercent, int ShootDelayPercent, int SightLevels, int RangeCells)
{
    public static readonly ExperienceBonus None = new(0, 0, 0, 0, 0, 0);
}

/// <summary>
/// Experience levels (Earth2150.exe, read 2026-10-22): every enemy entity a unit or tower destroys is one kill (the
/// projectile's shooter is credited when <c>CActive::Hit</c> reports the target destroyed, 0x49D765, 0x49E319; the kill
/// counter is the word at entity+0xC0). The level is the byte at +0xC2: 0 until the first kill, then the number of
/// <see cref="KillThresholds"/> the kills reach (0x4109F4), so 1 kill makes level 1, 4 level 2, 12 level 3 … 508 level 8.
/// A banner adds its <c>BannerAddExperienceLevel</c> on top, up to level 8 (0x4102A0).
/// </summary>
public static class Experience
{
    /// <summary>Highest level (the rules have EXPERIENCE_PARAM0-8).</summary>
    public const int MaxLevel = 8;

    /// <summary>
    /// Kills a level needs (the table at 0x740FD0): 0, 4, 12, 28, 60, 124, 252, 508, 1020. The original counts the
    /// entries a unit's kills reach, so 1020 kills would make level 9, past its table of nine; the port stops at 8.
    /// </summary>
    public static IReadOnlyList<int> KillThresholds { get; } = [0, 4, 12, 28, 60, 124, 252, 508, 1020];

    /// <summary>The level of a unit with <paramref name="kills"/> kills (0 without any).</summary>
    public static int LevelForKills(int kills)
    {
        if (kills <= 0)
            return 0;
        var level = 0;
        foreach (var threshold in KillThresholds)
        {
            if (kills < threshold)
                break;
            level++;
        }

        return System.Math.Min(level, MaxLevel);
    }

    /// <summary>Kills the next level needs, or null at the top.</summary>
    public static int? KillsForLevel(int level) =>
        level <= 0 ? 1 : level < MaxLevel && level < KillThresholds.Count ? KillThresholds[level] : null;

    /// <summary>
    /// The values of the original rules' EXPERIENCE_PARAM0-8 (used when a world gets no table from the rules, e.g. in
    /// tests; the game reads them from the install, see RulesAdapter.ExperienceTable).
    /// </summary>
    public static IReadOnlyList<ExperienceBonus> DefaultTable { get; } =
    [
        new(0, 0, 0, 0, 0, 0),
        new(0, 10, 10, 10, 0, 0),
        new(0, 20, 20, 20, 0, 1),
        new(1, 30, 30, 30, 0, 1),
        new(1, 40, 40, 40, 1, 1),
        new(1, 50, 50, 50, 1, 2),
        new(2, 60, 60, 60, 1, 2),
        new(2, 70, 70, 70, 1, 2),
        new(2, 80, 80, 80, 1, 2),
    ];
}

/// <summary>
/// A banner's aura (OmnidirectionalEquipment with LookRoundTypeMask bit 1: EDBANNER, UCSBANNER, LCBANNER on units, the
/// *BANNERB on buildings): <see cref="Levels"/> experience levels (BannerAddExperienceLevel, 2 in every banner) for own
/// and allied entities within <see cref="Range"/> (LookRoundRange) blocks of 4 × 4 cells (Earth2150.exe 0x497A30).
/// </summary>
public sealed record BannerStats(int Levels, int Range);
