using System.Globalization;
using System.Text;
using Earth2150.AI;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Simulation;
using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// DEBUG ONLY (scene res://scenes/debug/Balance.tscn): faction balance measurements on the simulation, no rendering.
/// Controlled duels: equal-cost armies of each faction's typical designs per tech tier fight on open ground (attack-move
/// towards each other) over several seeds, sides alternating; the report gives win rates and cost efficiency (enemy
/// value destroyed / own value lost, survivors counted by lost health) per design pairing, per faction pair and tier.
/// Run hidden:
///   godot --headless --path game res://scenes/debug/Balance.tscn -- --no-save [--duels] [--weapons] [--ttk (time to kill, BalanceHarness.Ttk)]
///     [--tiers=0,1,2,3] [--seeds=6] [--budget=6000 (T0/T1; T2/T3 use twice that)] [--minutes=3]
///     [--designs=catalog (the AI catalog's best designs per research budget instead of the fixed typical ones)]
///     [--factions=ED,UCS (only these pairings)] [--shields=off|tier (default tier: T1 small, T2 medium, T3 big;
///     ammunition upgrades: T2 the first level, T3 all)]
///     [--verbose (one line per battle)] [--battery=charge|magazine] [--cooling=TICKS per heat point] [--shield-regen=POINTS per step]
///     [--shield-regen-percent (POINTS are percent of the capacity)] [--shield-damage=PERCENT] (experiments, see SimWorld.CombatTuning)
///     [--combat-2026-10-16 (the combat constants before the exe review: cooling 1, shield regen 1 %, shield damage 300 %)]
///     [--legacy-rules (the conversion before the combat-model review)]
/// With neither --duels nor --weapons both run. Lines start with WEAPON, DESIGN, DUEL, PAIR and BALANCE for grepping.
/// </summary>
public partial class BalanceHarness : Node
{
    private readonly Dictionary<string, string> _args = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Typical designs per tech tier: T0 needs no research, T1 one or two cheap topics (light energy weapons, first
    /// chassis upgrades), T2 the first heavy chassis with a first heavy weapon (about 11000-16000 credits of research),
    /// T3 fully upgraded lines. Designs follow objdef.txt loadouts and what the skirmish AI builds. Ion cannons are left
    /// out: they only disable (support weapons that cannot win a duel on their own).
    /// </summary>
    private static readonly Dictionary<ParFaction, string[][]> TierDesigns = new()
    {
        [ParFaction.ED] =
        [
            ["EDUST1 # EDWCA1", "EDUOH1 # EDWCH1"],
            ["EDUMT1 # EDWSL1", "EDUST2 # EDWCA2", "EDUMT1 # EDWSR1"],
            ["EDUHT1 # EDWHL1", "EDUHT1 # EDWHC1", "EDUMT3 # EDWSL3"],
            ["EDUHT3 # EDWHL3", "EDUHT3 # EDWHC2", "EDUBT2 # EDWHL3 EDWMR3"],
        ],
        [ParFaction.UCS] =
        [
            ["UCSUSL1 # UCSWTSG1", "UCSUSL1 # UCSWTCH1"],
            ["UCSUSL1 # UCSWTSP1", "UCSUML1 # UCSWSSP1", "UCSUSL2 # UCSWTSG2"],
            ["UCSUHL1 # UCSWBHP1", "UCSUHL1 # UCSWBHG1", "UCSUML3 # UCSWSSP2"],
            ["UCSUHL3 # UCSWBHP2", "UCSUBL2 # UCSWBHP2 UCSWSSP2", "UCSUHL3 # UCSWBMR3"],
        ],
        [ParFaction.LC] =
        [
            ["LCULU1 # LCWCH1", "LCUMO1 # LCWSR1"],
            ["LCULU1 # LCWSL1", "LCUMO1 # LCWSL1", "LCUMO1 # LCWSS1"],
            ["LCUCR1 # LCWHL1", "LCUMO3 # LCWSL2", "LCUCR1 # LCWMR1"],
            ["LCUCR3 # LCWHL2", "LCUCU3 # LCWHL2 LCWHS2", "LCUCR3 # LCWHL2@LCWSL2"],
        ],
    };

    /// <summary>Research budget per tier for <c>--designs=catalog</c> (credits of missing research).</summary>
    private static readonly int[] TierResearchBudget = [0, 6000, 16000, int.MaxValue];

    private static readonly ParFaction[] Factions = [ParFaction.ED, ParFaction.UCS, ParFaction.LC];

    private CombatTuning _tuning = new();

    /// <summary>
    /// The combat constants before the review against Earth2150.exe (2026-10-22): cooling one heat point per tick, shields
    /// regenerating 1 % of their capacity per step and losing three points per damage point. The disable model and the
    /// area radius changed in code and are not reproduced.
    /// </summary>
    public static readonly CombatTuning Combat20261016 = new()
    {
        CoolingIntervalTicks = 1, ShieldRegenPoints = 1, ShieldRegenPercentOfMax = true, ShieldDamagePercent = 300,
    };

    public override void _Ready()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            var trimmed = arg.TrimStart('-');
            var eq = trimmed.IndexOf('=');
            _args[eq < 0 ? trimmed : trimmed[..eq]] = eq < 0 ? "" : trimmed[(eq + 1)..];
        }

