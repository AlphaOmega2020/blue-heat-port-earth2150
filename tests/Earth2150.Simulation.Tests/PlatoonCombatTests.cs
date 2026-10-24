using System.Text.Json;
using Earth2150.Simulation.Diagnostics;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Platoons in a fight (issue #10): the platoon looks for targets, chases and fires as a group.</summary>
public class PlatoonCombatTests
{
    private static readonly WeaponStats Gun = new()
    {
        Id = "TESTGUN", Range = Fix.FromInt(6), Damage = 30, ShootDelay = 12, ProjectileSpeed = Fix.FromRatio(1, 2),
    };

    private static readonly WeaponStats AntiAirGun = new()
    {
        Id = "AAGUN", Range = Fix.FromInt(6), Damage = 30, ShootDelay = 12, ProjectileSpeed = Fix.FromRatio(1, 2), CanTargetAir = true,
    };

    private static readonly WeaponStats LongGun = new() { Id = "LONG", Range = Fix.FromInt(30), Damage = 1, ShootDelay = 20 };

    private static readonly UnitStats Tank = new() { MaxHp = 300, Cost = 400, Weapons = [Gun] };
    private static readonly UnitStats SharpEyedTank = new() { MaxHp = 3000, Cost = 400, Weapons = [Gun], SightRadius = 40 };
    private static readonly UnitStats AntiAirTank = new() { MaxHp = 300, Cost = 400, Weapons = [AntiAirGun] };
    private static readonly UnitStats Dummy = new() { MaxHp = 300, Speed = Fix.Zero };
    private static readonly UnitStats Sturdy = new() { MaxHp = 5000, Speed = Fix.Zero };
    private static readonly UnitStats Gunner = new() { MaxHp = 5000, Speed = Fix.Zero, Weapons = [LongGun], SightRadius = 40 };
    private static readonly UnitStats Chopper = new() { MaxHp = 300, Movement = MovementClass.Air, Speed = Fix.Zero };
    private static readonly UnitStats Wall = new() { MaxHp = 300, Speed = Fix.Zero, Works = WorksKind.Wall };
    private static readonly UnitStats Barracks = new() { MaxHp = 5000, Speed = Fix.Zero, Structure = new StructureStats() };

    private static readonly UnitStats Runner = new() { MaxHp = 5000, Speed = Fix.FromInt(6), SightRadius = 40 };

    /// <summary>Unit types by name, so that a snapshot can give a restored unit the stats it had.</summary>
    private static readonly Dictionary<string, UnitStats> Types = new()
    {
        ["TANK"] = Tank, ["SHARP"] = SharpEyedTank, ["AA"] = AntiAirTank, ["DUMMY"] = Dummy, ["STURDY"] = Sturdy, ["GUNNER"] = Gunner,
        ["CHOPPER"] = Chopper, ["WALL"] = Wall, ["BASE"] = Barracks, ["RUNNER"] = Runner,
    };

    private static string TypeOf(UnitStats stats) => Types.First(kv => ReferenceEquals(kv.Value, stats)).Key;

    private static SimWorld NewWorld(Action<NavGrid>? terrain = null)
    {
        var nav = new NavGrid(64, 64);
        terrain?.Invoke(nav);
        return new SimWorld(nav, seed: 11) { StatsResolver = id => Types.GetValueOrDefault(id) ?? Tank };
    }

    /// <summary>A 3x2 block of player 1's units with the top left corner at (x, y), in a platoon (the first leads).</summary>
    private static (Platoon Platoon, List<Unit> Units) Squad(SimWorld world, int x, int y, UnitStats? stats = null, PlatoonMovementMode mode = PlatoonMovementMode.HoldPosition)
    {
        var units = new List<Unit>();
        for (var i = 0; i < 6; i++)
            units.Add(world.SpawnUnit(TypeOf(stats ?? Tank), 1, FixVec2.CellCenter(x + i % 3, y + i / 3), 0, stats ?? Tank));
        world.Issue(new CreatePlatoonCommand(1, units.Select(u => u.Id).ToList()));
        world.Step();
        var platoon = world.Platoons.Last();
        if (mode != PlatoonMovementMode.HoldPosition)
        {
            world.Issue(new SetPlatoonMovementModeCommand(1, platoon.Id, mode));
            world.Step();
        }

        return (platoon, units);
    }

    private static Unit Enemy(SimWorld world, int x, int y, UnitStats? stats = null) =>
        world.SpawnUnit(TypeOf(stats ?? Dummy), 2, FixVec2.CellCenter(x, y), 0, stats ?? Dummy);

    private static List<int> Ids(Platoon platoon) => platoon.Members.Select(m => m.UnitId).ToList();

    private static void RunUntil(SimWorld world, Func<bool> done, int maxTicks, string what)
    {
        for (var i = 0; i < maxTicks; i++)
        {
            world.Step();
            if (done())
                return;
        }

        Assert.Fail($"{what}: not done after {maxTicks} ticks");
    }

    private static void AssertInPlaces(SimWorld world, Platoon platoon, int slack = 1)
    {
        for (var i = 0; i < 12 * SimWorld.TicksPerSecond; i++)
            world.Step();
        foreach (var m in platoon.Members)
        {
            var expected = (platoon.GoalCell.X + m.Dx, platoon.GoalCell.Y + m.Dy);
            var cell = world.Find(m.UnitId)!.Position.Cell;
            Assert.True(System.Math.Max(System.Math.Abs(cell.X - expected.Item1), System.Math.Abs(cell.Y - expected.Item2)) <= slack, $"unit {m.UnitId} at {cell}, place {expected}");
        }
    }

    // ---------------------------------------------------------------- looking for targets

    [Fact]
    public void A_platoon_that_follows_enemies_chases_what_any_member_sees_and_stands_in_formation_afterwards()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10, mode: PlatoonMovementMode.FollowEnemy);
        var enemy = Enemy(world, 8, 20); // only the rear members see it (their sight is 10 cells beyond which the leader is)
        var leaderBefore = platoon.LeaderId;
        RunUntil(world, () => platoon.Engagement == PlatoonEngagement.Chase, 60, "a target is picked");
        Assert.Equal(enemy.Id, platoon.EngageTargetId);
        Assert.NotEqual(leaderBefore, platoon.LeaderId); // the member that saw it leads
        Assert.Equal(0, platoon.Members.Select((m, i) => (m, i)).Single(x => x.m.UnitId == platoon.LeaderId).i);

        RunUntil(world, () => !enemy.IsAlive, 3000, "the enemy is destroyed");
        RunUntil(world, () => platoon.Engagement == PlatoonEngagement.Idle, 400, "back to looking");
        Assert.Equal(0, platoon.EngageTargetId);
        AssertInPlaces(world, platoon, slack: 2);
    }

    [Fact]
    public void A_platoon_that_holds_its_position_fires_from_where_it_stands_and_never_walks_to_a_target()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10);
        var far = Enemy(world, 8, 20); // seen by the rear members, out of everyone's range
        var start = units.Select(u => u.Position).ToList();
        for (var i = 0; i < 300; i++)
            world.Step();
        Assert.Equal(PlatoonEngagement.Idle, platoon.Engagement);
        Assert.True(far.IsAlive);
        Assert.Equal(start, units.Select(u => u.Position).ToList()); // nobody moved

        var near = Enemy(world, 8, 16); // in range of the rear members (and of one in the front row)
        RunUntil(world, () => platoon.Engagement == PlatoonEngagement.Chase, 60, "the platoon takes it");
        Assert.Equal(near.Id, platoon.EngageTargetId);
        var shooter = world.Find(platoon.LeaderId)!;
        Assert.True((near.Position - shooter.Position).Length <= Gun.Range); // the leader is the first member that has it in range
        RunUntil(world, () => !near.IsAlive, 2000, "the enemy is destroyed");
        Assert.Equal(start, units.Select(u => u.Position).ToList());
    }

    [Fact]
    public void Members_no_longer_chase_on_their_own_but_loose_units_and_set_apart_members_do()
    {
        var world = NewWorld();
        world.Combat = world.Combat with { LegacyIdleEngage = true }; // plain test units have no unit script: this is the idle engagement they get from the old rules
        var (platoon, units) = Squad(world, 6, 10);
        var loose = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(30, 10), 0, Tank);
        Enemy(world, 38, 10); // 8 cells from the loose tank, outside its range of 6 but inside its sight for chasing
        Enemy(world, 14, 10); // 6 cells from the platoon's front row (member at (8, 10)): the platoon's business
        world.Issue(new MoveCommand(1, [units[5].Id], 6, 40)); // a member with an order of its own
        for (var i = 0; i < 4; i++)
            world.Step();
        Assert.Equal(UnitOrder.Attack, loose.Order);
        Assert.All(units.Take(5), u => Assert.NotEqual(UnitOrder.Attack, u.Order));
    }

    [Fact]
    public void The_platoon_answers_whoever_hits_a_member_and_marches_to_it()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10, SharpEyedTank, PlatoonMovementMode.FollowEnemy);
        var gunner = Enemy(world, 6, 40, Gunner); // 30 cells away: out of everyone's search, in its own range
        // too far for the leash (22 cells): it is not taken up
        for (var i = 0; i < 200; i++)
            world.Step();
        Assert.Equal(PlatoonEngagement.Idle, platoon.Engagement);
        Assert.Equal(0, platoon.AttackerId); // looked at and cleared

        var near = Enemy(world, 6, 28, Gunner); // 18 cells: it hits the platoon, the platoon answers
        RunUntil(world, () => platoon.Engagement == PlatoonEngagement.Chase && platoon.EngageTargetId == near.Id, 120, "the answer");
        RunUntil(world, () => platoon.Motion == PlatoonMotion.Moving, 60, "the march begins");
        RunUntil(world, () => !near.IsAlive, 6000, "the gunner is destroyed");
        Assert.True(gunner.IsAlive);
    }

    [Fact]
    public void A_target_that_gets_beyond_22_cells_is_given_up()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10, SharpEyedTank, PlatoonMovementMode.FollowEnemy);
        var runner = Enemy(world, 10, 18, Runner);
        RunUntil(world, () => platoon.Engagement == PlatoonEngagement.Chase, 60, "picked");
        world.Issue(new MoveCommand(2, [runner.Id], 60, 60)); // away from the platoon
        RunUntil(world, () => platoon.Engagement == PlatoonEngagement.Idle, 600, "given up");
        Assert.True((runner.Position - world.Find(platoon.LeaderId)!.Position).Length > Fix.FromInt(SimWorld.PlatoonLeashCells) - Fix.FromInt(3));
        Assert.Equal(0, platoon.EngageTargetId);
    }

    [Fact]
    public void Everyone_who_can_reach_the_platoons_target_fires_at_it()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10);
        var target = Enemy(world, 6, 14, Sturdy); // nearest to the leader, in range of everybody
        var decoy = Enemy(world, 11, 10, Sturdy); // nearer to the member at (8, 10) than the target, and also in everybody's range
        RunUntil(world, () => platoon.Engagement == PlatoonEngagement.Chase, 60, "a target is picked");
        Assert.Equal(target.Id, platoon.EngageTargetId);
        world.Step();
        var third = units[2]; // the decoy is 3 cells from it, the target 4.5
        Assert.Equal(target.Id, third.TargetId);
        Assert.NotEqual(decoy.Id, third.TargetId);
    }

    [Fact]
    public void Aircraft_are_not_looked_for_but_anti_aircraft_members_still_shoot_them()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10, AntiAirTank);
        var plain = Squad(world, 20, 10);
        var heli = Enemy(world, 8, 14, Chopper);
        for (var i = 0; i < 30; i++)
            world.Step();
        Assert.Equal(PlatoonEngagement.Idle, platoon.Engagement);
        Assert.Equal(PlatoonEngagement.Idle, plain.Platoon.Engagement);
        Assert.True(units.Any(u => u.TargetId == heli.Id) || !heli.IsAlive, "the guns that can hit aircraft fire at it");
    }

    [Fact]
    public void A_platoon_marching_on_an_order_looks_for_nobody_and_fights_after_arriving()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10, mode: PlatoonMovementMode.FollowEnemy);
        var enemy = Enemy(world, 24, 14);
        world.Issue(new MoveCommand(1, Ids(platoon), 40, 10));
        var engagedWhileMarching = false;
        for (var i = 0; i < 4000 && platoon.Motion != PlatoonMotion.Holding; i++)
        {
            world.Step();
            engagedWhileMarching |= platoon.Motion == PlatoonMotion.Moving && platoon.Engagement != PlatoonEngagement.Idle;
        }

        Assert.False(engagedWhileMarching);
        RunUntil(world, () => !enemy.IsAlive, 4000, "it fights it afterwards");
    }

    [Fact]
    public void A_set_apart_member_is_not_made_leader_or_taken_along_by_the_chase()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10, mode: PlatoonMovementMode.FollowEnemy);
        var stray = units[5];
        world.Issue(new StopCommand(1, [stray.Id])); // an order of its own: set apart, standing
        world.Step();
        var enemy = Enemy(world, 8, 20);
        RunUntil(world, () => !enemy.IsAlive, 5000, "the enemy is destroyed");
        Assert.NotEqual(stray.Id, platoon.LeaderId);
        // It was left alone by the platoon's march (it may well have gone after the enemy by itself, like a loose unit).
        Assert.NotEqual(PlatoonMemberFlags.None, platoon.Members.First(m => m.UnitId == stray.Id).Flags & PlatoonMemberFlags.Detached);
    }

    [Fact]
    public void A_target_nobody_can_get_to_is_not_taken_up()
    {
        var world = NewWorld(terrain: nav =>
        {
            for (var i = 6; i <= 16; i++)
            {
                nav.SetTerrainCost(i, 24, NavGrid.Blocked);
                nav.SetTerrainCost(i, 34, NavGrid.Blocked);
                nav.SetTerrainCost(6, i + 18, NavGrid.Blocked);
                nav.SetTerrainCost(16, i + 18, NavGrid.Blocked);
            }
        });
        world.Profiler = new SimProfiler();
        var (platoon, _) = Squad(world, 8, 18, SharpEyedTank, PlatoonMovementMode.FollowEnemy);
        Enemy(world, 11, 29); // inside a walled box, out of everybody's range
        world.Profiler.Reset();
        for (var i = 0; i < 400; i++)
            world.Step();
        Assert.Equal(PlatoonEngagement.Idle, platoon.Engagement);
        Assert.True(world.Profiler.PathSearches <= 6, $"{world.Profiler.PathSearches} searches");
    }

    // ---------------------------------------------------------------- ordered attacks, walls, the base

    [Fact]
    public void An_ordered_attack_ends_with_the_platoon_back_in_shape_and_no_longer_free()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10);
        var enemy = Enemy(world, 16, 12);
        world.Issue(new AttackCommand(1, Ids(platoon), enemy.Id));
        world.Step();
        Assert.Equal(PlatoonEngagement.Ordered, platoon.Engagement);
        Assert.Equal(enemy.Id, platoon.EngageTargetId);
        Assert.True(platoon.Has(PlatoonFlags.FreeUnits));

        RunUntil(world, () => !enemy.IsAlive, 3000, "the enemy is destroyed");
        RunUntil(world, () => platoon.Engagement == PlatoonEngagement.Idle, 100, "the order is over");
        Assert.False(platoon.Has(PlatoonFlags.FreeUnits));
        Assert.Equal(PlatoonOrder.None, platoon.Order);
        AssertInPlaces(world, platoon, slack: 2);
    }

    [Fact]
    public void Walls_are_targets_only_when_the_platoon_is_told_so()
    {
        var world = NewWorld();
        var (platoon, _) = Squad(world, 6, 10);
        var control = NewWorld();
        Squad(control, 6, 10);
        var wall = Enemy(world, 8, 15, Wall);
        Enemy(control, 8, 15, Wall);
        var loose = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(30, 10), 0, Tank);
        Enemy(world, 30, 15, Wall);
        for (var i = 0; i < 100; i++)
            world.Step();
        Assert.Equal(PlatoonEngagement.Idle, platoon.Engagement);
        Assert.True(wall.IsAlive);
        Assert.Equal(UnitOrder.Idle, loose.Order); // a loose unit leaves walls alone as well

        world.Issue(new SetPlatoonWallsCommand(2, platoon.Id, true)); // not theirs: ignored
        world.Issue(new SetPlatoonWallsCommand(1, 999, true));
        world.Step();
        Assert.False(platoon.Has(PlatoonFlags.TargetWalls));

        world.Issue(new SetPlatoonWallsCommand(1, platoon.Id, true));
        RunUntil(world, () => platoon.Engagement == PlatoonEngagement.Chase && platoon.EngageTargetId == wall.Id, 60, "the wall is taken up");
        RunUntil(world, () => !wall.IsAlive, 2000, "the wall is down");
        Assert.True(control.Find(wall.Id)!.IsAlive);
    }

    [Fact]
    public void Defensive_platoons_that_are_idle_answer_a_threat_at_the_base_and_normal_ones_do_not()
    {
        var world = NewWorld();
        world.SpawnStructure("BASE", 1, (10, 30), 0, Barracks, [(10, 30), (11, 30), (10, 31), (11, 31)]);
        var (defensive, _) = Squad(world, 4, 20);
        var (normal, _) = Squad(world, 4, 40);
        var (busy, _) = Squad(world, 20, 20);
        world.Issue(new SetPlatoonTypeCommand(1, defensive.Id, true));
        world.Issue(new SetPlatoonTypeCommand(1, busy.Id, true));
        world.Issue(new MoveCommand(1, Ids(busy), 50, 20)); // marching on an order: left alone
        world.Step();
        var intruder = Enemy(world, 16, 30, Sturdy); // 5 cells from the building
        RunUntil(world, () => defensive.Engagement == PlatoonEngagement.Ordered, 60, "the defensive platoon is sent");
        Assert.Equal((PlatoonOrder.Attack, intruder.Id), (defensive.Order, defensive.TargetUnitId));
        Assert.Equal(PlatoonEngagement.Idle, normal.Engagement);
        Assert.NotEqual(PlatoonEngagement.Ordered, busy.Engagement);
    }

    // ---------------------------------------------------------------- determinism

    [Fact]
    public void A_fight_replays_and_restores_to_the_same_hashes()
    {
        static (SimWorld World, Platoon Platoon, List<Unit> Units) Build()
        {
            var world = NewWorld();
            var (platoon, units) = Squad(world, 6, 10, SharpEyedTank, PlatoonMovementMode.FollowEnemy);
            Enemy(world, 8, 24);
            Enemy(world, 20, 12, Gunner);
            return (world, platoon, units);
        }

        var (live, platoon, units) = Build();
        var (replayed, _, _) = Build();
        Command[] script =
        [
            new SetPlatoonWallsCommand(1, platoon.Id, true), new AttackCommand(1, [units[0].Id, units[1].Id, units[2].Id, units[3].Id, units[4].Id, units[5].Id], 8),
            new SetPlatoonMovementModeCommand(1, platoon.Id, PlatoonMovementMode.HoldPosition), new MoveCommand(1, [units[0].Id, units[1].Id, units[2].Id, units[3].Id, units[4].Id, units[5].Id], 40, 30),
        ];
        var json = script.Select(CommandCodec.ToJson).ToList();
        var at = new[] { 5, 100, 400, 450 };
        for (var tick = 0; tick < 1200; tick++)
        {
            for (var k = 0; k < script.Length; k++)
            {
                if (at[k] == tick)
                {
                    live.Issue(script[k]);
                    replayed.Issue(CommandCodec.FromJson(json[k]));
                }
            }

            live.Step();
            replayed.Step();
            Assert.True(live.StateHash() == replayed.StateHash(), $"replay diverged at tick {tick}");
        }

        // Carried in the middle of a chase (with an attacker noted) and restored: both go on the same.
        var (chasing, chasingPlatoon, _) = Build();
        for (var i = 0; i < 600 && chasingPlatoon.Engagement != PlatoonEngagement.Chase; i++)
            chasing.Step();
        Assert.Equal(PlatoonEngagement.Chase, chasingPlatoon.Engagement);
        var snapshot = JsonSerializer.Serialize(chasing.CaptureSnapshot());
        var restored = NewWorld();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(snapshot)!);
        Assert.Equal(chasing.StateHash(), restored.StateHash());
        Assert.Equal(snapshot, JsonSerializer.Serialize(restored.CaptureSnapshot()));
        for (var i = 0; i < 500; i++)
        {
            chasing.Step();
            restored.Step();
            Assert.True(chasing.StateHash() == restored.StateHash(), $"restored world diverged at tick {chasing.Tick}");
        }
    }

    [Fact]
    public void A_hand_made_snapshot_cannot_send_a_platoon_after_nothing()
    {
        var live = NewWorld();
        Squad(live, 6, 10);
        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(live.CaptureSnapshot()))!;
        var p = snapshot.Platoons![0];
        p.Engagement = 77;
        p.EngageTarget = -5;
        p.Attacker = int.MinValue;
        var restored = NewWorld();
        restored.ApplySnapshot(snapshot);
        var platoon = restored.Platoons.Single();
        Assert.Equal((PlatoonEngagement.Idle, 0, 0), (platoon.Engagement, platoon.EngageTargetId, platoon.AttackerId));

        p.Engagement = (int)PlatoonEngagement.Chase;
        p.EngageTarget = 99999; // nobody
        var again = NewWorld();
        again.ApplySnapshot(snapshot);
        for (var i = 0; i < 100; i++)
            again.Step();
        Assert.Equal(PlatoonEngagement.Idle, again.Platoons.Single().Engagement);
    }
}
