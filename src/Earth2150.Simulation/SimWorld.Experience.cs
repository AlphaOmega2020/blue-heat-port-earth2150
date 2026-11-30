using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>An entity reached a new experience level (its kills made it, or a script set it).</summary>
public sealed record UnitPromoted(int Tick, int UnitId, int Level, int Kills) : SimEvent(Tick);

/// <summary>
/// Experience and banners, as Earth2150.exe has them (read 2026-10-22; docs/formats/PAR.md "Experience and banners"):
/// <list type="bullet">
/// <item>An entity that destroys an enemy unit or building with its shot gets a kill (the projectile's shooter, when
/// <c>CActive::Hit</c> reports the target destroyed; own, allied and neutral targets do not count). Its level follows the
/// kills (<see cref="Experience.LevelForKills"/>: 1, 4, 12, 28, 60, 124, 252, 508 kills for levels 1-8).</item>
/// <item>A level gives the six values of the rules' EXPERIENCE_PARAMn (<see cref="ExperienceBonus"/>): more hit points
/// (the stored level only; a promotion scales the hit points with the maximum, 0x410A4B), more damage per projectile,
/// shorter shoot delay, a sight level more for its weapons, more range and a shorter movement delay.</item>
/// <item>A banner (an OmnidirectionalEquipment with the banner flag) looks around every <see cref="BannerInterval"/>
/// ticks: own and allied entities on its layer within <see cref="BannerStats.Range"/> blocks of 4 × 4 cells (a disc of
/// blocks around its own block, the circle table of 0x40CF2B) count <see cref="BannerStats.Levels"/> levels more, up to 8,
/// for weapons, sight and engine but not for hit points. The mark lasts until the second look after (the original keeps
/// this and the previous window's flags, 0x4102A0), so an entity that leaves keeps it for 21 to 42 ticks. Several banners
/// do not add up: each sets the same two levels.</item>
/// </list>
/// Deterministic: kills are credited in hit order, banners look in id order, all in integers.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks between two looks of a banner (the original's equipment countdown of 21, 0x497A13; the flags shift every 21 ticks too, 0x469715).</summary>
    public const int BannerInterval = 21;

    /// <summary>Cells per block of the original's entity grid, the unit of banner and minelayer reach (x &gt;&gt; 10 of 256 units per cell).</summary>
    public const int AuraBlockCells = 4;

    private IReadOnlyList<ExperienceBonus> _experienceTable = Experience.DefaultTable;
    private bool _survivorsCounted;

    /// <summary>
    /// What each level gives (index = level, nine entries): the rules' EXPERIENCE_PARAM0-8, set by the game layer;
    /// <see cref="Experience.DefaultTable"/> otherwise. Every peer must use the same table.
    /// </summary>
    public IReadOnlyList<ExperienceBonus> ExperienceTable
    {
        get => _experienceTable;
        set => _experienceTable = value is { Count: > 0 } ? value : Experience.DefaultTable;
    }

    /// <summary>The bonuses of a level (clamped to the table).</summary>
    public ExperienceBonus BonusOf(int level) => _experienceTable[System.Math.Clamp(level, 0, _experienceTable.Count - 1)];

    // ---------------------------------------------------------------- kills and levels

    /// <summary>
    /// A shot of <paramref name="killerId"/> destroyed <paramref name="victim"/>: one kill for the shooter if it still stands
    /// and the victim belonged to an enemy (Earth2150.exe 0x4109A0: the shooter's enemy mask and the victim's player bit).
    /// </summary>
    private void CreditKill(int killerId, Unit victim) => CreditKill(killerId, victim.Id, victim.Owner);

    /// <summary>One kill for <paramref name="killerId"/> if it stands and the destroyed entity (a unit, building or mine) was an enemy's.</summary>
    private void CreditKill(int killerId, int victimId, int victimOwner)
    {
        if (killerId == 0 || killerId == victimId || Find(killerId) is not { IsAlive: true } killer || !AreHostile(killer.Owner, victimOwner))
            return;
        killer.Kills = System.Math.Min(killer.Kills + 1, ushort.MaxValue); // a word in the original
        var level = Experience.LevelForKills(killer.Kills);
        if (level != killer.ExperienceLevel)
            SetExperienceLevel(killer, level);
    }

    /// <summary>
    /// Sets an entity's experience level (its kills stay). Its hit points scale with the new maximum like the original's
    /// (hp × new / old, 0x410A4B) unless <paramref name="scaleHp"/> is false (restoring a snapshot).
    /// </summary>
    public void SetExperienceLevel(Unit unit, int level, bool scaleHp = true)
    {
        level = System.Math.Clamp(level, 0, Experience.MaxLevel);
        var oldMax = System.Math.Max(unit.MaxHp, 1);
        var changed = level != unit.ExperienceLevel;
        unit.ExperienceLevel = level;
        unit.HpBonusPercent = BonusOf(level).HpPercent;
        var newMax = System.Math.Max(unit.MaxHp, 1);
        if (scaleHp && newMax != oldMax && unit.IsAlive)
            unit.Hp = (int)System.Math.Clamp((long)unit.Hp * newMax / oldMax, 1, newMax);
        RefreshEffectiveLevel(unit);
        if (changed && scaleHp)
            _events.Add(new UnitPromoted(Tick, unit.Id, level, unit.Kills));
    }

    /// <summary>Gives a restored or arriving entity its kills and the level they make (hit points as they were).</summary>
    private void RestoreExperience(Unit unit, int kills)
    {
        unit.Kills = System.Math.Clamp(kills, 0, ushort.MaxValue);
        SetExperienceLevel(unit, Experience.LevelForKills(unit.Kills), scaleHp: false);
    }

    /// <summary>The level weapons, sight and engine use: the stored one plus a banner's levels, up to 8 (0x4102A0).</summary>
    private void RefreshEffectiveLevel(Unit unit)
    {
        var level = unit.ExperienceLevel;
        if (unit.UnderBanner)
            level = System.Math.Min(level + unit.BannerLevels, Experience.MaxLevel);
        unit.EffectiveLevel = level;
        unit.Bonus = BonusOf(level);
    }

    /// <summary>Damage per projectile with the shooter's experience: plus damage × percent / 100, rounded down (0x4512BB).</summary>
    internal static int ExperiencedDamage(Unit shooter, int damage)
    {
        var percent = shooter.Bonus.DamagePercent;
        return percent == 0 ? damage : (int)System.Math.Min(damage + (long)damage * percent / 100, int.MaxValue);
    }

    /// <summary>
    /// Ticks until a weapon fires again after a shot, with the shooter's experience: the rules' ShootDelay less its percent
    /// (rounded down, 0x44FE6A), but never shorter than the shot itself lasts (a laser beam's TimeOfShoot).
    /// </summary>
    internal static int ExperiencedDelay(Unit shooter, WeaponStats weapon)
    {
        var percent = shooter.Bonus.ShootDelayPercent;
        if (percent == 0)
            return weapon.ShootDelay;
        var raw = weapon.BaseShootDelay >= 0 ? weapon.BaseShootDelay : weapon.ShootDelay;
        var reduced = raw - raw * percent / 100;
        return System.Math.Max(System.Math.Max(reduced, weapon.BeamTicks), 1);
    }

    /// <summary>
    /// The delay a beam weapon (<see cref="WeaponStats.HoldsBeam"/>) starts once its beam has lasted its time: the rules'
    /// ShootDelay less the shooter's experience percent, rounded down (0x4502A6, the same sum as 0x44FE6A), 0 allowed.
    /// </summary>
    internal static int DelayAfterBeam(Unit shooter, WeaponStats weapon)
    {
        var raw = WeaponPace.RulesDelay(weapon);
        var percent = shooter.Bonus.ShootDelayPercent;
        return percent == 0 ? raw : raw - raw * percent / 100;
    }

    // ---------------------------------------------------------------- banners

    /// <summary>
    /// Every <see cref="BannerInterval"/> ticks: the last window's banner marks become the previous window's, then every
    /// banner marks the own and allied entities in reach (see the class summary).
    /// </summary>
    private void UpdateBanners()
    {
        if (Tick % BannerInterval != 0)
            return;
        var any = false;
        foreach (var unit in _units)
        {
            if (unit.Stats.Banner != null && unit.IsAlive && !unit.UnderConstruction)
                any = true;
            if (unit.BannerSeen == 0)
                continue;
            var was = unit.UnderBanner;
            unit.BannerSeen = (unit.BannerSeen << 1) & 2;
            if (unit.BannerSeen == 0)
                unit.BannerLevels = 0;
            if (was != unit.UnderBanner)
                RefreshEffectiveLevel(unit);
        }

        if (!any)
            return;
        foreach (var carrier in _units)
        {
            if (carrier.Stats.Banner is not { } banner || !carrier.IsAlive || carrier.UnderConstruction || banner.Levels <= 0)
                continue;
            var (cx, cy) = carrier.Position.Cell;
            foreach (var unit in _units)
            {
                if (!unit.IsAlive || unit.Layer != carrier.Layer || !SharesVision(carrier.Owner, unit.Owner))
                    continue;
                var (x, y) = unit.Position.Cell;
                if (!InBlockDisc(cx, cy, x, y, banner.Range))
                    continue;
                unit.BannerSeen |= 1;
                unit.BannerLevels = banner.Levels;
                RefreshEffectiveLevel(unit);
            }
        }
    }

    /// <summary>
    /// Whether cell (x, y) lies within <paramref name="range"/> blocks of cell (fromX, fromY): the original's look-around
    /// visits the blocks of 4 × 4 cells whose offset from the centre block is within the disc |dx| ≤ ⌊√(R² − dy²)⌋
    /// (the circle table of Earth2150.exe 0x40CF2B), banners and minelayers alike.
    /// </summary>
    public static bool InBlockDisc(int fromX, int fromY, int x, int y, int range)
    {
        if (range < 0)
            return false;
        var dx = System.Math.Abs(Block(x) - Block(fromX));
        var dy = System.Math.Abs(Block(y) - Block(fromY));
        return dx <= range && dy <= range && dx * dx <= range * range - dy * dy;
    }

    private static int Block(int cell) => cell >= 0 ? cell / AuraBlockCells : -((-cell + AuraBlockCells - 1) / AuraBlockCells);

    // ---------------------------------------------------------------- statistics

    /// <summary>
    /// The end of the game: every unit still standing is counted at its experience level (the original adds them when
    /// the statistics are taken, 0x4C93DE; the lost ones were counted when they fell). Once per world.
    /// </summary>
    public void CountSurvivorExperience()
    {
        if (_survivorsCounted)
            return;
        _survivorsCounted = true;
        foreach (var unit in _units)
        {
            if (unit.IsAlive && unit.Owner != NeutralOwner && !IsBuildingLike(unit))
                Stats(unit.Owner).CountExperience(unit.ExperienceLevel);
        }
    }

    // ---------------------------------------------------------------- hash

    /// <summary>Kills, levels and banner marks for <see cref="StateHash"/> (0 while nobody has any, so older games hash as before).</summary>
    private ulong ExperienceHash()
    {
        ulong hash = 0;
        foreach (var unit in _units)
        {
            if (unit.Kills == 0 && unit.BannerSeen == 0 && unit.ExperienceLevel == 0)
                continue;
            hash = hash * 1099511628211UL + (ulong)unit.Id;
            hash = hash * 1099511628211UL + (ulong)unit.Kills;
            hash = hash * 1099511628211UL + (ulong)unit.ExperienceLevel;
            hash = hash * 1099511628211UL + (ulong)(unit.BannerSeen | unit.BannerLevels << 2);
        }

        return hash;
    }
}
