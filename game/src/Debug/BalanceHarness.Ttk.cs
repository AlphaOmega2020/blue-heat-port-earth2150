using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// DEBUG ONLY: time-to-kill measurements (<c>--ttk</c>). One attacker shoots a target that does not fire back (a bare
/// chassis or a building) on open ground; the line gives the simulation's time from the first shot to the kill and the
/// time the original's hit rules give for the same weapon and target (<see cref="FormulaTtk"/>). Duels (<c>DUEL1</c>)
/// put two armed units against each other. With experience (SimWorld.Experience), VET lines give the time to kill at
/// the attacker's levels 0, 2, 4 and 8 and DUELVET lines the duels with the first unit at a higher level. Lines start
/// with TTK, ION, DUEL1, VET and DUELVET for grepping.
/// </summary>
public partial class BalanceHarness
{
    /// <summary>Attacker design, target (chassis or building) and the target's shield level (-1 none, 0 small, 1 medium, 2 big).</summary>
    private static readonly (string Attacker, string Target, int Shield)[] TtkCases =
    [
        // T0 basic tanks with their starting weapons against each other's chassis.
        ("EDUST1 # EDWCA1", "UCSUSL1", -1), ("EDUST1 # EDWCA1", "LCULU1", -1),
        ("UCSUSL1 # UCSWTSG1", "EDUST1", -1), ("UCSUSL1 # UCSWTSG1", "LCULU1", -1),
        ("LCULU1 # LCWCH1", "EDUST1", -1), ("LCULU1 # LCWCH1", "UCSUSL1", -1),
        ("UCSUSL1 # UCSWTCH1", "EDUST1", -1),
        // Rockets against tanks.
        ("EDUMT1 # EDWSR1", "UCSUSL1", -1), ("EDUMT1 # EDWSR1", "UCSUHL1", -1), ("LCUMO1 # LCWSR1", "EDUST1", -1),
        ("UCSUSL1 # UCSWTSR1", "EDUST1", -1),
        // Energy weapons, with and without shields.
        ("EDUMT1 # EDWSL1", "UCSUSL1", -1), ("EDUMT1 # EDWSL1", "UCSUHL1", -1),
        ("EDUHT1 # EDWHL1", "UCSUHL1", -1), ("EDUHT1 # EDWHL1", "UCSUHL1", 1),
        ("UCSUSL1 # UCSWTSP1", "EDUST1", -1), ("UCSUHL1 # UCSWBHP1", "EDUHT1", -1), ("UCSUHL1 # UCSWBHP1", "EDUHT1", 1),
        ("LCULU1 # LCWSL1", "EDUST1", -1), ("LCUCR1 # LCWHL1", "EDUHT1", -1), ("LCUCR1 # LCWHL1", "EDUHT1", 1),
        ("LCUMO1 # LCWSS1", "EDUST1", -1),
        // Heavy cannons.
        ("EDUHT1 # EDWHC1", "UCSUHL1", -1), ("EDUHT1 # EDWHC1", "LCUCR1", -1),
        // Against buildings (power plants; lasers only heat, buildings take 30,000).
        ("EDUST1 # EDWCA1", "UCSBPP", -1), ("UCSUSL1 # UCSWTSG1", "EDBPP", -1), ("LCULU1 # LCWCH1", "UCSBPP", -1),
        ("EDUHT1 # EDWHC1", "LCBPP", -1), ("EDUHT1 # EDWHL1", "UCSBPP", -1), ("UCSUHL1 # UCSWBHP1", "EDBPP", -1),
    ];

    /// <summary>Ion cannons: how long one hit (and a second one right after) keeps a target disabled.</summary>
    private static readonly (string Attacker, string Target)[] IonCases =
    [
        ("EDUMT1 # EDWSI1", "UCSUSL1"), ("EDUMT1 # EDWSI1", "LCULU1"), ("EDUHT1 # EDWHI1", "UCSUHL1"),
    ];

