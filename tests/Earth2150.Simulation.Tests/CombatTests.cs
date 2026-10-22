using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

public class CombatTests
{
    private static WeaponStats Cannon(bool energy = false, int damage = 50) => new()
    {
        Id = "TESTGUN",
        Range = Fix.FromInt(6),
        Damage = damage,
        ShootDelay = 10,
        ProjectileSpeed = Fix.FromRatio(1, 2),
        Energy = energy,
    };

    private static UnitStats Tank(int armor = 0, params WeaponStats[] weapons) =>
        new() { MaxHp = 200, Armor = armor, Weapons = weapons };

    private static SimWorld World() => new(new NavGrid(40, 40), seed: 7);

    private static void Run(SimWorld world, int ticks, List<SimEvent>? log = null)
    {
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            log?.AddRange(world.Events);
        }
    }

    [Fact]
    public void Units_in_range_engage_and_destroy_each_other()
    {
        var world = World();
        var attacker = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: Tank(0, Cannon()));
        var victim = world.SpawnUnit("B", 2, FixVec2.CellCenter(14, 10), heading: 32768, stats: Tank());
        var log = new List<SimEvent>();
        Run(world, 400, log);

        Assert.Null(world.Find(victim.Id));
        Assert.True(attacker.IsAlive);
        Assert.Contains(log, e => e is WeaponFired f && f.UnitId == attacker.Id);
        Assert.Contains(log, e => e is UnitDestroyed d && d.UnitId == victim.Id);
    }

    [Fact]
    public void Armour_reduces_physical_damage_but_not_energy_damage()
    {
        int FirstHit(bool energy)
        {
            var world = World();
            world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: Tank(0, Cannon(energy, damage: 40)));
            world.SpawnUnit("B", 2, FixVec2.CellCenter(12, 10), stats: Tank(armor: 50));
            var log = new List<SimEvent>();
            Run(world, 200, log);
            return log.OfType<UnitDamaged>().First().Amount;
        }

        Assert.Equal(20, FirstHit(energy: false));
        Assert.Equal(40, FirstHit(energy: true));
    }

    [Fact]
    public void Attack_order_closes_distance_until_in_range()
    {
        var world = World();
        var attacker = world.SpawnUnit("A", 1, FixVec2.CellCenter(2, 2), stats: Tank(0, Cannon()));
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(30, 30), stats: Tank());
        world.Issue(new AttackCommand(1, [attacker.Id], target.Id));
        var log = new List<SimEvent>();
        Run(world, 60 * SimWorld.TicksPerSecond, log);

        Assert.Contains(log, e => e is WeaponFired f && f.UnitId == attacker.Id);
        Assert.Null(world.Find(target.Id));
    }

    [Fact]
    public void Idle_units_close_in_on_nearby_enemies_but_ignore_distant_ones()
    {
        var world = World();
        var hunter = world.SpawnUnit("A", 1, FixVec2.CellCenter(5, 5), stats: Tank(0, Cannon())); // range 6
        var near = world.SpawnUnit("B", 2, FixVec2.CellCenter(14, 5), stats: Tank()); // 9 cells: within range + 4
        var far = world.SpawnUnit("C", 2, FixVec2.CellCenter(5, 35), stats: Tank()); // 30 cells away
        Run(world, 30 * SimWorld.TicksPerSecond);

        Assert.Null(world.Find(near.Id));
        Assert.NotNull(world.Find(far.Id));
        Assert.True(hunter.IsAlive);
    }

    [Fact]
    public void Turrets_traverse_towards_targets_behind_the_hull()
    {
        var world = World();
        var tank = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), heading: 0, stats: Tank(0, Cannon()));
        world.SpawnUnit("B", 2, FixVec2.CellCenter(6, 10), stats: Tank()); // directly behind (west)
        Run(world, 40);
        Assert.True(System.Math.Abs(BinaryAngle.Delta(tank.Weapons[0].TurretYaw, 32768)) < 1500);
        Assert.Equal(0, tank.Heading); // the hull did not turn
    }

    [Fact]
    public void Attack_move_engages_on_the_way_and_then_continues()
    {
        var world = World();
        var tank = world.SpawnUnit("A", 1, FixVec2.CellCenter(2, 20), stats: Tank(0, Cannon(damage: 100)));
        var blocker = world.SpawnUnit("B", 2, FixVec2.CellCenter(14, 24), stats: Tank()); // beside the route
        world.Issue(new AttackMoveCommand(1, [tank.Id], 35, 20));
        Run(world, 60 * SimWorld.TicksPerSecond);

        Assert.Null(world.Find(blocker.Id));
        Assert.Equal((35, 20), tank.Position.Cell);
        Assert.False(tank.AttackMoving);
    }

    [Fact]
    public void Plain_move_ignores_enemies_beyond_weapon_range()
    {
        var world = World();
        var tank = world.SpawnUnit("A", 1, FixVec2.CellCenter(2, 20), stats: Tank(0, Cannon(damage: 100)));
        var bystander = world.SpawnUnit("B", 2, FixVec2.CellCenter(14, 28), stats: Tank()); // 8 cells off the route
        world.Issue(new MoveCommand(1, [tank.Id], 35, 20));
        Run(world, 40 * SimWorld.TicksPerSecond);

        Assert.NotNull(world.Find(bystander.Id));
        Assert.Equal((35, 20), tank.Position.Cell);
    }

    [Fact]
    public void Only_anti_air_weapons_engage_aircraft()
    {
        var world = World();
        var aircraft = new UnitStats { MaxHp = 100, Movement = MovementClass.Air };
        var groundOnly = world.SpawnUnit("LASER", 1, FixVec2.CellCenter(10, 10), stats: Tank(0, Cannon(energy: true)));
        var plane = world.SpawnUnit("PLANE", 2, FixVec2.CellCenter(12, 10), stats: aircraft);
        var log = new List<SimEvent>();
        Run(world, 200, log);
        Assert.DoesNotContain(log, e => e is WeaponFired f && f.UnitId == groundOnly.Id);
        Assert.NotNull(world.Find(plane.Id));

        var flak = world.SpawnUnit("FLAK", 1, FixVec2.CellCenter(10, 12), stats: Tank(0, new WeaponStats
        {
            Id = "CHAINGUN", Range = Fix.FromInt(6), Damage = 50, ShootDelay = 5, CanTargetAir = true,
        }));
        Run(world, 200, log);
        Assert.Null(world.Find(plane.Id));
        Assert.Contains(log, e => e is UnitDestroyed d && d.UnitId == plane.Id && d.KillerId == flak.Id);
    }

    [Fact]
    public void Last_player_standing_wins()
    {
        var world = World();
        world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: Tank(0, Cannon(damage: 100)));
        world.SpawnUnit("B", 2, FixVec2.CellCenter(13, 10), stats: Tank());
        var log = new List<SimEvent>();
        Run(world, 30 * SimWorld.TicksPerSecond, log);

        Assert.Contains(log, e => e is PlayerDefeated { Player: 2 });
        Assert.Contains(log, e => e is PlayerWon { Player: 1 });
        Assert.Equal(1, world.Winner);
    }

    [Fact]
    public void Allies_win_together()
    {
        var world = World();
        world.Scripting.SetRelation(1, 2, Scripting.Relation.Ally);
        world.Scripting.SetRelation(2, 1, Scripting.Relation.Ally);
        world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: Tank(0, Cannon(damage: 100)));
        world.SpawnUnit("ALLY", 2, FixVec2.CellCenter(30, 30), stats: Tank());
        world.SpawnUnit("B", 3, FixVec2.CellCenter(13, 10), stats: Tank());
        var log = new List<SimEvent>();
        Run(world, 30 * SimWorld.TicksPerSecond, log);

        Assert.Contains(log, e => e is PlayerDefeated { Player: 3 });
        Assert.Contains(log, e => e is PlayerWon { Player: 1 });
        Assert.Contains(log, e => e is PlayerWon { Player: 2 });
        Assert.Equal([1, 2], world.Winners);
    }

    [Fact]
    public void Battles_are_deterministic()
    {
        ulong Battle()
        {
            var world = World();
            for (var i = 0; i < 8; i++)
            {
                world.SpawnUnit("A", 1, FixVec2.CellCenter(5 + i % 4, 5 + i / 4), stats: Tank(25, Cannon()));
                world.SpawnUnit("B", 2, FixVec2.CellCenter(25 + i % 4, 25 + i / 4), stats: Tank(0, Cannon(energy: true, damage: 30)));
            }

            world.Issue(new MoveCommand(1, world.Units.Where(u => u.Owner == 1).Select(u => u.Id).ToList(), 22, 22));
            Run(world, 1500);
            return world.StateHash();
        }

        Assert.Equal(Battle(), Battle());
    }
}
