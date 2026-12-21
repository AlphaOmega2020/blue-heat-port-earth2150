using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

public class CombatTests
{
    private static WeaponStats Cannon(bool energy = false, int damage = 50, bool air = false) => new()
    {
        Id = "TESTGUN",
        Range = Fix.FromInt(6),
        Damage = damage,
        ShootDelay = 10,
        ProjectileSpeed = Fix.FromRatio(1, 2),
        Energy = energy,
        CanTargetAir = air,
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
    /// <summary>A gun tower: a finished building with one cannon (Works None, like UCSBLT).</summary>
    private static Unit Tower(SimWorld world, int owner, int x, int y) =>
        world.SpawnStructure("TOWER", owner, (x, y), 0, new UnitStats { MaxHp = 800, Speed = Fix.Zero, SightRadius = 10, Weapons = [Cannon()], Structure = new StructureStats() }, [(x, y)]);

    private static void Ally(SimWorld world, int a, int b)
    {
        world.Scripting.SetRelation(a, b, Scripting.Relation.Ally);
        world.Scripting.SetRelation(b, a, Scripting.Relation.Ally);
    }

    [Fact]
    public void A_towers_attack_order_ends_with_its_target()
    {
        var world = World();
        var tower = Tower(world, 1, 10, 10);
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(30, 30), stats: Tank()); // far out of reach
        world.Issue(new AttackCommand(1, [tower.Id], target.Id));
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.Equal((UnitOrder.Attack, target.Id), (tower.Order, tower.AttackOrderTargetId)); // kept while out of reach

        world.ScriptKillUnit(target.Id);
        Run(world, 2);
        Assert.Null(world.Find(target.Id));
        Assert.Equal(UnitOrder.Idle, tower.Order);
    }

    [Fact]
    public void The_query_the_HUD_asks_agrees_with_the_attack_order_a_tower_takes()
    {
        // GameHud's attack cursor and mark ask TakesAttackOrder (SelectionController.TowersTakeAttack): it must say what the command does.
        var world = World();
        var tower = Tower(world, 1, 10, 10); // ground-only gun
        var antiAir = world.SpawnStructure("AATOWER", 1, (14, 10), 0, new UnitStats { MaxHp = 800, Speed = Fix.Zero, SightRadius = 10, Weapons = [Cannon(air: true)], Structure = new StructureStats() }, [(14, 10)]);
        var enemy = world.SpawnUnit("B", 2, FixVec2.CellCenter(30, 30), stats: Tank());
        var friend = world.SpawnUnit("B", 3, FixVec2.CellCenter(30, 32), stats: Tank());
        var neutral = world.SpawnUnit("B", SimWorld.NeutralOwner, FixVec2.CellCenter(30, 34), stats: Tank());
        var own = Tower(world, 1, 20, 20);
        var plane = world.SpawnUnit("P", 2, FixVec2.CellCenter(30, 36), stats: new UnitStats { MaxHp = 100, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air });
        Ally(world, 1, 3);
        Assert.True(plane.IsAirborne); // the trigger: a flying target

        void Check(Unit shooter, Unit target, bool taken)
        {
            Assert.Equal(taken, world.TakesAttackOrder(shooter, target));
            world.Issue(new StopCommand(1, [shooter.Id]));
            Run(world, 1);
            Assert.Equal((UnitOrder.Idle, 0), (shooter.Order, shooter.AttackOrderTargetId));
            world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
            Run(world, 1);
            Assert.Equal(taken ? (UnitOrder.Attack, target.Id) : (UnitOrder.Idle, 0), (shooter.Order, shooter.AttackOrderTargetId));
        }

        Check(tower, enemy, taken: true); // the trigger: an order is taken at all
        Check(tower, friend, taken: false);
        Check(tower, neutral, taken: false);
        Check(tower, own, taken: false);
        Check(tower, plane, taken: false); // a ground-only gun cannot hit it, and an ordered target would hold the tower off every other
        Check(antiAir, plane, taken: true);
    }

    [Fact]
    public void A_ground_only_towers_order_ends_when_its_landed_target_takes_off()
    {
        // The order is taken while the aircraft stands; in the air the tower cannot hit it, and as its ordered target it would hold the
        // tower off every other enemy (SelectTarget). The aircraft is armed (only armed ones land on order) and too far away to fight.
        var world = World();
        var tower = Tower(world, 1, 10, 10);
        var plane = world.SpawnUnit("P", 2, FixVec2.CellCenter(33, 33), stats: new UnitStats { MaxHp = 100000, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, TurnRate = 65536, Movement = MovementClass.Air, Weapons = [Cannon()] });
        world.Step();
        world.Issue(new LandCommand(2, [plane.Id]));
        for (var i = 0; i < 100 && !plane.IsGrounded; i++)
            world.Step();
        Assert.True(plane.IsGrounded);
        world.Issue(new AttackCommand(1, [tower.Id], plane.Id));
        Run(world, 2);
        Assert.Equal((UnitOrder.Attack, plane.Id), (tower.Order, tower.AttackOrderTargetId)); // the trigger: taken on the ground

        world.Issue(new MoveCommand(2, [plane.Id], 36, 33));
        for (var i = 0; i < 100 && !plane.IsAirborne; i++)
            world.Step();
        Assert.True(plane.IsAirborne);
        Run(world, 2);
        Assert.Equal((UnitOrder.Idle, 0), (tower.Order, tower.AttackOrderTargetId));
    }

