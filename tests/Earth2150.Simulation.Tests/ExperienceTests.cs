using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Experience levels from kills, their bonuses, banners and the statistics' experience rows (SimWorld.Experience).</summary>
public class ExperienceTests
{
    private static WeaponStats Gun(int damage = 100, int delay = 20, int range = 6, int beam = 0, int ammoType = 4) => new()
    {
        Id = "GUN", Range = Fix.FromInt(range), Damage = damage, ShootDelay = System.Math.Max(System.Math.Max(delay, beam), 5), BaseShootDelay = delay,
        BeamTicks = beam, ShieldPiercing = true, AmmoType = ammoType,
    };

    private static UnitStats Tank(WeaponStats? gun = null, int hp = 600, int moveDelay = 10) => new()
    {
        MaxHp = hp, Speed = Fix.FromRatio(SimWorld.TicksPerSecond, moveDelay), MoveDelay = moveDelay, SightRadius = 8, VeteranSightRadius = 12,
        Weapons = gun == null ? [] : [gun],
    };

    private static UnitStats Target(int hp = 100) => new() { MaxHp = hp, Speed = Fix.Zero };

    private static UnitStats BannerCarrier() => new() { MaxHp = 600, Speed = Fix.FromInt(2), Banner = new BannerStats(2, 2) };

    private static SimWorld World() => new(new NavGrid(64, 64), seed: 7);

    private static List<SimEvent> Run(SimWorld world, int ticks)
    {
        var log = new List<SimEvent>();
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            log.AddRange(world.Events);
        }

        return log;
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    [InlineData(11, 2)]
    [InlineData(12, 3)]
    [InlineData(27, 3)]
    [InlineData(28, 4)]
    [InlineData(59, 4)]
    [InlineData(60, 5)]
    [InlineData(124, 6)]
    [InlineData(252, 7)]
    [InlineData(508, 8)]
    [InlineData(1020, 8)] // the original's level 9 would read past its table; the port stops at 8
    [InlineData(65535, 8)]
    public void Levels_follow_the_original_kill_thresholds(int kills, int level) => Assert.Equal(level, Experience.LevelForKills(kills));

    [Fact]
    public void The_default_table_is_the_rules_experience_params()
    {
        // EXPERIENCE_PARAM0-8: [0] move delay, [1] HP %, [2] damage %, [3] shoot delay %, [4] sight, [5] range.
        Assert.Equal(9, Experience.DefaultTable.Count);
        Assert.Equal(new ExperienceBonus(0, 0, 0, 0, 0, 0), Experience.DefaultTable[0]);
        Assert.Equal(new ExperienceBonus(0, 20, 20, 20, 0, 1), Experience.DefaultTable[2]);
        Assert.Equal(new ExperienceBonus(2, 80, 80, 80, 1, 2), Experience.DefaultTable[8]);
        for (var level = 1; level <= Experience.MaxLevel; level++)
            Assert.Equal(level * 10, Experience.DefaultTable[level].DamagePercent);
    }

