using System.Text.Json;
using Earth2150.Simulation.Diagnostics;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Platoons on the move (issue #10): one shared path in chunks, the leader sets the pace, members step to their places.</summary>
public class PlatoonMovementTests
{
    private static readonly WeaponStats Gun = new()
    {
        Id = "TESTGUN", Range = Fix.FromInt(6), Damage = 30, ShootDelay = 12, ProjectileSpeed = Fix.FromRatio(1, 2),
    };

    private static readonly UnitStats Tank = new() { MaxHp = 300, Cost = 400, Weapons = [Gun] };
    private static readonly UnitStats SlowTank = new() { MaxHp = 300, Cost = 400, Weapons = [Gun], Speed = Fix.FromRatio(1, 2) };
    private static readonly UnitStats FastTank = new() { MaxHp = 300, Cost = 400, Weapons = [Gun], Speed = Fix.FromInt(4) };
    private static readonly UnitStats Helicopter = new() { MaxHp = 200, Weapons = [Gun], Movement = MovementClass.Air };

    private static SimWorld NewWorld(int size = 64, Action<NavGrid>? terrain = null)
    {
        var nav = new NavGrid(size, size);
        terrain?.Invoke(nav);
        return new SimWorld(nav, seed: 7) { StatsResolver = _ => Tank };
    }

    /// <summary>A 3x2 block of units of player 1 with its top left corner at (x, y), in a platoon (the first id leads).</summary>
    private static (Platoon Platoon, List<Unit> Units) Squad(SimWorld world, int x, int y, UnitStats? stats = null, int count = 6, int owner = 1)
    {
        var units = new List<Unit>();
        for (var i = 0; i < count; i++)
            units.Add(world.SpawnUnit("TANK", owner, FixVec2.CellCenter(x + i % 3, y + i / 3), 0, stats ?? Tank));
        world.Issue(new CreatePlatoonCommand(owner, units.Select(u => u.Id).ToList()));
        world.Step();
        return (world.Platoons.Last(), units);
    }

    private static List<int> Ids(Platoon platoon) => platoon.Members.Select(m => m.UnitId).ToList();

    private static void RunUntil(SimWorld world, Func<bool> done, int maxTicks, string what)
    {
        // Steps first: the commands issued before are applied by the first step, so "done" is never the state before them.
        for (var i = 0; i < maxTicks; i++)
        {
            world.Step();
            if (done())
                return;
        }

        Assert.Fail($"{what}: not done after {maxTicks} ticks");
    }

    /// <summary>Every member stands on its place: the goal cell plus its offset (cut to the map).</summary>
    private static void AssertInPlaces(SimWorld world, Platoon platoon, int slack = 0)
    {
        // Members shoved aside by late arrivals are sent back by the platoon at rest within a few seconds.
        for (var i = 0; i < 10 * SimWorld.TicksPerSecond; i++)
            world.Step();
        foreach (var m in platoon.Members)
        {
            var expected = (System.Math.Clamp(platoon.GoalCell.X + m.Dx, 0, world.Nav.Width - 1), System.Math.Clamp(platoon.GoalCell.Y + m.Dy, 0, world.Nav.Height - 1));
            var cell = world.Find(m.UnitId)!.Position.Cell;
            Assert.True(System.Math.Max(System.Math.Abs(cell.X - expected.Item1), System.Math.Abs(cell.Y - expected.Item2)) <= slack, $"unit {m.UnitId} at {cell}, place {expected}");
        }
    }

    // ---------------------------------------------------------------- the weakest class sets the way

    private static readonly UnitStats Hovercraft = new() { MaxHp = 300, Cost = 400, Weapons = [Gun], Movement = MovementClass.Hover };
    private static readonly UnitStats Ship = new() { MaxHp = 300, Cost = 400, Weapons = [Gun], Movement = MovementClass.Naval };

    /// <summary>A lake across the whole map from x = 20 to 25 except a land bridge at the bottom (y 56 and below).</summary>
    private static void Lake(NavGrid nav)
    {
        for (var y = 0; y < 56; y++)
        {
            for (var x = 20; x < 26; x++)
            {
                nav.SetWater(x, y, true);
                nav.SetTerrainCost(x, y, NavGrid.Blocked); // water is no ground for ground units
            }
        }
    }

    private static bool OnWater(SimWorld world, IEnumerable<Unit> units) => units.Any(u => world.Nav.IsWater(u.Position.Cell.X, u.Position.Cell.Y));

    [Fact]
    public void Hovercraft_cross_water_as_a_platoon_and_a_ground_unit_among_them_makes_it_go_round()
    {
        var hover = NewWorld(terrain: Lake);
        var (hoverPlatoon, hoverUnits) = Squad(hover, 8, 10, Hovercraft);
        hover.Issue(new MoveCommand(1, Ids(hoverPlatoon), 36, 10));
        var crossed = false;
        RunUntil(hover, () =>
        {
            crossed |= OnWater(hover, hoverUnits);
            return hoverPlatoon.Motion == PlatoonMotion.Holding && hoverUnits.All(u => !u.IsMoving);
        }, 3000, "hover arrival");
        Assert.True(crossed, "a hover platoon takes the short way over the lake");

        var mixed = NewWorld(terrain: Lake);
        var (mixedPlatoon, mixedUnits) = Squad(mixed, 8, 10, Hovercraft, count: 5);
        var tank = mixed.SpawnUnit("TANK", 1, FixVec2.CellCenter(11, 11), 0, Tank);
        mixed.Issue(new AddToPlatoonCommand(1, mixedPlatoon.Id, [tank.Id]));
        mixed.Step();
        mixed.Issue(new MoveCommand(1, Ids(mixedPlatoon), 36, 10));
        var lowest = 0;
        RunUntil(mixed, () =>
        {
            lowest = System.Math.Max(lowest, tank.Position.Cell.Y);
            return mixedPlatoon.Motion == PlatoonMotion.Holding && mixedUnits.All(u => !u.IsMoving) && !tank.IsMoving;
        }, 6000, "mixed arrival");
        Assert.True(lowest >= 56, $"with a ground unit in it the platoon walks like ground units, round the lake by the land bridge at y 56 (got to y {lowest})");
        Assert.False(OnWater(mixed, [tank]));
    }

    [Fact]
    public void A_ship_platoon_keeps_to_the_water()
    {
        var world = NewWorld(terrain: nav =>
        {
            for (var y = 5; y < 20; y++)
            {
                for (var x = 5; x < 50; x++)
                {
                    nav.SetWater(x, y, true);
                    nav.SetTerrainCost(x, y, NavGrid.Blocked);
                }
            }
        });
        var (platoon, ships) = Squad(world, 8, 8, Ship);
        Assert.Equal(PlatoonKind.Naval, platoon.Kind);
        world.Issue(new MoveCommand(1, Ids(platoon), 44, 12));
        RunUntil(world, () => platoon.Motion == PlatoonMotion.Holding && ships.All(u => !u.IsMoving), 4000, "the ships arrive");
        Assert.All(ships, s => Assert.True(world.Nav.IsWater(s.Position.Cell.X, s.Position.Cell.Y), $"ship at {s.Position.Cell}"));
        Assert.True(ships[0].Position.Cell.X >= 40);
    }

    // ---------------------------------------------------------------- the march

    [Fact]
    public void A_platoon_marches_to_the_target_and_stands_in_formation_around_it()
    {
        var world = NewWorld();
        world.Profiler = new SimProfiler();
        var (platoon, units) = Squad(world, 6, 10);
        world.Profiler.Reset();
        world.Issue(new MoveCommand(1, Ids(platoon), 40, 30));
        world.Step();
        Assert.Equal(PlatoonMotion.Moving, platoon.Motion);
        Assert.True(world.Profiler.PathSearches <= 2, $"{world.Profiler.PathSearches} searches for a whole platoon (loose units: 6)");

        RunUntil(world, () => platoon.Motion == PlatoonMotion.Holding && units.All(u => !u.IsMoving), 3000, "arrival");
        Assert.Equal((40, 30), platoon.GoalCell);
        AssertInPlaces(world, platoon);
        Assert.All(units, u => Assert.Equal(UnitOrder.Idle, u.Order));
        Assert.All(platoon.Members, m => Assert.NotEqual(PlatoonMemberFlags.None, m.Flags & PlatoonMemberFlags.Placed));
    }

    [Fact]
    public void A_platoon_finds_its_way_through_a_gap_in_a_wall_and_comes_out_in_shape()
    {
        var world = NewWorld(terrain: nav =>
        {
            for (var y = 0; y < 64; y++)
            {
                if (y is < 30 or > 32)
                    nav.SetTerrainCost(30, y, NavGrid.Blocked);
            }
        });
        var (platoon, units) = Squad(world, 6, 30);
        world.Issue(new MoveCommand(1, Ids(platoon), 50, 31));
        RunUntil(world, () => platoon.Motion == PlatoonMotion.Holding && units.All(u => !u.IsMoving), 4000, "arrival");
        Assert.All(units, u => Assert.True(u.Position.Cell.X > 30));
        AssertInPlaces(world, platoon);
    }

    [Fact]
    public void The_leader_sets_the_pace_and_nobody_waits_for_the_slow()
    {
        var world = NewWorld();
        var fast = Enumerable.Range(0, 3).Select(i => world.SpawnUnit("TANK", 1, FixVec2.CellCenter(6 + i, 10), 0, FastTank)).ToList();
        var slow = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(6, 11), 0, SlowTank);
        world.Issue(new CreatePlatoonCommand(1, fast.Select(u => u.Id).Append(slow.Id).ToList()));
        world.Step();
        var platoon = world.Platoons.Last();
        world.Issue(new MoveCommand(1, Ids(platoon), 40, 10));
        var leader = fast[0];
        var leaderDone = -1;
        for (var tick = 0; tick < 6000; tick++)
        {
            world.Step();
            if (leaderDone < 0 && leader.Position.Cell == (40, 10))
                leaderDone = tick;
            if (platoon.Motion == PlatoonMotion.Holding)
                break;
        }

        Assert.Equal(PlatoonMotion.Holding, platoon.Motion);
        Assert.True(leaderDone >= 0 && leaderDone < world.Tick / 2, $"leader there at {leaderDone}, whole platoon at {world.Tick}");
        RunUntil(world, () => slow.Position.Cell == (platoon.GoalCell.X + platoon.Members.First(m => m.UnitId == slow.Id).Dx, platoon.GoalCell.Y + platoon.Members.First(m => m.UnitId == slow.Id).Dy), 4000, "slow member");
    }

    [Fact]
    public void Members_out_of_shape_are_pulled_into_it_on_the_first_chunk()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10, count: 3); // 3 in a row: (0,0) (1,0) (2,0)
        world.Issue(new MoveCommand(1, [units[2].Id], 6, 25)); // sent off on its own: far out of its place
        RunUntil(world, () => !units[2].IsMoving && world.Tick > 5, 2000, "the straggler is away");
        Assert.True(units[2].Position.Cell.Y >= 24);
        world.Issue(new MoveCommand(1, Ids(platoon), 40, 10));
        RunUntil(world, () => platoon.Motion == PlatoonMotion.Holding && units.All(u => !u.IsMoving), 5000, "arrival");
        AssertInPlaces(world, platoon, slack: 1); // all three at the target, not one of them left where it was thrown out
        Assert.All(units, u => Assert.True(u.Position.Cell.Y <= 11));
    }

    [Fact]
    public void Stop_gathers_the_platoon_around_its_leader()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10);
        world.Issue(new MoveCommand(1, Ids(platoon), 50, 40));
        for (var i = 0; i < 150; i++)
            world.Step();
        world.Issue(new StopCommand(1, Ids(platoon)));
        world.Step();
        var stopAt = units[0].Position.Cell;
        RunUntil(world, () => platoon.Motion == PlatoonMotion.Holding && units.All(u => !u.IsMoving), 2000, "regroup");
        Assert.Equal(PlatoonOrder.None, platoon.Order);
        Assert.True(System.Math.Abs(units[0].Position.Cell.X - stopAt.X) <= 1 && System.Math.Abs(units[0].Position.Cell.Y - stopAt.Y) <= 1);
        AssertInPlaces(world, platoon);
    }

    [Fact]
    public void Rotate_and_form_at_rest_rebuild_the_platoon_in_place()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 10, 10);
        world.Issue(new RotatePlatoonCommand(1, platoon.Id, 64));
        RunUntil(world, () => platoon.Motion == PlatoonMotion.Holding && units.All(u => !u.IsMoving) && world.Tick > 5, 1500, "rotate");
        AssertInPlaces(world, platoon, slack: 1); // a tight block: members shove each other a little

        world.Issue(new SetPlatoonFormationCommand(1, platoon.Id, PlatoonFormation.Line));
        world.Step();
        Assert.Equal(PlatoonMotion.Forming, platoon.Motion);
        RunUntil(world, () => platoon.Motion == PlatoonMotion.Holding && units.All(u => !u.IsMoving), 1500, "line");
        AssertInPlaces(world, platoon, slack: 1);
        Assert.Equal([0, 1, -1, 2, -2, 3], platoon.Members.Select(m => m.Dx).ToArray());
    }

    // ---------------------------------------------------------------- other kinds and cases

    [Fact]
    public void Aircraft_fly_each_to_their_own_place_cut_to_the_map()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10, Helicopter);
        world.Issue(new MoveCommand(1, Ids(platoon), 62, 62));
        world.Step();
        Assert.Equal(PlatoonMotion.Holding, platoon.Motion); // no shared path: each flies on its own
        RunUntil(world, () => units.All(u => !u.IsMoving), 3000, "flight");
        AssertInPlaces(world, platoon);
        Assert.True(units.Max(u => u.Position.Cell.X) <= 63);
    }

    [Fact]
    public void When_the_leader_is_lost_on_the_march_the_platoon_goes_on_to_the_same_places()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10);
        world.Issue(new MoveCommand(1, Ids(platoon), 45, 25));
        for (var i = 0; i < 60; i++)
            world.Step();
        world.ScriptKillUnit(units[0].Id);
        world.Step();
        Assert.Equal(units[1].Id, platoon.LeaderId);
        RunUntil(world, () => platoon.Motion == PlatoonMotion.Holding && units.Skip(1).All(u => !u.IsMoving), 5000, "arrival");
        AssertInPlaces(world, platoon);
        Assert.Equal(5, platoon.Members.Count);
    }

    [Fact]
    public void A_new_leader_whose_place_lies_beyond_the_edge_still_marches_to_the_edge()
    {
        // The leader is at (0, 0) and the other one at (+1, 0): marching to the last column, the second one's place is cut to the
        // map. When it leads, its place at the goal lies one column beyond the edge.
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 20, count: 2);
        world.Issue(new MoveCommand(1, Ids(platoon), 63, 20));
        for (var i = 0; i < 40; i++)
            world.Step();
        world.ScriptKillUnit(units[0].Id);
        world.Step();
        Assert.Equal(units[1].Id, platoon.LeaderId);
        RunUntil(world, () => platoon.Motion == PlatoonMotion.Holding && !units[1].IsMoving && world.Tick > 100, 5000, "arrival");
        Assert.InRange(units[1].Position.Cell.X, 62, 63);
        Assert.InRange(units[1].Position.Cell.Y, 19, 21);
    }

    [Fact]
    public void An_unreachable_target_ends_the_march_at_the_closest_place()
    {
        var world = NewWorld(terrain: nav =>
        {
            for (var i = 40; i <= 50; i++)
            {
                nav.SetTerrainCost(i, 40, NavGrid.Blocked);
                nav.SetTerrainCost(i, 50, NavGrid.Blocked);
                nav.SetTerrainCost(40, i, NavGrid.Blocked);
                nav.SetTerrainCost(50, i, NavGrid.Blocked);
            }
        });
        var (platoon, units) = Squad(world, 6, 10);
        world.Issue(new MoveCommand(1, Ids(platoon), 45, 45)); // walled in
        RunUntil(world, () => platoon.Motion == PlatoonMotion.Holding && units.All(u => !u.IsMoving), 6000, "the march ends");
        Assert.NotEqual((45, 45), platoon.GoalCell);
        Assert.True(world.Nav.IsPassable(platoon.GoalCell.X, platoon.GoalCell.Y));
        Assert.All(units, u => Assert.True(u.Position.Cell.X < 41 || u.Position.Cell.Y < 41));
    }

    [Fact]
    public void A_member_with_an_order_of_its_own_keeps_to_it_until_the_platoon_is_ordered_again()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10);
        world.Issue(new MoveCommand(1, Ids(platoon), 40, 10));
        world.Issue(new MoveCommand(1, [units[5].Id], 10, 50)); // only the last one: its own way
        world.Step();
        Assert.NotEqual(PlatoonMemberFlags.None, platoon.Members.First(m => m.UnitId == units[5].Id).Flags & PlatoonMemberFlags.Detached);
        RunUntil(world, () => platoon.Motion == PlatoonMotion.Holding && units.All(u => !u.IsMoving), 5000, "arrival");
        Assert.InRange(units[5].Position.Cell.X, 9, 11); // it went where it was sent, not with the platoon
        Assert.InRange(units[5].Position.Cell.Y, 49, 51);

        world.Issue(new MoveCommand(1, Ids(platoon), 30, 20)); // the whole platoon again: it is back
        RunUntil(world, () => platoon.Motion == PlatoonMotion.Holding && units.All(u => !u.IsMoving) && world.Tick > 100, 5000, "arrival again");
        AssertInPlaces(world, platoon);
    }

    [Fact]
    public void Shift_orders_to_the_whole_platoon_are_marched_one_after_the_other_in_formation()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10);
        var loose = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(6, 20), 0, Tank);
        world.Issue(new MoveCommand(1, Ids(platoon), 30, 10));
        world.Issue(new MoveCommand(1, [.. Ids(platoon), loose.Id], 30, 30, Queue: OrderQueue.Append));
        world.Issue(new MoveCommand(1, Ids(platoon), 10, 40, Queue: OrderQueue.Append));
        world.Step();
        Assert.Equal(2, platoon.QueuedOrders.Count); // in the platoon's list, not one copy per member
        Assert.All(units, u => Assert.Empty(u.Behaviour.QueuedOrders));
        Assert.Equal(UnitOrder.Move, loose.Order); // the loose unit got its own copy and, idle, started it at once

        var goals = new List<(int, int)>();
        RunUntil(world, () =>
        {
            Assert.All(platoon.Members, m => Assert.Equal(PlatoonMemberFlags.None, m.Flags & PlatoonMemberFlags.Detached));
            if (goals.Count == 0 || goals[^1] != platoon.GoalCell)
                goals.Add(platoon.GoalCell);
            return platoon.QueuedOrders.Count == 0 && platoon.Motion == PlatoonMotion.Holding && units.All(u => !u.IsMoving);
        }, 10000, "the list is done");
        Assert.Equal((10, 40), platoon.GoalCell);
        Assert.Contains((30, 10), goals);
        Assert.Contains((30, 30), goals);
        AssertInPlaces(world, platoon);
        // Near the goal of the second order; the platoon's members hold the cells around it (one unit to a cell), so a few cells off.
        Assert.InRange(loose.Position.Cell.X, 26, 34);
        Assert.InRange(loose.Position.Cell.Y, 26, 34);
    }

    [Fact]
    public void A_shift_order_waits_until_the_platoon_has_stepped_into_its_new_layout()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10);
        world.Issue(new SetPlatoonFormationCommand(1, platoon.Id, PlatoonFormation.Line)); // from 3x2 to a line: members walk
        world.Step();
        Assert.Equal(PlatoonMotion.Forming, platoon.Motion);
        world.Issue(new MoveCommand(1, Ids(platoon), 40, 40, Queue: OrderQueue.Append));
        world.Step();
        Assert.Single(platoon.QueuedOrders);
        Assert.Equal(PlatoonOrder.None, platoon.Order);
        RunUntil(world, () => platoon.QueuedOrders.Count == 0, 30 * SimWorld.TicksPerSecond, "the listed order starts");
        Assert.Equal(PlatoonOrder.Move, platoon.Order);
        Assert.All(units, u => Assert.True(u.Order is UnitOrder.Move or UnitOrder.Idle));
    }

    [Fact]
    public void An_order_to_the_whole_platoon_without_shift_replaces_its_list()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10);
        world.Issue(new MoveCommand(1, Ids(platoon), 30, 10));
        world.Issue(new MoveCommand(1, Ids(platoon), 30, 30, Queue: OrderQueue.Append));
        world.Step();
        Assert.Single(platoon.QueuedOrders);
        world.Issue(new MoveCommand(1, [units[0].Id], 8, 8, Queue: OrderQueue.Append)); // one member: its own list, the platoon's stays
        world.Step();
        Assert.Single(platoon.QueuedOrders);
        world.Issue(new StopCommand(1, Ids(platoon)));
        world.Step();
        Assert.Empty(platoon.QueuedOrders);
    }

    [Fact]
    public void A_platoons_list_is_carried_by_snapshots_and_replays_the_same()
    {
        var live = NewWorld();
        var (platoon, _) = Squad(live, 6, 10);
        var replayed = NewWorld();
        Squad(replayed, 6, 10);
        Command[] script =
        [
            new MoveCommand(1, Ids(platoon), 30, 10), new MoveCommand(1, Ids(platoon), 30, 30, Queue: OrderQueue.Append),
            new AttackMoveCommand(1, Ids(platoon), 10, 40, Queue: OrderQueue.Append),
        ];
        foreach (var command in script)
        {
            live.Issue(command);
            replayed.Issue(CommandCodec.FromJson(CommandCodec.ToJson(command)));
        }

        for (var i = 0; i < 60; i++)
        {
            live.Step();
            replayed.Step();
            Assert.True(live.StateHash() == replayed.StateHash(), $"replay diverged at tick {live.Tick}");
        }

        Assert.Equal(2, platoon.QueuedOrders.Count);
        var snapshot = JsonSerializer.Serialize(live.CaptureSnapshot());
        var restored = NewWorld();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(snapshot)!);
        Assert.Equal(2, restored.Platoons.Single().QueuedOrders.Count);
        Assert.Equal(live.StateHash(), restored.StateHash());
        Assert.Equal(snapshot, JsonSerializer.Serialize(restored.CaptureSnapshot()));
        for (var i = 0; i < 2000; i++)
        {
            live.Step();
            restored.Step();
            Assert.True(live.StateHash() == restored.StateHash(), $"restored world diverged at tick {live.Tick}");
        }

        Assert.Empty(platoon.QueuedOrders);
    }

    [Fact]
    public void An_attack_move_fights_what_it_meets_and_then_stands_in_formation()
    {
        var world = NewWorld();
        var (platoon, units) = Squad(world, 6, 10);
        var enemy = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(24, 11), 0, Tank);
        world.Issue(new AttackMoveCommand(1, Ids(platoon), 45, 11));
        RunUntil(world, () => !enemy.IsAlive, 4000, "the enemy is destroyed");
        RunUntil(world, () => platoon.Motion == PlatoonMotion.Holding && units.Where(u => u.IsAlive).All(u => !u.IsMoving) && world.Tick > 200, 6000, "arrival");
        AssertInPlaces(world, platoon);
    }

    [Fact]
    public void A_renewed_attack_move_does_not_restart_the_march()
    {
        var world = NewWorld();
        var (platoon, _) = Squad(world, 6, 10);
        world.Issue(new AttackMoveCommand(1, Ids(platoon), 45, 11));
        for (var i = 0; i < 40; i++)
            world.Step();
        var deadline = platoon.Deadline;
        var start = platoon.ChunkStart;
        world.Issue(new AttackMoveCommand(1, Ids(platoon), 45, 11)); // the computer player does this every second
        world.Step();
        Assert.Equal((deadline, start), (platoon.Deadline, platoon.ChunkStart));
    }

    // ---------------------------------------------------------------- paths

    [Fact]
    public void Weighted_A_star_expands_far_fewer_cells_for_a_path_that_is_not_much_longer()
    {
        var nav = new NavGrid(128, 128);
        for (var y = 10; y < 118; y++)
            nav.SetTerrainCost(64, y, NavGrid.Blocked); // a wall with ways round at both ends
        var pathfinder = new Pathfinder(nav);
        var plain = pathfinder.FindPath((10, 60), (110, 70));
        var expandedPlain = pathfinder.TotalExpanded;
        var weighted = new List<(int X, int Y)>();
        pathfinder.FindPath((10, 60), (110, 70), MovementClass.Ground, weighted, SimWorld.PlatoonPathWeight);
        var expandedWeighted = pathfinder.TotalExpanded - expandedPlain;

        Assert.Equal((110, 70), weighted[^1]);
        var again = new List<(int X, int Y)>();
        pathfinder.FindPath((10, 60), (110, 70), MovementClass.Ground, again);
        Assert.Equal(plain, again); // weight 100 is plain A*, and appending to a list changes nothing else
        Assert.True(expandedWeighted < expandedPlain, $"weighted {expandedWeighted}, plain {expandedPlain}");
        Assert.True(weighted.Count * 100 <= plain.Count * SimWorld.PlatoonPathWeight, $"weighted {weighted.Count} steps, plain {plain.Count}");
        var cell = (X: 10, Y: 60);
        foreach (var next in weighted)
        {
            Assert.True(System.Math.Max(System.Math.Abs(next.X - cell.X), System.Math.Abs(next.Y - cell.Y)) == 1 && nav.IsPassable(next.X, next.Y));
            cell = next;
        }
    }

    [Fact]
    public void Appending_a_path_leaves_what_the_list_already_holds()
    {
        var pathfinder = new Pathfinder(new NavGrid(32, 32));
        var list = new List<(int X, int Y)> { (99, 99) };
        pathfinder.FindPath((1, 1), (5, 1), MovementClass.Ground, list);
        Assert.Equal([(99, 99), (2, 1), (3, 1), (4, 1), (5, 1)], list);
    }

    [Fact]
    public void Orders_to_whole_platoons_need_far_fewer_searches_than_the_same_units_loose()
    {
        int Searches(bool platoons)
        {
            var world = NewWorld(128);
            world.Profiler = new SimProfiler();
            var all = new List<List<int>>();
            for (var g = 0; g < 8; g++)
            {
                var units = Enumerable.Range(0, 10).Select(i => world.SpawnUnit("TANK", 1, FixVec2.CellCenter(5 + i % 5, 5 + g * 12 + i / 5), 0, Tank).Id).ToList();
                all.Add(units);
                if (platoons)
                {
                    world.Issue(new CreatePlatoonCommand(1, units));
                    world.Step();
                }
            }

            world.Step();
            world.Profiler.Reset();
            foreach (var group in all)
                world.Issue(new MoveCommand(1, group, 100, 60));
            world.Step();
            return world.Profiler.PathSearches;
        }

        var loose = Searches(false);
        var platoons = Searches(true);
        Assert.Equal(80, loose);
        Assert.True(platoons * 5 <= loose, $"{platoons} searches for 8 platoons, {loose} for the loose units");
    }

    // ---------------------------------------------------------------- determinism

    [Fact]
    public void A_march_replays_and_restores_to_the_same_hashes()
    {
        var live = NewWorld(terrain: nav =>
        {
            for (var y = 0; y < 64; y++)
            {
                if (y is < 24 or > 27)
                    nav.SetTerrainCost(30, y, NavGrid.Blocked);
            }
        });
        var (platoon, units) = Squad(live, 6, 24);
        var replayed = NewWorld(terrain: nav =>
        {
            for (var y = 0; y < 64; y++)
            {
                if (y is < 24 or > 27)
                    nav.SetTerrainCost(30, y, NavGrid.Blocked);
            }
        });
        Squad(replayed, 6, 24);
        Command[] script =
        [
            new MoveCommand(1, Ids(platoon), 50, 25), new RotatePlatoonCommand(1, platoon.Id, 64), new MoveCommand(1, [units[4].Id], 12, 40),
            new AttackMoveCommand(1, Ids(platoon), 20, 10), new StopCommand(1, Ids(platoon)),
        ];
        var json = script.Select(CommandCodec.ToJson).ToList();
        var at = new[] { 0, 30, 31, 150, 400 };
        for (var tick = 0; tick < 900; tick++)
        {
            for (var k = 0; k < script.Length; k++)
            {
                if (at[k] == tick)
                {
                    live.Issue(script[k]);
                    replayed.Issue(CommandCodec.FromJson(json[k]));
                }
            }

            if (tick == 90)
            {
                live.ScriptKillUnit(units[0].Id);
                replayed.ScriptKillUnit(units[0].Id);
            }

            live.Step();
            replayed.Step();
            Assert.True(live.StateHash() == replayed.StateHash(), $"replay diverged at tick {tick}");
        }

        // Carried in the middle of a march and restored, both go on the same.
        live.Issue(new MoveCommand(1, Ids(platoon), 55, 30));
        for (var i = 0; i < 70; i++)
            live.Step();
        var snapshot = JsonSerializer.Serialize(live.CaptureSnapshot());
        var restored = NewWorld(terrain: nav =>
        {
            for (var y = 0; y < 64; y++)
            {
                if (y is < 24 or > 27)
                    nav.SetTerrainCost(30, y, NavGrid.Blocked);
            }
        });
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(snapshot)!);
        Assert.Equal(live.StateHash(), restored.StateHash());
        Assert.Equal(snapshot, JsonSerializer.Serialize(restored.CaptureSnapshot()));
        for (var i = 0; i < 400; i++)
        {
            live.Step();
            restored.Step();
            Assert.True(live.StateHash() == restored.StateHash(), $"restored world diverged at tick {live.Tick}");
        }
    }

    [Fact]
    public void A_long_wait_for_a_very_slow_pace_setter_saves_and_loads_alike()
    {
        var crawler = new UnitStats { MaxHp = 300, Cost = 400, Weapons = [Gun], Speed = Fix.FromRatio(1, 50) };
        SimWorld World() => new(new NavGrid(64, 64), seed: 7) { StatsResolver = _ => crawler }; // restored units look their stats up
        var live = World();
        var (platoon, _) = Squad(live, 6, 10, crawler);
        live.Issue(new MoveCommand(1, Ids(platoon), 50, 10));
        for (var i = 0; i < 5; i++)
            live.Step();
        Assert.Equal(PlatoonMotion.Moving, platoon.Motion);
        Assert.InRange(platoon.Deadline, live.Tick, live.Tick + 10 * 60 * SimWorld.TicksPerSecond);
        AssertRestoresAlike(live, World);
    }

    [Fact]
    public void A_march_to_a_layer_the_map_does_not_have_saves_and_loads_alike()
    {
        var live = NewWorld();
        var (platoon, _) = Squad(live, 6, 10);
        live.Issue(new MoveCommand(1, Ids(platoon), 40, 10, TargetLayer: 2)); // from another peer: no map has a layer 2
        for (var i = 0; i < 5; i++)
            live.Step();
        Assert.Equal(SimWorld.SurfaceLayer, platoon.GoalLayer);
        AssertRestoresAlike(live);
    }

    /// <summary>The world restored from a snapshot of <paramref name="live"/> hashes the same and goes on the same.</summary>
    private static void AssertRestoresAlike(SimWorld live, Func<SimWorld>? newWorld = null)
    {
        var snapshot = JsonSerializer.Serialize(live.CaptureSnapshot());
        var restored = newWorld?.Invoke() ?? NewWorld();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(snapshot)!);
        Assert.Equal(live.StateHash(), restored.StateHash());
        for (var i = 0; i < 200; i++)
        {
            live.Step();
            restored.Step();
            Assert.True(live.StateHash() == restored.StateHash(), $"restored world diverged at tick {live.Tick}");
        }
    }

    [Fact]
    public void A_hand_made_snapshot_cannot_send_a_platoon_astray()
    {
        var live = NewWorld();
        Squad(live, 6, 10);
        live.Issue(new MoveCommand(1, live.Platoons.First().Members.Select(m => m.UnitId).ToList(), 40, 40));
        for (var i = 0; i < 30; i++)
            live.Step();
        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(live.CaptureSnapshot()))!;
        var p = snapshot.Platoons![0];
        p.Motion = 99;
        p.GoalX = int.MaxValue;
        p.GoalY = int.MinValue;
        p.GoalLayer = 7;
        p.Steps = "01x9";
        p.MoveFlags = -1;
        p.Deadline = int.MaxValue;
        var restored = NewWorld();
        restored.ApplySnapshot(snapshot);
        var platoon = restored.Platoons.Single();
        Assert.Equal(PlatoonMotion.None, platoon.Motion);
        Assert.InRange(platoon.GoalCell.X, -Platoon.MaxOffset, 64 + Platoon.MaxOffset);
        Assert.Equal(0, platoon.GoalLayer);
        Assert.Equal(2, platoon.ChunkCount);
        Assert.True(platoon.Deadline <= restored.Tick + 12_000);
        for (var i = 0; i < 100; i++)
            restored.Step(); // inert until the next order
        restored.Issue(new MoveCommand(1, platoon.Members.Select(m => m.UnitId).ToList(), 20, 20));
        RunUntil(restored, () => platoon.Motion == PlatoonMotion.Holding && restored.Units.All(u => !u.IsMoving) && restored.Tick > 150, 4000, "marches again");
    }
}
