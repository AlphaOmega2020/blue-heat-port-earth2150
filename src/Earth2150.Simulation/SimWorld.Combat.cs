using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Combat constants that balance experiments may vary (see docs/formats/PAR.md "Combat model"). The defaults are the
/// original's, read from Earth2150.exe (CActive::Hit and the per-tick status update); the old assumptions are noted so
/// earlier measurements can be reproduced. One instance per world; every peer must use the same values.
/// </summary>
public sealed record CombatTuning
{
    /// <summary>
    /// Ticks per point of laser heat lost (the original waits 10 ticks per point; the assumption before 2026-10-22 was 1,
    /// one point per tick).
    /// </summary>
    public int CoolingIntervalTicks { get; init; } = 10;
    /// <summary>
    /// Shield points restored per regeneration step; a step lasts the generator's ReloadTime ticks (the original: one
    /// point; the assumption before 2026-10-22 was 1% of the capacity, <see cref="ShieldRegenPercentOfMax"/>).
    /// </summary>
    public int ShieldRegenPoints { get; init; } = 1;
    /// <summary>Old assumption: <see cref="ShieldRegenPoints"/> counts percent of the capacity instead of points.</summary>
    public bool ShieldRegenPercentOfMax { get; init; }
    /// <summary>
    /// Shield points one point of shield-hitting damage uses up (percent). The original takes them point for point (100);
    /// the assumption before 2026-10-22 was 300, from the generators' names ("Schildgenerator 200 PSU" for 600 points).
    /// </summary>
    public int ShieldDamagePercent { get; init; } = 100;
    /// <summary>
    /// Old stand-in for supply (before SimWorld.Support): an emptied ammunition magazine refills by itself after the
    /// weapon's ReloadDelay (30 s). Off by default: like the original, ammunition weapons are refilled only by supply
    /// transporters and supply centres. Balance experiments may switch it on.
    /// </summary>
    public bool AmmoFallback { get; init; }
    /// <summary>
    /// The idle engagement before the unit scripts (SimWorld.Behaviour, 2026-10-22): idle units chase the nearest enemy
    /// within weapon range + 4 cells with no limit and stay where the fight ended, every unit fires at will and computer
    /// players' units neither answer their attacker first nor flee. Off by default; for A/B balance comparisons.
    /// </summary>
    public bool LegacyIdleEngage { get; init; }
}