        if (!GameAssets.Mount(_args.GetValueOrDefault("game-dir"), out var error))
        {
            GD.PushError(error);
            GetTree().Quit(1);
            return;
        }

        RulesAdapter.Legacy = _args.ContainsKey("legacy-rules");
        if (_args.GetValueOrDefault("battery") is { Length: > 0 } battery)
            RulesAdapter.EnergyAmmoModel = battery;
        int Arg(string name, int fallback) => _args.TryGetValue(name, out var v) ? int.Parse(v, CultureInfo.InvariantCulture) : fallback;
        if (_args.ContainsKey("combat-2026-10-16"))
            _tuning = Combat20261016;
        _tuning = _tuning with
        {
            CoolingIntervalTicks = Arg("cooling", _tuning.CoolingIntervalTicks),
            ShieldRegenPoints = Arg("shield-regen", _tuning.ShieldRegenPoints),
            ShieldRegenPercentOfMax = _tuning.ShieldRegenPercentOfMax || _args.ContainsKey("shield-regen-percent"),
            ShieldDamagePercent = Arg("shield-damage", _tuning.ShieldDamagePercent),
        };
        var all = !_args.ContainsKey("duels") && !_args.ContainsKey("weapons") && !_args.ContainsKey("ttk");
        if (all || _args.ContainsKey("weapons"))
            PrintWeapons();
        if (_args.ContainsKey("ttk"))
            RunTtk();
        if (all || _args.ContainsKey("duels"))
            RunDuels();
        GetTree().Quit();
    }

    // ---------------------------------------------------------------- weapon table

    /// <summary>Every unit weapon of each faction as the simulation sees it: damage, cadence, burst and sustained output.</summary>
    private static void PrintWeapons()
    {
        var rules = GameAssets.Rules;
        foreach (var faction in Factions)
        {
            foreach (var entity in rules.OfKind(ParEntityKind.Weapon).Where(w => w.Faction == faction && w.PlugType is > 0 and < 0x1000 && (w.Cost ?? 0) > 0))
            {
                var stats = RulesAdapter.ForBlueprint($"{entity.Name} # {entity.Name}").Weapons.FirstOrDefault()
                            ?? RulesAdapter.ForBlueprint($"EDUST1 # {entity.Name}").Weapons.FirstOrDefault();
                if (stats == null)
                    continue;
                var burst = WeaponOutput(stats, 10 * SimWorld.TicksPerSecond);
                var sustained = (WeaponOutput(stats, 70 * SimWorld.TicksPerSecond) - WeaponOutput(stats, 10 * SimWorld.TicksPerSecond)) / 60.0;
                GD.Print(($"WEAPON {faction,-3} {entity.Name,-10} cost {entity.Cost,4} dmg {stats.Damage,4}x{stats.Projectiles} {(stats.Energy ? "energy" : "phys  ")} {stats.Effect,-16} " +
                                   $"{(stats.ShieldPiercing ? "pierces" : "shields")} {(stats.Regenerates ? "battery" : "rounds ")} range {stats.Range.ToFloat(),4:0.#} delay {stats.ShootDelay,3} reload {stats.ReloadDelay,3} ammo {stats.MagazineSize,3} " +
                                   $"speed {FlightSpeed(stats),6:0.000} c/tick area {stats.AreaRadius.ToFloat(),4:0.##} | " +
                                   $"first 10 s {burst / 10.0,6:0.0}/s, then {sustained,6:0.0}/s"));
            }
        }
    }

    /// <summary>A shot's speed in cells per tick: the original's missile speed (units of 1/256 cell) for its flights, 0 for instant bullets, beams and sonic waves; legacy shots: ProjectileSpeed per tick.</summary>
    private static double FlightSpeed(WeaponStats w) => w.Flight switch
    {
        ShotFlight.Legacy => w.ProjectileSpeed.ToFloat(),
        ShotFlight.Instant or ShotFlight.Beam or ShotFlight.Sonic => 0,
        _ => w.MissileSpeed / 256.0,
    };

    /// <summary>Damage one weapon deals in <paramref name="ticks"/> of continuous fire at a target in range (shields/armour ignored).</summary>
    private static double WeaponOutput(WeaponStats w, int ticks) => CombatMath.DamageOverTicks(w, ticks);

    // ---------------------------------------------------------------- duels

    private sealed class Side
    {
        public required ParFaction Faction;
        public required string Blueprint;
        public required UnitStats Stats;
        public int Count;
        public int Value => Count * Stats.Cost;
    }

    private sealed class PairingResult
    {
        public int Battles, WinsA, WinsB;
        public double LostA, LostB, Seconds;
        public long ShotsA, ShotsB, HitsA, HitsB;
    }

    private void RunDuels()
    {
        var seeds = int.Parse(_args.GetValueOrDefault("seeds", "6"), CultureInfo.InvariantCulture);
        var budget = int.Parse(_args.GetValueOrDefault("budget", "6000"), CultureInfo.InvariantCulture);
        var minutes = double.Parse(_args.GetValueOrDefault("minutes", "3"), CultureInfo.InvariantCulture);
        var tiers = _args.GetValueOrDefault("tiers", "0,1,2,3").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
        var only = _args.GetValueOrDefault("factions") is { Length: > 0 } f
            ? f.Split(',').Select(Enum.Parse<ParFaction>).ToHashSet()
            : Factions.ToHashSet();
        var verbose = _args.ContainsKey("verbose");
        var shields = _args.GetValueOrDefault("shields", "tier");
        var summary = new StringBuilder();

        foreach (var tier in tiers)
        {
            var designs = Factions.ToDictionary(fa => fa, fa => DesignsFor(fa, tier));
            foreach (var (fa, list) in designs)
            {
                foreach (var bp in list)
                {
                    var stats = RulesAdapter.ForBlueprint(bp);
                    GD.Print(($"DESIGN T{tier} {fa,-3} {bp,-34} cost {stats.Cost,5} hp {stats.MaxHp,5} armour {stats.Armor,2} " +
                                       $"shield {ShieldFor(stats, tier, shields)?.Max ?? 0,4} heat {stats.CalorificCapacity,3} speed {stats.Speed.ToFloat(),4:0.00} c/s " +
                                       $"output {stats.Weapons.Sum(w => WeaponOutput(w, 600)) / 30.0,6:0.0}/s (30 s)"));
                }
            }

            var tierBudget = tier >= 2 ? budget * 2 : budget;
            for (var i = 0; i < Factions.Length; i++)
            {
                for (var j = i + 1; j < Factions.Length; j++)
                {
                    var (fa, fb) = (Factions[i], Factions[j]);
                    if (!only.Contains(fa) || !only.Contains(fb))
                        continue;
                    var logEfficiency = new List<double>();
                    int winsA = 0, winsB = 0, battles = 0;
                    foreach (var da in designs[fa])
                    {
                        foreach (var db in designs[fb])
                        {
                            var result = new PairingResult();
                            for (var seed = 0; seed < seeds; seed++)
                            {
                                var a = MakeSide(fa, da, tierBudget, tier, shields);
                                var b = MakeSide(fb, db, tierBudget, tier, shields);
                                Battle(_tuning, a, b, tier, shields, (ulong)(1000 + seed), swap: seed % 2 == 1, (int)(minutes * 60 * SimWorld.TicksPerSecond), result, verbose);
                            }

                            var efficiency = result.LostB / Math.Max(result.LostA, 1);
                            logEfficiency.Add(Math.Log(Math.Clamp(efficiency, 0.01, 100)));
                            winsA += result.WinsA;
                            winsB += result.WinsB;
                            battles += result.Battles;
                            GD.Print(($"DUEL T{tier} {fa}:{da} vs {fb}:{db}: wins {result.WinsA}-{result.WinsB} of {result.Battles}, " +
                                               $"efficiency {efficiency:0.00} (lost {result.LostA / result.Battles:0} vs {result.LostB / result.Battles:0} cr per battle), " +
                                               $"{result.Seconds / result.Battles:0} s, hit rate {Rate(result.HitsA, result.ShotsA)} vs {Rate(result.HitsB, result.ShotsB)}"));
                        }
                    }

                    var mean = Math.Exp(logEfficiency.Average());
                    var line = ($"PAIR T{tier} {fa,-3} vs {fb,-3}: efficiency {mean,5:0.00} (geometric mean over {logEfficiency.Count} pairings), " +
                                         $"wins {winsA}-{winsB} of {battles} ({100.0 * winsA / Math.Max(battles, 1):0}% / {100.0 * winsB / Math.Max(battles, 1):0}%)");
                    GD.Print(line);
                    summary.AppendLine("BALANCE " + line[5..]);
                }
            }
        }

        GD.Print(summary.ToString().TrimEnd());
    }

    private static string Rate(long hits, long shots) => shots == 0 ? "-" : $"{100.0 * hits / shots:0}%";

    private string[] DesignsFor(ParFaction faction, int tier)
    {
        if (_args.GetValueOrDefault("designs") != "catalog")
            return TierDesigns[faction][Math.Clamp(tier, 0, 3)];

        // The skirmish AI's view: best designs by its score among those whose missing research fits the tier budget.
        var catalog = FactionCatalog.For(faction);
        var research = RulesAdapter.ResearchCatalog(skirmish: true);
        int ChainCost(IReadOnlyList<int> required)
        {
            var seen = new HashSet<int>();
            var cost = 0;
            void Visit(int id)
            {
                if (!seen.Add(id) || !research.TryGetValue(id, out var def))
                    return;
                cost += def.Cost;
                foreach (var r in def.Requires)
                    Visit(r);
            }

            foreach (var id in required)
                Visit(id);
            return cost;
        }

        var budget = TierResearchBudget[Math.Clamp(tier, 0, 3)];
        return catalog.Combat.Where(d => d.Movement is MovementClass.Ground or MovementClass.Hover && ChainCost(d.Stats.RequiredResearch) <= budget)
            .OrderByDescending(d => d.Score).Take(3).Select(d => d.Blueprint).ToArray();
    }

    private static Side MakeSide(ParFaction faction, string blueprint, int budget, int tier, string shields)
    {
        var stats = RulesAdapter.ForBlueprint(blueprint);
        var price = stats.Cost + (ShieldFor(stats, tier, shields)?.Cost ?? 0);
        var count = Math.Max(1, (int)Math.Round(budget / (double)Math.Max(price, 1)));
        return new Side { Faction = faction, Blueprint = blueprint, Stats = stats, Count = count };
    }

    /// <summary>
    /// Shield a design carries in a tier: the best generator its chassis allows up to the tier's level (T1 small, T2
    /// medium, T3 big), as a skirmish player would fit after researching it.
    /// </summary>
    private static ShieldStats? ShieldFor(UnitStats stats, int tier, string mode) =>
        mode == "off" || tier <= 0 ? null : stats.ShieldOptions.Where(s => s.Level <= tier - 1).OrderByDescending(s => s.Level).FirstOrDefault();

    private static void Battle(CombatTuning tuning, Side a, Side b, int tier, string shields, ulong seed, bool swap, int maxTicks, PairingResult result, bool verbose)
    {
        const int width = 72, height = 48;
        var world = new SimWorld(new NavGrid(width, height), seed) { Combat = tuning };
        var random = new DeterministicRandom(seed * 7919);
        var (left, right) = swap ? (b, a) : (a, b);
        var ids = new Dictionary<int, Side>();
        var value = new Dictionary<Side, int> { [a] = 0, [b] = 0 };

        void Place(Side side, int owner, int baseX, int facing)
        {
            const int rows = 8;
            var shield = ShieldFor(side.Stats, tier, shields);
            // Ammunition upgrades researched by the tier: T2 the first level, T3 all of them.
            foreach (var upgrade in side.Stats.Weapons.SelectMany(w => w.AmmoUpgrades.Take(tier <= 1 ? 0 : tier == 2 ? 1 : 3)))
            {
                foreach (var id in upgrade.RequiredResearch)
                    world.GrantResearch(owner, id);
            }

            for (var i = 0; i < side.Count; i++)
            {
                var column = i / rows;
                var row = i % rows;
                var x = baseX - facing * column * 2 + random.Next(2) * facing;
                var y = height / 2 - rows + row * 2 + random.Next(2);
                var unit = world.SpawnUnit(side.Blueprint, owner, FixVec2.CellCenter(x, y), facing > 0 ? 0 : 32768, side.Stats);
                world.FitShield(unit, shield);
                ids[unit.Id] = side;
                value[side] += side.Stats.Cost + (shield?.Cost ?? 0);
            }
        }

        Place(left, 0, 14, 1);
        Place(right, 1, width - 15, -1);
        world.Issue(new AttackMoveCommand(0, world.Units.Where(u => u.Owner == 0).Select(u => u.Id).ToList(), width - 15, height / 2));
        world.Issue(new AttackMoveCommand(1, world.Units.Where(u => u.Owner == 1).Select(u => u.Id).ToList(), 14, height / 2));

        long shotsLeft = 0, shotsRight = 0, hitsLeft = 0, hitsRight = 0;
        while (world.Tick < maxTicks && world.Units.Any(u => u.Owner == 0) && world.Units.Any(u => u.Owner == 1))
        {
            world.Step();
            foreach (var e in world.Events)
            {
                switch (e)
                {
                    case WeaponFired fired when world.Find(fired.UnitId) is { } shooter:
                        if (shooter.Owner == 0) shotsLeft++;
                        else shotsRight++;
                        break;
                    case UnitDamaged damaged when world.Find(damaged.UnitId) is { } victim:
                        if (victim.Owner == 1) hitsLeft++;
                        else hitsRight++;
                        break;
                }
            }
        }

        // Value lost: destroyed units at full price (chassis, parts and shield), survivors by the health they lost.
        double Lost(Side side, int owner)
        {
            var survivors = world.Units.Where(u => u.Owner == owner && u.IsAlive).ToList();
            var perUnit = value[side] / (double)side.Count;
            var lost = (side.Count - survivors.Count) * perUnit;
            lost += survivors.Sum(u => perUnit * (u.Stats.MaxHp - u.Hp) / Math.Max(u.Stats.MaxHp, 1));
            return lost;
        }

        var lostLeft = Lost(left, 0);
        var lostRight = Lost(right, 1);
        var leftAlive = world.Units.Any(u => u.Owner == 0);
        var rightAlive = world.Units.Any(u => u.Owner == 1);
        // A timeout goes to the side that lost the smaller share of its value.
        var leftWins = leftAlive && (!rightAlive || lostLeft / value[left] < lostRight / value[right]);
        var rightWins = rightAlive && !leftWins;

        result.Battles++;
        result.Seconds += world.Tick / (double)SimWorld.TicksPerSecond;
        if (swap)
        {
            result.LostA += lostRight;
            result.LostB += lostLeft;
            result.WinsA += rightWins ? 1 : 0;
            result.WinsB += leftWins ? 1 : 0;
            result.ShotsA += shotsRight;
            result.ShotsB += shotsLeft;
            result.HitsA += hitsRight;
            result.HitsB += hitsLeft;
        }
        else
        {
            result.LostA += lostLeft;
            result.LostB += lostRight;
            result.WinsA += leftWins ? 1 : 0;
            result.WinsB += rightWins ? 1 : 0;
            result.ShotsA += shotsLeft;
            result.ShotsB += shotsRight;
            result.HitsA += hitsLeft;
            result.HitsB += hitsRight;
        }

        if (verbose)
        {
            GD.Print(($"  battle seed {seed}{(swap ? " swapped" : "")}: {a.Blueprint} x{a.Count} vs {b.Blueprint} x{b.Count} -> " +
                               $"{(leftWins == !swap ? "A" : rightWins == !swap ? "B" : "-")} after {world.Tick / SimWorld.TicksPerSecond} s, " +
                               $"survivors {world.Units.Count(u => u.Owner == (swap ? 1 : 0))}/{world.Units.Count(u => u.Owner == (swap ? 0 : 1))}"));
        }
    }
}