    /// <summary>One-on-one duels of standard units (both fire).</summary>
    private static readonly (string A, string B)[] DuelCases =
    [
        ("EDUST1 # EDWCA1", "UCSUSL1 # UCSWTSG1"), ("EDUST1 # EDWCA1", "LCULU1 # LCWCH1"), ("UCSUSL1 # UCSWTSG1", "LCULU1 # LCWCH1"),
        ("EDUST1 # EDWCA1", "UCSUSL1 # UCSWTCH1"),
        ("EDUHT1 # EDWHC1", "UCSUHL1 # UCSWBHP1"), ("EDUHT1 # EDWHL1", "LCUCR1 # LCWHL1"), ("UCSUHL1 # UCSWBHP1", "LCUCR1 # LCWHL1"),
    ];

    private const int TtkMaxTicks = 300 * SimWorld.TicksPerSecond;

    private void RunTtk()
    {
        foreach (var (attacker, target, shieldLevel) in TtkCases)
        {
            var a = RulesAdapter.ForBlueprint(attacker);
            var t = RulesAdapter.ForBlueprint(target);
            var shield = shieldLevel < 0 ? null : t.ShieldOptions.FirstOrDefault(s => s.Level == shieldLevel);
            var (ticks, shots) = SimTtk(attacker, a, target, t, shield);
            var formula = FormulaTtk(a.Weapons[0], t, shield);
            var weapon = a.Weapons[0];
            GD.Print($"TTK {attacker,-20} -> {target,-8} hp {t.MaxHp,4} armour {t.Armor,2} heat {t.CalorificCapacity,5} shield {shield?.Max ?? 0,4} | " +
                     $"{weapon.Damage,4}x{weapon.Projectiles} per {weapon.ShootDelay,2} t | sim {Seconds(ticks),6} ({shots,3} shots) | original rules {Seconds(formula),6}");
        }

        foreach (var (attacker, target) in IonCases)
        {
            var a = RulesAdapter.ForBlueprint(attacker);
            var t = RulesAdapter.ForBlueprint(target);
            GD.Print($"ION {attacker,-20} -> {target,-8} resist {t.DisableResist,3} | one hit: disabled {IonDisable(attacker, a, target, t, 1) / 20.0,5:0.0} s, " +
                     $"two hits: {IonDisable(attacker, a, target, t, 2) / 20.0,5:0.0} s (300 = until repaired or longer than the 300 s run)");
        }

        foreach (var (da, db) in DuelCases)
        {
            var (winner, ticks, hpLeft) = SimDuel(da, db);
            GD.Print($"DUEL1 {da,-20} vs {db,-20}: {(winner ?? "none"),-20} wins after {ticks / 20.0,5:0.0} s with {hpLeft}% hp");
        }

        // Experience (SimWorld.Experience): the same attackers at levels 0, 2 (a banner's two levels), 4 and 8.
        foreach (var (attacker, target, shieldLevel) in TtkCases.Where((_, i) => i % 4 == 0))
        {
            var a = RulesAdapter.ForBlueprint(attacker);
            var t = RulesAdapter.ForBlueprint(target);
            var shield = shieldLevel < 0 ? null : t.ShieldOptions.FirstOrDefault(s => s.Level == shieldLevel);
            var times = new[] { 0, 2, 4, 8 }.Select(level => $"L{level} {Seconds(SimTtk(attacker, a, target, t, shield, level).Ticks),7}");
            GD.Print($"VET {attacker,-20} -> {target,-8} | {string.Join(" | ", times)}");
        }

        foreach (var (da, db) in DuelCases.Take(4))
        {
            foreach (var level in new[] { 1, 2, 4 })
            {
                var (winner, ticks, hpLeft) = SimDuel(da, db, level);
                GD.Print($"DUELVET {da,-20} (level {level}) vs {db,-20}: {(winner ?? "none"),-20} wins after {ticks / 20.0,5:0.0} s with {hpLeft}% hp");
            }
        }
    }

    private static string Seconds(int ticks) => ticks >= TtkMaxTicks ? "never" : $"{ticks / 20.0:0.0} s";

    private Unit SpawnTarget(SimWorld world, string blueprint, UnitStats stats, int x, int y)
    {
        if (stats.Structure == null)
            return world.SpawnUnit(blueprint, 1, FixVec2.CellCenter(x, y), 32768, stats);
        return world.SpawnStructure(blueprint, 1, (x, y), LevelLoader.SimHeading(128), stats, LevelLoader.FootprintCells(blueprint, x, y, 128));
    }