/// <summary>
/// Damage model and per-unit combat status, following the original engine's hit handling (CActive::Hit in
/// Earth2150.exe, 0x40D880; docs/formats/PAR.md "Combat model"). Every projectile is a hit of its own: shields take
/// damage that does not pierce them point for point (bullets, rockets and bombs pass); the rest heats the target
/// (lasers; it explodes once the heat exceeds its calorific capacity), adds to its electronics damage (ion ten times
/// the damage, electro the damage, on top of electro's hull damage) or damages the hull, reduced by Armor percent
/// (rounded down) unless the damage ignores armour. Units regain a shield point per generator step, cool by one every
/// 10 ticks, recover their electronics by one per tick and, with HpRegeneration (LC), repair their hull every 16 ticks.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Combat constants that balance experiments may vary (defaults: the original's).</summary>
    public CombatTuning Combat { get; set; } = new();

    /// <summary>Ticks between hull regeneration steps (the original adds HpRegeneration when the tick counter's low four bits are 0).</summary>
    public const int HpRegenTicks = 16;

    /// <summary>Electronics damage per point of ion damage (the original adds ten times the damage, electro bolts once).</summary>
    public const int IonElectronicsFactor = 10;

    // ---------------------------------------------------------------- weapons

    /// <summary>Energy weapons recharge one battery charge every ReloadDelay ticks while not full.</summary>
    internal static void RechargeWeapon(WeaponState weapon)
    {
        var stats = weapon.Stats;
        if (!stats.Regenerates || weapon.Ammo >= stats.MagazineSize)
        {
            weapon.RechargeTicks = 0;
            return;
        }

        if (++weapon.RechargeTicks < System.Math.Max(stats.ReloadDelay, 1))
            return;
        weapon.RechargeTicks = 0;
        weapon.Ammo++;
    }

    /// <summary>
    /// The beam a weapon holds is cut or the unit it holds it on is gone (dead or removed): the hold breaks off
    /// (Combat.WeaponPace.StepBeam). That is the unit the shot was fired at, which is not the weapon's own target when an
    /// enemy stood first in the line of fire. A negative BeamTargetId is the mark that the beam was cut: -1 by the beam projectile
    /// (range, aim, shooter; SimWorld.Projectiles), seen a tick later, -2 by a command (refit, transfer), seen in the weapon's own tick
    /// (<see cref="BeamCutMark"/>). A dead target is found here, not marked by the projectile that sees it die.
    /// </summary>
    private bool BeamTargetGone(WeaponState weapon) =>
        weapon.BeamTargetId < 0 || (weapon.BeamTargetId > 0 && Find(weapon.BeamTargetId) is not { IsAlive: true });

    /// <summary>
    /// The mark of a beam hold cut now by a command or a script (refit, transfer): the weapon sees it in its own tick when the
    /// weapons have not run yet in this step (<see cref="WeaponPace.BeamCutEarly"/>), and on the next tick when they have
    /// (<see cref="WeaponPace.BeamCutLate"/>; the refit countdown runs after them).
    /// </summary>
    private int BeamCutMark => _weaponsPhaseDone ? WeaponPace.BeamCutLate : WeaponPace.BeamCutEarly;

    /// <summary>Ready to fire: cooled down and, for energy and ammunition weapons, charges or rounds for the whole salvo.</summary>
    internal static bool IsReady(WeaponState weapon) => weapon.Cooldown <= 0 && !LacksSalvo(weapon);

    /// <summary>
    /// Fewer charges or rounds than one salvo uses (the original fires only whole salvos, 0x44FD3D: charges ≥ projectiles
    /// per shot, and counts an ammunition weapon with fewer rounds as out of ammunition, 0x450BD1). Weapons without a
    /// battery or rounds never lack them. A weapon whose magazine empties by itself (<see cref="WeaponStats.ReloadDelay"/> above 0
    /// without a battery or supply: the balance option RulesAdapter.EnergyAmmoModel "magazine") counts as one: a shot that leaves
    /// fewer rounds than a salvo refills it at once (<see cref="ConsumeShot"/>), so it never stands with a part salvo.
    /// </summary>
    public static bool LacksSalvo(WeaponState weapon)
    {
        var stats = weapon.Stats;
        if (!stats.Regenerates && !stats.NeedsSupply && stats.ReloadDelay <= 0)
            return false;
        // A salvo larger than the whole battery or magazine never fires: the original still wants a charge for every barrel
        // (0x44FD3D). No shipped weapon is one: checked against the shipped rules, every weapon's MaxAmmo is at least its
        // projectiles per shot.
        return weapon.Ammo < System.Math.Max(stats.Projectiles, 1);
    }

    /// <summary>
    /// Starts a weapon's cooldown after a shot and uses up its rounds or charges (one per barrel fired). Returns the
    /// number of projectiles fired together. Shared with <see cref="Combat.CombatMath"/>.
    /// </summary>
    internal static int ConsumeShot(WeaponState weapon)
    {
        var stats = weapon.Stats;
        weapon.Cooldown = stats.ShootDelay;
        var fired = System.Math.Max(stats.Projectiles, 1);
        if (stats.Regenerates)
        {
            fired = System.Math.Clamp(weapon.Ammo, 1, fired); // a guard only: IsReady lets no partial salvo through (LacksSalvo)
            weapon.Ammo = System.Math.Max(weapon.Ammo - fired, 0);
            return fired;
        }

        if (stats.ReloadDelay > 0)
        {
            weapon.Ammo -= fired;
            if (weapon.Ammo <= 0 || LacksSalvo(weapon)) // fewer rounds than a salvo count as none (0x450BD1)
            {
                weapon.Ammo = stats.MagazineSize;
                weapon.Cooldown = System.Math.Max(stats.ShootDelay, stats.ReloadDelay);
            }
        }

        return fired;
    }

    // ---------------------------------------------------------------- hits

    /// <summary>
    /// The ammunition a shot by <paramref name="player"/> uses: the best of the weapon's line the player has researched
    /// (its damage per projectile, guidance, extra range and blast radius). Walked anew on every call, without a cache:
    /// research also arrives from scripts, snapshots and the campaign's shared research, without a completion event.
    /// </summary>
    public Ammunition AmmoFor(int player, WeaponStats weapon)
    {
        var ammo = new Ammunition(weapon.Damage, weapon.Homing, weapon.GuidanceTicks, weapon.PlusRange, weapon.AreaRadius);
        if (player == NeutralOwner || weapon.AmmoUpgrades.Count == 0)
            return ammo;
        for (var i = 0; i < weapon.AmmoUpgrades.Count; i++)
        {
            var upgrade = weapon.AmmoUpgrades[i];
            if (!MeetsRequirements(player, upgrade.RequiredResearch))
                continue;
            ammo = new Ammunition(upgrade.Damage, ammo.Homing | upgrade.Homing, upgrade.GuidanceTicks, upgrade.PlusRange,
                upgrade.AreaRadius > Fix.Zero ? upgrade.AreaRadius : weapon.AreaRadius);
        }

        return ammo;
    }

    /// <summary>
    /// Applies the hit of <paramref name="count"/> projectiles of <paramref name="weapon"/>, each dealing
    /// <paramref name="damage"/>, one after the other like the original's separate hits: the shield first, then the
    /// missile type's effect, armour per projectile. One <see cref="UnitDamaged"/> event sums them up.
    /// </summary>
    private void Damage(Unit unit, WeaponStats weapon, int damage, int count, int attackerId)
    {
        unit.LastAttackerId = attackerId;
        if (unit.PlatoonId != 0 && attackerId != 0)
            NotePlatoonAttacked(unit, attackerId);
        // The unit scripts' OnHit and GetAttacker (SimWorld.Behaviour).
        unit.Behaviour.WasHit = true;
        if (attackerId != 0)
            unit.Behaviour.Attacker = attackerId;
        int shielded = 0, hull = 0;
        for (var i = 0; i < System.Math.Max(count, 1) && hull < unit.Hp; i++)
        {
            var raw = damage;
            if (!weapon.ShieldPiercing && unit.Shield > 0)
            {
                var factor = System.Math.Max(Combat.ShieldDamagePercent, 1);
                var absorbed = (int)System.Math.Min(raw, ((long)unit.Shield * 100 + factor - 1) / factor);
                unit.Shield = (int)System.Math.Max(unit.Shield - (long)absorbed * factor / 100, 0);
                raw -= absorbed;
                shielded += absorbed;
                if (raw <= 0)
                    continue;
            }

            switch (weapon.Effect)
            {
                case WeaponEffect.Heat when unit.Stats.CalorificCapacity > 0:
                    // Lasers leave the hull intact but heat the unit until its fuel or ammunition explodes. The air's floor holds at
                    // every moment (docs/formats/PAR.md "Base temperature"): weapons run before UpdateCombatStatus raises it on the
                    // tick the air warms, so a hit on that tick must not add to the old, lower floor.
                    var floor = BaseHeat(unit.Stats.CalorificCapacity, AmbientTemperature);
                    if (unit.Temperature < floor)
                        unit.Temperature = floor;
                    unit.Temperature = (int)System.Math.Min((long)unit.Temperature + raw, int.MaxValue / 2);
                    if (unit.Temperature > unit.Stats.CalorificCapacity)
                        hull = unit.Hp;
                    break;
                case WeaponEffect.Disable:
                    AddElectronics(unit, (long)raw * IonElectronicsFactor);
                    break;
                case WeaponEffect.DamageAndDisable:
                    AddElectronics(unit, raw);
                    hull += HullDamage(unit, weapon, raw);
                    break;
                default:
                    hull += HullDamage(unit, weapon, raw);
                    break;
            }
        }

        hull = System.Math.Min(hull, unit.Hp);
        var wasAlive = unit.IsAlive;
        unit.Hp -= hull;
        _events.Add(new UnitDamaged(Tick, unit.Id, hull, unit.Hp, shielded, weapon.Effect, weapon.Id));
        if (wasAlive && !unit.IsAlive)
            CreditKill(attackerId, unit); // the shooter's experience (SimWorld.Experience)
    }

    /// <summary>
    /// Hull damage of one projectile: Armor percent less, rounded down (the original computes damage × (100 − Armor) / 100,
    /// so it can be 0), except for energy damage (original flag NoArmour).
    /// </summary>
    private static int HullDamage(Unit unit, WeaponStats weapon, int raw) =>
        weapon.Energy ? raw : raw * (100 - unit.Stats.Armor) / 100;

    /// <summary>Electronics damage from an ion or electro hit, up to the cap (see <see cref="Unit.Electronics"/>).</summary>
    private static void AddElectronics(Unit unit, long amount) =>
        unit.Electronics = (int)System.Math.Min(unit.Electronics + amount, Unit.ElectronicsCap);

    // ---------------------------------------------------------------- status

    /// <summary>
    /// The air temperature in °C by the season and the time of day (Earth2150.exe 0x568340, what the original's screen
    /// shows as "Temp: %d C"): each season has a night and a day value (table 0x73A8D0); the day value holds from clock
    /// step 96 to 180, the night value before step 71 and after 210, and the temperature climbs from step 71 to 95 and
    /// falls from 181 to 210 in a straight line (rounded down). The original takes it again whenever the clock step's
    /// group of four changes (0x56E212), so the port reads the step at the start of its group.
    /// </summary>
    public int AmbientTemperature => AmbientOf(Season, ClockStep & ~3);

    private static readonly int[] NightAndDayTemperatures = [-45, -27, -5, 5, 5, 12, 15, 30, 30, 55, 55, 75, 60, 100, -45, 0];

    /// <summary>The air temperature of a season (0..7) at a clock step (0..255); see <see cref="AmbientTemperature"/>.</summary>
    public static int AmbientOf(int season, int step)
    {
        var s = System.Math.Clamp(season, 0, 7);
        var night = NightAndDayTemperatures[s * 2];
        var day = NightAndDayTemperatures[s * 2 + 1];
        if (step is > 70 and <= 95)
            return night + (day - night) * (step - 70) / 25;
        if (step is > 180 and <= 210)
            return night + (day - night) * (210 - step) / 30;
        return step is > 95 and <= 180 ? day : night;
    }

    /// <summary>
    /// The laser heat a unit holds at the air's temperature: (temperature + 45) × CalorificCapacity / 345, rounded down
    /// (0x410380, 0x40C27A). Units start there and cool down no further (0x40E8C2), so in the heat of the day lasers need
    /// less to make them explode (about a quarter of the capacity at 40 °C, none at −45 °C).
    /// </summary>
    public static int BaseHeat(int calorificCapacity, int ambient) =>
        calorificCapacity <= 0 ? 0 : (int)((long)System.Math.Max(ambient + 45, 0) * calorificCapacity / 345);

    /// <summary>
    /// Lasers heated the unit above what it holds without them (<see cref="Unit.UntouchedHeat"/>); for presentation. When the air
    /// cools, the floor drops faster than a unit of large capacity cools (one point per cooling interval), and that surplus is not
    /// the lasers': the untouched heat follows it exactly, so only a hit shows. The simulation itself measures against
    /// <see cref="BaseHeat"/> of <see cref="AmbientTemperature"/>.
    /// </summary>
    public bool IsHeated(Unit unit) => unit.Temperature > unit.UntouchedHeat;

    /// <summary>
    /// Brings every unit to the air's heat of the clock now, as if it had been created at this time: the original's units read
    /// the world's air temperature when they are made (0x40C27A), while a level's units are placed before a campaign sets the
    /// clock (<see cref="SetClockTick"/>) and <see cref="SpawnUnit"/> takes the default 09:00. Call it at set-up, after the
    /// clock is set and before the first step; a running game never needs it (the floor is followed every tick).
    /// </summary>
    public void ResetAirHeat()
    {
        var ambient = AmbientTemperature;
        foreach (var unit in _units)
        {
            unit.Temperature = BaseHeat(unit.Stats.CalorificCapacity, ambient);
            unit.UntouchedHeat = unit.Temperature;
        }
    }

    /// <summary>
    /// Per tick: electronics recover (one point; at the cap only where they recover by themselves), heat dissipates (one
    /// point per cooling interval), shields regenerate (one point per generator step) and regenerating entities (LC)
    /// repair their hull every <see cref="HpRegenTicks"/> ticks.
    /// </summary>
    private void UpdateCombatStatus()
    {
        var regenStep = (Tick + 1) % HpRegenTicks == 0;
        var coolStep = (Tick + 1) % System.Math.Max(Combat.CoolingIntervalTicks, 1) == 0;
        var ambient = AmbientTemperature;
        foreach (var unit in _units)
        {
            if (!unit.IsAlive)
                continue;
            if (unit.Electronics > 0 && (unit.Electronics < Unit.ElectronicsCap || unit.Stats.ElectronicsRecover))
                unit.Electronics--;
            // Heat cools down to the air's warmth and never stays below it (see BaseHeat).
            var floor = BaseHeat(unit.Stats.CalorificCapacity, ambient);
            if (unit.Temperature < floor)
                unit.Temperature = floor;
            else if (coolStep && unit.Temperature > floor)
                unit.Temperature--;
            // The same rules for the heat without lasers, which the presentation measures the lasers' heat against: it takes no hit, so
            // it follows the floor and the cooling exactly, however steep the air's fall and large the capacity (Unit.UntouchedHeat).
            if (unit.UntouchedHeat < floor)
                unit.UntouchedHeat = floor;
            else if (coolStep && unit.UntouchedHeat > floor)
                unit.UntouchedHeat--;
            if (unit.UntouchedHeat > unit.Temperature)
                unit.UntouchedHeat = unit.Temperature; // an artefact or a restore cooled the heat itself below it
            if (unit.ShieldGenerator is { } generator && unit.Shield < generator.Max && (Tick + 1) % System.Math.Max(generator.RegenTicks, 1) == 0)
            {
                var step = Combat.ShieldRegenPercentOfMax ? generator.Max * Combat.ShieldRegenPoints / 100 : Combat.ShieldRegenPoints;
                unit.Shield = System.Math.Min(generator.Max, unit.Shield + System.Math.Max(step, 1));
            }

            if (regenStep && unit.Stats.HpRegeneration > 0 && unit.Hp < unit.MaxHp && !unit.UnderConstruction)
                unit.Hp = System.Math.Min(unit.MaxHp, unit.Hp + unit.Stats.HpRegeneration);
        }
    }

    /// <summary>Fits a shield generator (charged full), or removes it with null.</summary>
    public void FitShield(Unit unit, ShieldStats? generator)
    {
        unit.ShieldGenerator = generator;
        unit.Shield = generator?.Max ?? 0;
    }

    /// <summary>
    /// The shield generator a unit of <paramref name="stats"/> gets when <paramref name="player"/> produces it: the
    /// biggest the chassis allows that the player has researched, or null. (The original lets players pick it in the
    /// unit designer; production fits the best one automatically.)
    /// </summary>
    public ShieldStats? BestShield(int player, UnitStats stats)
    {
        ShieldStats? best = null;
        foreach (var option in stats.ShieldOptions)
        {
            if ((best == null || option.Level > best.Level) && MeetsRequirements(player, option.RequiredResearch))
                best = option;
        }

        return best;
    }

    /// <summary>What producing <paramref name="stats"/> costs <paramref name="player"/> now: the design plus its shield generator.</summary>
    public int ProductionCost(int player, UnitStats stats) => stats.Cost + (BestShield(player, stats)?.Cost ?? 0);

    private static void CopyCombatStatus(Unit from, Unit to)
    {
        to.ShieldGenerator = from.ShieldGenerator;
        to.Shield = from.Shield;
        to.Temperature = from.Temperature;
        to.UntouchedHeat = from.UntouchedHeat;
        to.Electronics = from.Electronics;
        // Experience and banner marks (SimWorld.Experience), a minelayer's mines (SimWorld.Mines).
        to.Kills = from.Kills;
        to.ExperienceLevel = from.ExperienceLevel;
        to.HpBonusPercent = from.HpBonusPercent;
        to.EffectiveLevel = from.EffectiveLevel;
        to.Bonus = from.Bonus;
        to.BannerSeen = from.BannerSeen;
        to.BannerLevels = from.BannerLevels;
        to.Mines = from.Mines;
    }
}
