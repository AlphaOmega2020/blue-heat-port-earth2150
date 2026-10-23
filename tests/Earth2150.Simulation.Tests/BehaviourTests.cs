using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The combat unit scripts (SimWorld.Behaviour): units\Tank ("Normal"), units\AdvancedTank ("Profi") and units\Ai\Tank
/// (computer players): idle fights with their leash, hold position, fire modes, target choice, retreats, patrol, escort,
/// ground fire, order lists and their determinism.
/// </summary>
public class BehaviourTests
{
    private static WeaponStats Gun(int range = 3, int damage = 20, bool supply = false, int magazine = 1, int ammoType = 4, int area = 0) => new()
    {
        Id = "GUN" + range,
        Range = Fix.FromInt(range),
        Damage = damage,
        ShootDelay = 10,
        NeedsSupply = supply,
        MagazineSize = magazine,
        AmmoType = ammoType,
        AreaRadius = Fix.FromInt(area),
    };

    private static UnitStats Tank(int hp = 200, int sight = 30, params WeaponStats[] weapons) =>
        new() { MaxHp = hp, SightRadius = sight, Weapons = weapons };

    private static SimWorld World(int width = 60, int height = 40) => new(new NavGrid(width, height), seed: 11);

    private static List<SimEvent> Run(SimWorld world, int ticks, Action? each = null)
    {
        var log = new List<SimEvent>();
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            log.AddRange(world.Events);
            each?.Invoke();
        }