    /// <summary>Ticks from the first shot to the target's death (TtkMaxTicks: not killed) and the number of shots.</summary>
    private (int Ticks, int Shots) SimTtk(string attacker, UnitStats a, string target, UnitStats t, ShieldStats? shield, int attackerLevel = 0)
    {
        var world = new SimWorld(new NavGrid(64, 32), 77) { Combat = _tuning, ExperienceTable = RulesAdapter.ExperienceTable() };
        var range = (int)a.MaxRange.ToFloat();
        var shooter = world.SpawnUnit(attacker, 0, FixVec2.CellCenter(10, 16), 0, a);
        world.SetExperienceLevel(shooter, attackerLevel);
        var victim = SpawnTarget(world, target, t, 10 + System.Math.Max(range - 1, 2), 16);
        world.FitShield(victim, shield);
        world.Issue(new AttackCommand(0, [shooter.Id], victim.Id));
        int first = -1, shots = 0;
        while (world.Tick < TtkMaxTicks + 600)
        {
            world.Step();
            foreach (var e in world.Events)
            {
                if (e is WeaponFired fired && fired.UnitId == shooter.Id)
                {
                    shots++;
                    if (first < 0)
                        first = world.Tick;
                }
            }

            if (!victim.IsAlive || world.Find(victim.Id) == null)
                return (world.Tick - first, shots);
            if (first >= 0 && world.Tick - first >= TtkMaxTicks)
                break;
        }

        return (TtkMaxTicks, shots);
    }

    /// <summary>Ticks one target stays disabled after <paramref name="hits"/> ion hits in a row (capped at the run length).</summary>
    private int IonDisable(string attacker, UnitStats a, string target, UnitStats t, int hits)
    {
        var world = new SimWorld(new NavGrid(64, 32), 78) { Combat = _tuning };
        var shooter = world.SpawnUnit(attacker, 0, FixVec2.CellCenter(10, 16), 0, a);
        var victim = SpawnTarget(world, target, t, 14, 16);
        world.Issue(new AttackCommand(0, [shooter.Id], victim.Id));
        var landed = 0;
        while (world.Tick < 60 * SimWorld.TicksPerSecond && landed < hits)
        {
            world.Step();
            landed += world.Events.Count(e => e is UnitDamaged d && d.UnitId == victim.Id);
        }

        world.ScriptKillUnit(shooter.Id);
        var start = world.Tick;
        while (victim.IsDisabled && world.Tick - start < TtkMaxTicks)
            world.Step();
        return world.Tick - start;
    }

    private (string? Winner, int Ticks, int HpLeft) SimDuel(string da, string db, int levelA = 0)
    {
        var sa = RulesAdapter.ForBlueprint(da);
        var sb = RulesAdapter.ForBlueprint(db);
        var world = new SimWorld(new NavGrid(64, 32), 79) { Combat = _tuning, ExperienceTable = RulesAdapter.ExperienceTable() };
        var gap = (int)System.Math.Min(sa.MaxRange.ToFloat(), sb.MaxRange.ToFloat()) - 1;
        var a = world.SpawnUnit(da, 0, FixVec2.CellCenter(10, 16), 0, sa);
        var b = world.SpawnUnit(db, 1, FixVec2.CellCenter(10 + gap, 16), 32768, sb);
        world.SetExperienceLevel(a, levelA); // experience (SimWorld.Experience); 0 = as produced
        world.Issue(new AttackCommand(0, [a.Id], b.Id));
        world.Issue(new AttackCommand(1, [b.Id], a.Id));
        while (world.Tick < TtkMaxTicks && a.IsAlive && b.IsAlive)
            world.Step();
        var winner = a.IsAlive && !b.IsAlive ? a : b.IsAlive && !a.IsAlive ? b : null;
        return (winner?.TypeId, world.Tick, winner == null ? 0 : 100 * winner.Hp / winner.MaxHp);
    }

