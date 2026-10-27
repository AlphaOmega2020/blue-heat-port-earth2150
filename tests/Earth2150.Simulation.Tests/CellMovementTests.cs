using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Cell-by-cell movement and one unit to a cell (issue #36; rules read from Earth2150.exe, docs/roadmap/simulation.md).</summary>
public class CellMovementTests
{
    // 12 ticks a cell, a typical tracked chassis (SoilSpeed 12).
    private static readonly UnitStats Tank = new() { MaxHp = 100, Speed = Fix.FromRatio(20, 12), MoveDelay = 12, TurnRate = 65536 };

    private static SimWorld World(int size = 40) => new(new NavGrid(size, size), seed: 9) { StatsResolver = _ => Tank };

    private static Unit Spawn(SimWorld world, int x, int y, UnitStats? stats = null) =>
        world.SpawnUnit("TANK", 1, FixVec2.CellCenter(x, y), stats: stats ?? Tank);

    /// <summary>The cells a unit holds: where it stands, or both ends of the step it makes.</summary>
    private static IEnumerable<(int X, int Y)> Held(Unit u) =>
        u.StepActive ? [u.StepFrom, u.StepTo] : [u.Position.Cell];

    private static void AssertOneUnitToACell(SimWorld world)
    {
        var seen = new Dictionary<(int Layer, int X, int Y), int>();
        foreach (var unit in world.Units.Where(u => u.IsAlive && !u.IsStructure && u.Stats.Movement != MovementClass.Air))
        {
            foreach (var cell in Held(unit))
            {
                Assert.False(seen.TryGetValue((unit.Layer, cell.X, cell.Y), out var other), $"tick {world.Tick}: units {other} and {unit.Id} both hold {cell}");
                seen[(unit.Layer, cell.X, cell.Y)] = unit.Id;
            }
        }
    }

    /// <summary>Steps (the commands issued before are applied by the first one) until nobody moves; returns the ticks it took.</summary>
    private static int RunWhileMoving(SimWorld world, int maxTicks, Action? each = null)
    {
        var ticks = 0;
        do
        {
            world.Step();
            ticks++;
            each?.Invoke();
        }
        while (ticks < maxTicks && world.Units.Any(u => u.IsMoving));
        return ticks;
    }

    [Fact]
    public void A_straight_step_takes_the_movement_delay_and_a_diagonal_one_eleven_eighths_of_it()
    {
        var world = World();
        var straight = Spawn(world, 5, 5);
        world.Issue(new MoveCommand(1, [straight.Id], 6, 5));
        var ticks = RunWhileMoving(world, 100);

        Assert.Equal(12, ticks);
        Assert.Equal((6, 5), straight.Position.Cell);
        Assert.Equal(FixVec2.CellCenter(6, 5), straight.Position);

        var diagonal = Spawn(world, 20, 20);
        world.Issue(new MoveCommand(1, [diagonal.Id], 21, 21));
        ticks = RunWhileMoving(world, 100);

        Assert.Equal(17, ticks); // 12 × 11 / 8 = 16.5 ticks
        Assert.Equal(FixVec2.CellCenter(21, 21), diagonal.Position);
    }

    [Fact]
    public void A_unit_holds_two_cells_while_it_steps_and_one_when_it_stands()
    {
        var world = World();
        var tank = Spawn(world, 5, 5);
        world.Issue(new MoveCommand(1, [tank.Id], 8, 5));
        world.Step();
        Assert.True(tank.StepActive);
        Assert.Equal(new[] { (5, 5), (6, 5) }, Held(tank));
        Assert.Equal(tank.Id, world.UnitAt(0, 5, 5));
        Assert.Equal(tank.Id, world.UnitAt(0, 6, 5));
        for (var i = 0; i < 200 && tank.IsMoving; i++)
            world.Step();
        Assert.False(tank.StepActive);
        Assert.Equal(new[] { (8, 5) }, Held(tank));
    }

    [Fact]
    public void Two_units_spawned_on_one_cell_do_not_stay_on_it()
    {
        var world = World();
        var first = Spawn(world, 10, 10);
        var second = Spawn(world, 10, 10);
        world.Step();
        Assert.Equal((10, 10), first.Position.Cell);
        Assert.NotEqual((10, 10), second.Position.Cell);
        AssertOneUnitToACell(world);
    }

    [Fact]
    public void A_crowd_crossing_another_never_shares_a_cell_and_arrives()
    {
        var world = World(48);
        var east = Enumerable.Range(0, 12).Select(i => Spawn(world, 4 + i % 4, 20 + i / 4).Id).ToList();
        var west = Enumerable.Range(0, 12).Select(i => Spawn(world, 40 - i % 4, 20 + i / 4).Id).ToList();
        world.Issue(new MoveCommand(1, east, 42, 21));
        world.Issue(new MoveCommand(1, west, 5, 21));
        RunWhileMoving(world, 90 * SimWorld.TicksPerSecond, () => AssertOneUnitToACell(world));

        Assert.All(world.Units, u => Assert.False(u.IsMoving));
        Assert.All(east.Select(world.Find), u => Assert.True(u!.Position.Cell.X >= 36, $"{u.Id} at {u.Position.Cell}"));
        Assert.All(west.Select(world.Find), u => Assert.True(u!.Position.Cell.X <= 10, $"{u.Id} at {u.Position.Cell}"));
    }

    [Fact]
    public void A_standing_unit_is_pushed_aside_whoever_it_belongs_to()
    {
        var world = World();
        var mover = Spawn(world, 5, 5);
        var enemy = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(7, 5), stats: Tank);
        world.Issue(new MoveCommand(1, [mover.Id], 12, 5));
        RunWhileMoving(world, 600, () => AssertOneUnitToACell(world));

        Assert.Equal((12, 5), mover.Position.Cell);
        Assert.NotEqual((7, 5), enemy.Position.Cell);
    }

    [Fact]
    public void A_unit_that_cannot_move_is_not_pushed_and_the_other_goes_round()
    {
        var world = World();
        var mover = Spawn(world, 5, 5);
        var worker = Spawn(world, 8, 5, new UnitStats { MaxHp = 100, Speed = Fix.Zero }); // working units are locked too, SimWorld.IsLocked
        world.Issue(new MoveCommand(1, [mover.Id], 12, 5));
        RunWhileMoving(world, 40 * SimWorld.TicksPerSecond, () => AssertOneUnitToACell(world));

        Assert.Equal((8, 5), worker.Position.Cell);
        Assert.Equal((12, 5), mover.Position.Cell);
    }

    [Fact]
    public void A_goal_held_by_a_unit_that_stands_ends_the_way_short_of_it()
    {
        var world = World();
        var mover = Spawn(world, 5, 5);
        var worker = Spawn(world, 9, 5, new UnitStats { MaxHp = 100, Speed = Fix.Zero });
        world.Issue(new MoveCommand(1, [mover.Id], 9, 5));
        RunWhileMoving(world, 40 * SimWorld.TicksPerSecond);
        Assert.False(mover.IsMoving);
        Assert.True(System.Math.Abs(mover.Position.Cell.X - 9) <= 1);
        Assert.NotEqual((9, 5), mover.Position.Cell);
    }

    [Fact]
    public void A_finished_unit_waits_inside_the_factory_until_the_door_cell_is_free()
    {
        var factoryStats = new UnitStats
        {
            MaxHp = 2000, Cost = 10, BuildTicks = 20, Speed = Fix.Zero,
            Structure = new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.Rect(3, 3, 1, 1) },
        };
        var unitStats = new UnitStats { MaxHp = 100, Cost = 10, BuildTicks = 20, Speed = Fix.FromInt(2), MoveDelay = 10 };
        var world = new SimWorld(new NavGrid(40, 40), seed: 4) { StatsResolver = b => b == "FACTORY" ? factoryStats : unitStats };
        world.SetMoney(1, 1000);
        var factory = world.SpawnStructure("FACTORY", 1, (20, 20), 0, factoryStats);
        var door = world.ExitCell(factory);
        var blocker = world.SpawnUnit("POST", 1, FixVec2.CellCenter(door.X, door.Y), stats: new UnitStats { MaxHp = 100, Speed = Fix.Zero });
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        for (var i = 0; i < 120; i++)
            world.Step();
        Assert.DoesNotContain(world.Units, u => u.TypeId == "TANK"); // the door is held by a unit that cannot be moved
        Assert.Single(factory.ProductionQueue);

        world.ScriptKillUnit(blocker.Id);
        for (var i = 0; i < 10; i++)
        {
            world.Step();
            AssertOneUnitToACell(world);
        }

        Assert.Contains(world.Units, u => u.TypeId == "TANK");
        Assert.Empty(factory.ProductionQueue);
    }

    [Fact]
    public void A_world_saved_in_the_middle_of_steps_goes_on_exactly()
    {
        var a = World();
        var ids = Enumerable.Range(0, 8).Select(i => Spawn(a, 5, 5 + i * 2).Id).ToList();
        a.Issue(new MoveCommand(1, ids, 30, 20));
        for (var i = 0; i < 37; i++)
            a.Step();
        Assert.Contains(a.Units, u => u.StepActive);

        var json = JsonSerializer.Serialize(a.CaptureSnapshot());
        var b = World();
        foreach (var id in ids)
            Spawn(b, 5, 5);
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(a.StateHash(), b.StateHash());
        for (var i = 0; i < 400; i++)
        {
            a.Step();
            b.Step();
            Assert.Equal(a.StateHash(), b.StateHash());
        }
    }
}