        return log;
    }

    private static void Set(SimWorld world, int player, Unit unit, StanceKind kind, int value) =>
        world.Issue(new SetStanceCommand(player, [unit.Id], kind, value));

    private static Unit Profi(SimWorld world, Unit unit)
    {
        Set(world, unit.Owner, unit, StanceKind.Script, (int)UnitScript.Advanced);
        return unit;
    }

    // ---------------------------------------------------------------- idle fights and their leash

    [Fact]
    public void Normal_units_chase_an_enemy_in_sight_but_turn_back_beyond_12_cells_and_return_to_where_they_stood()
    {
        var world = World();
        var tank = world.SpawnUnit("T", 1, FixVec2.CellCenter(5, 20), stats: Tank(weapons: Gun(range: 3)));
        var enemy = world.SpawnUnit("E", 2, FixVec2.CellCenter(25, 20), stats: new UnitStats { MaxHp = 1000 });
        int farthest = 0, backAfter = 0;
        Run(world, 40 * SimWorld.TicksPerSecond, () =>
        {
            var x = tank.Position.Cell.X;
            farthest = System.Math.Max(farthest, x);
            if (farthest >= 17 && x <= 6 && backAfter == 0)
                backAfter = world.Tick;
        });

        Assert.InRange(farthest, 17, 19); // Distance(anchor, here) > 12 ends the chase (S4)
        Assert.True(backAfter > 0, "the unit drove back to where the fight began");
        Assert.Equal(1000, enemy.Hp);
    }

    [Fact]
    public void Profi_follow_enemy_has_no_limit_and_hold_area_turns_back_beyond_8_cells()
    {
        int Farthest(MovementMode mode, out int enemyHp)
        {
            var world = World();
            var tank = Profi(world, world.SpawnUnit("T", 1, FixVec2.CellCenter(5, 20), stats: Tank(weapons: Gun(range: 3))));
            Set(world, 1, tank, StanceKind.Movement, (int)mode);
            var enemy = world.SpawnUnit("E", 2, FixVec2.CellCenter(25, 20), stats: new UnitStats { MaxHp = 1000 });
            var farthest = 0;
            Run(world, 40 * SimWorld.TicksPerSecond, () => farthest = System.Math.Max(farthest, tank.Position.Cell.X));
            enemyHp = enemy.Hp;
            return farthest;
        }

        Assert.True(Farthest(MovementMode.FollowEnemy, out var chased) >= 21);
        Assert.True(chased < 1000, "the Profi unit followed the enemy into range");
        Assert.InRange(Farthest(MovementMode.HoldArea, out var held), 13, 15);
        Assert.Equal(1000, held);
    }

    [Fact]
    public void Units_go_for_an_enemy_unit_before_a_nearer_building()
    {
        var world = World();
        var tank = world.SpawnUnit("T", 1, FixVec2.CellCenter(5, 20), stats: Tank(weapons: Gun(range: 3)));
        var building = world.SpawnStructure("B", 2, (9, 20), 0, new UnitStats { MaxHp = 800, Structure = new StructureStats() }, [(9, 20)]);
        var enemy = world.SpawnUnit("E", 2, FixVec2.CellCenter(14, 20), stats: new UnitStats { MaxHp = 1000 });
        Run(world, 2 * SimWorld.ScriptCycleTicks);
        Assert.Equal(enemy.Id, tank.AttackOrderTargetId);
        Assert.Equal(800, building.Hp);
    }

    [Fact]
    public void Feste_Position_never_moves_and_fires_once_the_enemy_is_in_range()
    {
        var world = World();
        var tank = world.SpawnUnit("T", 1, FixVec2.CellCenter(5, 20), stats: Tank(weapons: Gun(range: 3)));
        world.Issue(new HoldPositionCommand(1, [tank.Id]));
        var enemy = world.SpawnUnit("E", 2, FixVec2.CellCenter(12, 20), stats: new UnitStats { MaxHp = 1000 });
        Run(world, 10 * SimWorld.TicksPerSecond);
        Assert.Equal(MovementMode.HoldPosition, tank.Behaviour.Movement);
        Assert.Equal((5, 20), tank.Position.Cell);
        Assert.Equal(1000, enemy.Hp);

        world.Issue(new MoveCommand(2, [enemy.Id], 7, 20));
        Run(world, 10 * SimWorld.TicksPerSecond);
        Assert.Equal((5, 20), tank.Position.Cell);
        Assert.True(enemy.Hp < 1000);
    }

    // ---------------------------------------------------------------- fire modes and target choice (Profi)

    [Fact]
    public void Verteidigung_only_shoots_back_at_its_attacker()
    {
        var world = World();
        var tank = Profi(world, world.SpawnUnit("T", 1, FixVec2.CellCenter(5, 20), stats: Tank(weapons: Gun(range: 6))));
        Set(world, 1, tank, StanceKind.Fire, (int)FireMode.ReturnFire);
        var passer = world.SpawnUnit("P", 2, FixVec2.CellCenter(8, 20), stats: new UnitStats { MaxHp = 1000 });
        var log = Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.DoesNotContain(log, e => e is WeaponFired f && f.UnitId == tank.Id);
        Assert.Equal(1000, passer.Hp);

        var shooter = world.SpawnUnit("S", 2, FixVec2.CellCenter(9, 22), stats: Tank(hp: 1000, weapons: Gun(range: 6, damage: 5)));
        log = Run(world, 10 * SimWorld.TicksPerSecond);
        var hit = log.OfType<UnitDamaged>().First(d => d.UnitId == tank.Id).Tick;
        var answered = log.OfType<WeaponFired>().Where(f => f.UnitId == tank.Id).ToList();
        Assert.NotEmpty(answered);
        Assert.All(answered, f => Assert.True(f.Tick >= hit && f.TargetId == shooter.Id));
        Assert.Equal(1000, passer.Hp);
    }

    [Fact]
    public void Feuerpause_fires_only_when_ordered()
    {
        var world = World();
        var tank = Profi(world, world.SpawnUnit("T", 1, FixVec2.CellCenter(5, 20), stats: Tank(hp: 5000, weapons: Gun(range: 6))));
        Set(world, 1, tank, StanceKind.Fire, (int)FireMode.HoldFire);
        var shooter = world.SpawnUnit("S", 2, FixVec2.CellCenter(9, 20), stats: Tank(hp: 1000, weapons: Gun(range: 6, damage: 5)));
        var log = Run(world, 6 * SimWorld.TicksPerSecond);
        Assert.Contains(log, e => e is UnitDamaged d && d.UnitId == tank.Id);
        Assert.DoesNotContain(log, e => e is WeaponFired f && f.UnitId == tank.Id);

        world.Issue(new AttackCommand(1, [tank.Id], shooter.Id));
        log = Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.Contains(log, e => e is WeaponFired f && f.UnitId == tank.Id && f.TargetId == shooter.Id);
    }

    [Fact]
    public void Profi_picks_the_nearest_or_the_weakest_enemy_in_sight()
    {
        int Choice(TargetChoice choice, out int near, out int weak)
        {
            var world = World();
            var tank = Profi(world, world.SpawnUnit("T", 1, FixVec2.CellCenter(5, 20), stats: Tank(weapons: Gun(range: 3))));
            Set(world, 1, tank, StanceKind.Targeting, (int)choice);
            near = world.SpawnUnit("N", 2, FixVec2.CellCenter(12, 20), stats: new UnitStats { MaxHp = 500 }).Id;
            weak = world.SpawnUnit("W", 2, FixVec2.CellCenter(16, 22), stats: new UnitStats { MaxHp = 100 }).Id;
            Run(world, 2 * SimWorld.ScriptCycleTicks);
            return tank.AttackOrderTargetId;
        }

        Assert.Equal(Choice(TargetChoice.Nearest, out var near, out _), near);
        Assert.Equal(Choice(TargetChoice.Weakest, out _, out var weak), weak);
    }

    [Fact]
    public void Idle_artillery_waits_for_orders_but_the_computer_players_does_not()
    {
        bool Fires(bool computer)
        {
            var world = World();
            if (computer)
                world.SetComputerPlayer(1);
            var gun = world.SpawnUnit("A", 1, FixVec2.CellCenter(5, 20), stats: Tank(weapons: Gun(range: 10, ammoType: SimWorld.ArtilleryAmmoType)));
            world.SpawnUnit("E", 2, FixVec2.CellCenter(10, 20), stats: new UnitStats { MaxHp = 1000 });
            return Run(world, 4 * SimWorld.TicksPerSecond).Any(e => e is WeaponFired f && f.UnitId == gun.Id);
        }

        Assert.False(Fires(computer: false));
        Assert.True(Fires(computer: true));
    }

    // ---------------------------------------------------------------- retreat

    [Fact]
    public void Automatic_retreat_by_hit_points_follows_the_thresholds()
    {
        bool Retreats(RetreatMode mode, int hp)
        {
            var world = World();
            var tank = Profi(world, world.SpawnUnit("T", 1, FixVec2.CellCenter(20, 20), stats: Tank(hp: 1000, weapons: Gun(range: 6))));
            Set(world, 1, tank, StanceKind.Retreat, (int)mode);
            Set(world, 1, tank, StanceKind.Fire, (int)FireMode.HoldFire);
            world.Step();
            world.ScriptSetHp(tank.Id, hp + 5);
            world.SpawnUnit("S", 2, FixVec2.CellCenter(24, 20), stats: Tank(hp: 1000, weapons: Gun(range: 6, damage: 5)));
            var retreated = false;
            Run(world, 3 * SimWorld.TicksPerSecond, () => retreated |= tank.Order == UnitOrder.Retreat);
            return retreated;
        }

        Assert.True(Retreats(RetreatMode.Hp50, 500)); // 50 % or less
        Assert.False(Retreats(RetreatMode.Hp50, 600));
        Assert.True(Retreats(RetreatMode.Hp25, 240)); // below 25 %
        Assert.False(Retreats(RetreatMode.Hp25, 400));
        Assert.False(Retreats(RetreatMode.None, 100));
    }

    [Fact]
    public void Retreat_drives_away_from_the_nearest_enemy_until_none_is_in_sight()
    {
        var world = World(80, 40);
        var tank = Profi(world, world.SpawnUnit("T", 1, FixVec2.CellCenter(30, 20), stats: Tank(sight: 8, weapons: Gun(range: 3))));
        Set(world, 1, tank, StanceKind.Fire, (int)FireMode.HoldFire);
        world.SpawnUnit("E", 2, FixVec2.CellCenter(34, 20), stats: new UnitStats { MaxHp = 1000 });
        world.Issue(new RetreatCommand(1, [tank.Id]));
        world.Step();
        Assert.Equal(UnitOrder.Retreat, tank.Order);
        Run(world, 30 * SimWorld.TicksPerSecond);
        Assert.True(tank.Position.Cell.X <= 26, $"at {tank.Position.Cell}");
        Assert.Equal(UnitOrder.Idle, tank.Order); // nothing in sight any more
    }

    [Fact]
    public void Profi_retreats_when_an_ammunition_weapon_runs_empty()
    {
        var world = World();
        var tank = Profi(world, world.SpawnUnit("T", 1, FixVec2.CellCenter(20, 20), stats: Tank(weapons: Gun(range: 6, supply: true, magazine: 2))));
        Set(world, 1, tank, StanceKind.Retreat, (int)RetreatMode.NoAmmo);
        world.SpawnUnit("E", 2, FixVec2.CellCenter(24, 20), stats: new UnitStats { MaxHp = 1000 });
        var retreated = false;
        Run(world, 5 * SimWorld.TicksPerSecond, () => retreated |= tank.Order == UnitOrder.Retreat);
        Assert.True(retreated);
        Assert.Equal(0, tank.Weapons[0].Ammo);
    }

    [Fact]
    public void Computer_players_units_flee_with_empty_ammunition_and_refuse_attacks()
    {
        var world = World();
        world.SetComputerPlayer(2);
        var ai = world.SpawnUnit("A", 2, FixVec2.CellCenter(20, 20), stats: Tank(weapons: Gun(range: 6, supply: true, magazine: 2)));
        world.ScriptSetAmmo(ai.Id, 0);
        var human = world.SpawnUnit("H", 1, FixVec2.CellCenter(25, 20), stats: Tank(hp: 1000, weapons: Gun(range: 6, damage: 5)));
        Assert.Equal(UnitScript.Computer, world.ScriptOf(ai));
        Assert.Equal(UnitScript.Normal, world.ScriptOf(human));

        var fled = false;
        Run(world, 4 * SimWorld.TicksPerSecond, () => fled |= ai.Order == UnitOrder.Retreat);
        Assert.True(fled, "hit with nothing to fire: Ai\\Tank flees");
        world.Issue(new AttackCommand(2, [ai.Id], human.Id));
        world.Step();
        Assert.NotEqual(UnitOrder.Attack, ai.Order);
    }

    // ---------------------------------------------------------------- patrol, escort, ground fire

    [Fact]
    public void Patrol_goes_back_and_forth_between_the_two_points()
    {
        var world = World();
        var tank = world.SpawnUnit("T", 1, FixVec2.CellCenter(5, 10), stats: Tank(weapons: Gun()));
        world.Issue(new PatrolCommand(1, [tank.Id], 15, 10));
        int atB = 0, atA = 0;
        var last = 0;
        Run(world, 60 * SimWorld.TicksPerSecond, () =>
        {
            var x = tank.Position.Cell.X;
            if (x == 15 && last != 15)
                atB++;
            if (x == 5 && last != 5)
                atA++;
            last = x;
        });

        Assert.Equal(UnitOrder.Patrol, tank.Order);
        Assert.True(atB >= 2 && atA >= 2, $"B {atB}, A {atA}");
    }

    [Fact]
    public void Patrol_fights_what_it_meets_and_then_goes_on()
    {
        var world = World();
        var tank = world.SpawnUnit("T", 1, FixVec2.CellCenter(5, 10), stats: Tank(sight: 6, weapons: Gun(range: 3, damage: 100)));
        world.Issue(new PatrolCommand(1, [tank.Id], 25, 10));
        var enemy = world.SpawnUnit("E", 2, FixVec2.CellCenter(15, 13), stats: new UnitStats { MaxHp = 200 });
        var engaged = false;
        Run(world, 40 * SimWorld.TicksPerSecond, () => engaged |= tank.Order == UnitOrder.Attack && tank.Behaviour.Engagement == Engagement.Patrol);
        Assert.True(engaged);
        Assert.Null(world.Find(enemy.Id));
        Assert.Equal(UnitOrder.Patrol, tank.Order);
    }

    [Fact]
    public void Escort_keeps_next_to_the_escorted_unit()
    {
        var world = World();
        var convoy = world.SpawnUnit("C", 1, FixVec2.CellCenter(5, 20), stats: new UnitStats { MaxHp = 300, Speed = Fix.FromInt(1) });
        var guard = world.SpawnUnit("G", 1, FixVec2.CellCenter(4, 21), stats: Tank(weapons: Gun()));
        world.Issue(new EscortCommand(1, [guard.Id], convoy.Id));
        world.Issue(new MoveCommand(1, [convoy.Id], 40, 20));
        var widest = 0;
        Run(world, 50 * SimWorld.TicksPerSecond, () =>
        {
            if (world.Tick > 3 * SimWorld.TicksPerSecond)
                widest = System.Math.Max(widest, SimWorld.ScriptDistance(guard.Position.Cell, convoy.Position.Cell));
        });

        Assert.Equal(UnitOrder.Escort, guard.Order);
        Assert.Equal((-1, 1), guard.Behaviour.EscortOffset);
        Assert.InRange(SimWorld.ScriptDistance(guard.Position.Cell, (convoy.Position.Cell.X - 1, convoy.Position.Cell.Y + 1)), 0, 1);
        Assert.True(widest <= 4, $"fell behind by {widest}");

        world.ScriptKillUnit(convoy.Id);
        Run(world, 2 * SimWorld.ScriptCycleTicks);
        Assert.Equal(UnitOrder.Idle, guard.Order);
    }

    [Fact]
    public void Ground_fire_closes_in_and_shells_the_point_for_ever()
    {
        var world = World();
        var gun = world.SpawnUnit("A", 1, FixVec2.CellCenter(5, 20), stats: Tank(weapons: Gun(range: 8, damage: 50, ammoType: SimWorld.ArtilleryAmmoType, area: 2)));
        var victim = world.SpawnUnit("V", 2, FixVec2.CellCenter(25, 20), stats: new UnitStats { MaxHp = 5000 });
        world.Issue(new FireAtPointCommand(1, [gun.Id], 25, 20));
        var log = Run(world, 30 * SimWorld.TicksPerSecond);
        var shots = log.OfType<WeaponFired>().Where(f => f.UnitId == gun.Id).ToList();
        Assert.True(shots.Count >= 5);
        Assert.All(shots, s => Assert.Equal(0, s.TargetId));
        Assert.True(gun.Position.Cell.X >= 16, "drove into range first");
        Assert.True(victim.Hp < 5000);
        Assert.Equal(UnitOrder.FireAtPoint, gun.Order);
        // One salvo per 20-tick cycle at most (CannonFireGround(-1, …, 1) every cycle), though the gun reloads in 10.
        var gaps = shots.Zip(shots.Skip(1), (a, b) => b.Tick - a.Tick).ToList();
        Assert.All(gaps, g => Assert.True(g >= SimWorld.ScriptCycleTicks - 1, $"gap {g}"));
    }

    [Fact]
    public void Fights_end_when_the_target_becomes_an_ally_and_escorts_spare_their_convoy()
    {
        // As in ED 251: the players start as enemies and the mission script makes them allies after the first tick.
        var world = World();
        var convoy = world.SpawnUnit("C", 8, FixVec2.CellCenter(10, 20), stats: new UnitStats { MaxHp = 30000, Speed = Fix.FromInt(1) });
        var guards = Enumerable.Range(0, 4).Select(i => world.SpawnUnit("G", 1, FixVec2.CellCenter(8, 18 + i), stats: Tank(weapons: Gun(range: 6, area: 1)))).ToList();
        world.Step();
        world.Scripting.SetRelation(1, 8, Simulation.Scripting.Relation.Ally);
        world.Scripting.SetRelation(8, 1, Simulation.Scripting.Relation.Ally);
        world.SpawnUnit("E", 2, FixVec2.CellCenter(16, 20), stats: Tank(hp: 3000, weapons: Gun(range: 6)));
        world.Issue(new EscortCommand(1, guards.Select(g => g.Id).ToList(), convoy.Id));
        world.Issue(new MoveCommand(8, [convoy.Id], 30, 20));
        var log = Run(world, 20 * SimWorld.TicksPerSecond);
        Assert.Contains(log, e => e is WeaponFired f && guards.Any(g => g.Id == f.UnitId));
        Assert.DoesNotContain(log, e => e is WeaponFired f && guards.Any(g => g.Id == f.UnitId) && f.TargetId == convoy.Id);
    }

    // ---------------------------------------------------------------- order lists

    [Fact]
    public void Shift_orders_wait_until_the_unit_is_done()
    {
        var world = World();
        var tank = world.SpawnUnit("T", 1, FixVec2.CellCenter(5, 5), stats: Tank(weapons: Gun()));
        world.Issue(new MoveCommand(1, [tank.Id], 15, 5));
        world.Issue(new MoveCommand(1, [tank.Id], 15, 15, Queue: OrderQueue.Append));
        world.Issue(new MoveCommand(1, [tank.Id], 5, 15, Queue: OrderQueue.Append));
        var visited = new List<(int, int)>();
        Run(world, 40 * SimWorld.TicksPerSecond, () =>
        {
            var cell = tank.Position.Cell;
            if (cell is (15, 5) or (15, 15) or (5, 15) && (visited.Count == 0 || visited[^1] != cell))
                visited.Add(cell);
        });

        Assert.Equal([(15, 5), (15, 15), (5, 15)], visited);
        Assert.Empty(tank.Behaviour.QueuedOrders);

        // An order given now clears the list.
        world.Issue(new MoveCommand(1, [tank.Id], 10, 10, Queue: OrderQueue.Append));
        world.Issue(new MoveCommand(1, [tank.Id], 20, 20, Queue: OrderQueue.Append));
        world.Issue(new MoveCommand(1, [tank.Id], 6, 6));
        world.Step();
        Assert.Empty(tank.Behaviour.QueuedOrders);
    }

    [Fact]
    public void Recorded_orders_play_back_and_loop_with_Wiederholen()
    {
        var world = World();
        var tank = world.SpawnUnit("T", 1, FixVec2.CellCenter(5, 5), stats: Tank(weapons: Gun()));
        world.Issue(new RecordOrdersCommand(1, [tank.Id]));
        world.Issue(new MoveCommand(1, [tank.Id], 12, 5, Queue: OrderQueue.Record));
        world.Issue(new MoveCommand(1, [tank.Id], 5, 5, Queue: OrderQueue.Record));
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.Equal((5, 5), tank.Position.Cell); // recorded only
        Assert.Equal(2, tank.Behaviour.RecordedOrders.Count);

        world.Issue(new SetOrderRepeatCommand(1, [tank.Id], true));
        world.Issue(new ExecuteOrdersCommand(1, [tank.Id]));
        int trips = 0;
        var last = 5;
        Run(world, 40 * SimWorld.TicksPerSecond, () =>
        {
            var x = tank.Position.Cell.X;
            if (x == 12 && last != 12)
                trips++;
            last = x;
        });

        Assert.True(trips >= 3, $"{trips} trips");
        Assert.True(tank.Behaviour.Repeat);
        Assert.NotEmpty(tank.Behaviour.QueuedOrders); // the list goes round: what was started is back at its end
        Assert.Equal(2, tank.Behaviour.RecordedOrders.Count);
    }

    // ---------------------------------------------------------------- determinism

    private static SimWorld Battle()
    {
        var world = World();
        world.SetComputerPlayer(2);
        var a = world.SpawnUnit("A", 1, FixVec2.CellCenter(5, 10), stats: Tank(weapons: Gun(range: 4)));
        var b = world.SpawnUnit("B", 1, FixVec2.CellCenter(5, 14), stats: Tank(weapons: Gun(range: 5, supply: true, magazine: 4)));
        var c = world.SpawnUnit("C", 1, FixVec2.CellCenter(6, 18), stats: Tank(weapons: Gun(range: 8, ammoType: SimWorld.ArtilleryAmmoType, area: 1)));
        world.Issue(new SetStanceCommand(1, [b.Id], StanceKind.Script, (int)UnitScript.Advanced));
        world.Issue(new SetStanceCommand(1, [b.Id], StanceKind.Retreat, (int)RetreatMode.NoAmmo));
        world.Issue(new PatrolCommand(1, [a.Id], 20, 10));
        world.Issue(new FireAtPointCommand(1, [c.Id], 24, 18));
        world.Issue(new MoveCommand(1, [b.Id], 15, 14, Queue: OrderQueue.Append));
        for (var i = 0; i < 4; i++)
            world.SpawnUnit("E", 2, FixVec2.CellCenter(30, 10 + 3 * i), stats: Tank(weapons: Gun(range: 4, supply: true, magazine: 3)));
        return world;
    }

    [Fact]
    public void Scripts_are_deterministic_and_carried_exactly_by_world_snapshots()
    {
        var one = Battle();
        var two = Battle();
        for (var i = 0; i < 600; i++)
        {
            one.Step();
            two.Step();
            Assert.True(one.StateHash() == two.StateHash(), $"diverged at tick {one.Tick}");
        }

        var json = JsonSerializer.Serialize(one.CaptureSnapshot());
        var restored = World();
        restored.SetComputerPlayer(2);
        restored.StatsResolver = type => one.Units.FirstOrDefault(u => u.TypeId == type)?.Stats ?? new UnitStats { MaxHp = 100 };
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(one.StateHash(), restored.StateHash());
        for (var i = 0; i < 600; i++)
        {
            one.Step();
            restored.Step();
            Assert.True(one.StateHash() == restored.StateHash(), $"restored world diverged at tick {one.Tick}");
        }
    }

    [Fact]
    public void Settings_travel_with_the_unit_and_only_where_the_script_has_them()
    {
        var world = World();
        var tank = world.SpawnUnit("T", 1, FixVec2.CellCenter(5, 5), stats: Tank(weapons: Gun()));
        world.Issue(new SetStanceCommand(1, [tank.Id], StanceKind.Fire, (int)FireMode.HoldFire)); // Normal: no fire modes
        world.Issue(new SetStanceCommand(1, [tank.Id], StanceKind.Movement, (int)MovementMode.HoldArea)); // nor hold area
        world.Step();
        Assert.Equal(FireMode.FireAtWill, tank.Behaviour.Fire);
        Assert.Equal(MovementMode.FollowEnemy, tank.Behaviour.Movement);

        Profi(world, tank);
        Set(world, 1, tank, StanceKind.Movement, (int)MovementMode.HoldArea);
        Set(world, 1, tank, StanceKind.Retreat, (int)RetreatMode.Hp25);
        world.Step();
        var carried = SimWorld.CaptureEntity(tank);
        var other = World();
        var copy = other.RestoreEntity(carried, FixVec2.CellCenter(9, 9));
        Assert.Equal(UnitScript.Advanced, copy.Behaviour.Script);
        Assert.Equal(MovementMode.HoldArea, copy.Behaviour.Movement);
        Assert.Equal(RetreatMode.Hp25, copy.Behaviour.Retreat);
    }
}