    /// <summary>
    /// Time to kill under the original's hit rules as read from Earth2150.exe (docs/formats/PAR.md, "Combat model" and
    /// "Weapon pace"), independent of the simulation: the aimed weapon looks for its shot every 11 ticks and fires when
    /// its delay has run out and it has rounds or charges for the whole salvo (one charge back every ReloadDelay ticks);
    /// a beam weapon holds its beam for TimeOfShoot + 1 ticks before its delay starts and deals its damage at once, where
    /// the simulation spreads it over the beam (so beam rows may differ by up to the beam's length); each projectile is a hit. Shields take
    /// energy hits point for point and regain one point per ReloadTime ticks; hull damage loses Armor percent per
    /// projectile (rounded down) unless the damage ignores armour; the target holds the air's laser heat (a summer day
    /// from 09:00, the harness world's), heat cools by one every 10 ticks, starting 10 ticks after a hit, and the target
    /// explodes once its heat exceeds CalorificCapacity; LC hulls regain HpRegeneration every 16 ticks. Experience, the
    /// turret's turn and projectile flight times are left out. Returns TtkMaxTicks when the target survives.
    /// </summary>
    private static int FormulaTtk(WeaponStats w, UnitStats t, ShieldStats? shield)
    {
        int hp = t.MaxHp, heat = 0, coolWait = 0, shieldPoints = shield?.Max ?? 0, shieldWait = 0;
        int cooldown = 0, charges = w.MagazineSize, recharge = 0, wake = 0, beam = -1;
        var salvo = System.Math.Max(w.Projectiles, 1); // as SimWorld.LacksSalvo
        for (var tick = 0; tick < TtkMaxTicks; tick++)
        {
            var floor = SimWorld.BaseHeat(t.CalorificCapacity, SimWorld.AmbientOf(3, SimWorld.SolarClockStep(tick) & ~3));
            heat = System.Math.Max(heat, floor);
            if (cooldown > 0)
                cooldown--;
            if (w.Regenerates && charges < w.MagazineSize && ++recharge >= System.Math.Max(w.ReloadDelay, 1))
            {
                recharge = 0;
                charges++;
            }

            // The beam held (state 5, 0x4501F2): at its end the delay starts (0x4502A6) and the next look is 11 ticks away.
            var looks = false;
            if (beam >= 0)
            {
                if (beam-- == 0)
                {
                    cooldown = Simulation.Combat.WeaponPace.RulesDelay(w);
                    wake = 10;
                }
            }
            else if (wake > 0)
                wake--; // waiting for the next look (state 3, 0x44F6E4)
            else
            {
                looks = true;
                wake = 10; // 0x44F6FF
            }

            var ready = looks && cooldown <= 0 && (!(w.Regenerates || w.NeedsSupply) || charges >= salvo);
            if (ready)
            {
                cooldown = w.ShootDelay;
                if (w.HoldsBeam)
                    beam = System.Math.Max(w.BeamTicks, 0);
                var count = salvo;
                if (w.Regenerates || w.NeedsSupply)
                    charges -= count;

                for (var p = 0; p < count; p++)
                {
                    var dmg = w.Damage;
                    if (!w.ShieldPiercing && shieldPoints > 0)
                    {
                        var absorbed = System.Math.Min(dmg, shieldPoints);
                        shieldPoints -= absorbed;
                        dmg -= absorbed;
                        shieldWait = shield!.RegenTicks;
                    }

                    if (dmg <= 0)
                        continue;
                    if (w.Effect == WeaponEffect.Heat && t.CalorificCapacity > 0)
                    {
                        heat += dmg;
                        if (coolWait == 0)
                            coolWait = 10;
                        if (heat > t.CalorificCapacity)
                            return tick;
                    }
                    else if (w.Effect != WeaponEffect.Disable)
                    {
                        hp -= w.Energy ? dmg : dmg * (100 - t.Armor) / 100;
                        if (hp <= 0)
                            return tick;
                    }
                }
            }

            if (coolWait > 0 && --coolWait == 0 && heat > floor)
            {
                heat--;
                if (heat > floor)
                    coolWait = 10;
            }

            if (shield != null && shieldWait > 0 && --shieldWait == 0 && shieldPoints < shield.Max)
            {
                shieldPoints++;
                if (shieldPoints < shield.Max)
                    shieldWait = shield.RegenTicks;
            }

            if (t.HpRegeneration > 0 && tick % 16 == 15)
                hp = System.Math.Min(t.MaxHp, hp + t.HpRegeneration);
        }

        return TtkMaxTicks;
    }
}