    [Fact]
    public void The_attack_order_query_the_HUDs_cursor_asks_allocates_nothing()
    {
        // The attack mode's cursor asks it for each selected tower (SelectionController.TowersTakeAttack); an aircraft makes it walk the weapons.
        var world = World();
        var tower = Tower(world, 1, 10, 10);
        var plane = world.SpawnUnit("P", 2, FixVec2.CellCenter(30, 36), stats: new UnitStats { MaxHp = 100, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air });
        Assert.True(plane.IsAirborne);
        var taken = 0;
        for (var i = 0; i < 10; i++) // warm-up, as below
            taken += world.TakesAttackOrder(tower, plane) ? 1 : 0;

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            taken += world.TakesAttackOrder(tower, plane) ? 1 : 0;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, taken);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void The_ammunition_queries_the_HUD_asks_every_frame_allocate_nothing()
    {
        // AmmoOf and NeedsAmmo run for every selected building each frame (GameHud.HasAmmoBuilding): a foreach over the weapon list
        // would box its enumerator on each call.
        var tower = Tower(new SimWorld(new NavGrid(40, 40), seed: 7), 1, 10, 10);
        Assert.NotEmpty(tower.Weapons); // the trigger: there is a list to walk
        var sink = 0;
        for (var i = 0; i < 10; i++) // warm-up: the JIT's own allocations are not the queries'
            sink += SimWorld.AmmoOf(tower).Max + (SimWorld.NeedsAmmo(tower) ? 1 : 0);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            sink += SimWorld.AmmoOf(tower).Max + (SimWorld.NeedsAmmo(tower) ? 1 : 0);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(sink >= 0);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Two_towers_ordered_at_different_targets_hash_differently_though_neither_aims_at_anything()
    {
        // Out of reach both towers have no target of their own; the ordered one decides when the order ends (EndsAttackOrder).
        (SimWorld World, Unit Tower) Ordered(int targetIndex)
        {
            var world = World();
            var tower = Tower(world, 1, 10, 10);
            var targets = new[]
            {
                world.SpawnUnit("B", 2, FixVec2.CellCenter(30, 30), stats: Tank()),
                world.SpawnUnit("B", 2, FixVec2.CellCenter(30, 33), stats: Tank()),
            };
            world.Issue(new AttackCommand(1, [tower.Id], targets[targetIndex].Id));
            Run(world, 2);
            return (world, tower);
        }

        var (first, firstTower) = Ordered(0);
        var (same, sameTower) = Ordered(0);
        var (other, otherTower) = Ordered(1);
        Assert.Equal((UnitOrder.Attack, 0), (firstTower.Order, firstTower.TargetId)); // the trigger: ordered, aiming at nothing
        Assert.Equal((UnitOrder.Attack, 0), (otherTower.Order, otherTower.TargetId));
        Assert.NotEqual(firstTower.AttackOrderTargetId, otherTower.AttackOrderTargetId);
        Assert.Equal(first.StateHash(), same.StateHash());
        Assert.NotEqual(first.StateHash(), other.StateHash());
    }

    [Fact]
    public void A_towers_attack_order_ends_when_its_target_becomes_an_ally()
    {
        var world = World();
        var tower = Tower(world, 1, 10, 10);
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(30, 30), stats: Tank());
        world.Issue(new AttackCommand(1, [tower.Id], target.Id));
        Run(world, 1);
        Assert.Equal(UnitOrder.Attack, tower.Order);

        Ally(world, 1, 2);
        Run(world, 1);
        Assert.True(target.IsAlive);
        Assert.Equal(UnitOrder.Idle, tower.Order);
    }

    [Fact]
    public void An_ordered_target_that_became_an_ally_is_not_aimed_at_by_a_unit_between_two_cells()
    {
        // A unit between two cells finishes its step before the attack order is looked at again (UpdateMovementCore), so on that tick only
        // the weapons' choice (SelectTarget) keeps it from aiming at the new ally.
        var world = World();
        var attacker = world.SpawnUnit("A", 1, FixVec2.CellCenter(2, 10), stats: new UnitStats { MaxHp = 200, Speed = Fix.FromRatio(1, 4), SightRadius = 15, Weapons = [Cannon()] });
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(16, 10), stats: Tank()); // seen, out of reach
        world.Issue(new AttackCommand(1, [attacker.Id], target.Id));
        for (var i = 0; i < 10 * SimWorld.TicksPerSecond && !attacker.StepActive; i++)
            world.Step();
        world.Step();
        Assert.True(attacker.StepActive);
        Assert.Equal(target.Id, attacker.TargetId); // aimed at while hostile

        Ally(world, 1, 2);
        world.Step();
        Assert.True(attacker.StepActive); // still between two cells: the order was not looked at this tick
        Assert.Equal(target.Id, attacker.AttackOrderTargetId);
        Assert.Equal(0, attacker.TargetId);
    }

    [Fact]
    public void A_units_attack_order_ends_when_its_target_becomes_an_ally()
    {
        var world = World();
        var attacker = world.SpawnUnit("A", 1, FixVec2.CellCenter(2, 10), stats: new UnitStats { MaxHp = 200, Speed = Fix.FromRatio(1, 4), SightRadius = 15, Weapons = [Cannon()] });
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(16, 10), stats: Tank()); // seen, out of reach: the unit closes in
        world.Issue(new AttackCommand(1, [attacker.Id], target.Id));
        Run(world, SimWorld.TicksPerSecond);
        Assert.Equal((UnitOrder.Attack, target.Id), (attacker.Order, attacker.AttackOrderTargetId));

        Ally(world, 1, 2);
        for (var i = 0; i < 60 * SimWorld.TicksPerSecond && attacker.Order == UnitOrder.Attack; i++)
            world.Step(); // a step under way is finished first; bounded, so a reverted fix ends red
        Assert.True(target.IsAlive); // it ended with the alliance, not with the target
        Assert.Equal((UnitOrder.Idle, 0), (attacker.Order, attacker.AttackOrderTargetId));
    }
}