    [Fact]
    public void A_kill_of_an_enemy_promotes_the_shooter_and_scales_its_hit_points()
    {
        var world = World();
        var shooter = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank(Gun(damage: 200)));
        var victim = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(13, 10), stats: Target(100));
        var log = Run(world, 20);

        Assert.False(victim.IsAlive);
        Assert.Equal(1, shooter.Kills);
        Assert.Equal(1, shooter.ExperienceLevel);
        Assert.Equal(1, shooter.EffectiveLevel);
        Assert.Contains(log, e => e is UnitPromoted { Level: 1, Kills: 1 } p && p.UnitId == shooter.Id);
        // Level 1: +10 % hit points; a unit at full health stays full (hp × new / old, Earth2150.exe 0x410A4B).
        Assert.Equal(660, shooter.MaxHp);
        Assert.Equal(660, shooter.Hp);
    }

    [Fact]
    public void Kills_are_counted_once_and_only_for_enemies()
    {
        var world = World();
        var shooter = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank(Gun(damage: 50, delay: 5)));
        world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(12, 10), stats: Target(100));
        world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(12, 11), stats: Target(100));
        world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(11, 12), stats: Target(100));
        world.SpawnUnit("NEUTRAL", SimWorld.NeutralOwner, FixVec2.CellCenter(9, 10), stats: Target(100));
        Run(world, 200);
        Assert.Equal(3, shooter.Kills);
        Assert.Equal(1, shooter.ExperienceLevel); // 4 kills make level 2
    }

    [Fact]
    public void Experience_raises_damage_per_projectile_and_shortens_the_shoot_delay()
    {
        var world = World();
        var shooter = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank(Gun(damage: 100, delay: 20)));
        var dummy = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(13, 10), stats: Target(1_000_000));
        world.SetExperienceLevel(shooter, 4); // +40 % damage, −40 % shoot delay
        var log = Run(world, 60);
        var hits = log.OfType<UnitDamaged>().Where(d => d.UnitId == dummy.Id).ToList();
        Assert.NotEmpty(hits);
        Assert.All(hits, h => Assert.Equal(140, h.Amount)); // 100 + 100 × 40 / 100
        var shots = log.OfType<WeaponFired>().Select(f => f.Tick).ToList();
        Assert.True(shots.Count >= 3);
        Assert.Equal(12, shots[1] - shots[0]); // 20 − 20 × 40 / 100
    }

    [Fact]
    public void Experience_does_not_shorten_a_laser_beam()
    {
        var world = World();
        var shooter = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank(Gun(damage: 10, delay: 0, beam: 20, ammoType: 1)));
        world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(13, 10), stats: Target(1_000_000));
        world.SetExperienceLevel(shooter, 8);
        var shots = Run(world, 80).OfType<WeaponFired>().Select(f => f.Tick).ToList();
        Assert.Equal(20, shots[1] - shots[0]); // ShootDelay 0 stays 0; the beam's TimeOfShoot decides
    }

    [Fact]
    public void Experience_adds_range_through_the_line_of_fire_rule()
    {
        var gun = Gun(range: 6);
        var veteran = new Unit { Id = 1, TypeId = "TANK", Stats = Tank(gun) };
        Assert.Equal(Fix.FromInt(6), SimWorld.RangeOf(veteran, gun));
        var world = World();
        var shooter = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank(gun));
        var far = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(17, 10), stats: Target(1_000_000));
        Assert.False(world.InWeaponRange(shooter, gun, far)); // 7 cells: out of a 6-cell weapon's reach
        world.SetExperienceLevel(shooter, 5); // +2 cells
        Assert.Equal(Fix.FromInt(8), SimWorld.RangeOf(shooter, gun));
        Assert.Equal(Fix.FromInt(8), SimWorld.MaxRangeOf(shooter));
        Assert.True(world.InWeaponRange(shooter, gun, far));

        // Sonic weapons get three quarters of RangeOfFire plus the bonus (Earth2150.exe 0x4554C0).
        var sonic = Gun(range: 6, ammoType: 8);
        Assert.Equal(Fix.FromInt(6) + Fix.FromRatio(6, 4), SimWorld.RangeOf(shooter, sonic));
    }

    [Fact]
    public void Experience_speeds_up_movement_and_widens_sight()
    {
        var world = World();
        var unit = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank(Gun(), moveDelay: 10));
        Assert.Equal(Fix.FromRatio(20, 10), unit.Speed);
        Assert.Equal(8, unit.SightRadius);
        world.SetExperienceLevel(unit, 4); // move delay −1, sight +1 level
        Assert.Equal(Fix.FromRatio(20, 9), unit.Speed);
        Assert.Equal(12, unit.SightRadius);
        world.SetExperienceLevel(unit, 8); // −2
        Assert.Equal(Fix.FromRatio(20, 8), unit.Speed);
    }

    [Fact]
    public void Regeneration_and_repair_reach_the_veterans_higher_maximum()
    {
        var world = World();
        var stats = new UnitStats { MaxHp = 1000, Speed = Fix.Zero, HpRegeneration = 50 };
        var unit = world.SpawnUnit("LC", 1, FixVec2.CellCenter(10, 10), stats: stats);
        world.SetExperienceLevel(unit, 3); // +30 %
        Assert.Equal(1300, unit.MaxHp);
        Assert.Equal(1300, unit.Hp);
        world.ScriptSetHp(unit.Id, 1000);
        Run(world, 16 * 8);
        Assert.Equal(1300, unit.Hp);
    }

    [Fact]
    public void Banners_raise_own_and_allied_units_nearby_by_two_levels_but_not_their_hit_points()
    {
        var world = World();
        world.SpawnUnit("BANNER", 1, FixVec2.CellCenter(16, 16), stats: BannerCarrier());
        var near = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(20, 16), stats: Tank());
        var far = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(40, 40), stats: Tank());
        var enemy = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(16, 18), stats: Tank());
        world.SetExperienceLevel(near, 7);
        Run(world, 1); // tick 0: the banners look around
        Assert.Equal(8, near.EffectiveLevel); // 7 + 2, at most 8
        Assert.Equal(7, near.ExperienceLevel);
        Assert.Equal(Experience.DefaultTable[7].HpPercent, near.MaxHp * 100 / near.Stats.MaxHp - 100);
        Assert.Equal(0, far.EffectiveLevel);
        Assert.Equal(0, enemy.EffectiveLevel);
        Assert.True(near.UnderBanner);
    }

    [Fact]
    public void A_banner_mark_lasts_until_the_second_look_after_leaving()
    {
        var world = World();
        var carrier = world.SpawnUnit("BANNER", 1, FixVec2.CellCenter(16, 16), stats: BannerCarrier());
        var unit = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(17, 16), stats: Tank());
        Run(world, 1);
        Assert.Equal(2, unit.EffectiveLevel);
        world.ScriptKillUnit(carrier.Id);
        Run(world, SimWorld.BannerInterval); // tick 21: the previous window still counts
        Assert.Equal(2, unit.EffectiveLevel);
        Run(world, SimWorld.BannerInterval); // tick 42: gone
        Assert.Equal(0, unit.EffectiveLevel);
        Assert.False(unit.UnderBanner);
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(11, 3, true)] // block (2, 0)
    [InlineData(7, 7, true)] // block (1, 1)
    [InlineData(11, 7, false)] // block (2, 1): 4 + 1 > 4
    [InlineData(3, 11, true)] // block (0, 2)
    [InlineData(7, 11, false)] // block (1, 2)
    [InlineData(12, 0, false)] // block (3, 0)
    public void Banner_reach_is_a_disc_of_four_cell_blocks(int x, int y, bool inside) =>
        Assert.Equal(inside, SimWorld.InBlockDisc(0, 0, x, y, 2));

    [Fact]
    public void Experience_and_banner_marks_survive_a_snapshot_exactly()
    {
        SimWorld Make()
        {
            var w = new SimWorld(new NavGrid(64, 64), seed: 7) { StatsResolver = b => b == "BANNER" ? BannerCarrier() : b == "TARGET" ? Target(100) : Tank(Gun(damage: 100, delay: 7)) };
            return w;
        }

        var live = Make();
        live.SpawnUnit("BANNER", 1, FixVec2.CellCenter(10, 12), stats: BannerCarrier());
        var shooter = live.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank(Gun(damage: 100, delay: 7)));
        for (var i = 0; i < 6; i++)
            live.SpawnUnit("TARGET", 2, FixVec2.CellCenter(13 + i % 2, 9 + i), stats: Target(100));
        Run(live, 120);
        Assert.True(shooter.Kills >= 4);
        Assert.True(shooter.Hp > shooter.Stats.MaxHp); // a veteran above the rules' maximum

        var json = JsonSerializer.Serialize(live.CaptureSnapshot());
        var restored = Make();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        var copy = restored.Find(shooter.Id)!;
        Assert.Equal(shooter.Kills, copy.Kills);
        Assert.Equal(shooter.ExperienceLevel, copy.ExperienceLevel);
        Assert.Equal(shooter.EffectiveLevel, copy.EffectiveLevel);
        Assert.Equal(shooter.Hp, copy.Hp);
        Assert.Equal(live.StateHash(), restored.StateHash());
        for (var i = 0; i < 100; i++)
        {
            live.Step();
            restored.Step();
            Assert.Equal(live.StateHash(), restored.StateHash());
        }
    }

    [Fact]
    public void Statistics_count_lost_units_at_their_level_and_survivors_once_at_the_end()
    {
        var world = World();
        var veteran = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank(Gun()));
        var rookie = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(30, 30), stats: Tank(Gun()));
        world.SetExperienceLevel(veteran, 3);
        world.ScriptKillUnit(veteran.Id);
        Run(world, 1);
        Assert.Equal(1, world.StatisticsOf(1).Experience[3]);
        world.CountSurvivorExperience();
        world.CountSurvivorExperience(); // once per world
        Assert.Equal(1, world.StatisticsOf(1).Experience[0]);
        Assert.True(rookie.IsAlive);
    }

    [Fact]
    public void Two_runs_with_kills_and_banners_hash_alike()
    {
        ulong RunOnce()
        {
            var world = World();
            world.SpawnUnit("BANNER", 1, FixVec2.CellCenter(10, 12), stats: BannerCarrier());
            world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank(Gun(damage: 40, delay: 9)));
            world.SpawnUnit("TANK", 2, FixVec2.CellCenter(14, 10), stats: Tank(Gun(damage: 30, delay: 11)));
            for (var i = 0; i < 5; i++)
                world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(12 + i, 14), stats: Target(150));
            Run(world, 300);
            return world.StateHash();
        }

        Assert.Equal(RunOnce(), RunOnce());
    }
}
