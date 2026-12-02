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

    /// <summary>The cells a unit holds: where it stands, both ends of the step it makes, or the cell it stops in.</summary>
    private static IEnumerable<(int X, int Y)> Held(Unit u) =>
        u.StepActive && u.StepFrom != u.StepTo ? [u.StepFrom, u.StepTo] : [u.StepActive ? u.StepTo : u.Position.Cell];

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
    public void A_move_of_one_cell_is_a_start_and_a_stop_of_the_movement_delay_each()
    {
        // As in the original: a start from the centre to the entry point of the next cell, then a stop at its centre, each in the time of
        // a straight step; a diagonal start takes 11/8 of it, a stop never more.
        var world = World();
        var straight = Spawn(world, 5, 5);
        world.Issue(new MoveCommand(1, [straight.Id], 6, 5));
        var ticks = RunWhileMoving(world, 100);

        Assert.Equal(1 + 12 + 12, ticks); // staged on the tick of the order, then 12 ticks to the edge and 12 to the centre
        Assert.Equal((6, 5), straight.Position.Cell);
        Assert.Equal(FixVec2.CellCenter(6, 5), straight.Position);

        var diagonal = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(20, 20), heading: 8192, stats: Tank); // already facing south-east
        world.Issue(new MoveCommand(1, [diagonal.Id], 21, 21));
        ticks = RunWhileMoving(world, 100);

        Assert.Equal(1 + 17 + 12, ticks); // 12 × 11 / 8 = 16.5 ticks; the stop starts within the 17th and goes on its half tick ahead
        Assert.Equal(FixVec2.CellCenter(21, 21), diagonal.Position);
    }

    [Fact]
    public void A_unit_at_rest_turns_on_the_spot_a_quarter_of_a_straight_step_per_45_degrees()
    {
        // 45° take 3/8 of a straight step (4.5 of 12 ticks) before the start: the unit reserves the cell, the turn ends within the fifth
        // tick and the start counts from the next.
        var world = World();
        var tank = Spawn(world, 20, 20); // facing east
        world.Issue(new MoveCommand(1, [tank.Id], 21, 21));
        world.Step();
        Assert.True(tank.StepActive); // the cell is held while it turns
        Assert.Equal(new[] { (20, 20), (21, 21) }, Held(tank));
        Assert.Equal(FixVec2.CellCenter(20, 20), tank.Position);
        Assert.Equal(4 + 17 + 12, RunWhileMoving(world, 100));

        // A reversal (180°) is four turns of 4.5 ticks (19 ticks in all), then the start and the stop.
        var back = Spawn(world, 5, 5);
        world.Issue(new MoveCommand(1, [back.Id], 4, 5));
        Assert.Equal(19 + 12 + 12, RunWhileMoving(world, 100));
    }

    [Fact]
    public void A_unit_that_keeps_going_turns_inside_the_cell_along_an_arc()
    {
        // A way east and then south-east (the only open cells, the corner rule needs both neighbours of a diagonal open): the unit starts,
        // crosses (6, 20) along a 45° arc of 10/8 of a straight step (15 ticks) without stopping, and stops in (7, 21).
        var nav = new NavGrid(40, 40, NavGrid.Blocked);
        foreach (var (x, y) in new[] { (5, 20), (6, 20), (7, 20), (6, 21), (7, 21) })
            nav.SetTerrainCost(x, y, NavGrid.Normal);
        var world = new SimWorld(nav, seed: 3) { StatsResolver = _ => Tank };
        var tank = Spawn(world, 5, 20);
        world.Issue(new MoveCommand(1, [tank.Id], 7, 21));
        Assert.Equal(1 + 12 + 15 + 12, RunWhileMoving(world, 100));
        Assert.Equal(FixVec2.CellCenter(7, 21), tank.Position);
    }

    [Theory]
    [InlineData(1, 0, 1, 1, 10)] // 45° from a straight direction (10/8 of a straight step)
    [InlineData(1, 0, 0, 1, 15)] // 90° from a straight direction (15/8)
    [InlineData(1, 1, 1, -1, 10)] // 90° between two diagonals (10/8)
    [InlineData(1, 1, 0, 1, 10)] // 45° from a diagonal direction (10/8)
    public void A_unit_under_way_faces_where_it_goes_also_on_an_arc(int inX, int inY, int outX, int outY, int arcEighths)
    {
        // Two cells one way, then two the other: the unit does not stop at the bend, faces the way it moves on every tick and turns
        // gradually there (DriveFacingTheWay). The ground is closed but for the way; the cells beside its diagonal steps are open but
        // dear, so the way is the shortest.
        var start = (X: 15, Y: 15);
        var bend = (X: start.X + 2 * inX, Y: start.Y + 2 * inY);
        var goal = (X: bend.X + 2 * outX, Y: bend.Y + 2 * outY);
        var nav = new NavGrid(40, 40, NavGrid.Blocked);
        (int X, int Y)[] way = [start, (start.X + inX, start.Y + inY), bend, (bend.X + outX, bend.Y + outY), goal];
        for (var i = 1; i < way.Length; i++)
        {
            var (a, b) = (way[i - 1], way[i]);
            if (a.X != b.X && a.Y != b.Y)
            {
                nav.SetTerrainCost(b.X, a.Y, 200);
                nav.SetTerrainCost(a.X, b.Y, 200);
            }
        }

        foreach (var (x, y) in way)
            nav.SetTerrainCost(x, y, NavGrid.Normal);
        var world = new SimWorld(nav, seed: 9) { StatsResolver = _ => Tank };
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(start.X, start.Y), heading: BinaryAngle.Atan2(Fix.FromInt(inY), Fix.FromInt(inX)), stats: Tank);
        world.Issue(new MoveCommand(1, [tank.Id], goal.X, goal.Y));
        world.Step();
        Assert.Equal(new[] { (start.X + inX, start.Y + inY), bend, (bend.X + outX, bend.Y + outY), goal }, tank.CurrentPath);
        var (ticks, turning) = DriveFacingTheWay(world, tank);

        // The start and the crossing before the bend, the arc, the crossing after it and the stop (12 ticks a straight step).
        var before = inX != 0 && inY != 0 ? 16.5 : 12;
        var after = outX != 0 && outY != 0 ? 16.5 : 12;
        var arc = 12.0 * arcEighths / 8;
        Assert.Equal(FixVec2.CellCenter(goal.X, goal.Y), tank.Position);
        Assert.InRange(turning, (int)arc - 2, (int)arc + 1);
        Assert.Equal((int)System.Math.Ceiling(1 + 2 * before + arc + after + 12), 1 + ticks);
    }

    [Fact]
    public void A_unit_sent_back_at_a_sharp_angle_under_way_takes_the_135_degree_arc()
    {
        // No way planned from a standing unit turns by 135° (the cell before the bend is next to the one after it), but a new order
        // under way can: going east, sent south-west from (18, 15), the unit crosses that cell along an arc of 17/8 of a straight step
        // back towards (17, 16), facing the way it moves, without stopping.
        var world = World();
        var tank = Spawn(world, 15, 15); // facing east
        world.Issue(new MoveCommand(1, [tank.Id], 30, 15));
        while (!(tank.StepActive && tank.StepTo == (18, 15)))
            world.Step();
        world.Issue(new MoveCommand(1, [tank.Id], 16, 17));
        world.Step();
        Assert.Equal(new[] { (17, 16), (16, 17) }, tank.CurrentPath);
        var (_, turning) = DriveFacingTheWay(world, tank);
        Assert.Equal(FixVec2.CellCenter(16, 17), tank.Position);
        Assert.InRange(turning, 25 - 2, 25 + 1); // 17/8 × 12 = 25.5 ticks
    }

    /// <summary>
    /// Steps a moving unit until it rests, checking on every tick that it moved (it does not stop under way), that it faces the way it
    /// moved (it never drives sideways, as it did when it turned while stepping from centre to centre) and that it turns by at most
    /// 45° a tick. Returns the ticks and how many of them it turned in.
    /// </summary>
    private static (int Ticks, int Turning) DriveFacingTheWay(SimWorld world, Unit tank)
    {
        var previous = tank.Position;
        var previousHeading = tank.Heading;
        var ticks = 0;
        var turning = 0;
        while (tank.IsMoving && ticks < 200)
        {
            world.Step();
            ticks++;
            var moved = tank.Position - previous;
            Assert.True(moved != new FixVec2(Fix.Zero, Fix.Zero), $"tick {world.Tick}: stood still under way");
            var towards = BinaryAngle.Atan2(moved.Y, moved.X);
            Assert.True(System.Math.Abs(BinaryAngle.Delta(towards, tank.Heading)) <= 1024, $"tick {world.Tick}: faces {tank.Heading}, moved towards {towards}");
            var turn = System.Math.Abs(BinaryAngle.Delta(previousHeading, tank.Heading));
            Assert.True(turn <= 2048, $"tick {world.Tick}: turned {turn} at once");
            if (turn != 0)
                turning++;
            previous = tank.Position;
            previousHeading = tank.Heading;
        }

        return (ticks, turning);
    }

    [Fact]
    public void A_step_takes_the_delay_of_the_terrain_it_starts_on()
    {
        // Soil 12, road 8, sand 20, bank 16 ticks per cell: the start takes the delay of the cell it leaves, the stop of the one it ends in.
        var stats = new UnitStats { MaxHp = 100, Speed = Fix.FromRatio(20, 8), MoveDelay = 8, MoveDelays = [12, 8, 20, 16, 0, 0], TurnRate = 65536 };
        var world = new SimWorld(new NavGrid(40, 40), seed: 2) { StatsResolver = _ => stats };
        world.Nav.SetClass(11, 5, NavGrid.ClassSand);
        world.Nav.SetClass(11, 8, NavGrid.ClassBank);
        world.Nav.SetDeck(11, 11, true);

        int Ticks(int x, int y)
        {
            var unit = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(x, y), stats: stats);
            world.Issue(new MoveCommand(1, [unit.Id], x + 1, y));
            return RunWhileMoving(world, 100);
        }

        Assert.Equal(1 + 12 + 12, Ticks(1, 2)); // soil (the start is staged on the tick of the order)
        Assert.Equal(1 + 20 + 12, Ticks(11, 5)); // sand, the stop on soil
        Assert.Equal(1 + 16 + 12, Ticks(11, 8)); // bank
        Assert.Equal(1 + 8 + 12, Ticks(11, 11)); // a bridge is road
    }

    [Fact]
    public void A_walking_unit_moves_evenly_tick_by_tick_and_never_jumps_or_turns_abruptly()
    {
        // What the view interpolates between ticks: along a straight run the position advances the same distance every tick (a
        // twelfth of a cell for 12 ticks a cell), never backwards, and the heading changes by small amounts.
        var world = World();
        var tank = Spawn(world, 5, 20);
        world.Issue(new MoveCommand(1, [tank.Id], 25, 20));
        world.Step();
        var previous = tank.Position;
        var previousHeading = tank.Heading;
        var moved = 0;
        while (tank.IsMoving && moved < 400)
        {
            world.Step();
            var delta = tank.Position - previous;
            Assert.True(delta.X >= Fix.Zero, $"tick {world.Tick}: moved backwards");
            Assert.True(delta.X <= Fix.FromRatio(1, 8) && delta.Y == Fix.Zero, $"tick {world.Tick}: jumped {delta}");
            Assert.True(System.Math.Abs(BinaryAngle.Delta(previousHeading, tank.Heading)) <= 4096, $"tick {world.Tick}: turned abruptly");
            previous = tank.Position;
            previousHeading = tank.Heading;
            moved++;
        }

        Assert.Equal(FixVec2.CellCenter(25, 20), tank.Position);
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
        // A corridor along y = 5 with a niche at (7, 4): there is no way round the enemy, so it is pushed into the niche.
        var nav = new NavGrid(40, 40, NavGrid.Blocked);
        for (var x = 0; x < 40; x++)
            nav.SetTerrainCost(x, 5, NavGrid.Normal);
        nav.SetTerrainCost(7, 4, NavGrid.Normal);
        var world = new SimWorld(nav, seed: 9) { StatsResolver = _ => Tank };
        var mover = Spawn(world, 5, 5);
        var enemy = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(7, 5), stats: Tank);
        world.Issue(new MoveCommand(1, [mover.Id], 12, 5));
        RunWhileMoving(world, 600, () => AssertOneUnitToACell(world));

        Assert.Equal((12, 5), mover.Position.Cell);
        Assert.Equal((7, 4), enemy.Position.Cell);
    }

    [Fact]
    public void The_way_goes_round_a_standing_unit_when_that_is_short_and_far_round_one_that_cannot_move()
    {
        // The route search prices cells units hold as the original does (64 moving, 256 standing, 4096 immovable against a cell's
        // delay, 0x566D40): a step or two round a standing unit is cheaper than pushing it.
        var world = World();
        var mover = Spawn(world, 5, 5);
        var standing = Spawn(world, 8, 5);
        world.Issue(new MoveCommand(1, [mover.Id], 12, 5));
        world.Step();
        Assert.DoesNotContain((8, 5), mover.CurrentPath);
        RunWhileMoving(world, 600, () => AssertOneUnitToACell(world));
        Assert.Equal((12, 5), mover.Position.Cell);
        Assert.Equal((8, 5), standing.Position.Cell); // never pushed

        // Far round an immovable unit (here a gap in a wall) is still cheaper than through it, up to about 340 cells of soil.
        var nav = new NavGrid(60, 60);
        for (var y = 0; y < 60; y++)
        {
            if (y != 5 && y != 40)
                nav.SetTerrainCost(10, y, NavGrid.Blocked);
        }

        var walled = new SimWorld(nav, seed: 9) { StatsResolver = _ => Tank };
        var through = Spawn(walled, 5, 5);
        Spawn(walled, 10, 5, Post());
        walled.Issue(new MoveCommand(1, [through.Id], 15, 5));
        walled.Step();
        Assert.Contains((10, 40), through.CurrentPath);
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
    public void An_attacking_unit_plans_round_a_unit_that_cannot_be_pushed()
    {
        // The attack order plans its way again every 20 ticks while it closes in; that must not restart the wait that makes the
        // unit plan round a unit standing in its way after 20 ticks.
        var gun = new WeaponStats { Id = "GUN", Range = Fix.FromInt(6), Damage = 10, ShootDelay = 10 };
        var attackerStats = new UnitStats { MaxHp = 100, Speed = Fix.FromRatio(20, 12), MoveDelay = 12, TurnRate = 65536, SightRadius = 30, Weapons = [gun] };
        var world = World();
        var attacker = Spawn(world, 5, 5, attackerStats);
        var blocker = Spawn(world, 8, 5, new UnitStats { MaxHp = 100, Speed = Fix.Zero });
        var target = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(25, 5), stats: new UnitStats { MaxHp = 100000, Speed = Fix.Zero });
        world.Issue(new AttackCommand(1, [attacker.Id], target.Id));
        for (var i = 0; i < 40 * SimWorld.TicksPerSecond && attacker.Position.Cell.X < 19; i++)
        {
            world.Step();
            AssertOneUnitToACell(world);
        }

        Assert.Equal((8, 5), blocker.Position.Cell);
        Assert.True(attacker.Position.Cell.X >= 19, $"attacker at {attacker.Position.Cell}"); // within range of the target
    }

    [Fact]
    public void A_harvester_kept_from_its_ore_by_a_unit_does_not_mark_the_ore_unreachable()
    {
        // A corridor ends at a single ore cell; a unit that cannot be moved stands on the only cell next to it. The harvester gives
        // its way up waiting, but the ore stays one it can reach, and it digs there once the cell is free.
        var nav = new NavGrid(40, 40, NavGrid.Blocked);
        for (var x = 10; x <= 20; x++)
            nav.SetTerrainCost(x, 5, NavGrid.Normal);
        var ore = new int[40 * 40];
        ore[5 * 40 + 20] = 100;
        var world = new SimWorld(nav, seed: 5, new Economy.ResourceField(40, 40, ore)) { StatsResolver = _ => Tank };
        var harvester = world.SpawnUnit("HARVESTER", 1, FixVec2.CellCenter(10, 5), stats: new UnitStats
        {
            MaxHp = 100, Speed = Fix.FromRatio(20, 12), MoveDelay = 12, TurnRate = 65536,
            Harvest = new HarvestStats { Mode = HarvestMode.Dig, Capacity = 2, TicksPerContainer = 10 },
        });
        var blocker = Spawn(world, 19, 5, new UnitStats { MaxHp = 100, Speed = Fix.Zero });
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond; i++)
            world.Step();
        Assert.Empty(world.CaptureSnapshot().UnreachableOre);

        world.ScriptKillUnit(blocker.Id);
        var before = world.Resources.Total;
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond && world.Resources.Total == before; i++)
            world.Step();
        Assert.True(world.Resources.Total < before, $"harvester at {harvester.Position.Cell}, {harvester.Harvest}");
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

    private static UnitStats Post() => new() { MaxHp = 100, Speed = Fix.Zero };

    [Fact]
    public void A_pushed_unit_does_not_cut_the_corner_of_a_building()
    {
        // The only free cell next to the unit in the way is the diagonal past the closed corner of a building: the pathfinder would not
        // step there, and neither does a push.
        var world = World();
        world.SpawnStructure("WALL", 1, (11, 10), 0, new UnitStats { MaxHp = 100, Structure = new StructureStats() }, [(11, 10)]);
        foreach (var (x, y) in new[] { (10, 9), (10, 11), (9, 9), (9, 11), (11, 11) })
            Spawn(world, x, y, Post());
        var holder = Spawn(world, 10, 10);
        var pusher = Spawn(world, 8, 10);
        world.Issue(new MoveCommand(1, [pusher.Id], 10, 10));
        for (var i = 0; i < 5 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            Assert.False(holder.Position.Cell == (11, 9) || holder.StepActive && holder.StepTo == (11, 9), $"tick {world.Tick}: pushed past the corner");
        }
    }

    [Fact]
    public void A_unit_moved_off_a_taken_cell_lands_where_it_can_get_from_there()
    {
        // A dead end at (6..9, 5) west of a wall at x = 10, two posts in it; two units on (9, 5). The nearest free cell is (11, 5) behind
        // the wall; the one the second unit can reach is (6, 5).
        var nav = new NavGrid(40, 40);
        for (var y = 0; y < 40; y++)
        {
            for (var x = 0; x <= 10; x++)
            {
                if (y != 5 || x < 6 || x == 10)
                    nav.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        var world = new SimWorld(nav, seed: 9) { StatsResolver = _ => Tank };
        Spawn(world, 8, 5, Post());
        Spawn(world, 7, 5, Post());
        Spawn(world, 9, 5);
        var second = Spawn(world, 9, 5);
        world.Step();
        Assert.Equal((6, 5), second.Position.Cell);
    }

    [Fact]
    public void A_unit_put_on_a_taken_cell_on_its_way_plans_its_way_again_from_where_it_is_moved()
    {
        // Another system sets a unit on its way down on a cell a unit with a lower id holds: the grid moves it to the nearest free
        // cell, from where its way is planned again. It kept its old way and was set down on the next cell of it, six cells back.
        var world = World();
        Spawn(world, 12, 10);
        var mover = Spawn(world, 5, 10);
        world.Issue(new MoveCommand(1, [mover.Id], 30, 10));
        world.Step();
        Assert.True(mover.IsMoving);
        typeof(Unit).GetProperty(nameof(Unit.StepActive))!.SetValue(mover, false);
        typeof(Unit).GetProperty(nameof(Unit.Position))!.SetValue(mover, FixVec2.CellCenter(12, 10));

        world.Step();
        Assert.True(NextToOrOn(mover.Position.Cell, (12, 10)), $"mover at {mover.Position.Cell}");
        RunWhileMoving(world, 60 * SimWorld.TicksPerSecond, () => AssertOneUnitToACell(world));
        Assert.Equal((30, 10), mover.Position.Cell);
    }

    [Fact]
    public void A_unit_set_down_off_its_way_leaves_its_cell_at_once()
    {
        // A unit stranded in a block of closed cells drives out to open ground; no step reaches it, so it is set down there. The cell it
        // left is free from that tick on (it was held until the grid was rebuilt on the next one).
        var nav = new NavGrid(40, 40);
        for (var y = 9; y <= 11; y++)
        {
            for (var x = 9; x <= 11; x++)
                nav.SetTerrainCost(x, y, NavGrid.Blocked);
        }

        var world = new SimWorld(nav, seed: 9) { StatsResolver = _ => Tank };
        var unit = Spawn(world, 10, 10);
        Assert.Equal(1, world.ReleaseStrandedUnits());
        world.Step();
        Assert.NotEqual((10, 10), unit.Position.Cell);
        Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, 10, 10));
        Assert.Equal(unit.Id, world.UnitAt(SimWorld.SurfaceLayer, unit.Position.Cell.X, unit.Position.Cell.Y));
    }

    [Fact]
    public void A_push_into_a_packed_room_tries_each_unit_once()
    {
        // A 7 × 7 room full of units with one door; a unit at the door wants in. The push looks for room through the units inside, each
        // once (the original marks the units of a push search, 0x567820), not along every chain of up to four.
        var nav = new NavGrid(30, 30, NavGrid.Blocked);
        for (var y = 10; y <= 16; y++)
        {
            for (var x = 10; x <= 16; x++)
                nav.SetTerrainCost(x, y, NavGrid.Normal);
        }

        for (var x = 6; x <= 9; x++)
            nav.SetTerrainCost(x, 13, NavGrid.Normal);
        var world = new SimWorld(nav, seed: 9) { StatsResolver = _ => Tank, Profiler = new Diagnostics.SimProfiler() };
        for (var y = 10; y <= 16; y++)
        {
            for (var x = 10; x <= 16; x++)
                Spawn(world, x, y);
        }

        var pusher = Spawn(world, 8, 13);
        world.Issue(new MoveCommand(1, [pusher.Id], 16, 13));
        for (var i = 0; i < 3 * SimWorld.TicksPerSecond; i++)
            world.Step();
        Assert.InRange(world.Profiler.PushTries, 1, 3 * SimWorld.TicksPerSecond * 50);
    }

    [Fact]
    public void A_way_round_a_unit_leaves_the_grid_and_its_caches_alone()
    {
        var world = World();
        var mover = Spawn(world, 5, 5);
        Spawn(world, 8, 5, Post());
        world.Step();
        var version = world.Nav.Version;
        world.Issue(new MoveCommand(1, [mover.Id], 12, 5));
        RunWhileMoving(world, 40 * SimWorld.TicksPerSecond);
        Assert.Equal((12, 5), mover.Position.Cell);
        Assert.Equal(version, world.Nav.Version);
    }

    [Fact]
    public void A_goal_held_by_a_unit_that_cannot_move_does_not_widen_the_search()
    {
        // Every way pays the goal's price alike, so it is left out: priced, the search would expand every cell within its 340 cells.
        var world = new SimWorld(new NavGrid(80, 80), seed: 9) { StatsResolver = _ => Tank, Profiler = new Diagnostics.SimProfiler() };
        var mover = Spawn(world, 5, 40);
        Spawn(world, 45, 40, Post());
        world.Issue(new MoveCommand(1, [mover.Id], 45, 40));
        world.Step();
        Assert.Equal((45, 40), mover.CurrentPath[^1]);
        Assert.InRange(world.Profiler.PathExpanded, 1, 400);
    }

    [Fact]
    public void A_unit_kept_from_the_only_way_through_by_a_unit_that_cannot_be_pushed_waits_there()
    {
        // A wall at x = 10 with one gap, held by a unit that cannot move. With that cell closed, a way round does not reach the goal
        // (the search ends at the cell nearest it on this side): the unit keeps its way and waits, and goes on once the gap is free.
        var nav = new NavGrid(40, 40);
        for (var y = 0; y < 40; y++)
        {
            if (y != 5)
                nav.SetTerrainCost(10, y, NavGrid.Blocked);
        }

        var world = new SimWorld(nav, seed: 9) { StatsResolver = _ => Tank };
        var mover = Spawn(world, 5, 5);
        var post = Spawn(world, 10, 5, new UnitStats { MaxHp = 100, Speed = Fix.Zero });
        world.Issue(new MoveCommand(1, [mover.Id], 15, 30));
        for (var i = 0; i < 5 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            Assert.True(mover.Position.Cell.Y <= 5, $"tick {world.Tick}: the unit left the gap for {mover.Position.Cell}");
        }

        Assert.Equal((9, 5), mover.Position.Cell);
        Assert.Equal(UnitOrder.Move, mover.Order);

        world.ScriptKillUnit(post.Id);
        RunWhileMoving(world, 60 * SimWorld.TicksPerSecond);
        Assert.Equal((15, 30), mover.Position.Cell);
    }

    [Fact]
    public void A_unit_disabled_in_the_middle_of_a_step_is_planned_round_not_waited_for()
    {
        // A corridor along y = 5 with a long loop round x = 7 to 11 (up to y = 25). The unit ahead is disabled in the middle of its
        // step from (8, 5) to (9, 5) and stays there, holding both cells: it is planned round like a unit that cannot be pushed. It
        // used to count as stepping, so the wait restarted every tick and the unit behind it never planned round nor gave up.
        var nav = new NavGrid(40, 40, NavGrid.Blocked);
        for (var x = 0; x < 40; x++)
            nav.SetTerrainCost(x, 5, NavGrid.Normal);
        for (var y = 5; y <= 25; y++)
        {
            nav.SetTerrainCost(6, y, NavGrid.Normal);
            nav.SetTerrainCost(12, y, NavGrid.Normal);
        }

        for (var x = 6; x <= 12; x++)
            nav.SetTerrainCost(x, 25, NavGrid.Normal);
        var world = new SimWorld(nav, seed: 9) { StatsResolver = _ => Tank };
        var mover = Spawn(world, 2, 5);
        var ahead = Spawn(world, 8, 5);
        world.Issue(new MoveCommand(1, [mover.Id], 20, 5));
        world.Issue(new MoveCommand(1, [ahead.Id], 9, 5));
        for (var i = 0; i < 4; i++)
            world.Step();
        Assert.True(ahead.StepActive);
        Assert.Contains((8, 5), mover.CurrentPath); // the loop is longer than a standing unit's price
        typeof(Unit).GetProperty(nameof(Unit.Electronics))!.SetValue(ahead, Unit.ElectronicsCap); // its electronics do not recover

        for (var i = 0; i < 90 * SimWorld.TicksPerSecond && mover.Position.Cell != (20, 5); i++)
        {
            world.Step();
            AssertOneUnitToACell(world);
        }

        Assert.Equal((20, 5), mover.Position.Cell);
        Assert.True(ahead.StepActive); // still between its two cells
    }

    [Fact]
    public void A_goal_held_by_a_unit_disabled_in_the_middle_of_a_step_ends_the_way_short_of_it()
    {
        // The unit ahead is disabled in the middle of its step from (8, 5) to (9, 5): it stands there for good, so a unit sent to
        // (9, 5) stops next to it at once, as short of a unit that stands, instead of waiting the full 100 ticks for it to move.
        var world = World();
        var ahead = Spawn(world, 8, 5);
        world.Issue(new MoveCommand(1, [ahead.Id], 9, 5));
        for (var i = 0; i < 4; i++)
            world.Step();
        Assert.True(ahead.StepActive);
        typeof(Unit).GetProperty(nameof(Unit.Electronics))!.SetValue(ahead, Unit.ElectronicsCap); // its electronics do not recover

        var mover = Spawn(world, 4, 5);
        world.Issue(new MoveCommand(1, [mover.Id], 9, 5));
        world.Step();
        Assert.Equal(UnitOrder.Move, mover.Order);
        var waited = 0;
        for (var i = 0; i < 20 * SimWorld.TicksPerSecond && mover.Order == UnitOrder.Move; i++)
        {
            world.Step();
            if (!mover.StepActive && NextToOrOn(mover.Position.Cell, (9, 5)))
                waited++;
        }

        Assert.Equal(UnitOrder.Idle, mover.Order);
        Assert.True(NextToOrOn(mover.Position.Cell, (9, 5)), $"mover at {mover.Position.Cell}");
        Assert.InRange(waited, 1, 3);
    }

    private static bool NextToOrOn((int X, int Y) a, (int X, int Y) b) => System.Math.Abs(a.X - b.X) <= 1 && System.Math.Abs(a.Y - b.Y) <= 1;

    [Fact]
    public void A_unit_that_gives_up_closing_in_on_an_enemy_met_on_an_attack_move_goes_on_to_its_goal()
    {
        // The enemy stands in a ring of posts that cannot be moved and the gun reaches one cell, so the unit closing in waits in front
        // of the ring and gives its way up. That ends its way, not its attack-move: once the enemy is gone it drives on to its goal.
        var gun = new WeaponStats { Id = "GUN", Range = Fix.FromInt(1), Damage = 10, ShootDelay = 10 };
        var attackerStats = new UnitStats { MaxHp = 100, Speed = Fix.FromRatio(20, 12), MoveDelay = 12, TurnRate = 65536, SightRadius = 30, Weapons = [gun] };
        var world = World();
        var attacker = Spawn(world, 5, 5, attackerStats);
        var enemy = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(20, 5), stats: new UnitStats { MaxHp = 100000, Speed = Fix.Zero });
        for (var y = 4; y <= 6; y++)
        {
            for (var x = 19; x <= 21; x++)
            {
                if ((x, y) != (20, 5))
                    Spawn(world, x, y, Post());
            }
        }

        world.Issue(new AttackMoveCommand(1, [attacker.Id], 35, 5));
        var stopped = false;
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond && !stopped; i++)
        {
            world.Step();
            stopped = attacker.Order == UnitOrder.Attack && !attacker.IsMoving && !attacker.StepActive;
        }

        Assert.True(stopped, $"attacker at {attacker.Position.Cell}, {attacker.Order}");
        Assert.True(attacker.AttackMoving);

        world.ScriptKillUnit(enemy.Id);
        RunWhileMoving(world, 60 * SimWorld.TicksPerSecond);
        Assert.Equal((35, 5), attacker.Position.Cell);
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

    [Fact]
    public void A_world_saved_before_cells_goes_on_with_its_units_set_on_their_cells()
    {
        // A version 3 snapshot (the base world of a campaign saved before cells) is restored with everything in progress, but its
        // units moved freely then and stood anywhere in a cell: they are set on its centre and go on to where they were going.
        var a = World();
        var ids = Enumerable.Range(0, 4).Select(i => Spawn(a, 5, 5 + i * 2).Id).ToList();
        a.Issue(new MoveCommand(1, ids, 30, 20));
        for (var i = 0; i < 37; i++)
            a.Step();
        var snapshot = a.CaptureSnapshot();
        snapshot.Version = 3;
        foreach (var e in snapshot.Entities)
        {
            e.X += Fix.FromRatio(1, 4).Raw; // off the centre, where free movement left units
            if (e.Activity != null)
            {
                e.Activity.Step = null; // version 3 had no steps nor waits
                e.Activity.Wait = 0;
            }
        }

        var b = World();
        var restored = b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!);
        Assert.Equal(a.Tick, b.Tick);
        Assert.Equal(ids.Count, restored.Count);
        Assert.All(restored, u =>
        {
            Assert.Equal(UnitOrder.Move, u.Order);
            Assert.True(u.IsMoving);
            Assert.False(u.StepActive);
            Assert.Equal(FixVec2.CellCenter(u.Position.Cell.X, u.Position.Cell.Y), u.Position);
            var next = u.CurrentPath[(int)typeof(Unit).GetProperty("PathIndex", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(u)!];
            Assert.True(NextToOrOn(u.Position.Cell, next), $"unit {u.Id} at {u.Position.Cell}, next waypoint {next}");
        });
        RunWhileMoving(b, 60 * SimWorld.TicksPerSecond, () => AssertOneUnitToACell(b));
        Assert.All(restored, u => Assert.True(System.Math.Abs(u.Position.Cell.X - 30) <= 2 && System.Math.Abs(u.Position.Cell.Y - 20) <= 2, $"unit {u.Id} at {u.Position.Cell}"));
    }

    [Fact]
    public void A_restored_world_knows_who_holds_which_cell_before_its_first_step()
    {
        // The computer players, the HUD and scripts may ask between loading and the first step (a site with a unit on it is refused).
        var a = World();
        var ids = Enumerable.Range(0, 4).Select(i => Spawn(a, 5, 5 + i * 2).Id).ToList();
        a.Issue(new MoveCommand(1, ids, 30, 20));
        for (var i = 0; i < 37; i++)
            a.Step();

        var b = World();
        var restored = b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(a.CaptureSnapshot()))!);
        Assert.All(restored, u => Assert.All(Held(u), cell => Assert.Equal(u.Id, b.UnitAt(u.Layer, cell.X, cell.Y))));
        Assert.Equal(a.StateHash(), b.StateHash());
    }

    [Fact]
    public void A_way_past_a_corner_closed_after_it_was_planned_is_planned_again()
    {
        // The way leads diagonally from (10, 10) to (11, 11); a building put on (11, 10) while the unit turns closes that corner. The
        // pathfinders would not step past it, nor does the unit: it gives the start up (the original looks at the step again after
        // every 45° it turns) and plans its way again.
        var world = World();
        var unit = Spawn(world, 10, 10);
        world.Issue(new MoveCommand(1, [unit.Id], 14, 14));
        world.Step();
        Assert.Equal((11, 11), unit.CurrentPath[0]);
        Assert.NotEqual(8192, unit.Heading); // still turning towards it
        world.SpawnStructure("WALL", 2, (11, 10), 0, new UnitStats { MaxHp = 100, Structure = new StructureStats() }, [(11, 10)]);
        RunWhileMoving(world, 20 * SimWorld.TicksPerSecond, () =>
            Assert.False(unit.StepActive && unit.StepFrom == (10, 10) && unit.StepTo == (11, 11), $"tick {world.Tick}: stepped past the closed corner"));
        Assert.Equal((14, 14), unit.Position.Cell);
    }

    [Fact]
    public void A_unit_in_a_pocket_that_opens_only_past_a_corner_gets_out()
    {
        // (10, 10) touches open ground only diagonally, at (11, 11) past two closed cells. The pathfinders would not step there, but it
        // is the unit's only way out, so the step is let through (the unit stayed in the pocket for good, level !253).
        var nav = new NavGrid(30, 30);
        foreach (var (x, y) in new[] { (9, 9), (10, 9), (11, 9), (9, 10), (11, 10), (9, 11), (10, 11) })
            nav.SetTerrainCost(x, y, NavGrid.Blocked);
        var world = new SimWorld(nav, seed: 9) { StatsResolver = _ => Tank };
        var unit = Spawn(world, 10, 10);
        Assert.Equal(1, world.ReleaseStrandedUnits());
        RunWhileMoving(world, 10 * SimWorld.TicksPerSecond);
        Assert.NotEqual((10, 10), unit.Position.Cell);
    }
}
